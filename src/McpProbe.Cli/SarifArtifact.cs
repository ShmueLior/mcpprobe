namespace McpProbe.Cli;

/// <summary>
/// Picks the file a SARIF result points at and makes it relative to the working directory, so GitHub code scanning
/// can match it to a file in the repository.
/// </summary>
internal static class SarifArtifact
{
    /// <summary>
    /// For <c>diff</c>, the baseline snapshot; for <c>lint</c>, the <c>--from-file</c> snapshot. Null (a live server)
    /// gives <c>mcp-tools.json</c>. A path under the working directory becomes relative with forward slashes; a path
    /// outside it keeps only its file name.
    /// </summary>
    public static string Resolve(string? path, string? workingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "mcp-tools.json";
        }

        try
        {
            var root = Path.GetFullPath(workingDirectory ?? Directory.GetCurrentDirectory());
            var full = Path.GetFullPath(path, root);
            var relative = Path.GetRelativePath(root, full);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith("../", StringComparison.Ordinal))
            {
                var name = Path.GetFileName(full);
                return name.Length == 0 ? "mcp-tools.json" : name;
            }

            return relative.Replace('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return "mcp-tools.json";
        }
    }
}
