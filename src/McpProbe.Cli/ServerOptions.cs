using System.CommandLine;
using McpProbe.Internal;
using McpProbe.Linting;
using McpProbe.Snapshots;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpProbe.Cli;

/// <summary>The options every command uses to find the tool surface: a live server, or a snapshot file.</summary>
internal sealed class ServerOptions
{
    private readonly Option<string> _stdio = new("--stdio")
    {
        Description = "Start the server with this command line and talk to it over stdio, for example \"dotnet run --project src/MyServer\".",
    };

    private readonly Option<string> _http = new("--http")
    {
        Description = "Connect to a server over HTTP (Streamable HTTP, falling back to legacy SSE), for example http://localhost:5000/mcp.",
    };

    private readonly Option<string> _transport = new("--transport")
    {
        Description = "HTTP transport to use: auto (try Streamable HTTP, then fall back to legacy SSE), streamable-http, or sse (the legacy SSE transport, not the event stream inside Streamable HTTP). Only with --http.",
        DefaultValueFactory = _ => "auto",
    };

    private readonly Option<string[]> _headers = new("--header")
    {
        Description = "HTTP header as 'Name: value'. Repeatable. Only with --http.",
        AllowMultipleArgumentsPerToken = false,
    };

    private readonly Option<string[]> _headerEnv = new("--header-env")
    {
        Description = "HTTP header whose value is read from an environment variable, as 'Name: VAR'. Repeatable. Only with --http. The value is never printed.",
        AllowMultipleArgumentsPerToken = false,
    };

    private readonly Option<string> _bearerEnv = new("--bearer-env")
    {
        Description = "Name of an environment variable that holds a bearer token. Sends 'Authorization: Bearer <value>'. Only with --http. The value is never printed.",
    };

    private readonly Option<string[]> _env = new("--env")
    {
        Description = "Environment variable for the stdio server as NAME=value. Repeatable. Only with --stdio.",
        AllowMultipleArgumentsPerToken = false,
    };

    private readonly Option<string> _cwd = new("--cwd")
    {
        Description = "Working directory for the stdio server.",
    };

    private readonly Option<int> _timeout = new("--timeout")
    {
        Description = "Seconds to wait for the server to start and list its tools.",
        DefaultValueFactory = _ => 60,
    };

    private readonly Option<string>? _file;

    public ServerOptions(bool allowFile = false)
    {
        if (allowFile)
        {
            _file = new Option<string>("--from-file")
            {
                Description = "Read the current tool surface from a snapshot file instead of a server.",
            };
        }
    }

    public void AddTo(Command command)
    {
        command.Options.Add(_stdio);
        command.Options.Add(_http);
        command.Options.Add(_transport);
        command.Options.Add(_headers);
        command.Options.Add(_headerEnv);
        command.Options.Add(_bearerEnv);
        command.Options.Add(_env);
        command.Options.Add(_cwd);
        command.Options.Add(_timeout);
        if (_file is not null)
        {
            command.Options.Add(_file);
        }

        command.Validators.Add(result =>
        {
            var sources = new[] { result.GetResult(_stdio), result.GetResult(_http), _file is null ? null : result.GetResult(_file) }
                .Count(r => r is not null);
            if (sources != 1)
            {
                result.AddError(_file is null
                    ? "Pass exactly one of --stdio <command> or --http <url>."
                    : "Pass exactly one of --stdio <command>, --http <url> or --from-file <snapshot>.");
            }

            if (result.GetValue(_http) is { } url && ParseHttpUrl(url) is null)
            {
                result.AddError("--http must be an absolute http:// or https:// URL.");
            }

            if (result.GetResult(_transport) is { Implicit: false } transportResult)
            {
                if (result.GetResult(_http) is null)
                {
                    result.AddError("--transport can only be used with --http.");
                }

                var token = transportResult.Tokens.Count == 1 ? transportResult.Tokens[0].Value : null;
                if (ParseTransportMode(token) is null)
                {
                    result.AddError("--transport must be auto, streamable-http, or sse.");
                }
            }

            var hasHeaderEnv = result.GetResult(_headerEnv) is { Implicit: false };
            var hasBearerEnv = result.GetResult(_bearerEnv) is { Implicit: false };
            if ((hasHeaderEnv || hasBearerEnv) && result.GetResult(_http) is null)
            {
                result.AddError("--header-env and --bearer-env can only be used with --http.");
            }
        });
    }

    /// <summary>The <c>--from-file</c> snapshot path as typed, or null when the surface comes from a server.</summary>
    internal string? FromFilePath(ParseResult parse) => _file is null ? null : parse.GetValue(_file);

    public async Task<ToolSurface> CaptureAsync(ParseResult parse, TextWriter stderr, CancellationToken cancellationToken, bool includeResources = false) =>
        (await CaptureCoreAsync(parse, stderr, includeListedContracts: false, includeResources, cancellationToken).ConfigureAwait(false)).Surface;

    public async Task<(ToolSurface Surface, LintListedContracts? Contracts)> CaptureForLintAsync(ParseResult parse, TextWriter stderr, bool includeResources, CancellationToken cancellationToken) =>
        await CaptureCoreAsync(parse, stderr, includeListedContracts: true, includeResources, cancellationToken).ConfigureAwait(false);

    private async Task<(ToolSurface Surface, LintListedContracts? Contracts)> CaptureCoreAsync(ParseResult parse, TextWriter stderr, bool includeListedContracts, bool includeResources, CancellationToken cancellationToken)
    {
        if (_file is not null && parse.GetValue(_file) is { } file)
        {
            var path = Path.GetFullPath(file);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Snapshot file not found: {path}", path);
            }

            var text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return (CliApp.ParseFile(path, () => ToolSurface.Parse(text)), null);
        }

        var timeoutSeconds = parse.GetValue(_timeout);
        if (timeoutSeconds <= 0)
        {
            throw new ArgumentException("--timeout must be a positive number of seconds.");
        }

        var target = new ServerTarget(
            parse.GetValue(_stdio),
            parse.GetValue(_http) is { } url ? ParseHttpUrl(url) : null,
            BuildHttpHeaders(parse),
            ParsePairs(parse.GetValue(_env), '=', "--env", "NAME=value").ToDictionary(p => p.Key, p => (string?)p.Value, StringComparer.Ordinal),
            parse.GetValue(_cwd),
            ParseTransportMode(parse.GetValue(_transport)) ?? HttpTransportMode.AutoDetect,
            TimeSpan.FromSeconds(timeoutSeconds));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var serverStderr = new StderrBuffer();
        var challenge = new ChallengeCapture();
        try
        {
            var client = await ServerConnector.ConnectAsync(target, serverStderr, challenge, timeout.Token).ConfigureAwait(false);
            await using (client.ConfigureAwait(false))
            {
                if (!includeListedContracts)
                {
                    return (await ToolSurface.CaptureAsync(client, includeResources, timeout.Token).ConfigureAwait(false), null);
                }

                var contracts = await ListedContracts.ListAsync(client, includeResources, timeout.Token).ConfigureAwait(false);
                var surface = ToolSurface.FromTools(contracts.Tools ?? []);
                return (surface, contracts);
            }
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException && serverStderr.ProcessStarted)
            {
                // A server that exits right away often fails the first write with "Broken pipe" before
                // its stderr lines have been delivered, so give them a moment to arrive.
                await serverStderr.WaitForLinesAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (serverStderr.ToString() is { Length: > 0 } lines)
            {
                await stderr.WriteLineAsync($"Server stderr (last lines):\n{CliApp.PrintableLines(lines.TrimEnd())}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }

            if (ex is OperationCanceledException && timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // No inner exception: its message is the runtime's localized "A task was canceled.".
                throw new TimeoutException($"The server didn't respond within {timeoutSeconds} seconds.");
            }

            if (ex is HttpRequestException { StatusCode: not null } http && target.HttpEndpoint is { } endpoint)
            {
                // The SDK's message carries the response body. Say what to try instead, with no inner exception to bring the body back.
                var sentAuthorization = target.Headers.Keys.Any(k => string.Equals(k, "Authorization", StringComparison.OrdinalIgnoreCase));
                throw new HttpRequestException(ConnectError.Describe(http, endpoint, target.TransportMode, sentAuthorization, challenge.Challenge), inner: null, http.StatusCode);
            }

            if (ex is HttpRequestException { StatusCode: null } connectionFailure && target.HttpEndpoint is { } connectionEndpoint)
            {
                // No response was ever received (refused, DNS lookup failed, redirect to an unreachable target).
                // Drop the inner exception too, so the raw socket message doesn't get appended a second time.
                throw new HttpRequestException(ConnectError.DescribeConnectionFailure(connectionFailure, connectionEndpoint), inner: null);
            }

            throw;
        }
    }

    private static Uri? ParseHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;

    private static HttpTransportMode? ParseTransportMode(string? value) => value?.ToLowerInvariant() switch
    {
        "auto" => HttpTransportMode.AutoDetect,
        "streamable-http" => HttpTransportMode.StreamableHttp,
        "sse" => HttpTransportMode.Sse,
        _ => null,
    };

    /// <summary>
    /// Builds the HTTP headers from <c>--header</c>, then <c>--header-env</c>, then <c>--bearer-env</c>. Later sources win
    /// for the same header name (compared case-insensitively). Environment-backed values are read here and never printed.
    /// </summary>
    private Dictionary<string, string> BuildHttpHeaders(ParseResult parse)
    {
        var headers = ParsePairs(parse.GetValue(_headers), ':', "--header", "Name: value");
        var headerEnv = parse.GetValue(_headerEnv) ?? [];
        var bearerEnv = parse.GetValue(_bearerEnv);

        if ((headerEnv.Length > 0 || bearerEnv is not null) && parse.GetResult(_http) is null)
        {
            throw new ArgumentException("--header-env and --bearer-env can only be used with --http.");
        }

        foreach (var pair in headerEnv)
        {
            var index = pair.IndexOf(':', StringComparison.Ordinal);
            if (index <= 0)
            {
                throw new ArgumentException($"Invalid --header-env '{pair}'. Use 'Name: VAR', where VAR is the name of an environment variable.");
            }

            var name = pair[..index].Trim();
            var variable = pair[(index + 1)..].Trim();
            if (name.Length == 0)
            {
                throw new ArgumentException($"Invalid --header-env '{pair}'. Use 'Name: VAR', where VAR is the name of an environment variable.");
            }

            SetHeader(headers, name, ReadVariable(variable, "--header-env"));
        }

        if (bearerEnv is not null)
        {
            var token = ReadVariable(bearerEnv.Trim(), "--bearer-env");
            var value = token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? token : "Bearer " + token;
            SetHeader(headers, "Authorization", value);
        }

        return headers;
    }

    private static string ReadVariable(string variable, string option)
    {
        if (variable.Length == 0 || variable.Any(c => char.IsWhiteSpace(c) || c is '=' or ':'))
        {
            throw new ArgumentException($"Invalid environment variable name '{variable}' for {option}.");
        }

        var value = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Environment variable '{variable}' for {option} is not set or is empty.");
        }

        return value.Trim();
    }

    private static void SetHeader(Dictionary<string, string> headers, string name, string value)
    {
        foreach (var existing in headers.Keys.Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            headers.Remove(existing);
        }

        headers[name] = value;
    }

    private static Dictionary<string, string> ParsePairs(string[]? values, char separator, string option, string format)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var value in values ?? [])
        {
            var index = value.IndexOf(separator, StringComparison.Ordinal);
            if (index <= 0)
            {
                throw new ArgumentException($"Invalid {option} '{value}'. Use {format}.");
            }

            result[value[..index].Trim()] = value[(index + 1)..].Trim();
        }

        return result;
    }
}
