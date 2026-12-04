using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Json.Schema;
using McpProbe.Internal;
using McpProbe.Linting;
using McpProbe.Snapshots;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

/// <summary>JSON (report format 1) and SARIF 2.1.0 output of lint and diff, checked against golden files and the schemas.</summary>
public sealed class MachineReadableOutputTests
{
    private const string UndescribedParameter = """{"type":"object","properties":{"city":{"type":"string"},"days":{"type":"integer","description":"Days."}}}""";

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

    private static string OutputFile(params string[] parts) => Path.Combine([AppContext.BaseDirectory, .. parts]);

    /// <summary>Replaces the package version so goldens don't change on a version bump.</summary>
    private static string Normalize(string text) =>
        text.Replace($"\"{ProductVersion.Value}\"", "\"<version>\"", StringComparison.Ordinal);

    private static void AssertGolden(string name, string actual)
    {
        // Compare with the source golden, not the copy in the output directory, so MCPPROBE_UPDATE_GOLDENS=1 takes
        // effect in the same run instead of after the next build copies it.
        var path = Path.Combine(RepoRoot(), "tests", "McpProbe.Tests", "Goldens", name);
        if (Environment.GetEnvironmentVariable("MCPPROBE_UPDATE_GOLDENS") == "1")
        {
            File.WriteAllText(path, Normalize(actual));
        }

        Assert.True(File.Exists(path), $"Missing golden {path}");
        Assert.Equal(File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal), Normalize(actual));
    }

    // JsonSchema.Net registers each schema by its $id in a global registry and rejects loading the same file twice,
    // and xUnit runs tests in parallel. Loading takes a lock, and each schema is built with its own registry, so a
    // schema loaded by another test class doesn't collide either.
    private static readonly Dictionary<string, JsonSchema> s_schemas = new(StringComparer.Ordinal);
    private static readonly object s_schemaLock = new();

    private static JsonSchema LoadSchema(string schemaPath)
    {
        lock (s_schemaLock)
        {
            if (!s_schemas.TryGetValue(schemaPath, out var schema))
            {
                var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
                schema = JsonSchema.FromText(File.ReadAllText(schemaPath), options);
                s_schemas[schemaPath] = schema;
            }

            return schema;
        }
    }

    private static EvaluationResults Validate(string schemaPath, string json)
    {
        var schema = LoadSchema(schemaPath);
        using var doc = JsonDocument.Parse(json);
        return schema.Evaluate(doc.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
    }

    private static void AssertValid(string schemaPath, string json)
    {
        var result = Validate(schemaPath, json);
        var errors = (result.Details ?? [])
            .Where(d => d.Errors is { Count: > 0 })
            .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Key}: {e.Value}"));
        Assert.True(result.IsValid, string.Join("\n", errors));
    }

    private static LintReport LintWithFindings()
    {
        var options = new LintOptions();
        options.Suppressions.Add(new LintSuppression(ToolPattern: "ignored_tool"));
        return ToolLinter.Lint(
            Surface(
                Tool("ignored_tool", UndescribedParameter),
                Tool("search", UndescribedParameter),
                Tool("no_description", description: null)),
            options);
    }

    private static ToolSurfaceDiff DiffWithChanges() =>
        ToolSurfaceComparer.Compare(
            Surface(
                Tool("get_alerts", description: "Get weather alerts for a state."),
                Tool("get_forecast", """{"type":"object","properties":{"city":{"type":"string","description":"City."}}}""", "Get the weather forecast for a city.")),
            Surface(
                Tool("get_forecast", """{"type":"object","properties":{"city":{"type":"string","description":"City name."},"days":{"type":"integer"}}}""", "Get a 7-day weather forecast for a city.")));

    [Fact]
    public void LintJson_MatchesGolden_AndReportSchema()
    {
        var json = LintWithFindings().ToJson();

        AssertGolden("lint.json", json);
        AssertValid(Path.Combine(RepoRoot(), "docs", "mcpprobe-report.schema.json"), json);
    }

    [Fact]
    public void DiffJson_MatchesGolden_AndReportSchema_WithBeforeAndAfter()
    {
        var json = DiffWithChanges().ToJson();

        AssertGolden("diff.json", json);
        AssertValid(Path.Combine(RepoRoot(), "docs", "mcpprobe-report.schema.json"), json);
        Assert.Contains("\"before\": \"City.\"", json, StringComparison.Ordinal);
        Assert.Contains("\"after\": \"City name.\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void LintSarif_MatchesGolden_AndOfficialSarifSchema()
    {
        var sarif = LintWithFindings().ToSarif("snapshots/mcp-tools.json");

        AssertGolden("lint.sarif", sarif);
        AssertValid(OutputFile("Schemas", "sarif-schema-2.1.0.json"), sarif);
    }

    [Fact]
    public void DiffSarif_MatchesGolden_AndOfficialSarifSchema()
    {
        var sarif = DiffWithChanges().ToSarif();

        AssertGolden("diff.sarif", sarif);
        AssertValid(OutputFile("Schemas", "sarif-schema-2.1.0.json"), sarif);
    }

    [Fact]
    public void Json_EndsWithSingleNewline_UsesLf_AndOmitsNullOptionalFields()
    {
        var json = DiffWithChanges().ToJson();

        Assert.EndsWith("}\n", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", json, StringComparison.Ordinal);
        var unchanged = ToolSurfaceComparer.Compare(Surface(Tool("a")), Surface(Tool("a"))).ToJson();
        Assert.Contains("\"result\": \"pass\"", unchanged, StringComparison.Ordinal);
        Assert.DoesNotContain("\"before\"", unchanged, StringComparison.Ordinal);
        Assert.DoesNotContain("\"path\"", unchanged, StringComparison.Ordinal);
    }

    [Fact]
    public void DiffJson_ResultFollowsFailOnNonBreaking()
    {
        var diff = ToolSurfaceComparer.Compare(Surface(Tool("a")), Surface(Tool("a"), Tool("b")));

        Assert.False(diff.HasBreakingChanges);
        Assert.Contains("\"result\": \"pass\"", diff.ToJson(), StringComparison.Ordinal);
        Assert.Contains("\"result\": \"fail\"", diff.ToJson(failOnNonBreakingChanges: true), StringComparison.Ordinal);
    }

    [Fact]
    public void DiffJson_TitleAddedFromUnset_HasAfterButNoBefore()
    {
        var after = Tool("t");
        after.Title = "Weather forecast";
        var json = Diff(Tool("t"), after).ToJson();

        Assert.Contains("\"kind\": \"title-changed\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"before\"", json, StringComparison.Ordinal);
        Assert.Contains("\"after\": \"Weather forecast\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void DiffJson_LongBeforeAndAfter_AreTruncatedAt2000()
    {
        var diff = Diff(Tool("t", description: new string('a', 5000)), Tool("t", description: new string('b', 5000)));

        using var doc = JsonDocument.Parse(diff.ToJson());
        var change = doc.RootElement.GetProperty("changes")[0];
        Assert.Equal(2000, change.GetProperty("before").GetString()!.Length);
        Assert.EndsWith("...", change.GetProperty("after").GetString(), StringComparison.Ordinal);
        Assert.Equal(new string('a', 5000), diff.Changes[0].Before);
    }

    [Fact]
    public void Json_HostileText_IsValidJsonAndEscapesControlCharactersOnce()
    {
        const string hostile = "<script>alert(1)</script> & \"q\" 'a' \\ \u001b[31m \u202E";
        var diff = Diff(Tool("t", description: "safe"), Tool(hostile, description: hostile));

        var json = diff.ToJson();
        using var doc = JsonDocument.Parse(json);
        Assert.DoesNotContain('\u001b', json);
        Assert.Contains("\\u001B", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\\\\u001B", json, StringComparison.Ordinal);
        Assert.Contains("<script>", json, StringComparison.Ordinal);
        AssertValid(Path.Combine(RepoRoot(), "docs", "mcpprobe-report.schema.json"), json);

        var sarif = diff.ToSarif();
        Assert.DoesNotContain('\u001b', sarif);
        Assert.DoesNotContain("\\\\u001B", sarif, StringComparison.Ordinal);
        AssertValid(OutputFile("Schemas", "sarif-schema-2.1.0.json"), sarif);
    }

    [Fact]
    public void Sarif_LevelsAndFingerprints()
    {
        var diff = DiffWithChanges();
        using var doc = JsonDocument.Parse(diff.ToSarif());
        var results = doc.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(diff.Changes.Count, results.Count);
        foreach (var (change, result) in diff.Changes.Zip(results))
        {
            Assert.Equal(change.IsBreaking ? "error" : "note", result.GetProperty("level").GetString());
            Assert.Equal(MachineReadableOutput.ChangeKindId(change.Kind), result.GetProperty("ruleId").GetString());
            var uri = result.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString();
            Assert.Equal("mcp-tools.json", uri);
            Assert.Matches("^[0-9a-f]{16}:1$", result.GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString());
        }

        // Same identity, different wording: same fingerprint.
        var again = DiffWithChanges().ToSarif("other/place.json");
        var first = Fingerprints(diff.ToSarif());
        Assert.Equal(first, Fingerprints(again));
    }

    [Fact]
    public void Sarif_RepeatedIdentity_GetsOccurrenceSuffix_SoFingerprintsAreUnique()
    {
        // Enum values removed and added, plus two constraint changes on the same parameter: same kind, tool and path.
        const string before = """{"type":"object","properties":{"city":{"type":"string","description":"City.","enum":["a","b","c"],"minLength":1}}}""";
        const string after = """{"type":"object","properties":{"city":{"type":"string","description":"City.","enum":["b","c","d"],"minLength":3,"maxLength":10}}}""";
        var diff = Diff(Tool("t", before), Tool("t", after));

        var fingerprints = Fingerprints(diff.ToSarif());

        Assert.True(fingerprints.Count >= 4, $"expected at least 4 results, got {fingerprints.Count}");
        Assert.Equal(fingerprints.Count, fingerprints.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(fingerprints, f => f.EndsWith(":2", StringComparison.Ordinal));
        Assert.All(fingerprints, f => Assert.Matches("^[0-9a-f]{16}:[0-9]+$", f));

        // Stable across runs.
        Assert.Equal(fingerprints, Fingerprints(Diff(Tool("t", before), Tool("t", after)).ToSarif()));
    }

    private static List<string> Fingerprints(string sarif)
    {
        using var doc = JsonDocument.Parse(sarif);
        return [.. doc.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray()
            .Select(r => r.GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString()!)];
    }

    [Theory]
    [InlineData(null, "mcp-tools.json")]
    [InlineData("", "mcp-tools.json")]
    [InlineData("   ", "mcp-tools.json")]
    [InlineData("snapshots/mcp-tools.json", "snapshots/mcp-tools.json")]
    [InlineData("snapshots\\mcp-tools.json", "snapshots/mcp-tools.json")]
    [InlineData("./mcp-tools.json", "mcp-tools.json")]
    [InlineData("/home/me/repo/mcp-tools.json", "mcp-tools.json")]
    [InlineData("C:\\repo\\snap.json", "snap.json")]
    [InlineData("dir/a b.json", "dir/a%20b.json")]
    public void Sarif_ArtifactUri_IsRelativeNonEmptyAndEscaped(string? artifact, string expected)
    {
        using var doc = JsonDocument.Parse(DiffWithChanges().ToSarif(artifact));
        var uri = doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0]
            .GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString();
        Assert.Equal(expected, uri);
    }

    [Fact]
    public void LintSarif_ListsEveryBuiltInRule_WithInfoAsNote()
    {
        var options = new LintOptions { FailOn = LintSeverity.None };
        var report = ToolLinter.Lint(Surface(Tool("vague", """{"type":"object","properties":{"data":{"type":"string","description":"The data."}}}""")), options);

        using var doc = JsonDocument.Parse(report.ToSarif());
        var rules = doc.RootElement.GetProperty("runs")[0].GetProperty("tool").GetProperty("driver").GetProperty("rules").EnumerateArray().ToList();
        Assert.Equal(LintRules.All.Select(r => r.Id), rules.Select(r => r.GetProperty("id").GetString()));
        Assert.DoesNotContain(rules, r => r.GetProperty("id").GetString() == "MCPP008");

        var info = doc.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray()
            .Where(r => r.GetProperty("ruleId").GetString() == "MCPP007").ToList();
        Assert.NotEmpty(info);
        Assert.All(info, r => Assert.Equal("note", r.GetProperty("level").GetString()));
    }

    [Fact]
    public void Json_SummaryCounts_AreInvariantUnderNonInvariantCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var json = LintWithFindings().ToJson();
            Assert.Matches("\"findings\": [0-9]+", json);
            Assert.DoesNotContain("\"findings\": \"", json, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ChangeKindIds_AreKebabCaseForEveryKind()
    {
        var ids = Enum.GetValues<ToolSurfaceChangeKind>().Select(MachineReadableOutput.ChangeKindId).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.All(ids, id => Assert.Matches("^[a-z]+(-[a-z]+)*$", id));
        Assert.Contains("output-schema-removed", ids);
    }
    [Fact]
    public void LintJson_PromptFinding_IncludesKind_AndToolFindingsOmitIt()
    {
        var empty = ToolSurface.Parse("""{"formatVersion":1,"tools":[]}""");
        var json = ToolLinter.Lint(empty, [new ModelContextProtocol.Protocol.Prompt { Name = "code_review" }]).ToJson();

        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal("prompt", doc.RootElement.GetProperty("findings")[0].GetProperty("kind").GetString());
        }

        AssertValid(Path.Combine(RepoRoot(), "docs", "mcpprobe-report.schema.json"), json);

        using var tools = JsonDocument.Parse(LintWithFindings().ToJson());
        Assert.All(tools.RootElement.GetProperty("findings").EnumerateArray(), f => Assert.False(f.TryGetProperty("kind", out _)));
    }

    [Fact]
    public void LintSarif_ToolFingerprints_MatchFormat1WithoutKind()
    {
        using var doc = JsonDocument.Parse(LintWithFindings().ToSarif("snapshots/mcp-tools.json"));
        var byRule = doc.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray()
            .ToDictionary(
                r => r.GetProperty("ruleId").GetString()!,
                r => r.GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString()!,
                StringComparer.Ordinal);

        // Format 1 on main hashes tool findings as ruleId|tool|path, with no kind segment.
        Assert.Equal("ae20849e3beccff5:1", byRule["MCPP001"]);
        Assert.Equal("2e598172023df269:1", byRule["MCPP003"]);
    }

    [Fact]
    public void LintSarif_PromptFingerprint_IncludesKind()
    {
        var empty = ToolSurface.Parse("""{"formatVersion":1,"tools":[]}""");
        var report = ToolLinter.Lint(empty, [new ModelContextProtocol.Protocol.Prompt { Name = "code_review" }]);
        var fingerprints = Fingerprints(report.ToSarif());

        Assert.NotEmpty(report.Findings);
        Assert.Equal(report.Findings.Count, fingerprints.Count);
        for (var i = 0; i < report.Findings.Count; i++)
        {
            var finding = report.Findings[i];
            Assert.Equal(LintTargetKind.Prompt, finding.Kind);
            var withKind = finding.RuleId + "|" + LintFinding.JsonKind(finding.Kind) + "|" + finding.ToolName + "|" + (finding.ParameterName ?? "");
            var withoutKind = finding.RuleId + "|" + finding.ToolName + "|" + (finding.ParameterName ?? "");
            var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(withKind)), 0, 8).ToLowerInvariant();
            var toolForm = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(withoutKind)), 0, 8).ToLowerInvariant();
            Assert.StartsWith(expected + ":", fingerprints[i], StringComparison.Ordinal);
            Assert.False(fingerprints[i].StartsWith(toolForm, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void LintJson_ResourceFindings_IncludeKind()
    {
        var empty = ToolSurface.Parse("{\"formatVersion\":1,\"tools\":[]}");
        var contracts = new LintListedContracts
        {
            ResourceTemplates = [new ModelContextProtocol.Protocol.ResourceTemplate { UriTemplate = "weather://cities/{city}", Name = "cities" }],
            Resources = [new ModelContextProtocol.Protocol.Resource { Uri = "file:///a.txt", Name = "readme" }],
        };
        var json = ToolLinter.Lint(empty, contracts, new LintOptions { LintResources = true }).ToJson();

        using (var doc = JsonDocument.Parse(json))
        {
            var kinds = doc.RootElement.GetProperty("findings").EnumerateArray()
                .Select(f => f.GetProperty("kind").GetString())
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("resourceTemplate", kinds);
            Assert.Contains("resource", kinds);
        }

        AssertValid(Path.Combine(RepoRoot(), "docs", "mcpprobe-report.schema.json"), json);
    }

    [Fact]
    public void DiffJson_IconChange_IsIconsChanged()
    {
        var cur = Tool("t");
        cur.Icons = [new ModelContextProtocol.Protocol.Icon { Source = "https://example.com/a.png" }];
        var json = Diff(Tool("t"), cur).ToJson();

        Assert.Contains("\"kind\": \"icons-changed\"", json, StringComparison.Ordinal);
        AssertValid(Path.Combine(RepoRoot(), "docs", "mcpprobe-report.schema.json"), json);
    }

}
