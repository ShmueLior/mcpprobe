using System.Diagnostics;

namespace McpProbe.Cli;

/// <summary>Launches the official conformance runner and returns its exit code. Test seam for <see cref="CliApp"/>; the real implementation is <see cref="ConformRunner.RunOfficialAsync"/>.</summary>
internal delegate Task<int> ConformRunnerLauncher(Uri serverUrl, string workingDirectory, CancellationToken cancellationToken);

/// <summary>
/// Spawns the official MCP conformance runner (<c>npx &lt;pinned package&gt; server --url ...</c>) and locates the
/// <c>checks.json</c> it wrote. McpProbe never reimplements the suite itself; this only shells out to it.
/// </summary>
internal static class ConformRunner
{
    /// <summary>The exact npm version pinned for the official runner. Never "latest"; bumping this is a later, separately reviewed change.</summary>
    public const string PinnedVersion = "0.1.16";

    public const string PackageName = "@modelcontextprotocol/conformance";

    public const string PinnedPackage = PackageName + "@" + PinnedVersion;

    /// <summary>
    /// Runs <c>npx -y &lt;PinnedPackage&gt; server --url &lt;serverUrl&gt;</c> with <paramref name="workingDirectory"/>
    /// as its current directory, and returns its exit code. The runner's own stdout/stderr stream straight to the
    /// console. Throws <see cref="FileNotFoundException"/> when Node/npx isn't on PATH.
    /// </summary>
    public static async Task<int> RunOfficialAsync(Uri serverUrl, string workingDirectory, CancellationToken cancellationToken)
    {
        var npx = FindNpx() ?? throw new FileNotFoundException(
            $"npx not found on PATH. mcpprobe conform requires Node.js with npx on PATH to run {PinnedPackage}.");

        var startInfo = new ProcessStartInfo { WorkingDirectory = workingDirectory, UseShellExecute = false };
        if (OperatingSystem.IsWindows())
        {
            // npx on Windows is a .cmd shim; Process.Start can't launch one directly without UseShellExecute, so go through cmd.exe.
            startInfo.FileName = "cmd.exe";
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add(npx);
        }
        else
        {
            startInfo.FileName = npx;
        }

        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add(PinnedPackage);
        startInfo.ArgumentList.Add("server");
        startInfo.ArgumentList.Add("--url");
        startInfo.ArgumentList.Add(serverUrl.ToString());

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is not FileNotFoundException)
        {
            throw new IOException($"Failed to start {PinnedPackage} ({ex.Message.TrimEnd('.')}).", ex);
        }

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return process.ExitCode;
    }

    /// <summary>
    /// Finds the <c>checks.json</c> the official runner wrote under <c>results/server-*/</c> in
    /// <paramref name="workingDirectory"/>, or null if this run didn't produce one. The directory is fresh for
    /// every run, so more than one match is unexpected; the most recently written file wins.
    /// </summary>
    public static string? FindChecksJson(string workingDirectory)
    {
        var resultsDir = Path.Combine(workingDirectory, "results");
        if (!Directory.Exists(resultsDir))
        {
            return null;
        }

        return Directory.EnumerateDirectories(resultsDir, "server-*")
            .SelectMany(dir => Directory.EnumerateFiles(dir, "checks.json"))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static readonly string[] WindowsExecutableExtensions = [".cmd", ".exe", ".bat"];

    /// <summary>
    /// Searches PATH for npx, the same extensions a Windows shell would try. .NET's <see cref="Process"/> doesn't
    /// apply PATHEXT resolution on its own, so a plain "npx" filename alone would never be found there.
    /// </summary>
    /// <param name="pathOverride">Search this instead of the process's own PATH. Test seam only.</param>
    public static string? FindNpx(string? pathOverride = null)
    {
        var path = pathOverride ?? Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (var directory in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            if (OperatingSystem.IsWindows())
            {
                foreach (var extension in WindowsExecutableExtensions)
                {
                    var candidate = Path.Combine(directory, "npx" + extension);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            else
            {
                var candidate = Path.Combine(directory, "npx");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}

/// <summary>A fresh directory the official runner is launched from, so its own <c>results/</c> folder never lands in the user's working directory.</summary>
internal sealed class ConformWorkingDirectory : IDisposable
{
    public ConformWorkingDirectory() =>
        Directory.CreateDirectory(Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mcpprobe-conform", Guid.NewGuid().ToString("N")));

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort.
        }
    }
}
