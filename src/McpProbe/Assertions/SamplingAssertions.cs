using McpProbe.Internal;
using ModelContextProtocol.Protocol;

#pragma warning disable MCP9005 // Sampling is deprecated by MCP spec 2026-07-28 (SEP-2577); McpProbe still supports it.

namespace McpProbe.Assertions;

/// <summary>Assertions for a <see cref="SamplingScript"/>.</summary>
public sealed class SamplingAssertions
{
    private readonly SamplingScript _script;

    internal SamplingAssertions(SamplingScript script) => _script = script;

    /// <summary>Asserts the server did not send any sampling request.</summary>
    /// <returns>The same assertions, for chaining.</returns>
    public SamplingAssertions DidNotSample()
    {
        var exchanges = _script.Exchanges;
        if (exchanges.Count > 0)
        {
            var firstText = exchanges[0].Request.Messages.FirstOrDefault()?.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
            throw Fail.With(
                $"Expected no sampling request, but {exchanges.Count} happened. The first had message {Fail.Quote(firstText)}.");
        }

        return this;
    }

    /// <summary>Asserts the server sent at least one sampling request, optionally an exact number of times.</summary>
    /// <param name="times">The exact number of sampling requests expected, or <see langword="null"/> to only require at least one.</param>
    /// <returns>Assertions for the last request.</returns>
    public SamplingRequestAssertions Sampled(int? times = null)
    {
        var exchanges = _script.Exchanges;
        if (exchanges.Count == 0)
        {
            throw Fail.With("Expected a sampling request, but none happened. Call probe.Sampling.Respond/Reject/Cancel before the call.");
        }

        if (times is { } expected && exchanges.Count != expected)
        {
            throw Fail.With($"Expected {expected} sampling request(s), but {exchanges.Count} happened.");
        }

        return new SamplingRequestAssertions(exchanges[^1].Request);
    }

    /// <summary>Asserts the request at a 0-based index exists, and returns assertions for it.</summary>
    /// <param name="index">The 0-based index into <see cref="SamplingScript.Exchanges"/>.</param>
    /// <returns>Assertions for that request.</returns>
    public SamplingRequestAssertions Request(int index)
    {
        var exchanges = _script.Exchanges;
        if (index < 0 || index >= exchanges.Count)
        {
            throw Fail.With($"Expected a sampling request at index {index}, but only {exchanges.Count} happened.");
        }

        return new SamplingRequestAssertions(exchanges[index].Request);
    }
}

/// <summary>Assertions for one sampling request.</summary>
public sealed class SamplingRequestAssertions
{
    internal SamplingRequestAssertions(CreateMessageRequestParams request) => Request = request;

    /// <summary>Gets the request under test.</summary>
    public CreateMessageRequestParams Request { get; }

    /// <summary>Asserts at least one message matches, optionally filtered by role and containing some text.</summary>
    /// <param name="containing">Text the message must contain, or <see langword="null"/> to only require a matching message.</param>
    /// <param name="role">The role the message must have, or <see langword="null"/> to not check.</param>
    /// <param name="comparison">How to compare. Defaults to ordinal.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public SamplingRequestAssertions HasMessage(string? containing = null, Role? role = null, StringComparison comparison = StringComparison.Ordinal)
    {
        var candidates = role is { } expectedRole
            ? Request.Messages.Where(m => m.Role == expectedRole)
            : Request.Messages;

        var matched = candidates.Any(m =>
            m.Content.OfType<TextContentBlock>().Any(c => containing is null || c.Text.Contains(containing, comparison)));

        if (!matched)
        {
            var listed = DescribeMessages(Request.Messages);
            var rolePrefix = role is { } r ? $"{r} " : string.Empty;
            throw Fail.With(
                $"Expected a {rolePrefix}sampling message containing {Fail.Quote(containing)}, but none matched. Messages: {listed}.");
        }

        return this;
    }

    /// <summary>Asserts the exact number of messages in the request.</summary>
    /// <param name="count">The expected message count.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public SamplingRequestAssertions HasMessageCount(int count)
    {
        if (Request.Messages.Count != count)
        {
            throw Fail.With($"Expected {count} sampling message(s), but there are {Request.Messages.Count}.");
        }

        return this;
    }

    /// <summary>Asserts the request has a system prompt, optionally containing some text.</summary>
    /// <param name="containing">Text the system prompt must contain, or <see langword="null"/> to only require one.</param>
    /// <param name="comparison">How to compare. Defaults to ordinal.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public SamplingRequestAssertions HasSystemPrompt(string? containing = null, StringComparison comparison = StringComparison.Ordinal)
    {
        if (string.IsNullOrWhiteSpace(Request.SystemPrompt))
        {
            throw Fail.With("Expected the sampling request to have a system prompt, but it has none.");
        }

        if (containing is not null && !Request.SystemPrompt.Contains(containing, comparison))
        {
            throw Fail.With($"Expected the system prompt to contain {Fail.Quote(containing)}, but it is {Fail.Quote(Request.SystemPrompt)}.");
        }

        return this;
    }

    /// <summary>Asserts the request's max tokens.</summary>
    /// <param name="expected">The expected max tokens.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public SamplingRequestAssertions HasMaxTokens(int expected)
    {
        if (Request.MaxTokens != expected)
        {
            throw Fail.With($"Expected max tokens to be {expected}, but it is {Request.MaxTokens}.");
        }

        return this;
    }

    /// <summary>Asserts the request's temperature.</summary>
    /// <param name="expected">The expected temperature.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public SamplingRequestAssertions HasTemperature(float expected)
    {
        if (Request.Temperature is not { } actual || Math.Abs(actual - expected) > 1e-6f)
        {
            var actualText = Request.Temperature is { } value ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "(none)";
            throw Fail.With($"Expected temperature to be {expected}, but it is {actualText}.");
        }

        return this;
    }

    /// <summary>Asserts the request's model preferences include a hint with this name.</summary>
    /// <param name="name">The hint name.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public SamplingRequestAssertions HasModelHint(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var hints = Request.ModelPreferences?.Hints ?? [];
        if (!hints.Any(h => h.Name == name))
        {
            throw Fail.With($"Expected a model hint '{name}', but there isn't one. Hints: {Fail.List(hints.Select(h => h.Name ?? "(none)"))}.");
        }

        return this;
    }

    /// <summary>Asserts the request's stop sequences include this one.</summary>
    /// <param name="sequence">The stop sequence.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public SamplingRequestAssertions HasStopSequence(string sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var stopSequences = Request.StopSequences ?? [];
        if (!stopSequences.Contains(sequence))
        {
            throw Fail.With($"Expected stop sequence '{sequence}', but there isn't one. Stop sequences: {Fail.List(stopSequences)}.");
        }

        return this;
    }

    private static string DescribeMessages(IList<SamplingMessage> messages)
    {
        if (messages.Count == 0)
        {
            return "(none)";
        }

        const int maxListed = 20;
        var described = messages.Take(maxListed).Select(m =>
        {
            var text = m.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
            return $"[{m.Role}] {Fail.Quote(text)}";
        });

        var shown = string.Join(", ", described);
        return messages.Count <= maxListed ? shown : $"{shown} and {messages.Count - maxListed} more";
    }
}

#pragma warning restore MCP9005
