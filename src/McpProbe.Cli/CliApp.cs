using System.CommandLine;
using System.Globalization;
using McpProbe.Internal;
using McpProbe.Linting;
using McpProbe.Snapshots;
using ModelContextProtocol.Client;

namespace McpProbe.Cli;

/// <summary>The mcpprobe command line. Kept separate from Program so tests can run it in-process.</summary>
internal static class CliApp
{
    internal static readonly string[] SeverityNames = ["none", "info", "warning", "error"];

    public static Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken = default) =>
        RunAsync(args, stdout, stderr, workingDirectory: null, cancellationToken);

    /// <param name="args">The command line.</param>
    /// <param name="stdout">Where results go.</param>
    /// <param name="stderr">Where errors and notes go.</param>
    /// <param name="workingDirectory">Where <c>lint</c> starts looking for <c>mcpprobe.json</c>. Null means the current directory.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public static Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, string? workingDirectory, CancellationToken cancellationToken) =>
        RunAsync(args, stdout, stderr, workingDirectory, conformRunner: null, cancellationToken);

    /// <summary><paramref name="conformRunner"/> replaces the official runner launch for <c>conform</c>; tests only, so they don't need a live npm install.</summary>
    internal static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, string? workingDirectory, ConformRunnerLauncher? conformRunner, CancellationToken cancellationToken)
    {
        var root = BuildRootCommand(stdout, stderr, workingDirectory, conformRunner);
        var parse = root.Parse(args);
        if (parse.Errors.Count > 0)
        {
            foreach (var error in parse.Errors)
            {
                await stderr.WriteLineAsync(error.Message.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            await stderr.WriteLineAsync("Run 'mcpprobe --help' for usage.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return ExitCodes.Error;
        }

        var invocation = new InvocationConfiguration { Output = stdout, Error = stderr };
        return await parse.InvokeAsync(invocation, cancellationToken).ConfigureAwait(false);
    }

    private static RootCommand BuildRootCommand(TextWriter stdout, TextWriter stderr, string? workingDirectory, ConformRunnerLauncher? conformRunner)
    {
        var root = new RootCommand("Check an MCP server's tool surface: snapshot it, diff it against a committed snapshot, and lint it, including prompts and resource templates when the server has them.")
        {
            BuildSnapshotCommand(stdout, stderr),
            BuildDiffCommand(stdout, stderr, workingDirectory),
            BuildLintCommand(stdout, stderr, workingDirectory),
            BuildConformCommand(stdout, stderr, conformRunner),
        };
        return root;
    }

    private static Command BuildSnapshotCommand(TextWriter stdout, TextWriter stderr)
    {
        var server = new ServerOptions();
        var output = new Option<string>("--out", "-o")
        {
            Description = "Where to write the snapshot.",
            DefaultValueFactory = _ => ToolSnapshot.DefaultFileName,
        };
        var resources = new Option<bool>("--resources")
        {
            Description = "Also capture the resources from resources/list. Resource templates are always captured.",
        };

        var command = new Command("snapshot", "Connect to a server and write its tool surface to a snapshot file.");
        server.AddTo(command);
        command.Options.Add(output);
        command.Options.Add(resources);
        command.SetAction((parse, ct) => RunGuardedAsync(stderr, async () =>
        {
            var surface = await server.CaptureAsync(parse, stderr, ct, parse.GetValue(resources)).ConfigureAwait(false);
            var path = Path.GetFullPath(parse.GetValue(output)!);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(path, surface.ToJson(), ct).ConfigureAwait(false);
            await stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Wrote {SummarizeCounts(surface)} to {path}")).ConfigureAwait(false);
            return ExitCodes.Success;
        }));
        return command;
    }

    private static string SummarizeCounts(ToolSurface surface)
    {
        var parts = new List<string> { Count(surface.Tools.Count, "tool") };
        if (surface.Prompts is { } prompts)
        {
            parts.Add(Count(prompts.Count, "prompt"));
        }

        if (surface.ResourceTemplates is { } templates)
        {
            parts.Add(Count(templates.Count, "resource template"));
        }

        if (surface.Resources is { } resources)
        {
            parts.Add(Count(resources.Count, "resource"));
        }

        return string.Join(", ", parts);

        static string Count(int count, string noun) => string.Create(CultureInfo.InvariantCulture, $"{count} {noun}(s)");
    }

    private static Option<string?> BuildReportOption() => new("--report")
    {
        Description = "Also write a self-contained HTML report to this file. stdout and the exit code are unchanged.",
    };

    internal static readonly string[] FormatNames = ["text", "json", "sarif"];

    private static Option<string> BuildFormatOption()
    {
        var option = new Option<string>("--format")
        {
            Description = "Output on stdout: text (default), json (McpProbe report format) or sarif (SARIF 2.1.0).",
            DefaultValueFactory = _ => "text",
        };
        option.AcceptOnlyFromAmong(FormatNames);
        return option;
    }

    private static Option<string?> BuildSarifOption() => new("--sarif")
    {
        Description = "Also write a SARIF 2.1.0 file here, for tools such as GitHub code scanning. stdout and the exit code are unchanged.",
    };

    /// <summary>Writes the chosen format to stdout. Machine-readable output already ends with a newline, so it is written as is.</summary>
    private static Task WriteOutputAsync(TextWriter stdout, string format, string text, string json, string sarif) => format switch
    {
        "json" => stdout.WriteAsync(json),
        "sarif" => stdout.WriteAsync(sarif),
        _ => stdout.WriteLineAsync(text),
    };

    /// <summary>A blank <c>--report</c> is a usage error; checked before connecting so nothing is written.</summary>
    private static string? ReportPath(ParseResult parse, Option<string?> report) => FilePath(parse.GetValue(report), "--report");

    private static string? FilePath(string? value, string flag) =>
        value is null ? null : string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{flag} needs a file path.") : Path.GetFullPath(value);

    /// <summary>Writes through a sibling temp file so a failure never leaves a partial file.</summary>
    private static async Task WriteFileAtomicAsync(string path, string text, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, text, ct).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static Command BuildDiffCommand(TextWriter stdout, TextWriter stderr, string? workingDirectory)
    {
        var server = new ServerOptions(allowFile: true);
        var baseline = new Option<string>("--baseline", "-b")
        {
            Description = "The committed snapshot to compare against.",
            DefaultValueFactory = _ => ToolSnapshot.DefaultFileName,
        };
        var failOnNonBreaking = new Option<bool>("--fail-on-non-breaking")
        {
            Description = "Also fail (exit 1) on non-breaking changes, so the snapshot is always kept up to date.",
        };
        var tool = new Option<string[]>("--tool")
        {
            Description = "Limit to tools whose name matches this pattern (glob: * and ?, case-sensitive). Repeatable. Filters tools only; prompts and resources are still checked.",
            AllowMultipleArgumentsPerToken = false,
        };
        var resources = new Option<bool>("--resources")
        {
            Description = "Also capture and compare the resources from resources/list. Resource templates are always compared.",
        };

        var report = BuildReportOption();
        var format = BuildFormatOption();
        var sarif = BuildSarifOption();

        var command = new Command("diff", "Compare a server's tool surface with a snapshot. Exits 1 on breaking changes.");
        server.AddTo(command);
        command.Options.Add(baseline);
        command.Options.Add(failOnNonBreaking);
        command.Options.Add(tool);
        command.Options.Add(resources);
        command.Options.Add(report);
        command.Options.Add(format);
        command.Options.Add(sarif);
        command.SetAction((parse, ct) => RunGuardedAsync(stderr, async () =>
        {
            var reportPath = ReportPath(parse, report);
            var sarifPath = FilePath(parse.GetValue(sarif), "--sarif");
            var outputFormat = parse.GetValue(format)!;
            var baselinePath = Path.GetFullPath(parse.GetValue(baseline)!);
            if (!File.Exists(baselinePath))
            {
                await stderr.WriteLineAsync($"Baseline snapshot not found: {baselinePath}. Create it with 'mcpprobe snapshot'.").ConfigureAwait(false);
                return ExitCodes.Error;
            }

            var baselineText = await File.ReadAllTextAsync(baselinePath, ct).ConfigureAwait(false);
            var expected = ParseFile(baselinePath, () => ToolSurface.Parse(baselineText));
            var current = await server.CaptureAsync(parse, stderr, ct, parse.GetValue(resources)).ConfigureAwait(false);
            var patterns = parse.GetValue(tool) ?? [];
            if (patterns.Length > 0 &&
                !expected.Tools.Any(t => patterns.Any(p => LintSuppression.GlobMatches(p, t.Name))) &&
                !current.Tools.Any(t => patterns.Any(p => LintSuppression.GlobMatches(p, t.Name))))
            {
                await stderr.WriteLineAsync($"No tools matched --tool filter: {string.Join(", ", patterns)}.").ConfigureAwait(false);
                return ExitCodes.Error;
            }

            var diff = ToolSurfaceComparer.Compare(expected, current, patterns.Length > 0 ? patterns : null);
            var failNonBreaking = parse.GetValue(failOnNonBreaking);
            var failed = diff.HasBreakingChanges || (diff.HasChanges && failNonBreaking);
            var artifact = SarifArtifact.Resolve(baselinePath, workingDirectory);
            var sarifText = outputFormat == "sarif" || sarifPath is not null ? diff.ToSarif(artifact) : string.Empty;
            await WriteOutputAsync(
                stdout,
                outputFormat,
                diff.ToReport(),
                outputFormat == "json" ? diff.ToJson(failNonBreaking) : string.Empty,
                sarifText).ConfigureAwait(false);
            if (reportPath is not null)
            {
                await WriteFileAtomicAsync(reportPath, diff.ToHtml(), ct).ConfigureAwait(false);
            }

            if (sarifPath is not null)
            {
                await WriteFileAtomicAsync(sarifPath, sarifText, ct).ConfigureAwait(false);
            }

            if (failed)
            {
                const string hint = "If the change is intended, update the snapshot with 'mcpprobe snapshot' and commit it.";
                if (outputFormat == "text")
                {
                    await stdout.WriteLineAsync("\n" + hint).ConfigureAwait(false);
                }
                else
                {
                    await stderr.WriteLineAsync(hint).ConfigureAwait(false);
                }

                return ExitCodes.CheckFailed;
            }

            return ExitCodes.Success;
        }));
        return command;
    }

    private static Command BuildLintCommand(TextWriter stdout, TextWriter stderr, string? workingDirectory)
    {
        var server = new ServerOptions(allowFile: true);
        var failOn = new Option<string>("--fail-on")
        {
            Description = "Lowest severity that makes the command exit 1: error, warning, info or none.",
            DefaultValueFactory = _ => "warning",
        };
        failOn.AcceptOnlyFromAmong(SeverityNames);
        var minLength = new Option<int>("--min-description-length")
        {
            Description = "Minimum tool description length for MCPP002.",
            DefaultValueFactory = _ => new LintOptions().MinToolDescriptionLength,
        };
        var rules = new Option<string[]>("--rule")
        {
            Description = "Override a rule's severity, for example --rule MCPP007=none or --rule MCPP003=error. Repeatable.",
            AllowMultipleArgumentsPerToken = false,
        };
        var tool = new Option<string[]>("--tool")
        {
            Description = "Limit to tools whose name matches this pattern (glob: * and ?, case-sensitive). Repeatable. Filters tools only; prompts and resources are still checked.",
            AllowMultipleArgumentsPerToken = false,
        };

        var nested = new Option<bool>("--nested")
        {
            Description = "Also check nested object properties and array items, not just top-level parameters.",
        };
        var strict = new Option<bool>("--strict")
        {
            Description = "Also run schema-portability rules MCPP009-MCPP012. Those findings fail the command only when their severity is error.",
        };
        var resources = new Option<bool>("--resources")
        {
            Description = "Also lint the resources from resources/list. Resource templates are always linted.",
        };
        var config = new Option<string?>("--config")
        {
            Description = $"Read lint settings from this file instead of the nearest {LintConfig.FileName} (looked up from the current directory to the repository root). Flags override the file.",
        };
        var noConfig = new Option<bool>("--no-config")
        {
            Description = $"Don't look for {LintConfig.FileName}.",
        };
        var baseline = new Option<string?>("--baseline")
        {
            Description = "Hide the findings listed in this lint baseline file, so only new findings fail. Overrides lint.baseline in the config file.",
        };
        var writeBaseline = new Option<string?>("--write-baseline")
        {
            Description = "Write every finding to this lint baseline file and exit 0. Run it again to refresh the file.",
        };
        var report = BuildReportOption();
        var format = BuildFormatOption();
        var sarif = BuildSarifOption();
        var command = new Command("lint", "Lint tool names, descriptions and parameters, prompts and resource templates when the server has them. Exits 1 on findings at or above --fail-on, or on a portability error when --strict is set.");
        server.AddTo(command);
        command.Options.Add(failOn);
        command.Options.Add(minLength);
        command.Options.Add(rules);
        command.Options.Add(tool);
        command.Options.Add(nested);
        command.Options.Add(strict);
        command.Options.Add(resources);
        command.Options.Add(config);
        command.Options.Add(noConfig);
        command.Options.Add(baseline);
        command.Options.Add(writeBaseline);
        command.Options.Add(report);
        command.Options.Add(format);
        command.Options.Add(sarif);
        command.SetAction((parse, ct) => RunGuardedAsync(stderr, async () =>
        {
            var reportPath = ReportPath(parse, report);
            var sarifPath = FilePath(parse.GetValue(sarif), "--sarif");
            var outputFormat = parse.GetValue(format)!;
            var writePath = FilePath(parse.GetValue(writeBaseline), "--write-baseline");
            var baselinePath = FilePath(parse.GetValue(baseline), "--baseline");
            if (writePath is not null && baselinePath is not null)
            {
                throw new ArgumentException("Use either --baseline or --write-baseline, not both.");
            }

            var options = new LintOptions();

            // Library defaults < config file < flags typed on this command line (a flag left at its default doesn't count).
            var configPath = ConfigPath(parse.GetValue(config), parse.GetValue(noConfig), workingDirectory);
            if (configPath is not null)
            {
                await stderr.WriteLineAsync($"Using config {PrintableLines(configPath)}.").ConfigureAwait(false);
                var file = LintConfig.Load(configPath);
                file.ApplyTo(options);

                // Writing a baseline must see every finding, so the file's baseline is only used for checking.
                baselinePath ??= writePath is null ? file.Baseline : null;
            }

            if (baselinePath is not null)
            {
                if (!File.Exists(baselinePath))
                {
                    await stderr.WriteLineAsync($"Lint baseline not found: {PrintableLines(baselinePath)}. Create it with 'mcpprobe lint --write-baseline <path>'.").ConfigureAwait(false);
                    return ExitCodes.Error;
                }

                options.Baseline = ParseFile(baselinePath, () => LintBaseline.Load(baselinePath));
            }

            if (IsSet(parse, failOn))
            {
                options.FailOn = ParseSeverity(parse.GetValue(failOn)!);
            }

            if (IsSet(parse, minLength))
            {
                options.MinToolDescriptionLength = parse.GetValue(minLength);
            }

            if (IsSet(parse, nested))
            {
                options.CheckNestedParameters = parse.GetValue(nested);
            }

            if (IsSet(parse, strict))
            {
                options.Strict = parse.GetValue(strict);
            }

            if (IsSet(parse, resources))
            {
                options.LintResources = parse.GetValue(resources);
            }

            foreach (var rule in parse.GetValue(rules) ?? [])
            {
                var parts = rule.Split('=', 2, StringSplitOptions.TrimEntries);
                if (parts.Length != 2 || !LintRules.All.Any(r => string.Equals(r.Id, parts[0], StringComparison.OrdinalIgnoreCase)) ||
                    !SeverityNames.Contains(parts[1], StringComparer.OrdinalIgnoreCase))
                {
                    throw new ArgumentException($"Invalid --rule '{rule}'. Use RULE=severity, for example MCPP007=none. Rules: {string.Join(", ", LintRules.All.Select(r => r.Id))}.");
                }

                options.Severities[parts[0]] = ParseSeverity(parts[1]);
            }

            var toolPatterns = parse.GetValue(tool) ?? [];
            foreach (var pattern in toolPatterns)
            {
                options.ToolNameFilters.Add(pattern);
            }

            var (surface, contracts) = await server.CaptureForLintAsync(parse, stderr, options.LintResources, ct).ConfigureAwait(false);
            if (toolPatterns.Length > 0 && !surface.Tools.Any(t => toolPatterns.Any(p => LintSuppression.GlobMatches(p, t.Name))))
            {
                await stderr.WriteLineAsync($"No tools matched --tool filter: {string.Join(", ", toolPatterns)}.").ConfigureAwait(false);
                return ExitCodes.Error;
            }

            var lint = contracts is null ? ToolLinter.Lint(surface, options) : ToolLinter.Lint(surface, contracts, options);
            var artifact = SarifArtifact.Resolve(server.FromFilePath(parse), workingDirectory);
            var sarifText = outputFormat == "sarif" || sarifPath is not null ? lint.ToSarif(artifact) : string.Empty;
            await WriteOutputAsync(
                stdout,
                outputFormat,
                lint.ToReport(),
                outputFormat == "json" ? lint.ToJson(writePath is null && lint.Failed) : string.Empty,
                sarifText).ConfigureAwait(false);
            if (reportPath is not null)
            {
                await WriteFileAtomicAsync(reportPath, lint.ToHtml(), ct).ConfigureAwait(false);
            }

            if (sarifPath is not null)
            {
                await WriteFileAtomicAsync(sarifPath, sarifText, ct).ConfigureAwait(false);
            }

            if (writePath is not null)
            {
                var written = LintBaseline.FromReport(lint);
                await WriteFileAtomicAsync(writePath, written.ToJson(), ct).ConfigureAwait(false);
                var wrote = string.Create(CultureInfo.InvariantCulture, $"Wrote {written.Entries.Count} finding(s) to {PrintableLines(writePath)}");
                await (outputFormat == "text" ? stdout : stderr).WriteLineAsync(wrote).ConfigureAwait(false);
                return ExitCodes.Success;
            }

            return lint.Failed ? ExitCodes.CheckFailed : ExitCodes.Success;
        }));
        return command;
    }

    private static Command BuildConformCommand(TextWriter stdout, TextWriter stderr, ConformRunnerLauncher? launcher)
    {
        var http = new Option<string>("--http")
        {
            Description = "Server to test, over HTTP, for example http://localhost:3000/mcp. Required.",
        };
        var stdio = new Option<string>("--stdio")
        {
            Description = "Not supported: the official conformance suite only tests servers over HTTP. Rejected with a usage error.",
        };
        var output = new Option<string>("--output", "-o")
        {
            Description = "Directory to write checks.json to. Defaults to the current directory. A checks.json already there is left unchanged if this run doesn't produce one.",
            DefaultValueFactory = _ => ".",
        };

        var command = new Command(
            "conform",
            $"Run the official MCP protocol conformance suite ({ConformRunner.PinnedPackage}) against a server over HTTP, mapping its result onto exit 0/1/2 and keeping checks.json as an artifact. A thin wrapper, not a reimplementation: runs the runner's default 'active' suite, which is not the whole spec.");
        command.Options.Add(http);
        command.Options.Add(stdio);
        command.Options.Add(output);
        command.Validators.Add(result =>
        {
            if (result.GetResult(stdio) is not null)
            {
                result.AddError("--stdio is not supported: the official conformance suite only tests servers over HTTP (see https://github.com/modelcontextprotocol/conformance/issues/258 for stdio support status). Pass --http <url> instead.");
                return;
            }

            if (result.GetResult(http) is null)
            {
                result.AddError("conform needs --http <url>.");
                return;
            }

            if (result.GetValue(http) is { } url && ParseHttpUrl(url) is null)
            {
                result.AddError("--http must be an absolute http:// or https:// URL.");
            }
        });
        command.SetAction((parse, ct) => RunGuardedAsync(stderr, async () =>
        {
            var url = ParseHttpUrl(parse.GetValue(http)!)!;
            var outputDir = Path.GetFullPath(parse.GetValue(output)!);
            Directory.CreateDirectory(outputDir);

            var run = launcher ?? ConformRunner.RunOfficialAsync;
            using var work = new ConformWorkingDirectory();
            var exitCode = await run(url, work.Path, ct).ConfigureAwait(false);

            var checksFiles = ConformRunner.CollectChecksJsonFiles(work.Path);
            if (checksFiles.Count == 0)
            {
                await stderr.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"error: {ConformRunner.PinnedPackage} exited {exitCode} but did not produce checks.json. Any checks.json already in {PrintableLines(outputDir)} was left unchanged.")).ConfigureAwait(false);
                return ExitCodes.Error;
            }

            var merged = await ConformRunner.MergeChecksJsonAsync(checksFiles, ct).ConfigureAwait(false);
            var destination = Path.Combine(outputDir, "checks.json");
            await File.WriteAllTextAsync(destination, merged, ct).ConfigureAwait(false);
            await stdout.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Wrote {checksFiles.Count} scenario check(s) to {PrintableLines(destination)}")).ConfigureAwait(false);
            return exitCode == 0 ? ExitCodes.Success : ExitCodes.CheckFailed;
        }));
        return command;
    }

    private static Uri? ParseHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;

    private static bool IsSet<T>(ParseResult parse, Option<T> option) => parse.GetResult(option) is { Implicit: false };

    /// <summary>The config file to use, or null. <c>--config</c> must exist; otherwise the nearest one up to the repository root is used.</summary>
    private static string? ConfigPath(string? explicitPath, bool noConfig, string? workingDirectory)
    {
        if (noConfig)
        {
            return explicitPath is null ? null : throw new ArgumentException("Use either --config or --no-config, not both.");
        }

        if (explicitPath is null)
        {
            return LintConfig.Discover(workingDirectory ?? Directory.GetCurrentDirectory());
        }

        var path = string.IsNullOrWhiteSpace(explicitPath) ? throw new ArgumentException("--config needs a file path.") : Path.GetFullPath(explicitPath);
        return File.Exists(path) ? path : throw new FileNotFoundException($"Config file not found: {path}.");
    }

    internal static LintSeverity ParseSeverity(string value) => value.ToUpperInvariant() switch
    {
        "NONE" => LintSeverity.None,
        "INFO" => LintSeverity.Info,
        "WARNING" => LintSeverity.Warning,
        "ERROR" => LintSeverity.Error,
        _ => throw new ArgumentException($"Unknown severity '{value}'."),
    };

    private static async Task<int> RunGuardedAsync(TextWriter stderr, Func<Task<int>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IOException or UnauthorizedAccessException or HttpRequestException or TimeoutException or ModelContextProtocol.McpException)
        {
            await stderr.WriteLineAsync($"error: {PrintableLines(DescribeWithCauses(ex))}").ConfigureAwait(false);
            return ExitCodes.Error;
        }
        catch (OperationCanceledException)
        {
            await stderr.WriteLineAsync("error: timed out or canceled.").ConfigureAwait(false);
            return ExitCodes.Error;
        }
    }

    /// <summary>
    /// Wrapping exceptions such as "Failed to connect transport." hide the useful part
    /// (for example "No such file or directory"), so append the inner messages.
    /// </summary>
    private static string DescribeWithCauses(Exception ex)
    {
        var messages = new List<string> { ex.Message };
        for (var inner = ex.InnerException; inner is not null && messages.Count < 4; inner = inner.InnerException)
        {
            // The runtime's "A task was canceled." (localized) says nothing the message above doesn't.
            if (inner is not OperationCanceledException && !messages.Any(m => m.Contains(inner.Message, StringComparison.Ordinal)))
            {
                messages.Add(inner.Message);
            }
        }

        AppendMissingExitCode(ex, messages);

        return string.Join(" ", messages.Select(m => m.TrimEnd('.') + "."));
    }

    /// <summary>
    /// The SDK only appends "(exit code: N)" to a stdio server's "process exited unexpectedly" message when the
    /// server also wrote to stderr, even though it always captures the exit code in
    /// <see cref="ClientTransportClosedException.Details"/>. Append it ourselves when the SDK didn't: the exit code
    /// is known somewhere in the exception chain but none of the messages already name it. Also add the signal
    /// number when the exit code follows Unix's convention for a process killed by one.
    /// </summary>
    private static void AppendMissingExitCode(Exception ex, List<string> messages)
    {
        if (messages.Any(m => m.Contains("exit code:", StringComparison.Ordinal)))
        {
            return;
        }

        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is ClientTransportClosedException { Details: StdioClientCompletionDetails { ExitCode: { } exitCode } })
            {
                messages[0] = $"{messages[0].TrimEnd('.')} ({ExitCodeSuffix(exitCode)})";
                return;
            }
        }
    }

    private static string ExitCodeSuffix(int exitCode) =>
        !OperatingSystem.IsWindows() && exitCode is > 128 and <= 128 + 64
            ? $"exit code: {exitCode}, signal: {exitCode - 128}"
            : $"exit code: {exitCode}";

    /// <summary>Error messages can carry server text; keep the line breaks, escape everything else.</summary>
    internal static string PrintableLines(string message) =>
        string.Join('\n', message.ReplaceLineEndings("\n").Split('\n').Select(line => Printable.Text(line, 1000, escapeBackslash: false)));

    /// <summary>Runs a snapshot or baseline parser and, on a <see cref="FormatException"/>, names <paramref name="path"/> in the message so a bad file can be found among several.</summary>
    internal static T ParseFile<T>(string path, Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (FormatException ex)
        {
            throw new FormatException($"{PrintableLines(path)}: {ex.Message}", ex);
        }
    }
}
