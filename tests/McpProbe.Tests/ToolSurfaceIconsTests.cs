using McpProbe.Snapshots;
using ModelContextProtocol.Protocol;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class ToolSurfaceIconsTests
{
    [Fact]
    public void ToJson_OmitsIconsWhenTheToolHasNone()
    {
        var json = Surface(Tool("plain")).ToJson();

        Assert.DoesNotContain("icons", json, StringComparison.Ordinal);
        Assert.Null(Assert.Single(Surface(Tool("plain")).Tools).Icons);
    }

    [Fact]
    public void ToJson_WritesIconsAfterAnnotationsInSpecFieldOrder()
    {
        var tool = Tool("weather");
        tool.Icons =
        [
            new Icon
            {
                Source = "https://example.com/light.png",
                MimeType = "image/png",
                Sizes = ["48x48", "any"],
                Theme = "light",
            },
        ];

        var json = Surface(tool).ToJson();

        Assert.Contains(
            """
                  "icons": [
                    {
                      "src": "https://example.com/light.png",
                      "mimeType": "image/png",
                      "sizes": [
                        "48x48",
                        "any"
                      ],
                      "theme": "light"
                    }
                  ]
            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            json,
            StringComparison.Ordinal);
        var annotationsAt = json.IndexOf("\"inputSchema\"", StringComparison.Ordinal);
        var iconsAt = json.IndexOf("\"icons\"", StringComparison.Ordinal);
        Assert.True(iconsAt > annotationsAt);
    }

    [Fact]
    public void Parse_RoundTripsIconsAndTreatsEmptyArrayAsNone()
    {
        var tool = Tool("weather");
        tool.Icons =
        [
            new Icon { Source = "https://example.com/a.png", Theme = "dark" },
            new Icon { Source = "https://example.com/b.svg", MimeType = "image/svg+xml", Sizes = ["any"] },
        ];
        var surface = Surface(tool);
        var parsed = ToolSurface.Parse(surface.ToJson());

        Assert.Equal(surface.ToJson(), parsed.ToJson());
        Assert.False(ToolSurfaceComparer.Compare(surface, parsed).HasChanges);
        var icons = Assert.Single(parsed.Tools).Icons;
        Assert.NotNull(icons);
        Assert.Equal(2, icons.Count);
        Assert.Equal("dark", icons[0].Theme);
        Assert.Equal(["any"], icons[1].Sizes);

        var empty = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"a","icons":[]}]}""");
        Assert.Null(Assert.Single(empty.Tools).Icons);
        Assert.DoesNotContain("icons", empty.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_OldSnapshotWithoutIcons_MatchesAToolWithNoIcons()
    {
        var baseline = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"a","description":"A test tool that does something useful.","inputSchema":{"type":"object"}}]}""");
        var current = Surface(Tool("a"));

        Assert.False(ToolSurfaceComparer.Compare(baseline, current).HasChanges);
    }

    [Theory]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","icons":{}}]}""", "must be an array")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","icons":null}]}""", "must be an array")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","icons":["x"]}]}""", "non-empty 'src'")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","icons":[{}]}]}""", "non-empty 'src'")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","icons":[{"src":""}]}]}""", "non-empty 'src'")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","icons":[{"src":"https://example.com/a.png","mimeType":1}]}]}""", "mimeType")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","icons":[{"src":"https://example.com/a.png","theme":false}]}]}""", "theme")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","icons":[{"src":"https://example.com/a.png","sizes":"48x48"}]}]}""", "sizes")]
    [InlineData("""{"formatVersion":1,"tools":[{"name":"a","icons":[{"src":"https://example.com/a.png","sizes":[1]}]}]}""", "sizes")]
    public void Parse_RejectsInvalidIcons(string json, string expected)
    {
        var error = Assert.Throws<FormatException>(() => ToolSurface.Parse(json));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_IgnoresUnknownIconProperties()
    {
        var surface = ToolSurface.Parse("""{"formatVersion":1,"tools":[{"name":"a","icons":[{"src":"https://example.com/a.png","extra":true}]}]}""");

        var icon = Assert.Single(Assert.Single(surface.Tools).Icons!);
        Assert.Equal("https://example.com/a.png", icon.Source);
    }

    [Fact]
    public void IconAdded_IsNonBreaking_AndShowsBeforeAndAfter()
    {
        var old = Tool("t");
        var cur = Tool("t");
        cur.Icons = [new Icon { Source = "https://example.com/a.png", MimeType = "image/png" }];

        var change = Assert.Single(Diff(old, cur).Changes);

        Assert.Equal(ToolSurfaceChangeKind.IconsChanged, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
        Assert.Equal("Icons changed from (unset) to [{src: 'https://example.com/a.png', mimeType: 'image/png'}].", change.Message);
        Assert.Null(change.Before);
        Assert.Null(change.After);
        Assert.False(Diff(old, cur).HasBreakingChanges);
    }

    [Fact]
    public void IconOrderChange_IsNonBreaking()
    {
        var old = Tool("t");
        old.Icons =
        [
            new Icon { Source = "https://example.com/light.png", Theme = "light" },
            new Icon { Source = "https://example.com/dark.png", Theme = "dark" },
        ];
        var cur = Tool("t");
        cur.Icons =
        [
            new Icon { Source = "https://example.com/dark.png", Theme = "dark" },
            new Icon { Source = "https://example.com/light.png", Theme = "light" },
        ];

        var change = Assert.Single(Diff(old, cur).Changes);
        Assert.Equal(ToolSurfaceChangeKind.IconsChanged, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
    }

    [Fact]
    public void EmptyIconsAndOmittedIcons_AreEqual()
    {
        var omitted = Tool("t");
        var empty = Tool("t");
        empty.Icons = [];

        Assert.False(Diff(omitted, empty).HasChanges);
    }

    [Fact]
    public void DataUriIcon_IsStoredInFull_AndRedactedInTheMessage()
    {
        var payload = Convert.ToBase64String(new byte[30]);
        var src = "data:image/png;base64," + payload;
        var tool = Tool("t");
        tool.Icons = [new Icon { Source = src }];

        var json = Surface(tool).ToJson();
        Assert.Contains(payload, json, StringComparison.Ordinal);

        var change = Assert.Single(Diff(Tool("t"), tool).Changes);
        Assert.DoesNotContain(payload, change.Message, StringComparison.Ordinal);
        Assert.Contains("data:image/png;base64,... (", change.Message, StringComparison.Ordinal);
        Assert.Contains(" bytes)", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IconChange_DoesNotFailUnlessNonBreakingChangesFailTheCheck()
    {
        var old = Tool("t");
        var cur = Tool("t");
        cur.Icons = [new Icon { Source = "https://example.com/a.png" }];
        var diff = Diff(old, cur);

        Assert.True(diff.HasChanges);
        Assert.False(diff.HasBreakingChanges);
        Assert.Equal(ToolSurfaceChangeKind.IconsChanged, Assert.Single(diff.Changes).Kind);
    }

    [Fact]
    public void IconRemoved_IsNonBreaking()
    {
        var old = Tool("t");
        old.Icons = [new Icon { Source = "https://example.com/a.png" }];
        var change = Assert.Single(Diff(old, Tool("t")).Changes);

        Assert.Equal(ToolSurfaceChangeKind.IconsChanged, change.Kind);
        Assert.Equal(ChangeSeverity.NonBreaking, change.Severity);
        Assert.Contains("to (unset)", change.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Capture_SkipsIconsWithoutSrc_SoTheSnapshotReadsBack()
    {
        var tool = Tool("weather");
        tool.Icons = [new Icon { Source = "" }, new Icon { Source = "https://example.com/a.png" }];

        var json = Surface(tool).ToJson();
        var icon = Assert.Single(Assert.Single(ToolSurface.Parse(json).Tools).Icons!);

        Assert.Equal("https://example.com/a.png", icon.Source);
    }

    [Fact]
    public void IconContract_RejectsEmptySource()
    {
        Assert.Throws<ArgumentException>(() => new IconContract(""));
    }
}
