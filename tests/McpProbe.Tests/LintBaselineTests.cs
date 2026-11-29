using McpProbe.Linting;
using McpProbe.Tests.TestSupport;
using ModelContextProtocol.Protocol;
using WeatherServer;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class LintBaselineTests
{
    private const string Undescribed = """{"type":"object","properties":{"city":{"type":"string"}}}""";

    private static readonly Tool[] Debt = [Tool("get_a"), Tool("get_b"), Tool("get_c"), Tool("getC"), Tool("search", Undescribed, description: "Short.")];

    private static LintReport Lint(LintBaseline? baseline, params Tool[] tools) => ToolLinter.Lint(tools, new LintOptions { Baseline = baseline });

    [Fact]
    public void Baseline_HidesEveryFindingItWasWrittenFrom_AndOnlyNewOnesFail()
    {
        var before = Lint(null, Debt);
        Assert.True(before.Failed);
        var baseline = LintBaseline.FromReport(before);

        var same = Lint(baseline, Debt);
        Assert.Empty(same.Findings);
        Assert.False(same.Failed);
        Assert.Equal(before.Findings, same.BaselinedFindings);
        Assert.Empty(same.StaleBaselineEntries);
        Assert.Equal("No lint findings. (Hidden: 3 baselined.)", same.ToReport());

        var added = Lint(baseline, [.. Debt, Tool("getD")]);
        var finding = Assert.Single(added.Findings);
        Assert.Equal(("MCPP005", "getD"), (finding.RuleId, finding.ToolName));
        Assert.True(added.Failed);
    }

    [Fact]
    public void Baseline_RenamedToolIsOneNewFindingAndOneStaleEntry()
    {
        var baseline = LintBaseline.FromReport(Lint(null, Debt));
        var renamed = Debt.Select(t => t.Name == "getC" ? Tool("getX") : t).ToArray();

        var report = Lint(baseline, renamed);

        Assert.Equal("getX", Assert.Single(report.Findings).ToolName);
        Assert.Equal(new LintBaselineEntry("MCPP005", "getC"), Assert.Single(report.StaleBaselineEntries));
        Assert.EndsWith("\nBaseline: 1 entry no longer matches. Run lint with --write-baseline to refresh.\n  MCPP005 getC", report.ToReport(), StringComparison.Ordinal);
        Assert.Contains("Hidden: 2 baselined.", report.ToReport(), StringComparison.Ordinal);
    }

    [Fact]
    public void ToJson_IsSortedDedupedAndByteStable()
    {
        var shuffled = new LintBaseline([new("mcpp003", "b", "x"), new("MCPP002", "b"), new("MCPP005", "a"), new("MCPP003", "b", "x")]);

        Assert.Equal(
            "{\n  \"formatVersion\": 1,\n  \"findings\": [\n    {\n      \"rule\": \"MCPP005\",\n      \"tool\": \"a\"\n    },\n" +
            "    {\n      \"rule\": \"MCPP002\",\n      \"tool\": \"b\"\n    },\n    {\n      \"rule\": \"MCPP003\",\n      \"tool\": \"b\",\n      \"parameter\": \"x\"\n    }\n  ]\n}\n",
            shuffled.ToJson());
        Assert.Equal(shuffled.ToJson(), LintBaseline.Parse(shuffled.ToJson()).ToJson());
        Assert.Equal(LintBaseline.FromReport(Lint(null, Debt)).ToJson(), LintBaseline.FromReport(Lint(null, Enumerable.Reverse(Debt).ToArray())).ToJson());
    }

    [Fact]
    public void ToJson_RoundTripsOddToolNames()
    {
        var names = new[] { "quote\"d", "back\\slash", "ünï-cødé_日本", "ctrl\u001b\u0007", new string('x', 5000) };
        var baseline = new LintBaseline(names.Select(n => new LintBaselineEntry("MCPP001", n, n)));

        Assert.Equal(baseline.Entries, LintBaseline.Parse(baseline.ToJson()).Entries);
        Assert.DoesNotContain('\u001b', baseline.ToJson());

        // MCPP004 reports a tool with an empty name, so the file must read back what it wrote.
        var empty = LintBaseline.FromReport(Lint(null, Tool("")));
        Assert.Equal(empty.Entries, LintBaseline.Parse(empty.ToJson()).Entries);
        Assert.Contains(empty.Entries, e => e is { RuleId: "MCPP004", ToolName: "" });
    }

    [Theory]
    [InlineData("", "not valid JSON")]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("""{"findings":[]}""", "has no 'formatVersion'")]
    [InlineData("""{"formatVersion":2,"findings":[]}""", "format version 2 is not supported")]
    [InlineData("""{"formatVersion":"1","findings":[]}""", "has no 'formatVersion'")]
    [InlineData("""{"formatVersion":1}""", "has no 'findings' array")]
    [InlineData("""{"formatVersion":1,"findings":[5]}""", "needs a 'rule' and a 'tool'")]
    [InlineData("""{"formatVersion":1,"findings":[{"rule":"MCPP001"}]}""", "needs a 'rule' and a 'tool'")]
    [InlineData("""{"formatVersion":1,"findings":[{"rule":"","tool":"a"}]}""", "needs a 'rule' and a 'tool'")]
    [InlineData("""{"formatVersion":1,"findings":[{"rule":"MCPP001","tool":"a","parameter":3}]}""", "'parameter' must be a string")]
    public void Parse_RejectsBadInput(string json, string message) =>
        Assert.Contains(message, Assert.Throws<FormatException>(() => LintBaseline.Parse(json)).Message, StringComparison.Ordinal);

    [Fact]
    public void Parse_IgnoresUnknownProperties()
    {
        var baseline = LintBaseline.Parse("""{"formatVersion":1,"note":"x","findings":[{"rule":"mcpp002","tool":"a","message":"old text","severity":"warning"}]}""");

        Assert.Equal(new LintBaselineEntry("MCPP002", "a"), Assert.Single(baseline.Entries));
    }

    [Fact]
    public void Baseline_KeyIgnoresMessageAndSeverity()
    {
        var tool = Tool("search", description: "Short.");
        var baseline = new LintBaseline([new("MCPP002", "search")]);
        var options = new LintOptions { Baseline = baseline };
        options.Severities["MCPP002"] = LintSeverity.Error;

        Assert.Single(ToolLinter.Lint([tool], options).BaselinedFindings);
    }

    [Fact]
    public void StaleEntries_SkipRulesThatDidNotRunAndNestedPathsWithoutNested()
    {
        var baseline = new LintBaseline(
        [
            new("MCPP010", "a", "inputSchema.properties.x"),
            new("MCPP003", "a", "address.zip"),
            new("MCPP002", "gone"),
        ]);

        var defaults = Lint(baseline, Tool("a"));
        Assert.Equal([new LintBaselineEntry("MCPP002", "gone")], defaults.StaleBaselineEntries);

        var options = new LintOptions { Baseline = baseline, Strict = true, CheckNestedParameters = true };
        options.Severities["MCPP002"] = LintSeverity.None;
        Assert.Equal(["address.zip", "inputSchema.properties.x"], ToolLinter.Lint([Tool("a")], options).StaleBaselineEntries.Select(e => e.ParameterName));
        Assert.False(ToolLinter.Lint([Tool("a")], options).Failed);
    }

    [Fact]
    public void StaleEntries_AreCappedAt20AndPrintable()
    {
        var baseline = new LintBaseline(Enumerable.Range(0, 25).Select(i => new LintBaselineEntry("MCPP002", $"gone{i:00}\u001b")));

        var text = Lint(baseline, Tool("a")).ToReport();

        Assert.StartsWith("No lint findings.\nBaseline: 25 entries no longer match.", text, StringComparison.Ordinal);
        Assert.EndsWith("\n  and 5 more", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', text);
        Assert.DoesNotContain("gone", Lint(baseline, Tool("a")).ToHtml(), StringComparison.Ordinal);
    }

    [Fact]
    public void Baseline_AndIgnore_CountSeparately_AndAnIgnoredEntryIsNotStale()
    {
        var baseline = LintBaseline.FromReport(Lint(null, Debt));
        var options = new LintOptions { Baseline = baseline };
        options.Suppressions.Add(new LintSuppression("MCPP003"));

        var report = ToolLinter.Lint(Debt, options);

        Assert.Equal((2, 1), (report.BaselinedFindings.Count, report.SuppressedFindings.Count));
        Assert.Empty(report.StaleBaselineEntries);
        Assert.Equal("No lint findings. (Hidden: 2 baselined, 1 ignored.)", report.ToReport());
        Assert.Contains("Hidden: 2 baselined, 1 ignored.", report.ToHtml(), StringComparison.Ordinal);

        // Ignored findings are policy, not history, so they are not written.
        Assert.DoesNotContain(LintBaseline.FromReport(report).Entries, e => e.RuleId == "MCPP003");
        Assert.Equal(3, LintBaseline.FromReport(ToolLinter.Lint(Debt, new LintOptions { Baseline = baseline })).Entries.Count);
    }

    [Fact]
    public void NoBaseline_ReportIsUnchanged()
    {
        var report = Lint(null, Debt);

        Assert.Empty(report.BaselinedFindings);
        Assert.Empty(report.StaleBaselineEntries);
        Assert.Equal(new LintReport(report.Findings, report.FailOn).ToReport(), report.ToReport());
        Assert.Equal(new LintReport(report.Findings, report.FailOn).ToHtml(), report.ToHtml());
    }

    [Fact]
    public void Constructor_RejectsEntriesWithoutRuleOrTool()
    {
        Assert.Throws<ArgumentException>(() => new LintBaseline([new LintBaselineEntry("", "a")]));
        Assert.Throws<ArgumentException>(() => new LintBaseline([new LintBaselineEntry("MCPP001", null!)]));
        Assert.Throws<ArgumentException>(() => new LintBaseline([null!]));
    }

    [Fact]
    public async Task Baseline_FlowsThroughTheHostAndEveryOverload()
    {
        await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithWeatherFeatures(), TestContext.Current.CancellationToken);
        var baseline = new LintBaseline([new("MCPP002", "gone")]);

        var report = await probe.LintToolsAsync(new LintOptions { Baseline = baseline }, TestContext.Current.CancellationToken);
        Assert.Single(report.StaleBaselineEntries);

        var tool = Tool("search", description: "Short.");
        var options = new LintOptions { Baseline = new LintBaseline([new("MCPP002", "search")]) };
        Assert.False(ToolLinter.Lint([tool], options).Failed);
        Assert.False(ToolLinter.Lint(Surface(tool), options).Failed);
    }
}
