using McpProbe.Cli;
using McpProbe.Linting;
using McpProbe.Tests.TestSupport;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

[Collection(nameof(StdioChildProcessGroup))]
public sealed class CliLintBaselineTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public CliLintBaselineTests() => Directory.CreateDirectory(_dir.File(".git"));

    public void Dispose() => _dir.Dispose();

    private string Write(string name, string content)
    {
        var path = _dir.File(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    // 21 snake_case tools and 20 camelCase offenders, like a large server with a deliberate legacy convention.
    private string Server(params string[] extra) => Write("tools.json", Surface(
        [.. Enumerable.Range(0, 21).Select(i => Tool($"get_item_{i:00}")), .. Enumerable.Range(0, 20).Select(i => Tool($"getThing{i:00}")), .. extra.Select(n => Tool(n))]).ToJson());

    private async Task<(int Exit, string Out, string Err)> LintAsync(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await CliApp.RunAsync(["lint", .. args], stdout, stderr, _dir.Path, TestContext.Current.CancellationToken);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public async Task WriteBaseline_ExitsZero_ThenOnlyNewFindingsFail()
    {
        var server = Server();
        var baseline = _dir.File(Path.Combine("ci", "mcpprobe-lint-baseline.json"));
        var (exit, _, _) = await LintAsync("--from-file", server);
        Assert.Equal(1, exit);

        (exit, var output, var error) = await LintAsync("--from-file", server, "--write-baseline", baseline);
        Assert.Equal((0, ""), (exit, error));
        Assert.EndsWith($"Wrote 20 finding(s) to {baseline}", output.TrimEnd(), StringComparison.Ordinal);
        var written = File.ReadAllText(baseline);
        Assert.Equal(written, LintBaseline.Parse(written).ToJson());
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(baseline)!, "*.tmp"));

        (exit, output, _) = await LintAsync("--from-file", server, "--baseline", baseline);
        Assert.Equal((0, "No lint findings. (Hidden: 20 baselined.)"), (exit, output.TrimEnd()));

        (exit, output, _) = await LintAsync("--from-file", Server("get_item_new", "getNew"), "--baseline", baseline);
        Assert.Equal(1, exit);
        Assert.StartsWith("1 lint finding(s): 0 error, 1 warning, 0 info.\n  warning MCPP005 getNew: ", output, StringComparison.Ordinal);
        Assert.Contains("\nHidden: 20 baselined.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteBaseline_RefreshDropsStaleEntries()
    {
        var baseline = Write("b.json", """{"formatVersion":1,"findings":[{"rule":"MCPP005","tool":"gone"}]}""");
        var server = Server();

        var (exit, output, _) = await LintAsync("--from-file", server, "--baseline", baseline, "--fail-on", "none");
        Assert.Equal(0, exit);
        Assert.Contains("\nBaseline: 1 entry no longer matches. Run lint with --write-baseline to refresh.\n  MCPP005 gone", output, StringComparison.Ordinal);

        await LintAsync("--from-file", server, "--write-baseline", baseline);
        Assert.DoesNotContain("gone", File.ReadAllText(baseline), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigBaseline_ResolvesAgainstTheConfigFolder_AndTheFlagWins()
    {
        var server = Server();
        var config = Write(Path.Combine("lintcfg", "mcpprobe.json"), """{"lint":{"baseline":"accepted.json"}}""");
        await LintAsync("--from-file", server, "--config", config, "--write-baseline", _dir.File(Path.Combine("lintcfg", "accepted.json")));

        var (exit, output, _) = await LintAsync("--from-file", server, "--config", config);
        Assert.Equal((0, "No lint findings. (Hidden: 20 baselined.)"), (exit, output.TrimEnd()));

        var empty = Write("empty.json", """{"formatVersion":1,"findings":[]}""");
        (exit, output, _) = await LintAsync("--from-file", server, "--config", config, "--baseline", empty);
        Assert.Equal(1, exit);
        Assert.StartsWith("20 lint finding(s)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteBaseline_IgnoresTheConfigBaseline_EvenWhenItDoesNotExistYet()
    {
        var server = Server();
        var config = Write("mcpprobe.json", """{"lint":{"baseline":"mcpprobe-lint-baseline.json","ignore":[{"tool":"getThing0*"}]}}""");

        var (exit, output, _) = await LintAsync("--from-file", server, "--write-baseline", _dir.File("mcpprobe-lint-baseline.json"));

        Assert.Equal(0, exit);
        Assert.Contains("Wrote 10 finding(s)", output, StringComparison.Ordinal);
        Assert.Equal((0, "No lint findings. (Hidden: 10 baselined, 10 ignored.)"), await ExitAndOut(LintAsync("--from-file", server, "--config", config)));
    }

    private static async Task<(int, string)> ExitAndOut(Task<(int Exit, string Out, string Err)> run)
    {
        var (exit, output, _) = await run;
        return (exit, output.TrimEnd());
    }

    [Fact]
    public async Task BaselineErrors_ExitTwoBeforeConnecting_AndWriteNoReport()
    {
        var report = _dir.File("lint.html");
        var missing = _dir.File("missing.json");

        var (exit, output, error) = await LintAsync("--stdio", "does-not-exist-mcpprobe", "--baseline", missing, "--report", report);
        Assert.Equal((2, ""), (exit, output));
        Assert.Equal($"Lint baseline not found: {missing}. Create it with 'mcpprobe lint --write-baseline <path>'.", error.TrimEnd());

        var bad = Write("bad.json", """{"findings":[]}""");
        (exit, _, error) = await LintAsync("--stdio", "does-not-exist-mcpprobe", "--baseline", bad, "--report", report);
        Assert.Equal(2, exit);
        Assert.Contains(bad, error, StringComparison.Ordinal);
        Assert.Contains("has no 'formatVersion'", error, StringComparison.Ordinal);

        var notJson = Write("notjson.json", "nope");
        (exit, _, error) = await LintAsync("--stdio", "does-not-exist-mcpprobe", "--baseline", notJson, "--report", report);
        Assert.Equal(2, exit);
        Assert.Contains(notJson, error, StringComparison.Ordinal);
        Assert.Contains("not valid JSON", error, StringComparison.Ordinal);

        // A tool-surface snapshot (no 'findings' array) passed where a lint baseline is expected.
        var wrongKind = Write("snapshot.json", """{"formatVersion":1,"tools":[]}""");
        (exit, _, error) = await LintAsync("--stdio", "does-not-exist-mcpprobe", "--baseline", wrongKind, "--report", report);
        Assert.Equal(2, exit);
        Assert.Contains(wrongKind, error, StringComparison.Ordinal);
        Assert.Contains("has no 'findings' array", error, StringComparison.Ordinal);

        (exit, _, error) = await LintAsync("--stdio", "does-not-exist-mcpprobe", "--baseline", bad, "--write-baseline", missing);
        Assert.Equal(2, exit);
        Assert.Contains("Use either --baseline or --write-baseline, not both.", error, StringComparison.Ordinal);

        (exit, _, error) = await LintAsync("--stdio", "does-not-exist-mcpprobe", "--write-baseline", " ");
        Assert.Equal(2, exit);
        Assert.Contains("--write-baseline needs a file path.", error, StringComparison.Ordinal);

        Write("mcpprobe.json", """{"lint":{"baseline":"nope.json"}}""");
        (exit, _, error) = await LintAsync("--stdio", "does-not-exist-mcpprobe");
        Assert.Equal(2, exit);
        Assert.Contains($"Lint baseline not found: {_dir.File("nope.json")}.", error, StringComparison.Ordinal);

        Assert.False(File.Exists(report));
        Assert.False(File.Exists(missing));
    }

    [Fact]
    public async Task Baseline_WithReport_ShowsHiddenCountInHtml()
    {
        var server = Server();
        var baseline = _dir.File("b.json");
        await LintAsync("--from-file", server, "--write-baseline", baseline);
        var report = _dir.File(Path.Combine("out", "lint.html"));

        var (exit, _, _) = await LintAsync("--from-file", server, "--baseline", baseline, "--report", report);

        Assert.Equal(0, exit);
        Assert.Contains("No lint findings. (Hidden: 20 baselined.)", File.ReadAllText(report), StringComparison.Ordinal);
    }
}
