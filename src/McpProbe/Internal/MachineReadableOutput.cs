using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpProbe.Linting;
using McpProbe.Snapshots;

namespace McpProbe.Internal;

/// <summary>
/// JSON (McpProbe report format 1) and SARIF 2.1.0 renderings of a lint report or a tool-surface diff.
/// Text values are written raw and escaped once by the JSON writer, so no value is escaped twice.
/// </summary>
internal static class MachineReadableOutput
{
    public const int ReportFormatVersion = 1;

    /// <summary>The snapshot file a SARIF result points at when the caller doesn't name one.</summary>
    public const string DefaultArtifactUri = "mcp-tools.json";

    private const string SarifSchema = "https://json.schemastore.org/sarif-2.1.0.json";
    private const string ProjectUrl = "https://github.com/ShmueLior/mcpprobe";
    private const int MaxTextLength = 2000;

    private static readonly JsonSerializerOptions s_writeOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Short descriptions for the diff change kinds, used as SARIF rules. The ids are stable and kebab-case.
    private static readonly (ToolSurfaceChangeKind Kind, string Description)[] s_changeKinds =
    [
        (ToolSurfaceChangeKind.ToolAdded, "Tool was added"),
        (ToolSurfaceChangeKind.ToolRemoved, "Tool was removed"),
        (ToolSurfaceChangeKind.TitleChanged, "Tool title changed"),
        (ToolSurfaceChangeKind.DescriptionChanged, "Tool or property description changed"),
        (ToolSurfaceChangeKind.AnnotationsChanged, "Tool behavior hints changed"),
        (ToolSurfaceChangeKind.PropertyAdded, "Parameter or output property was added"),
        (ToolSurfaceChangeKind.PropertyRemoved, "Parameter or output property was removed"),
        (ToolSurfaceChangeKind.BecameRequired, "Parameter or output property became required"),
        (ToolSurfaceChangeKind.BecameOptional, "Parameter or output property became optional"),
        (ToolSurfaceChangeKind.TypeChanged, "Schema type changed"),
        (ToolSurfaceChangeKind.EnumChanged, "Allowed values (enum) changed"),
        (ToolSurfaceChangeKind.OutputSchemaAdded, "Output schema was added"),
        (ToolSurfaceChangeKind.OutputSchemaRemoved, "Output schema was removed"),
        (ToolSurfaceChangeKind.KeywordChanged, "Unclassified JSON Schema keyword changed"),
        (ToolSurfaceChangeKind.ConstraintChanged, "Schema constraint changed"),
        (ToolSurfaceChangeKind.IconsChanged, "Tool icons changed"),
        (ToolSurfaceChangeKind.MetaChanged, "Tool `_meta` field changed"),
        (ToolSurfaceChangeKind.PromptAdded, "Prompt was added"),
        (ToolSurfaceChangeKind.PromptRemoved, "Prompt was removed"),
        (ToolSurfaceChangeKind.PromptTitleChanged, "Prompt title changed"),
        (ToolSurfaceChangeKind.PromptDescriptionChanged, "Prompt description changed"),
        (ToolSurfaceChangeKind.PromptArgumentAdded, "Prompt argument was added"),
        (ToolSurfaceChangeKind.PromptArgumentRemoved, "Prompt argument was removed"),
        (ToolSurfaceChangeKind.PromptArgumentBecameRequired, "Prompt argument became required"),
        (ToolSurfaceChangeKind.PromptArgumentBecameOptional, "Prompt argument became optional"),
        (ToolSurfaceChangeKind.PromptArgumentDescriptionChanged, "Prompt argument description changed"),
        (ToolSurfaceChangeKind.ResourceTemplateAdded, "Resource template was added"),
        (ToolSurfaceChangeKind.ResourceTemplateRemoved, "Resource template was removed"),
        (ToolSurfaceChangeKind.ResourceTemplateChanged, "Resource template name, title, description or MIME type changed"),
        (ToolSurfaceChangeKind.ResourceAdded, "Resource was added"),
        (ToolSurfaceChangeKind.ResourceRemoved, "Resource was removed"),
        (ToolSurfaceChangeKind.ResourceChanged, "Resource name, title, description or MIME type changed"),
    ];

    public static string LintJson(LintReport report, bool failed)
    {
        var summary = new JsonObject
        {
            ["findings"] = report.Findings.Count,
            ["error"] = Count(report, LintSeverity.Error),
            ["warning"] = Count(report, LintSeverity.Warning),
            ["info"] = Count(report, LintSeverity.Info),
            ["hiddenIgnored"] = report.SuppressedFindings.Count,
            ["hiddenBaselined"] = report.BaselinedFindings.Count,
            ["unusedIgnore"] = report.UnusedSuppressions.Count,
            ["staleBaseline"] = report.StaleBaselineEntries.Count,
            ["failOn"] = LintFinding.SeverityLabel(report.FailOn),
        };

        var findings = new JsonArray();
        foreach (var finding in report.Findings)
        {
            var node = new JsonObject
            {
                ["ruleId"] = finding.RuleId,
                ["severity"] = LintFinding.SeverityLabel(finding.Severity),
                ["tool"] = finding.ToolName,
            };
            if (finding.Kind != LintTargetKind.Tool)
            {
                node["kind"] = LintFinding.JsonKind(finding.Kind);
            }

            AddIfPresent(node, "path", finding.ParameterName);
            node["message"] = finding.Message;
            node["failsTheRun"] = report.FindingFails(finding);
            findings.Add(node);
        }

        var root = Envelope("lint", failed);
        root["summary"] = summary;
        root["findings"] = findings;
        return Serialize(root);
    }

    public static string DiffJson(ToolSurfaceDiff diff, bool failed)
    {
        var summary = new JsonObject
        {
            ["changes"] = diff.Changes.Count,
            ["breaking"] = diff.BreakingChanges.Count(),
            ["nonBreaking"] = diff.NonBreakingChanges.Count(),
            ["suggestedVersionBump"] = ToolSurfaceDiff.BumpLabel(diff.SuggestedVersionBump),
        };

        var changes = new JsonArray();
        foreach (var change in diff.Changes)
        {
            var node = new JsonObject { ["tool"] = change.ToolName };
            AddIfPresent(node, "path", change.Path);
            node["kind"] = ChangeKindId(change.Kind);
            node["severity"] = ChangeSeverityLabel(change.Severity);
            node["message"] = change.Message;
            AddIfPresent(node, "before", change.Before is null ? null : Printable.Truncate(change.Before, MaxTextLength));
            AddIfPresent(node, "after", change.After is null ? null : Printable.Truncate(change.After, MaxTextLength));
            changes.Add(node);
        }

        var root = Envelope("diff", failed);
        root["summary"] = summary;
        root["changes"] = changes;
        return Serialize(root);
    }

    public static string LintSarif(LintReport report, string? artifactUri)
    {
        var rules = new JsonArray();
        foreach (var rule in LintRules.All)
        {
            rules.Add(Rule(rule.Id, rule.Title, LintLevel(rule.DefaultSeverity)));
        }

        var results = new JsonArray();
        var occurrences = new Dictionary<(string, string, string, string), int>();
        foreach (var finding in report.Findings)
        {
            // Tool findings omit kind so the fingerprint stays ruleId|tool|path, the same as format 1 on main.
            var kind = finding.Kind == LintTargetKind.Tool ? null : LintFinding.JsonKind(finding.Kind);
            results.Add(Result(finding.RuleId, LintLevel(finding.Severity), finding.Message, finding.ToolName, finding.ParameterName, artifactUri, occurrences, kind));
        }

        return Serialize(SarifLog(rules, results));
    }

    public static string DiffSarif(ToolSurfaceDiff diff, string? artifactUri)
    {
        var rules = new JsonArray();
        foreach (var (kind, description) in s_changeKinds)
        {
            // A rule's default level is only a fallback; each result sets its own level from the change's severity.
            rules.Add(Rule(ChangeKindId(kind), description, "warning"));
        }

        var results = new JsonArray();
        var occurrences = new Dictionary<(string, string, string, string), int>();
        foreach (var change in diff.Changes)
        {
            var result = Result(
                ChangeKindId(change.Kind),
                change.IsBreaking ? "error" : "note",
                change.Message,
                change.ToolName,
                change.Path,
                artifactUri,
                occurrences);

            var properties = new JsonObject();
            if (change.Before is not null)
            {
                properties["before"] = Printable.Truncate(change.Before, MaxTextLength);
            }

            if (change.After is not null)
            {
                properties["after"] = Printable.Truncate(change.After, MaxTextLength);
            }

            if (properties.Count > 0)
            {
                result["properties"] = properties;
            }

            results.Add(result);
        }

        return Serialize(SarifLog(rules, results));
    }

    /// <summary>Stable kebab-case id of a change kind, for example <c>description-changed</c>.</summary>
    public static string ChangeKindId(ToolSurfaceChangeKind kind)
    {
        var name = kind.ToString();
        var sb = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
            {
                sb.Append('-');
            }

            sb.Append(char.ToLowerInvariant(name[i]));
        }

        return sb.ToString();
    }

    private static JsonObject Envelope(string kind, bool failed) => new()
    {
        ["formatVersion"] = ReportFormatVersion,
        ["kind"] = kind,
        ["tool"] = new JsonObject
        {
            ["name"] = "McpProbe",
            ["version"] = ProductVersion.Value,
        },
        ["result"] = failed ? "fail" : "pass",
    };

    private static JsonObject SarifLog(JsonArray rules, JsonArray results) => new()
    {
        ["$schema"] = SarifSchema,
        ["version"] = "2.1.0",
        ["runs"] = new JsonArray
        {
            new JsonObject
            {
                ["tool"] = new JsonObject
                {
                    ["driver"] = new JsonObject
                    {
                        ["name"] = "McpProbe",
                        ["version"] = ProductVersion.Value,
                        ["semanticVersion"] = ProductVersion.Value,
                        ["informationUri"] = ProjectUrl,
                        ["rules"] = rules,
                    },
                },
                ["results"] = results,
            },
        },
    };

    private static JsonObject Rule(string id, string description, string level) => new()
    {
        ["id"] = id,
        ["name"] = id,
        ["shortDescription"] = new JsonObject { ["text"] = description },
        ["defaultConfiguration"] = new JsonObject { ["level"] = level },
        ["properties"] = new JsonObject { ["tags"] = new JsonArray("mcp", "tools") },
    };

    private static JsonObject Result(string ruleId, string level, string message, string tool, string? path, string? artifactUri, Dictionary<(string, string, string, string), int> occurrences, string? targetKind = null) => new()
    {
        ["ruleId"] = ruleId,
        ["level"] = level,
        ["message"] = new JsonObject { ["text"] = message },
        ["locations"] = new JsonArray
        {
            new JsonObject
            {
                ["physicalLocation"] = new JsonObject
                {
                    ["artifactLocation"] = new JsonObject { ["uri"] = ArtifactUri(artifactUri) },
                },
                ["logicalLocations"] = new JsonArray
                {
                    new JsonObject { ["fullyQualifiedName"] = LogicalName(tool, path) },
                },
            },
        },
        ["partialFingerprints"] = new JsonObject
        {
            ["primaryLocationLineHash"] = Fingerprint(ruleId, tool, path, occurrences, targetKind),
        },
    };

    /// <summary>
    /// A stable fingerprint of the finding's identity (rule, optional target kind, tool, path), not of the file contents
    /// or the message, so GitHub code scanning matches the same alert across runs even when the snapshot is rewritten.
    /// Lint fingerprints for a prompt, resource or resource template are <c>ruleId|kind|tool|path</c>. Tool lint
    /// fingerprints and diff fingerprints stay <c>ruleId|tool|path</c>, so tool alerts match format 1 on main. Diff
    /// omits kind because the change kind is already the rule id.
    /// </summary>
    private static string Fingerprint(string ruleId, string tool, string? path, Dictionary<(string, string, string, string), int> occurrences, string? targetKind)
    {
        // One diff can report several changes with the same kind, tool and path (allowed values removed and added,
        // or two constraints on one parameter). GitHub tells identical fingerprints apart with the ":N" suffix, in
        // order of appearance, so number repeats the same way instead of emitting the same fingerprint twice.
        var key = (ruleId, targetKind ?? string.Empty, tool, path ?? string.Empty);
        occurrences.TryGetValue(key, out var seen);
        occurrences[key] = seen + 1;
        var identity = targetKind is null
            ? ruleId + "|" + tool + "|" + (path ?? string.Empty)
            : ruleId + "|" + targetKind + "|" + tool + "|" + (path ?? string.Empty);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant() + ":" + (seen + 1).ToString(CultureInfo.InvariantCulture);
    }

    private static string LogicalName(string tool, string? path) =>
        string.IsNullOrEmpty(path) ? tool : tool + "/" + path;

    /// <summary>
    /// Normalizes a caller-supplied artifact to a non-empty, forward-slash URI reference. Rooted paths keep only the
    /// file name, so a machine path such as <c>C:\...</c> never leaks into the SARIF file.
    /// </summary>
    private static string ArtifactUri(string? artifactUri)
    {
        if (string.IsNullOrWhiteSpace(artifactUri))
        {
            return DefaultArtifactUri;
        }

        var value = artifactUri.Trim().Replace('\\', '/');
        if (Path.IsPathRooted(artifactUri) || value.StartsWith('/') || (value.Length >= 2 && value[1] == ':'))
        {
            var slash = value.LastIndexOf('/');
            value = slash < 0 ? value : value[(slash + 1)..];
            if (value.Length >= 2 && value[1] == ':')
            {
                value = value[2..];
            }
        }

        while (value.StartsWith("./", StringComparison.Ordinal))
        {
            value = value[2..];
        }

        if (value.Length == 0)
        {
            return DefaultArtifactUri;
        }

        return string.Join('/', value.Split('/').Select(Uri.EscapeDataString));
    }

    private static string LintLevel(LintSeverity severity) => severity switch
    {
        LintSeverity.Error => "error",
        LintSeverity.Warning => "warning",
        _ => "note",
    };

    private static string ChangeSeverityLabel(ChangeSeverity severity) =>
        severity == ChangeSeverity.Breaking ? "breaking" : "nonBreaking";

    private static int Count(LintReport report, LintSeverity severity) => report.Findings.Count(f => f.Severity == severity);

    private static void AddIfPresent(JsonObject node, string name, string? value)
    {
        if (value is not null)
        {
            node[name] = value;
        }
    }

    private static string Serialize(JsonNode node) =>
        node.ToJsonString(s_writeOptions).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
}
