using System.Text;
using System.Text.Json.Nodes;
using McpProbe.Cli;
using McpProbe.Linting;
using McpProbe.Tests.TestSupport;

namespace McpProbe.Tests;

public sealed class LintConfigTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private static LintConfig Parse(string json) => LintConfig.Parse(json, "/repo/mcpprobe.json");

    private string Touch(string relative, string content = "{}")
    {
        var path = _dir.File(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Parse_ReadsEverySetting()
    {
        var config = Parse("""
            {
              "$schema": "https://example.test/schema.json",
              "lint": {
                "failOn": "Error",
                "strict": true,
                "nested": false,
                "minDescriptionLength": 12,
                "minDescriptionWords": 0,
                "rules": { "mcpp007": "none", "MCPP003": "ERROR" },
                "ignore": [
                  { "rule": "mcpp005", "tool": "sql_*", "reason": "Server convention" },
                  { "tool": "legacy", "parameter": "opts" }
                ]
              }
            }
            """);

        Assert.Equal(LintSeverity.Error, config.FailOn);
        Assert.True(config.Strict);
        Assert.False(config.Nested);
        Assert.Equal(12, config.MinDescriptionLength);
        Assert.Equal(0, config.MinDescriptionWords);
        Assert.Equal(LintSeverity.None, config.Rules["MCPP007"]);
        Assert.Equal(LintSeverity.Error, config.Rules["MCPP003"]);
        Assert.Equal(
            [new LintSuppression("MCPP005", "sql_*", null, "Server convention"), new LintSuppression(null, "legacy", "opts", null)],
            config.Ignore);
    }

    [Fact]
    public void Parse_AcceptsCommentsTrailingCommasAndABom()
    {
        var json = "\uFEFF// why\n{ /* block */ \"lint\": { \"strict\": true, \"rules\": { \"MCPP007\": \"info\", }, }, }\n";
        var path = Touch("bom.json", string.Empty);
        File.WriteAllBytes(path, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(json.TrimStart('\uFEFF'))]);

        var config = LintConfig.Load(path);

        Assert.True(config.Strict);
        Assert.Equal(LintSeverity.Info, config.Rules["MCPP007"]);
        Assert.True(Parse(json.TrimStart('\uFEFF')).Strict);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"$schema":"x"}""")]
    [InlineData("""{"lint":{}}""")]
    public void Parse_EmptyConfigChangesNothing(string json)
    {
        var options = new LintOptions();

        Parse(json).ApplyTo(options);

        Assert.Equal(LintSeverity.Warning, options.FailOn);
        Assert.Equal(20, options.MinToolDescriptionLength);
        Assert.Equal(4, options.MinToolDescriptionWords);
        Assert.False(options.Strict);
        Assert.False(options.CheckNestedParameters);
        Assert.Empty(options.Severities);
        Assert.Empty(options.Suppressions);
    }

    [Fact]
    public void ApplyTo_OverridesTheDefaultsAndAddsRulesAndSuppressions()
    {
        var options = new LintOptions();

        Parse("""{"lint":{"failOn":"none","nested":true,"minDescriptionLength":5,"minDescriptionWords":1,"rules":{"MCPP007":"none"},"ignore":[{"rule":"MCPP005"}]}}""").ApplyTo(options);

        Assert.Equal(LintSeverity.None, options.FailOn);
        Assert.True(options.CheckNestedParameters);
        Assert.Equal(5, options.MinToolDescriptionLength);
        Assert.Equal(1, options.MinToolDescriptionWords);
        Assert.Equal(LintSeverity.None, options.Severities["MCPP007"]);
        Assert.Equal("MCPP005", Assert.Single(options.Suppressions).RuleId);
    }

    [Theory]
    [InlineData("", "not valid JSON")]
    [InlineData("nope", "not valid JSON")]
    [InlineData("""{"lint":""", "not valid JSON")]
    [InlineData("[]", "mcpprobe.json: expected a JSON object.")]
    [InlineData("null", "mcpprobe.json: expected a JSON object.")]
    [InlineData("""{"lnt":{}}""", "mcpprobe.json: unknown key 'lnt'. Keys: $schema, lint.")]
    [InlineData("""{"$schema":5}""", "mcpprobe.json: $schema: expected a non-empty string.")]
    [InlineData("""{"lint":null}""", "mcpprobe.json: lint: expected a JSON object.")]
    [InlineData("""{"lint":[]}""", "mcpprobe.json: lint: expected a JSON object.")]
    [InlineData("""{"lint":{"baseline":"x.json"}}""", "mcpprobe.json: lint: unknown key 'baseline'.")]
    [InlineData("""{"lint":{"FailOn":"error"}}""", "mcpprobe.json: lint: unknown key 'FailOn'.")]
    [InlineData("""{"lint":{"failOn":"loud"}}""", "mcpprobe.json: lint.failOn: unknown severity 'loud'. Use none, info, warning, error.")]
    [InlineData("""{"lint":{"failOn":3}}""", "mcpprobe.json: lint.failOn: expected a non-empty string.")]
    [InlineData("""{"lint":{"failOn":null}}""", "mcpprobe.json: lint.failOn: expected a non-empty string.")]
    [InlineData("""{"lint":{"strict":"yes"}}""", "mcpprobe.json: lint.strict: expected true or false.")]
    [InlineData("""{"lint":{"nested":1}}""", "mcpprobe.json: lint.nested: expected true or false.")]
    [InlineData("""{"lint":{"minDescriptionLength":-1}}""", "mcpprobe.json: lint.minDescriptionLength: expected a whole number, 0 or more.")]
    [InlineData("""{"lint":{"minDescriptionLength":2.5}}""", "mcpprobe.json: lint.minDescriptionLength: expected a whole number, 0 or more.")]
    [InlineData("""{"lint":{"minDescriptionLength":"20"}}""", "mcpprobe.json: lint.minDescriptionLength: expected a whole number, 0 or more.")]
    [InlineData("""{"lint":{"minDescriptionWords":99999999999}}""", "mcpprobe.json: lint.minDescriptionWords: expected a whole number, 0 or more.")]
    [InlineData("""{"lint":{"rules":[]}}""", "mcpprobe.json: lint.rules: expected a JSON object.")]
    [InlineData("""{"lint":{"rules":{"MCPP099":"none"}}}""", "mcpprobe.json: lint.rules: unknown rule 'MCPP099'. Rules: MCPP001, MCPP002")]
    [InlineData("""{"lint":{"rules":{"MCPP008":"none"}}}""", "mcpprobe.json: lint.rules: unknown rule 'MCPP008'.")]
    [InlineData("""{"lint":{"rules":{"MCPP007":"quiet"}}}""", "mcpprobe.json: lint.rules.MCPP007: unknown severity 'quiet'.")]
    [InlineData("""{"lint":{"rules":{"MCPP007":"none","mcpp007":"info"}}}""", "mcpprobe.json: lint.rules: rule 'MCPP007' is listed twice.")]
    [InlineData("""{"lint":{"ignore":{}}}""", "mcpprobe.json: lint.ignore: expected an array of entries.")]
    [InlineData("""{"lint":{"ignore":[null]}}""", "mcpprobe.json: lint.ignore[0]: expected a JSON object.")]
    [InlineData("""{"lint":{"ignore":["MCPP005"]}}""", "mcpprobe.json: lint.ignore[0]: expected a JSON object.")]
    [InlineData("""{"lint":{"ignore":[{"rule":"MCPP005"},{}]}}""", "mcpprobe.json: lint.ignore[1]: needs a 'rule' or a 'tool'.")]
    [InlineData("""{"lint":{"ignore":[{"parameter":"x"}]}}""", "mcpprobe.json: lint.ignore[0]: needs a 'rule' or a 'tool'.")]
    [InlineData("""{"lint":{"ignore":[{"rule":"MCPP005","why":"x"}]}}""", "mcpprobe.json: lint.ignore[0]: unknown key 'why'. Keys: rule, tool, parameter, reason.")]
    [InlineData("""{"lint":{"ignore":[{"rule":"MCPP098"}]}}""", "mcpprobe.json: lint.ignore[0]: unknown rule 'MCPP098'.")]
    [InlineData("""{"lint":{"ignore":[{"tool":""}]}}""", "mcpprobe.json: lint.ignore[0].tool: expected a non-empty string.")]
    [InlineData("""{"lint":{"ignore":[{"tool":"a","parameter":7}]}}""", "mcpprobe.json: lint.ignore[0].parameter: expected a non-empty string.")]
    [InlineData("""{"lint":{"ignore":[{"tool":"a","reason":false}]}}""", "mcpprobe.json: lint.ignore[0].reason: expected a non-empty string.")]
    public void Parse_RejectsBadInputWithAPreciseMessage(string json, string expected)
    {
        var error = Assert.Throws<FormatException>(() => Parse(json));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_UnknownKeysAreSanitized()
    {
        var error = Assert.Throws<FormatException>(() => Parse("{\"bad\\u001b[2Jkey\":1}"));

        Assert.DoesNotContain('\u001b', error.Message);
    }

    [Fact]
    public void Parse_DuplicateKeysAreRejectedNotSilentlyMerged()
    {
        var error = Assert.Throws<FormatException>(() => Parse("""{"lint":{"strict":true,"strict":false}}"""));

        Assert.Contains("mcpprobe.json is not valid JSON", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Discover_FindsTheFileInTheStartDirectoryAndInParents()
    {
        var file = Touch("repo/mcpprobe.json");
        Directory.CreateDirectory(_dir.File(Path.Combine("repo", "src", "server")));
        Directory.CreateDirectory(_dir.File(Path.Combine("repo", ".git")));

        Assert.Equal(file, LintConfig.Discover(_dir.File("repo")));
        Assert.Equal(file, LintConfig.Discover(_dir.File(Path.Combine("repo", "src", "server"))));
    }

    [Fact]
    public void Discover_NearestFileWins()
    {
        Touch("repo/mcpprobe.json");
        var nearer = Touch("repo/src/mcpprobe.json");
        Directory.CreateDirectory(_dir.File(Path.Combine("repo", "src", "server")));

        Assert.Equal(nearer, LintConfig.Discover(_dir.File(Path.Combine("repo", "src", "server"))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Discover_StopsAtTheRepositoryRoot_GitFolderOrWorktreeFile(bool gitIsAFolder)
    {
        Touch("outer/mcpprobe.json");
        var repo = _dir.File(Path.Combine("outer", "repo"));
        var inner = Path.Combine(repo, "src");
        Directory.CreateDirectory(inner);
        if (gitIsAFolder)
        {
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
        }
        else
        {
            File.WriteAllText(Path.Combine(repo, ".git"), "gitdir: ../elsewhere");
        }

        Assert.Null(LintConfig.Discover(inner));
        var inRoot = Touch("outer/repo/mcpprobe.json");
        Assert.Equal(inRoot, LintConfig.Discover(inner));
    }

    [Fact]
    public void Discover_IgnoresADirectoryNamedLikeTheFile()
    {
        Directory.CreateDirectory(_dir.File(Path.Combine("repo", "mcpprobe.json")));
        Directory.CreateDirectory(_dir.File(Path.Combine("repo", ".git")));

        Assert.Null(LintConfig.Discover(_dir.File("repo")));
    }

    [Fact]
    public void KnownKeys_MatchWhatTheLoaderAccepts()
    {
        var lint = new JsonObject();
        foreach (var key in LintConfig.LintKeys)
        {
            lint[key] = key switch
            {
                "failOn" => "info",
                "strict" or "nested" => true,
                "minDescriptionLength" or "minDescriptionWords" => 1,
                "rules" => new JsonObject(),
                _ => new JsonArray(),
            };
        }

        var json = new JsonObject { ["lint"] = lint }.ToJsonString();

        Assert.NotNull(Parse(json));
    }
}
