using McpProbe.Internal;
using McpProbe.Linting;
using McpProbe.Snapshots;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using WeatherServer;

namespace McpProbe.Tests;

public sealed class PromptLinterTests
{
    private const string GoodDescription = "Asks the model to do a clearly described, useful thing.";
    private static readonly ToolSurface Empty = ToolSurface.Parse("""{"formatVersion":1,"tools":[]}""");

    private static Prompt P(string name, string? description = GoodDescription, string? title = null, params (string Name, string? Description)[] args) =>
        new()
        {
            Name = name,
            Title = title,
            Description = description,
            Arguments = args.Length == 0 ? null : args.Select(a => new PromptArgument { Name = a.Name, Description = a.Description }).ToList(),
        };

    private static IReadOnlyList<LintFinding> Lint(LintOptions? options, params Prompt[] prompts) =>
        ToolLinter.Lint(Empty, prompts, options).Findings;

    private static IReadOnlyList<LintFinding> Lint(params Prompt[] prompts) => Lint(null, prompts);

    [Fact]
    public void NoPromptsListed_NoPromptFindings()
    {
        Assert.Empty(ToolLinter.Lint(Empty).Findings);
        Assert.Empty(ToolLinter.Lint(Empty, (LintOptions?)null).Findings);
    }

    [Fact]
    public void EmptyPromptList_NoFindings()
    {
        Assert.Empty(Lint());
    }

    [Fact]
    public void GoodPrompt_NoFindings()
    {
        Assert.Empty(Lint(P("plan_trip", args: ("city", "Destination city."))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void MCPP017_MissingDescription(string? description)
    {
        var finding = Assert.Single(Lint(P("code_review", description)));

        Assert.Equal(("MCPP017", LintSeverity.Warning, "code_review", LintTargetKind.Prompt), (finding.RuleId, finding.Severity, finding.ToolName, finding.Kind));
    }

    [Fact]
    public void MCPP018_ShortDescription()
    {
        var finding = Assert.Single(Lint(P("code_review", "Review code")));

        Assert.Equal("MCPP018", finding.RuleId);
    }

    [Fact]
    public void MCPP024_RestatesName_SupersedesShort()
    {
        var finding = Assert.Single(Lint(P("code_review", "Code review.")));

        Assert.Equal("MCPP024", finding.RuleId);
    }

    [Fact]
    public void MCPP024_RestatesTitle()
    {
        var finding = Assert.Single(Lint(P("cr_v2_prompt", "Daily review", title: "Daily Review")));

        Assert.Equal("MCPP024", finding.RuleId);
    }

    [Fact]
    public void MCPP024_None_FallsBackToShort()
    {
        var options = new LintOptions();
        options.Severities["MCPP024"] = LintSeverity.None;

        var finding = Assert.Single(Lint(options, P("code_review", "Code review.")));

        Assert.Equal("MCPP018", finding.RuleId);
    }

    [Fact]
    public void MCPP019_ArgumentMissingDescription()
    {
        var finding = Assert.Single(Lint(P("plan_trip", args: ("city", null))));

        Assert.Equal(("MCPP019", "city", LintTargetKind.Prompt), (finding.RuleId, finding.ParameterName, finding.Kind));
    }

    [Theory]
    [InlineData("Code Review")]
    [InlineData("")]
    [InlineData("emoji😀")]
    public void MCPP020_InvalidPromptName(string name)
    {
        Assert.Contains(Lint(P(name)), f => f.RuleId == "MCPP020" && f.Kind == LintTargetKind.Prompt);
    }

    [Fact]
    public void MCPP020_LongName()
    {
        Assert.Contains(Lint(P(new string('a', 129))), f => f.RuleId == "MCPP020");
    }

    [Fact]
    public void MCPP021_MixedPromptNameStyles()
    {
        var findings = Lint(P("plan_trip"), P("plan_day"), P("planWeek"));

        var finding = Assert.Single(findings, f => f.RuleId == "MCPP021");
        Assert.Equal(("planWeek", LintTargetKind.Prompt), (finding.ToolName, finding.Kind));
    }

    [Fact]
    public void MCPP021_Tie_NoFinding()
    {
        Assert.DoesNotContain(Lint(P("plan_trip"), P("planWeek")), f => f.RuleId == "MCPP021");
    }

    [Fact]
    public void MCPP021_SinglePrompt_NoFinding()
    {
        Assert.DoesNotContain(Lint(P("planWeek")), f => f.RuleId == "MCPP021");
    }

    [Fact]
    public void MCPP021_PromptStylesDoNotMixWithToolStyles()
    {
        var tools = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"get_forecast","description":"Gets the forecast for a city."},{"name":"get_alerts","description":"Gets weather alerts for a city."}]}""");
        var findings = ToolLinter.Lint(tools, [P("planTrip"), P("planWeek")]).Findings;

        Assert.Empty(findings);
    }

    [Fact]
    public void MCPP022_MixedArgumentStyles()
    {
        var findings = Lint(P("plan_trip", args: [("start_date", "Start."), ("end_date", "End."), ("tripLength", "Days.")]));

        var finding = Assert.Single(findings, f => f.RuleId == "MCPP022");
        Assert.Equal("tripLength", finding.ParameterName);
    }

    [Theory]
    [InlineData("create_note", "value", false)]
    [InlineData("review_note", "value", true)]
    public void MCPP023_VagueArgument(string prompt, string arg, bool reported)
    {
        var findings = Lint(P(prompt, args: (arg, "The note text.")));

        Assert.Equal(reported, findings.Any(f => f.RuleId == "MCPP023"));
        Assert.All(findings.Where(f => f.RuleId == "MCPP023"), f => Assert.Equal(LintSeverity.Info, f.Severity));
    }

    [Fact]
    public void FindingToString_IncludesPromptKind()
    {
        var finding = Assert.Single(Lint(P("code_review", null)));

        Assert.StartsWith("warning MCPP017 prompt code_review:", finding.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void HtmlReport_IncludesPromptKind()
    {
        var report = ToolLinter.Lint(Empty, [P("code_review", null)]);

        Assert.Contains("prompt code_review", report.ToHtml(), StringComparison.Ordinal);
    }

    [Fact]
    public void IgnoreByKind_HidesOnlyPrompts()
    {
        var tools = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"search"}]}""");
        var options = new LintOptions();
        options.Suppressions.Add(new LintSuppression(ToolPattern: "search") { Kind = LintTargetKind.Prompt });

        var report = ToolLinter.Lint(tools, [P("search", null)], options);

        Assert.Contains(report.Findings, f => f.RuleId == "MCPP001" && f.Kind == LintTargetKind.Tool);
        Assert.DoesNotContain(report.Findings, f => f.RuleId == "MCPP017");
    }

    [Fact]
    public void Baseline_ToolEntryWithoutKind_DoesNotHidePromptFinding_WhenKindIsWritten()
    {
        var report = ToolLinter.Lint(Empty, [P("search", null)]);
        var json = LintBaseline.FromReport(report).ToJson();
        var baseline = LintBaseline.Parse(json);
        var entry = Assert.Single(baseline.Entries);

        Assert.Equal(LintTargetKind.Prompt, entry.Kind);
        Assert.Contains("\"kind\": \"prompt\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Baseline_OmittedKind_MatchesAnyKind()
    {
        var baseline = LintBaseline.Parse("""{"formatVersion":1,"findings":[{"rule":"MCPP017","tool":"search"}]}""");
        var options = new LintOptions { Baseline = baseline };

        var report = ToolLinter.Lint(Empty, [P("search", null)], options);

        Assert.Empty(report.Findings);
        Assert.Single(report.BaselinedFindings);
    }

    [Fact]
    public void Baseline_ToolFindings_DoNotWriteKind()
    {
        var tools = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"search"}]}""");
        var findings = ToolLinter.Lint(tools).Findings;

        Assert.DoesNotContain("kind", LintBaseline.FromReport(ToolLinter.Lint(tools)).ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_ListsPrompts_WhenCapabilityPresent()
    {
        await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithPromptsFromAssembly(typeof(WeatherPrompts).Assembly), TestContext.Current.CancellationToken);

        var prompts = await ListedContracts.ListAsync(probe.Client, includeResources: false, TestContext.Current.CancellationToken);

        Assert.NotNull(prompts.Prompts);
        Assert.Contains(prompts.Prompts, p => p.Name == "plan_trip");
    }

    [Fact]
    public async Task Host_NoPromptsCapability_DoesNotListPrompts()
    {
        await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithToolsFromAssembly(typeof(WeatherTools).Assembly), TestContext.Current.CancellationToken);

        var prompts = await ListedContracts.ListAsync(probe.Client, includeResources: false, TestContext.Current.CancellationToken);
        var report = await probe.LintToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(prompts.Prompts);
        Assert.DoesNotContain(report.Findings, f => f.Kind == LintTargetKind.Prompt);
    }

    [Fact]
    public void Baseline_PromptKind_NotStaleWhenPromptsWereNotListed()
    {
        var baseline = LintBaseline.Parse("""{"formatVersion":1,"findings":[{"rule":"MCPP017","tool":"search","kind":"prompt"}]}""");

        var report = ToolLinter.Lint(Empty, new LintOptions { Baseline = baseline });

        Assert.Empty(report.StaleBaselineEntries);
    }

    [Fact]
    public void Baseline_PromptKind_StaleWhenPromptsWereListedWithoutIt()
    {
        var baseline = LintBaseline.Parse("""{"formatVersion":1,"findings":[{"rule":"MCPP017","tool":"search","kind":"prompt"}]}""");

        var report = ToolLinter.Lint(Empty, [], new LintOptions { Baseline = baseline });

        Assert.Single(report.StaleBaselineEntries);
    }

    [Fact]
    public void Ignore_PromptKind_NotUnusedWhenPromptsWereNotListed()
    {
        var options = new LintOptions();
        options.Suppressions.Add(new LintSuppression(RuleId: "MCPP017") { Kind = LintTargetKind.Prompt });

        var report = ToolLinter.Lint(Empty, options);

        Assert.Empty(report.UnusedSuppressions);
    }

    [Fact]
    public void Baseline_NullKind_IsTreatedAsOmitted()
    {
        var baseline = LintBaseline.Parse("""{"formatVersion":1,"findings":[{"rule":"MCPP017","tool":"search","kind":null}]}""");

        Assert.Null(Assert.Single(baseline.Entries).Kind);
    }

    [Fact]
    public void FindingToString_EmptyArgumentName_HasNoTrailingDot()
    {
        var finding = new LintFinding("MCPP019", LintSeverity.Warning, "p_one", "", "Argument has no description.") { Kind = LintTargetKind.Prompt };

        Assert.StartsWith("warning MCPP019 prompt p_one:", finding.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public void Lint_NullSecondArgument_IsTheOptionsOverload()
    {
        var tools = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"search"}]}""");

        // Lint(surface, null) must bind to LintOptions, as it did before the prompts overload existed.
        var report = ToolLinter.Lint(tools, null);

        Assert.Contains(report.Findings, f => f.RuleId == "MCPP001" && f.Kind == LintTargetKind.Tool);
        Assert.DoesNotContain(report.Findings, f => f.Kind == LintTargetKind.Prompt);
    }

    [Fact]
    public void Baseline_ToolMcpp001WithoutKind_DoesNotHidePromptMcpp017()
    {
        var tools = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"search"}]}""");
        var baseline = LintBaseline.Parse("""{"formatVersion":1,"findings":[{"rule":"MCPP001","tool":"search"}]}""");
        var options = new LintOptions { Baseline = baseline };

        var report = ToolLinter.Lint(tools, [P("search", null)], options);

        Assert.DoesNotContain(report.Findings, f => f.RuleId == "MCPP001");
        Assert.Contains(report.Findings, f => f.RuleId == "MCPP017" && f.Kind == LintTargetKind.Prompt);
    }

}
