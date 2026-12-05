using System.ComponentModel;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

#pragma warning disable MCP9005 // Sampling is deprecated by MCP spec 2026-07-28 (SEP-2577); McpProbe still supports it.

namespace McpProbe.Tests.TestSupport;

[McpServerToolType]
public sealed class SamplingTools
{
    [McpServerTool(Name = "summarize")]
    [Description("Asks the model to summarize some text, then reports the summary.")]
    public static async Task<string> Summarize(McpServer server, string text, CancellationToken cancellationToken)
    {
        var result = await server.SampleAsync(SummarizeRequest(text), cancellationToken);
        return $"Summary: {FirstText(result)}";
    }

    [McpServerTool(Name = "two_step")]
    [Description("Samples twice and reports both responses.")]
    public static async Task<string> TwoStep(McpServer server, CancellationToken cancellationToken)
    {
        var first = await server.SampleAsync(SimpleRequest("First question."), cancellationToken);
        var second = await server.SampleAsync(SimpleRequest("Second question."), cancellationToken);
        return $"{FirstText(first)}; {FirstText(second)}";
    }

    [McpServerTool(Name = "bare_sample")]
    [Description("Samples with no system prompt, stop sequences or model preferences, then reports the response.")]
    public static async Task<string> BareSample(McpServer server, CancellationToken cancellationToken)
    {
        var result = await server.SampleAsync(SimpleRequest("Bare question."), cancellationToken);
        return $"Bare: {FirstText(result)}";
    }

    [McpServerTool(Name = "ping")]
    [Description("Returns a static string without sampling.")]
    public static string Ping() => "pong";

    internal static CreateMessageRequestParams SummarizeRequest(string text) => new()
    {
        Messages =
        [
            new SamplingMessage
            {
                Role = Role.User,
                Content = [new TextContentBlock { Text = $"Summarize: {text}" }],
            },
        ],
        SystemPrompt = "You are terse.",
        MaxTokens = 100,
        Temperature = 0.2f,
        StopSequences = ["END"],
        ModelPreferences = new ModelPreferences { Hints = [new ModelHint { Name = "claude" }] },
    };

    internal static CreateMessageRequestParams SimpleRequest(string text) => new()
    {
        Messages =
        [
            new SamplingMessage
            {
                Role = Role.User,
                Content = [new TextContentBlock { Text = text }],
            },
        ],
        MaxTokens = 50,
    };

    internal static string FirstText(CreateMessageResult result) =>
        result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? string.Empty;
}

[McpServerPromptType]
public sealed class SamplingPrompts
{
    [McpServerPrompt(Name = "draft_email"), Description("Samples once, then returns an email-drafting prompt.")]
    public static async Task<IEnumerable<ChatMessage>> DraftEmail(McpServer server, CancellationToken cancellationToken)
    {
        var result = await server.SampleAsync(SamplingTools.SimpleRequest("Draft an email."), cancellationToken);
        return [new ChatMessage(ChatRole.User, $"Draft email. Model said: {SamplingTools.FirstText(result)}")];
    }
}

#pragma warning restore MCP9005
