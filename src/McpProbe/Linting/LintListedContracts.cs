using McpProbe.Snapshots;
using ModelContextProtocol.Protocol;

namespace McpProbe.Linting;

/// <summary>
/// The non-tool contracts a server listed, passed to <see cref="ToolLinter.Lint(ToolSurface, LintListedContracts?, LintOptions?)"/>.
/// A null list means that contract was not listed (the server does not declare the capability, or the caller chose not to list it),
/// and no rule runs on it. An empty list means the server listed nothing of that kind.
/// </summary>
public sealed class LintListedContracts
{
    /// <summary>Gets or sets the prompts from <c>prompts/list</c>.</summary>
    public IReadOnlyList<Prompt>? Prompts { get; init; }

    /// <summary>Gets or sets the resource templates from <c>resources/templates/list</c>.</summary>
    public IReadOnlyList<ResourceTemplate>? ResourceTemplates { get; init; }

    /// <summary>
    /// Gets or sets the resources from <c>resources/list</c>. They are linted only when <see cref="LintOptions.LintResources"/> is <see langword="true"/>.
    /// </summary>
    public IReadOnlyList<Resource>? Resources { get; init; }

    /// <summary>
    /// Gets or sets the protocol tools from <c>tools/list</c>, used to check tool icons (MCPP028).
    /// A snapshot file does not carry icons, so tool icons are checked only when the tools were listed from a live server.
    /// </summary>
    public IReadOnlyList<Tool>? Tools { get; init; }

    /// <summary>
    /// Gets or sets the server's initialize <c>instructions</c>, used by MCPP030. Null when the server sent none
    /// (the field is optional in the spec), which is not itself a finding.
    /// </summary>
    public string? Instructions { get; init; }
}
