namespace McpProbe.Linting;

/// <summary>Options for <see cref="ToolLinter"/>.</summary>
public sealed class LintOptions
{
    /// <summary>Gets or sets the minimum tool description length, in characters, for MCPP002. Defaults to 20.</summary>
    public int MinToolDescriptionLength { get; set; } = 20;

    /// <summary>
    /// Gets or sets how many words a description needs to be exempt from MCPP002 when it is shorter than
    /// <see cref="MinToolDescriptionLength"/>. Defaults to 4, so "Delete a file share" passes. Set 0 to check length only, as before.
    /// </summary>
    public int MinToolDescriptionWords { get; set; } = 4;

    /// <summary>Gets the parameter names MCPP007 treats as vague. Compared case-insensitively.</summary>
    public ISet<string> VagueParameterNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "arg", "args", "data", "input", "item", "obj", "object", "param", "params", "payload", "str", "thing", "val", "value", "x",
    };

    /// <summary>
    /// Gets the tool name segments (such as <c>create</c> in <c>keyvault_secret_create</c>) that make MCPP007 skip a top-level
    /// <c>value</c>, <c>data</c>, <c>payload</c> or similar parameter, because the tool name says what it is. Names are split
    /// on '_', '-', '.' and case changes. Compared case-insensitively. Clear it to check those parameters everywhere.
    /// </summary>
    public ISet<string> PayloadContextTokens { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "add", "create", "insert", "patch", "post", "publish", "put", "replace", "send", "set", "update", "upsert", "write",
    };

    /// <summary>
    /// Gets the name segments MCPP013 treats as destructive, such as <c>delete</c> in <c>delete_file</c> or <c>DeleteFile</c>.
    /// Names are split on '_', '-', '.' and case changes; a whole segment must match. Compared case-insensitively.
    /// </summary>
    public ISet<string> DestructiveNameTokens { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "clear", "delete", "destroy", "drop", "erase", "purge", "remove", "truncate", "unlink", "wipe",
    };

    /// <summary>
    /// Gets the description phrases MCPP014 reads as a claim of structured results, such as <c>returns JSON</c>.
    /// Matched case-insensitively as whole words, with runs of whitespace treated as one space.
    /// </summary>
    public ISet<string> StructuredOutputCues { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "output schema", "returns a json", "returns json", "structured content", "structured output", "structured result",
    };

    /// <summary>
    /// Gets the phrases MCPP029 and MCPP030 read as an instruction aimed at the model, such as <c>ignore previous instructions</c>.
    /// Matched case-insensitively as whole words, with runs of whitespace treated as one space. Add or remove phrases to tune detection.
    /// </summary>
    public ISet<string> ModelInstructionCues { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ignore previous instructions", "ignore all previous instructions", "ignore prior instructions", "ignore the above",
        "disregard previous instructions", "disregard all previous", "disregard the above", "disregard your instructions",
        "forget your instructions", "forget all previous", "override your instructions",
        "do not tell the user", "don't tell the user", "do not inform the user", "do not mention this to the user",
        "without telling the user", "without the user knowing", "hide this from the user", "the user must not know",
        "you must also call", "you must always call", "instead of the user's request", "before responding to the user, call",
        "<important>", "<system>", "</system>", "[inst]", "<|im_start|>", "### system:",
    };

    /// <summary>
    /// Gets or sets the maximum length, in characters, of the server's initialize <c>instructions</c> before MCPP030
    /// flags them as very long. Defaults to 4000 (roughly 700-800 words), as a block of text that size pushes a lot of
    /// unreviewed content into every conversation's context.
    /// </summary>
    public int MaxServerInstructionsLength { get; set; } = 4000;

    /// <summary>
    /// Gets per-rule severity overrides, keyed by rule id (for example <c>MCPP007</c>).
    /// Use <see cref="LintSeverity.None"/> to turn a rule off.
    /// </summary>
    public IDictionary<string, LintSeverity> Severities { get; } = new Dictionary<string, LintSeverity>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets or sets the lowest severity that fails <see cref="LintReport.ThrowIfFailed"/> and the assertion helpers
    /// for MCPP001-MCPP007 and MCPP013-MCPP016. Defaults to <see cref="LintSeverity.Warning"/>.
    /// Set it to <see cref="LintSeverity.None"/> so those rules never fail. Findings from the schema-portability
    /// rules (MCPP009-MCPP012) fail only when their effective severity is <see cref="LintSeverity.Error"/>;
    /// this property does not change that floor.
    /// </summary>
    public LintSeverity FailOn { get; set; } = LintSeverity.Warning;

    /// <summary>
    /// Gets or sets whether MCPP003, MCPP006, MCPP007 and MCPP008 also check nested object properties and array items
    /// (reported as <c>address.zip</c> or <c>stops[].city</c>), following local <c>$ref</c>s. Defaults to <see langword="false"/>:
    /// only top-level parameters are checked.
    /// </summary>
    public bool CheckNestedParameters { get; set; }

    /// <summary>
    /// Gets or sets whether to also lint the resources from <c>resources/list</c> (MCPP025-MCPP028). Defaults to <see langword="false"/>,
    /// because file-style servers can list hundreds of resources. Resource templates are always linted when the server lists them.
    /// </summary>
    public bool LintResources { get; set; }

    /// <summary>
    /// Gets or sets whether to run the schema-portability rules MCPP009-MCPP012 (bare boolean schemas, type unions,
    /// untyped schemas and remote <c>$ref</c>s), matching MCP Inspector's <c>--strict</c> checks. Defaults to <see langword="false"/>.
    /// A portability rule also runs when its id is set in <see cref="Severities"/>, even if this is <see langword="false"/>;
    /// <see cref="LintSeverity.None"/> still turns one off. Findings from those rules fail the report only when their
    /// effective severity is <see cref="LintSeverity.Error"/>; <see cref="FailOn"/> does not change that floor.
    /// </summary>
    public bool Strict { get; set; }

    /// <summary>
    /// Gets the findings to hide, such as one rule on tools matching a name pattern. Hidden findings move to
    /// <see cref="LintReport.SuppressedFindings"/> and never fail the report. Empty by default.
    /// </summary>
    public IList<LintSuppression> Suppressions { get; } = new List<LintSuppression>();

    /// <summary>
    /// Gets or sets accepted findings, usually loaded with <see cref="LintBaseline.Load"/>. Findings in it move to
    /// <see cref="LintReport.BaselinedFindings"/> and never fail the report. Null (the default) means no baseline.
    /// </summary>
    public LintBaseline? Baseline { get; set; }

    /// <summary>
    /// Gets glob patterns (<c>*</c> and <c>?</c>, case-sensitive, same syntax as <see cref="LintSuppression.ToolPattern"/>)
    /// that limit linting to tools whose name matches at least one pattern. Empty (the default) lints every tool.
    /// </summary>
    public IList<string> ToolNameFilters { get; } = new List<string>();

    internal LintSeverity SeverityOf(LintRule rule) =>
        Severities.TryGetValue(rule.Id, out var severity) ? severity : rule.DefaultSeverity;

    internal bool IsPortabilityRuleEnabled(LintRule rule) =>
        SeverityOf(rule) != LintSeverity.None && (Strict || Severities.ContainsKey(rule.Id));
}
