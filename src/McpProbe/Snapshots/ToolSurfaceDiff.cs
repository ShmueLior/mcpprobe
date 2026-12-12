using System.Globalization;
using System.Text;
using McpProbe.Internal;

namespace McpProbe.Snapshots;

/// <summary>The result of comparing two tool surfaces.</summary>
public sealed class ToolSurfaceDiff
{
    internal ToolSurfaceDiff(IReadOnlyList<ToolSurfaceChange> changes) => Changes = changes;

    /// <summary>Gets every change, breaking first, then by tool name and path.</summary>
    public IReadOnlyList<ToolSurfaceChange> Changes { get; }

    /// <summary>Gets whether anything changed.</summary>
    public bool HasChanges => Changes.Count > 0;

    /// <summary>Gets whether any change can break clients.</summary>
    public bool HasBreakingChanges => Changes.Any(c => c.IsBreaking);

    /// <summary>Gets the breaking changes.</summary>
    public IEnumerable<ToolSurfaceChange> BreakingChanges => Changes.Where(c => c.IsBreaking);

    /// <summary>Gets the non-breaking changes.</summary>
    public IEnumerable<ToolSurfaceChange> NonBreakingChanges => Changes.Where(c => !c.IsBreaking);

    /// <summary>
    /// Gets the suggested semver bump for the server: major when there is any breaking change or an unclassified schema
    /// keyword changed (<see cref="ToolSurfaceChangeKind.KeywordChanged"/>, since McpProbe can't tell whether it's breaking,
    /// for example a changed <c>anyOf</c>, <c>allOf</c> or <c>oneOf</c>), minor when a tool, prompt, resource template,
    /// resource, optional property or optional prompt argument was added (and nothing breaking or unclassified changed),
    /// patch for other non-breaking changes, none when unchanged.
    /// </summary>
    public SuggestedVersionBump SuggestedVersionBump
    {
        get
        {
            if (!HasChanges)
            {
                return SuggestedVersionBump.None;
            }

            if (HasBreakingChanges || Changes.Any(c => c.Kind == ToolSurfaceChangeKind.KeywordChanged))
            {
                return SuggestedVersionBump.Major;
            }

            return Changes.Any(c => c.Kind is ToolSurfaceChangeKind.ToolAdded or ToolSurfaceChangeKind.PropertyAdded or
                ToolSurfaceChangeKind.PromptAdded or ToolSurfaceChangeKind.PromptArgumentAdded or
                ToolSurfaceChangeKind.ResourceTemplateAdded or ToolSurfaceChangeKind.ResourceAdded)
                ? SuggestedVersionBump.Minor
                : SuggestedVersionBump.Patch;
        }
    }

    /// <summary>Formats the changes as a short plain-text report.</summary>
    /// <returns>The report, or a one-line "no changes" message.</returns>
    public string ToReport()
    {
        if (!HasChanges)
        {
            return "Tool surface unchanged. Suggested version bump: none.";
        }

        var breaking = BreakingChanges.ToList();
        var nonBreaking = NonBreakingChanges.ToList();
        var sb = new StringBuilder();
        sb.Append(Summary(breaking.Count, nonBreaking.Count)).Append('\n');
        sb.Append("Suggested version bump: ").Append(BumpLabel(SuggestedVersionBump)).Append('.').Append('\n');

        if (breaking.Count > 0)
        {
            sb.Append('\n').Append("Breaking:").Append('\n');
            foreach (var change in breaking)
            {
                sb.Append("  - ").Append(change).Append('\n');
            }
        }

        if (nonBreaking.Count > 0)
        {
            sb.Append('\n').Append("Non-breaking:").Append('\n');
            foreach (var change in nonBreaking)
            {
                sb.Append("  ~ ").Append(change).Append('\n');
            }
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// Formats the changes as a complete, self-contained HTML document: inline CSS, no scripts and no external assets.
    /// Server-supplied text is already sanitized and HTML-encoded, so the result is safe to write to a file.
    /// </summary>
    /// <returns>The HTML document.</returns>
    public string ToHtml()
    {
        var ordered = Changes.OrderByDescending(c => c.Severity).ThenBy(c => c.Kind).ToList();

        var counts = Changes.Count == 0
            ? []
            : (IReadOnlyList<HtmlCounts>)
            [
                new HtmlCounts("By impact",
                [
                    ("breaking", BreakingChanges.Count()),
                    ("non-breaking", NonBreakingChanges.Count()),
                ]),
                new HtmlCounts("By kind",
                    Changes.GroupBy(c => c.Kind)
                        .OrderBy(g => g.Key)
                        .Select(g => (ToolSurfaceChange.KindLabel(g.Key), g.Count()))
                        .ToList()),
            ];

        var groups = ordered.Count == 0
            ? []
            : ordered.GroupBy(c => (c.Severity, c.Kind))
                .Select(group => new HtmlGroup(
                    $"{Impact(group.Key.Severity)} {ToolSurfaceChange.KindLabel(group.Key.Kind)} ({group.Count().ToString(CultureInfo.InvariantCulture)})",
                    group.Select(ChangeRow).ToList()))
                .ToList();

        return HtmlReport.Page(
            "McpProbe diff report",
            HasBreakingChanges ? "fail" : HasChanges ? "note" : "pass",
            HasBreakingChanges ? "Breaking changes" : HasChanges ? "Non-breaking changes only" : "Unchanged",
            (HasChanges ? Summary(BreakingChanges.Count(), NonBreakingChanges.Count()) : "Tool surface unchanged.") +
                $" Suggested version bump: {BumpLabel(SuggestedVersionBump)}.",
            counts,
            ["Impact", "Kind", "Tool", "Path", "Message"],
            groups);
    }

    private static string Impact(ChangeSeverity severity) => severity == ChangeSeverity.Breaking ? "breaking" : "non-breaking";

    private static (string RowClass, string[] Cells) ChangeRow(ToolSurfaceChange c)
    {
        var impact = Impact(c.Severity);
        return (impact, new[]
        {
            impact,
            ToolSurfaceChange.KindLabel(c.Kind),
            Printable.Text(c.ToolName, 100),
            c.Path is null ? string.Empty : Printable.Text(c.Path, 200),
            Printable.Text(c.Message, 500),
        });
    }

    /// <summary>
    /// Formats the changes as a JSON document (McpProbe report format 1): a summary with counts and every change,
    /// with <c>before</c> and <c>after</c> for title and description changes. Indented, LF line endings, ending with a newline.
    /// </summary>
    /// <param name="failOnNonBreakingChanges">Whether non-breaking changes count as a failure, as with the CLI <c>--fail-on-non-breaking</c>. Sets <c>result</c>.</param>
    /// <returns>The JSON text.</returns>
    public string ToJson(bool failOnNonBreakingChanges = false) =>
        MachineReadableOutput.DiffJson(this, HasBreakingChanges || (HasChanges && failOnNonBreakingChanges));

    /// <summary>
    /// Formats the changes as a SARIF 2.1.0 log for tools such as GitHub code scanning. Breaking changes are
    /// <c>error</c>, non-breaking changes are <c>note</c>. Each result points at <paramref name="artifactUri"/>
    /// (default <c>mcp-tools.json</c>) and has a stable fingerprint of change kind, tool and path.
    /// </summary>
    /// <param name="artifactUri">The file the results point at, as a path relative to the repository root. Rooted paths keep only the file name.</param>
    /// <returns>The SARIF JSON text, ending with a newline.</returns>
    public string ToSarif(string? artifactUri = null) => MachineReadableOutput.DiffSarif(this, artifactUri);

    private static string Summary(int breaking, int nonBreaking) => string.Create(CultureInfo.InvariantCulture,
        $"Tool surface changed: {breaking} breaking, {nonBreaking} non-breaking.");

    internal static string BumpLabel(SuggestedVersionBump bump) => bump switch
    {
        SuggestedVersionBump.None => "none",
        SuggestedVersionBump.Patch => "patch",
        SuggestedVersionBump.Minor => "minor",
        SuggestedVersionBump.Major => "major",
        _ => bump.ToString(),
    };

    /// <inheritdoc />
    public override string ToString() => ToReport();
}
