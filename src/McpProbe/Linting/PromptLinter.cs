using ModelContextProtocol.Protocol;

namespace McpProbe.Linting;

public static partial class ToolLinter
{
    private static void LintPrompts(IEnumerable<Prompt>? prompts, LintOptions options, List<LintFinding> findings)
    {
        if (prompts is null)
        {
            return;
        }

        var promptNames = new List<(string Tool, string? Parameter, string Name)>();
        var argumentNames = new List<(string Tool, string? Parameter, string Name)>();

        foreach (var prompt in prompts)
        {
            var name = prompt.Name ?? string.Empty;
            promptNames.Add((name, null, name));
            CheckPromptName(name, options, findings);
            CheckPromptDescription(prompt, options, findings);

            if (prompt.Arguments is null)
            {
                continue;
            }

            foreach (var argument in prompt.Arguments)
            {
                if (argument is null)
                {
                    continue;
                }

                var argumentName = argument.Name ?? string.Empty;
                argumentNames.Add((name, argumentName, argumentName));
                if (string.IsNullOrWhiteSpace(argument.Description))
                {
                    Add(findings, options, LintRules.PromptArgumentMissingDescription, name, argumentName,
                        $"Argument '{argumentName}' has no description. Say what it is and what format it expects.",
                        LintTargetKind.Prompt);
                }

                CheckDescriptionInjection(argument.Description, name, argumentName, LintTargetKind.Prompt, options, findings);

                if (options.VagueParameterNames.Contains(argumentName) && !IsPayloadOfCreateTool(name, prefix: null, argumentName, options))
                {
                    Add(findings, options, LintRules.VaguePromptArgumentName, name, argumentName,
                        $"Argument name '{argumentName}' is vague. Use a name that says what the value is (for example 'city' instead of 'value').",
                        LintTargetKind.Prompt);
                }
            }
        }

        CheckConsistency(promptNames, LintRules.InconsistentPromptNaming, "Prompt", options, findings, LintTargetKind.Prompt);
        CheckConsistency(argumentNames, LintRules.InconsistentPromptArgumentNaming, "Argument", options, findings, LintTargetKind.Prompt);
    }

    private static void CheckPromptName(string name, LintOptions options, List<LintFinding> findings)
    {
        if (name.Length is < 1 or > 128 || !name.All(IsAllowedToolNameChar))
        {
            Add(findings, options, LintRules.InvalidPromptName, name, null,
                "Prompt names should be 1-128 characters and use only ASCII letters, digits, '_', '-' and '.'.",
                LintTargetKind.Prompt);
        }
    }

    private static void CheckPromptDescription(Prompt prompt, LintOptions options, List<LintFinding> findings)
    {
        var name = prompt.Name ?? string.Empty;
        var description = prompt.Description?.Trim();
        if (string.IsNullOrEmpty(description))
        {
            Add(findings, options, LintRules.PromptMissingDescription, name, null,
                "Prompt has no description. Say what the prompt does and when to use it.",
                LintTargetKind.Prompt);
        }
        else if (RestatesPromptName(prompt, description) && options.SeverityOf(LintRules.PromptDescriptionRestatesName) != LintSeverity.None)
        {
            Add(findings, options, LintRules.PromptDescriptionRestatesName, name, null,
                "Description only restates the prompt name. Say what the prompt does and when to use it.",
                LintTargetKind.Prompt);
        }
        else if (description.Length < options.MinToolDescriptionLength &&
            (options.MinToolDescriptionWords == 0 || description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < options.MinToolDescriptionWords))
        {
            Add(findings, options, LintRules.PromptDescriptionTooShort, name, null,
                string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"Description is {description.Length} characters (minimum {options.MinToolDescriptionLength}). Say what the prompt does and when to use it."),
                LintTargetKind.Prompt);
        }

        CheckDescriptionInjection(prompt.Description, name, parameter: null, LintTargetKind.Prompt, options, findings);
    }

    private static bool RestatesPromptName(Prompt prompt, string description)
    {
        var normalized = NormalizeName(description);
        var name = prompt.Name ?? string.Empty;
        return normalized.Length > 0 &&
            (normalized == NormalizeName(name) || (prompt.Title is { } title && normalized == NormalizeName(title)));
    }
}
