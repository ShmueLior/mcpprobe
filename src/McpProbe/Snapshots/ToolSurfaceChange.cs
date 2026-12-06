using McpProbe.Internal;

namespace McpProbe.Snapshots;

/// <summary>Whether a change can break existing clients.</summary>
public enum ChangeSeverity
{
    /// <summary>Existing clients keep working.</summary>
    NonBreaking = 0,

    /// <summary>Existing clients or prompts that rely on the old contract can fail.</summary>
    Breaking = 1,
}

/// <summary>A suggested semver bump for the server's version, based on a tool-surface diff.</summary>
public enum SuggestedVersionBump
{
    /// <summary>The tool surface is unchanged.</summary>
    None,

    /// <summary>Only description-only or other non-breaking, non-additive changes.</summary>
    Patch,

    /// <summary>A tool or an optional property was added, and nothing breaking changed.</summary>
    Minor,

    /// <summary>At least one breaking change.</summary>
    Major,
}

/// <summary>The kind of change between two tool surfaces.</summary>
public enum ToolSurfaceChangeKind
{
    /// <summary>A tool was added.</summary>
    ToolAdded,

    /// <summary>A tool was removed.</summary>
    ToolRemoved,

    /// <summary>A tool's title changed.</summary>
    TitleChanged,

    /// <summary>A tool's or property's description changed.</summary>
    DescriptionChanged,

    /// <summary>A tool's behavior hints changed.</summary>
    AnnotationsChanged,

    /// <summary>A parameter or output property was added.</summary>
    PropertyAdded,

    /// <summary>A parameter or output property was removed.</summary>
    PropertyRemoved,

    /// <summary>A parameter or output property became required.</summary>
    BecameRequired,

    /// <summary>A parameter or output property became optional.</summary>
    BecameOptional,

    /// <summary>The JSON type of a schema changed.</summary>
    TypeChanged,

    /// <summary>The allowed values (<c>enum</c>) of a schema changed.</summary>
    EnumChanged,

    /// <summary>A tool started declaring an output schema.</summary>
    OutputSchemaAdded,

    /// <summary>A tool stopped declaring an output schema.</summary>
    OutputSchemaRemoved,

    /// <summary>Another JSON Schema keyword changed. McpProbe doesn't classify these; review them by hand.</summary>
    KeywordChanged,

    /// <summary>
    /// A bound (<c>minimum</c>, <c>maxLength</c>, <c>minItems</c> and so on), <c>multipleOf</c>, <c>pattern</c>, <c>format</c>,
    /// <c>uniqueItems</c>, <c>const</c> or <c>additionalProperties</c> (and its siblings) changed, or an <c>allOf</c>,
    /// <c>anyOf</c> or <c>oneOf</c> branch was added or removed (a merged-in constraint, in the <c>allOf</c> case).
    /// </summary>
    ConstraintChanged,

    /// <summary>A tool's icons changed. Presentation only, so this is non-breaking.</summary>
    IconsChanged,

    /// <summary>A tool's `_meta` field changed. Opaque extension data, so this is non-breaking.</summary>
    MetaChanged,
}

/// <summary>One difference between a baseline and a current tool surface.</summary>
/// <param name="ToolName">The tool the change belongs to.</param>
/// <param name="Path">Where in the tool the change is, for example <c>input.city</c>, <c>input.tags[]</c> or <c>output.temperature</c>; <see langword="null"/> for tool-level changes.</param>
/// <param name="Kind">What changed.</param>
/// <param name="Severity">Whether the change can break clients.</param>
/// <param name="Message">A one-line, human-readable description.</param>
public sealed record ToolSurfaceChange(string ToolName, string? Path, ToolSurfaceChangeKind Kind, ChangeSeverity Severity, string Message)
{
    /// <summary>
    /// Gets the previous title or description when <see cref="Kind"/> is
    /// <see cref="ToolSurfaceChangeKind.TitleChanged"/> or <see cref="ToolSurfaceChangeKind.DescriptionChanged"/>;
    /// otherwise <see langword="null"/>. A missing value is <see langword="null"/>.
    /// </summary>
    public string? Before { get; init; }

    /// <summary>
    /// Gets the current title or description when <see cref="Kind"/> is
    /// <see cref="ToolSurfaceChangeKind.TitleChanged"/> or <see cref="ToolSurfaceChangeKind.DescriptionChanged"/>;
    /// otherwise <see langword="null"/>. A missing value is <see langword="null"/>.
    /// </summary>
    public string? After { get; init; }

    /// <summary>Gets whether the change can break clients.</summary>
    public bool IsBreaking => Severity == ChangeSeverity.Breaking;

    /// <inheritdoc />
    public override string ToString()
    {
        var text = $"{Printable.Text(ToolName, 100)}: {Printable.Text(Message, 500)}";
        return Path is null ? text : $"{text} [{Printable.Text(Path, 200)}]";
    }

    internal static string KindLabel(ToolSurfaceChangeKind kind) => kind switch
    {
        ToolSurfaceChangeKind.ToolAdded => "Tool added",
        ToolSurfaceChangeKind.ToolRemoved => "Tool removed",
        ToolSurfaceChangeKind.TitleChanged => "Title changed",
        ToolSurfaceChangeKind.DescriptionChanged => "Description changed",
        ToolSurfaceChangeKind.AnnotationsChanged => "Annotations changed",
        ToolSurfaceChangeKind.PropertyAdded => "Property added",
        ToolSurfaceChangeKind.PropertyRemoved => "Property removed",
        ToolSurfaceChangeKind.BecameRequired => "Became required",
        ToolSurfaceChangeKind.BecameOptional => "Became optional",
        ToolSurfaceChangeKind.TypeChanged => "Type changed",
        ToolSurfaceChangeKind.EnumChanged => "Enum values changed",
        ToolSurfaceChangeKind.OutputSchemaAdded => "Output schema added",
        ToolSurfaceChangeKind.OutputSchemaRemoved => "Output schema removed",
        ToolSurfaceChangeKind.KeywordChanged => "Other schema change",
        ToolSurfaceChangeKind.ConstraintChanged => "Constraint changed",
        ToolSurfaceChangeKind.IconsChanged => "Icons changed",
        ToolSurfaceChangeKind.MetaChanged => "Meta changed",
        _ => kind.ToString(),
    };
}
