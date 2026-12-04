using System.Text.Json;
using System.Text.Json.Nodes;
using McpProbe.Internal;
using McpProbe.Linting;

namespace McpProbe.Cli;

/// <summary>
/// The <c>lint</c> section of <c>mcpprobe.json</c>. Parsed by hand and strictly: an unknown key, a wrong type or an unknown rule
/// is an error, so a typo can't silently stop a suppression from working. Holds lint settings only; it never names a server to connect to.
/// </summary>
internal sealed class LintConfig
{
    public const string FileName = "mcpprobe.json";

    public static readonly string[] RootKeys = ["$schema", "lint"];
    public static readonly string[] LintKeys = ["failOn", "strict", "nested", "resources", "minDescriptionLength", "minDescriptionWords", "rules", "ignore", "baseline"];
    public static readonly string[] IgnoreKeys = ["rule", "tool", "parameter", "kind", "reason"];

    private static readonly JsonDocumentOptions s_documentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public required string Path { get; init; }

    public LintSeverity? FailOn { get; private init; }

    public bool? Strict { get; private init; }

    public bool? Nested { get; private init; }

    public bool? Resources { get; private init; }

    public int? MinDescriptionLength { get; private init; }

    public int? MinDescriptionWords { get; private init; }

    public IReadOnlyDictionary<string, LintSeverity> Rules { get; private init; } = new Dictionary<string, LintSeverity>();

    public IReadOnlyList<LintSuppression> Ignore { get; private init; } = [];

    /// <summary>The full path of <c>lint.baseline</c>, resolved against the config file's folder, or null.</summary>
    public string? Baseline { get; private init; }

    /// <summary>
    /// Finds the nearest <c>mcpprobe.json</c>, starting in <paramref name="startDirectory"/> and going up. The search stops
    /// after the first directory that has a <c>.git</c> entry (file or folder), so it never leaves the repository.
    /// </summary>
    public static string? Discover(string startDirectory)
    {
        for (var directory = new DirectoryInfo(startDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = System.IO.Path.Combine(directory.FullName, FileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            var git = System.IO.Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                return null;
            }
        }

        return null;
    }

    public static LintConfig Load(string path) => Parse(File.ReadAllText(path), path);

    /// <summary>Parses config text. Errors name the file and the key, for example <c>mcpprobe.json: lint.rules: unknown rule 'X'.</c></summary>
    public static LintConfig Parse(string json, string path)
    {
        var name = System.IO.Path.GetFileName(path);
        try
        {
            return ParseNodes(JsonNode.Parse(json, documentOptions: s_documentOptions), name, path);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // A duplicate key throws ArgumentException (while the tree is read, not when it is parsed) on the net8.0 and net10.0 runtimes.
            throw new FormatException($"{name} is not valid JSON: {ex.Message}", ex);
        }
    }

    private static LintConfig ParseNodes(JsonNode? root, string name, string path)
    {
        var top = AsObject(root, name, string.Empty);
        CheckKeys(top, RootKeys, name, string.Empty);
        if (top.TryGetPropertyValue("$schema", out var schema))
        {
            _ = AsString(schema, name, "$schema");
        }

        if (!top.TryGetPropertyValue("lint", out var lintNode))
        {
            return new LintConfig { Path = path };
        }

        var lint = AsObject(lintNode, name, "lint");
        CheckKeys(lint, LintKeys, name, "lint");
        return new LintConfig
        {
            Path = path,
            FailOn = lint.TryGetPropertyValue("failOn", out var failOn) ? ParseSeverity(failOn, name, "lint.failOn") : null,
            Strict = lint.TryGetPropertyValue("strict", out var strict) ? AsBool(strict, name, "lint.strict") : null,
            Nested = lint.TryGetPropertyValue("nested", out var nested) ? AsBool(nested, name, "lint.nested") : null,
            Resources = lint.TryGetPropertyValue("resources", out var resources) ? AsBool(resources, name, "lint.resources") : null,
            MinDescriptionLength = lint.TryGetPropertyValue("minDescriptionLength", out var length) ? AsCount(length, name, "lint.minDescriptionLength") : null,
            MinDescriptionWords = lint.TryGetPropertyValue("minDescriptionWords", out var words) ? AsCount(words, name, "lint.minDescriptionWords") : null,
            Rules = lint.TryGetPropertyValue("rules", out var rules) ? ParseRules(rules, name) : new Dictionary<string, LintSeverity>(),
            Ignore = lint.TryGetPropertyValue("ignore", out var ignore) ? ParseIgnore(ignore, name) : [],
            Baseline = lint.TryGetPropertyValue("baseline", out var baseline)
                ? System.IO.Path.GetFullPath(AsString(baseline, name, "lint.baseline"), System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!)
                : null,
        };
    }

    /// <summary>Applies the file over the library defaults. Command-line flags are applied after this, so they win. <see cref="Baseline"/> is loaded by the caller.</summary>
    public void ApplyTo(LintOptions options)
    {
        options.FailOn = FailOn ?? options.FailOn;
        options.Strict = Strict ?? options.Strict;
        options.CheckNestedParameters = Nested ?? options.CheckNestedParameters;
        options.LintResources = Resources ?? options.LintResources;
        options.MinToolDescriptionLength = MinDescriptionLength ?? options.MinToolDescriptionLength;
        options.MinToolDescriptionWords = MinDescriptionWords ?? options.MinToolDescriptionWords;
        foreach (var (rule, severity) in Rules)
        {
            options.Severities[rule] = severity;
        }

        foreach (var suppression in Ignore)
        {
            options.Suppressions.Add(suppression);
        }
    }

    private static Dictionary<string, LintSeverity> ParseRules(JsonNode? node, string name)
    {
        var rules = new Dictionary<string, LintSeverity>(StringComparer.Ordinal);
        foreach (var (key, value) in AsObject(node, name, "lint.rules"))
        {
            var id = FindRule(key, name, "lint.rules");
            if (rules.ContainsKey(id))
            {
                throw new FormatException($"{name}: lint.rules: rule '{id}' is listed twice.");
            }

            rules[id] = ParseSeverity(value, name, $"lint.rules.{id}");
        }

        return rules;
    }

    private static List<LintSuppression> ParseIgnore(JsonNode? node, string name)
    {
        if (node is not JsonArray array)
        {
            throw new FormatException($"{name}: lint.ignore: expected an array of entries.");
        }

        var entries = new List<LintSuppression>();
        for (var i = 0; i < array.Count; i++)
        {
            var where = $"lint.ignore[{i}]";
            var entry = AsObject(array[i], name, where);
            CheckKeys(entry, IgnoreKeys, name, where);
            var rule = entry.TryGetPropertyValue("rule", out var r) ? FindRule(AsString(r, name, $"{where}.rule"), name, where) : null;
            var tool = entry.TryGetPropertyValue("tool", out var t) ? AsString(t, name, $"{where}.tool") : null;
            var parameter = entry.TryGetPropertyValue("parameter", out var p) ? AsString(p, name, $"{where}.parameter") : null;
            var reason = entry.TryGetPropertyValue("reason", out var why) ? AsString(why, name, $"{where}.reason", allowEmpty: true) : null;
            var kind = entry.TryGetPropertyValue("kind", out var k) ? ParseKind(AsString(k, name, $"{where}.kind"), name, where) : (LintTargetKind?)null;
            if (rule is null && tool is null)
            {
                throw new FormatException($"{name}: {where}: needs a 'rule' or a 'tool'. To hide everything, set lint.failOn to \"none\".");
            }

            entries.Add(new LintSuppression(rule, tool, parameter, reason) { Kind = kind });
        }

        return entries;
    }

    private static LintTargetKind ParseKind(string value, string name, string where) => value switch
    {
        "tool" => LintTargetKind.Tool,
        "prompt" => LintTargetKind.Prompt,
        "resource" => LintTargetKind.Resource,
        "resourceTemplate" => LintTargetKind.ResourceTemplate,
        "resource template" => LintTargetKind.ResourceTemplate,
        _ => throw new FormatException($"{name}: {where}.kind: unknown kind '{Printable.Text(value, 50)}'. Use tool, prompt, resource or resourceTemplate."),
    };

    private static string FindRule(string id, string name, string where) =>
        LintRules.All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase))?.Id
        ?? throw new FormatException($"{name}: {where}: unknown rule '{Printable.Text(id, 50)}'. Rules: {string.Join(", ", LintRules.All.Select(r => r.Id))}.");

    private static LintSeverity ParseSeverity(JsonNode? node, string name, string where)
    {
        var value = AsString(node, name, where);
        return CliApp.SeverityNames.Contains(value, StringComparer.OrdinalIgnoreCase)
            ? CliApp.ParseSeverity(value)
            : throw new FormatException($"{name}: {where}: unknown severity '{Printable.Text(value, 50)}'. Use {string.Join(", ", CliApp.SeverityNames)}.");
    }

    private static JsonObject AsObject(JsonNode? node, string name, string where) =>
        node as JsonObject ?? throw new FormatException($"{Prefix(name, where)}: expected a JSON object.");

    private static void CheckKeys(JsonObject obj, string[] known, string name, string where)
    {
        foreach (var key in obj.Select(p => p.Key))
        {
            if (!known.Contains(key, StringComparer.Ordinal))
            {
                throw new FormatException($"{Prefix(name, where)}: unknown key '{Printable.Text(key, 50)}'. Keys: {string.Join(", ", known)}.");
            }
        }
    }

    private static string AsString(JsonNode? node, string name, string where, bool allowEmpty = false) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && (allowEmpty || text.Length > 0)
            ? text
            : throw new FormatException($"{name}: {where}: expected a non-empty string.");

    private static bool AsBool(JsonNode? node, string name, string where) =>
        node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : throw new FormatException($"{name}: {where}: expected true or false.");

    private static int AsCount(JsonNode? node, string name, string where) =>
        node is JsonValue value && value.TryGetValue<int>(out var count) && count >= 0 ? count : throw new FormatException($"{name}: {where}: expected a whole number, 0 or more.");

    private static string Prefix(string name, string where) => where.Length == 0 ? name : $"{name}: {where}";
}
