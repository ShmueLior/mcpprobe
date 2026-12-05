using System.Text.Json;
using System.Text.Json.Nodes;
using McpProbe.Internal;
using McpProbe.Linting;

namespace McpProbe.Snapshots;

/// <summary>
/// Compares two tool surfaces and classifies every change as breaking or non-breaking.
/// </summary>
/// <remarks>
/// <para>Input schemas (what clients send) may widen but not narrow. Output schemas (what clients read) may narrow but not widen.</para>
/// <para>
/// Breaking: a removed tool, a removed parameter, a new required parameter, a parameter that became required,
/// a narrowed input type, a removed enum value or a tighter input constraint (a higher <c>minimum</c>, a lower <c>maxLength</c>,
/// a new or changed <c>pattern</c> or <c>format</c>, a new <c>const</c>, <c>uniqueItems: true</c>, <c>additionalProperties: false</c>
/// and so on). For output schemas: a removed output schema or property, a property that became optional, a widened type,
/// a new enum value or a looser constraint.
/// </para>
/// <para>
/// Non-breaking: added tools, optional parameters and output properties, description, title, annotation and icon changes,
/// widened input types and looser input constraints. Other JSON Schema keywords (<c>allOf</c>, <c>anyOf</c>, <c>oneOf</c> and so on) are
/// reported as <see cref="ToolSurfaceChangeKind.KeywordChanged"/> without being classified.
/// </para>
/// <para>
/// Local <c>$ref</c>s (<c>#/$defs/...</c>, <c>#/definitions/...</c>, <c>#/properties/...</c>) are followed, so a change inside a
/// referenced schema is classified like an inline one, at the path where it's used. Other refs are compared as plain keywords.
/// </para>
/// <para>
/// When both sides give <c>additionalProperties</c> (or <c>unevaluatedProperties</c>, <c>additionalItems</c>, <c>unevaluatedItems</c>)
/// as a schema, the two schemas are compared at a path such as <c>input.meta[additionalProperties]</c>.
/// </para>
/// <para>
/// With a tool-name filter, a baseline tool outside the filter is never reported as removed, and a current tool outside the filter is never reported as added.
/// </para>
/// </remarks>
public static class ToolSurfaceComparer
{
    // Schemas whose refs fan out (each def used several times by the next) grow exponentially when expanded.
    // Past this many expansions per schema, refs are compared as plain keywords, like before refs were followed.
    private const int MaxRefExpansions = 1000;

    private static readonly HashSet<string> s_handledKeywords = new(StringComparer.Ordinal)
    {
        "type", "properties", "required", "enum", "items", "description",
    };

    // Bounds and whether a larger value makes them tighter (lower bounds) or looser (upper bounds).
    private static readonly (string Keyword, bool LargerIsTighter)[] s_bounds =
    [
        ("minimum", true), ("exclusiveMinimum", true), ("minLength", true), ("minItems", true), ("minProperties", true),
        ("maximum", false), ("exclusiveMaximum", false), ("maxLength", false), ("maxItems", false), ("maxProperties", false),
    ];

    private static readonly string[] s_stringConstraints = ["pattern", "format"];

    // Keywords that say what extra properties or items may look like; a missing one allows anything.
    private static readonly string[] s_extraKeywords = ["additionalProperties", "unevaluatedProperties", "additionalItems", "unevaluatedItems"];

    /// <summary>Compares a baseline surface with the current one.</summary>
    /// <param name="baseline">The committed (expected) surface.</param>
    /// <param name="current">The surface the server exposes now.</param>
    /// <returns>The classified changes.</returns>
    public static ToolSurfaceDiff Compare(ToolSurface baseline, ToolSurface current) =>
        Compare(baseline, current, toolNameFilters: null);

    /// <summary>Compares a baseline surface with the current one, optionally limited to tools whose name matches a filter.</summary>
    /// <param name="baseline">The committed (expected) surface.</param>
    /// <param name="current">The surface the server exposes now.</param>
    /// <param name="toolNameFilters">
    /// Glob patterns (<c>*</c> and <c>?</c>, case-sensitive) that limit the comparison to tools whose name matches at least one
    /// pattern, on both <paramref name="baseline"/> and <paramref name="current"/>. Null or empty (the default) compares every tool.
    /// </param>
    /// <returns>The classified changes.</returns>
    public static ToolSurfaceDiff Compare(ToolSurface baseline, ToolSurface current, IReadOnlyCollection<string>? toolNameFilters)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);

        var baselineTools = Filter(baseline.Tools, toolNameFilters);
        var currentTools = Filter(current.Tools, toolNameFilters);

        var changes = new List<ToolSurfaceChange>();
        var oldTools = baselineTools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var newTools = currentTools.ToDictionary(t => t.Name, StringComparer.Ordinal);

        foreach (var old in baselineTools)
        {
            if (!newTools.TryGetValue(old.Name, out var cur))
            {
                changes.Add(new(old.Name, null, ToolSurfaceChangeKind.ToolRemoved, ChangeSeverity.Breaking, "Tool was removed."));
                continue;
            }

            CompareTool(old, cur, changes);
        }

        foreach (var cur in currentTools)
        {
            if (!oldTools.ContainsKey(cur.Name))
            {
                changes.Add(new(cur.Name, null, ToolSurfaceChangeKind.ToolAdded, ChangeSeverity.NonBreaking, "Tool was added."));
            }
        }

        var ordered = changes
            .OrderByDescending(c => c.Severity)
            .ThenBy(c => c.ToolName, StringComparer.Ordinal)
            .ThenBy(c => c.Path ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(c => c.Kind)
            .ToList();
        return new ToolSurfaceDiff(ordered);
    }

    private static IReadOnlyList<ToolContract> Filter(IReadOnlyList<ToolContract> tools, IReadOnlyCollection<string>? patterns) =>
        patterns is null || patterns.Count == 0
            ? tools
            : tools.Where(t => patterns.Any(pattern => LintSuppression.GlobMatches(pattern, t.Name))).ToList();

    private static void CompareTool(ToolContract old, ToolContract cur, List<ToolSurfaceChange> changes)
    {
        var tool = old.Name;
        if (!string.Equals(old.Title, cur.Title, StringComparison.Ordinal))
        {
            changes.Add(TextChange(tool, path: null, ToolSurfaceChangeKind.TitleChanged, "Title", old.Title, cur.Title));
        }

        if (!string.Equals(old.Description, cur.Description, StringComparison.Ordinal))
        {
            changes.Add(TextChange(tool, path: null, ToolSurfaceChangeKind.DescriptionChanged, "Description", old.Description, cur.Description));
        }

        CompareAnnotations(tool, old.Annotations, cur.Annotations, changes);
        CompareIcons(tool, old.Icons, cur.Icons, changes);
        CompareMeta(tool, old.Meta, cur.Meta, changes);

        var context = new Context(tool, changes);
        CompareRoot(context, Side.Input, JsonSchemaReader.FromElement(old.InputSchema), JsonSchemaReader.FromElement(cur.InputSchema));

        switch (old.OutputSchema, cur.OutputSchema)
        {
            case (null, null):
                break;
            case (null, not null):
                changes.Add(new(tool, "output", ToolSurfaceChangeKind.OutputSchemaAdded, ChangeSeverity.NonBreaking, "Output schema was added."));
                break;
            case (not null, null):
                changes.Add(new(tool, "output", ToolSurfaceChangeKind.OutputSchemaRemoved, ChangeSeverity.Breaking, "Output schema was removed."));
                break;
            case ({ } o, { } c):
                CompareRoot(context, Side.Output, JsonSchemaReader.FromElement(o), JsonSchemaReader.FromElement(c));
                break;
        }
    }

    private static void CompareRoot(Context context, Side side, JsonNode? old, JsonNode? cur)
    {
        context.OldRoot = old;
        context.CurRoot = cur;
        // When every ref resolves, changes inside $defs show up where they're used, so don't report the raw keyword too.
        context.SkipDefinitions = JsonSchemaReader.AllRefsResolve(old) && JsonSchemaReader.AllRefsResolve(cur);
        context.RefExpansions = 0;
        CompareSchema(context, side, string.Empty, old, cur);
    }

    private static void CompareAnnotations(string tool, ToolContractAnnotations? old, ToolContractAnnotations? cur, List<ToolSurfaceChange> changes)
    {
        Check("readOnlyHint", old?.ReadOnlyHint, cur?.ReadOnlyHint);
        Check("destructiveHint", old?.DestructiveHint, cur?.DestructiveHint);
        Check("idempotentHint", old?.IdempotentHint, cur?.IdempotentHint);
        Check("openWorldHint", old?.OpenWorldHint, cur?.OpenWorldHint);

        void Check(string name, bool? before, bool? after)
        {
            if (before != after)
            {
                changes.Add(new(tool, null, ToolSurfaceChangeKind.AnnotationsChanged, ChangeSeverity.NonBreaking,
                    $"Annotation '{name}' changed from {Format(before)} to {Format(after)}."));
            }
        }

        static string Format(bool? value) => value switch
        {
            true => "true",
            false => "false",
            null => "unset",
        };
    }

    private static void CompareSchema(Context context, Side side, string path, JsonNode? old, JsonNode? cur)
    {
        var oldIsRef = JsonSchemaReader.TryResolveRef(old, context.OldRoot, out var oldResolved, out var oldRef);
        var curIsRef = JsonSchemaReader.TryResolveRef(cur, context.CurRoot, out var curResolved, out var curRef);
        if ((!oldIsRef && !curIsRef) || context.RefExpansions >= MaxRefExpansions)
        {
            if (oldIsRef || curIsRef)
            {
                // A ref is left unexpanded, so report $defs changes at the root again (the root's keywords are compared last).
                context.SkipDefinitions = false;
            }

            CompareResolved(context, side, path, old, cur);
            return;
        }

        // Recursive schemas: if this pair of refs is already being compared further up, it's covered there.
        if (!context.Expanding.Add((oldRef, curRef)))
        {
            return;
        }

        context.RefExpansions++;

        try
        {
            CompareResolved(context, side, path, oldIsRef ? oldResolved : old, curIsRef ? curResolved : cur);
        }
        finally
        {
            context.Expanding.Remove((oldRef, curRef));
        }
    }

    private static void CompareResolved(Context context, Side side, string path, JsonNode? old, JsonNode? cur)
    {
        CompareType(context, side, path, old, cur);
        CompareEnum(context, side, path, old, cur);

        var before = path.Length > 0 ? JsonSchemaReader.GetString(old, "description") : null;
        var after = path.Length > 0 ? JsonSchemaReader.GetString(cur, "description") : null;
        if (path.Length > 0 && !string.Equals(before, after, StringComparison.Ordinal))
        {
            context.Add(
                side,
                path,
                ToolSurfaceChangeKind.DescriptionChanged,
                ChangeSeverity.NonBreaking,
                $"Description of {Describe(side, path)} changed from {QuoteChangedText(before)} to {QuoteChangedText(after)}.",
                before,
                after);
        }

        CompareProperties(context, side, path, old, cur);

        var oldItems = JsonSchemaReader.Get(old, "items");
        var curItems = JsonSchemaReader.Get(cur, "items");
        if (oldItems is JsonObject || curItems is JsonObject)
        {
            CompareSchema(context, side, path + "[]", oldItems as JsonObject, curItems as JsonObject);
        }

        var classified = CompareConstraints(context, side, path, old, cur);
        CompareOtherKeywords(context, side, path, old, cur, classified);
    }

    /// <summary>Classifies bounds, <c>multipleOf</c>, <c>pattern</c>, <c>format</c>, <c>uniqueItems</c>, <c>const</c> and the additional/unevaluated keywords; returns the keywords it handled.</summary>
    private static HashSet<string> CompareConstraints(Context context, Side side, string path, JsonNode? old, JsonNode? cur)
    {
        var handled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (keyword, largerIsTighter) in s_bounds)
        {
            var before = JsonSchemaReader.Get(old, keyword);
            var after = JsonSchemaReader.Get(cur, keyword);
            if (before is null && after is null)
            {
                continue;
            }

            if ((before is not null && !TryGetNumber(before, out _)) || (after is not null && !TryGetNumber(after, out _)))
            {
                continue; // For example draft 4's boolean exclusiveMinimum: left to CompareOtherKeywords.
            }

            handled.Add(keyword);
            bool tighter;
            if (before is null || after is null)
            {
                tighter = before is null;
            }
            else
            {
                TryGetNumber(before, out var b);
                TryGetNumber(after, out var a);
                if (a == b)
                {
                    continue;
                }

                tighter = largerIsTighter ? a > b : a < b;
            }

            AddConstraintChange(context, side, path, keyword, before, after, tighter);
        }

        var oldMultiple = JsonSchemaReader.Get(old, "multipleOf");
        var curMultiple = JsonSchemaReader.Get(cur, "multipleOf");
        if ((oldMultiple is not null || curMultiple is not null) &&
            (oldMultiple is null || TryGetDecimal(oldMultiple, out _)) && (curMultiple is null || TryGetDecimal(curMultiple, out _)))
        {
            handled.Add("multipleOf");
            TryGetDecimal(oldMultiple, out var b);
            TryGetDecimal(curMultiple, out var a);
            if (oldMultiple is null || curMultiple is null || a != b)
            {
                // Every multiple of b is a multiple of a exactly when b is a multiple of a. 3 -> 2 is neither.
                bool? tighter = oldMultiple is null ? true : curMultiple is null ? false : b % a == 0 ? false : a % b == 0 ? true : null;
                AddConstraintChange(context, side, path, "multipleOf", oldMultiple, curMultiple, tighter);
            }
        }

        foreach (var keyword in s_stringConstraints)
        {
            var before = JsonSchemaReader.Get(old, keyword);
            var after = JsonSchemaReader.Get(cur, keyword);
            var oldText = JsonSchemaReader.GetString(old, keyword);
            var curText = JsonSchemaReader.GetString(cur, keyword);
            if ((before is null && after is null) || (before is not null && oldText is null) || (after is not null && curText is null))
            {
                continue;
            }

            handled.Add(keyword);
            if (!string.Equals(oldText, curText, StringComparison.Ordinal))
            {
                // Two regexes or formats can't be compared, so a changed one counts as neither tighter nor looser.
                bool? tighter = before is null ? true : after is null ? false : null;
                AddConstraintChange(context, side, path, keyword, before, after, tighter);
            }
        }

        // uniqueItems defaults to false, so a missing value is the same as false.
        var oldUnique = JsonSchemaReader.Get(old, "uniqueItems");
        var curUnique = JsonSchemaReader.Get(cur, "uniqueItems");
        if ((oldUnique is not null || curUnique is not null) &&
            (oldUnique is null || TryGetBool(oldUnique, out _)) && (curUnique is null || TryGetBool(curUnique, out _)))
        {
            handled.Add("uniqueItems");
            var b = TryGetBool(oldUnique, out var bv) && bv;
            var a = TryGetBool(curUnique, out var av) && av;
            if (a != b)
            {
                AddConstraintChange(context, side, path, "uniqueItems", oldUnique, curUnique, a);
            }
        }

        // const may be null, so look at presence rather than the node.
        JsonNode? oldConst = null;
        JsonNode? curConst = null;
        var hadConst = old is JsonObject oldObj && oldObj.TryGetPropertyValue("const", out oldConst);
        var hasConst = cur is JsonObject curObj && curObj.TryGetPropertyValue("const", out curConst);
        if (hadConst || hasConst)
        {
            handled.Add("const");
            if (hadConst != hasConst ||
                !string.Equals(JsonSchemaReader.ToCompactJson(oldConst), JsonSchemaReader.ToCompactJson(curConst), StringComparison.Ordinal))
            {
                bool? tighter = !hadConst ? true : !hasConst ? false : null;
                AddConstraintChange(context, side, path, "const", oldConst, curConst, tighter, hadConst, hasConst);
            }
        }

        foreach (var keyword in s_extraKeywords)
        {
            var before = JsonSchemaReader.Get(old, keyword);
            var after = JsonSchemaReader.Get(cur, keyword);
            if (!TryRankExtras(before, out var b) || !TryRankExtras(after, out var a) || (before is null && after is null))
            {
                continue; // Other value kinds are left to CompareOtherKeywords.
            }

            handled.Add(keyword);
            if (before is JsonObject && after is JsonObject)
            {
                // Both sides constrain the extras with a schema: compare those schemas like any other.
                CompareSchema(context, side, path + "[" + keyword + "]", before, after);
            }
            else if (a != b)
            {
                AddConstraintChange(context, side, path, keyword, before, after, a > b);
            }
        }

        return handled;
    }

    // tighter is null when the new constraint is neither tighter nor looser, which breaks both ways.
    private static void AddConstraintChange(
        Context context, Side side, string path, string keyword, JsonNode? before, JsonNode? after, bool? tighter, bool? hadBefore = null, bool? hasAfter = null)
    {
        // Inputs may accept more than before; outputs may promise more than before.
        var severity = tighter is null || tighter == (side == Side.Input) ? ChangeSeverity.Breaking : ChangeSeverity.NonBreaking;
        var direction = tighter switch
        {
            true => "tighter",
            false => "looser",
            null => "neither tighter nor looser",
        };
        var subject = path.Length == 0 ? (side == Side.Input ? "the input schema" : "the output schema") : Describe(side, path);
        context.Add(side, path, ToolSurfaceChangeKind.ConstraintChanged, severity,
            $"'{keyword}' on {subject} changed from {Show(before, hadBefore ?? before is not null)} to {Show(after, hasAfter ?? after is not null)} ({direction}).");

        // Patterns as written: ToJsonString would escape characters like '+'.
        static string Show(JsonNode? node, bool present) =>
            node is JsonValue v && v.TryGetValue(out string? s) ? (s.Length <= 60 ? $"'{s}'" : $"'{s[..57]}...'") : Preview(present, node);
    }

    private static bool TryGetNumber(JsonNode? node, out double value)
    {
        value = 0;
        return node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out value) && double.IsFinite(value);
    }

    private static bool TryGetBool(JsonNode? node, out bool value)
    {
        value = false;
        return node is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False && v.TryGetValue(out value);
    }

    // How much an additionalProperties-like keyword restricts extra properties or items:
    // 0 allows anything (missing, true or {}), 1 requires a schema, 2 forbids them (false).
    private static bool TryRankExtras(JsonNode? node, out int rank)
    {
        rank = node switch
        {
            null => 0,
            JsonObject extras => extras.Count == 0 ? 0 : 1,
            _ when TryGetBool(node, out var allowed) => allowed ? 0 : 2,
            _ => -1,
        };
        return rank >= 0;
    }

    private static bool TryGetDecimal(JsonNode? node, out decimal value)
    {
        value = 0;
        return node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out value) && value > 0;
    }

    private static void CompareType(Context context, Side side, string path, JsonNode? old, JsonNode? cur)
    {
        var oldTypes = JsonSchemaReader.GetTypes(old);
        var curTypes = JsonSchemaReader.GetTypes(cur);
        if (SameTypes(oldTypes, curTypes))
        {
            return;
        }

        // Inputs may accept more than before; outputs may promise less than before.
        var compatible = side == Side.Input ? Accepts(curTypes, oldTypes) : Accepts(oldTypes, curTypes);
        var severity = compatible ? ChangeSeverity.NonBreaking : ChangeSeverity.Breaking;
        var subject = path.Length == 0 ? (side == Side.Input ? "Input schema" : "Output schema") : Capitalize(Describe(side, path));
        context.Add(side, path, ToolSurfaceChangeKind.TypeChanged, severity,
            $"{subject} type changed from {JsonSchemaReader.FormatTypes(oldTypes)} to {JsonSchemaReader.FormatTypes(curTypes)}.");
    }

    private static void CompareEnum(Context context, Side side, string path, JsonNode? old, JsonNode? cur)
    {
        var oldEnum = ReadEnum(old);
        var curEnum = ReadEnum(cur);
        if (oldEnum is null && curEnum is null)
        {
            return;
        }

        var subject = path.Length == 0 ? (side == Side.Input ? "the input schema" : "the output schema") : Describe(side, path);
        if (oldEnum is null)
        {
            // A new restriction: inputs that were accepted may now be rejected.
            context.Add(side, path, ToolSurfaceChangeKind.EnumChanged, side == Side.Input ? ChangeSeverity.Breaking : ChangeSeverity.NonBreaking,
                $"Allowed values were added to {subject}: {string.Join(", ", curEnum!)}.");
            return;
        }

        if (curEnum is null)
        {
            context.Add(side, path, ToolSurfaceChangeKind.EnumChanged, side == Side.Input ? ChangeSeverity.NonBreaking : ChangeSeverity.Breaking,
                $"The allowed-values restriction was removed from {subject}.");
            return;
        }

        var removed = oldEnum.Except(curEnum, StringComparer.Ordinal).ToList();
        var added = curEnum.Except(oldEnum, StringComparer.Ordinal).ToList();
        if (removed.Count > 0)
        {
            context.Add(side, path, ToolSurfaceChangeKind.EnumChanged, side == Side.Input ? ChangeSeverity.Breaking : ChangeSeverity.NonBreaking,
                $"Allowed values removed from {subject}: {string.Join(", ", removed)}.");
        }

        if (added.Count > 0)
        {
            context.Add(side, path, ToolSurfaceChangeKind.EnumChanged, side == Side.Input ? ChangeSeverity.NonBreaking : ChangeSeverity.Breaking,
                $"Allowed values added to {subject}: {string.Join(", ", added)}.");
        }
    }

    private static void CompareProperties(Context context, Side side, string path, JsonNode? old, JsonNode? cur)
    {
        var oldProps = JsonSchemaReader.GetProperties(old);
        var curProps = JsonSchemaReader.GetProperties(cur);
        var oldRequired = JsonSchemaReader.GetRequired(old);
        var curRequired = JsonSchemaReader.GetRequired(cur);
        if (oldProps is null && curProps is null && oldRequired.Count == 0 && curRequired.Count == 0)
        {
            return;
        }

        var oldNames = oldProps?.Select(p => p.Key).ToList() ?? [];
        var curNames = curProps?.Select(p => p.Key).ToList() ?? [];
        var added = curNames.Except(oldNames, StringComparer.Ordinal).ToList();

        foreach (var name in oldNames)
        {
            var childPath = Join(path, name);
            var oldChild = oldProps![name];
            if (curProps is null || !curProps.TryGetPropertyValue(name, out var curChild))
            {
                var hint = RenameHint(oldChild, added, curProps);
                context.Add(side, childPath, ToolSurfaceChangeKind.PropertyRemoved, ChangeSeverity.Breaking,
                    $"{Capitalize(Describe(side, childPath))} was removed{hint}.");
                continue;
            }

            var wasRequired = oldRequired.Contains(name);
            var isRequired = curRequired.Contains(name);
            if (!wasRequired && isRequired)
            {
                context.Add(side, childPath, ToolSurfaceChangeKind.BecameRequired, side == Side.Input ? ChangeSeverity.Breaking : ChangeSeverity.NonBreaking,
                    $"{Capitalize(Describe(side, childPath))} became required.");
            }
            else if (wasRequired && !isRequired)
            {
                context.Add(side, childPath, ToolSurfaceChangeKind.BecameOptional, side == Side.Input ? ChangeSeverity.NonBreaking : ChangeSeverity.Breaking,
                    $"{Capitalize(Describe(side, childPath))} became optional.");
            }

            CompareSchema(context, side, childPath, oldChild, curChild);
        }

        foreach (var name in added)
        {
            var childPath = Join(path, name);
            var required = curRequired.Contains(name);
            var severity = side == Side.Input && required ? ChangeSeverity.Breaking : ChangeSeverity.NonBreaking;
            context.Add(side, childPath, ToolSurfaceChangeKind.PropertyAdded, severity,
                $"{Capitalize(Describe(side, childPath))} was added ({(required ? "required" : "optional")}).");
        }

        // "required" may name properties that "properties" doesn't declare; requiring one still breaks callers.
        foreach (var name in oldRequired.Union(curRequired).Order(StringComparer.Ordinal))
        {
            if ((oldProps?.ContainsKey(name) ?? false) || (curProps?.ContainsKey(name) ?? false))
            {
                continue;
            }

            var childPath = Join(path, name);
            if (!oldRequired.Contains(name))
            {
                context.Add(side, childPath, ToolSurfaceChangeKind.BecameRequired, side == Side.Input ? ChangeSeverity.Breaking : ChangeSeverity.NonBreaking,
                    $"{Capitalize(Describe(side, childPath))} became required (it isn't declared in 'properties').");
            }
            else if (!curRequired.Contains(name))
            {
                context.Add(side, childPath, ToolSurfaceChangeKind.BecameOptional, side == Side.Input ? ChangeSeverity.NonBreaking : ChangeSeverity.Breaking,
                    $"{Capitalize(Describe(side, childPath))} became optional (it isn't declared in 'properties').");
            }
        }
    }

    private static void CompareOtherKeywords(Context context, Side side, string path, JsonNode? old, JsonNode? cur, HashSet<string> classified)
    {
        var oldObj = old as JsonObject;
        var curObj = cur as JsonObject;
        var keys = (oldObj?.Select(p => p.Key) ?? [])
            .Union(curObj?.Select(p => p.Key) ?? [], StringComparer.Ordinal)
            .Where(k => !s_handledKeywords.Contains(k) && !classified.Contains(k))
            .Where(k => !(path.Length == 0 && context.SkipDefinitions && k is "$defs" or "definitions"))
            .OrderBy(k => k, StringComparer.Ordinal);

        foreach (var key in keys)
        {
            JsonNode? before = null;
            JsonNode? after = null;
            var hadBefore = oldObj is not null && oldObj.TryGetPropertyValue(key, out before);
            var hasAfter = curObj is not null && curObj.TryGetPropertyValue(key, out after);
            if (hadBefore == hasAfter && JsonNode.DeepEquals(before, after))
            {
                continue;
            }

            var subject = path.Length == 0 ? (side == Side.Input ? "the input schema" : "the output schema") : Describe(side, path);
            context.Add(side, path, ToolSurfaceChangeKind.KeywordChanged, ChangeSeverity.NonBreaking,
                $"Keyword '{key}' on {subject} changed from {Preview(hadBefore, before)} to {Preview(hasAfter, after)} (not classified, review by hand).");
        }
    }

    private static string RenameHint(JsonNode? removed, List<string> added, JsonObject? curProps)
    {
        if (curProps is null)
        {
            return string.Empty;
        }

        var removedTypes = JsonSchemaReader.GetTypes(removed);
        var candidates = added.Where(a => SameTypes(removedTypes, JsonSchemaReader.GetTypes(curProps[a]))).ToList();
        return candidates.Count == 1 ? $" (possibly renamed to '{candidates[0]}')" : string.Empty;
    }

    private static List<string>? ReadEnum(JsonNode? schema) =>
        JsonSchemaReader.Get(schema, "enum") is JsonArray array
            ? array.Select(JsonSchemaReader.ToCompactJson).ToList()
            : null;

    private static bool SameTypes(SortedSet<string>? a, SortedSet<string>? b) =>
        (a is null && b is null) || (a is not null && b is not null && a.SetEquals(b));

    /// <summary>Whether a schema with <paramref name="wider"/> types accepts every value of <paramref name="narrower"/> types.</summary>
    private static bool Accepts(SortedSet<string>? wider, SortedSet<string>? narrower)
    {
        if (wider is null)
        {
            return true;
        }

        if (narrower is null)
        {
            return false;
        }

        return narrower.All(t => wider.Contains(t) || (t == "integer" && wider.Contains("number")));
    }

    private static void CompareIcons(string tool, IReadOnlyList<IconContract>? old, IReadOnlyList<IconContract>? cur, List<ToolSurfaceChange> changes)
    {
        if (IconContract.ListsEqual(old, cur))
        {
            return;
        }

        changes.Add(new(
            tool,
            null,
            ToolSurfaceChangeKind.IconsChanged,
            ChangeSeverity.NonBreaking,
            $"Icons changed from {FormatIcons(old)} to {FormatIcons(cur)}."));
    }

    private static void CompareMeta(string tool, JsonElement? old, JsonElement? cur, List<ToolSurfaceChange> changes)
    {
        var oldNode = old is { } o ? JsonSchemaReader.FromElement(o) : null;
        var curNode = cur is { } c ? JsonSchemaReader.FromElement(c) : null;
        if (old.HasValue == cur.HasValue && JsonNode.DeepEquals(oldNode, curNode))
        {
            return;
        }

        changes.Add(new(
            tool,
            null,
            ToolSurfaceChangeKind.MetaChanged,
            ChangeSeverity.NonBreaking,
            $"Meta changed from {Preview(old.HasValue, oldNode)} to {Preview(cur.HasValue, curNode)}."));
    }

    private static string FormatIcons(IReadOnlyList<IconContract>? icons)
    {
        if (icons is null || icons.Count == 0)
        {
            return "(unset)";
        }

        var parts = new List<string>(icons.Count);
        foreach (var icon in icons)
        {
            var fields = new List<string> { "src: '" + Printable.Truncate(DisplayIconSource(icon.Source), ChangedTextPreviewLength) + "'" };
            if (icon.MimeType is not null)
            {
                fields.Add("mimeType: '" + Printable.Truncate(icon.MimeType, ChangedTextPreviewLength) + "'");
            }

            if (icon.Sizes is { Count: > 0 })
            {
                fields.Add("sizes: [" + string.Join(", ", icon.Sizes.Select(s => "'" + Printable.Truncate(s, ChangedTextPreviewLength) + "'")) + "]");
            }

            if (icon.Theme is not null)
            {
                fields.Add("theme: '" + Printable.Truncate(icon.Theme, ChangedTextPreviewLength) + "'");
            }

            parts.Add("{" + string.Join(", ", fields) + "}");
        }

        return "[" + string.Join(", ", parts) + "]";
    }

    private static string DisplayIconSource(string source)
    {
        if (!source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return source;
        }

        var bytes = System.Text.Encoding.UTF8.GetByteCount(source);
        var comma = source.IndexOf(',');
        var prefix = comma < 0 ? "data:" : source[..(comma + 1)];
        return prefix + "..." + " (" + bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes)";
    }

    // Each side is truncated on its own so a long "before" cannot hide the "after" in the message.
    private const int ChangedTextPreviewLength = 120;

    private static ToolSurfaceChange TextChange(string tool, string? path, ToolSurfaceChangeKind kind, string subject, string? before, string? after) =>
        new(tool, path, kind, ChangeSeverity.NonBreaking, $"{subject} changed from {QuoteChangedText(before)} to {QuoteChangedText(after)}.")
        {
            Before = before,
            After = after,
        };

    private static string QuoteChangedText(string? value) =>
        value is null ? "(unset)" : "'" + Printable.Truncate(value, ChangedTextPreviewLength) + "'";

    private static string Join(string path, string name) => path.Length == 0 ? name : path + "." + name;

    private static string Describe(Side side, string path) => side switch
    {
        Side.Input when !path.Contains('.', StringComparison.Ordinal) && !path.Contains('[', StringComparison.Ordinal) => $"parameter '{path}'",
        Side.Input => $"property '{path}'",
        _ => $"output property '{path}'",
    };

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Preview(bool present, JsonNode? node)
    {
        if (!present)
        {
            return "(unset)";
        }

        var json = JsonSchemaReader.ToCompactJson(node);
        return json.Length <= 60 ? json : json[..57] + "...";
    }

    private enum Side
    {
        Input,
        Output,
    }

    private sealed class Context(string tool, List<ToolSurfaceChange> changes)
    {
        public JsonNode? OldRoot { get; set; }

        public JsonNode? CurRoot { get; set; }

        public bool SkipDefinitions { get; set; }

        public int RefExpansions { get; set; }

        /// <summary>The (baseline, current) ref pairs being compared on the current path.</summary>
        public HashSet<(string? Old, string? Cur)> Expanding { get; } = [];

        public void Add(Side side, string path, ToolSurfaceChangeKind kind, ChangeSeverity severity, string message, string? before = null, string? after = null)
        {
            var prefix = side == Side.Input ? "input" : "output";
            var fullPath = path.Length == 0 ? prefix : path.StartsWith('[') ? prefix + path : prefix + "." + path;
            changes.Add(new ToolSurfaceChange(tool, fullPath, kind, severity, message) { Before = before, After = after });
        }
    }
}
