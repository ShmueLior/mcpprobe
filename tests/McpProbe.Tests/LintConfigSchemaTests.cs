using System.Text.Json.Nodes;
using McpProbe.Cli;
using McpProbe.Linting;

namespace McpProbe.Tests;

/// <summary>Keeps docs/mcpprobe.schema.json and the README example in step with the loader, which is the source of truth.</summary>
public sealed class LintConfigSchemaTests
{
    private static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "McpProbe.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }

    private static JsonObject Schema() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "docs", "mcpprobe.schema.json")))!.AsObject();

    private static string[] Keys(JsonNode? properties) => [.. properties!.AsObject().Select(p => p.Key)];

    [Fact]
    public void Schema_PropertyNamesMatchTheLoader()
    {
        var root = Schema();
        var lint = root["properties"]!["lint"]!;
        var ignoreEntry = lint["properties"]!["ignore"]!["items"]!;

        Assert.Equal(LintConfig.RootKeys.Order(StringComparer.Ordinal), Keys(root["properties"]).Order(StringComparer.Ordinal));
        Assert.Equal(LintConfig.LintKeys.Order(StringComparer.Ordinal), Keys(lint["properties"]).Order(StringComparer.Ordinal));
        Assert.Equal(LintConfig.IgnoreKeys.Order(StringComparer.Ordinal), Keys(ignoreEntry["properties"]).Order(StringComparer.Ordinal));
        Assert.False(root["additionalProperties"]!.GetValue<bool>());
        Assert.False(lint["additionalProperties"]!.GetValue<bool>());
        Assert.False(ignoreEntry["additionalProperties"]!.GetValue<bool>());
    }

    [Fact]
    public void Schema_EnumsMatchTheRulesAndSeverities()
    {
        var defs = Schema()["$defs"]!;

        Assert.Equal(LintRules.All.Select(r => r.Id), defs["ruleId"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(CliApp.SeverityNames, defs["severity"]!["enum"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public void Schema_IdMatchesTheUrlTheReadmeAndSamplesReference()
    {
        var id = Schema()["$id"]!.GetValue<string>();

        Assert.Contains(id, File.ReadAllText(Path.Combine(RepoRoot(), "README.md")), StringComparison.Ordinal);
        Assert.Contains(id, File.ReadAllText(Path.Combine(RepoRoot(), "samples", "WeatherServer.Tests", "mcpprobe.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void Readme_ConfigExampleParsesWithTheLoader()
    {
        var lines = File.ReadAllText(Path.Combine(RepoRoot(), "README.md")).ReplaceLineEndings("\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.StartsWith("```jsonc", StringComparison.Ordinal));
        Assert.True(start >= 0, "README has no jsonc example.");
        var end = Array.FindIndex(lines, start + 1, l => l.StartsWith("```", StringComparison.Ordinal));
        var example = string.Join('\n', lines[(start + 1)..end]);

        var config = LintConfig.Parse(example, "mcpprobe.json");

        Assert.Equal(LintSeverity.Warning, config.FailOn);
        Assert.Equal(3, config.Ignore.Count);
        Assert.Equal(LintTargetKind.Prompt, config.Ignore[2].Kind);
        Assert.Equal(2, config.Rules.Count);
        // Every key the loader knows is shown in the example.
        foreach (var key in LintConfig.LintKeys.Concat(LintConfig.IgnoreKeys))
        {
            Assert.Contains($"\"{key}\"", example, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SampleConfig_ParsesWithTheLoader()
    {
        var config = LintConfig.Load(Path.Combine(RepoRoot(), "samples", "WeatherServer.Tests", "mcpprobe.json"));

        Assert.True(config.Strict);
    }
}
