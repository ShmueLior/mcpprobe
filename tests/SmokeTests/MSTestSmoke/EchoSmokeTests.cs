using McpProbe;
using McpProbe.Assertions;
using Microsoft.Extensions.DependencyInjection; // WithTools<T>()
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace MSTestSmoke;

[McpServerToolType]
public sealed class EchoTool
{
    [McpServerTool(Name = "echo")]
    [System.ComponentModel.Description("Echoes the input back.")]
    public static string Echo([System.ComponentModel.Description("Text to echo.")] string text) => text;
}

[TestClass]
public class SmokeTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task Echo_tool_round_trips()
    {
        await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithTools<EchoTool>());

        var tools = await probe.Client.ListToolsAsync(cancellationToken: TestContext.CancellationToken);
        McpAssert.That(tools).ContainsTool("echo");

        var result = await probe.Client.CallToolAsync(
            "echo",
            new Dictionary<string, object?> { ["text"] = "hello" },
            cancellationToken: TestContext.CancellationToken);
        McpAssert.That(result).Succeeded().HasTextContent("hello");
    }

    [TestMethod]
    public void Failure_throws_McpProbeAssertionException()
    {
        Assert.ThrowsExactly<McpProbeAssertionException>(() =>
        {
            McpAssert.That(Array.Empty<Tool>()).ContainsTool("missing");
        });
    }
}
