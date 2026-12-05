using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpProbe.Tests.TestSupport;

[McpServerToolType]
public sealed class ElicitingTools
{
    [McpServerTool(Name = "book_table")]
    [Description("Asks the user for a booking name and guest count, then reports the outcome.")]
    public static async Task<string> BookTable(McpServer server, CancellationToken cancellationToken)
    {
        var result = await server.ElicitAsync(BookingRequest(), cancellationToken);
        return BookingOutcome(result);
    }

    [McpServerTool(Name = "open_portal")]
    [Description("Asks the user to finish a step in a browser at a portal URL, then reports the outcome.")]
    public static async Task<string> OpenPortal(McpServer server, CancellationToken cancellationToken)
    {
        var result = await server.ElicitAsync(new ElicitRequestParams
        {
            Mode = "url",
            ElicitationId = Guid.NewGuid().ToString("N"),
            Url = "https://example.com/portal/verify",
            Message = "Open the portal to finish verifying your account.",
        }, cancellationToken);

        return result.Action switch
        {
            "accept" => "Portal step completed.",
            "decline" => "Portal step declined.",
            _ => "Portal step cancelled.",
        };
    }

    internal static ElicitRequestParams BookingRequest() => new()
    {
        Mode = "form",
        Message = "Enter the details for your table booking.",
        RequestedSchema = new ElicitRequestParams.RequestSchema
        {
            Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
            {
                ["name"] = new ElicitRequestParams.StringSchema
                {
                    Title = "Name",
                    Description = "The name to book the table under.",
                },
                ["guests"] = new ElicitRequestParams.NumberSchema
                {
                    Title = "Guests",
                    Description = "How many guests are coming.",
                },
            },
            Required = ["name"],
        },
    };

    internal static string BookingOutcome(ElicitResult result) => result.Action switch
    {
        "accept" => $"Table booked for {Field(result, "name")}{GuestsSuffix(result)}.",
        "decline" => "The booking was declined.",
        _ => "The booking was cancelled.",
    };

    private static string Field(ElicitResult result, string key) =>
        result.Content is not null && result.Content.TryGetValue(key, out var value) ? value.GetString() ?? string.Empty : string.Empty;

    private static string GuestsSuffix(ElicitResult result)
    {
        if (result.Content is null || !result.Content.TryGetValue("guests", out var guests))
        {
            return string.Empty;
        }

        return guests.ValueKind == JsonValueKind.Number ? $" for {guests.GetRawText()} guests" : string.Empty;
    }
}

[McpServerPromptType]
public sealed class ElicitingPrompts
{
    [McpServerPrompt(Name = "plan_trip"), Description("Asks the user for a booking, then returns a trip-planning prompt.")]
    public static async Task<IEnumerable<ChatMessage>> PlanTrip(McpServer server, CancellationToken cancellationToken)
    {
        var result = await server.ElicitAsync(ElicitingTools.BookingRequest(), cancellationToken);
        return [new ChatMessage(ChatRole.User, $"Plan a trip. Restaurant status: {ElicitingTools.BookingOutcome(result)}")];
    }
}
