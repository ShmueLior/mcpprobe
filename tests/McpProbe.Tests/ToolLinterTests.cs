using McpProbe.Linting;
using McpProbe.Snapshots;
using McpProbe.Tests.TestSupport;
using ModelContextProtocol.Protocol;
using WeatherServer;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class ToolLinterTests
{
    private const string GoodDescription = "Does a clearly described, useful thing.";

    private static string Params(params (string Name, string? Description)[] parameters) =>
        "{\"type\":\"object\",\"properties\":{" +
        string.Join(",", parameters.Select(p => p.Description is null ? $"\"{p.Name}\":{{\"type\":\"string\"}}" : $"\"{p.Name}\":{{\"type\":\"string\",\"description\":\"{p.Description}\"}}")) +
        "}}";

    private static IReadOnlyList<LintFinding> Lint(LintOptions? options, params Tool[] tools) => ToolLinter.Lint(tools, options).Findings;

    private static IReadOnlyList<LintFinding> Lint(params Tool[] tools) => Lint(null, tools);

    [Fact]
    public async Task SampleServer_HasNoFindings()
    {
        await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithWeatherFeatures(), TestContext.Current.CancellationToken);

        var report = await probe.LintToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(report.Findings);
        Assert.False(report.Failed);
        Assert.Equal("No lint findings.", report.ToReport());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MCPP001_MissingDescription(string? description)
    {
        var finding = Assert.Single(Lint(Tool("search", description: description)));

        Assert.Equal(("MCPP001", LintSeverity.Error, "search", (string?)null), (finding.RuleId, finding.Severity, finding.ToolName, finding.ParameterName));
    }

    [Fact]
    public void MCPP002_ShortDescription_UsesConfigurableMinimum()
    {
        var tool = Tool("search", description: "Searches.");

        var finding = Assert.Single(Lint(tool));
        Assert.Equal("MCPP002", finding.RuleId);
        Assert.Contains("Description is 9 characters (minimum 20)", finding.Message, StringComparison.Ordinal);

        Assert.Empty(Lint(new LintOptions { MinToolDescriptionLength = 5 }, tool));
        Assert.Throws<ArgumentOutOfRangeException>(() => Lint(new LintOptions { MinToolDescriptionLength = -1 }, tool));
    }

    [Fact]
    public void MCPP002_FourWordDescriptionIsFine_ButOneOrTwoWordsStillFlag()
    {
        // 19 characters, 4 words: a clear description that is one character under the minimum.
        Assert.Empty(Lint(Tool("fileshares_fileshare_delete", description: "Delete a file share")));
        Assert.Equal("MCPP002", Assert.Single(Lint(Tool("search", description: "Searches."))).RuleId);
        Assert.Equal("MCPP002", Assert.Single(Lint(Tool("search", description: "Search the web"))).RuleId);
        Assert.Empty(Lint(Tool("search", description: "Search the web now")));
    }

    [Fact]
    public void MCPP002_WordGateIsConfigurable_AndZeroRestoresCharacterOnly()
    {
        var tool = Tool("fileshares_fileshare_delete", description: "Delete a file share");

        Assert.Equal("MCPP002", Assert.Single(Lint(new LintOptions { MinToolDescriptionWords = 0 }, tool)).RuleId);
        Assert.Equal("MCPP002", Assert.Single(Lint(new LintOptions { MinToolDescriptionWords = 5 }, tool)).RuleId);
        Assert.Throws<ArgumentOutOfRangeException>(() => Lint(new LintOptions { MinToolDescriptionWords = -1 }, tool));
        Assert.Empty(Lint(new LintOptions { MinToolDescriptionLength = 0, MinToolDescriptionWords = 0 }, tool));
    }

    [Fact]
    public void MCPP003_ParameterWithoutDescription()
    {
        var finding = Assert.Single(Lint(Tool("search", Params(("query", null), ("limit", "Max results.")), GoodDescription)));

        Assert.Equal(("MCPP003", LintSeverity.Warning, "query"), (finding.RuleId, finding.Severity, finding.ParameterName));
        Assert.Equal("warning MCPP003 search.query: Parameter 'query' has no description. Say what it is and what format it expects.", finding.ToString());
    }

    [Theory]
    [InlineData("get weather")]
    [InlineData("get/weather")]
    [InlineData("wétter")]
    public void MCPP004_InvalidToolName(string name)
    {
        Assert.Contains(Lint(Tool(name, description: GoodDescription)), f => f.RuleId == "MCPP004");
    }

    [Fact]
    public void MCPP004_LengthLimits()
    {
        Assert.DoesNotContain(Lint(Tool(new string('a', 128), description: GoodDescription)), f => f.RuleId == "MCPP004");
        Assert.Contains(Lint(Tool(new string('a', 129), description: GoodDescription)), f => f.RuleId == "MCPP004");
        Assert.DoesNotContain(Lint(Tool("ns.get-weather_v2", description: GoodDescription)), f => f.RuleId == "MCPP004");
    }

    [Fact]
    public void MCPP005_FlagsToolsThatDeviateFromTheMajorityStyle()
    {
        var findings = Lint(
            Tool("get_weather", description: GoodDescription),
            Tool("get_alerts", description: GoodDescription),
            Tool("getRadar", description: GoodDescription),
            Tool("search", description: GoodDescription));

        var finding = Assert.Single(findings);
        Assert.Equal(("MCPP005", "getRadar"), (finding.RuleId, finding.ToolName));
        Assert.Equal("Tool name 'getRadar' is camelCase, but most tool names on this server are snake_case.", finding.Message);
    }

    [Fact]
    public void MCPP005_NoMajorityMeansNoFinding()
    {
        // One snake_case and one PascalCase: neither is "most".
        Assert.Empty(Lint(Tool("get_weather", description: GoodDescription), Tool("GetRadar", description: GoodDescription)));
        Assert.Empty(Lint(
            Tool("a_one", description: GoodDescription),
            Tool("b_two", description: GoodDescription),
            Tool("CThree", description: GoodDescription),
            Tool("DFour", description: GoodDescription),
            Tool("e-five_six", description: GoodDescription)));
        Assert.Empty(Lint(
            Tool("a_one", description: GoodDescription),
            Tool("bTwo", description: GoodDescription),
            Tool("CThree", description: GoodDescription)));
    }

    [Fact]
    public void MCPP005_MixedNameSaysWhatIsMixed()
    {
        var findings = Lint(
            Tool("get_weather", description: GoodDescription),
            Tool("get_alerts", description: GoodDescription),
            Tool("get_radar-map", description: GoodDescription),
            Tool("Get_Forecast", description: GoodDescription),
            Tool("get.tides", description: GoodDescription));

        Assert.Equal(
            [
                "Tool name 'Get_Forecast' is mixed ('_' and uppercase), but most tool names on this server are snake_case.",
                "Tool name 'get.tides' is irregular ('.'), but most tool names on this server are snake_case.",
                "Tool name 'get_radar-map' is mixed ('_' and '-'), but most tool names on this server are snake_case.",
            ],
            findings.Select(f => f.Message).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void MCPP005_LowercaseWordsAndSingleStyleAreFine()
    {
        Assert.Empty(Lint(Tool("search", description: GoodDescription), Tool("fetch", description: GoodDescription), Tool("get_items", description: GoodDescription)));
        Assert.Empty(Lint(Tool("getItems", description: GoodDescription), Tool("search", description: GoodDescription)));
    }

    [Fact]
    public void MCPP006_ParameterNamingAcrossTools()
    {
        var findings = Lint(
            Tool("a_tool", Params(("city_name", "City."), ("max_days", "Days.")), GoodDescription),
            Tool("b_tool", Params(("zipCode", "Zip.")), GoodDescription));

        var finding = Assert.Single(findings);
        Assert.Equal(("MCPP006", "b_tool", "zipCode"), (finding.RuleId, finding.ToolName, finding.ParameterName));
    }

    [Fact]
    public void MCPP006_NoMajorityMeansNoFinding()
    {
        Assert.Empty(Lint(
            Tool("a_tool", Params(("city_name", "City.")), GoodDescription),
            Tool("b_tool", Params(("zipCode", "Zip.")), GoodDescription)));
    }

    [Theory]
    [InlineData("keyvault_secret_create", "value")]
    [InlineData("appconfig_kv_set", "value")]
    [InlineData("eventgrid_events_publish", "data")]
    [InlineData("CreateSecret", "value")]
    [InlineData("update-record", "Payload")]
    public void MCPP007_SkipsAPayloadParameterWhenTheToolNameSaysWhatItDoes(string toolName, string parameter)
    {
        Assert.Empty(Lint(Tool(toolName, Params((parameter, "The thing to write.")), GoodDescription)));
    }

    [Theory]
    [InlineData("get_secret", "value")]
    [InlineData("list_items", "data")]
    [InlineData("create_secret", "thing")]
    [InlineData("create_secret", "x")]
    [InlineData("recreate_secret", "value")]
    public void MCPP007_StillFlagsOtherToolsAndOtherNames(string toolName, string parameter)
    {
        var finding = Assert.Single(Lint(Tool(toolName, Params((parameter, "The thing to write.")), GoodDescription)));
        Assert.Equal(("MCPP007", parameter), (finding.RuleId, finding.ParameterName));
    }

    [Fact]
    public void MCPP007_ClearingPayloadContextTokensChecksEverything()
    {
        var options = new LintOptions();
        options.PayloadContextTokens.Clear();
        var tool = Tool("create_secret", Params(("value", "The secret.")), GoodDescription);

        Assert.Empty(Lint(tool));
        Assert.Equal("MCPP007", Assert.Single(Lint(options, tool)).RuleId);
    }

    [Fact]
    public void MCPP007_VagueParameterNames_AreInfoAndConfigurable()
    {
        var tool = Tool("store", Params(("data", "The thing to store.")), GoodDescription);

        var finding = Assert.Single(Lint(tool));
        Assert.Equal(("MCPP007", LintSeverity.Info), (finding.RuleId, finding.Severity));

        var options = new LintOptions();
        options.VagueParameterNames.Clear();
        options.VagueParameterNames.Add("stuff");
        Assert.Empty(Lint(options, tool));
        Assert.Single(Lint(options, Tool("store", Params(("Stuff", "Things.")), GoodDescription)));
    }

    [Fact]
    public void MCPP008_RequiredPropertyNotDefined()
    {
        var tool = Tool("get_forecast", """{"type":"object","properties":{"location":{"type":"string","description":"City name."}},"required":["location","city"]}""", GoodDescription);

        var finding = Assert.Single(Lint(tool));
        Assert.Equal(("MCPP008", LintSeverity.Error, "city"), (finding.RuleId, finding.Severity, finding.ParameterName));
        Assert.Equal("error MCPP008 get_forecast.city: Parameter 'city' is required but not defined in properties.", finding.ToString());
    }

    [Fact]
    public void MCPP008_NoFindingWhenEveryRequiredNameIsDefined()
    {
        var tool = Tool("get_forecast", """{"type":"object","properties":{"location":{"type":"string","description":"City name."}},"required":["location"]}""", GoodDescription);

        Assert.Empty(Lint(tool));
    }

    [Fact]
    public void MCPP008_CanBeTurnedOff()
    {
        var tool = Tool("get_forecast", """{"type":"object","properties":{"location":{"type":"string","description":"City name."}},"required":["location","city"]}""", GoodDescription);
        var options = new LintOptions();
        options.Severities["MCPP008"] = LintSeverity.None;

        Assert.Empty(Lint(options, tool));
    }

    [Fact]
    public void MCPP008_NoPropertiesKeyAtAll_StillFlagsRequired()
    {
        var tool = Tool("get_forecast", """{"type":"object","required":["x"]}""", GoodDescription);

        var finding = Assert.Single(Lint(tool));
        Assert.Equal(("MCPP008", "x"), (finding.RuleId, finding.ParameterName));
    }

    [Fact]
    public void MCPP008_EmptyPropertiesObject_StillFlagsRequired()
    {
        var tool = Tool("get_forecast", """{"type":"object","properties":{},"required":["x"]}""", GoodDescription);

        Assert.Equal("MCPP008", Assert.Single(Lint(tool)).RuleId);
    }

    [Fact]
    public void MCPP008_TwoMissingNames_TwoFindings()
    {
        var tool = Tool("get_forecast", """{"type":"object","properties":{},"required":["x","y"]}""", GoodDescription);

        Assert.Equal(["x", "y"], Lint(tool).Select(f => f.ParameterName!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void MCPP008_DuplicateRequiredEntries_OneFinding()
    {
        var tool = Tool("get_forecast", """{"type":"object","properties":{},"required":["x","x"]}""", GoodDescription);

        Assert.Single(Lint(tool));
    }

    [Fact]
    public void MCPP008_AllOf_PropertiesAreUnionedAcrossBranches()
    {
        var tool = Tool("get_forecast", """{"type":"object","allOf":[{"properties":{"location":{"type":"string"}}}],"required":["location"]}""", GoodDescription);

        Assert.Empty(Lint(tool));
    }

    [Fact]
    public void MCPP008_AllOf_FollowsALocalRefInABranch()
    {
        var tool = Tool("get_forecast",
            """{"type":"object","allOf":[{"$ref":"#/$defs/loc"}],"required":["location"],"$defs":{"loc":{"properties":{"location":{"type":"string"}}}}}""",
            GoodDescription);

        Assert.Empty(Lint(tool));
    }

    [Fact]
    public void MCPP008_AllOf_NameMissingAcrossAllBranchesStillFlags()
    {
        var tool = Tool("get_forecast",
            """{"type":"object","allOf":[{"properties":{"a":{"type":"string"}}},{"properties":{"b":{"type":"string"}}}],"required":["a","b","c"]}""",
            GoodDescription);

        var finding = Assert.Single(Lint(tool));
        Assert.Equal(("MCPP008", "c"), (finding.RuleId, finding.ParameterName));
    }

    [Fact]
    public void MCPP008_AnyOf_SkipsTheCheck()
    {
        var tool = Tool("get_forecast", """{"type":"object","anyOf":[{"properties":{"location":{"type":"string"}}}],"required":["location","city"]}""", GoodDescription);

        Assert.Empty(Lint(tool));
    }

    [Fact]
    public void MCPP008_OneOf_SkipsTheCheck()
    {
        var tool = Tool("get_forecast", """{"type":"object","oneOf":[{"properties":{"location":{"type":"string"}}}],"required":["location","city"]}""", GoodDescription);

        Assert.Empty(Lint(tool));
    }

    [Fact]
    public void MCPP008_RefWithSiblingRequired_RunsEvenWithoutNested()
    {
        var tool = Tool("get_forecast", """{"type":"object","$ref":"#/$defs/base","required":["x"],"$defs":{"base":{"type":"object","properties":{"y":{"type":"string"}}}}}""", GoodDescription);

        var finding = Assert.Single(Lint(tool));
        Assert.Equal(("MCPP008", "x"), (finding.RuleId, finding.ParameterName));
    }

    [Fact]
    public void MCPP008_UnresolvableRefWithSiblingRequired_IsSkipped()
    {
        var tool = Tool("get_forecast", """{"type":"object","$ref":"#/$defs/missing","required":["x"]}""", GoodDescription);

        Assert.Empty(Lint(tool));
    }

    [Fact]
    public void SeverityOverrides_ChangeOrDisableRules()
    {
        var tool = Tool("search", Params(("query", null)), "Searches.");
        var options = new LintOptions();
        options.Severities["mcpp003"] = LintSeverity.Error;
        options.Severities["MCPP002"] = LintSeverity.None;

        var finding = Assert.Single(Lint(options, tool));

        Assert.Equal(("MCPP003", LintSeverity.Error), (finding.RuleId, finding.Severity));
    }

    [Fact]
    public void Findings_AreOrderedBySeverityThenTool()
    {
        var findings = Lint(
            Tool("b_tool", Params(("data", "Data.")), GoodDescription),
            Tool("a_tool", Params(("q", null)), null));

        Assert.Equal(["MCPP001", "MCPP003", "MCPP007"], findings.Select(f => f.RuleId));
    }

    [Theory]
    [InlineData(LintSeverity.Error, false)]
    [InlineData(LintSeverity.Warning, true)]
    [InlineData(LintSeverity.Info, true)]
    [InlineData(LintSeverity.None, false)]
    public void FailOn_ControlsFailed(LintSeverity failOn, bool expected)
    {
        var report = ToolLinter.Lint([Tool("search", description: "Short.")], new LintOptions { FailOn = failOn });

        Assert.Equal(expected, report.Failed);
        if (expected)
        {
            var error = Assert.Throws<McpProbeAssertionException>(report.ThrowIfFailed);
            Assert.Contains("Lint failed", error.Message, StringComparison.Ordinal);
            Assert.Contains("MCPP002", error.Message, StringComparison.Ordinal);
        }
        else
        {
            report.ThrowIfFailed();
        }
    }

    [Fact]
    public void PassesLint_Assertion()
    {
        McpAssert.That([Tool("search", description: GoodDescription)]).PassesLint();
        Assert.Throws<McpProbeAssertionException>(() => McpAssert.That([Tool("search", description: null)]).PassesLint());
        var report = McpAssert.That([Tool("store", Params(("data", "The data.")), GoodDescription)]).PassesLint();
        Assert.Single(report.Findings);
    }

    [Fact]
    public void Report_SummarizesCounts()
    {
        var report = ToolLinter.Lint(Surface(Tool("a", description: null), Tool("b", Params(("x", null)), GoodDescription)));

        Assert.StartsWith("3 lint finding(s): 1 error, 1 warning, 1 info.", report.ToReport(), StringComparison.Ordinal);
    }

    [Fact]
    public void Rules_HaveUniqueIds()
    {
        Assert.Equal(LintRules.All.Count, LintRules.All.Select(r => r.Id).Distinct().Count());
        Assert.Equal(["MCPP001", "MCPP002", "MCPP003", "MCPP004", "MCPP005", "MCPP006", "MCPP007", "MCPP008", "MCPP009", "MCPP010", "MCPP011", "MCPP012", "MCPP013", "MCPP014", "MCPP015", "MCPP016", "MCPP017", "MCPP018", "MCPP019", "MCPP020", "MCPP021", "MCPP022", "MCPP023", "MCPP024", "MCPP025", "MCPP026", "MCPP027", "MCPP028", "MCPP029", "MCPP030"], LintRules.All.Select(r => r.Id));
    }

    [Fact]
    public void ToolNameFilters_LimitLintingToMatchingTools()
    {
        var options = new LintOptions();
        options.ToolNameFilters.Add("get_*");
        var findings = Lint(options, Tool("get_weather", description: null), Tool("search", description: null));

        var finding = Assert.Single(findings);
        Assert.Equal("get_weather", finding.ToolName);
    }

    [Fact]
    public void ToolNameFilters_MultiplePatternsEachContributeMatches()
    {
        var options = new LintOptions();
        options.ToolNameFilters.Add("get_*");
        options.ToolNameFilters.Add("search");
        var findings = Lint(options, Tool("get_weather", description: null), Tool("search", description: null), Tool("delete_all", description: null));

        Assert.Equal(["get_weather", "search"], findings.Select(f => f.ToolName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ToolNameFilters_NoMatch_ProducesNoFindings()
    {
        var options = new LintOptions();
        options.ToolNameFilters.Add("nope_*");
        var findings = Lint(options, Tool("get_weather", description: null));

        Assert.Empty(findings);
    }

    [Fact]
    public void ToolNameFilters_ExcludeNonMatchingToolsFromNamingConsistencyChecks()
    {
        // Without the filter, "getRadar" would be flagged by MCPP005 as deviating from the majority snake_case style
        // (see MCPP005_FlagsToolsThatDeviateFromTheMajorityStyle). Filtering it out removes it from that comparison too.
        var options = new LintOptions();
        options.ToolNameFilters.Add("get_*");
        var findings = Lint(
            options,
            Tool("get_weather", description: GoodDescription),
            Tool("get_alerts", description: GoodDescription),
            Tool("getRadar", description: GoodDescription),
            Tool("search", description: GoodDescription));

        Assert.Empty(findings);
    }

    [Theory]
    [InlineData("search", "Lower")]
    [InlineData("get_weather", "SnakeCase")]
    [InlineData("get_weather2", "SnakeCase")]
    [InlineData("get-weather", "KebabCase")]
    [InlineData("getWeather", "CamelCase")]
    [InlineData("GetWeather", "PascalCase")]
    [InlineData("Get_Weather", "Other")]
    [InlineData("get__weather", "Other")]
    [InlineData("_private", "Other")]
    [InlineData("v2", "Lower")]
    [InlineData("2fa", "Other")]
    public void NamingStyle_Detection(string name, string expected)
    {
        Assert.Equal(expected, NamingStyles.Detect(name).ToString());
    }
}
