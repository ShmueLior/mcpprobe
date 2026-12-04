using McpProbe.Internal;
using McpProbe.Linting;
using McpProbe.Snapshots;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using WeatherServer;

namespace McpProbe.Tests;

public sealed class ResourceLinterTests
{
    private static readonly ToolSurface EmptySurface = ToolSurface.Parse("""{"formatVersion":1,"tools":[]}""");

    private static ResourceTemplate T(string uriTemplate, string? name = "cities", string? description = "The cities this server has forecasts for.", IList<Icon>? icons = null) =>
        new() { UriTemplate = uriTemplate, Name = name!, Description = description, Icons = icons };

    private static Resource R(string uri, string? name = "readme", string? description = "The project readme file contents.", IList<Icon>? icons = null) =>
        new() { Uri = uri, Name = name!, Description = description, Icons = icons };

    private static Icon I(string src, string? mime = null, string? theme = null, params string[] sizes) =>
        new() { Source = src, MimeType = mime, Theme = theme, Sizes = sizes.Length == 0 ? null : sizes };

    private static IReadOnlyList<LintFinding> Lint(LintListedContracts contracts, LintOptions? options = null) =>
        ToolLinter.Lint(EmptySurface, contracts, options).Findings;

    [Fact]
    public void NothingListed_NoFindings()
    {
        Assert.Empty(Lint(new LintListedContracts()));
        Assert.Empty(ToolLinter.Lint(EmptySurface).Findings);
        Assert.Empty(ToolLinter.Lint(EmptySurface, (LintOptions?)null).Findings);
    }

    [Fact]
    public void GoodTemplate_NoFindings()
    {
        Assert.Empty(Lint(new LintListedContracts { ResourceTemplates = [T("weather://cities/{city}")] }));
    }

    [Fact]
    public void MCPP025_TemplateMissingDescription()
    {
        var finding = Assert.Single(Lint(new LintListedContracts { ResourceTemplates = [T("weather://cities", description: " ")] }));

        Assert.Equal(("MCPP025", LintSeverity.Warning, "weather://cities", LintTargetKind.ResourceTemplate), (finding.RuleId, finding.Severity, finding.ToolName, finding.Kind));
        Assert.StartsWith("warning MCPP025 resource template weather://cities:", finding.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void MCPP027_TemplateMissingName()
    {
        var finding = Assert.Single(Lint(new LintListedContracts { ResourceTemplates = [T("weather://cities", name: "")] }));

        Assert.Equal("MCPP027", finding.RuleId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("cities/{city}")]
    [InlineData("{scheme}://cities")]
    public void MCPP026_InvalidTemplateIdentity(string uriTemplate)
    {
        var findings = Lint(new LintListedContracts { ResourceTemplates = [T(uriTemplate)] });

        Assert.Contains(findings, f => f.RuleId == "MCPP026" && f.Severity == LintSeverity.Error && f.Kind == LintTargetKind.ResourceTemplate);
    }

    [Theory]
    [InlineData("file:///{path}")]
    [InlineData("weather://cities{?units}")]
    [InlineData("urn:example:{id}")]
    public void MCPP026_ValidTemplateIdentity(string uriTemplate)
    {
        Assert.DoesNotContain(Lint(new LintListedContracts { ResourceTemplates = [T(uriTemplate)] }), f => f.RuleId == "MCPP026");
    }

    [Fact]
    public void MCPP026_DuplicateTemplates()
    {
        var findings = Lint(new LintListedContracts { ResourceTemplates = [T("weather://cities"), T("weather://cities")] });

        var finding = Assert.Single(findings);
        Assert.Equal("MCPP026", finding.RuleId);
        Assert.Contains("more than once", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MCPP026_DuplicatePromptNames()
    {
        var prompts = new[]
        {
            new Prompt { Name = "plan_trip", Description = "Asks the model to plan what to pack for a trip." },
            new Prompt { Name = "plan_trip", Description = "Asks the model to plan what to pack for a trip." },
        };

        var finding = Assert.Single(Lint(new LintListedContracts { Prompts = prompts }));

        Assert.Equal(("MCPP026", LintTargetKind.Prompt), (finding.RuleId, finding.Kind));
    }

    [Fact]
    public void ListedResources_NotLintedByDefault()
    {
        Assert.Empty(Lint(new LintListedContracts { Resources = [R("readme.txt", name: "", description: null)] }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("readme.txt")]
    [InlineData("/docs/readme.txt")]
    [InlineData("C:\\a.txt")]
    [InlineData("C:/a.txt")]
    public void MCPP026_InvalidResourceUri_WithResources(string uri)
    {
        var findings = Lint(new LintListedContracts { Resources = [R(uri)] }, new LintOptions { LintResources = true });

        Assert.Contains(findings, f => f.RuleId == "MCPP026" && f.Kind == LintTargetKind.Resource);
    }

    [Theory]
    [InlineData("https://example.com/a.txt")]
    [InlineData("weather://cities")]
    [InlineData("file:///readme.txt")]
    [InlineData("urn:example:res:1")]
    public void MCPP026_ValidResourceUri_WithResources(string uri)
    {
        Assert.DoesNotContain(Lint(new LintListedContracts { Resources = [R(uri)] }, new LintOptions { LintResources = true }), f => f.RuleId == "MCPP026");
    }

    [Fact]
    public void ListedResources_DescriptionAndName_WithResources()
    {
        var findings = Lint(new LintListedContracts { Resources = [R("file:///readme.txt", name: "", description: null)] }, new LintOptions { LintResources = true });

        Assert.Equal(["MCPP025", "MCPP027"], findings.Select(f => f.RuleId).Order(StringComparer.Ordinal));
        Assert.All(findings, f => Assert.Equal(LintTargetKind.Resource, f.Kind));
    }

    [Fact]
    public void MCPP026_DuplicateResources_WithResources()
    {
        var findings = Lint(new LintListedContracts { Resources = [R("file:///a.txt"), R("file:///a.txt")] }, new LintOptions { LintResources = true });

        Assert.Equal("MCPP026", Assert.Single(findings).RuleId);
    }

    [Fact]
    public void MCPP028_GoodIcons_NoFindings()
    {
        var icons = new List<Icon> { I("https://example.com/icon.png", "image/png", "dark", "48x48", "any"), I("data:image/svg+xml;base64,PHN2Zz4=") };

        Assert.Empty(Lint(new LintListedContracts { Tools = [new Tool { Name = "get_forecast", Description = "Gets the forecast for a city.", Icons = icons }] }));
    }

    [Fact]
    public void MCPP028_BadIconFields()
    {
        var icons = new List<Icon> { I("ftp://example.com/i.png", "png", "Dark", "48", "48x"), I("") };

        var findings = Lint(new LintListedContracts { Tools = [new Tool { Name = "get_forecast", Icons = icons }] });

        Assert.Equal(
            ["icons[0].mimeType", "icons[0].sizes[0]", "icons[0].sizes[1]", "icons[0].src", "icons[0].theme", "icons[1].src"],
            findings.Where(f => f.RuleId == "MCPP028").Select(f => f.ParameterName).Order(StringComparer.Ordinal));
        Assert.All(findings.Where(f => f.RuleId == "MCPP028"), f => Assert.Equal((LintSeverity.Warning, LintTargetKind.Tool), (f.Severity, f.Kind)));
    }

    [Fact]
    public void MCPP028_PromptAndTemplateIcons()
    {
        var contracts = new LintListedContracts
        {
            Prompts = [new Prompt { Name = "plan_trip", Description = "Asks the model to plan what to pack for a trip.", Icons = [I("/icon.png")] }],
            ResourceTemplates = [T("weather://cities", icons: [I("icons/city.png")])],
        };

        var findings = Lint(contracts);

        Assert.Equal([LintTargetKind.Prompt, LintTargetKind.ResourceTemplate], findings.Select(f => f.Kind).Order());
        Assert.All(findings, f => Assert.Equal("MCPP028", f.RuleId));
    }

    [Fact]
    public void MCPP028_ResourceIcons_OnlyWithResources()
    {
        var contracts = new LintListedContracts { Resources = [R("file:///a.txt", icons: [I("/i.png")])] };

        Assert.Empty(Lint(contracts));
        Assert.Equal("MCPP028", Assert.Single(Lint(contracts, new LintOptions { LintResources = true })).RuleId);
    }

    [Fact]
    public void MCPP028_MissingIconsArray_NoFinding()
    {
        Assert.Empty(Lint(new LintListedContracts { Tools = [new Tool { Name = "get_forecast", Description = "Gets the forecast for a city." }] }));
    }

    [Fact]
    public async Task Host_LintsResourceTemplates_FromSampleServer()
    {
        await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithWeatherFeatures(), TestContext.Current.CancellationToken);

        var contracts = await ListedContracts.ListAsync(probe.Client, includeResources: true, TestContext.Current.CancellationToken);
        var report = await probe.LintToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        // The SDK lists a resource without template expressions in resources/list, not resources/templates/list.
        Assert.NotNull(contracts.ResourceTemplates);
        Assert.Empty(contracts.ResourceTemplates);
        Assert.Contains(contracts.Resources!, r => r.Uri == "weather://cities");
        Assert.Empty(report.Findings);
    }

    [Fact]
    public async Task Listing_NoResourcesCapability_DoesNotListTemplates()
    {
        await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithToolsFromAssembly(typeof(WeatherTools).Assembly), TestContext.Current.CancellationToken);

        var contracts = await ListedContracts.ListAsync(probe.Client, includeResources: true, TestContext.Current.CancellationToken);

        Assert.Null(contracts.ResourceTemplates);
        Assert.Null(contracts.Resources);
    }

    [Fact]
    public void FindingToString_EmptyIdentity_ShowsPlaceholder()
    {
        var finding = Assert.Single(Lint(new LintListedContracts { ResourceTemplates = [T("")] }), f => f.RuleId == "MCPP026");

        Assert.StartsWith("error MCPP026 resource template (empty):", finding.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public void HtmlReport_EmptyIdentity_ShowsPlaceholder()
    {
        var report = ToolLinter.Lint(EmptySurface, new LintListedContracts { ResourceTemplates = [T("")] });

        Assert.Contains("resource template (empty)", report.ToHtml(), StringComparison.Ordinal);
    }

}
