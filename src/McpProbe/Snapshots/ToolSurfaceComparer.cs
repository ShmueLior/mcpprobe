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
/// widened input types and looser input constraints. <c>allOf</c> is flattened into its parent when the branches merge
/// without conflict, so a change it wraps is classified like an inline one, and a branch added or removed is a tighter
/// or looser constraint. <c>anyOf</c>/<c>oneOf</c> alternatives are matched between baseline and current, so a widened
/// union (for example adding a nullable alternative) is non-breaking for inputs and a narrowed one is breaking. A merge
/// conflict, an ambiguous match, or another JSON Schema keyword this doesn't otherwise handle is reported as
/// <see cref="ToolSurfaceChangeKind.KeywordChanged"/> without being classified.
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

    // allOf/anyOf/oneOf past this many branches are reported as an unclassified keyword rather than merged or matched.
    private const int MaxCombinatorBranches = 64;

    // Nested combinators (allOf inside anyOf inside allOf, and so on) past this depth are left unclassified.
    private const int MaxCombinatorDepth = 32;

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

        // A null baseline (a legacy tool-only snapshot) means "not captured at the time," not "declares none," so
        // prompts/resource templates are skipped only then: once there is a baseline to compare, a current side
        // that dropped the capability is a real, reportable removal, not treated as "not captured" either.
        if (baseline.Prompts is { } oldPrompts)
        {
            ComparePrompts(oldPrompts, current.Prompts ?? [], changes);
        }

        if (baseline.ResourceTemplates is { } oldTemplates)
        {
            CompareResourceLike(oldTemplates, current.ResourceTemplates ?? [], t => t.UriTemplate, t => (t.Name, t.Title, t.Description, t.MimeType),
                ToolSurfaceChangeKind.ResourceTemplateAdded, ToolSurfaceChangeKind.ResourceTemplateRemoved, ToolSurfaceChangeKind.ResourceTemplateChanged,
                "Resource template", changes);
        }

        // Resources stay gated on both sides: unlike prompts/resource templates, this section is opt-in
        // (SnapshotOptions.IncludeResources), so a null here just as often means "opted out this run" as
        // "capability absent," and flipping the opt-in off must not look like every resource was removed.
        if (baseline.Resources is { } oldResources && current.Resources is { } curResources)
        {
            CompareResourceLike(oldResources, curResources, r => r.Uri, r => (r.Name, r.Title, r.Description, r.MimeType),
                ToolSurfaceChangeKind.ResourceAdded, ToolSurfaceChangeKind.ResourceRemoved, ToolSurfaceChangeKind.ResourceChanged,
                "Resource", changes);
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

    private static void ComparePrompts(IReadOnlyList<PromptContract> baseline, IReadOnlyList<PromptContract> current, List<ToolSurfaceChange> changes)
    {
        var oldPrompts = baseline.ToDictionary(p => p.Name, StringComparer.Ordinal);
        var newPrompts = current.ToDictionary(p => p.Name, StringComparer.Ordinal);

        foreach (var old in baseline)
        {
            if (!newPrompts.TryGetValue(old.Name, out var cur))
            {
                changes.Add(new(old.Name, null, ToolSurfaceChangeKind.PromptRemoved, ChangeSeverity.Breaking, "Prompt was removed."));
                continue;
            }

            ComparePrompt(old, cur, changes);
        }

        foreach (var cur in current)
        {
            if (!oldPrompts.ContainsKey(cur.Name))
            {
                changes.Add(new(cur.Name, null, ToolSurfaceChangeKind.PromptAdded, ChangeSeverity.NonBreaking, "Prompt was added."));
            }
        }
    }

    private static void ComparePrompt(PromptContract old, PromptContract cur, List<ToolSurfaceChange> changes)
    {
        var name = old.Name;
        if (!string.Equals(old.Title, cur.Title, StringComparison.Ordinal))
        {
            changes.Add(TextChange(name, path: null, ToolSurfaceChangeKind.PromptTitleChanged, "Title", old.Title, cur.Title));
        }

        if (!string.Equals(old.Description, cur.Description, StringComparison.Ordinal))
        {
            changes.Add(TextChange(name, path: null, ToolSurfaceChangeKind.PromptDescriptionChanged, "Description", old.Description, cur.Description));
        }

        var oldArguments = old.Arguments ?? [];
        var curArguments = cur.Arguments ?? [];
        var oldArgsByName = oldArguments.ToDictionary(a => a.Name, StringComparer.Ordinal);
        var curArgsByName = curArguments.ToDictionary(a => a.Name, StringComparer.Ordinal);

        foreach (var oldArg in oldArguments)
        {
            if (!curArgsByName.TryGetValue(oldArg.Name, out var curArg))
            {
                changes.Add(new(name, oldArg.Name, ToolSurfaceChangeKind.PromptArgumentRemoved, ChangeSeverity.Breaking,
                    $"Argument '{oldArg.Name}' was removed."));
                continue;
            }

            if (!oldArg.Required && curArg.Required)
            {
                changes.Add(new(name, oldArg.Name, ToolSurfaceChangeKind.PromptArgumentBecameRequired, ChangeSeverity.Breaking,
                    $"Argument '{oldArg.Name}' became required."));
            }
            else if (oldArg.Required && !curArg.Required)
            {
                changes.Add(new(name, oldArg.Name, ToolSurfaceChangeKind.PromptArgumentBecameOptional, ChangeSeverity.NonBreaking,
                    $"Argument '{oldArg.Name}' became optional."));
            }

            if (!string.Equals(oldArg.Description, curArg.Description, StringComparison.Ordinal))
            {
                changes.Add(TextChange(name, oldArg.Name, ToolSurfaceChangeKind.PromptArgumentDescriptionChanged,
                    $"Description of argument '{oldArg.Name}'", oldArg.Description, curArg.Description));
            }
        }

        foreach (var curArg in curArguments)
        {
            if (!oldArgsByName.ContainsKey(curArg.Name))
            {
                var severity = curArg.Required ? ChangeSeverity.Breaking : ChangeSeverity.NonBreaking;
                changes.Add(new(name, curArg.Name, ToolSurfaceChangeKind.PromptArgumentAdded, severity,
                    $"Argument '{curArg.Name}' was added ({(curArg.Required ? "required" : "optional")})."));
            }
        }
    }

    private static void CompareResourceLike<T>(
        IReadOnlyList<T> baseline,
        IReadOnlyList<T> current,
        Func<T, string> identity,
        Func<T, (string? Name, string? Title, string? Description, string? MimeType)> fields,
        ToolSurfaceChangeKind addedKind,
        ToolSurfaceChangeKind removedKind,
        ToolSurfaceChangeKind changedKind,
        string noun,
        List<ToolSurfaceChange> changes)
    {
        var oldByIdentity = baseline.ToDictionary(identity, StringComparer.Ordinal);
        var newByIdentity = current.ToDictionary(identity, StringComparer.Ordinal);

        foreach (var old in baseline)
        {
            var id = identity(old);
            if (!newByIdentity.TryGetValue(id, out var cur))
            {
                changes.Add(new(id, null, removedKind, ChangeSeverity.Breaking, $"{noun} was removed."));
                continue;
            }

            var (oldName, oldTitle, oldDescription, oldMimeType) = fields(old);
            var (curName, curTitle, curDescription, curMimeType) = fields(cur);
            var changed = new List<string>();
            if (!string.Equals(oldName, curName, StringComparison.Ordinal))
            {
                changed.Add($"name changed from {QuoteChangedText(oldName)} to {QuoteChangedText(curName)}");
            }

            if (!string.Equals(oldTitle, curTitle, StringComparison.Ordinal))
            {
                changed.Add($"title changed from {QuoteChangedText(oldTitle)} to {QuoteChangedText(curTitle)}");
            }

            if (!string.Equals(oldDescription, curDescription, StringComparison.Ordinal))
            {
                changed.Add($"description changed from {QuoteChangedText(oldDescription)} to {QuoteChangedText(curDescription)}");
            }

            if (!string.Equals(oldMimeType, curMimeType, StringComparison.Ordinal))
            {
                // What a client reads: an added mimeType is a new promise nothing depended on before, so it's
                // non-breaking; a removed or changed one can break a client that already relied on the old value.
                var severity = oldMimeType is null && curMimeType is not null ? ChangeSeverity.NonBreaking : ChangeSeverity.Breaking;
                changes.Add(new(id, null, changedKind, severity,
                    $"{noun} 'mimeType' changed from {QuoteChangedText(oldMimeType)} to {QuoteChangedText(curMimeType)}."));
            }

            if (changed.Count > 0)
            {
                changes.Add(new(id, null, changedKind, ChangeSeverity.NonBreaking, $"{noun} {string.Join(", ", changed)}."));
            }
        }

        foreach (var cur in current)
        {
            var id = identity(cur);
            if (!oldByIdentity.ContainsKey(id))
            {
                changes.Add(new(id, null, addedKind, ChangeSeverity.NonBreaking, $"{noun} was added."));
            }
        }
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
        // Refs resolved while flattening allOf or collapsing a single-branch anyOf/oneOf must stay claimed in
        // context.Expanding for as long as the resulting (possibly self-referencing) schema is being compared,
        // not just for the merge step itself, or a self/mutually-recursive combinator would unfold forever.
        var guardedRefs = new List<(string? Old, string? Cur)>();
        try
        {
            ApplyCombinators(context, side, path, ref old, ref cur, guardedRefs);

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
        finally
        {
            foreach (var pair in guardedRefs)
            {
                context.Expanding.Remove(pair);
            }
        }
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

    // --- allOf / anyOf / oneOf -------------------------------------------------------------------------------

    private readonly record struct MergeResult(JsonObject? Merged, bool Conflict);

    private readonly record struct BranchView(JsonNode? Raw, JsonNode? Resolved, string? RefTarget);

    /// <summary>Flattens <c>allOf</c> into the parent when possible, and matches <c>anyOf</c>/<c>oneOf</c> alternatives, before the regular keyword pipeline runs.</summary>
    private static void ApplyCombinators(Context context, Side side, string path, ref JsonNode? old, ref JsonNode? cur, List<(string? Old, string? Cur)> guardedRefs)
    {
        if (context.CombinatorDepth >= MaxCombinatorDepth)
        {
            return;
        }

        var oldAllOf = JsonSchemaReader.Get(old, "allOf") as JsonArray;
        var curAllOf = JsonSchemaReader.Get(cur, "allOf") as JsonArray;
        var oldAnyOf = JsonSchemaReader.Get(old, "anyOf") as JsonArray;
        var curAnyOf = JsonSchemaReader.Get(cur, "anyOf") as JsonArray;
        var oldOneOf = JsonSchemaReader.Get(old, "oneOf") as JsonArray;
        var curOneOf = JsonSchemaReader.Get(cur, "oneOf") as JsonArray;
        if (oldAllOf is null && curAllOf is null && oldAnyOf is null && curAnyOf is null && oldOneOf is null && curOneOf is null)
        {
            return;
        }

        context.CombinatorDepth++;
        try
        {
            if (oldAllOf is not null || curAllOf is not null)
            {
                HandleAllOf(context, side, path, ref old, ref cur, oldAllOf, curAllOf, guardedRefs);
                oldAnyOf = JsonSchemaReader.Get(old, "anyOf") as JsonArray;
                curAnyOf = JsonSchemaReader.Get(cur, "anyOf") as JsonArray;
                oldOneOf = JsonSchemaReader.Get(old, "oneOf") as JsonArray;
                curOneOf = JsonSchemaReader.Get(cur, "oneOf") as JsonArray;
            }

            var oldBothUnion = oldAnyOf is not null && oldOneOf is not null;
            var curBothUnion = curAnyOf is not null && curOneOf is not null;
            if (!oldBothUnion && !curBothUnion && (oldAnyOf is not null || curAnyOf is not null || oldOneOf is not null || curOneOf is not null))
            {
                HandleUnion(context, side, path, ref old, ref cur, oldAnyOf, curAnyOf, oldOneOf, curOneOf, guardedRefs);
            }
        }
        finally
        {
            context.CombinatorDepth--;
        }
    }

    private static void HandleAllOf(
        Context context, Side side, string path, ref JsonNode? old, ref JsonNode? cur, JsonArray? oldAllOf, JsonArray? curAllOf, List<(string? Old, string? Cur)> guardedRefs)
    {
        if ((oldAllOf?.Count ?? 0) > MaxCombinatorBranches || (curAllOf?.Count ?? 0) > MaxCombinatorBranches)
        {
            return;
        }

        var oldMerge = MergeAllOf(context, context.OldRoot, old, oldAllOf, isOldSide: true, guardedRefs);
        var curMerge = MergeAllOf(context, context.CurRoot, cur, curAllOf, isOldSide: false, guardedRefs);

        if (oldMerge.Conflict || curMerge.Conflict)
        {
            var oldBranches = oldAllOf?.ToList() ?? [];
            var curBranches = curAllOf?.ToList() ?? [];
            if (oldAllOf is not null && curAllOf is not null && oldBranches.Count == curBranches.Count)
            {
                for (var i = 0; i < oldBranches.Count; i++)
                {
                    CompareSchema(context, side, path + $"[allOf:{i}]", oldBranches[i], curBranches[i]);
                }
            }
            else
            {
                ReportUnclassified(context, side, path, "allOf", oldAllOf, curAllOf, oldAllOf is not null, curAllOf is not null);
            }

            old = RemoveKey(old, "allOf");
            cur = RemoveKey(cur, "allOf");
            return;
        }

        old = oldMerge.Merged;
        cur = curMerge.Merged;
    }

    private static MergeResult MergeAllOf(Context context, JsonNode? root, JsonNode? schema, JsonArray? allOf, bool isOldSide, List<(string? Old, string? Cur)> guardedRefs)
    {
        var baseObj = schema is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject();
        baseObj.Remove("allOf");

        if (allOf is null || allOf.Count == 0)
        {
            return new MergeResult(baseObj, false);
        }

        var parentKeys = new HashSet<string>(baseObj.Select(p => p.Key), StringComparer.Ordinal);
        var touched = new HashSet<string>(StringComparer.Ordinal);

        // Refs resolved here are only kept claimed in context.Expanding if the whole merge succeeds (below); a
        // failed attempt releases them immediately, since the caller falls back to CompareSchema's own ref handling.
        var localGuard = new List<(string? Old, string? Cur)>();

        foreach (var branch in allOf)
        {
            var resolvedBranch = ResolveAllOfBranch(context, root, branch, isOldSide, localGuard);
            if (resolvedBranch is null)
            {
                ReleaseGuardedRefs(context, localGuard);
                return new MergeResult(null, true);
            }

            foreach (var (key, value) in resolvedBranch)
            {
                if (!MergeAllOfKeyword(baseObj, key, value, parentKeys, touched))
                {
                    ReleaseGuardedRefs(context, localGuard);
                    return new MergeResult(null, true);
                }
            }
        }

        guardedRefs.AddRange(localGuard);
        return new MergeResult(baseObj, false);
    }

    private static void ReleaseGuardedRefs(Context context, List<(string? Old, string? Cur)> pairs)
    {
        foreach (var pair in pairs)
        {
            context.Expanding.Remove(pair);
        }
    }

    // A ref resolved outside the normal paired (oldRef, curRef) flow (merging allOf, or collapsing a single-branch
    // anyOf/oneOf) is guarded by a one-sided pair instead: (reference, null) while resolving the baseline side,
    // (null, reference) while resolving the current side. Keeping the two sides in separate slots means old and
    // cur independently resolving the very same ref string don't collide with each other as if it were a cycle.
    private static JsonObject? ResolveAllOfBranch(Context context, JsonNode? root, JsonNode? branch, bool isOldSide, List<(string? Old, string? Cur)> localGuard)
    {
        if (JsonSchemaReader.TryResolveRef(branch, root, out var resolved, out var reference))
        {
            var pair = isOldSide ? (reference, (string?)null) : ((string?)null, reference);
            if (context.RefExpansions >= MaxRefExpansions || !context.Expanding.Add(pair))
            {
                return null;
            }

            context.RefExpansions++;
            localGuard.Add(pair);
            return resolved as JsonObject;
        }

        return branch as JsonObject;
    }

    private static bool MergeAllOfKeyword(JsonObject result, string key, JsonNode? branchValue, HashSet<string> parentKeys, HashSet<string> touched)
    {
        switch (key)
        {
            case "type":
                if (!result.TryGetPropertyValue("type", out var existingType) || existingType is null)
                {
                    result["type"] = branchValue?.DeepClone();
                }
                else
                {
                    var a = TypesFromNode(existingType);
                    var b = TypesFromNode(branchValue);
                    if (a is null)
                    {
                        result["type"] = branchValue?.DeepClone();
                    }
                    else if (b is not null)
                    {
                        var intersection = new SortedSet<string>(a.Where(b.Contains), StringComparer.Ordinal);
                        if (intersection.Count == 0)
                        {
                            return false;
                        }

                        result["type"] = intersection.Count == 1 ? intersection.First() : new JsonArray(intersection.Select(t => (JsonNode)t).ToArray());
                    }
                }

                touched.Add("type");
                return true;

            case "required":
                var existingRequired = result.TryGetPropertyValue("required", out var er) ? er as JsonArray : null;
                result["required"] = UnionRequired(existingRequired, branchValue as JsonArray);
                touched.Add("required");
                return true;

            case "properties":
                if (branchValue is JsonObject branchProps)
                {
                    var existingProps = result.TryGetPropertyValue("properties", out var ep) && ep is JsonObject epo ? epo : new JsonObject();
                    foreach (var (name, propSchema) in branchProps)
                    {
                        if (existingProps.TryGetPropertyValue(name, out var existingPropSchema))
                        {
                            if (!JsonNode.DeepEquals(existingPropSchema, propSchema))
                            {
                                return false;
                            }
                        }
                        else
                        {
                            existingProps[name] = propSchema?.DeepClone();
                        }
                    }

                    result["properties"] = existingProps;
                }

                touched.Add("properties");
                return true;

            case "description":
            case "title":
            case "default":
            case "examples":
                if (!parentKeys.Contains(key) && !touched.Contains(key))
                {
                    result[key] = branchValue?.DeepClone();
                    touched.Add(key);
                }

                return true;

            default:
                if (!result.TryGetPropertyValue(key, out var existing))
                {
                    result[key] = branchValue?.DeepClone();
                    touched.Add(key);
                    return true;
                }

                return JsonNode.DeepEquals(existing, branchValue);
        }
    }

    private static void HandleUnion(
        Context context, Side side, string path, ref JsonNode? old, ref JsonNode? cur,
        JsonArray? oldAnyOf, JsonArray? curAnyOf, JsonArray? oldOneOf, JsonArray? curOneOf, List<(string? Old, string? Cur)> guardedRefs)
    {
        var oldKeyword = oldAnyOf is not null ? "anyOf" : oldOneOf is not null ? "oneOf" : null;
        var curKeyword = curAnyOf is not null ? "anyOf" : curOneOf is not null ? "oneOf" : null;
        var oldRaw = oldAnyOf ?? oldOneOf;
        var curRaw = curAnyOf ?? curOneOf;

        if ((oldRaw?.Count ?? 0) > MaxCombinatorBranches || (curRaw?.Count ?? 0) > MaxCombinatorBranches)
        {
            return;
        }

        if (oldKeyword is not null && curKeyword is not null && oldKeyword != curKeyword)
        {
            HandleUnionKeywordTransition(context, side, path, oldKeyword, curKeyword, oldRaw!, curRaw!);
            old = RemoveKey(old, oldKeyword);
            cur = RemoveKey(cur, curKeyword);
            return;
        }

        var keyword = curKeyword ?? oldKeyword!;
        var sharedSiblingKeys = SharedSiblingKeys(old, cur, oldKeyword, curKeyword);
        var (oldBranches, oldPushed) = BuildUnionBranches(old, oldKeyword, sharedSiblingKeys);
        var (curBranches, curPushed) = BuildUnionBranches(cur, curKeyword, sharedSiblingKeys);

        if (oldBranches.Count == 1 && curBranches.Count == 1)
        {
            // Recompute directly from the original schema/keyword rather than from the sibling-split branch lists
            // above: those intentionally hold back siblings shared by both sides (to compare once at the parent),
            // but here there's no later parent-level comparison to defer to, so they must be merged back in now.
            old = EffectiveSingleBranch(context, context.OldRoot, old, oldKeyword, isOldSide: true, guardedRefs);
            cur = EffectiveSingleBranch(context, context.CurRoot, cur, curKeyword, isOldSide: false, guardedRefs);
            return;
        }

        if (!TryMatchBranches(context.OldRoot, context.CurRoot, oldBranches, curBranches, out var matches, out var removedOld, out var addedCur))
        {
            ReportUnclassified(context, side, path, keyword, oldRaw, curRaw, oldKeyword is not null, curKeyword is not null);
            old = StripUnion(old, oldKeyword, oldPushed);
            cur = StripUnion(cur, curKeyword, curPushed);
            return;
        }

        if (keyword == "oneOf" && addedCur.Count > 0)
        {
            foreach (var ci in addedCur)
            {
                var newBranch = ResolveForInline(context.CurRoot, curBranches[ci]);
                var disjointFromAll = oldBranches.All(b => AreDisjoint(ResolveForInline(context.OldRoot, b), newBranch));
                if (!disjointFromAll)
                {
                    ReportUnclassified(context, side, path, keyword, oldRaw, curRaw, oldKeyword is not null, curKeyword is not null);
                    old = StripUnion(old, oldKeyword, oldPushed);
                    cur = StripUnion(cur, curKeyword, curPushed);
                    return;
                }
            }
        }

        foreach (var (oi, ci) in matches)
        {
            CompareSchema(context, side, path + $"[{keyword}:{ci}]", oldBranches[oi], curBranches[ci]);
        }

        foreach (var oi in removedOld)
        {
            AddUnionBranchChange(context, side, path, keyword, oldBranches[oi], added: false);
        }

        foreach (var ci in addedCur)
        {
            AddUnionBranchChange(context, side, path, keyword, curBranches[ci], added: true);
        }

        old = StripUnion(old, oldKeyword, oldPushed);
        cur = StripUnion(cur, curKeyword, curPushed);
    }

    private static void HandleUnionKeywordTransition(Context context, Side side, string path, string oldKeyword, string curKeyword, JsonArray oldArr, JsonArray curArr)
    {
        var oldBranches = oldArr.Select(b => b).ToList();
        var curBranches = curArr.Select(b => b).ToList();

        if (TryMatchBranches(context.OldRoot, context.CurRoot, oldBranches, curBranches, out var matches, out var removedOld, out var addedCur) &&
            removedOld.Count == 0 && addedCur.Count == 0 && matches.Count == oldBranches.Count && matches.Count == curBranches.Count)
        {
            foreach (var (oi, ci) in matches)
            {
                CompareSchema(context, side, path + $"[{curKeyword}:{ci}]", oldBranches[oi], curBranches[ci]);
            }

            var orderedCur = matches.OrderBy(m => m.CurIndex).Select(m => curBranches[m.CurIndex]).ToList();
            if (!AllPairsDisjoint(orderedCur, context.CurRoot))
            {
                var tighter = curKeyword == "oneOf";
                var severity = tighter == (side == Side.Input) ? ChangeSeverity.Breaking : ChangeSeverity.NonBreaking;
                var subject = path.Length == 0 ? (side == Side.Input ? "the input schema" : "the output schema") : Describe(side, path);
                context.Add(side, path, ToolSurfaceChangeKind.ConstraintChanged, severity,
                    $"'{oldKeyword}' on {subject} changed to '{curKeyword}' ({(tighter ? "tighter" : "looser")}).");
            }

            return;
        }

        ReportUnclassified(context, side, path, oldKeyword == curKeyword ? oldKeyword : oldKeyword + "'/'" + curKeyword, oldArr, curArr, true, true);
    }

    private static HashSet<string> SharedSiblingKeys(JsonNode? old, JsonNode? cur, string? oldKeyword, string? curKeyword)
    {
        var oldKeys = old is JsonObject oo ? oo.Select(p => p.Key).Where(k => k != oldKeyword) : [];
        var curKeys = cur is JsonObject co ? co.Select(p => p.Key).Where(k => k != curKeyword) : [];
        return new HashSet<string>(oldKeys.Intersect(curKeys, StringComparer.Ordinal), StringComparer.Ordinal);
    }

    private static (List<JsonNode?> Branches, HashSet<string> Pushed) BuildUnionBranches(JsonNode? schema, string? keyword, HashSet<string> sharedSiblingKeys)
    {
        if (keyword is null)
        {
            return ([schema], []);
        }

        var raw = JsonSchemaReader.Get(schema, keyword) as JsonArray;
        var branches = raw?.Select(b => b).ToList() ?? [];
        var siblingKeys = schema is JsonObject obj
            ? obj.Select(p => p.Key).Where(k => k != keyword && !sharedSiblingKeys.Contains(k)).ToList()
            : [];

        if (siblingKeys.Count == 0)
        {
            return (branches, []);
        }

        var pushed = new List<JsonNode?>(branches.Count);
        foreach (var branch in branches)
        {
            if (branch is JsonObject branchObj)
            {
                var overlay = new JsonObject();
                foreach (var key in siblingKeys)
                {
                    overlay[key] = ((JsonObject)schema!)[key]?.DeepClone();
                }

                foreach (var (k, v) in branchObj)
                {
                    overlay[k] = v?.DeepClone();
                }

                pushed.Add(overlay);
            }
            else
            {
                pushed.Add(branch);
            }
        }

        return (pushed, new HashSet<string>(siblingKeys, StringComparer.Ordinal));
    }

    private static JsonNode? StripUnion(JsonNode? schema, string? keyword, HashSet<string> pushedKeys)
    {
        if (keyword is null)
        {
            return null;
        }

        if (schema is not JsonObject obj)
        {
            return schema;
        }

        var clone = (JsonObject)obj.DeepClone();
        clone.Remove(keyword);
        foreach (var key in pushedKeys)
        {
            clone.Remove(key);
        }

        return clone;
    }

    private static JsonNode? ResolveForInline(JsonNode? root, JsonNode? schema) =>
        JsonSchemaReader.TryResolveRef(schema, root, out var resolved, out _) ? resolved : schema;

    /// <summary>
    /// Like <see cref="ResolveForInline"/>, but for a ref that's about to be substituted directly into the schema
    /// being compared (the degenerate single-branch anyOf/oneOf case): the ref is kept claimed in
    /// <paramref name="context"/>'s <c>Expanding</c> set for as long as the caller is still comparing the result,
    /// so a self- or mutually-recursive schema can't unfold forever. Left unresolved if already claimed or over
    /// the expansion cap.
    /// </summary>
    private static JsonNode? ResolveForInlineGuarded(Context context, JsonNode? root, JsonNode? schema, bool isOldSide, List<(string? Old, string? Cur)> guardedRefs)
    {
        if (!JsonSchemaReader.TryResolveRef(schema, root, out var resolved, out var reference))
        {
            return schema;
        }

        var pair = isOldSide ? (reference, (string?)null) : ((string?)null, reference);
        if (context.RefExpansions >= MaxRefExpansions || !context.Expanding.Add(pair))
        {
            return schema;
        }

        context.RefExpansions++;
        guardedRefs.Add(pair);
        return resolved;
    }

    /// <summary>
    /// The single effective schema a side represents when its anyOf/oneOf (if any) has exactly one alternative:
    /// that one branch, with the side's own other keywords (its "parent", since <c>S ∧ A</c> applies regardless of
    /// how many alternatives <c>A</c> has) merged in, branch keywords winning. A plain side (no union) is already
    /// its own single alternative.
    /// </summary>
    private static JsonNode? EffectiveSingleBranch(Context context, JsonNode? root, JsonNode? schema, string? keyword, bool isOldSide, List<(string? Old, string? Cur)> guardedRefs)
    {
        if (keyword is null)
        {
            return schema;
        }

        var branch = (JsonSchemaReader.Get(schema, keyword) as JsonArray)?.FirstOrDefault();
        var resolvedBranch = ResolveForInlineGuarded(context, root, branch, isOldSide, guardedRefs);
        var parentRemainder = RemoveKey(schema, keyword);

        if (parentRemainder is JsonObject po && resolvedBranch is JsonObject bo)
        {
            var merged = (JsonObject)po.DeepClone();
            foreach (var (k, v) in bo)
            {
                merged[k] = v?.DeepClone();
            }

            return merged;
        }

        return resolvedBranch ?? parentRemainder;
    }

    private static bool TryMatchBranches(
        JsonNode? oldRoot, JsonNode? curRoot,
        List<JsonNode?> oldBranches, List<JsonNode?> curBranches,
        out List<(int OldIndex, int CurIndex)> matches, out List<int> removedOld, out List<int> addedCur)
    {
        var matchList = new List<(int OldIndex, int CurIndex)>();
        var oldViews = oldBranches.Select(b => ViewBranch(b, oldRoot)).ToList();
        var curViews = curBranches.Select(b => ViewBranch(b, curRoot)).ToList();
        var oldUsed = new bool[oldBranches.Count];
        var curUsed = new bool[curBranches.Count];

        MatchBy((o, c) => JsonNode.DeepEquals(JsonSchemaReader.Canonicalize(o.Resolved), JsonSchemaReader.Canonicalize(c.Resolved)));
        MatchBy((o, c) => o.RefTarget is not null && c.RefTarget is not null && string.Equals(o.RefTarget, c.RefTarget, StringComparison.Ordinal));
        MatchBy((o, c) => SameDiscriminator(o.Resolved, c.Resolved));
        MatchByUniqueType();

        var remOld = Enumerable.Range(0, oldBranches.Count).Where(i => !oldUsed[i]).ToList();
        var remCur = Enumerable.Range(0, curBranches.Count).Where(i => !curUsed[i]).ToList();
        if (remOld.Count == 1 && remCur.Count == 1)
        {
            matchList.Add((remOld[0], remCur[0]));
            oldUsed[remOld[0]] = true;
            curUsed[remCur[0]] = true;
            remOld = [];
            remCur = [];
        }

        matches = matchList;
        if (remOld.Count > 0 && remCur.Count > 0)
        {
            removedOld = [];
            addedCur = [];
            return false;
        }

        removedOld = remOld;
        addedCur = remCur;
        return true;

        void MatchBy(Func<BranchView, BranchView, bool> predicate)
        {
            for (var i = 0; i < oldBranches.Count; i++)
            {
                if (oldUsed[i])
                {
                    continue;
                }

                for (var j = 0; j < curBranches.Count; j++)
                {
                    if (curUsed[j])
                    {
                        continue;
                    }

                    if (predicate(oldViews[i], curViews[j]))
                    {
                        matchList.Add((i, j));
                        oldUsed[i] = true;
                        curUsed[j] = true;
                        break;
                    }
                }
            }
        }

        void MatchByUniqueType()
        {
            var oldCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var curCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < oldBranches.Count; i++)
            {
                if (oldUsed[i])
                {
                    continue;
                }

                var key = TypeKey(oldViews[i].Resolved);
                if (key is not null)
                {
                    oldCounts[key] = oldCounts.GetValueOrDefault(key) + 1;
                }
            }

            for (var j = 0; j < curBranches.Count; j++)
            {
                if (curUsed[j])
                {
                    continue;
                }

                var key = TypeKey(curViews[j].Resolved);
                if (key is not null)
                {
                    curCounts[key] = curCounts.GetValueOrDefault(key) + 1;
                }
            }

            for (var i = 0; i < oldBranches.Count; i++)
            {
                if (oldUsed[i])
                {
                    continue;
                }

                var key = TypeKey(oldViews[i].Resolved);
                if (key is null || oldCounts[key] != 1 || !curCounts.TryGetValue(key, out var cc) || cc != 1)
                {
                    continue;
                }

                for (var j = 0; j < curBranches.Count; j++)
                {
                    if (curUsed[j])
                    {
                        continue;
                    }

                    if (TypeKey(curViews[j].Resolved) == key)
                    {
                        matchList.Add((i, j));
                        oldUsed[i] = true;
                        curUsed[j] = true;
                        break;
                    }
                }
            }
        }
    }

    private static BranchView ViewBranch(JsonNode? branch, JsonNode? root) =>
        JsonSchemaReader.TryResolveRef(branch, root, out var resolved, out var reference)
            ? new BranchView(branch, resolved, reference)
            : new BranchView(branch, branch, null);

    private static string? TypeKey(JsonNode? schema)
    {
        var types = JsonSchemaReader.GetTypes(schema as JsonObject);
        return types is null ? null : string.Join(",", types);
    }

    private static bool SameDiscriminator(JsonNode? a, JsonNode? b)
    {
        if (a is not JsonObject ao || b is not JsonObject bo)
        {
            return false;
        }

        if (!ao.TryGetPropertyValue("properties", out var pa) || pa is not JsonObject pao ||
            !bo.TryGetPropertyValue("properties", out var pb) || pb is not JsonObject pbo)
        {
            return false;
        }

        foreach (var (name, schemaA) in pao)
        {
            if (!pbo.TryGetPropertyValue(name, out var schemaB))
            {
                continue;
            }

            var va = DiscriminatorValue(schemaA);
            var vb = DiscriminatorValue(schemaB);
            if (va is not null && vb is not null && va == vb)
            {
                return true;
            }
        }

        return false;
    }

    private static bool AreDisjoint(JsonNode? a, JsonNode? b)
    {
        var typesA = JsonSchemaReader.GetTypes(a as JsonObject);
        var typesB = JsonSchemaReader.GetTypes(b as JsonObject);
        if (typesA is not null && typesB is not null && !typesA.Overlaps(typesB))
        {
            return true;
        }

        if (a is JsonObject ao && b is JsonObject bo &&
            ao.TryGetPropertyValue("properties", out var pa) && pa is JsonObject pao &&
            bo.TryGetPropertyValue("properties", out var pb) && pb is JsonObject pbo)
        {
            foreach (var (name, schemaA) in pao)
            {
                if (pbo.TryGetPropertyValue(name, out var schemaB))
                {
                    var va = DiscriminatorValue(schemaA);
                    var vb = DiscriminatorValue(schemaB);
                    if (va is not null && vb is not null && va != vb)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool AllPairsDisjoint(List<JsonNode?> branches, JsonNode? root)
    {
        var resolved = branches.Select(b => ResolveForInline(root, b)).ToList();
        for (var i = 0; i < resolved.Count; i++)
        {
            for (var j = i + 1; j < resolved.Count; j++)
            {
                if (!AreDisjoint(resolved[i], resolved[j]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static string? DiscriminatorValue(JsonNode? schema)
    {
        if (schema is JsonObject o)
        {
            if (o.TryGetPropertyValue("const", out var c))
            {
                return JsonSchemaReader.ToCompactJson(c);
            }

            if (o.TryGetPropertyValue("enum", out var e) && e is JsonArray { Count: 1 } ea)
            {
                return JsonSchemaReader.ToCompactJson(ea[0]);
            }
        }

        return null;
    }

    private static void AddUnionBranchChange(Context context, Side side, string path, string keyword, JsonNode? branch, bool added)
    {
        var tighter = !added;
        var severity = tighter == (side == Side.Input) ? ChangeSeverity.Breaking : ChangeSeverity.NonBreaking;
        var subject = path.Length == 0 ? (side == Side.Input ? "the input schema" : "the output schema") : Describe(side, path);
        var verb = added ? "gained" : "lost";
        var direction = added ? "looser" : "tighter";
        var json = JsonSchemaReader.ToCompactJson(branch);
        var shown = json.Length <= 60 ? json : json[..57] + "...";
        context.Add(side, path, ToolSurfaceChangeKind.ConstraintChanged, severity,
            $"'{keyword}' on {subject} {verb} a branch {shown} ({direction}).");
    }

    private static void ReportUnclassified(Context context, Side side, string path, string keyword, JsonNode? before, JsonNode? after, bool hadBefore, bool hasAfter)
    {
        var subject = path.Length == 0 ? (side == Side.Input ? "the input schema" : "the output schema") : Describe(side, path);
        context.Add(side, path, ToolSurfaceChangeKind.KeywordChanged, ChangeSeverity.NonBreaking,
            $"Keyword '{keyword}' on {subject} changed from {Preview(hadBefore, before)} to {Preview(hasAfter, after)} (not classified, review by hand).");
    }

    private static JsonNode? RemoveKey(JsonNode? node, string key)
    {
        if (node is not JsonObject obj)
        {
            return node;
        }

        var clone = (JsonObject)obj.DeepClone();
        clone.Remove(key);
        return clone;
    }

    private static SortedSet<string>? TypesFromNode(JsonNode? typeNode)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        switch (typeNode)
        {
            case JsonValue v when v.TryGetValue(out string? s):
                result.Add(s);
                break;
            case JsonArray arr:
                foreach (var item in arr)
                {
                    if (item is JsonValue iv && iv.TryGetValue(out string? s2))
                    {
                        result.Add(s2);
                    }
                }

                break;
        }

        return result.Count == 0 ? null : result;
    }

    private static JsonArray UnionRequired(JsonArray? a, JsonArray? b)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<string>();
        Add(a);
        Add(b);
        return new JsonArray(names.Select(n => (JsonNode)n).ToArray());

        void Add(JsonArray? arr)
        {
            if (arr is null)
            {
                return;
            }

            foreach (var item in arr)
            {
                if (item is JsonValue v && v.TryGetValue(out string? s) && seen.Add(s))
                {
                    names.Add(s);
                }
            }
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

        /// <summary>How many combinators (<c>allOf</c>/<c>anyOf</c>/<c>oneOf</c>) deep the comparison currently is.</summary>
        public int CombinatorDepth { get; set; }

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
