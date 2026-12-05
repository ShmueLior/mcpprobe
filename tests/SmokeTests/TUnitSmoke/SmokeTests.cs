using McpProbe;
using McpProbe.Assertions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TUnit.Assertions;

namespace TUnitSmoke;

[McpServerToolType]
public sealed class EchoTool
{
    [McpServerTool(Name = "echo")]
    [System.ComponentModel.Description("Echoes the input back.")]
    public static string Echo([System.ComponentModel.Description("Text to echo.")] string text) => text;
}

public class SmokeTests
{
    [Test]
    public async Task Echo_tool_round_trips()
    {
        await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithTools<EchoTool>());

        var tools = await probe.Client.ListToolsAsync();
        McpAssert.That(tools).ContainsTool("echo");

        var result = await probe.Client.CallToolAsync(
            "echo",
            new Dictionary<string, object?> { ["text"] = "hello" });
        McpAssert.That(result).Succeeded().HasTextContent("hello");
    }

    [Test]
    public void Failure_throws_McpProbeAssertionException()
    {
        Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(Array.Empty<Tool>()).ContainsTool("missing"));
    }
}
