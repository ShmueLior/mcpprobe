using McpProbe.Snapshots;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class SuggestedVersionBumpTests
{
    [Fact]
    public void Unchanged_SuggestsNone()
    {
        var diff = Diff(Tool("t"), Tool("t"));

        Assert.Equal(SuggestedVersionBump.None, diff.SuggestedVersionBump);
    }

    [Fact]
    public void DescriptionOnlyChange_SuggestsPatch()
    {
        var diff = Diff(Tool("t", description: "Old."), Tool("t", description: "New."));

        Assert.Equal(SuggestedVersionBump.Patch, diff.SuggestedVersionBump);
    }

    [Fact]
    public void AddedTool_SuggestsMinor()
    {
        var diff = ToolSurfaceComparer.Compare(Surface(Tool("a")), Surface(Tool("a"), Tool("b")));

        Assert.Equal(SuggestedVersionBump.Minor, diff.SuggestedVersionBump);
    }

    [Fact]
    public void AddedOptionalProperty_SuggestsMinor()
    {
        var diff = Diff(
            Tool("t", """{"type":"object"}"""),
            Tool("t", """{"type":"object","properties":{"note":{"type":"string"}}}"""));

        Assert.Equal(SuggestedVersionBump.Minor, diff.SuggestedVersionBump);
    }

    [Fact]
    public void UnclassifiedKeywordChange_SuggestsMajor_EvenWithoutABreakingChange()
    {
        var diff = Diff(
            Tool("t", """{"type":"object","properties":{"p":{"type":"string"}}}"""),
            Tool("t", """{"type":"object","properties":{"p":{"type":"string","patternProperties":{"^x":{}}}}}"""));

        Assert.Contains(diff.Changes, c => c.Kind == ToolSurfaceChangeKind.KeywordChanged);
        Assert.False(diff.HasBreakingChanges);
        Assert.Equal(SuggestedVersionBump.Major, diff.SuggestedVersionBump);
    }

    [Fact]
    public void RemovedTool_SuggestsMajor()
    {
        var diff = ToolSurfaceComparer.Compare(Surface(Tool("a"), Tool("b")), Surface(Tool("a")));

        Assert.Equal(SuggestedVersionBump.Major, diff.SuggestedVersionBump);
    }

    [Fact]
    public void AddedRequiredProperty_IsBreaking_SuggestsMajor_EvenWithAnAddedTool()
    {
        var diff = ToolSurfaceComparer.Compare(
            Surface(Tool("t", """{"type":"object"}""")),
            Surface(
                Tool("t", """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}"""),
                Tool("new")));

        Assert.Equal(SuggestedVersionBump.Major, diff.SuggestedVersionBump);
    }

    [Fact]
    public void ToReport_IncludesSuggestedBump()
    {
        var diff = ToolSurfaceComparer.Compare(Surface(Tool("a")), Surface(Tool("a"), Tool("b")));

        Assert.Contains("Suggested version bump: minor.", diff.ToReport(), StringComparison.Ordinal);
    }

    [Fact]
    public void ToHtml_IncludesSuggestedBump()
    {
        var diff = ToolSurfaceComparer.Compare(Surface(Tool("a")), Surface(Tool("a"), Tool("b")));

        Assert.Contains("Suggested version bump: minor.", diff.ToHtml(), StringComparison.Ordinal);
    }

    [Fact]
    public void ToJson_IncludesSuggestedBump()
    {
        var diff = ToolSurfaceComparer.Compare(Surface(Tool("a")), Surface(Tool("a"), Tool("b")));

        Assert.Contains("\"suggestedVersionBump\": \"minor\"", diff.ToJson(), StringComparison.Ordinal);
    }
}
