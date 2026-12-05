using System.Globalization;
using System.Text;
using McpProbe.Internal;

namespace McpProbe.Linting;

/// <summary>The findings of a lint run.</summary>
public sealed class LintReport
{
    private const int MaxListed = 20;

    internal LintReport(IReadOnlyList<LintFinding> findings, LintSeverity failOn)
        : this(findings, failOn, [], [])
    {
    }

    internal LintReport(
        IReadOnlyList<LintFinding> findings,
        LintSeverity failOn,
        IReadOnlyList<LintFinding> suppressed,
        IReadOnlyList<LintSuppression> unusedSuppressions,
        IReadOnlyList<LintFinding>? baselined = null,
        IReadOnlyList<LintBaselineEntry>? staleBaselineEntries = null)
    {
        Findings = findings;
        FailOn = failOn;
        SuppressedFindings = suppressed;
        UnusedSuppressions = unusedSuppressions;
        BaselinedFindings = baselined ?? [];
        StaleBaselineEntries = staleBaselineEntries ?? [];
    }

    /// <summary>Gets the findings, most severe first, then by tool, parameter and rule. Findings hidden by <see cref="LintOptions.Suppressions"/> or <see cref="LintOptions.Baseline"/> are not included.</summary>
    public IReadOnlyList<LintFinding> Findings { get; }

    /// <summary>Gets the findings that <see cref="LintOptions.Suppressions"/> hid, in the same order as <see cref="Findings"/>. They never fail the report.</summary>
    public IReadOnlyList<LintFinding> SuppressedFindings { get; }

    /// <summary>
    /// Gets the entries of <see cref="LintOptions.Suppressions"/> that hid nothing in this run, so stale ones can be removed.
    /// Entries for a rule that did not run (a portability rule without <see cref="LintOptions.Strict"/>, or a rule set to none) are not listed.
    /// </summary>
    public IReadOnlyList<LintSuppression> UnusedSuppressions { get; }

    /// <summary>Gets the findings that <see cref="LintOptions.Baseline"/> accepted, in the same order as <see cref="Findings"/>. They never fail the report.</summary>
    public IReadOnlyList<LintFinding> BaselinedFindings { get; }

    /// <summary>
    /// Gets the entries of <see cref="LintOptions.Baseline"/> that matched no finding in this run, so the baseline can be refreshed.
    /// They never fail the report. Entries for a rule that did not run, or for a nested path without <see cref="LintOptions.CheckNestedParameters"/>, are not listed.
    /// </summary>
    public IReadOnlyList<LintBaselineEntry> StaleBaselineEntries { get; }

    /// <summary>Gets the lowest severity that counts as a failure.</summary>
    public LintSeverity FailOn { get; }

    /// <summary>
    /// Gets whether the run failed. Findings from the existing rules fail when they are at or above <see cref="FailOn"/>.
    /// Findings from the schema-portability rules (MCPP009-MCPP012) fail only when their effective severity is
    /// <see cref="LintSeverity.Error"/>; <see cref="FailOn"/> does not change that floor.
    /// </summary>
    public bool Failed => Findings.Any(FindingFails);

    internal bool FindingFails(LintFinding finding)
    {
        if (LintRules.IsPortabilityRule(finding.RuleId))
        {
            return finding.Severity == LintSeverity.Error;
        }

        return FailOn != LintSeverity.None && finding.Severity >= FailOn;
    }

    /// <summary>Formats the findings as plain text, one per line.</summary>
    /// <returns>The report.</returns>
    public string ToReport()
    {
        var sb = new StringBuilder();
        if (Findings.Count == 0)
        {
            sb.Append(NoFindings());
        }
        else
        {
            sb.Append(Summary());
            foreach (var finding in Findings)
            {
                sb.Append('\n').Append("  ").Append(finding);
            }

            if (HiddenSummary() is { } hidden)
            {
                sb.Append('\n').Append(hidden);
            }
        }

        if (UnusedSuppressions.Count > 0)
        {
            sb.Append("\nUnused ignore entries (they matched no finding):");
            foreach (var unused in UnusedSuppressions.Take(MaxListed))
            {
                sb.Append("\n  ").Append(unused.Describe());
            }

            if (UnusedSuppressions.Count > MaxListed)
            {
                sb.Append("\n  and ").Append(UnusedSuppressions.Count - MaxListed).Append(" more");
            }
        }

        if (StaleBaselineEntries.Count > 0)
        {
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"\nBaseline: {StaleBaselineEntries.Count} {(StaleBaselineEntries.Count == 1 ? "entry no longer matches" : "entries no longer match")}. Run lint with --write-baseline to refresh."));
            foreach (var stale in StaleBaselineEntries.Take(MaxListed))
            {
                sb.Append("\n  ").Append(stale.Describe());
            }

            if (StaleBaselineEntries.Count > MaxListed)
            {
                sb.Append("\n  and ").Append(StaleBaselineEntries.Count - MaxListed).Append(" more");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Formats the findings as a complete, self-contained HTML document: inline CSS, no scripts and no external assets.
    /// Server-supplied text is already sanitized and HTML-encoded, so the result is safe to write to a file.
    /// </summary>
    /// <returns>The HTML document.</returns>
    public string ToHtml()
    {
        var ordered = Findings.OrderByDescending(f => f.Severity).ThenBy(f => f.RuleId, StringComparer.Ordinal).ToList();

        var counts = Findings.Count == 0
            ? []
            : (IReadOnlyList<HtmlCounts>)
            [
                new HtmlCounts("By severity",
                [
                    ("error", Count(LintSeverity.Error)),
                    ("warning", Count(LintSeverity.Warning)),
                    ("info", Count(LintSeverity.Info)),
                ]),
                new HtmlCounts("By rule",
                    Findings.GroupBy(f => f.RuleId)
                        .OrderBy(g => g.Key, StringComparer.Ordinal)
                        .Select(g => (g.Key, g.Count()))
                        .ToList()),
            ];

        var groups = ordered.Count == 0
            ? []
            : ordered.GroupBy(f => (f.Severity, f.RuleId))
                .Select(group => new HtmlGroup(
                    $"{LintFinding.SeverityLabel(group.Key.Severity)} {group.Key.RuleId} ({group.Count().ToString(CultureInfo.InvariantCulture)})",
                    group.Select(FindingRow).ToList()))
                .ToList();

        return HtmlReport.Page(
            "McpProbe lint report",
            Failed ? "fail" : "pass",
            Failed ? "Failed" : "Passed",
            Findings.Count == 0 ? NoFindings() : string.Join(' ', new[] { Summary(), HiddenSummary(), $"Fails on: {LintFinding.SeverityLabel(FailOn)}." }.Where(part => part is not null)),
            counts,
            ["Severity", "Rule", "Tool", "Path", "Message", "Fails the run"],
            groups);
    }

    private (string RowClass, string[] Cells) FindingRow(LintFinding f) => (LintFinding.SeverityLabel(f.Severity), new[]
    {
        LintFinding.SeverityLabel(f.Severity),
        f.RuleId,
        f.Kind == LintTargetKind.Tool ? Printable.Text(f.ToolName, 100) : $"{LintFinding.KindLabel(f.Kind)} {(f.ToolName.Length == 0 ? "(empty)" : Printable.Text(f.ToolName, 100))}",
        string.IsNullOrEmpty(f.ParameterName) ? string.Empty : Printable.Text(f.ParameterName, 100),
        Printable.Text(f.Message, 500),
        FindingFails(f) ? "yes" : "no",
    });

    /// <summary>
    /// Formats the report as a JSON document (McpProbe report format 1): a summary with counts, including hidden
    /// findings, and the visible findings. Indented, LF line endings, ending with a newline.
    /// </summary>
    /// <returns>The JSON text.</returns>
    public string ToJson() => ToJson(Failed);

    internal string ToJson(bool failed) => MachineReadableOutput.LintJson(this, failed);

    /// <summary>
    /// Formats the visible findings as a SARIF 2.1.0 log for tools such as GitHub code scanning. Each result points at
    /// <paramref name="artifactUri"/> (default <c>mcp-tools.json</c>) and has a stable fingerprint of rule, tool and path.
    /// </summary>
    /// <param name="artifactUri">The file the results point at, as a path relative to the repository root. Rooted paths keep only the file name.</param>
    /// <returns>The SARIF JSON text, ending with a newline.</returns>
    public string ToSarif(string? artifactUri = null) => MachineReadableOutput.LintSarif(this, artifactUri);

    /// <summary>Throws when <see cref="Failed"/> is <see langword="true"/>.</summary>
    /// <exception cref="McpProbeAssertionException">A finding failed the run (see <see cref="Failed"/>).</exception>
    public void ThrowIfFailed()
    {
        if (Failed)
        {
            throw new McpProbeAssertionException(
                $"Lint failed.\n{ToReport()}");
        }
    }

    /// <inheritdoc />
    public override string ToString() => ToReport();

    private string Summary() => string.Create(CultureInfo.InvariantCulture,
        $"{Findings.Count} lint finding(s): {Count(LintSeverity.Error)} error, {Count(LintSeverity.Warning)} warning, {Count(LintSeverity.Info)} info.");

    private string NoFindings() => HiddenSummary() is { } hidden ? $"No lint findings. ({hidden})" : "No lint findings.";

    private string? HiddenSummary()
    {
        var parts = new List<string>(2);
        if (BaselinedFindings.Count > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{BaselinedFindings.Count} baselined"));
        }

        if (SuppressedFindings.Count > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{SuppressedFindings.Count} ignored"));
        }

        return parts.Count == 0 ? null : $"Hidden: {string.Join(", ", parts)}.";
    }

    private int Count(LintSeverity severity) => Findings.Count(f => f.Severity == severity);
}
