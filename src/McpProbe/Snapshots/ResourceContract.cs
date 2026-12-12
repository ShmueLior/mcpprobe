namespace McpProbe.Snapshots;

/// <summary>
/// The model-facing contract of one listed resource: what a client sees in <c>resources/list</c>.
/// Captured only when a snapshot opts in (<see cref="SnapshotOptions.IncludeResources"/>), because a
/// file-style server can list hundreds or thousands of these.
/// </summary>
public sealed class ResourceContract
{
    internal ResourceContract(string uri, string? name, string? title, string? description, string? mimeType)
    {
        Uri = uri;
        Name = name;
        Title = title;
        Description = description;
        MimeType = mimeType;
    }

    /// <summary>Gets the absolute resource URI.</summary>
    public string Uri { get; }

    /// <summary>Gets the display name, if any.</summary>
    public string? Name { get; }

    /// <summary>Gets the display title, if any.</summary>
    public string? Title { get; }

    /// <summary>Gets the description, if any.</summary>
    public string? Description { get; }

    /// <summary>Gets the MIME type, if declared.</summary>
    public string? MimeType { get; }
}
