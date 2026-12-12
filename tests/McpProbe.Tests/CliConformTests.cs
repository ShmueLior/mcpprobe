using McpProbe.Cli;
using McpProbe.Tests.TestSupport;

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

    /// <summary>Writes checks.json under the official runner's own results/server-&lt;scenario&gt;-&lt;timestamp&gt;/ layout, as a fake launcher would.</summary>
    private static void WriteChecksJson(string workingDirectory, string content)
    {
        var resultsDir = Path.Combine(workingDirectory, "results", $"server-fake-{DateTime.UtcNow.Ticks}");
        Directory.CreateDirectory(resultsDir);
        File.WriteAllText(Path.Combine(resultsDir, "checks.json"), content);
    }

    [Fact]
    public async Task Conform_RunnerExitsZeroWithChecksJson_ExitsZeroAndCopiesChecksJson()
    {
        ConformRunnerLauncher launcher = (_, workingDirectory, _) =>
        {
            WriteChecksJson(workingDirectory, """[{"id":"server-initialize","status":"pass"}]""");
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
    public async Task Conform_RunnerExitsNonZeroWithChecksJson_ExitsOneAndStillCopiesChecksJson()
    {
        ConformRunnerLauncher launcher = (_, workingDirectory, _) =>
        {
            WriteChecksJson(workingDirectory, """[{"id":"server-initialize","status":"fail"}]""");
            return Task.FromResult(1);
        };

        var (exit, _, _) = await RunAsync(launcher, "conform", "--http", "http://localhost:3000/mcp", "--output", _dir.Path);

        Assert.Equal(ExitCodes.CheckFailed, exit);
        Assert.Contains("\"status\":\"fail\"", File.ReadAllText(_dir.File("checks.json")), StringComparison.Ordinal);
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
    public void FindChecksJson_NoResultsDirectory_ReturnsNull()
    {
        using var dir = new TempDirectory();

        Assert.Null(ConformRunner.FindChecksJson(dir.Path));
    }

    [Fact]
    public void FindChecksJson_FindsItUnderResultsServerDirectory()
    {
        using var dir = new TempDirectory();
        WriteChecksJson(dir.Path, "{}");

        var found = ConformRunner.FindChecksJson(dir.Path);

        Assert.NotNull(found);
        Assert.Equal("checks.json", Path.GetFileName(found));
    }
}
