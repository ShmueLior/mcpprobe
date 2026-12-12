using System.Globalization;
using System.Text.Json.Nodes;
using McpProbe.Internal;
using McpProbe.Snapshots;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpProbe.Linting;

/// <summary>
/// Checks tool names, descriptions and parameters for problems that make tools harder for models to use.
/// </summary>
/// <remarks>
/// Parameter rules check top-level parameters. With <see cref="LintOptions.CheckNestedParameters"/> they also check nested
/// object properties and array items, reported as <c>address.zip</c> or <c>stops[].city</c>, following local <c>$ref</c>s.
/// With <see cref="LintOptions.Strict"/>, MCPP009-MCPP012 also walk <c>inputSchema</c> and <c>outputSchema</c> for
/// portability issues (paths such as <c>inputSchema.properties.city</c>). MCPP016 uses the same walk and paths, but runs by default.
/// </remarks>
public static partial class ToolLinter
{
    private static readonly HashSet<string> PayloadParameterNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "arg", "args", "data", "input", "item", "obj", "object", "param", "params", "payload", "val", "value",
    };

    /// <summary>Lints protocol tools.</summary>
    /// <param name="tools">The tools.</param>
    /// <param name="options">Rule options. Defaults to <see cref="LintOptions"/> defaults.</param>
    /// <returns>The findings.</returns>
    public static LintReport Lint(IEnumerable<Tool> tools, LintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return Lint(ToolSurface.FromTools(tools), options);
    }

    /// <summary>Lints client tools.</summary>
    /// <param name="tools">The tools.</param>
    /// <param name="options">Rule options. Defaults to <see cref="LintOptions"/> defaults.</param>
    /// <returns>The findings.</returns>
    public static LintReport Lint(IEnumerable<McpClientTool> tools, LintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return Lint(ToolSurface.FromClientTools(tools), options);
    }

    /// <summary>Lints a captured tool surface.</summary>
    /// <param name="surface">The surface.</param>
    /// <param name="options">Rule options. Defaults to <see cref="LintOptions"/> defaults.</param>
    /// <returns>The findings.</returns>
    public static LintReport Lint(ToolSurface surface, LintOptions? options = null) =>
        LintCore(surface, contracts: null, options);

    /// <summary>Lints a captured tool surface and the prompts from <c>prompts/list</c>.</summary>
    /// <param name="surface">The tool surface.</param>
    /// <param name="prompts">The prompts the server listed. Pass an empty list when it listed none. If prompts were not listed, call <see cref="Lint(ToolSurface, LintOptions?)"/> instead.</param>
    /// <param name="options">Rule options. Defaults to <see cref="LintOptions"/> defaults.</param>
    /// <returns>The findings.</returns>
    public static LintReport Lint(ToolSurface surface, IEnumerable<Prompt> prompts, LintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(prompts);
        return LintCore(surface, new LintListedContracts { Prompts = prompts.ToList() }, options);
    }

    /// <summary>Lints a captured tool surface and the prompts, resource templates and resources the server listed.</summary>
    /// <param name="surface">The tool surface.</param>
    /// <param name="contracts">Listed prompts, resource templates, resources and protocol tools. If those contracts were not listed, call <see cref="Lint(ToolSurface, LintOptions?)"/> instead.</param>
    /// <param name="options">Rule options. Defaults to <see cref="LintOptions"/> defaults.</param>
    /// <returns>The findings.</returns>
    public static LintReport Lint(ToolSurface surface, LintListedContracts contracts, LintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        return LintCore(surface, contracts, options);
    }

    private static LintReport LintCore(ToolSurface surface, LintListedContracts? contracts, LintOptions? options)
    {
        ArgumentNullException.ThrowIfNull(surface);
        var prompts = contracts?.Prompts;
        options ??= new LintOptions();
        if (options.MinToolDescriptionLength < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MinToolDescriptionLength can't be negative.");
        }

        if (options.MinToolDescriptionWords < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MinToolDescriptionWords can't be negative.");
        }

        foreach (var suppression in options.Suppressions)
        {
            if (suppression is null || (suppression.RuleId is null && suppression.ToolPattern is null))
            {
                throw new ArgumentException("Every suppression needs a RuleId or a ToolPattern. To hide everything, set FailOn to None.", nameof(options));
            }
        }

        var findings = new List<LintFinding>();
        var parameterNames = new List<(string Tool, string Path, string Name)>();

        var tools = options.ToolNameFilters.Count == 0
            ? surface.Tools
            : surface.Tools.Where(t => options.ToolNameFilters.Any(pattern => LintSuppression.GlobMatches(pattern, t.Name))).ToList();

        foreach (var tool in tools)
        {
            CheckToolName(tool.Name, options, findings);
            CheckToolDescription(tool, options, findings);
            CheckDestructiveHint(tool, options, findings);
            CheckStructuredOutput(tool, options, findings);
            CheckDescriptionInjection(tool.Description, tool.Name, parameter: null, LintTargetKind.Tool, options, findings);

            var schema = JsonSchemaReader.FromElement(tool.InputSchema);
            LintProperties(new Walk(tool.Name, schema, options, findings, parameterNames), schema, prefix: null);
            SchemaPortabilityLinter.Lint(tool, options, findings);
        }

        CheckConsistency(
            tools.Select(t => (t.Name, (string?)null, t.Name)),
            LintRules.InconsistentToolNaming,
            "Tool",
            options,
            findings);
        CheckConsistency(
            parameterNames.Select(p => (p.Tool, (string?)p.Path, p.Name)),
            LintRules.InconsistentParameterNaming,
            "Parameter",
            options,
            findings);

        LintPrompts(prompts, options, findings);
        LintResources(contracts, options, findings);
        LintIcons(contracts, options, findings);
        CheckServerInstructions(contracts?.Instructions, options, findings);

        var listed = LintListedKinds.None;
        if (prompts is not null)
        {
            listed |= LintListedKinds.Prompts;
        }

        if (contracts?.ResourceTemplates is not null)
        {
            listed |= LintListedKinds.ResourceTemplates;
        }

        if (options.LintResources && contracts?.Resources is not null)
        {
            listed |= LintListedKinds.Resources;
        }

        var (active, suppressed, unused) = LintSuppression.Apply(findings, options.Suppressions, options, listed);
        var (remaining, baselined, stale) = LintBaseline.Apply(findings, active, options.Baseline, options, listed);
        return new LintReport(Order(remaining), options.FailOn, Order(suppressed), unused, Order(baselined), stale);
    }

    private static List<LintFinding> Order(List<LintFinding> findings) => findings
        .OrderByDescending(f => f.Severity)
        .ThenBy(f => f.ToolName, StringComparer.Ordinal)
        .ThenBy(f => f.ParameterName ?? string.Empty, StringComparer.Ordinal)
        .ThenBy(f => f.RuleId, StringComparer.Ordinal)
        .ToList();

    private static void LintProperties(Walk walk, JsonNode? schema, string? prefix)
    {
        var nested = walk.Options.CheckNestedParameters;
        var original = schema;

        // Independent of 'nested' and of the Linted gate below: two $ref sites that share one def must each
        // have their own sibling 'required' checked, even though the def's properties are only walked once.
        if (original is not null)
        {
            CheckRequiredProperties(walk, original, prefix);
        }

        // Follow local refs. Each schema is linted once, at the first path that reaches it, so a type used
        // twice or a recursive type doesn't repeat its findings.
        if (nested && JsonSchemaReader.GetString(schema, "$ref") is { } reference && JsonSchemaReader.TryFindTarget(reference, walk.Root, out var target))
        {
            schema = target;
        }

        if (schema is null || !walk.Linted.Add(schema))
        {
            return;
        }

        var (tool, options, findings) = (walk.Tool, walk.Options, walk.Findings);
        if (nested && JsonSchemaReader.Get(schema, "items") is JsonObject items)
        {
            LintProperties(walk, items, prefix + "[]");
        }

        var properties = JsonSchemaReader.GetProperties(schema);
        if (properties is null)
        {
            return;
        }

        foreach (var (name, property) in properties)
        {
            var path = prefix is null ? name : $"{prefix}.{name}";
            var noun = prefix is null ? "Parameter" : "Property";
            walk.ParameterNames.Add((tool, path, name));

            // A description next to a $ref counts, and so does the referenced schema's own.
            var described = nested && JsonSchemaReader.TryResolveRef(property, walk.Root, out var resolved, out _) ? resolved : property;
            if (string.IsNullOrWhiteSpace(JsonSchemaReader.GetString(described, "description")))
            {
                Add(findings, options, LintRules.ParameterMissingDescription, tool, path,
                    $"{noun} '{path}' has no description. Say what it is and what format it expects.");
            }

            CheckDescriptionInjection(JsonSchemaReader.GetString(described, "description"), tool, path, LintTargetKind.Tool, options, findings);

            if (options.VagueParameterNames.Contains(name) && !IsPayloadOfCreateTool(walk.Tool, prefix, name, options))
            {
                Add(findings, options, LintRules.VagueParameterName, tool, path,
                    $"{noun} name '{path}' is vague. Use a name that says what the value is (for example 'city' instead of 'value').");
            }

            if (nested)
            {
                LintProperties(walk, property, path);
            }
        }
    }

    private const int MaxCompositionDepth = 16;

    // 'schema' is the node as written, before any $ref swap the caller made for its own purposes: a sibling
    // 'required' next to a $ref describes the same object as the ref's target, so it must be checked against
    // the ref's resolved properties, not dropped. Runs regardless of CheckNestedParameters.
    private static void CheckRequiredProperties(Walk walk, JsonNode? schema, string? prefix)
    {
        var (tool, options, findings) = (walk.Tool, walk.Options, walk.Findings);
        if (options.SeverityOf(LintRules.RequiredPropertyNotDefined) == LintSeverity.None)
        {
            return;
        }

        var required = new HashSet<string>(StringComparer.Ordinal);
        var properties = new HashSet<string>(StringComparer.Ordinal);
        if (!CollectRequiredAndProperties(schema, walk.Root, required, properties, depth: 0))
        {
            return;
        }

        foreach (var name in required)
        {
            if (!properties.Contains(name))
            {
                var path = prefix is null ? name : $"{prefix}.{name}";
                var noun = prefix is null ? "Parameter" : "Property";
                Add(findings, options, LintRules.RequiredPropertyNotDefined, tool, path,
                    $"{noun} '{path}' is required but not defined in properties.");
            }
        }
    }

    // Follows a local $ref by unioning the sibling node's own 'required'/'properties'/'allOf' with the
    // resolved target's (see below; not via TryResolveRef, which only overlays, it doesn't union), and treats
    // 'allOf' branches as additive: they describe the same instance, so their properties and required names
    // are unioned (following refs inside a branch too). 'anyOf'/'oneOf' pick between alternatives that can't
    // be resolved statically, so their presence anywhere in the walk makes the whole check bail out rather
    // than guess which branch applies; an unresolved $ref bails out for the same reason.
    private static bool CollectRequiredAndProperties(JsonNode? schema, JsonNode? root, HashSet<string> required, HashSet<string> properties, int depth)
    {
        if (depth > MaxCompositionDepth)
        {
            return false;
        }

        if (JsonSchemaReader.GetString(schema, "$ref") is { } reference)
        {
            if (!JsonSchemaReader.TryFindTarget(reference, root, out var target))
            {
                return false;
            }

            // TryResolveRef only overlays sibling keys the target doesn't already have, so it can't be used
            // here: a sibling 'required' or 'properties' next to the $ref must be unioned with the target's
            // own, not dropped because the target also declares one.
            if (schema is JsonObject refObj)
            {
                required.UnionWith(JsonSchemaReader.GetRequired(refObj));
                if (JsonSchemaReader.GetProperties(refObj) is { } refProperties)
                {
                    foreach (var (name, _) in refProperties)
                    {
                        properties.Add(name);
                    }
                }

                if (JsonSchemaReader.Get(refObj, "allOf") is JsonArray refAllOf)
                {
                    foreach (var branch in refAllOf)
                    {
                        if (!CollectRequiredAndProperties(branch, root, required, properties, depth + 1))
                        {
                            return false;
                        }
                    }
                }
            }

            schema = target;
        }

        if (schema is not JsonObject obj || obj.ContainsKey("anyOf") || obj.ContainsKey("oneOf"))
        {
            return false;
        }

        required.UnionWith(JsonSchemaReader.GetRequired(obj));
        if (JsonSchemaReader.GetProperties(obj) is { } props)
        {
            foreach (var (name, _) in props)
            {
                properties.Add(name);
            }
        }

        if (JsonSchemaReader.Get(obj, "allOf") is JsonArray allOf)
        {
            foreach (var branch in allOf)
            {
                if (!CollectRequiredAndProperties(branch, root, required, properties, depth + 1))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // "value" on set_secret or "data" on publish_events says what it is through the tool name. Top level only.
    private static bool IsPayloadOfCreateTool(string tool, string? prefix, string name, LintOptions options) =>
        prefix is null &&
        PayloadParameterNames.Contains(name) &&
        SplitName(tool).Any(options.PayloadContextTokens.Contains);

    private static void CheckToolName(string name, LintOptions options, List<LintFinding> findings)
    {
        if (name.Length is < 1 or > 128 || !name.All(IsAllowedToolNameChar))
        {
            Add(findings, options, LintRules.InvalidToolName, name, null,
                "Tool names should be 1-128 characters and use only ASCII letters, digits, '_', '-' and '.'.");
        }
    }

    private static bool IsAllowedToolNameChar(char c) =>
        c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-' or '.';

    private static void CheckToolDescription(ToolContract tool, LintOptions options, List<LintFinding> findings)
    {
        var description = tool.Description?.Trim();
        if (string.IsNullOrEmpty(description))
        {
            Add(findings, options, LintRules.ToolMissingDescription, tool.Name, null,
                "Tool has no description. Models pick tools by their description; say what it does and when to use it.");
        }
        else if (RestatesName(tool, description) && options.SeverityOf(LintRules.DescriptionRestatesName) != LintSeverity.None)
        {
            // More specific than MCPP002, so a short tautology reports only this.
            Add(findings, options, LintRules.DescriptionRestatesName, tool.Name, null,
                "Description only restates the tool name. Say what the tool does, what it returns and when to use it.");
        }
        else if (description.Length < options.MinToolDescriptionLength &&
            (options.MinToolDescriptionWords == 0 || description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < options.MinToolDescriptionWords))
        {
            Add(findings, options, LintRules.ToolDescriptionTooShort, tool.Name, null,
                string.Create(CultureInfo.InvariantCulture,
                    $"Description is {description.Length} characters (minimum {options.MinToolDescriptionLength}). Say what the tool does and when to use it."));
        }
    }

    private static bool RestatesName(ToolContract tool, string description)
    {
        var normalized = NormalizeName(description);
        return normalized.Length > 0 &&
            (normalized == NormalizeName(tool.Name) || (tool.Title is { } title && normalized == NormalizeName(title)));
    }

    // "get_forecast", "GetForecast" and "Get forecast." all become "get forecast".
    private static string NormalizeName(string text)
    {
        text = text.Trim();
        if (text.Length > 0 && text[^1] is '.' or ':')
        {
            text = text[..^1];
        }

        return string.Join(' ', SplitName(text)).ToLowerInvariant();
    }

    private static string CollapseWhitespace(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    // Splits a name on '_', '-', '.', whitespace and case changes: "getHTTPStatus_v2" -> get, HTTP, Status, v2.
    internal static List<string> SplitName(string name)
    {
        var segments = new List<string>();
        var start = 0;
        for (var i = 0; i <= name.Length; i++)
        {
            var boundary = i == name.Length || name[i] is '_' or '-' or '.' || char.IsWhiteSpace(name[i]);
            var caseBreak = !boundary && i > start && char.IsUpper(name[i]) &&
                (char.IsLower(name[i - 1]) || (char.IsUpper(name[i - 1]) && i + 1 < name.Length && char.IsLower(name[i + 1])));
            if (boundary || caseBreak)
            {
                if (i > start)
                {
                    segments.Add(name[start..i]);
                }

                start = boundary ? i + 1 : i;
            }
        }

        return segments;
    }

    private static void CheckDestructiveHint(ToolContract tool, LintOptions options, List<LintFinding> findings)
    {
        var hints = tool.Annotations;
        if (hints is null || options.SeverityOf(LintRules.DestructiveHintMismatch) == LintSeverity.None)
        {
            return;
        }

        string? message = null;
        if (hints.ReadOnlyHint == true && hints.DestructiveHint == true)
        {
            message = "Tool is marked read-only and destructive at the same time. Set destructiveHint to false, or drop readOnlyHint if the tool can destroy data.";
        }
        else if ((hints.DestructiveHint == false || hints.ReadOnlyHint == true) &&
            SplitName(tool.Name).FirstOrDefault(options.DestructiveNameTokens.Contains) is { } token)
        {
            var quoted = Printable.Text(token.ToLowerInvariant(), 40);
            // With readOnlyHint true, "set destructiveHint to true" would only trade this for the read-only + destructive finding.
            message = (hints.ReadOnlyHint, hints.DestructiveHint) switch
            {
                (true, false) => $"Tool name contains '{quoted}', which suggests it deletes or overwrites data, but readOnlyHint is true and destructiveHint is false. Drop readOnlyHint and set destructiveHint to true, or rename the tool if it only reads.",
                (true, _) => $"Tool name contains '{quoted}', which suggests it deletes or overwrites data, but readOnlyHint is true. Drop readOnlyHint, or rename the tool if it only reads.",
                _ => $"Tool name contains '{quoted}', which suggests it deletes or overwrites data, but destructiveHint is false. Set destructiveHint to true, or rename the tool if it is safe.",
            };
        }

        if (message is not null)
        {
            Add(findings, options, LintRules.DestructiveHintMismatch, tool.Name, null, message);
        }
    }

    private static void CheckStructuredOutput(ToolContract tool, LintOptions options, List<LintFinding> findings)
    {
        if (tool.OutputSchema is not null ||
            string.IsNullOrWhiteSpace(tool.Description) ||
            options.SeverityOf(LintRules.StructuredOutputWithoutSchema) == LintSeverity.None)
        {
            return;
        }

        var text = CollapseWhitespace(tool.Description);
        foreach (var cue in options.StructuredOutputCues)
        {
            var phrase = CollapseWhitespace(cue);
            if (phrase.Length > 0 && ContainsWords(text, phrase))
            {
                Add(findings, options, LintRules.StructuredOutputWithoutSchema, tool.Name, null,
                    "Description says the tool returns structured results, but it has no outputSchema. Declare an outputSchema (C#: UseStructuredContent = true) so clients can validate and use the result.");
                return;
            }
        }
    }

    // Whole-word match: the phrase must not be preceded or followed by a letter or digit.
    private static bool ContainsWords(string text, string phrase)
    {
        for (var i = text.IndexOf(phrase, StringComparison.Ordinal); i >= 0; i = text.IndexOf(phrase, i + 1, StringComparison.Ordinal))
        {
            var end = i + phrase.Length;
            if ((i == 0 || !char.IsLetterOrDigit(text[i - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
            {
                return true;
            }
        }

        return false;
    }

    private static void CheckConsistency(
        IEnumerable<(string Tool, string? Parameter, string Name)> items,
        LintRule rule,
        string noun,
        LintOptions options,
        List<LintFinding> findings,
        LintTargetKind kind = LintTargetKind.Tool)
    {
        if (options.SeverityOf(rule) == LintSeverity.None)
        {
            return;
        }

        var classified = items
            .Select(i => (i.Tool, i.Parameter, i.Name, Style: NamingStyles.Detect(i.Name)))
            .Where(i => i.Style != NamingStyle.Lower)
            .ToList();

        // Single lowercase words fit any style, so they never decide the majority or get flagged.
        var counts = classified
            .Where(i => i.Style != NamingStyle.Other)
            .GroupBy(i => i.Style)
            .Select(g => (Style: g.Key, Count: g.Count()))
            .ToList();
        if (counts.Count == 0)
        {
            return;
        }

        // A majority needs strictly more names than every other style. On a tie nothing is "most", so report nothing.
        var top = counts.Max(c => c.Count);
        var leaders = counts.Where(c => c.Count == top).ToList();
        if (leaders.Count != 1)
        {
            return;
        }

        var majority = leaders[0].Style;
        foreach (var item in classified.Where(i => i.Style != majority))
        {
            Add(findings, options, rule, item.Tool, item.Parameter,
                $"{noun} name '{item.Name}' is {NamingStyles.Describe(item.Name, item.Style)}, but most {noun.ToLowerInvariant()} names on this server are {NamingStyles.Label(majority)}.",
                kind);
        }
    }

    internal static void Add(List<LintFinding> findings, LintOptions options, LintRule rule, string tool, string? parameter, string message, LintTargetKind kind = LintTargetKind.Tool)
    {
        var severity = options.SeverityOf(rule);
        if (severity != LintSeverity.None)
        {
            findings.Add(new LintFinding(rule.Id, severity, tool, parameter, message) { Kind = kind });
        }
    }

    private sealed class Walk(string tool, JsonNode? root, LintOptions options, List<LintFinding> findings, List<(string Tool, string Path, string Name)> parameterNames)
    {
        public string Tool { get; } = tool;

        public JsonNode? Root { get; } = root;

        public LintOptions Options { get; } = options;

        public List<LintFinding> Findings { get; } = findings;

        public List<(string Tool, string Path, string Name)> ParameterNames { get; } = parameterNames;

        public HashSet<JsonNode> Linted { get; } = new(ReferenceEqualityComparer.Instance);
    }
}
