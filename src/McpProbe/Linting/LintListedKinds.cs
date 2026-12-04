namespace McpProbe.Linting;

// Which contracts a lint run listed. Tools always count as listed (a snapshot has them).
[Flags]
internal enum LintListedKinds
{
    None = 0,
    Prompts = 1,
    ResourceTemplates = 2,
    Resources = 4,

    All = Prompts | ResourceTemplates | Resources,
}

internal static class LintListedKindsExtensions
{
    public static bool Includes(this LintListedKinds listed, LintTargetKind kind) => kind switch
    {
        LintTargetKind.Prompt => listed.HasFlag(LintListedKinds.Prompts),
        LintTargetKind.ResourceTemplate => listed.HasFlag(LintListedKinds.ResourceTemplates),
        LintTargetKind.Resource => listed.HasFlag(LintListedKinds.Resources),
        _ => true,
    };
}
