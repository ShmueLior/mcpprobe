using System.Collections.Concurrent;
using McpProbe.Cli;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WeatherServer;

namespace McpProbe.Tests;

[Collection(nameof(StdioChildProcessGroup))]
public sealed class CliAuthEnvTests : IDisposable
{
    private readonly List<string> _variables = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var name in _variables)
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    private string SetVariable(string value)
    {
        var name = "MCPPROBE_TEST_AUTH_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, value);
        _variables.Add(name);
        return name;
    }

    private string UnusedVariable()
    {
        var name = "MCPPROBE_TEST_AUTH_" + Guid.NewGuid().ToString("N");
        _variables.Add(name);
        return name;
    }

    private static async Task<(int Exit, string Out, string Err)> RunAsync(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await CliApp.RunAsync(args, stdout, stderr, Ct);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public async Task BearerEnv_SendsTheTokenFromTheEnvironment()
    {
        await using var server = await AuthServer.StartAsync();
        var variable = SetVariable("SECRETTOKEN_BEARER_1");

        var (exit, output, error) = await RunAsync("lint", "--http", server.Url, "--bearer-env", variable, "--timeout", "20");

        Assert.True(exit == 0, error);
        Assert.Contains("No lint findings.", output, StringComparison.Ordinal);
        Assert.Contains("Bearer SECRETTOKEN_BEARER_1", server.SeenAuthorization);
        Assert.DoesNotContain("SECRETTOKEN_BEARER_1", output, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_BEARER_1", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BearerEnv_DoesNotDoubleTheBearerPrefix()
    {
        await using var server = await AuthServer.StartAsync();
        var variable = SetVariable("bearer SECRETTOKEN_BEARER_2");

        var (exit, _, error) = await RunAsync("lint", "--http", server.Url, "--bearer-env", variable, "--timeout", "20");

        Assert.True(exit == 0, error);
        Assert.Contains("bearer SECRETTOKEN_BEARER_2", server.SeenAuthorization);
        Assert.DoesNotContain("Bearer bearer", string.Join("|", server.SeenAuthorization), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HeaderEnv_SendsANamedHeaderFromTheEnvironment()
    {
        await using var server = await AuthServer.StartAsync();
        var variable = SetVariable("SECRETTOKEN_KEY_3");

        var (exit, output, error) = await RunAsync("lint", "--http", server.Url, "--header-env", $"X-Api-Key: {variable}", "--timeout", "20");

        Assert.True(exit == 0, error);
        Assert.Contains("SECRETTOKEN_KEY_3", server.SeenApiKeys);
        Assert.DoesNotContain("SECRETTOKEN_KEY_3", output, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_KEY_3", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BearerEnv_MissingVariable_IsAUsageErrorThatNamesTheVariable()
    {
        var variable = UnusedVariable();
        SetVariable("SECRETTOKEN_OTHER_VAR_6");

        var (exit, output, error) = await RunAsync("lint", "--http", "http://127.0.0.1:1/mcp", "--bearer-env", variable);

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains($"Environment variable '{variable}' for --bearer-env is not set or is empty.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_OTHER_VAR_6", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_OTHER_VAR_6", output, StringComparison.Ordinal);
        Assert.Equal("", output);
    }

    [Fact]
    public async Task HeaderEnv_EmptyVariable_IsAUsageError()
    {
        var variable = SetVariable("   ");

        var (exit, output, error) = await RunAsync("lint", "--http", "http://127.0.0.1:1/mcp", "--header-env", $"X-Api-Key: {variable}");

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains($"Environment variable '{variable}' for --header-env is not set or is empty.", error, StringComparison.Ordinal);
        Assert.Equal("", output);
    }

    [Theory]
    [InlineData("lint", "--stdio", "x")]
    [InlineData("lint", "--from-file", "x.json")]
    public async Task EnvAuthFlags_WithoutHttp_AreAUsageError(string command, string source, string value)
    {
        var variable = SetVariable("SECRETTOKEN_NOHTTP");

        var (exit, _, error) = await RunAsync(command, source, value, "--bearer-env", variable);
        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("--header-env and --bearer-env can only be used with --http.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_NOHTTP", error, StringComparison.Ordinal);

        (exit, _, error) = await RunAsync(command, source, value, "--header-env", $"X-Api-Key: {variable}");
        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("--header-env and --bearer-env can only be used with --http.", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("XApiKey")]
    [InlineData(": VAR")]
    [InlineData("X-Api-Key:")]
    public async Task HeaderEnv_InvalidFormat_IsAUsageError(string value)
    {
        var (exit, _, error) = await RunAsync("lint", "--http", "http://127.0.0.1:1/mcp", "--header-env", value);

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("--header-env", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BearerEnv_InvalidVariableName_IsAUsageError()
    {
        var (exit, _, error) = await RunAsync("lint", "--http", "http://127.0.0.1:1/mcp", "--bearer-env", "BAD=NAME");

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("Invalid environment variable name 'BAD=NAME' for --bearer-env.", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnvBackedHeaders_OverrideATypedHeaderWithTheSameName()
    {
        await using var server = await AuthServer.StartAsync();
        var variable = SetVariable("SECRETTOKEN_WINS_4");

        var (exit, _, error) = await RunAsync(
            "lint", "--http", server.Url, "--header", "Authorization: Bearer typed-loses", "--bearer-env", variable, "--timeout", "20");

        Assert.True(exit == 0, error);
        Assert.Contains("Bearer SECRETTOKEN_WINS_4", server.SeenAuthorization);
        Assert.DoesNotContain("typed-loses", string.Join("|", server.SeenAuthorization), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HeaderEnv_OverridesATypedHeaderWithTheSameName()
    {
        await using var server = await AuthServer.StartAsync();
        var variable = SetVariable("SECRETTOKEN_HEADERENV_WINS_9");

        var (exit, output, error) = await RunAsync(
            "lint", "--http", server.Url, "--header", "X-Api-Key: typed-loses", "--header-env", $"X-Api-Key: {variable}", "--timeout", "20");

        Assert.True(exit == 0, error);
        Assert.Contains("SECRETTOKEN_HEADERENV_WINS_9", server.SeenApiKeys);
        Assert.DoesNotContain("typed-loses", string.Join("|", server.SeenApiKeys), StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_HEADERENV_WINS_9", output, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_HEADERENV_WINS_9", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BearerEnv_WinsOverHeaderEnvForAuthorization()
    {
        await using var server = await AuthServer.StartAsync();
        var headerVariable = SetVariable("Bearer SECRETTOKEN_HEADERENV_LOSES");
        var bearerVariable = SetVariable("SECRETTOKEN_BEARER_WINS_5");

        var (exit, _, error) = await RunAsync(
            "lint", "--http", server.Url, "--header-env", $"Authorization: {headerVariable}", "--bearer-env", bearerVariable, "--timeout", "20");

        Assert.True(exit == 0, error);
        Assert.Contains("Bearer SECRETTOKEN_BEARER_WINS_5", server.SeenAuthorization);
        Assert.DoesNotContain("SECRETTOKEN_HEADERENV_LOSES", string.Join("|", server.SeenAuthorization), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unauthorized_WithBearerEnv_SaysTheCredentialsWereRejectedAndDoesNotPrintTheToken()
    {
        await using var stub = await StartRejectingStubAsync();
        var variable = SetVariable("SECRETTOKEN_WRONG_7");

        var (exit, output, error) = await RunAsync("lint", "--http", stub.Url, "--bearer-env", variable, "--timeout", "20");

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("401 Unauthorized", error, StringComparison.Ordinal);
        Assert.Contains("The credentials were rejected.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_WRONG_7", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_WRONG_7", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unauthorized_WithHeaderEnv_SaysTheCredentialsWereRejectedAndDoesNotPrintTheToken()
    {
        await using var stub = await StartRejectingStubAsync();
        var variable = SetVariable("SECRETTOKEN_WRONG_8");

        var (exit, output, error) = await RunAsync("lint", "--http", stub.Url, "--header-env", $"Authorization: {variable}", "--timeout", "20");

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("The credentials were rejected.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_WRONG_8", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTOKEN_WRONG_8", output, StringComparison.Ordinal);
    }

    private static async Task<Stub> StartRejectingStubAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.MapFallback(new RequestDelegate(context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }));
        await app.StartAsync(Ct);
        return new Stub(app, app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/mcp");
    }

    private sealed class Stub(WebApplication app, string url) : IAsyncDisposable
    {
        public string Url { get; } = url;

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    private sealed class AuthServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private AuthServer(WebApplication app, string url)
        {
            _app = app;
            Url = url;
        }

        public string Url { get; }

        public ConcurrentBag<string> SeenAuthorization { get; } = [];

        public ConcurrentBag<string> SeenApiKeys { get; } = [];

        public static async Task<AuthServer> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Services.AddMcpServer().WithHttpTransport().WithWeatherFeatures();
            var app = builder.Build();
            AuthServer? server = null;
            app.Use(async (context, next) =>
            {
                var authorization = context.Request.Headers.Authorization.ToString();
                var apiKey = context.Request.Headers["X-Api-Key"].ToString();
                if (authorization.Length > 0)
                {
                    server!.SeenAuthorization.Add(authorization);
                }

                if (apiKey.Length > 0)
                {
                    server!.SeenApiKeys.Add(apiKey);
                }

                var authorized = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || apiKey.Length > 0;
                if (!authorized)
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                await next(context);
            });
            app.MapMcp("/mcp");
            await app.StartAsync(Ct);
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            server = new AuthServer(app, address + "/mcp");
            return server;
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }
}
