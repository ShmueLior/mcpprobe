using System.Text.Json;
using McpProbe.Assertions;
using McpProbe.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpProbe.Tests;

public sealed class ElicitationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<McpProbeHost> StartAsync(McpProbeHostOptions? options = null) =>
        McpProbeHost.StartAsync(
            mcp => mcp.WithTools<ElicitingTools>().WithPrompts<ElicitingPrompts>(),
            options ?? new McpProbeHostOptions { EnableElicitation = true },
            Ct);

    private static async Task<CallToolResult> CallAsync(McpProbeHost probe, string tool, Dictionary<string, object?>? args = null) =>
        await probe.Client.CallToolAsync(tool, args, cancellationToken: Ct);

    [Fact]
    public async Task Accept_ValuesReachTool_ResultAssertionsApply()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada", ["guests"] = 2 });

        var result = await CallAsync(probe, "book_table");

        McpAssert.That(result).Succeeded().HasTextContent("Table booked for Ada for 2 guests.");
    }

    [Fact]
    public async Task Decline_ToolSeesDecline()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Decline();

        var result = await CallAsync(probe, "book_table");

        McpAssert.That(result).Succeeded().HasTextContent("The booking was declined.");
    }

    [Fact]
    public async Task Cancel_ToolSeesCancel()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Cancel();

        var result = await CallAsync(probe, "book_table");

        McpAssert.That(result).Succeeded().HasTextContent("The booking was cancelled.");
    }

    [Fact]
    public async Task Prompt_Elicits_GetPromptResultAssertionsApply()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Mona" });

        var result = await probe.Client.GetPromptAsync("plan_trip", cancellationToken: Ct);

        McpAssert.That(result).HasTextContent("Table booked for Mona", Role.User);
        McpAssert.That(probe.Elicitation).Elicited().HasMessage("booking");
    }

    [Fact]
    public async Task MultipleElicitations_AnsweredInOrder()
    {
        await using var probe = await StartAsync();
        probe.Elicitation
            .Accept(new Dictionary<string, object?> { ["name"] = "First" })
            .Accept(new Dictionary<string, object?> { ["name"] = "Second" });

        var first = await CallAsync(probe, "book_table");
        var second = await CallAsync(probe, "book_table");

        McpAssert.That(first).HasTextContent("Table booked for First");
        McpAssert.That(second).HasTextContent("Table booked for Second");
        Assert.Equal(2, probe.Elicitation.Exchanges.Count);
    }

    [Fact]
    public async Task RespondWith_CallbackSeesRequest()
    {
        await using var probe = await StartAsync();
        string? seenMessage = null;
        probe.Elicitation.RespondWith(request =>
        {
            seenMessage = request.Message;
            return new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["name"] = JsonSerializer.SerializeToElement("Callback") } };
        });

        var result = await CallAsync(probe, "book_table");

        McpAssert.That(result).HasTextContent("Callback");
        Assert.Equal("Enter the details for your table booking.", seenMessage);
    }

    [Fact]
    public async Task Elicited_FailsWhenNoRequest_SaysExpectedFoundFix()
    {
        await using var probe = await StartAsync();

        var failure = Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(probe.Elicitation).Elicited());

        Assert.Contains("Expected an elicitation request", failure.Message, StringComparison.Ordinal);
        Assert.Contains("probe.Elicitation.Accept/Decline/Cancel", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Elicited_TimesMismatch_Fails()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        await CallAsync(probe, "book_table");

        var failure = Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(probe.Elicitation).Elicited(2));

        Assert.Contains("Expected 2 elicitation request", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DidNotElicit_PassesForPlainTool()
    {
        await using var probe = await StartAsync();

        McpAssert.That(probe.Elicitation).DidNotElicit();
    }

    [Fact]
    public async Task DidNotElicit_FailsAndQuotesMessage()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        await CallAsync(probe, "book_table");

        var failure = Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(probe.Elicitation).DidNotElicit());

        Assert.Contains("1 happened", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Enter the details for your table booking.", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasMessage_FailsShowingActualMessage()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        await CallAsync(probe, "book_table");

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Elicitation).Elicited().HasMessage("totally different text"));

        Assert.Contains("Enter the details for your table booking.", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasField_ChecksTypeAndRequired()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        await CallAsync(probe, "book_table");

        McpAssert.That(probe.Elicitation).Elicited()
            .HasField("name", "string", required: true)
            .HasField("guests", "number", required: false);
    }

    [Fact]
    public async Task HasField_FailsListingFields()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        await CallAsync(probe, "book_table");

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Elicitation).Elicited().HasField("missing"));

        Assert.Contains("'name'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("'guests'", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasNoField_Fails()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        await CallAsync(probe, "book_table");

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Elicitation).Elicited().HasNoField("name"));

        Assert.Contains("'name'", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IsUrlMode_And_IsFormMode()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept();
        await CallAsync(probe, "open_portal");

        McpAssert.That(probe.Elicitation).Elicited().IsUrlMode("example.com/portal");

        probe.Elicitation.Reset();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        await CallAsync(probe, "book_table");

        McpAssert.That(probe.Elicitation).Elicited().IsFormMode();
    }

    [Fact]
    public async Task UnscriptedElicitation_ToolErrorSaysHowToQueue()
    {
        await using var probe = await StartAsync();

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => CallAsync(probe, "book_table"));

        Assert.Contains("probe.Elicitation.Accept/Decline/Cancel", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ElicitationNotEnabled_PropertyThrows_ServerSeesNoCapability()
    {
        await using var probe = await StartAsync(new McpProbeHostOptions());

        var failure = Assert.Throws<InvalidOperationException>(() => probe.Elicitation);
        Assert.Contains("EnableElicitation", failure.Message, StringComparison.Ordinal);

        var result = await CallAsync(probe, "book_table");
        McpAssert.That(result).Failed();
    }

    [Fact]
    public async Task OwnHandlerPlusEnable_Throws()
    {
        var options = new McpProbeHostOptions
        {
            EnableElicitation = true,
            ClientOptions = new McpClientOptions
            {
                Handlers = new McpClientHandlers
                {
                    ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult { Action = "cancel" }),
                },
            },
        };

        await Assert.ThrowsAsync<ArgumentException>(() => StartAsync(options));
    }

    [Fact]
    public async Task Reset_ClearsExchangesAndQueue()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        await CallAsync(probe, "book_table");
        Assert.Single(probe.Elicitation.Exchanges);

        probe.Elicitation.Reset();

        Assert.Empty(probe.Elicitation.Exchanges);
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => CallAsync(probe, "book_table"));
        Assert.Contains("probe.Elicitation.Accept/Decline/Cancel", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accept_NullValues_Throws()
    {
        await using var probe = await StartAsync();

        Assert.Throws<ArgumentNullException>(() => probe.Elicitation.Accept((IReadOnlyDictionary<string, object?>)null!));
        Assert.Throws<ArgumentNullException>(() => probe.Elicitation.Accept((IReadOnlyDictionary<string, JsonElement>)null!));
    }

    [Fact]
    public async Task RespondWith_Null_Throws()
    {
        await using var probe = await StartAsync();

        Assert.Throws<ArgumentNullException>(() => probe.Elicitation.RespondWith(null!));
    }

    [Fact]
    public async Task HasField_NullName_Throws()
    {
        await using var probe = await StartAsync();
        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        await CallAsync(probe, "book_table");

        Assert.Throws<ArgumentNullException>(() => McpAssert.That(probe.Elicitation).Elicited().HasField(null!));
        Assert.Throws<ArgumentNullException>(() => McpAssert.That(probe.Elicitation).Elicited().HasNoField(null!));
    }

    [Fact]
    public void McpAssertThat_NullScript_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => McpAssert.That((ElicitationScript)null!));
    }
}
