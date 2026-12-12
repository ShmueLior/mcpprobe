using System.Globalization;

namespace McpProbe.Linting;

public static partial class ToolLinter
{
    // MCPP030. Missing instructions is not a finding: the field is optional in the spec. Shares the phrase, invisible-character
    // and encoded-blob checks with MCPP029 (DescriptionInjectionLinter.cs) so a server can't duck one rule by moving the text.
    internal static void CheckServerInstructions(string? instructions, LintOptions options, List<LintFinding> findings)
    {
        if (options.SeverityOf(LintRules.ServerInstructionsIssue) == LintSeverity.None || string.IsNullOrWhiteSpace(instructions))
        {
            return;
        }

        var matches = new List<string>();
        if (instructions.Length > options.MaxServerInstructionsLength)
        {
            matches.Add(string.Create(CultureInfo.InvariantCulture, $"{instructions.Length} characters, over the {options.MaxServerInstructionsLength} character limit"));
        }

        CollectPhraseCues(instructions, options, matches);
        CollectInvisibleCharacters(instructions, matches);
        CollectEncodedBlobs(instructions, matches);

        if (matches.Count == 0)
        {
            return;
        }

        var message = "Server instructions may be too long or contain hidden instructions for the model: " + string.Join("; ", matches) +
            ". Keep instructions short and remove text aimed at the model.";
        Add(findings, options, LintRules.ServerInstructionsIssue, string.Empty, parameter: null, message, LintTargetKind.Server);
    }
}
