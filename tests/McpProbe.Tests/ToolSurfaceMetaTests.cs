using System.Text.Json.Nodes;
using McpProbe.Snapshots;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class ToolSurfaceMetaTests
{
    [Fact]
    public void ToJson_OmitsMetaWhenTheToolHasNone()
    {
        var json = Surface(Tool("plain")).ToJson();

        Assert.DoesNotContain("_meta", json, StringComparison.Ordinal);
        Assert.Null(Assert.Single(Surface(Tool("plain")).Tools).Meta);
    }

    [Fact]
    public void ToJson_WritesMetaAfterIconsInSpecFieldOrder()
    {
        var tool = Tool("weather");
        tool.Meta = new JsonObject { ["progressToken"] = "abc", ["nested"] = new JsonObject { ["z"] = 1, ["a"] = 2 } };

        var json = Surface(tool).ToJson();

        Assert.Contains(
            """
                  "_meta": {
                    "nested": {
                      "a": 2,
                      "z": 1
                    },
                    "progressToken": "abc"
                  }
            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            json,
            StringComparison.Ordinal);
        var inputSchemaAt = json.IndexOf("\"inputSchema\"", StringComparison.Ordinal);
        var metaAt = json.IndexOf("\"_meta\"", StringComparison.Ordinal);
        Assert.True(metaAt > inputSchemaAt);
    }

    [Fact]
    public void Parse_RoundTripsMetaAndTreatsEmptyObjectAsNone()
    {
        var tool = Tool("weather");
        tool.Meta = new JsonObject { ["a"] = 1, ["b"] = "x" };
        var surface = Surface(tool);
        var parsed = ToolSurface.Parse(surface.ToJson());

        Assert.Equal(surface.ToJson(), parsed.ToJson());
        Assert.False(ToolSurfaceComparer.Compare(surface, parsed).HasChanges);
        var meta = Assert.Single(parsed.Tools).Meta;
        Assert.NotNull(meta);

        var empty = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"a","_meta":{}}]}""");
        Assert.Null(Assert.Single(empty.Tools).Meta);
        Assert.DoesNotContain("_meta", empty.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_OldSnapshotWithoutMeta_MatchesAToolWithNoMeta()
    {
        var baseline = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"a","description":"A test tool that does something useful.","inputSchema":{"type":"object"}}]}""");
        var current = Surface(Tool("a"));

        Assert.False(ToolSurfaceComparer.Compare(baseline, current).HasChanges);
    }

    [Theory]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","_meta":[]}]}""")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","_meta":"x"}]}""")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","_meta":1}]}""")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","_meta":null}]}""")]
    public void Parse_RejectsInvalidMeta(string json)
    {
        var error = Assert.Throws<FormatException>(() => ToolSurface.Parse(json));
        Assert.Contains("must be an object", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MetaAdded_IsNonBreaking_AndShowsBeforeAndAfter()
    {
        var old = Tool("t");
        var cur = Tool("t");
        cur.Meta = new JsonObject { ["x"] = 1 };

        var change = Assert.Single(Diff(old, cur).Changes);

        Assert.Equal(ToolSurfaceChangeKind.MetaChanged, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
        Assert.Equal("Meta changed from (unset) to {\"x\":1}.", change.Message);
        Assert.False(Diff(old, cur).HasBreakingChanges);
    }

    [Fact]
    public void MetaRemoved_IsNonBreaking()
    {
        var old = Tool("t");
        old.Meta = new JsonObject { ["x"] = 1 };
        var change = Assert.Single(Diff(old, Tool("t")).Changes);

        Assert.Equal(ToolSurfaceChangeKind.MetaChanged, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
        Assert.Contains("to (unset)", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MetaValueChanged_IsNonBreaking_BothDirections()
    {
        var old = Tool("t");
        old.Meta = new JsonObject { ["x"] = 1 };
        var cur = Tool("t");
        cur.Meta = new JsonObject { ["x"] = 2 };

        var forward = Assert.Single(Diff(old, cur).Changes);
        Assert.Equal(ToolSurfaceChangeKind.MetaChanged, forward.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, forward.Severity);

        var backward = Assert.Single(Diff(cur, old).Changes);
        Assert.Equal(ToolSurfaceChangeKind.MetaChanged, backward.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, backward.Severity);
    }

    [Fact]
    public void EmptyMetaAndOmittedMeta_AreEqual()
    {
        var omitted = Tool("t");
        var empty = Tool("t");
        empty.Meta = new JsonObject();

        Assert.False(Diff(omitted, empty).HasChanges);
    }

    [Fact]
    public void NestedMeta_KeyOrderDoesNotProduceFalseDiff()
    {
        var old = Tool("t");
        old.Meta = new JsonObject { ["outer"] = new JsonObject { ["b"] = 2, ["a"] = 1 } };
        var cur = Tool("t");
        cur.Meta = new JsonObject { ["outer"] = new JsonObject { ["a"] = 1, ["b"] = 2 } };

        Assert.False(Diff(old, cur).HasChanges);
    }

    [Fact]
    public void MetaChange_DoesNotFailUnlessNonBreakingChangesFailTheCheck()
    {
        var old = Tool("t");
        var cur = Tool("t");
        cur.Meta = new JsonObject { ["x"] = 1 };
        var diff = Diff(old, cur);

        Assert.True(diff.HasChanges);
        Assert.False(diff.HasBreakingChanges);
        Assert.Equal(ToolSurfaceChangeKind.MetaChanged, Assert.Single(diff.Changes).Kind);
    }
}
