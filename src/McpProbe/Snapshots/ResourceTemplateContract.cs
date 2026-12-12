namespace McpProbe.Snapshots;

/// <summary>
/// The model-facing contract of one resource template: what a client sees in <c>resources/templates/list</c>.
/// </summary>
public sealed class ResourceTemplateContract
{
    internal ResourceTemplateContract(string uriTemplate, string? name, string? title, string? description, string? mimeType)
    {
        UriTemplate = uriTemplate;
        Name = name;
        Title = title;
        Description = description;
        MimeType = mimeType;
    }

    /// <summary>Gets the RFC 6570 URI template.</summary>
    public string UriTemplate { get; }

    /// <summary>Gets the display name, if any.</summary>
    public string? Name { get; }

    /// <summary>Gets the display title, if any.</summary>
    public string? Title { get; }

    /// <summary>Gets the description, if any.</summary>
    public string? Description { get; }

    /// <summary>Gets the MIME type of matching resources, if declared.</summary>
    public string? MimeType { get; }
}
