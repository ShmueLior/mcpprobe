using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace McpProbe;

/// <summary>
/// Records elicitation requests from the server and answers them in order. Get one from
/// <see cref="McpProbeHost.Elicitation"/> after enabling <see cref="McpProbeHostOptions.EnableElicitation"/>.
/// </summary>
/// <remarks>
/// Queue an answer before the call that triggers the elicitation (<see cref="Accept()"/>, <see cref="Decline"/>,
/// <see cref="Cancel"/> or <see cref="RespondWith"/>). Answers are consumed in the order they were queued, one per
/// elicitation request. If the server elicits and no answer is queued, the handler throws an <see cref="McpException"/>.
/// </remarks>
public sealed class ElicitationScript
{
    private readonly ConcurrentQueue<Func<ElicitRequestParams, ElicitResult>> _answers = new();
    private readonly List<ElicitationExchange> _exchanges = [];
    private readonly object _exchangesLock = new();

    /// <summary>Gets every request/response pair recorded so far, in the order the server sent them.</summary>
    public IReadOnlyList<ElicitationExchange> Exchanges
    {
        get
        {
            lock (_exchangesLock)
            {
                return [.. _exchanges];
            }
        }
    }

    /// <summary>Queues an "accept" answer with no form fields, for URL mode or a form with no fields.</summary>
    /// <returns>The same script, for chaining.</returns>
    public ElicitationScript Accept() => RespondWith(_ => new ElicitResult { Action = "accept" });

    /// <summary>Queues an "accept" answer with the given form values.</summary>
    /// <param name="values">The field values. Each value is converted to a <see cref="JsonElement"/> with <see cref="JsonSerializer"/>.</param>
    /// <returns>The same script, for chaining.</returns>
    public ElicitationScript Accept(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var content = values.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value));
        return RespondWith(_ => new ElicitResult { Action = "accept", Content = content });
    }

    /// <summary>Queues an "accept" answer with the given form values, already as <see cref="JsonElement"/> values.</summary>
    /// <param name="values">The field values.</param>
    /// <returns>The same script, for chaining.</returns>
    public ElicitationScript Accept(IReadOnlyDictionary<string, JsonElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var content = new Dictionary<string, JsonElement>(values);
        return RespondWith(_ => new ElicitResult { Action = "accept", Content = content });
    }

    /// <summary>Queues a "decline" answer.</summary>
    /// <returns>The same script, for chaining.</returns>
    public ElicitationScript Decline() => RespondWith(_ => new ElicitResult { Action = "decline" });

    /// <summary>Queues a "cancel" answer.</summary>
    /// <returns>The same script, for chaining.</returns>
    public ElicitationScript Cancel() => RespondWith(_ => new ElicitResult { Action = "cancel" });

    /// <summary>Queues a callback that builds the answer from the actual request.</summary>
    /// <param name="responder">Builds an <see cref="ElicitResult"/> from the <see cref="ElicitRequestParams"/> the server sent.</param>
    /// <returns>The same script, for chaining.</returns>
    public ElicitationScript RespondWith(Func<ElicitRequestParams, ElicitResult> responder)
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
    /// result. Throws <see cref="McpException"/> when no answer is queued.
    /// </summary>
    internal ElicitResult Handle(ElicitRequestParams request)
    {
        if (!_answers.TryDequeue(out var responder))
        {
            throw new McpException(
                $"The server sent an elicitation request (message: \"{request.Message}\") but the test queued no response. " +
                "Call probe.Elicitation.Accept/Decline/Cancel before the call.");
        }

        var response = responder(request);
        lock (_exchangesLock)
        {
            _exchanges.Add(new ElicitationExchange(request, response));
        }

        return response;
    }
}

/// <summary>One elicitation request and the answer it got.</summary>
/// <param name="Request">The request the server sent.</param>
/// <param name="Response">The answer the script returned.</param>
public sealed record ElicitationExchange(ElicitRequestParams Request, ElicitResult Response);
