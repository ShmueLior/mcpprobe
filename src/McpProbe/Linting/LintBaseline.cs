using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpProbe.Internal;

namespace McpProbe.Linting;

/// <summary>One accepted finding in a <see cref="LintBaseline"/>. The message and severity are not part of the key, so a baseline survives wording changes.</summary>
/// <param name="RuleId">The rule id, for example <c>MCPP005</c>.</param>
/// <param name="ToolName">The tool name. Compared ordinally.</param>
/// <param name="ParameterName">The parameter or schema path, or null for tool-level findings. Compared ordinally.</param>
public sealed record LintBaselineEntry(string RuleId, string ToolName, string? ParameterName = null)
{
    /// <summary>
    /// Gets the item kind this entry applies to. Null matches any kind, which is how older baseline files behave.
    /// </summary>
    public LintTargetKind? Kind { get; init; }

    internal static LintBaselineEntry Of(LintFinding finding) =>
        new(finding.RuleId.ToUpperInvariant(), finding.ToolName, finding.ParameterName)
        {
            Kind = finding.Kind == LintTargetKind.Tool ? null : finding.Kind,
        };

    internal bool Matches(LintFinding finding) =>
        string.Equals(RuleId, finding.RuleId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(ToolName, finding.ToolName, StringComparison.Ordinal) &&
        string.Equals(ParameterName, finding.ParameterName, StringComparison.Ordinal) &&
        (Kind is null || Kind == finding.Kind);

    internal string Describe() => ParameterName is null
        ? $"{RuleId} {Printable.Text(ToolName, 100)}"
        : $"{RuleId} {Printable.Text(ToolName, 100)}.{Printable.Text(ParameterName, 100)}";
}

/// <summary>
/// Findings a team accepted at one point in time, usually kept in a committed <c>mcpprobe-lint-baseline.json</c>.
/// Findings in the baseline move to <see cref="LintReport.BaselinedFindings"/> and never fail the report, so only new findings do.
/// </summary>
public sealed class LintBaseline
{
    /// <summary>The baseline file format version this library writes and reads.</summary>
    public const int CurrentFormatVersion = 1;

    private static readonly JsonSerializerOptions s_writeOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Creates a baseline. Rule ids are upper-cased, duplicates are dropped, and entries are sorted by tool, parameter and rule.</summary>
    /// <param name="entries">The accepted findings.</param>
    /// <exception cref="ArgumentException">An entry is null or has no rule id or tool name.</exception>
    public LintBaseline(IEnumerable<LintBaselineEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Entries = entries
            .Select(e => e is { RuleId.Length: > 0, ToolName: not null }
                ? e with { RuleId = e.RuleId.ToUpperInvariant() }
                : throw new ArgumentException("Every baseline entry needs a rule id and a tool name.", nameof(entries)))
            .Distinct()
            .OrderBy(e => e.ToolName, StringComparer.Ordinal)
            .ThenBy(e => e.ParameterName ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(e => e.RuleId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Gets the entries, sorted by tool, parameter and rule.</summary>
    public IReadOnlyList<LintBaselineEntry> Entries { get; }

    /// <summary>Creates a baseline that accepts every finding in <paramref name="report"/>, including ones already baselined. Findings hidden by <see cref="LintOptions.Suppressions"/> are not included.</summary>
    /// <param name="report">A lint report.</param>
    /// <returns>The baseline.</returns>
    public static LintBaseline FromReport(LintReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new(report.Findings.Concat(report.BaselinedFindings).Where(f => f.Severity != LintSeverity.None).Select(LintBaselineEntry.Of));
    }

    /// <summary>Reads a baseline file.</summary>
    /// <param name="path">The file path.</param>
    /// <returns>The baseline.</returns>
    /// <exception cref="FormatException">The file is not a valid lint baseline.</exception>
    public static LintBaseline Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>Parses a baseline file's content. Unknown properties are ignored.</summary>
    /// <param name="json">The file content.</param>
    /// <returns>The baseline.</returns>
    /// <exception cref="FormatException">The text is not a valid lint baseline.</exception>
    public static LintBaseline Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"The lint baseline is not valid JSON: {ex.Message}", ex);
        }

        if (root is not JsonObject obj)
        {
            throw new FormatException("The lint baseline must be a JSON object.");
        }

        if (obj["formatVersion"] is not JsonValue versionNode || !versionNode.TryGetValue(out int version))
        {
            throw new FormatException("The lint baseline has no 'formatVersion'.");
        }

        if (version != CurrentFormatVersion)
        {
            throw new FormatException($"Lint baseline format version {version} is not supported. This version of McpProbe reads version {CurrentFormatVersion}.");
        }

        if (obj["findings"] is not JsonArray findings)
        {
            throw new FormatException("The lint baseline has no 'findings' array.");
        }

        return new(findings.Select(ReadEntry));
    }

    /// <summary>Serializes the baseline (indented, LF line endings, sorted), so the file is stable and easy to review.</summary>
    /// <returns>The JSON text, ending with a newline.</returns>
    public string ToJson()
    {
        var findings = new JsonArray();
        foreach (var entry in Entries)
        {
            var node = new JsonObject { ["rule"] = entry.RuleId, ["tool"] = entry.ToolName };
            if (entry.ParameterName is not null)
            {
                node["parameter"] = entry.ParameterName;
            }

            if (entry.Kind is { } kind && kind != LintTargetKind.Tool)
            {
                node["kind"] = kind == LintTargetKind.ResourceTemplate ? "resourceTemplate" : LintFinding.KindLabel(kind);
            }

            findings.Add(node);
        }

        var root = new JsonObject { ["formatVersion"] = CurrentFormatVersion, ["findings"] = findings };
        return root.ToJsonString(s_writeOptions).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    /// <summary>
    /// Moves the active findings that are in the baseline aside, and lists the entries that matched no finding of this run.
    /// An entry is not stale when it could not have matched: its rule did not run, or it is a nested path without nested checks.
    /// </summary>
    internal static (List<LintFinding> Active, List<LintFinding> Baselined, List<LintBaselineEntry> Stale) Apply(
        List<LintFinding> all, List<LintFinding> active, LintBaseline? baseline, LintOptions options, LintListedKinds listed = LintListedKinds.All)
    {
        if (baseline is null)
        {
            return (active, [], []);
        }

        var kept = new List<LintFinding>();
        var baselined = new List<LintFinding>();
        foreach (var finding in active)
        {
            (baseline.Entries.Any(e => e.Matches(finding)) ? baselined : kept).Add(finding);
        }

        // Compare with every finding, ignored ones too, so an entry that an ignore rule also covers is not called stale.
        var stale = baseline.Entries
            .Where(e => !all.Any(e.Matches) && new LintSuppression(e.RuleId, ParameterPattern: e.ParameterName).CouldMatch(options) &&
                (e.Kind is not { } kind || kind == LintTargetKind.Tool || listed.Includes(kind)))
            .ToList();
        return (kept, baselined, stale);
    }

    private static LintBaselineEntry ReadEntry(JsonNode? node)
    {
        if (node is not JsonObject entry || Text(entry["rule"]) is not { Length: > 0 } rule || Text(entry["tool"]) is not { } tool ||
            (entry["parameter"] is not null && Text(entry["parameter"]) is null))
        {
            throw new FormatException("Every lint baseline finding needs a 'rule' and a 'tool' string, and 'parameter' must be a string when present.");
        }

        return new LintBaselineEntry(rule, tool, Text(entry["parameter"])) { Kind = ReadKind(entry) };
    }

    private static LintTargetKind? ReadKind(JsonObject entry)
    {
        if (!entry.ContainsKey("kind") || entry["kind"] is null)
        {
            return null;
        }

        var text = Text(entry["kind"]);
        return text switch
        {
            "tool" => LintTargetKind.Tool,
            "prompt" => LintTargetKind.Prompt,
            "resource" => LintTargetKind.Resource,
            "resource template" => LintTargetKind.ResourceTemplate,
            "resourceTemplate" => LintTargetKind.ResourceTemplate,
            _ => throw new FormatException($"Unknown lint baseline kind '{Printable.Text(text ?? string.Empty, 50)}'. Use tool, prompt, resource or resourceTemplate."),
        };
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
