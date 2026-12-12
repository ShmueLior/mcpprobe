using McpProbe.Internal;

namespace McpProbe.Linting;

/// <summary>One lint finding.</summary>
/// <param name="RuleId">The rule id, for example <c>MCPP003</c>.</param>
/// <param name="Severity">The effective severity.</param>
/// <param name="ToolName">The tool the finding is about.</param>
/// <param name="ParameterName">The parameter, for parameter-level rules. Portability findings (MCPP009-MCPP012) use an Inspector-style path such as <c>inputSchema.properties.city</c>.</param>
/// <param name="Message">What is wrong and how to fix it.</param>
public sealed record LintFinding(string RuleId, LintSeverity Severity, string ToolName, string? ParameterName, string Message)
{
    /// <summary>
    /// Gets which kind of item this finding is about. Defaults to <see cref="LintTargetKind.Tool"/>.
    /// </summary>
    public LintTargetKind Kind { get; init; }

    /// <inheritdoc />
    public override string ToString()
    {
        var entity = ToolName.Length == 0 && Kind != LintTargetKind.Tool ? "(empty)" : Printable.Text(ToolName, 100);
        var name = string.IsNullOrEmpty(ParameterName) ? entity : $"{entity}.{Printable.Text(ParameterName, 100)}";
        var target = Kind == LintTargetKind.Tool ? name : $"{KindLabel(Kind)} {name}";
        return $"{SeverityLabel(Severity)} {RuleId} {target}: {Printable.Text(Message, 500)}";
    }

    internal static string KindLabel(LintTargetKind kind) => kind switch
    {
        LintTargetKind.Prompt => "prompt",
        LintTargetKind.Resource => "resource",
        LintTargetKind.ResourceTemplate => "resource template",
        LintTargetKind.Server => "server",
        _ => "tool",
    };

    /// <summary>The JSON / baseline spelling of a kind: <c>tool</c>, <c>prompt</c>, <c>resource</c> or <c>resourceTemplate</c>.</summary>
    internal static string JsonKind(LintTargetKind kind) => kind == LintTargetKind.ResourceTemplate ? "resourceTemplate" : KindLabel(kind);

    internal static string SeverityLabel(LintSeverity severity) => severity switch
    {
        LintSeverity.Error => "error",
        LintSeverity.Warning => "warning",
        LintSeverity.Info => "info",
        _ => "none",
    };
}
