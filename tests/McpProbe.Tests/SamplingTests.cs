using System.Reflection;
using McpProbe.Assertions;
using McpProbe.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

#pragma warning disable MCP9005 // Sampling is deprecated by MCP spec 2026-07-28 (SEP-2577); McpProbe still supports it.

namespace McpProbe.Tests;

public sealed class SamplingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<McpProbeHost> StartAsync(McpProbeHostOptions? options = null) =>
        McpProbeHost.StartAsync(
            mcp => mcp.WithTools<SamplingTools>().WithPrompts<SamplingPrompts>(),
            options ?? new McpProbeHostOptions { EnableSampling = true },
            Ct);

    private static async Task<CallToolResult> CallAsync(McpProbeHost probe, string tool, Dictionary<string, object?>? args = null) =>
        await probe.Client.CallToolAsync(tool, args, cancellationToken: Ct);

    [Fact]
    public async Task Respond_TextReachesTool_ResultAssertionsApply()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");

        var result = await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        McpAssert.That(result).Succeeded().HasTextContent("Short summary.");
    }

    [Fact]
    public async Task Respond_CreateMessageResult_PassesThroughModelAndStopReason()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond(new CreateMessageResult
        {
            Role = Role.Assistant,
            Content = [new TextContentBlock { Text = "Custom text." }],
            Model = "custom-model",
            StopReason = "maxTokens",
        });

        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        Assert.Equal("custom-model", probe.Sampling.Exchanges[0].Response!.Model);
        Assert.Equal("maxTokens", probe.Sampling.Exchanges[0].Response!.StopReason);
    }

    [Fact]
    public async Task Reject_ThrowsOnCallingClient_RecordedAsError()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Reject("nope");

        var ex = await Assert.ThrowsAsync<McpProtocolException>(
            () => CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" }));
        Assert.Equal("nope", ex.Message);

        Assert.Single(probe.Sampling.Exchanges);
        Assert.Null(probe.Sampling.Exchanges[0].Response);
        var error = Assert.IsType<McpProtocolException>(probe.Sampling.Exchanges[0].Error);
        Assert.Equal("nope", error.Message);
    }

    [Fact]
    public async Task Cancel_ThrowsOnCallingClient_RecordedAsError()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" }));

        Assert.Single(probe.Sampling.Exchanges);
        Assert.Null(probe.Sampling.Exchanges[0].Response);
        Assert.IsAssignableFrom<OperationCanceledException>(probe.Sampling.Exchanges[0].Error);
    }

    [Fact]
    public async Task Prompt_Samples_GetPromptResultAssertionsApply()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Mocked email body.");

        var result = await probe.Client.GetPromptAsync("draft_email", cancellationToken: Ct);

        McpAssert.That(result).HasTextContent("Mocked email body.", Role.User);
    }

    [Fact]
    public async Task MultipleSamplings_AnsweredInOrder()
    {
        await using var probe = await StartAsync();
        probe.Sampling
            .Respond("First answer.")
            .Respond("Second answer.");

        var result = await CallAsync(probe, "two_step");

        McpAssert.That(result).Succeeded().HasTextContent("First answer.").HasTextContent("Second answer.");
        Assert.Equal(2, probe.Sampling.Exchanges.Count);
    }

    [Fact]
    public async Task RespondWith_CallbackSeesRequest()
    {
        await using var probe = await StartAsync();
        string? seenSystemPrompt = null;
        probe.Sampling.RespondWith(request =>
        {
            seenSystemPrompt = request.SystemPrompt;
            return new CreateMessageResult
            {
                Role = Role.Assistant,
                Content = [new TextContentBlock { Text = "Callback answer." }],
                Model = "callback-model",
            };
        });

        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        Assert.Equal("You are terse.", seenSystemPrompt);
    }

    [Fact]
    public async Task RespondWith_CallbackThrows_RecordedAsError()
    {
        await using var probe = await StartAsync();
        probe.Sampling.RespondWith(_ => throw new InvalidOperationException("boom"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" }));
        Assert.Equal("boom", ex.Message);

        Assert.Single(probe.Sampling.Exchanges);
        Assert.Null(probe.Sampling.Exchanges[0].Response);
        Assert.IsType<InvalidOperationException>(probe.Sampling.Exchanges[0].Error);
    }

    [Fact]
    public async Task Sampled_ChecksMessagesSystemPromptAndParameters()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        McpAssert.That(probe.Sampling).Sampled()
            .HasMessage("Summarize")
            .HasSystemPrompt("terse")
            .HasMaxTokens(100)
            .HasTemperature(0.2f)
            .HasModelHint("claude")
            .HasStopSequence("END");
    }

    [Fact]
    public async Task DidNotSample_PassesForPlainTool()
    {
        await using var probe = await StartAsync();

        McpAssert.That(probe.Sampling).DidNotSample();
    }

    [Fact]
    public async Task Sampled_FailsWhenNoRequest_SaysExpectedFoundFix()
    {
        await using var probe = await StartAsync();

        var failure = Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(probe.Sampling).Sampled());

        Assert.Contains("Expected a sampling request", failure.Message, StringComparison.Ordinal);
        Assert.Contains("probe.Sampling.Respond/Reject/Cancel", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sampled_TimesMismatch_Fails()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        var failure = Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(probe.Sampling).Sampled(2));

        Assert.Contains("Expected 2 sampling request", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DidNotSample_FailsAndQuotesFirstMessage()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        var failure = Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(probe.Sampling).DidNotSample());

        Assert.Contains("1 happened", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Summarize: a long story", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasMessage_FailsListingActualMessages()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Sampling).Sampled().HasMessage("totally different text"));

        Assert.Contains("Summarize: a long story", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasSystemPrompt_FailsShowingActual()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Sampling).Sampled().HasSystemPrompt("totally different"));

        Assert.Contains("You are terse.", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasSystemPrompt_FailsWhenNone()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Bare answer.");
        await CallAsync(probe, "bare_sample");

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Sampling).Sampled().HasSystemPrompt());

        Assert.Contains("it has none", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasMaxTokens_Fails()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Sampling).Sampled().HasMaxTokens(999));

        Assert.Contains("999", failure.Message, StringComparison.Ordinal);
        Assert.Contains("100", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasTemperature_Fails()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Sampling).Sampled().HasTemperature(0.9f));

        Assert.Contains("0.9", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasModelHint_FailsListingHints()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Sampling).Sampled().HasModelHint("gpt"));

        Assert.Contains("'claude'", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HasStopSequence_Fails()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        var failure = Assert.Throws<McpProbeAssertionException>(() =>
            McpAssert.That(probe.Sampling).Sampled().HasStopSequence("STOP"));

        Assert.Contains("END", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Request_IndexOutOfRange_Fails()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(probe.Sampling).Request(-1));
        Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(probe.Sampling).Request(1));
    }

    [Fact]
    public async Task UnscriptedSampling_ToolErrorSaysHowToQueue()
    {
        await using var probe = await StartAsync();

        var ex = await Assert.ThrowsAnyAsync<Exception>(
            () => CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" }));

        Assert.Contains("probe.Sampling.Respond/Reject/Cancel", ex.Message, StringComparison.Ordinal);
        Assert.Empty(probe.Sampling.Exchanges);
    }

    [Fact]
    public async Task SamplingNotEnabled_PropertyThrows()
    {
        await using var probe = await StartAsync(new McpProbeHostOptions());

        var failure = Assert.Throws<InvalidOperationException>(() => probe.Sampling);
        Assert.Contains("EnableSampling", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OwnHandlerPlusEnable_Throws()
    {
        var options = new McpProbeHostOptions
        {
            EnableSampling = true,
            ClientOptions = new McpClientOptions
            {
                Handlers = new McpClientHandlers
                {
                    SamplingHandler = (_, _, _) => ValueTask.FromResult(new CreateMessageResult
                    {
                        Role = Role.Assistant,
                        Content = [new TextContentBlock { Text = "n/a" }],
                        Model = "n/a",
                    }),
                },
            },
        };

        await Assert.ThrowsAsync<ArgumentException>(() => StartAsync(options));
    }

    [Fact]
    public async Task OwnHandlerWithoutEnable_StillUsed()
    {
        var options = new McpProbeHostOptions
        {
            EnableSampling = false,
            ClientOptions = new McpClientOptions
            {
                Handlers = new McpClientHandlers
                {
                    SamplingHandler = (_, _, _) => ValueTask.FromResult(new CreateMessageResult
                    {
                        Role = Role.Assistant,
                        Content = [new TextContentBlock { Text = "Own handler answer." }],
                        Model = "own-model",
                    }),
                },
                Capabilities = new ClientCapabilities { Sampling = new SamplingCapability() },
            },
        };

        await using var probe = await StartAsync(options);

        var result = await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        McpAssert.That(result).Succeeded().HasTextContent("Own handler answer.");
    }

    [Fact]
    public async Task EnableBothElicitationAndSampling_BothHandlersInstalled()
    {
        var options = new McpProbeHostOptions { EnableElicitation = true, EnableSampling = true };
        await using var probe = await McpProbeHost.StartAsync(
            mcp => mcp.WithTools<TestSupport.ElicitingTools>().WithTools<SamplingTools>(),
            options,
            Ct);

        probe.Elicitation.Accept(new Dictionary<string, object?> { ["name"] = "Ada" });
        probe.Sampling.Respond("Short summary.");

        var elicitResult = await CallAsync(probe, "book_table");
        var sampleResult = await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        McpAssert.That(elicitResult).Succeeded().HasTextContent("Table booked for Ada");
        McpAssert.That(sampleResult).Succeeded().HasTextContent("Short summary.");
    }

    [Fact]
    public async Task Reset_ClearsExchangesAndQueue()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");

        probe.Sampling.Reset();

        Assert.Empty(probe.Sampling.Exchanges);
        var ex = await Assert.ThrowsAnyAsync<Exception>(
            () => CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" }));
        Assert.Contains("probe.Sampling.Respond/Reject/Cancel", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Respond_EmptyText_Allowed()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond(string.Empty);

        var result = await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        McpAssert.That(result).Succeeded();
    }

    [Fact]
    public async Task Respond_NullText_Throws()
    {
        await using var probe = await StartAsync();

        Assert.Throws<ArgumentNullException>(() => probe.Sampling.Respond((string)null!));
    }

    [Fact]
    public async Task Respond_NullResult_Throws()
    {
        await using var probe = await StartAsync();

        Assert.Throws<ArgumentNullException>(() => probe.Sampling.Respond((CreateMessageResult)null!));
    }

    [Fact]
    public async Task RespondWith_Null_Throws()
    {
        await using var probe = await StartAsync();

        Assert.Throws<ArgumentNullException>(() => probe.Sampling.RespondWith(null!));
    }

    [Fact]
    public async Task HasModelHint_NullName_Throws()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        Assert.Throws<ArgumentNullException>(() => McpAssert.That(probe.Sampling).Sampled().HasModelHint(null!));
    }

    [Fact]
    public async Task HasStopSequence_NullSequence_Throws()
    {
        await using var probe = await StartAsync();
        probe.Sampling.Respond("Short summary.");
        await CallAsync(probe, "summarize", new Dictionary<string, object?> { ["text"] = "a long story" });

        Assert.Throws<ArgumentNullException>(() => McpAssert.That(probe.Sampling).Sampled().HasStopSequence(null!));
    }

    [Fact]
    public void McpAssertThat_NullSampling_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => McpAssert.That((SamplingScript)null!));
    }

    [Fact]
    public void CloneClientOptions_CopiesEveryOtherSettableProperty()
    {
        var method = typeof(McpProbeHost).GetMethod("CloneClientOptions", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var sourceHandlers = new McpClientHandlers
        {
            NotificationHandlers = [],
            RootsHandler = (_, _) => ValueTask.FromResult(new ListRootsResult { Roots = [] }),
            SamplingHandler = (_, _, _) => ValueTask.FromResult(new CreateMessageResult { Role = Role.Assistant, Content = [], Model = "sentinel-model" }),
            ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult { Action = "cancel" }),
        };

        var sourceCapabilities = new ClientCapabilities
        {
            Experimental = new Dictionary<string, object> { ["sentinel"] = true },
            Roots = new RootsCapability(),
            Extensions = new Dictionary<string, object> { ["sentinel"] = true },
            Sampling = new SamplingCapability(),
            Elicitation = new ElicitationCapability(),
        };

        var source = new McpClientOptions
        {
            ClientInfo = new Implementation { Name = "sentinel-client", Version = "9.9.9" },
            Capabilities = sourceCapabilities,
            ProtocolVersion = "2025-06-18",
            InitializationTimeout = TimeSpan.FromSeconds(42),
            DiscoverProbeTimeout = TimeSpan.FromSeconds(7),
            Handlers = sourceHandlers,
        };

        var result = (McpClientOptions)method!.Invoke(null, [source, null, null])!;

        var excludedOptionsProps = new HashSet<string> { nameof(McpClientOptions.Handlers), nameof(McpClientOptions.Capabilities) };
        AssertAllPropertiesCopied(typeof(McpClientOptions), source, result, excludedOptionsProps);

        var excludedHandlerProps = new HashSet<string>
        {
            nameof(McpClientHandlers.ElicitationHandler),
            nameof(McpClientHandlers.SamplingHandler),
        };
        AssertAllPropertiesCopied(typeof(McpClientHandlers), source.Handlers!, result.Handlers!, excludedHandlerProps);

        var excludedCapabilityProps = new HashSet<string>
        {
            nameof(ClientCapabilities.Elicitation),
            nameof(ClientCapabilities.Sampling),
        };
        AssertAllPropertiesCopied(typeof(ClientCapabilities), source.Capabilities!, result.Capabilities!, excludedCapabilityProps);
    }

    private static void AssertAllPropertiesCopied(Type type, object source, object result, HashSet<string> excluded)
    {
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.SetMethod is null || excluded.Contains(prop.Name))
            {
                continue;
            }

            var sourceValue = prop.GetValue(source);
            var resultValue = prop.GetValue(result);
            Assert.True(
                Equals(sourceValue, resultValue) || ReferenceEquals(sourceValue, resultValue),
                $"Property {type.Name}.{prop.Name} was not copied by CloneClientOptions.");
        }
    }
}

#pragma warning restore MCP9005
