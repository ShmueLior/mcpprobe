using McpProbe.Cli;
using McpProbe.Tests.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WeatherServer;

namespace McpProbe.Tests;

public sealed class CliConformTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private static async Task<(int Exit, string Out, string Err)> RunAsync(ConformRunnerLauncher? launcher, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await CliApp.RunAsync(args, stdout, stderr, workingDirectory: null, launcher, TestContext.Current.CancellationToken);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>
    /// Writes a scenario's checks.json under the official runner's own -o layout
    /// (results/server-&lt;scenario&gt;-&lt;timestamp&gt;/checks.json, one JSON array per scenario), as a fake launcher would.
    /// </summary>
    private static void WriteScenarioChecksJson(string workingDirectory, string scenario, string jsonArray)
    {
        var resultsDir = Path.Combine(workingDirectory, "results", $"server-{scenario}-{DateTime.UtcNow.Ticks}");
        Directory.CreateDirectory(resultsDir);
        File.WriteAllText(Path.Combine(resultsDir, "checks.json"), jsonArray);
    }

    [Fact]
    public async Task Conform_RunnerExitsZeroWithChecksJson_ExitsZeroAndWritesChecksJson()
    {
        ConformRunnerLauncher launcher = (_, workingDirectory, _) =>
        {
            WriteScenarioChecksJson(workingDirectory, "initialize", """[{"id":"server-initialize","status":"pass"}]""");
            return Task.FromResult(0);
        };

        var (exit, output, error) = await RunAsync(launcher, "conform", "--http", "http://localhost:3000/mcp", "--output", _dir.Path);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("Wrote", output, StringComparison.Ordinal);
        Assert.Empty(error);
        var checksPath = _dir.File("checks.json");
        Assert.True(File.Exists(checksPath));
        Assert.Contains("server-initialize", File.ReadAllText(checksPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conform_RunnerExitsNonZeroWithChecksJson_ExitsOneAndStillWritesChecksJson()
    {
        ConformRunnerLauncher launcher = (_, workingDirectory, _) =>
        {
            WriteScenarioChecksJson(workingDirectory, "initialize", """[{"id":"server-initialize","status":"fail"}]""");
            return Task.FromResult(1);
        };

        var (exit, _, _) = await RunAsync(launcher, "conform", "--http", "http://localhost:3000/mcp", "--output", _dir.Path);

        Assert.Equal(ExitCodes.CheckFailed, exit);
        Assert.Contains("\"status\": \"fail\"", File.ReadAllText(_dir.File("checks.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conform_MultipleScenarios_MergesEveryChecksJsonIntoOneArray()
    {
        ConformRunnerLauncher launcher = (_, workingDirectory, _) =>
        {
            WriteScenarioChecksJson(workingDirectory, "initialize", """[{"id":"server-initialize","status":"pass"}]""");
            WriteScenarioChecksJson(workingDirectory, "tools-list", """[{"id":"tools-list","status":"pass"},{"id":"tools-list-schema","status":"fail"}]""");
            return Task.FromResult(1);
        };

        var (exit, output, _) = await RunAsync(launcher, "conform", "--http", "http://localhost:3000/mcp", "--output", _dir.Path);

        Assert.Equal(ExitCodes.CheckFailed, exit);
        Assert.Contains("Wrote 2 scenario check(s)", output, StringComparison.Ordinal);
        var merged = File.ReadAllText(_dir.File("checks.json"));
        Assert.Contains("server-initialize", merged, StringComparison.Ordinal);
        Assert.Contains("tools-list-schema", merged, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conform_RunnerExitsZeroButProducesNoChecksJson_ExitsTwoNotSilentSuccess()
    {
        ConformRunnerLauncher launcher = (_, _, _) => Task.FromResult(0);

        var (exit, _, error) = await RunAsync(launcher, "conform", "--http", "http://localhost:3000/mcp", "--output", _dir.Path);

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("did not produce checks.json", error, StringComparison.Ordinal);
        Assert.False(File.Exists(_dir.File("checks.json")));
    }

    [Fact]
    public async Task Conform_NoChecksJsonProduced_PreservesAPreviouslyWrittenChecksJson()
    {
        var checksPath = _dir.File("checks.json");
        File.WriteAllText(checksPath, "previous-run-artifact");
        ConformRunnerLauncher launcher = (_, _, _) => Task.FromResult(0);

        var (exit, _, _) = await RunAsync(launcher, "conform", "--http", "http://localhost:3000/mcp", "--output", _dir.Path);

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Equal("previous-run-artifact", File.ReadAllText(checksPath));
    }

    [Fact]
    public async Task Conform_MissingNpx_ExitsTwoAndNamesThePin()
    {
        ConformRunnerLauncher launcher = (_, _, _) =>
            throw new FileNotFoundException($"npx not found on PATH. mcpprobe conform requires Node.js with npx on PATH to run {ConformRunner.PinnedPackage}.");

        var (exit, _, error) = await RunAsync(launcher, "conform", "--http", "http://localhost:3000/mcp", "--output", _dir.Path);

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains(ConformRunner.PinnedPackage, error, StringComparison.Ordinal);
        Assert.Contains("npx", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conform_Stdio_IsUsageErrorNamingHttpOnly()
    {
        var (exit, _, error) = await RunAsync(launcher: null, "conform", "--stdio", "dotnet run --project src/MyServer");

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("--stdio is not supported", error, StringComparison.Ordinal);
        Assert.Contains("HTTP", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conform_MissingHttp_IsUsageError()
    {
        var (exit, _, error) = await RunAsync(launcher: null, "conform");

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("--http", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conform_MalformedHttpUrl_IsUsageError()
    {
        var (exit, _, error) = await RunAsync(launcher: null, "conform", "--http", "not-a-url");

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("--http must be an absolute", error, StringComparison.Ordinal);
    }

    [Fact]
    public void FindNpx_NoMatchInAnyPathDirectory_ReturnsNull()
    {
        using var empty = new TempDirectory();

        Assert.Null(ConformRunner.FindNpx(empty.Path));
    }

    [Fact]
    public void FindNpx_FindsItInAPathDirectory()
    {
        using var dir = new TempDirectory();
        var fileName = OperatingSystem.IsWindows() ? "npx.cmd" : "npx";
        File.WriteAllText(Path.Combine(dir.Path, fileName), "#!/bin/sh");

        var found = ConformRunner.FindNpx(dir.Path);

        Assert.Equal(Path.Combine(dir.Path, fileName), found);
    }

    [Fact]
    public void CollectChecksJsonFiles_NoResultsDirectory_ReturnsEmpty()
    {
        using var dir = new TempDirectory();

        Assert.Empty(ConformRunner.CollectChecksJsonFiles(dir.Path));
    }

    [Fact]
    public void CollectChecksJsonFiles_FindsEveryScenarioUnderResults()
    {
        using var dir = new TempDirectory();
        WriteScenarioChecksJson(dir.Path, "initialize", "[]");
        WriteScenarioChecksJson(dir.Path, "tools-list", "[]");

        var found = ConformRunner.CollectChecksJsonFiles(dir.Path);

        Assert.Equal(2, found.Count);
        Assert.All(found, f => Assert.Equal("checks.json", Path.GetFileName(f)));
    }

    [Fact]
    public async Task MergeChecksJsonAsync_ConcatenatesEachFilesArrayInOrder()
    {
        using var dir = new TempDirectory();
        var first = dir.File("a.json");
        var second = dir.File("b.json");
        File.WriteAllText(first, """[{"id":"a"}]""");
        File.WriteAllText(second, """[{"id":"b1"},{"id":"b2"}]""");

        var merged = await ConformRunner.MergeChecksJsonAsync([first, second], TestContext.Current.CancellationToken);

        Assert.Contains("\"id\": \"a\"", merged, StringComparison.Ordinal);
        Assert.Contains("\"id\": \"b1\"", merged, StringComparison.Ordinal);
        Assert.Contains("\"id\": \"b2\"", merged, StringComparison.Ordinal);
    }

    /// <summary>
    /// Runs the real pinned npx runner (no fake launcher) against a real local HTTP MCP server, end to end,
    /// through the exact argument list and -o output layout <see cref="ConformRunner.RunOfficialAsync"/> uses.
    /// Opt-in: needs a live npm install, so it's skipped unless MCPPROBE_CONFORM_LIVE=1 is set.
    /// </summary>
    [Fact]
    public async Task Conform_LiveRun_AgainstARealHttpServer_WritesAMergedChecksJson()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MCPPROBE_CONFORM_LIVE") == "1", "Opt-in live test; set MCPPROBE_CONFORM_LIVE=1 to run it.");

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddMcpServer().WithHttpTransport().WithWeatherFeatures();
        var app = builder.Build();
        app.MapMcp("/mcp");
        await app.StartAsync(TestContext.Current.CancellationToken);
        await using (app)
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

            var (exit, output, error) = await RunAsync(launcher: null, "conform", "--http", address + "/mcp", "--output", _dir.Path);

            // The sample weather server is tools/prompts/resources only, so most of the active suite's ~30
            // scenarios fail (no logging, elicitation, sampling, etc.) - a real exit 1, not 0 or a crash.
            Assert.Equal(ExitCodes.CheckFailed, exit);
            Assert.Contains("Wrote", output, StringComparison.Ordinal);
            var checksPath = _dir.File("checks.json");
            Assert.True(File.Exists(checksPath), error);
            var merged = File.ReadAllText(checksPath);
            Assert.Contains("\"id\": \"tools-list\"", merged, StringComparison.Ordinal);
            Assert.Contains("\"id\": \"server-initialize\"", merged, StringComparison.Ordinal);
        }
    }
}
