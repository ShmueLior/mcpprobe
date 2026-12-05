using McpProbe;
using McpProbe.Assertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NUnit.Framework;

namespace NUnitSmoke;

[McpServerToolType]
public sealed class EchoTool
{
    [McpServerTool(Name = "echo")]
    [System.ComponentModel.Description("Echoes the input back.")]
    public static string Echo([System.ComponentModel.Description("Text to echo.")] string text) => text;
}

[TestFixture]
public class SmokeTests
{
    [Test]
    public async Task Echo_tool_round_trips()
    {
        await using var probe = await McpProbeHost.StartAsync(
            mcp => mcp.WithTools<EchoTool>(),
            TestContext.CurrentContext.CancellationToken);

        var tools = await probe.Client.ListToolsAsync(cancellationToken: TestContext.CurrentContext.CancellationToken);
        McpAssert.That(tools).ContainsTool("echo");

        var result = await probe.Client.CallToolAsync(
            "echo",
            new Dictionary<string, object?> { ["text"] = "hello" },
            cancellationToken: TestContext.CurrentContext.CancellationToken);
        McpAssert.That(result).Succeeded().HasTextContent("hello");
    }

    [Test]
    public void Failure_throws_McpProbeAssertionException()
    {
        var ex = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(Array.Empty<Tool>()).ContainsTool("missing"));
        Assert.That(ex, Is.Not.Null);
    }
}
