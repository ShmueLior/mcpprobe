namespace McpProbe.Snapshots;

/// <summary>
/// The model-facing contract of one prompt: what a client sees in <c>prompts/list</c>.
/// </summary>
public sealed class PromptContract
{
    internal PromptContract(string name, string? title, string? description, IReadOnlyList<PromptArgumentContract>? arguments)
    {
        Name = name;
        Title = title;
        Description = description;
        Arguments = arguments is { Count: > 0 } ? arguments : null;
    }

    /// <summary>Gets the prompt name.</summary>
    public string Name { get; }

    /// <summary>Gets the display title, if any.</summary>
    public string? Title { get; }

    /// <summary>Gets the description, if any.</summary>
    public string? Description { get; }

    /// <summary>Gets the prompt's arguments, in server order, if it declares any.</summary>
    public IReadOnlyList<PromptArgumentContract>? Arguments { get; }
}

/// <summary>One argument a prompt accepts.</summary>
/// <param name="Name">The argument name.</param>
/// <param name="Description">The description, if any.</param>
/// <param name="Required">Whether the argument must be provided when requesting the prompt.</param>
public sealed record PromptArgumentContract(string Name, string? Description, bool Required);
