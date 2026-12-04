using System.Collections.ObjectModel;

namespace McpProbe.Snapshots;

/// <summary>
/// One icon a tool declares in <c>tools/list</c>.
/// </summary>
public sealed class IconContract : IEquatable<IconContract>
{
    /// <summary>Creates an icon contract.</summary>
    /// <param name="source">The icon URI (<c>src</c>): an HTTP(S) URL or a <c>data:</c> URI.</param>
    /// <param name="mimeType">Optional MIME type.</param>
    /// <param name="sizes">Optional sizes such as <c>48x48</c> or <c>any</c>. An empty list is stored as unset.</param>
    /// <param name="theme">Optional theme, <c>light</c> or <c>dark</c>.</param>
    public IconContract(string source, string? mimeType = null, IReadOnlyList<string>? sizes = null, string? theme = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        Source = source;
        MimeType = mimeType;
        Sizes = CopySizes(sizes);
        Theme = theme;
    }

    /// <summary>Gets the icon URI (<c>src</c>).</summary>
    public string Source { get; }

    /// <summary>Gets the MIME type, if any.</summary>
    public string? MimeType { get; }

    /// <summary>Gets the sizes, if any. Null when unset or empty.</summary>
    public IReadOnlyList<string>? Sizes { get; }

    /// <summary>Gets the theme, if any.</summary>
    public string? Theme { get; }

    /// <inheritdoc />
    public bool Equals(IconContract? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return string.Equals(Source, other.Source, StringComparison.Ordinal) &&
            string.Equals(MimeType, other.MimeType, StringComparison.Ordinal) &&
            string.Equals(Theme, other.Theme, StringComparison.Ordinal) &&
            SizesEqual(Sizes, other.Sizes);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as IconContract);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Source, StringComparer.Ordinal);
        hash.Add(MimeType, StringComparer.Ordinal);
        hash.Add(Theme, StringComparer.Ordinal);
        if (Sizes is not null)
        {
            foreach (var size in Sizes)
            {
                hash.Add(size, StringComparer.Ordinal);
            }
        }

        return hash.ToHashCode();
    }

    internal static bool ListsEqual(IReadOnlyList<IconContract>? left, IReadOnlyList<IconContract>? right)
    {
        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (var i = 0; i < leftCount; i++)
        {
            if (!left![i].Equals(right![i]))
            {
                return false;
            }
        }

        return true;
    }

    private static ReadOnlyCollection<string>? CopySizes(IReadOnlyList<string>? sizes)
    {
        if (sizes is null || sizes.Count == 0)
        {
            return null;
        }

        return Array.AsReadOnly(sizes.ToArray());
    }

    private static bool SizesEqual(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (var i = 0; i < leftCount; i++)
        {
            if (!string.Equals(left![i], right![i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
