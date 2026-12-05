using System.Collections.Concurrent;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

#pragma warning disable MCP9005 // Sampling is deprecated by MCP spec 2026-07-28 (SEP-2577); McpProbe still supports it.

namespace McpProbe;

/// <summary>
/// Records sampling requests from the server and answers them in order. Get one from
/// <see cref="McpProbeHost.Sampling"/> after enabling <see cref="McpProbeHostOptions.EnableSampling"/>.
/// </summary>
/// <remarks>
/// Queue an answer before the call that triggers the sampling request (<see cref="Respond(string, string, string?)"/>,
/// <see cref="Reject"/>, <see cref="Cancel"/> or <see cref="RespondWith"/>). Answers are consumed in the order they
/// were queued, one per sampling request. If the server samples and no answer is queued, the handler throws an
/// <see cref="McpException"/>. Unlike elicitation, sampling has no "declined" result value: <see cref="Reject"/>
/// and <see cref="Cancel"/> make the call that triggered sampling throw instead of returning a result.
/// </remarks>
public sealed class SamplingScript
{
    private readonly ConcurrentQueue<Func<CreateMessageRequestParams, CreateMessageResult>> _answers = new();
    private readonly List<SamplingExchange> _exchanges = [];
    private readonly object _exchangesLock = new();

    /// <summary>Gets every request/response pair recorded so far, in the order the server sent them.</summary>
    public IReadOnlyList<SamplingExchange> Exchanges
    {
        get
        {
            lock (_exchangesLock)
            {
                return [.. _exchanges];
            }
        }
    }

    /// <summary>Queues a model response with the given text.</summary>
    /// <param name="text">The response text.</param>
    /// <param name="model">The model name reported back. Defaults to <c>"mcpprobe-mock"</c>.</param>
    /// <param name="stopReason">The stop reason reported back. Defaults to <c>"endTurn"</c>.</param>
    /// <returns>The same script, for chaining.</returns>
    public SamplingScript Respond(string text, string model = "mcpprobe-mock", string? stopReason = "endTurn")
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(model);
        return RespondWith(_ => new CreateMessageResult
        {
            Role = Role.Assistant,
            Content = [new TextContentBlock { Text = text }],
            Model = model,
            StopReason = stopReason,
        });
    }

    /// <summary>Queues a fixed result, as-is.</summary>
    /// <param name="result">The result to return.</param>
    /// <returns>The same script, for chaining.</returns>
    public SamplingScript Respond(CreateMessageResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return RespondWith(_ => result);
    }

    /// <summary>
    /// Queues an answer that makes the call that triggered sampling throw an <see cref="McpProtocolException"/>,
    /// simulating a user rejecting the sampling request.
    /// </summary>
    /// <param name="message">The error message, or <see langword="null"/> for a default message.</param>
    /// <returns>The same script, for chaining.</returns>
    public SamplingScript Reject(string? message = null) =>
        RespondWith(_ => throw new McpProtocolException(message ?? "User rejected sampling request", (McpErrorCode)(-1)));

    /// <summary>
    /// Queues an answer that makes the call that triggered sampling throw an <see cref="OperationCanceledException"/>,
    /// simulating a user cancelling the sampling request.
    /// </summary>
    /// <returns>The same script, for chaining.</returns>
    public SamplingScript Cancel() => RespondWith(_ => throw new OperationCanceledException());

    /// <summary>Queues a callback that builds the answer from the actual request.</summary>
    /// <param name="responder">
    /// Builds a <see cref="CreateMessageResult"/> from the <see cref="CreateMessageRequestParams"/> the server sent.
    /// May itself throw to simulate a custom error.
    /// </param>
    /// <returns>The same script, for chaining.</returns>
    public SamplingScript RespondWith(Func<CreateMessageRequestParams, CreateMessageResult> responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        _answers.Enqueue(responder);
        return this;
    }

    /// <summary>Clears the recorded exchanges and any still-queued answers.</summary>
    public void Reset()
    {
        while (_answers.TryDequeue(out _))
        {
        }

        lock (_exchangesLock)
        {
            _exchanges.Clear();
        }
    }

    /// <summary>
    /// Dequeues the next scripted answer for <paramref name="request"/>, records the exchange, and returns the
    /// result. Throws <see cref="McpException"/> when no answer is queued. When the scripted answer throws, the
    /// exchange is recorded with the error and the exception is rethrown.
    /// </summary>
    internal CreateMessageResult Handle(CreateMessageRequestParams request)
    {
        if (!_answers.TryDequeue(out var responder))
        {
            var firstText = request.Messages.Count > 0
                ? request.Messages[0].Content.OfType<TextContentBlock>().FirstOrDefault()?.Text
                : null;
            throw new McpException(
                $"The server sent a sampling request (first message: \"{Truncate(firstText)}\") but the test queued no response. " +
                "Call probe.Sampling.Respond/Reject/Cancel before the call.");
        }

        try
        {
            var response = responder(request);
            lock (_exchangesLock)
            {
                _exchanges.Add(new SamplingExchange(request, response, null));
            }

            return response;
        }
        catch (Exception ex)
        {
            lock (_exchangesLock)
            {
                _exchanges.Add(new SamplingExchange(request, null, ex));
            }

            throw;
        }
    }

    private static string Truncate(string? text)
    {
        if (text is null)
        {
            return "(none)";
        }

        return text.Length > 100 ? $"{text[..100]}..." : text;
    }
}

/// <summary>One sampling request and either the response it got or the error the scripted answer threw.</summary>
/// <param name="Request">The request the server sent.</param>
/// <param name="Response">The answer the script returned, or <see langword="null"/> when <paramref name="Error"/> is set.</param>
/// <param name="Error">The exception the scripted answer threw, or <see langword="null"/> when <paramref name="Response"/> is set.</param>
public sealed record SamplingExchange(CreateMessageRequestParams Request, CreateMessageResult? Response, Exception? Error);

#pragma warning restore MCP9005
