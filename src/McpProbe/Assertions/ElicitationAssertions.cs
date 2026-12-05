using McpProbe.Internal;
using ModelContextProtocol.Protocol;

namespace McpProbe.Assertions;

/// <summary>Assertions for an <see cref="ElicitationScript"/>.</summary>
public sealed class ElicitationAssertions
{
    private readonly ElicitationScript _script;

    internal ElicitationAssertions(ElicitationScript script) => _script = script;

    /// <summary>Asserts the server did not send any elicitation request.</summary>
    /// <returns>The same assertions, for chaining.</returns>
    public ElicitationAssertions DidNotElicit()
    {
        var exchanges = _script.Exchanges;
        if (exchanges.Count > 0)
        {
            throw Fail.With(
                $"Expected no elicitation request, but {exchanges.Count} happened. The first was {Fail.Quote(exchanges[0].Request.Message)}.");
        }

        return this;
    }

    /// <summary>Asserts the server sent at least one elicitation request, optionally an exact number of times.</summary>
    /// <param name="times">The exact number of elicitation requests expected, or <see langword="null"/> to only require at least one.</param>
    /// <returns>Assertions for the last request.</returns>
    public ElicitRequestAssertions Elicited(int? times = null)
    {
        var exchanges = _script.Exchanges;
        if (exchanges.Count == 0)
        {
            throw Fail.With("Expected an elicitation request, but none happened. Call probe.Elicitation.Accept/Decline/Cancel before the call.");
        }

        if (times is { } expected && exchanges.Count != expected)
        {
            throw Fail.With($"Expected {expected} elicitation request(s), but {exchanges.Count} happened.");
        }

        return new ElicitRequestAssertions(exchanges[^1].Request);
    }

    /// <summary>Asserts the request at a 0-based index exists, and returns assertions for it.</summary>
    /// <param name="index">The 0-based index into <see cref="ElicitationScript.Exchanges"/>.</param>
    /// <returns>Assertions for that request.</returns>
    public ElicitRequestAssertions Request(int index)
    {
        var exchanges = _script.Exchanges;
        if (index < 0 || index >= exchanges.Count)
        {
            throw Fail.With($"Expected an elicitation request at index {index}, but only {exchanges.Count} happened.");
        }

        return new ElicitRequestAssertions(exchanges[index].Request);
    }
}

/// <summary>Assertions for one elicitation request.</summary>
public sealed class ElicitRequestAssertions
{
    internal ElicitRequestAssertions(ElicitRequestParams request) => Request = request;

    /// <summary>Gets the request under test.</summary>
    public ElicitRequestParams Request { get; }

    /// <summary>Asserts the request's message, optionally containing some text.</summary>
    /// <param name="containing">Text the message must contain, or <see langword="null"/> to only require a message.</param>
    /// <param name="comparison">How to compare. Defaults to ordinal.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public ElicitRequestAssertions HasMessage(string? containing = null, StringComparison comparison = StringComparison.Ordinal)
    {
        if (string.IsNullOrWhiteSpace(Request.Message))
        {
            throw Fail.With("Expected the elicitation request to have a message, but it has none.");
        }

        if (containing is not null && !Request.Message.Contains(containing, comparison))
        {
            throw Fail.With($"Expected the elicitation message to contain {Fail.Quote(containing)}, but it is {Fail.Quote(Request.Message)}.");
        }

        return this;
    }

    /// <summary>Asserts the request is in form mode.</summary>
    /// <returns>The same assertions, for chaining.</returns>
    public ElicitRequestAssertions IsFormMode()
    {
        if (Request.Mode != "form")
        {
            throw Fail.With($"Expected the elicitation request to be in form mode, but it is {Fail.Quote(Request.Mode)}.");
        }

        return this;
    }

    /// <summary>Asserts the request is in URL mode, optionally with the URL containing some text.</summary>
    /// <param name="urlContaining">Text the URL must contain, or <see langword="null"/> to only require URL mode.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public ElicitRequestAssertions IsUrlMode(string? urlContaining = null)
    {
        if (Request.Mode != "url")
        {
            throw Fail.With($"Expected the elicitation request to be in url mode, but it is {Fail.Quote(Request.Mode)}.");
        }

        if (urlContaining is not null && (Request.Url is null || !Request.Url.Contains(urlContaining, StringComparison.Ordinal)))
        {
            throw Fail.With($"Expected the elicitation url to contain {Fail.Quote(urlContaining)}, but it is {Fail.Quote(Request.Url)}.");
        }

        return this;
    }

    /// <summary>Asserts the request's schema has a field, optionally with a type and a required flag.</summary>
    /// <param name="name">The field name.</param>
    /// <param name="type">The expected JSON Schema type (for example <c>string</c> or <c>number</c>), or <see langword="null"/> to not check.</param>
    /// <param name="required">Whether the field must be required (<see langword="true"/>) or optional (<see langword="false"/>); <see langword="null"/> to not check.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public ElicitRequestAssertions HasField(string name, string? type = null, bool? required = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var properties = Request.RequestedSchema?.Properties;
        if (properties is null || !properties.TryGetValue(name, out var field))
        {
            var names = properties?.Keys ?? [];
            throw Fail.With($"Expected the elicitation schema to have a field '{name}', but it doesn't. Fields: {Fail.List(names)}.");
        }

        if (type is not null && field.Type != type)
        {
            throw Fail.With($"Expected field '{name}' to be of type '{type}', but it is '{field.Type}'.");
        }

        if (required is { } expectRequired)
        {
            var isRequired = Request.RequestedSchema?.Required?.Contains(name) ?? false;
            if (isRequired != expectRequired)
            {
                throw Fail.With($"Expected field '{name}' to be {(expectRequired ? "required" : "optional")}, but it is {(isRequired ? "required" : "optional")}.");
            }
        }

        return this;
    }

    /// <summary>Asserts the request's schema has no field with this name.</summary>
    /// <param name="name">The field name.</param>
    /// <returns>The same assertions, for chaining.</returns>
    public ElicitRequestAssertions HasNoField(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Request.RequestedSchema?.Properties?.ContainsKey(name) == true)
        {
            throw Fail.With($"Expected the elicitation schema to have no field '{name}', but it has one.");
        }

        return this;
    }
}
