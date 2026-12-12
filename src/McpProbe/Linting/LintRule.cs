namespace McpProbe.Linting;

/// <summary>Describes a lint rule.</summary>
/// <param name="Id">The stable rule id, for example <c>MCPP001</c>.</param>
/// <param name="Title">A short title.</param>
/// <param name="DefaultSeverity">The severity used when the options don't override it.</param>
public sealed record LintRule(string Id, string Title, LintSeverity DefaultSeverity);

/// <summary>The built-in lint rules.</summary>
public static class LintRules
{
    /// <summary>MCPP001: a tool has no description.</summary>
    public static readonly LintRule ToolMissingDescription = new("MCPP001", "Tool has no description", LintSeverity.Error);

    /// <summary>MCPP002: a tool description is shorter than <see cref="LintOptions.MinToolDescriptionLength"/>.</summary>
    public static readonly LintRule ToolDescriptionTooShort = new("MCPP002", "Tool description is too short", LintSeverity.Warning);

    /// <summary>MCPP003: a parameter has no description.</summary>
    public static readonly LintRule ParameterMissingDescription = new("MCPP003", "Parameter has no description", LintSeverity.Warning);

    /// <summary>MCPP004: a tool name doesn't follow the MCP naming guidance (1-128 characters: letters, digits, '_', '-', '.').</summary>
    public static readonly LintRule InvalidToolName = new("MCPP004", "Tool name doesn't follow MCP naming guidance", LintSeverity.Warning);

    /// <summary>MCPP005: tool names mix naming styles (snake_case, camelCase, kebab-case, PascalCase).</summary>
    public static readonly LintRule InconsistentToolNaming = new("MCPP005", "Tool names mix naming styles", LintSeverity.Warning);

    /// <summary>MCPP006: parameter names mix naming styles across the server.</summary>
    public static readonly LintRule InconsistentParameterNaming = new("MCPP006", "Parameter names mix naming styles", LintSeverity.Warning);

    /// <summary>MCPP007: a parameter has a vague name such as <c>data</c> or <c>value</c>.</summary>
    public static readonly LintRule VagueParameterName = new("MCPP007", "Parameter name is vague", LintSeverity.Info);

    /// <summary>MCPP008: a <c>required</c> entry has no matching property.</summary>
    public static readonly LintRule RequiredPropertyNotDefined = new("MCPP008", "Required parameter has no matching property", LintSeverity.Error);

    /// <summary>MCPP009: a bare <c>true</c> or <c>false</c> is used where a schema object is expected. Requires <see cref="LintOptions.Strict"/>, or a severity override.</summary>
    public static readonly LintRule BooleanSchema = new("MCPP009", "Bare boolean used where a schema object is expected", LintSeverity.Error);

    /// <summary>MCPP010: <c>type</c> is a legal type union, which some clients handle unevenly. Requires <see cref="LintOptions.Strict"/>, or a severity override.</summary>
    public static readonly LintRule TypeUnion = new("MCPP010", "Schema type is a union array", LintSeverity.Warning);

    /// <summary>MCPP011: a schema has no constraining keyword, so it accepts any value. Requires <see cref="LintOptions.Strict"/>, or a severity override.</summary>
    public static readonly LintRule UntypedSchema = new("MCPP011", "Schema has no constraining keyword", LintSeverity.Warning);

    /// <summary>MCPP012: a <c>$ref</c> points outside the document. Requires <see cref="LintOptions.Strict"/>, or a severity override.</summary>
    public static readonly LintRule RemoteRef = new("MCPP012", "Schema $ref points outside this document", LintSeverity.Warning);

    /// <summary>MCPP013: a tool's behavior hints contradict each other, or a destructive-looking name is marked non-destructive or read-only.</summary>
    public static readonly LintRule DestructiveHintMismatch = new("MCPP013", "Destructive hint contradicts other hints or the tool name", LintSeverity.Warning);

    /// <summary>MCPP014: the description says the tool returns structured results, but the tool has no <c>outputSchema</c>.</summary>
    public static readonly LintRule StructuredOutputWithoutSchema = new("MCPP014", "Structured results described but no outputSchema", LintSeverity.Warning);

    /// <summary>MCPP015: the tool description only restates the tool name or title.</summary>
    public static readonly LintRule DescriptionRestatesName = new("MCPP015", "Tool description only restates the name", LintSeverity.Warning);

    /// <summary>MCPP016: a schema has an empty <c>enum</c>, or an <c>enum</c> without a <c>type</c>.</summary>
    public static readonly LintRule EnumWithoutValuesOrType = new("MCPP016", "Enum is empty or has no type", LintSeverity.Warning);

    /// <summary>MCPP017: a prompt has no description.</summary>
    public static readonly LintRule PromptMissingDescription = new("MCPP017", "Prompt has no description", LintSeverity.Warning);

    /// <summary>MCPP018: a prompt description is shorter than <see cref="LintOptions.MinToolDescriptionLength"/>.</summary>
    public static readonly LintRule PromptDescriptionTooShort = new("MCPP018", "Prompt description is too short", LintSeverity.Warning);

    /// <summary>MCPP019: a prompt argument has no description.</summary>
    public static readonly LintRule PromptArgumentMissingDescription = new("MCPP019", "Prompt argument has no description", LintSeverity.Warning);

    /// <summary>MCPP020: a prompt name doesn't follow the MCP tool-name guidance (1-128 characters: letters, digits, '_', '-', '.').</summary>
    public static readonly LintRule InvalidPromptName = new("MCPP020", "Prompt name doesn't follow MCP naming guidance", LintSeverity.Warning);

    /// <summary>MCPP021: prompt names mix naming styles.</summary>
    public static readonly LintRule InconsistentPromptNaming = new("MCPP021", "Prompt names mix naming styles", LintSeverity.Warning);

    /// <summary>MCPP022: prompt argument names mix naming styles.</summary>
    public static readonly LintRule InconsistentPromptArgumentNaming = new("MCPP022", "Prompt argument names mix naming styles", LintSeverity.Warning);

    /// <summary>MCPP023: a prompt argument has a vague name such as <c>data</c> or <c>value</c>.</summary>
    public static readonly LintRule VaguePromptArgumentName = new("MCPP023", "Prompt argument name is vague", LintSeverity.Info);

    /// <summary>MCPP024: the prompt description only restates the prompt name or title.</summary>
    public static readonly LintRule PromptDescriptionRestatesName = new("MCPP024", "Prompt description only restates the name", LintSeverity.Warning);

    /// <summary>MCPP025: a resource template (or a listed resource, with <see cref="LintOptions.LintResources"/>) has no description.</summary>
    public static readonly LintRule ResourceMissingDescription = new("MCPP025", "Resource or resource template has no description", LintSeverity.Warning);

    /// <summary>MCPP026: a resource uri, resource template uriTemplate or prompt name is missing, invalid, or listed more than once.</summary>
    public static readonly LintRule InvalidOrDuplicateIdentity = new("MCPP026", "Missing, invalid or duplicate identity", LintSeverity.Error);

    /// <summary>MCPP027: a resource template (or a listed resource, with <see cref="LintOptions.LintResources"/>) has no name.</summary>
    public static readonly LintRule ResourceMissingName = new("MCPP027", "Resource or resource template has no name", LintSeverity.Warning);

    /// <summary>MCPP028: an icon has a missing or non-http(s)/data src, a bad mimeType, size or theme.</summary>
    public static readonly LintRule InvalidIcon = new("MCPP028", "Invalid icon", LintSeverity.Warning);

    /// <summary>MCPP029: a tool, parameter or prompt description may contain hidden instructions aimed at the model.</summary>
    public static readonly LintRule DescriptionInjection = new("MCPP029", "Description may contain hidden instructions", LintSeverity.Warning);

    /// <summary>
    /// MCPP030: the server's initialize <c>instructions</c> are very long (see <see cref="LintOptions.MaxServerInstructionsLength"/>)
    /// or may contain hidden instructions aimed at the model. Missing instructions is not a finding: the field is optional in the spec.
    /// </summary>
    public static readonly LintRule ServerInstructionsIssue = new("MCPP030", "Server instructions may be too long or contain hidden instructions", LintSeverity.Warning);

    /// <summary>Gets all built-in rules, ordered by id.</summary>
    public static IReadOnlyList<LintRule> All { get; } =
    [
        ToolMissingDescription,
        ToolDescriptionTooShort,
        ParameterMissingDescription,
        InvalidToolName,
        InconsistentToolNaming,
        InconsistentParameterNaming,
        VagueParameterName,
        RequiredPropertyNotDefined,
        BooleanSchema,
        TypeUnion,
        UntypedSchema,
        RemoteRef,
        DestructiveHintMismatch,
        StructuredOutputWithoutSchema,
        DescriptionRestatesName,
        EnumWithoutValuesOrType,
        PromptMissingDescription,
        PromptDescriptionTooShort,
        PromptArgumentMissingDescription,
        InvalidPromptName,
        InconsistentPromptNaming,
        InconsistentPromptArgumentNaming,
        VaguePromptArgumentName,
        PromptDescriptionRestatesName,
        ResourceMissingDescription,
        InvalidOrDuplicateIdentity,
        ResourceMissingName,
        InvalidIcon,
        DescriptionInjection,
        ServerInstructionsIssue,
    ];

    internal static bool IsPortabilityRule(string ruleId) =>
        ruleId.Equals(BooleanSchema.Id, StringComparison.OrdinalIgnoreCase) ||
        ruleId.Equals(TypeUnion.Id, StringComparison.OrdinalIgnoreCase) ||
        ruleId.Equals(UntypedSchema.Id, StringComparison.OrdinalIgnoreCase) ||
        ruleId.Equals(RemoteRef.Id, StringComparison.OrdinalIgnoreCase);
}
