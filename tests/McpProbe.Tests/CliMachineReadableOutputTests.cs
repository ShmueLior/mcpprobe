using System.Text.Json;
using McpProbe.Cli;
using McpProbe.Linting;
using McpProbe.Snapshots;
using McpProbe.Tests.TestSupport;
using static McpProbe.Tests.TestSupport.SchemaTools;

namespace McpProbe.Tests;

public sealed class CliMachineReadableOutputTests : IDisposable
{
    private const string UndescribedParameter = """{"type":"object","properties":{"city":{"type":"string"}}}""";

    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private string WriteSurface(string name, ToolSurface surface)
    {
        var path = _dir.File(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, surface.ToJson());
        return path;
    }

    private async Task<(int Exit, string Out, string Err)> RunAsync(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await CliApp.RunAsync(args, stdout, stderr, _dir.Path, TestContext.Current.CancellationToken);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private string LintServer() => WriteSurface("server.json", Surface(Tool("search", UndescribedParameter)));

    private (string Baseline, string Current) DiffFiles()
    {
        var baseline = WriteSurface("old.json", Surface(Tool("gone"), Tool("keep", description: "Old description for the tool.")));
        var current = WriteSurface("new.json", Surface(Tool("keep", description: "New description for the tool.")));
        return (baseline, current);
    }

    [Fact]
    public async Task Diff_FormatJson_StdoutIsOnlyJson_AndHintGoesToStderr()
    {
        var (baseline, current) = DiffFiles();

        var (exit, output, error) = await RunAsync("diff", "--baseline", baseline, "--from-file", current);

        var (jsonExit, json, jsonError) = await RunAsync("diff", "--baseline", baseline, "--from-file", current, "--format", "json");
        Assert.Equal(ExitCodes.CheckFailed, exit);
        Assert.Equal(exit, jsonExit);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("diff", doc.RootElement.GetProperty("kind").GetString());
        Assert.Equal("fail", doc.RootElement.GetProperty("result").GetString());
        Assert.DoesNotContain("If the change is intended", json, StringComparison.Ordinal);
        Assert.Contains("If the change is intended", output, StringComparison.Ordinal);
        Assert.Equal("If the change is intended, update the snapshot with 'mcpprobe snapshot' and commit it." + Environment.NewLine, jsonError);
        Assert.Equal("", error);
    }

    [Fact]
    public async Task Diff_FormatJson_NonBreakingOnly_PassesUnlessFlagged()
    {
        var baseline = WriteSurface("old.json", Surface(Tool("keep", description: "Old description for the tool.")));
        var current = WriteSurface("new.json", Surface(Tool("keep", description: "New description for the tool.")));

        var pass = await RunAsync("diff", "--baseline", baseline, "--from-file", current, "--format", "json");
        var fail = await RunAsync("diff", "--baseline", baseline, "--from-file", current, "--format", "json", "--fail-on-non-breaking");

        Assert.Equal(ExitCodes.Success, pass.Exit);
        Assert.Contains("\"result\": \"pass\"", pass.Out, StringComparison.Ordinal);
        Assert.Equal("", pass.Err);
        Assert.Equal(ExitCodes.CheckFailed, fail.Exit);
        Assert.Contains("\"result\": \"fail\"", fail.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SarifFile_LeavesStdoutAsText_AndMatchesFormatSarif()
    {
        var (baseline, current) = DiffFiles();
        var sarifPath = _dir.File("out.sarif");

        var text = await RunAsync("diff", "--baseline", baseline, "--from-file", current);
        var withFile = await RunAsync("diff", "--baseline", baseline, "--from-file", current, "--sarif", sarifPath);
        var formatSarif = await RunAsync("diff", "--baseline", baseline, "--from-file", current, "--format", "sarif");

        Assert.Equal(text, withFile);
        Assert.True(File.Exists(sarifPath));
        Assert.Equal(File.ReadAllText(sarifPath), formatSarif.Out);
        Assert.Equal(ExitCodes.CheckFailed, formatSarif.Exit);
        Assert.Contains("If the change is intended", formatSarif.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lint_FormatJson_AndSarifFile_WorkTogetherWithHtmlReport()
    {
        var server = LintServer();
        var report = _dir.File("lint.html");
        var sarif = _dir.File("lint.sarif");

        var plain = await RunAsync("lint", "--from-file", server);
        var all = await RunAsync("lint", "--from-file", server, "--format", "json", "--report", report, "--sarif", sarif);

        Assert.Equal(ExitCodes.CheckFailed, plain.Exit);
        Assert.Equal(plain.Exit, all.Exit);
        using var doc = JsonDocument.Parse(all.Out);
        Assert.Equal("lint", doc.RootElement.GetProperty("kind").GetString());
        Assert.Contains("banner fail", File.ReadAllText(report), StringComparison.Ordinal);
        using var sarifDoc = JsonDocument.Parse(File.ReadAllText(sarif));
        Assert.Equal("2.1.0", sarifDoc.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public async Task InvalidFormat_IsAUsageError_AndWritesNoFiles()
    {
        var server = LintServer();
        var sarif = _dir.File("never.sarif");
        var report = _dir.File("never.html");

        var (exit, output, error) = await RunAsync("lint", "--from-file", server, "--format", "xml", "--sarif", sarif, "--report", report);

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Equal("", output);
        Assert.NotEqual("", error);
        Assert.False(File.Exists(sarif));
        Assert.False(File.Exists(report));
    }

    [Fact]
    public async Task BlankSarifPath_IsAUsageError()
    {
        var server = LintServer();

        var (exit, _, error) = await RunAsync("lint", "--from-file", server, "--sarif", " ");

        Assert.Equal(ExitCodes.Error, exit);
        Assert.Contains("--sarif needs a file path", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Errors_WriteNoSarifFile_AndNoDocumentOnStdout()
    {
        var server = LintServer();
        var sarif = _dir.File("never.sarif");

        var missingBaseline = await RunAsync("diff", "--baseline", _dir.File("missing.json"), "--from-file", server, "--format", "json", "--sarif", sarif);
        var missingCurrent = await RunAsync("lint", "--from-file", _dir.File("missing.json"), "--format", "sarif", "--sarif", sarif);

        Assert.Equal(ExitCodes.Error, missingBaseline.Exit);
        Assert.Equal(ExitCodes.Error, missingCurrent.Exit);
        Assert.Equal("", missingBaseline.Out);
        Assert.Equal("", missingCurrent.Out);
        Assert.False(File.Exists(sarif));
    }

    [Fact]
    public async Task WriteBaseline_WithFormatJson_KeepsStdoutParseable_AndReportsPass()
    {
        var server = LintServer();
        var baseline = _dir.File("lint-baseline.json");

        var (exit, output, error) = await RunAsync("lint", "--from-file", server, "--write-baseline", baseline, "--format", "json");

        Assert.Equal(ExitCodes.Success, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal("pass", doc.RootElement.GetProperty("result").GetString());
        Assert.StartsWith("Wrote ", error, StringComparison.Ordinal);
        Assert.True(File.Exists(baseline));

        var text = await RunAsync("lint", "--from-file", server, "--write-baseline", baseline);
        Assert.Contains("Wrote ", text.Out, StringComparison.Ordinal);
        Assert.Equal("", text.Err);
    }

    [Fact]
    public async Task Cli_JsonAndSarif_MatchTheLibrary()
    {
        var (baseline, current) = DiffFiles();

        var json = await RunAsync("diff", "--baseline", baseline, "--from-file", current, "--format", "json");
        var sarif = await RunAsync("diff", "--baseline", baseline, "--from-file", current, "--format", "sarif");
        var expected = ToolSurface.Parse(File.ReadAllText(baseline));
        var actual = ToolSurface.Parse(File.ReadAllText(current));
        var diff = ToolSurfaceComparer.Compare(expected, actual);

        Assert.Equal(diff.ToJson(), json.Out);
        Assert.Equal(diff.ToSarif(SarifArtifact.Resolve(baseline, _dir.Path)), sarif.Out);

        var server = LintServer();
        var lintJson = await RunAsync("lint", "--from-file", server, "--format", "json");
        var lint = ToolLinter.Lint(ToolSurface.Parse(File.ReadAllText(server)));
        Assert.Equal(lint.ToJson(), lintJson.Out);
    }

    [Theory]
    [InlineData("snapshots/base.json", "snapshots/base.json")]
    [InlineData("base.json", "base.json")]
    public async Task DiffSarif_Artifact_IsTheBaselineRelativeToTheWorkingDirectory(string baselineName, string expected)
    {
        var baseline = WriteSurface(baselineName, Surface(Tool("gone"), Tool("keep")));
        var current = WriteSurface("new.json", Surface(Tool("keep")));

        var (_, output, _) = await RunAsync("diff", "--baseline", baseline, "--from-file", current, "--format", "sarif");

        Assert.Equal(expected, ArtifactOf(output));
    }

    [Fact]
    public async Task LintSarif_Artifact_IsFromFile_OrDefaultForALiveServerShape()
    {
        var server = WriteSurface(Path.Combine("snap", "tools.json"), Surface(Tool("search", UndescribedParameter)));

        var (_, output, _) = await RunAsync("lint", "--from-file", server, "--format", "sarif");

        Assert.Equal("snap/tools.json", ArtifactOf(output));
        Assert.Equal("mcp-tools.json", SarifArtifact.Resolve(null, _dir.Path));
    }

    [Fact]
    public void Artifact_OutsideTheWorkingDirectory_KeepsOnlyTheFileName()
    {
        var outside = Path.Combine(Path.GetTempPath(), "elsewhere", "mcp-tools.json");

        var artifact = SarifArtifact.Resolve(outside, _dir.Path);

        Assert.Equal("mcp-tools.json", artifact);
        Assert.DoesNotContain("/", artifact, StringComparison.Ordinal);
    }

    private static string? ArtifactOf(string sarif)
    {
        using var doc = JsonDocument.Parse(sarif);
        return doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0]
            .GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString();
    }
}
