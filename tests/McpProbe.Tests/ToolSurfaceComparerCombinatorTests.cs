using McpProbe.Snapshots;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

/// <summary><c>allOf</c> is merged into the parent when possible; <c>anyOf</c>/<c>oneOf</c> alternatives are matched branch by branch.</summary>
public sealed class ToolSurfaceComparerCombinatorTests
{
    private static string Param(string keywords) =>
        "{\"type\":\"object\",\"properties\":{\"p\":{" + keywords + "}}}";

    private static ToolSurfaceDiff InputDiff(string before, string after) =>
        ToolSurfaceComparer.Compare(Surface(Tool("t", Param(before))), Surface(Tool("t", Param(after))));

    private static ToolSurfaceDiff OutputDiff(string before, string after) =>
        ToolSurfaceComparer.Compare(Surface(Tool("t", outputSchema: Param(before))), Surface(Tool("t", outputSchema: Param(after))));

    private static ToolSurfaceChange Input(string before, string after) => Assert.Single(InputDiff(before, after).Changes);

    [Fact]
    public void AllOf_SingleBranchChange_IsClassifiedLikeInline()
    {
        var change = Input("\"allOf\":[{\"minLength\":1}]", "\"allOf\":[{\"minLength\":2}]");
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.Breaking, "input.p"), (change.Kind, change.Severity, change.Path));
        Assert.EndsWith("(tighter).", change.Message, StringComparison.Ordinal);

        var looser = Input("\"allOf\":[{\"minLength\":2}]", "\"allOf\":[{\"minLength\":1}]");
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.NonBreaking), (looser.Kind, looser.Severity));

        Assert.Equal(ChangeSeverity.NonBreaking, Assert.Single(OutputDiff("\"allOf\":[{\"minLength\":1}]", "\"allOf\":[{\"minLength\":2}]").Changes).Severity);
        Assert.Equal(ChangeSeverity.Breaking, Assert.Single(OutputDiff("\"allOf\":[{\"minLength\":2}]", "\"allOf\":[{\"minLength\":1}]").Changes).Severity);
    }

    [Fact]
    public void AllOf_BranchAdded_IsBreakingOnInput_NonBreakingOnOutput_RemovedIsReverse()
    {
        var added = Input("\"allOf\":[{\"type\":\"string\"}]", "\"allOf\":[{\"type\":\"string\"},{\"minLength\":3}]");
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.Breaking, "input.p"), (added.Kind, added.Severity, added.Path));
        Assert.EndsWith("(tighter).", added.Message, StringComparison.Ordinal);
        Assert.Equal(ChangeSeverity.NonBreaking, Assert.Single(OutputDiff("\"allOf\":[{\"type\":\"string\"}]", "\"allOf\":[{\"type\":\"string\"},{\"minLength\":3}]").Changes).Severity);

        var removed = Input("\"allOf\":[{\"type\":\"string\"},{\"minLength\":3}]", "\"allOf\":[{\"type\":\"string\"}]");
        Assert.Equal(ChangeSeverity.NonBreaking, removed.Severity);
        Assert.EndsWith("(looser).", removed.Message, StringComparison.Ordinal);
        Assert.Equal(ChangeSeverity.Breaking, Assert.Single(OutputDiff("\"allOf\":[{\"type\":\"string\"},{\"minLength\":3}]", "\"allOf\":[{\"type\":\"string\"}]").Changes).Severity);
    }

    [Fact]
    public void AllOf_DifferingBranchCountsWithAConflict_FallBackToUnclassified()
    {
        // Two branches disagree on "minLength" (a plain keyword, not merge-aware), which conflicts, and the branch
        // counts differ, so there's no way to align them pairwise either.
        var change = Input("\"allOf\":[{\"minLength\":1}]", "\"allOf\":[{\"minLength\":1},{\"minLength\":2}]");
        Assert.Equal((ToolSurfaceChangeKind.KeywordChanged, ChangeSeverity.NonBreaking), (change.Kind, change.Severity));
        Assert.Contains("review by hand", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AllOf_SameBranchCountWithAConflict_FallsBackToPairwiseComparison()
    {
        // Each side's two branches set "format" to different values, which conflicts during the merge (format
        // isn't one of the mergeable keywords), but both sides have the same branch count, so the branches are
        // still aligned pairwise and compared index by index instead of giving up entirely.
        var diff = InputDiff(
            "\"allOf\":[{\"format\":\"date\"},{\"format\":\"date-time\"}]",
            "\"allOf\":[{\"format\":\"date\"},{\"format\":\"uri\"}]");

        var change = Assert.Single(diff.Changes);
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.Breaking, "input.p[allOf:1]"), (change.Kind, change.Severity, change.Path));
        Assert.EndsWith("(neither tighter nor looser).", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AllOf_SelfReference_Terminates()
    {
        var schema = Param("\"allOf\":[{\"$ref\":\"#\"}]");
        var diff = ToolSurfaceComparer.Compare(Surface(Tool("t", schema)), Surface(Tool("t", schema)));
        Assert.False(diff.HasChanges, diff.ToReport());
    }

    [Fact]
    public void AnyOf_BranchAdded_IsNonBreakingOnInput_BreakingOnOutput_RemovedIsReverse()
    {
        var added = Input("\"anyOf\":[{\"type\":\"string\"}]", "\"anyOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]");
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.NonBreaking, "input.p"), (added.Kind, added.Severity, added.Path));
        Assert.Contains("gained a branch", added.Message, StringComparison.Ordinal);
        Assert.EndsWith("(looser).", added.Message, StringComparison.Ordinal);
        Assert.Equal(ChangeSeverity.Breaking, Assert.Single(OutputDiff("\"anyOf\":[{\"type\":\"string\"}]", "\"anyOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]").Changes).Severity);

        var removed = Input("\"anyOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]", "\"anyOf\":[{\"type\":\"string\"}]");
        Assert.Equal(ChangeSeverity.Breaking, removed.Severity);
        Assert.Contains("lost a branch", removed.Message, StringComparison.Ordinal);
        Assert.EndsWith("(tighter).", removed.Message, StringComparison.Ordinal);
        Assert.Equal(ChangeSeverity.NonBreaking, Assert.Single(OutputDiff("\"anyOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]", "\"anyOf\":[{\"type\":\"string\"}]").Changes).Severity);
    }

    [Fact]
    public void AnyOf_OptionalNullPattern_NeverBreaksInput()
    {
        // The PM's must-pass case: widening a schema to accept null (anyOf [T, null]) must never be breaking for
        // inputs, whichever side is written as the plain schema and whichever as the anyOf.
        var plainToUnion = Input("\"type\":\"string\"", "\"anyOf\":[{\"type\":\"string\"},{\"type\":\"null\"}]");
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.NonBreaking), (plainToUnion.Kind, plainToUnion.Severity));
        Assert.Contains("gained a branch", plainToUnion.Message, StringComparison.Ordinal);

        var unionToPlain = Input("\"anyOf\":[{\"type\":\"string\"},{\"type\":\"null\"}]", "\"type\":\"string\"");
        Assert.Equal(ChangeSeverity.Breaking, unionToPlain.Severity);
        Assert.Contains("lost a branch", unionToPlain.Message, StringComparison.Ordinal);

        Assert.Equal(ChangeSeverity.Breaking, Assert.Single(OutputDiff("\"type\":\"string\"", "\"anyOf\":[{\"type\":\"string\"},{\"type\":\"null\"}]").Changes).Severity);
        Assert.Equal(ChangeSeverity.NonBreaking, Assert.Single(OutputDiff("\"anyOf\":[{\"type\":\"string\"},{\"type\":\"null\"}]", "\"type\":\"string\"").Changes).Severity);
    }

    [Fact]
    public void OneOf_DisjointBranchAdded_IsNonBreakingOnInput()
    {
        var change = Input("\"oneOf\":[{\"type\":\"string\"}]", "\"oneOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]");
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.NonBreaking), (change.Kind, change.Severity));
        Assert.Contains("gained a branch", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OneOf_DisjointBranchAdded_ByDiscriminator_IsNonBreakingOnInput()
    {
        var before = "\"oneOf\":[{\"type\":\"object\",\"properties\":{\"kind\":{\"const\":\"cat\"}}}]";
        var after = "\"oneOf\":[{\"type\":\"object\",\"properties\":{\"kind\":{\"const\":\"cat\"}}},{\"type\":\"object\",\"properties\":{\"kind\":{\"const\":\"dog\"}}}]";

        var change = Input(before, after);
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.NonBreaking), (change.Kind, change.Severity));
    }

    [Fact]
    public void OneOf_OverlappingBranchAdded_FallsBackToUnclassified()
    {
        var before = "\"oneOf\":[{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}}}]";
        var after = "\"oneOf\":[{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}}},{\"type\":\"object\",\"properties\":{\"b\":{\"type\":\"string\"}}}]";

        var change = Input(before, after);
        Assert.Equal((ToolSurfaceChangeKind.KeywordChanged, ChangeSeverity.NonBreaking), (change.Kind, change.Severity));
        Assert.Contains("review by hand", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConstraintTightened_InsideAMatchedBranch_IsReportedAtItsIndexPath()
    {
        var diff = ToolSurfaceComparer.Compare(
            Surface(Tool("t", """{"type":"object","properties":{"x":{"anyOf":[{"type":"string"},{"type":"integer","minimum":1}]}}}""")),
            Surface(Tool("t", """{"type":"object","properties":{"x":{"anyOf":[{"type":"string"},{"type":"integer","minimum":5}]}}}""")));

        var change = Assert.Single(diff.Changes);
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.Breaking, "input.x[anyOf:1]"), (change.Kind, change.Severity, change.Path));
    }

    [Fact]
    public void ReorderedBranches_WithNoContentChange_ProduceNoDiff()
    {
        Assert.False(InputDiff(
            "\"anyOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]",
            "\"anyOf\":[{\"type\":\"integer\"},{\"type\":\"string\"}]").HasChanges);
    }

    [Fact]
    public void CombinatorBranch_ThatIsARef_IsFollowed_AndReportedAtTheUsePath()
    {
        var before = """{"type":"object","properties":{"x":{"anyOf":[{"type":"boolean"},{"$ref":"#/$defs/a"}]}},"$defs":{"a":{"type":"string"}}}""";
        var after = before.Replace("\"type\":\"string\"", "\"type\":\"integer\"", StringComparison.Ordinal);

        var diff = ToolSurfaceComparer.Compare(Surface(Tool("t", before)), Surface(Tool("t", after)));

        var change = Assert.Single(diff.Changes);
        Assert.Equal((ToolSurfaceChangeKind.TypeChanged, ChangeSeverity.Breaking, "input.x[anyOf:1]"), (change.Kind, change.Severity, change.Path));
    }

    [Fact]
    public void MutuallyRecursiveSchemas_CombinedWithAnyOfAndOneOf_Terminate()
    {
        var mutual = """
            {"type":"object","properties":{"a":{"anyOf":[{"$ref":"#/$defs/a"},{"type":"null"}]}},
            "$defs":{"a":{"type":"object","properties":{"b":{"oneOf":[{"$ref":"#/$defs/b"}]}}},
            "b":{"type":"object","properties":{"a":{"$ref":"#/$defs/a"},"x":{"type":"string"}}}}}
            """;

        var diff = ToolSurfaceComparer.Compare(Surface(Tool("t", mutual)), Surface(Tool("t", mutual)));
        Assert.False(diff.HasChanges, diff.ToReport());
    }

    [Fact]
    public void AmbiguousUnmatchedBranches_FallBackToUnclassified()
    {
        // Two branches on each side, none sharing a discriminator, a unique type or a ref, and none canonically
        // equal across sides, so there's no reliable way to pair them up.
        var before = """
            "anyOf":[
                {"type":"object","properties":{"a":{"type":"string"}}},
                {"type":"object","properties":{"b":{"type":"string"}}}]
            """;
        var after = """
            "anyOf":[
                {"type":"object","properties":{"c":{"type":"string"}}},
                {"type":"object","properties":{"d":{"type":"string"}}}]
            """;

        var change = Input(before, after);
        Assert.Equal((ToolSurfaceChangeKind.KeywordChanged, ChangeSeverity.NonBreaking), (change.Kind, change.Severity));
        Assert.Contains("review by hand", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnyOf_ChangingToOneOf_SameBranches_IsTighter_UnlessBranchesAreDisjoint()
    {
        // The branches overlap (both are untyped objects with no discriminator), so anyOf -> oneOf is a real
        // restriction: a value that used to match "at least one" branch must now match "exactly one".
        var overlapping = Input(
            "\"anyOf\":[{\"type\":\"object\"},{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}}}]",
            "\"oneOf\":[{\"type\":\"object\"},{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}}}]");
        Assert.Equal((ToolSurfaceChangeKind.ConstraintChanged, ChangeSeverity.Breaking), (overlapping.Kind, overlapping.Severity));
        Assert.Equal(ChangeSeverity.NonBreaking, Assert.Single(OutputDiff(
            "\"anyOf\":[{\"type\":\"object\"},{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}}}]",
            "\"oneOf\":[{\"type\":\"object\"},{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}}}]").Changes).Severity);

        // oneOf -> anyOf is the reverse direction (looser), still over the same overlapping branches.
        var reverse = Input(
            "\"oneOf\":[{\"type\":\"object\"},{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}}}]",
            "\"anyOf\":[{\"type\":\"object\"},{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}}}]");
        Assert.Equal(ChangeSeverity.NonBreaking, reverse.Severity);

        // Disjoint branches (distinct types): no practical difference between anyOf and oneOf, so no change.
        Assert.False(InputDiff(
            "\"anyOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]",
            "\"oneOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]").HasChanges);
    }
}
