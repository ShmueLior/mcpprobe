using System.Reflection;

namespace McpProbe.Internal;

/// <summary>The McpProbe package version, without the <c>+sha</c> build metadata, so machine-readable output stays stable across commits.</summary>
internal static class ProductVersion
{
    public static string Value { get; } = Read();

    private static string Read()
    {
        var assembly = typeof(ProductVersion).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(informational))
        {
            return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? informational : informational[..plus];
    }
}
