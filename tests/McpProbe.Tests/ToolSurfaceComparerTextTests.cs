using McpProbe.Snapshots;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class ToolSurfaceComparerTextTests
{
    private const string Hostile = "<script>alert(1)</script> & \"q\" 'a' \u001b[31m \u202E";

    private static ToolSurfaceChange Single(ToolSurfaceDiff diff) => Assert.Single(diff.Changes);

    [Theory]
    [InlineData("Old title", "New title", "'Old title'", "'New title'")]
    [InlineData("Old title", null, "'Old title'", "(unset)")]
    [InlineData(null, "New title", "(unset)", "'New title'")]
    public void TitleChange_IsNonBreaking_AndShowsBothSides(string? before, string? after, string shownBefore, string shownAfter)
    {
        var old = Tool("t");
        old.Title = before;
        var cur = Tool("t");
        cur.Title = after;

        var change = Single(Diff(old, cur));

        Assert.Equal(ToolSurfaceChangeKind.TitleChanged, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
        Assert.Equal($"Title changed from {shownBefore} to {shownAfter}.", change.Message);
        Assert.Equal((before, after), (change.Before, change.After));
        Assert.False(Diff(old, old).HasChanges);
    }

    [Theory]
    [InlineData("Old description.", "New description.", "'Old description.'", "'New description.'")]
    [InlineData("Old description.", null, "'Old description.'", "(unset)")]
    [InlineData(null, "New description.", "(unset)", "'New description.'")]
    public void ToolDescriptionChange_IsNonBreaking_AndShowsBothSides(string? before, string? after, string shownBefore, string shownAfter)
    {
        var change = Single(Diff(Tool("t", description: before), Tool("t", description: after)));

        Assert.Equal(ToolSurfaceChangeKind.DescriptionChanged, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
        Assert.Equal($"Description changed from {shownBefore} to {shownAfter}.", change.Message);
        Assert.Equal((before, after), (change.Before, change.After));
    }

    [Fact]
    public void EmptyDescription_IsDistinctFromUnset()
    {
        var change = Single(Diff(Tool("t", description: null), Tool("t", description: "")));

        Assert.Equal("Description changed from (unset) to ''.", change.Message);
        Assert.Equal((null, ""), (change.Before, change.After));
    }

    [Fact]
    public void WhitespaceOnlyDescriptionChange_IsReported()
    {
        var change = Single(Diff(Tool("t", description: "City."), Tool("t", description: "City. ")));

        Assert.Equal(ToolSurfaceChangeKind.DescriptionChanged, change.Kind);
        Assert.Equal("Description changed from 'City.' to 'City. '.", change.Message);
        Assert.Equal(("City.", "City. "), (change.Before, change.After));
    }

    [Fact]
    public void InputAndOutputPropertyDescriptionChanges_ShowBothSides()
    {
        var inputBefore = """{"type":"object","properties":{"city":{"type":"string","description":"City."}}}""";
        var inputAfter = """{"type":"object","properties":{"city":{"type":"string","description":"City name."}}}""";
        var outputBefore = """{"type":"object","properties":{"temp":{"type":"number","description":"Old temp."}}}""";
        var outputAfter = """{"type":"object","properties":{"temp":{"type":"number","description":"New temp."}}}""";

        var input = Single(Diff(Tool("t", inputBefore), Tool("t", inputAfter)));
        Assert.Equal((ToolSurfaceChangeKind.DescriptionChanged, "input.city", ChangeSeverity.NonBreaking), (input.Kind, input.Path, input.Severity));
        Assert.Equal("Description of parameter 'city' changed from 'City.' to 'City name.'.", input.Message);
        Assert.Equal(("City.", "City name."), (input.Before, input.After));

        var output = Single(Diff(Tool("t", outputSchema: outputBefore), Tool("t", outputSchema: outputAfter)));
        Assert.Equal((ToolSurfaceChangeKind.DescriptionChanged, "output.temp", ChangeSeverity.NonBreaking), (output.Kind, output.Path, output.Severity));
        Assert.Equal("Description of output property 'temp' changed from 'Old temp.' to 'New temp.'.", output.Message);
        Assert.Equal(("Old temp.", "New temp."), (output.Before, output.After));
    }

    [Fact]
    public void LongDescriptions_TruncateEachSideSoBothRemainVisible()
    {
        var before = new string('x', 200);
        var after = new string('y', 200);

        var change = Single(Diff(Tool("t", description: before), Tool("t", description: after)));

        Assert.Equal(before, change.Before);
        Assert.Equal(after, change.After);
        Assert.Contains("from '" + new string('x', 117) + "...' to '" + new string('y', 117) + "...'", change.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 120), change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Truncation_DoesNotSplitASurrogatePair()
    {
        // 116 ASCII chars leave 1 of the 117-character truncated budget; a trailing emoji must not be cut in half.
        var before = new string('a', 116) + "\uD83D\uDE00" + "tail";
        var after = "short";

        var change = Single(Diff(Tool("t", description: before), Tool("t", description: after)));

        Assert.Equal(before, change.Before);
        Assert.Equal(after, change.After);
        Assert.Equal("Description changed from '" + new string('a', 116) + "...' to 'short'.", change.Message);
        Assert.DoesNotContain("\uD83D", change.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\\uD83D", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HostileDescriptionText_IsEscapedOnceInTheReportAndHtml()
    {
        var diff = Diff(Tool("t", description: "safe"), Tool("t", description: Hostile));
        var change = Single(diff);
        var report = diff.ToReport();
        var html = diff.ToHtml();

        Assert.Equal(("safe", Hostile), (change.Before, change.After));
        Assert.Contains("from 'safe' to '", change.Message, StringComparison.Ordinal);
        Assert.Contains("<script>alert(1)</script>", change.Message, StringComparison.Ordinal);

        Assert.Contains("\\u001B[31m", report, StringComparison.Ordinal);
        Assert.Contains("\\u202E", report, StringComparison.Ordinal);
        Assert.DoesNotContain("\\\\u001B", report, StringComparison.Ordinal);
        Assert.DoesNotContain("\\\\u202E", report, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', report);
        Assert.DoesNotContain('\u202E', report);

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('\u001b', html);
        Assert.DoesNotContain('\u202E', html);
        Assert.Contains("\\u001B[31m", html, StringComparison.Ordinal);
        Assert.Contains("\\u202E", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\\\\u001B", html, StringComparison.Ordinal);
        Assert.Contains("&amp; &quot;q&quot; &#39;a&#39;", html, StringComparison.Ordinal);
        Assert.Contains("from &#39;safe&#39; to &#39;", html, StringComparison.Ordinal);
    }

    [Fact]
    public void OtherChangeKinds_LeaveBeforeAndAfterUnset()
    {
        var added = Assert.Single(ToolSurfaceComparer.Compare(Surface(), Surface(Tool("new"))).Changes);
        Assert.Equal(ToolSurfaceChangeKind.ToolAdded, added.Kind);
        Assert.Null(added.Before);
        Assert.Null(added.After);
    }
}
