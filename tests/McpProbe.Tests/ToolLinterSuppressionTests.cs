using McpProbe.Linting;
using McpProbe.Tests.TestSupport;
using ModelContextProtocol.Protocol;
using WeatherServer;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class ToolLinterSuppressionTests
{
    private const string Undescribed = """{"type":"object","properties":{"city":{"type":"string"},"zip":{"type":"string"}}}""";

    private static LintOptions With(params LintSuppression[] suppressions)
    {
        var options = new LintOptions();
        foreach (var suppression in suppressions)
        {
            options.Suppressions.Add(suppression);
        }

        return options;
    }

    private static LintReport Lint(LintOptions options, params Tool[] tools) => ToolLinter.Lint(tools, options);

    [Theory]
    [InlineData("*", "", true)]
    [InlineData("", "", true)]
    [InlineData("", "a", false)]
    [InlineData("a*", "abc", true)]
    [InlineData("a*", "a", true)]
    [InlineData("*c", "abc", true)]
    [InlineData("*b*", "abc", true)]
    [InlineData("a*c", "ac", true)]
    [InlineData("a?c", "abc", true)]
    [InlineData("a?c", "ac", false)]
    [InlineData("?", "", false)]
    [InlineData("sql_*", "sql_server_list", true)]
    [InlineData("sql_*", "SQL_server_list", false)]
    [InlineData("sql_*", "nosql_server_list", false)]
    [InlineData("a.b", "a.b", true)]
    [InlineData("a.b", "axb", false)]
    [InlineData("a+b", "a+b", true)]
    [InlineData("(x)", "(x)", true)]
    [InlineData("[ab]", "a", false)]
    [InlineData("stops[].city", "stops[].city", true)]
    [InlineData("stops[]*", "stops[].city", true)]
    [InlineData("address.*", "address.zip", true)]
    [InlineData("**", "anything", true)]
    [InlineData("*a*b*c", "xaxbxcxc", true)]
    [InlineData("*a*b*c", "xaxbxcx", false)]
    public void Glob_MatchesStarAndQuestionMarkOnly(string pattern, string value, bool expected) =>
        Assert.Equal(expected, LintSuppression.GlobMatches(pattern, value));

    [Fact]
    public void Glob_LongInputDoesNotBacktrackExponentially()
    {
        var value = new string('a', 10_000);

        Assert.False(LintSuppression.GlobMatches("*a*a*a*a*a*a*b", value));
        Assert.True(LintSuppression.GlobMatches("*a*a*a*a*a*a", value));
    }

    [Fact]
    public void Suppressions_AreEmptyByDefault_AndChangeNothing()
    {
        var tools = new[] { Tool("search", Undescribed), Tool("nope", description: null) };

        var plain = ToolLinter.Lint(tools);
        var withEmpty = ToolLinter.Lint(tools, new LintOptions());

        Assert.Empty(new LintOptions().Suppressions);
        Assert.Equal(plain.Findings, withEmpty.Findings);
        Assert.Empty(plain.SuppressedFindings);
        Assert.Empty(plain.UnusedSuppressions);
        Assert.Equal(plain.ToReport(), withEmpty.ToReport());
        Assert.DoesNotContain("Hidden", plain.ToReport(), StringComparison.Ordinal);
    }

    [Fact]
    public void Suppress_ByRule_HidesEveryFindingOfThatRule()
    {
        var report = Lint(With(new LintSuppression(RuleId: "mcpp003")), Tool("a", Undescribed), Tool("b", Undescribed));

        Assert.Empty(report.Findings);
        Assert.Equal(4, report.SuppressedFindings.Count);
        Assert.All(report.SuppressedFindings, f => Assert.Equal("MCPP003", f.RuleId));
        Assert.False(report.Failed);
    }

    [Fact]
    public void Suppress_ByToolGlob_OnlyHidesMatchingTools()
    {
        var report = Lint(With(new LintSuppression(ToolPattern: "sql_*")), Tool("sql_list", Undescribed), Tool("sql_get", Undescribed), Tool("web_get", Undescribed));

        Assert.All(report.Findings, f => Assert.Equal("web_get", f.ToolName));
        Assert.Equal(2, report.Findings.Count);
        Assert.Equal(4, report.SuppressedFindings.Count);
        Assert.True(report.Failed);
    }

    [Fact]
    public void Suppress_ByParameterGlob_OnlyHidesMatchingParameters()
    {
        var report = Lint(With(new LintSuppression(RuleId: "MCPP003", ParameterPattern: "zip")), Tool("a", Undescribed));

        Assert.Equal("city", Assert.Single(report.Findings).ParameterName);
        Assert.Equal("zip", Assert.Single(report.SuppressedFindings).ParameterName);
    }

    [Fact]
    public void Suppress_ParameterPattern_NeverMatchesToolLevelFindings()
    {
        var report = Lint(With(new LintSuppression(ToolPattern: "*", ParameterPattern: "*")), Tool("a", description: null));

        Assert.Equal("MCPP001", Assert.Single(report.Findings).RuleId);
        Assert.Empty(report.SuppressedFindings);
        Assert.Single(report.UnusedSuppressions);
    }

    [Fact]
    public void Suppress_RuleAndToolAndParameter_AllMustMatch()
    {
        var options = With(new LintSuppression("MCPP003", "a", "zip"));

        var report = Lint(options, Tool("a", Undescribed), Tool("b", Undescribed));

        Assert.Equal(3, report.Findings.Count);
        Assert.DoesNotContain(report.Findings, f => f is { ToolName: "a", ParameterName: "zip" });
        Assert.Single(report.SuppressedFindings);
    }

    [Fact]
    public void Suppress_NestedParameterPaths_MatchWithDotsAndBrackets()
    {
        var schema = """{"type":"object","properties":{"address":{"type":"object","description":"Where.","properties":{"zip":{"type":"string"}}},"stops":{"type":"array","description":"Stops.","items":{"type":"object","properties":{"city":{"type":"string"}}}}}}""";
        var options = With(new LintSuppression("MCPP003", ParameterPattern: "address.*"), new LintSuppression("MCPP003", ParameterPattern: "stops[].city"));
        options.CheckNestedParameters = true;

        var report = Lint(options, Tool("trip", schema));

        Assert.Empty(report.Findings);
        Assert.Equal(["address.zip", "stops[].city"], report.SuppressedFindings.Select(f => f.ParameterName).Order(StringComparer.Ordinal));
        Assert.Empty(report.UnusedSuppressions);
    }

    [Fact]
    public void Suppress_SchemaPathFindings_WithStrictAndWithARuleSeverityOnly()
    {
        var schema = """{"type":"object","properties":{"city":true}}""";
        var suppression = new LintSuppression("MCPP009", ParameterPattern: "inputSchema.properties.*");

        var strict = With(suppression);
        strict.Strict = true;
        var onlyThroughRule = With(suppression);
        onlyThroughRule.Severities["MCPP009"] = LintSeverity.Error;

        foreach (var options in new[] { strict, onlyThroughRule })
        {
            var report = Lint(options, Tool("a", schema, description: "Looks things up in the catalog."));

            Assert.DoesNotContain(report.Findings, f => f.RuleId == "MCPP009");
            Assert.Contains(report.SuppressedFindings, f => f.RuleId == "MCPP009" && f.ParameterName == "inputSchema.properties.city");
        }

        Assert.True(Lint(new LintOptions { Strict = true }, Tool("a", schema, description: "Looks things up in the catalog.")).Failed);
    }

    [Fact]
    public void Suppress_PortabilityErrorsKeepTheirFloorForTheRemainingFindings()
    {
        var schema = """{"type":"object","properties":{"a":true,"b":true}}""";
        var options = With(new LintSuppression("MCPP009", ParameterPattern: "inputSchema.properties.a"));
        options.Strict = true;
        options.FailOn = LintSeverity.None;

        var report = Lint(options, Tool("t", schema, description: "Looks things up in the catalog."));

        Assert.Equal("inputSchema.properties.b", Assert.Single(report.Findings, f => f.RuleId == "MCPP009").ParameterName);
        Assert.True(report.Failed);
    }

    [Fact]
    public void Suppress_FailOnOnlySeesTheRemainingFindings()
    {
        var tool = Tool("search", description: "Short.");

        Assert.True(Lint(new LintOptions(), tool).Failed);
        Assert.False(Lint(With(new LintSuppression(RuleId: "MCPP002")), tool).Failed);
        Assert.True(Lint(With(new LintSuppression(RuleId: "MCPP002", ToolPattern: "other")), tool).Failed);
    }

    [Fact]
    public void Suppress_ConsistencyFindings_AreKeyedByTheOffendingTool()
    {
        var options = With(new LintSuppression("MCPP005", "getC"));
        var tools = new[] { Tool("get_a"), Tool("get_b"), Tool("get_c"), Tool("getC") };

        Assert.Empty(Lint(options, tools).Findings);
        Assert.Equal("getC", Assert.Single(Lint(options, tools).SuppressedFindings).ToolName);

        // A new offender is not covered by an entry for another tool.
        var more = Lint(options, [.. tools, Tool("getD")]);
        Assert.Equal("getD", Assert.Single(more.Findings).ToolName);
    }

    [Fact]
    public void Suppress_OddToolNames()
    {
        var tool = Tool("we\"ird\u202e\n名前*", description: null);

        var report = Lint(With(new LintSuppression(ToolPattern: "we\"ird*")), tool);

        Assert.Empty(report.Findings);
        Assert.Contains(report.SuppressedFindings, f => f.RuleId == "MCPP001");
    }

    [Fact]
    public void Report_ListsHiddenCountsAndUnusedEntries_WithoutFailing()
    {
        var options = With(new LintSuppression(RuleId: "MCPP003", ToolPattern: "a"), new LintSuppression(RuleId: "MCPP004", ToolPattern: "gone_*", Reason: "old"));

        var report = Lint(options, Tool("a", Undescribed), Tool("b", Undescribed));

        Assert.Single(report.UnusedSuppressions);
        var lines = report.ToReport().Split('\n');
        Assert.Equal("2 lint finding(s): 0 error, 2 warning, 0 info.", lines[0]);
        Assert.StartsWith("  warning MCPP003 b.city: ", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("  warning MCPP003 b.zip: ", lines[2], StringComparison.Ordinal);
        Assert.Equal(["Hidden: 2 ignored.", "Unused ignore entries (they matched no finding):", "  rule MCPP004, tool gone_*"], lines[3..]);
    }

    [Fact]
    public void Report_NoFindingsButHidden_SaysSo_AndHtmlGetsTheSameSentence()
    {
        var report = Lint(With(new LintSuppression(RuleId: "MCPP003")), Tool("a", Undescribed));

        Assert.Equal("No lint findings. (Hidden: 2 ignored.)", report.ToReport());
        Assert.False(report.Failed);
        var html = report.ToHtml();
        Assert.Contains("No lint findings. (Hidden: 2 ignored.)", html, StringComparison.Ordinal);
        Assert.Contains("Passed", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Report_HtmlSummaryMentionsHiddenFindings()
    {
        var report = Lint(With(new LintSuppression(RuleId: "MCPP003", ToolPattern: "a")), Tool("a", Undescribed), Tool("b", Undescribed));

        Assert.Contains("2 lint finding(s): 0 error, 2 warning, 0 info. Hidden: 2 ignored. Fails on: warning.", report.ToHtml(), StringComparison.Ordinal);
    }

    [Fact]
    public void UnusedSuppressions_AreCappedAndSanitized()
    {
        var options = new LintOptions();
        for (var i = 0; i < 25; i++)
        {
            options.Suppressions.Add(new LintSuppression(ToolPattern: $"gone_{i}\u001b[2J"));
        }

        var text = Lint(options, Tool("a")).ToReport();

        Assert.Contains("\n  tool gone_19\\u001B[2J", text, StringComparison.Ordinal);
        Assert.DoesNotContain("gone_20", text, StringComparison.Ordinal);
        Assert.EndsWith("\n  and 5 more", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', text);
    }

    [Fact]
    public void UnusedSuppressions_SkipEntriesForRulesThatDidNotRun()
    {
        var portability = new LintSuppression("MCPP010", "*");
        var off = new LintSuppression("MCPP002", "*");
        var nested = new LintSuppression("MCPP003", ParameterPattern: "address.zip");
        var schemaPath = new LintSuppression("MCPP011", ParameterPattern: "inputSchema.properties.x");

        var defaults = Lint(With(portability, off, nested, schemaPath), Tool("a"));
        Assert.Equal([off], defaults.UnusedSuppressions);

        var ranOptions = With(portability, off, nested, schemaPath);
        ranOptions.Strict = true;
        ranOptions.CheckNestedParameters = true;
        ranOptions.Severities["MCPP002"] = LintSeverity.None;
        var ran = Lint(ranOptions, Tool("a"));
        Assert.Equal([portability, nested, schemaPath], ran.UnusedSuppressions);
    }

    [Fact]
    public void Lint_RejectsSuppressionsThatWouldHideEverything()
    {
        Assert.Throws<ArgumentException>(() => Lint(With(new LintSuppression()), Tool("a")));
        Assert.Throws<ArgumentException>(() => Lint(With(new LintSuppression(ParameterPattern: "*")), Tool("a")));

        var options = new LintOptions();
        options.Suppressions.Add(null!);
        Assert.Throws<ArgumentException>(() => Lint(options, Tool("a")));
    }

    [Fact]
    public void Suppressions_ApplyToEveryLintOverload()
    {
        var tools = new[] { Tool("a", description: null) };
        var options = With(new LintSuppression(RuleId: "MCPP001"));

        Assert.Empty(ToolLinter.Lint(tools, options).Findings);
        Assert.Empty(ToolLinter.Lint(Surface(tools), options).Findings);
        Assert.Single(ToolLinter.Lint(Surface(tools), options).SuppressedFindings);
    }

    [Fact]
    public async Task Suppressions_FlowThroughTheHostAndThePassesLintAssertion()
    {
        await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithWeatherFeatures(), TestContext.Current.CancellationToken);
        var options = With(new LintSuppression(RuleId: "MCPP005", ToolPattern: "*"));

        var report = await probe.LintToolsAsync(options, TestContext.Current.CancellationToken);

        Assert.Empty(report.Findings);
        Assert.Single(report.UnusedSuppressions);
        Assert.Contains("Unused ignore entries", report.ToReport(), StringComparison.Ordinal);
    }
}
