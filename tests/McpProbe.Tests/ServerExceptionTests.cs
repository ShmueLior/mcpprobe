using System.ComponentModel;
using McpProbe.Assertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using McpProbe.Internal;

namespace McpProbe.Tests;

public sealed class ServerExceptionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<McpProbeHost> StartAsync(McpProbeHostOptions? options = null) =>
        McpProbeHost.StartAsync(
            mcp => mcp.WithTools<ThrowingTools>().WithPrompts<ThrowingPrompts>().WithResources<ThrowingResources>(),
            options,
            Ct);

    private static async Task<CallToolResult> CallAsync(McpProbeHost probe, string tool) =>
        await probe.Client.CallToolAsync(tool, cancellationToken: Ct);

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    [Fact]
    public async Task ToolThrowsRawException_ResultAndAssertionShowTypeAndMessage()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_invalid_operation");

        Assert.True(result.IsError);
        var text = Text(result);
        Assert.Equal("An error occurred invoking 'throw_invalid_operation': InvalidOperationException: The input string 'abc' was not in a correct format.", text);
        Assert.DoesNotContain("ServerExceptionTests", text, StringComparison.Ordinal);
        Assert.DoesNotContain(".cs:", text, StringComparison.Ordinal);

        var failure = Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(result).Succeeded());
        Assert.Contains("InvalidOperationException: The input string 'abc' was not in a correct format.", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolThrowsRawException_FailedAssertionCanMatchTheRealMessage()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_invalid_operation");

        McpAssert.That(result).Failed("InvalidOperationException");
    }

    [Fact]
    public async Task OptionOff_KeepsTheGenericSdkText()
    {
        await using var probe = await StartAsync(new McpProbeHostOptions { IncludeServerExceptions = false });

        var result = await CallAsync(probe, "throw_invalid_operation");

        Assert.True(result.IsError);
        Assert.Equal("An error occurred invoking 'throw_invalid_operation'.", Text(result));
    }

    [Fact]
    public void Option_DefaultsToOn()
    {
        Assert.True(new McpProbeHostOptions().IncludeServerExceptions);
    }

    [Fact]
    public async Task ToolThrowsMcpException_TextIsUnchanged()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_mcp");

        Assert.True(result.IsError);
        Assert.Equal("An error occurred invoking 'throw_mcp': Unknown city 'Atlantis'.", Text(result));
    }

    [Fact]
    public async Task ToolThrowsMcpProtocolException_IsStillThrownToTheClient()
    {
        await using var probe = await StartAsync();

        var ex = await Assert.ThrowsAsync<McpProtocolException>(() => CallAsync(probe, "throw_protocol"));

        Assert.Contains("protocol says no", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("McpProtocolException", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolReturnsErrorResult_TextIsUnchanged()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "return_error");

        Assert.True(result.IsError);
        Assert.Equal("Tool returned an error.", Text(result));
    }

    [Fact]
    public async Task WrappedInvocationException_ShowsTheInnerException()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_target_invocation");

        Assert.Equal("An error occurred invoking 'throw_target_invocation': ArgumentException: inner argument problem", Text(result));
    }

    [Fact]
    public async Task SingleInnerAggregateException_ShowsTheInnerException()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_aggregate_single");

        Assert.Equal("An error occurred invoking 'throw_aggregate_single': ArgumentException: inner argument problem", Text(result));
    }

    [Fact]
    public async Task ExceptionMessageWithControlCharacters_IsEscapedOnce()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_control_chars");
        var text = Text(result);
        var failure = Assert.Throws<McpProbeAssertionException>(() => McpAssert.That(result).Succeeded());

        // The result itself carries the raw message; only the assertion message escapes it.
        Assert.Contains("InvalidOperationException: bad \u001B[31m red", text, StringComparison.Ordinal);
        Assert.Contains(@"InvalidOperationException: bad \u001B[31m red", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\\u001B", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001B', failure.Message);
    }

    [Fact]
    public async Task HugeExceptionMessage_IsTruncated()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_huge");
        var text = Text(result);

        Assert.StartsWith("An error occurred invoking 'throw_huge': InvalidOperationException: ", text, StringComparison.Ordinal);
        Assert.EndsWith("...", text, StringComparison.Ordinal);
        Assert.True(text.Length < 320, $"text was {text.Length} chars");
    }

    [Fact]
    public async Task ConcurrentCalls_EachResultCarriesItsOwnException()
    {
        await using var probe = await StartAsync();

        var tasks = Enumerable.Range(0, 20).Select(async i =>
        {
            var tool = i % 2 == 0 ? "throw_even" : "throw_odd";
            var result = await CallAsync(probe, tool);
            return (i, Text(result));
        });
        var results = await Task.WhenAll(tasks);

        foreach (var (i, text) in results)
        {
            var expected = i % 2 == 0 ? "even" : "odd";
            Assert.Contains($"InvalidOperationException: {expected} failure", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task UserFilter_StillSeesTheRawException()
    {
        var seen = new List<string>();
        await using var probe = await StartAsync(new McpProbeHostOptions
        {
            ConfigureServer = o => o.Filters.Request.CallToolFilters.Add(next => async (request, cancellationToken) =>
            {
                try
                {
                    return await next(request, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    seen.Add(ex.GetType().Name);
                    throw;
                }
            }),
        });

        var result = await CallAsync(probe, "throw_invalid_operation");

        Assert.Equal(["InvalidOperationException"], seen);
        Assert.Contains("InvalidOperationException: The input string 'abc'", Text(result), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("postconfigure-insert0")]
    [InlineData("postconfigure-add")]
    [InlineData("configure-add")]
    [InlineData("builder")]
    public async Task UserFilter_RegisteredAnyWay_StillSeesTheRawException(string how)
    {
        var seen = new List<string>();
        McpRequestFilter<CallToolRequestParams, CallToolResult> userFilter = next => async (request, cancellationToken) =>
        {
            try
            {
                return await next(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                seen.Add(ex.GetType().Name);
                throw;
            }
        };

        await using var probe = await McpProbeHost.StartAsync(
            mcp =>
            {
                mcp.WithTools<ThrowingTools>();
                if (how == "builder")
                {
                    mcp.WithRequestFilters(f => f.AddCallToolFilter(userFilter));
                }
            },
            new McpProbeHostOptions
            {
                ConfigureServices = services =>
                {
                    if (how == "postconfigure-insert0")
                    {
                        services.PostConfigure<McpServerOptions>(o => o.Filters.Request.CallToolFilters.Insert(0, userFilter));
                    }
                    else if (how == "postconfigure-add")
                    {
                        services.PostConfigure<McpServerOptions>(o => o.Filters.Request.CallToolFilters.Add(userFilter));
                    }
                    else if (how == "configure-add")
                    {
                        services.Configure<McpServerOptions>(o => o.Filters.Request.CallToolFilters.Add(userFilter));
                    }
                },
            },
            Ct);

        var result = await CallAsync(probe, "throw_invalid_operation");

        Assert.Equal(["InvalidOperationException"], seen);
        Assert.Contains("InvalidOperationException: The input string 'abc'", Text(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UserFilter_ThatHandlesTheException_IsNotRewritten()
    {
        await using var probe = await StartAsync(new McpProbeHostOptions
        {
            ConfigureServer = o => o.Filters.Request.CallToolFilters.Add(next => async (request, cancellationToken) =>
            {
                try
                {
                    return await next(request, cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = "handled by user filter" }] };
                }
            }),
        });

        var result = await CallAsync(probe, "throw_invalid_operation");

        Assert.Equal("handled by user filter", Text(result));
    }

    [Fact]
    public async Task PromptThrowsRawException_ClientExceptionShowsTypeAndMessage()
    {
        await using var probe = await StartAsync();

        var ex = await Assert.ThrowsAnyAsync<Exception>(async () => await probe.Client.GetPromptAsync("throw_prompt", cancellationToken: Ct));

        Assert.Contains("InvalidOperationException: prompt exploded", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResourceThrowsRawException_ClientExceptionShowsTypeAndMessage()
    {
        await using var probe = await StartAsync();

        var ex = await Assert.ThrowsAnyAsync<Exception>(async () => await probe.Client.ReadResourceAsync("test://throws", cancellationToken: Ct));

        Assert.Contains("InvalidOperationException: resource exploded", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PromptThrowsRawException_OptionOff_StaysGeneric()
    {
        await using var probe = await StartAsync(new McpProbeHostOptions { IncludeServerExceptions = false });

        var ex = await Assert.ThrowsAnyAsync<Exception>(async () => await probe.Client.GetPromptAsync("throw_prompt", cancellationToken: Ct));

        Assert.DoesNotContain("prompt exploded", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OperationCanceledException_NotFromTheRequest_IsWrappedLikeAnyOtherException()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_oce");

        Assert.True(result.IsError);
        Assert.Contains("OperationCanceledException: tool canceled itself", Text(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResourceThrowsRawException_OptionOff_StaysGeneric()
    {
        await using var probe = await StartAsync(new McpProbeHostOptions { IncludeServerExceptions = false });

        var ex = await Assert.ThrowsAnyAsync<Exception>(async () => await probe.Client.ReadResourceAsync("test://throws", cancellationToken: Ct));

        Assert.DoesNotContain("resource exploded", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExplicitAlternateCallToolHandler_HostStarts_ToolStaysGeneric_PromptIsDetailed()
    {
        await using var probe = await StartAsync(new McpProbeHostOptions { ConfigureServer = UseAlternateCallToolHandler });

        var result = await CallAsync(probe, "throw_invalid_operation");
        Assert.Equal("An error occurred invoking 'throw_invalid_operation'.", Text(result));

        var ex = await Assert.ThrowsAnyAsync<Exception>(async () => await probe.Client.GetPromptAsync("throw_prompt", cancellationToken: Ct));
        Assert.Contains("InvalidOperationException: prompt exploded", ex.Message, StringComparison.Ordinal);
    }

#pragma warning disable MCPEXP002 // The SDK's alternate call-tool handler is experimental; this only checks that the host still starts.
    private static void UseAlternateCallToolHandler(McpServerOptions options) =>
        options.Handlers.CallToolWithAlternateHandler = async (request, cancellationToken) =>
            request.MatchedPrimitive is McpServerTool tool
                ? await tool.InvokeAsync(request, cancellationToken)
                : throw new McpProtocolException($"Unknown tool: '{request.Params?.Name}'");
#pragma warning restore MCPEXP002

    [Fact]
    public void ShouldPassThrough_KeepsCancellationFromTheRequestTokenUnchanged()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        Assert.True(ServerExceptionFilters.ShouldPassThrough(new OperationCanceledException(canceled.Token), canceled.Token));
        Assert.True(ServerExceptionFilters.ShouldPassThrough(new TaskCanceledException(), canceled.Token));
        Assert.False(ServerExceptionFilters.ShouldPassThrough(new OperationCanceledException("tool canceled itself"), CancellationToken.None));
        Assert.False(ServerExceptionFilters.ShouldPassThrough(new InvalidOperationException("boom"), canceled.Token));
        Assert.True(ServerExceptionFilters.ShouldPassThrough(new McpException("known"), CancellationToken.None));
        Assert.True(ServerExceptionFilters.ShouldPassThrough(new InputRequiredException(inputRequests: null, requestState: "state"), CancellationToken.None));
    }

    [Fact]
    public async Task WrappedMcpException_IsUnwrappedAndItsMessageIsShown()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_target_invocation_mcp");

        Assert.Equal("An error occurred invoking 'throw_target_invocation_mcp': wrapped known message", Text(result));
    }

    [Fact]
    public async Task MultiInnerAggregateException_IsNotUnwrapped()
    {
        await using var probe = await StartAsync();

        var result = await CallAsync(probe, "throw_aggregate_multi");

        Assert.StartsWith("An error occurred invoking 'throw_aggregate_multi': AggregateException: ", Text(result), StringComparison.Ordinal);
    }

    [McpServerToolType]
    private sealed class ThrowingTools
    {
        [McpServerTool(Name = "throw_invalid_operation"), Description("Throws a raw exception.")]
        public static string ThrowInvalidOperation() => throw new InvalidOperationException("The input string 'abc' was not in a correct format.");

        [McpServerTool(Name = "throw_mcp"), Description("Throws an McpException.")]
        public static string ThrowMcp() => throw new McpException("Unknown city 'Atlantis'.");

        [McpServerTool(Name = "throw_protocol"), Description("Throws an McpProtocolException.")]
        public static string ThrowProtocol() => throw new McpProtocolException("protocol says no");

        [McpServerTool(Name = "return_error"), Description("Returns an error result without throwing.")]
        public static CallToolResult ReturnError() => new() { IsError = true, Content = [new TextContentBlock { Text = "Tool returned an error." }] };

        [McpServerTool(Name = "throw_target_invocation"), Description("Throws a wrapped exception.")]
        public static string ThrowTargetInvocation() => throw new System.Reflection.TargetInvocationException(new ArgumentException("inner argument problem"));

        [McpServerTool(Name = "throw_target_invocation_mcp"), Description("Throws a wrapped McpException.")]
        public static string ThrowTargetInvocationMcp() => throw new System.Reflection.TargetInvocationException(new McpException("wrapped known message"));

        [McpServerTool(Name = "throw_aggregate_multi"), Description("Throws an aggregate with two inners.")]
        public static string ThrowAggregateMulti() => throw new AggregateException(new ArgumentException("first inner"), new ArgumentException("second inner"));

        [McpServerTool(Name = "throw_aggregate_single"), Description("Throws an aggregate with one inner.")]
        public static string ThrowAggregateSingle() => throw new AggregateException(new ArgumentException("inner argument problem"));

        [McpServerTool(Name = "throw_control_chars"), Description("Throws an exception with control characters.")]
        public static string ThrowControlChars() => throw new InvalidOperationException("bad \u001B[31m red");

        [McpServerTool(Name = "throw_huge"), Description("Throws an exception with a huge message.")]
        public static string ThrowHuge() => throw new InvalidOperationException(new string('x', 5000));

        [McpServerTool(Name = "throw_oce"), Description("Throws an OperationCanceledException with no canceled token.")]
        public static string ThrowOce() => throw new OperationCanceledException("tool canceled itself");

        [McpServerTool(Name = "throw_even"), Description("Throws even.")]
        public static string ThrowEven() => throw new InvalidOperationException("even failure");

        [McpServerTool(Name = "throw_odd"), Description("Throws odd.")]
        public static string ThrowOdd() => throw new InvalidOperationException("odd failure");
    }

    [McpServerPromptType]
    private sealed class ThrowingPrompts
    {
        [McpServerPrompt(Name = "throw_prompt"), Description("Throws a raw exception.")]
        public static string ThrowPrompt() => throw new InvalidOperationException("prompt exploded");
    }

    [McpServerResourceType]
    private sealed class ThrowingResources
    {
        [McpServerResource(UriTemplate = "test://throws", Name = "throws"), Description("Throws a raw exception.")]
        public static string ThrowResource() => throw new InvalidOperationException("resource exploded");
    }
}
