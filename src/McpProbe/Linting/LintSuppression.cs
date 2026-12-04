using McpProbe.Internal;

namespace McpProbe.Linting;

/// <summary>
/// Hides lint findings a team has decided to accept. A finding is hidden when every field that is set matches it;
/// an omitted field matches anything. Hidden findings do not count toward <see cref="LintReport.Failed"/>.
/// </summary>
/// <param name="RuleId">The rule id, for example <c>MCPP005</c>. Compared case-insensitively. Null matches every rule.</param>
/// <param name="ToolPattern">A tool name pattern: <c>*</c> matches any run of characters (including none), <c>?</c> matches one character. Case-sensitive. Null matches every tool.</param>
/// <param name="ParameterPattern">A pattern for <see cref="LintFinding.ParameterName"/>, with the same wildcards. Null matches every parameter, and findings that have none.</param>
/// <param name="Reason">Why the finding is accepted. Never evaluated; it documents the entry.</param>
public sealed record LintSuppression(string? RuleId = null, string? ToolPattern = null, string? ParameterPattern = null, string? Reason = null)
{
    /// <summary>Gets the item kind this entry applies to. Null matches any kind.</summary>
    public LintTargetKind? Kind { get; init; }

    internal bool Matches(LintFinding finding) =>
        (RuleId is null || string.Equals(RuleId, finding.RuleId, StringComparison.OrdinalIgnoreCase)) &&
        (ToolPattern is null || GlobMatches(ToolPattern, finding.ToolName)) &&
        (ParameterPattern is null || (finding.ParameterName is not null && GlobMatches(ParameterPattern, finding.ParameterName))) &&
        (Kind is null || Kind == finding.Kind);

    /// <summary>Whether the entry could have matched in a run with these options. A rule that did not run can't have findings, so its entries aren't "unused".</summary>
    internal bool CouldMatch(LintOptions options)
    {
        if (RuleId is not null && LintRules.All.FirstOrDefault(r => string.Equals(r.Id, RuleId, StringComparison.OrdinalIgnoreCase)) is { } rule)
        {
            if (options.SeverityOf(rule) == LintSeverity.None || (LintRules.IsPortabilityRule(rule.Id) && !options.IsPortabilityRuleEnabled(rule)))
            {
                return false;
            }
        }

        // Nested paths (address.zip, stops[].city) only exist with CheckNestedParameters; schema paths (inputSchema...) don't depend on it.
        return options.CheckNestedParameters || ParameterPattern is null || !ParameterPattern.AsSpan().ContainsAny('.', '[') ||
            ParameterPattern.StartsWith("inputSchema", StringComparison.Ordinal) || ParameterPattern.StartsWith("outputSchema", StringComparison.Ordinal);
    }

    internal string Describe()
    {
        var parts = new List<string>(3);
        if (RuleId is not null)
        {
            parts.Add($"rule {Printable.Text(RuleId, 20)}");
        }

        if (ToolPattern is not null)
        {
            parts.Add($"tool {Printable.Text(ToolPattern, 100)}");
        }

        if (ParameterPattern is not null)
        {
            parts.Add($"parameter {Printable.Text(ParameterPattern, 100)}");
        }

        if (Kind is { } kind)
        {
            parts.Add($"kind {LintFinding.KindLabel(kind)}");
        }

        return string.Join(", ", parts);
    }

    /// <summary>Whether the entry is about a prompt, resource or resource template that this run did not list, so it can't be called unused.</summary>
    internal bool TargetsUnlistedKind(LintListedKinds listed) =>
        Kind is { } kind && kind != LintTargetKind.Tool && !listed.Includes(kind);

    /// <summary>Splits the findings into the ones to report and the ones a suppression hides, and lists the entries that hid nothing.</summary>
    internal static (List<LintFinding> Active, List<LintFinding> Hidden, List<LintSuppression> Unused) Apply(
        List<LintFinding> findings, IList<LintSuppression> suppressions, LintOptions options, LintListedKinds listed = LintListedKinds.All)
    {
        if (suppressions.Count == 0)
        {
            return (findings, [], []);
        }

        var used = new bool[suppressions.Count];
        var active = new List<LintFinding>();
        var hidden = new List<LintFinding>();
        foreach (var finding in findings)
        {
            var matched = false;
            for (var i = 0; i < suppressions.Count; i++)
            {
                if (suppressions[i].Matches(finding))
                {
                    used[i] = matched = true;
                }
            }

            (matched ? hidden : active).Add(finding);
        }

        var unused = suppressions.Where((s, i) => !used[i] && s.CouldMatch(options) && !s.TargetsUnlistedKind(listed)).Distinct().ToList();
        return (active, hidden, unused);
    }

    /// <summary>Matches <paramref name="value"/> against a pattern with <c>*</c> and <c>?</c>. Iterative, so a long input can't backtrack exponentially.</summary>
    internal static bool GlobMatches(string pattern, string value)
    {
        int p = 0, v = 0, star = -1, resume = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                resume = v;
            }
            else if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == value[v]))
            {
                p++;
                v++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                v = ++resume;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }
}
