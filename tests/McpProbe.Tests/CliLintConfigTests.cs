using System.Globalization;
using McpProbe.Cli;
using McpProbe.Snapshots;
using McpProbe.Tests.TestSupport;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class CliLintConfigTests : IDisposable
{
    private const string Undescribed = """{"type":"object","properties":{"city":{"type":"string"}}}""";

    private readonly TempDirectory _dir = new();

    public CliLintConfigTests() => Directory.CreateDirectory(_dir.File(".git"));

    public void Dispose() => _dir.Dispose();

    private string Write(string name, string content)
    {
        var path = _dir.File(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string Surface(params ModelContextProtocol.Protocol.Tool[] tools) => Write("tools.json", SchemaTools.Surface(tools).ToJson());

    private async Task<(int Exit, string Out, string Err)> LintAsync(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await CliApp.RunAsync(["lint", .. args], stdout, stderr, _dir.Path, TestContext.Current.CancellationToken);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public async Task NoConfig_KeepsStdoutStderrAndExitCodesExactlyAsBefore()
    {
        var passing = Surface(Tool("search"));
        var (exit, output, error) = await LintAsync("--from-file", passing);
        Assert.Equal((0, "No lint findings.", ""), (exit, output.TrimEnd(), error));

        var failing = Write("failing.json", SchemaTools.Surface(Tool("search", description: "Short.")).ToJson());
        (exit, output, error) = await LintAsync("--from-file", failing);
        Assert.Equal(1, exit);
        Assert.StartsWith("1 lint finding(s): 0 error, 1 warning, 0 info.\n  warning MCPP002 search: ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Hidden", output, StringComparison.Ordinal);
        Assert.Equal("", error);
    }

    [Fact]
    public async Task Discovery_UsesTheNearestFileFromTheWorkingDirectoryAndSaysSoOnStderr()
    {
        var config = Write("mcpprobe.json", """{"lint":{"ignore":[{"rule":"MCPP003"}]}}""");
        var file = Surface(Tool("search", Undescribed));

        var (exit, output, error) = await LintAsync("--from-file", file);

        Assert.Equal(0, exit);
        Assert.Equal("No lint findings. (Hidden: 1 ignored.)", output.TrimEnd());
        Assert.Equal($"Using config {config}.", error.TrimEnd());
    }

    [Fact]
    public async Task Discovery_WalksUpFromASubfolder_ButNotPastTheRepositoryRoot()
    {
        var outer = new TempDirectory();
        try
        {
            File.WriteAllText(outer.File("mcpprobe.json"), """{"lint":{"failOn":"none"}}""");
            var repo = Path.Combine(outer.Path, "repo");
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            var sub = Path.Combine(repo, "src", "server");
            Directory.CreateDirectory(sub);
            var file = Path.Combine(repo, "tools.json");
            File.WriteAllText(file, SchemaTools.Surface(Tool("search", description: "Short.")).ToJson());
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var outside = await CliApp.RunAsync(["lint", "--from-file", file], stdout, stderr, sub, TestContext.Current.CancellationToken);
            Assert.Equal(1, outside);
            Assert.Equal("", stderr.ToString());

            File.WriteAllText(Path.Combine(repo, "mcpprobe.json"), """{"lint":{"failOn":"none"}}""");
            var inside = await CliApp.RunAsync(["lint", "--from-file", file], stdout, stderr, sub, TestContext.Current.CancellationToken);
            Assert.Equal(0, inside);
            Assert.Contains("Using config", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            outer.Dispose();
        }
    }

    [Fact]
    public async Task ConfigFlag_UsesThatFileAndNeedsItToExist()
    {
        Write("mcpprobe.json", """{"lint":{"failOn":"none"}}""");
        var other = Write("ci/lint.json", """{"lint":{"ignore":[{"rule":"MCPP003"}]}}""");
        var file = Surface(Tool("search", Undescribed));

        var (exit, output, error) = await LintAsync("--from-file", file, "--config", other);
        Assert.Equal((0, $"Using config {other}."), (exit, error.TrimEnd()));
        Assert.Contains("(Hidden: 1 ignored.)", output, StringComparison.Ordinal);

        var missing = _dir.File("nope.json");
        (exit, output, error) = await LintAsync("--from-file", file, "--config", missing);
        Assert.Equal(2, exit);
        Assert.Contains($"error: Config file not found: {missing}.", error, StringComparison.Ordinal);
        Assert.Equal("", output);
    }

    [Fact]
    public async Task NoConfigFlag_SkipsDiscovery_AndConflictsWithConfig()
    {
        var config = Write("mcpprobe.json", """{"lint":{"failOn":"none"}}""");
        var file = Surface(Tool("search", description: "Short."));

        Assert.Equal(0, (await LintAsync("--from-file", file)).Exit);
        var skipped = await LintAsync("--from-file", file, "--no-config");
        Assert.Equal((1, ""), (skipped.Exit, skipped.Err));

        var both = await LintAsync("--from-file", file, "--no-config", "--config", config);
        Assert.Equal(2, both.Exit);
        Assert.Contains("Use either --config or --no-config", both.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Precedence_EachFlagOverridesTheFile_AndAFlagLeftAloneDoesNot()
    {
        // Each case: a file that changes the result away from the default, a flag that changes it back.
        var short1 = Surface(Tool("search", description: "Short."));
        var nested = Write("nested.json", SchemaTools.Surface(Tool("search", """{"type":"object","properties":{"home":{"type":"object","description":"Home.","properties":{"zip":{"type":"string"}}}}}""")).ToJson());
        var portability = Write("portability.json", SchemaTools.Surface(Tool("search", """{"type":"object","properties":{"x":true}}""")).ToJson());

        // failOn: file none passes, --fail-on warning fails again.
        Write("mcpprobe.json", """{"lint":{"failOn":"none"}}""");
        Assert.Equal(0, (await LintAsync("--from-file", short1)).Exit);
        Assert.Equal(1, (await LintAsync("--from-file", short1, "--fail-on", "warning")).Exit);

        // failOn default: a file saying error must not be overridden by the flag's default of warning.
        Write("mcpprobe.json", """{"lint":{"failOn":"error"}}""");
        Assert.Equal(0, (await LintAsync("--from-file", short1)).Exit);

        // minDescriptionLength.
        Write("mcpprobe.json", """{"lint":{"minDescriptionLength":3,"minDescriptionWords":0}}""");
        Assert.Equal(0, (await LintAsync("--from-file", short1)).Exit);
        Assert.Equal(1, (await LintAsync("--from-file", short1, "--min-description-length", "20")).Exit);

        // nested: file on finds MCPP003, --nested false turns it off, --nested alone works without the file.
        Write("mcpprobe.json", """{"lint":{"nested":true}}""");
        Assert.Equal(1, (await LintAsync("--from-file", nested)).Exit);
        Assert.Equal(0, (await LintAsync("--from-file", nested, "--nested", "false")).Exit);

        // strict.
        Write("mcpprobe.json", """{"lint":{"strict":true,"failOn":"none"}}""");
        Assert.Equal(1, (await LintAsync("--from-file", portability)).Exit);
        Assert.Equal(0, (await LintAsync("--from-file", portability, "--strict", "false")).Exit);
        Write("mcpprobe.json", """{"lint":{"strict":false,"failOn":"none"}}""");
        Assert.Equal(1, (await LintAsync("--from-file", portability, "--strict")).Exit);
    }

    [Fact]
    public async Task Precedence_RulesMergePerRuleId()
    {
        Write("mcpprobe.json", """{"lint":{"rules":{"MCPP002":"none","MCPP007":"error"}}}""");
        var file = Surface(Tool("search", """{"type":"object","properties":{"data":{"type":"string","description":"The data to look at."}}}""", description: "Short."));

        var fromFile = await LintAsync("--from-file", file);
        Assert.Equal(1, fromFile.Exit);
        Assert.Contains("error MCPP007 search.data", fromFile.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("MCPP002", fromFile.Out, StringComparison.Ordinal);

        // The flag changes MCPP007 only; the file's MCPP002=none stays.
        var merged = await LintAsync("--from-file", file, "--rule", "MCPP007=info", "--fail-on", "error");
        Assert.Equal(0, merged.Exit);
        Assert.Contains("info MCPP007 search.data", merged.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("MCPP002", merged.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ignore_TurnsAFailingRunIntoAPassingOne_AndNewFindingsStillFail()
    {
        Write("mcpprobe.json", """{"lint":{"ignore":[{"rule":"MCPP002","tool":"legacy_*","reason":"old"}]}}""");
        var tools = new[] { Tool("legacy_a", description: "Short."), Tool("legacy_b", description: "Short.") };

        var legacy = await LintAsync("--from-file", Surface(tools));
        Assert.Equal(0, legacy.Exit);
        Assert.Equal("No lint findings. (Hidden: 2 ignored.)", legacy.Out.TrimEnd());

        var added = await LintAsync("--from-file", Surface([.. tools, Tool("fresh", description: "Short.")]));
        Assert.Equal(1, added.Exit);
        Assert.Contains("1 lint finding(s)", added.Out, StringComparison.Ordinal);
        Assert.Contains("MCPP002 fresh", added.Out, StringComparison.Ordinal);
        Assert.Contains("Hidden: 2 ignored.", added.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ignore_LargeServerWithADeliberateNamingConvention()
    {
        // 20 tools follow "ns_resource_verb-noun" on purpose, 20 are plain snake_case.
        var plain = Enumerable.Range(0, 20).Select(i => Tool($"get_item_{i}"));
        var convention = Enumerable.Range(0, 20).Select(i => Tool($"sql_server_firewall-rule_{i}"));
        var all = plain.Concat(convention).ToArray();

        var before = await LintAsync("--from-file", Surface(all), "--no-config");
        Assert.Equal(1, before.Exit);

        Write("mcpprobe.json", """{"lint":{"ignore":[{"rule":"MCPP005","tool":"sql_*","reason":"ns_resource_verb-noun"}]}}""");
        var after = await LintAsync("--from-file", Surface(all));
        Assert.Equal(0, after.Exit);
        Assert.StartsWith("No lint findings. (Hidden: ", after.Out, StringComparison.Ordinal);

        var next = await LintAsync("--from-file", Surface([.. all, Tool("getNewThing")]));
        Assert.Equal(1, next.Exit);
        Assert.Contains("1 lint finding(s)", next.Out, StringComparison.Ordinal);
        Assert.Contains("getNewThing", next.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnusedIgnoreEntries_AreReportedButNeverFailTheRun()
    {
        Write("mcpprobe.json", """{"lint":{"ignore":[{"rule":"MCPP005","tool":"gone_*"}]}}""");

        var (exit, output, _) = await LintAsync("--from-file", Surface(Tool("search")));

        Assert.Equal(0, exit);
        Assert.Equal("No lint findings.\nUnused ignore entries (they matched no finding):\n  rule MCPP005, tool gone_*", output.TrimEnd().ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("""{"lint":{"strict":"yes"}}""", "mcpprobe.json: lint.strict: expected true or false.")]
    [InlineData("""{"lint":{"rules":{"MCPP099":"none"}}}""", "mcpprobe.json: lint.rules: unknown rule 'MCPP099'. Rules: MCPP001")]
    [InlineData("""{"lint":{"ignore":[{"parameter":"x"}]}}""", "needs a 'rule' or a 'tool'")]
    [InlineData("""{"lint": {""", "not valid JSON")]
    [InlineData("""{"server":{"stdio":"rm -rf /"}}""", "unknown key 'server'")]
    public async Task InvalidConfig_ExitsTwoBeforeConnecting_AndWritesNoReport(string content, string expected)
    {
        Write("mcpprobe.json", content);
        var report = _dir.File("lint.html");

        // The server option points at a command that would fail loudly if lint got as far as connecting.
        var (exit, output, error) = await LintAsync("--stdio", "definitely-not-a-real-command-mcpprobe", "--report", report);

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.Contains($"error: ", error, StringComparison.Ordinal);
        Assert.Contains(expected, error, StringComparison.Ordinal);
        Assert.DoesNotContain("definitely-not-a-real-command", error, StringComparison.Ordinal);
        Assert.False(File.Exists(report));
    }

    [Fact]
    public async Task Report_IsWrittenWithTheHiddenCountOnExitZeroAndOne()
    {
        Write("mcpprobe.json", """{"lint":{"ignore":[{"rule":"MCPP003","tool":"a"}]}}""");
        var report = _dir.File("out/lint.html");

        Assert.Equal(0, (await LintAsync("--from-file", Surface(Tool("a", Undescribed)), "--report", report)).Exit);
        Assert.Contains("No lint findings. (Hidden: 1 ignored.)", File.ReadAllText(report), StringComparison.Ordinal);

        Assert.Equal(1, (await LintAsync("--from-file", Surface(Tool("a", Undescribed), Tool("b", Undescribed)), "--report", report)).Exit);
        Assert.Contains("Hidden: 1 ignored. Fails on: warning.", File.ReadAllText(report), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigInAWorktreeStyleRepository_DotGitFile()
    {
        Directory.Delete(_dir.File(".git"));
        File.WriteAllText(_dir.File(".git"), "gitdir: ../elsewhere");
        Write("mcpprobe.json", """{"lint":{"failOn":"none"}}""");
        Directory.CreateDirectory(_dir.File("src"));
        var file = Surface(Tool("search", description: "Short."));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = await CliApp.RunAsync(["lint", "--from-file", file], stdout, stderr, _dir.File("src"), TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public async Task Config_IsCultureIndependent(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(culture);
        try
        {
            // Lowercase ids and "INFO"/"ERROR" would break under a culture-sensitive ToUpper (Turkish dotless i).
            Write("mcpprobe.json", """{"lint":{"failOn":"ERROR","rules":{"mcpp007":"info"},"ignore":[{"rule":"mcpp003","tool":"tool_i*"}]}}""");
            var file = Surface(Tool("tool_item", Undescribed), Tool("tool_other", Undescribed));

            var (exit, output, _) = await LintAsync("--from-file", file);

            Assert.Equal(0, exit);
            Assert.Contains("Hidden: 1 ignored.", output, StringComparison.Ordinal);
            Assert.Contains("warning MCPP003 tool_other.city", output, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public async Task Help_ShowsTheNewFlags_AndTheDefaultsAreStillListed()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        await CliApp.RunAsync(["lint", "--help"], stdout, stderr, TestContext.Current.CancellationToken);

        var help = stdout.ToString();
        Assert.Contains("--config", help, StringComparison.Ordinal);
        Assert.Contains("--no-config", help, StringComparison.Ordinal);
        Assert.Contains("[default: warning]", help, StringComparison.Ordinal);
        Assert.Contains("[default: 20]", help, StringComparison.Ordinal);
    }
}
