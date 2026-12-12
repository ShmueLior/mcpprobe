using McpProbe.Snapshots;
using ModelContextProtocol.Protocol;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class ToolSurfacePromptsAndResourcesTests
{
    private static Prompt Prompt(string name, string? title = null, string? description = "A test prompt that does something useful.", IList<PromptArgument>? arguments = null) =>
        new() { Name = name, Title = title, Description = description, Arguments = arguments };

    private static PromptArgument Argument(string name, string? description = "An argument.", bool required = false) =>
        new() { Name = name, Description = description, Required = required };

    private static ResourceTemplate Template(string uriTemplate, string name = "template", string? title = null, string? description = "A test resource template.", string? mimeType = null) =>
        new() { UriTemplate = uriTemplate, Name = name, Title = title, Description = description, MimeType = mimeType };

    private static Resource Resource(string uri, string name = "resource", string? title = null, string? description = "A test resource.", string? mimeType = null) =>
        new() { Uri = uri, Name = name, Title = title, Description = description, MimeType = mimeType };

    private static ToolSurface SurfaceWith(IEnumerable<Prompt>? prompts = null, IEnumerable<ResourceTemplate>? templates = null, IEnumerable<Resource>? resources = null) =>
        ToolSurface.FromTools([Tool("t")], prompts, templates, resources);

    // --- Round-trip and legacy compatibility -----------------------------------------------------------------

    [Fact]
    public void ToJson_OmitsPromptsResourceTemplatesAndResourcesWhenNotCaptured()
    {
        var json = Surface(Tool("t")).ToJson();

        Assert.DoesNotContain("\"prompts\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"resourceTemplates\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"resources\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_RoundTripsPromptsResourceTemplatesAndResources()
    {
        var surface = SurfaceWith(
            prompts: [Prompt("greet", title: "Greet", arguments: [Argument("name", required: true)])],
            templates: [Template("file:///{path}", mimeType: "text/plain")],
            resources: [Resource("file:///readme.md", mimeType: "text/markdown")]);

        var parsed = ToolSurface.Parse(surface.ToJson());

        Assert.Equal(surface.ToJson(), parsed.ToJson());
        Assert.False(ToolSurfaceComparer.Compare(surface, parsed).HasChanges);

        var prompt = Assert.Single(parsed.Prompts!);
        Assert.Equal("greet", prompt.Name);
        Assert.Equal("Greet", prompt.Title);
        var argument = Assert.Single(prompt.Arguments!);
        Assert.Equal("name", argument.Name);
        Assert.True(argument.Required);

        var template = Assert.Single(parsed.ResourceTemplates!);
        Assert.Equal("file:///{path}", template.UriTemplate);
        Assert.Equal("text/plain", template.MimeType);

        var resource = Assert.Single(parsed.Resources!);
        Assert.Equal("file:///readme.md", resource.Uri);
        Assert.Equal("text/markdown", resource.MimeType);
    }

    [Fact]
    public void Parse_LegacyToolOnlySnapshot_HasNullPromptsResourceTemplatesAndResources()
    {
        var legacy = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"a","description":"A test tool that does something useful.","inputSchema":{"type":"object"}}]}""");

        Assert.Null(legacy.Prompts);
        Assert.Null(legacy.ResourceTemplates);
        Assert.Null(legacy.Resources);
    }

    [Fact]
    public void Compare_LegacyBaselineAgainstCurrentWithPrompts_ReportsNoPromptChanges()
    {
        // The baseline predates this feature (no 'prompts' key at all), so it must not look like "every prompt was removed."
        var baseline = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"t","description":"A test tool that does something useful.","inputSchema":{"type":"object"}}]}""");
        var current = SurfaceWith(prompts: [Prompt("greet")]);

        var diff = ToolSurfaceComparer.Compare(baseline, current);

        Assert.False(diff.HasChanges);
    }

    [Fact]
    public void Compare_ResourcesOptedOutOnOneSide_ReportsNoResourceChanges()
    {
        var baseline = SurfaceWith(resources: [Resource("file:///a.txt")]);
        var current = SurfaceWith(); // opted out this time: Resources is null, not empty

        var diff = ToolSurfaceComparer.Compare(baseline, current);

        Assert.False(diff.HasChanges);
    }

    [Fact]
    public void Compare_BaselineHasPromptsButServerDroppedTheCapability_ReportsPromptsRemoved()
    {
        // Unlike a legacy baseline (null), a real baseline that captured prompts is something to compare
        // against: a current side with Prompts == null because the server no longer has the capability is a
        // real, reportable loss, not "not captured."
        var baseline = SurfaceWith(prompts: [Prompt("greet")]);
        var current = ToolSurface.FromTools([Tool("t")], prompts: null, resourceTemplates: null, resources: null);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.PromptRemoved, change.Kind);
        Assert.Equal(ChangeSeverity.Breaking, change.Severity);
        Assert.Equal("greet", change.ToolName);
    }

    [Fact]
    public void Compare_BaselineHasResourceTemplatesButServerDroppedTheCapability_ReportsTemplatesRemoved()
    {
        var baseline = SurfaceWith(templates: [Template("file:///{path}")]);
        var current = ToolSurface.FromTools([Tool("t")], prompts: null, resourceTemplates: null, resources: null);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.ResourceTemplateRemoved, change.Kind);
        Assert.Equal(ChangeSeverity.Breaking, change.Severity);
    }

    // --- Prompts ----------------------------------------------------------------------------------------------

    [Fact]
    public void PromptRemoved_IsBreaking()
    {
        var baseline = SurfaceWith(prompts: [Prompt("greet")]);
        var current = SurfaceWith(prompts: []);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.PromptRemoved, change.Kind);
        Assert.Equal(ChangeSeverity.Breaking, change.Severity);
        Assert.Equal("greet", change.ToolName);
    }

    [Fact]
    public void PromptAdded_IsNonBreaking()
    {
        var baseline = SurfaceWith(prompts: []);
        var current = SurfaceWith(prompts: [Prompt("greet")]);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.PromptAdded, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
    }

    [Fact]
    public void PromptArgumentRemoved_IsBreaking()
    {
        var baseline = SurfaceWith(prompts: [Prompt("greet", arguments: [Argument("name")])]);
        var current = SurfaceWith(prompts: [Prompt("greet", arguments: [])]);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.PromptArgumentRemoved, change.Kind);
        Assert.Equal(ChangeSeverity.Breaking, change.Severity);
        Assert.Equal("name", change.Path);
    }

    [Fact]
    public void PromptArgumentAdded_Required_IsBreaking()
    {
        var baseline = SurfaceWith(prompts: [Prompt("greet", arguments: [])]);
        var current = SurfaceWith(prompts: [Prompt("greet", arguments: [Argument("name", required: true)])]);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.PromptArgumentAdded, change.Kind);
        Assert.Equal(ChangeSeverity.Breaking, change.Severity);
    }

    [Fact]
    public void PromptArgumentAdded_Optional_IsNonBreaking()
    {
        var baseline = SurfaceWith(prompts: [Prompt("greet", arguments: [])]);
        var current = SurfaceWith(prompts: [Prompt("greet", arguments: [Argument("name", required: false)])]);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.PromptArgumentAdded, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
    }

    [Fact]
    public void PromptArgumentBecameRequired_IsBreaking_AndBecameOptionalIsNonBreaking()
    {
        var optional = SurfaceWith(prompts: [Prompt("greet", arguments: [Argument("name", required: false)])]);
        var required = SurfaceWith(prompts: [Prompt("greet", arguments: [Argument("name", required: true)])]);

        var forward = Assert.Single(ToolSurfaceComparer.Compare(optional, required).Changes);
        Assert.Equal(ToolSurfaceChangeKind.PromptArgumentBecameRequired, forward.Kind);
        Assert.Equal(ChangeSeverity.Breaking, forward.Severity);

        var backward = Assert.Single(ToolSurfaceComparer.Compare(required, optional).Changes);
        Assert.Equal(ToolSurfaceChangeKind.PromptArgumentBecameOptional, backward.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, backward.Severity);
    }

    [Fact]
    public void PromptArgumentDescriptionChanged_IsNonBreaking()
    {
        var baseline = SurfaceWith(prompts: [Prompt("greet", arguments: [Argument("name", description: "old")])]);
        var current = SurfaceWith(prompts: [Prompt("greet", arguments: [Argument("name", description: "new")])]);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.PromptArgumentDescriptionChanged, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
    }

    [Fact]
    public void PromptTitleAndDescriptionChanges_AreNonBreaking()
    {
        var baseline = SurfaceWith(prompts: [Prompt("greet", title: "Old", description: "old")]);
        var current = SurfaceWith(prompts: [Prompt("greet", title: "New", description: "new")]);

        var diff = ToolSurfaceComparer.Compare(baseline, current);

        Assert.False(diff.HasBreakingChanges);
        Assert.Contains(diff.Changes, c => c.Kind == ToolSurfaceChangeKind.PromptTitleChanged);
        Assert.Contains(diff.Changes, c => c.Kind == ToolSurfaceChangeKind.PromptDescriptionChanged);
    }

    [Fact]
    public void DuplicatePromptName_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => SurfaceWith(prompts: [Prompt("greet"), Prompt("greet")]));
    }

    [Fact]
    public void DuplicatePromptArgumentName_ThrowsArgumentExceptionAtCapture_InsteadOfCrashingDuringCompare()
    {
        var ex = Assert.Throws<ArgumentException>(() => SurfaceWith(
            prompts: [Prompt("greet", arguments: [Argument("name"), Argument("name")])]));

        Assert.Contains("name", ex.Message, StringComparison.Ordinal);
        Assert.Contains("greet", ex.Message, StringComparison.Ordinal);
    }

    // --- Resource templates -------------------------------------------------------------------------------------

    [Fact]
    public void ResourceTemplateRemoved_IsBreaking_AndAddedIsNonBreaking()
    {
        var baseline = SurfaceWith(templates: [Template("file:///{path}")]);
        var current = SurfaceWith(templates: []);

        var removed = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);
        Assert.Equal(ToolSurfaceChangeKind.ResourceTemplateRemoved, removed.Kind);
        Assert.Equal(ChangeSeverity.Breaking, removed.Severity);

        var added = Assert.Single(ToolSurfaceComparer.Compare(current, baseline).Changes);
        Assert.Equal(ToolSurfaceChangeKind.ResourceTemplateAdded, added.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, added.Severity);
    }

    [Fact]
    public void ResourceTemplateMimeTypeAdded_IsNonBreaking_AndRemovedIsBreaking()
    {
        var noMime = SurfaceWith(templates: [Template("file:///{path}", mimeType: null)]);
        var withMime = SurfaceWith(templates: [Template("file:///{path}", mimeType: "text/plain")]);

        var added = Assert.Single(ToolSurfaceComparer.Compare(noMime, withMime).Changes);
        Assert.Equal(ToolSurfaceChangeKind.ResourceTemplateChanged, added.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, added.Severity);

        var removed = Assert.Single(ToolSurfaceComparer.Compare(withMime, noMime).Changes);
        Assert.Equal(ToolSurfaceChangeKind.ResourceTemplateChanged, removed.Kind);
        Assert.Equal(ChangeSeverity.Breaking, removed.Severity);
    }

    [Fact]
    public void ResourceTemplateMimeTypeChanged_IsBreaking()
    {
        var old = SurfaceWith(templates: [Template("file:///{path}", mimeType: "text/plain")]);
        var current = SurfaceWith(templates: [Template("file:///{path}", mimeType: "text/markdown")]);

        var change = Assert.Single(ToolSurfaceComparer.Compare(old, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.ResourceTemplateChanged, change.Kind);
        Assert.Equal(ChangeSeverity.Breaking, change.Severity);
    }

    [Fact]
    public void ResourceTemplateNameTitleOrDescriptionChanged_IsNonBreaking()
    {
        var baseline = SurfaceWith(templates: [Template("file:///{path}", name: "old", title: "Old", description: "old")]);
        var current = SurfaceWith(templates: [Template("file:///{path}", name: "new", title: "New", description: "new")]);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.ResourceTemplateChanged, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
    }

    [Fact]
    public void DuplicateResourceTemplateUri_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => SurfaceWith(templates: [Template("file:///{path}"), Template("file:///{path}")]));
    }

    // --- Listed resources (opt-in) -------------------------------------------------------------------------------

    [Fact]
    public void ResourceRemoved_IsBreaking_AndAddedIsNonBreaking()
    {
        var baseline = SurfaceWith(resources: [Resource("file:///a.txt")]);
        var current = SurfaceWith(resources: []);

        var removed = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);
        Assert.Equal(ToolSurfaceChangeKind.ResourceRemoved, removed.Kind);
        Assert.Equal(ChangeSeverity.Breaking, removed.Severity);

        var added = Assert.Single(ToolSurfaceComparer.Compare(current, baseline).Changes);
        Assert.Equal(ToolSurfaceChangeKind.ResourceAdded, added.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, added.Severity);
    }

    [Fact]
    public void ResourceMimeTypeChanged_IsBreaking()
    {
        var baseline = SurfaceWith(resources: [Resource("file:///a.txt", mimeType: "text/plain")]);
        var current = SurfaceWith(resources: [Resource("file:///a.txt", mimeType: "text/markdown")]);

        var change = Assert.Single(ToolSurfaceComparer.Compare(baseline, current).Changes);

        Assert.Equal(ToolSurfaceChangeKind.ResourceChanged, change.Kind);
        Assert.Equal(ChangeSeverity.Breaking, change.Severity);
    }

    [Fact]
    public void DuplicateResourceUri_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => SurfaceWith(resources: [Resource("file:///a.txt"), Resource("file:///a.txt")]));
    }
}
