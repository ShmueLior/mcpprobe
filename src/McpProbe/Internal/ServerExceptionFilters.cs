using System.Reflection;
using System.Runtime.ExceptionServices;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpProbe.Internal;

/// <summary>
/// Request filters for the in-memory host that turn an unhandled exception from a tool, prompt or resource into an
/// <see cref="McpException"/> whose message is "Type: message". The SDK copies an <see cref="McpException"/> message
/// into the tool error result (and into the JSON-RPC error for prompts and resources), but hides every other exception
/// behind "An error occurred invoking 'tool'." / "An error occurred.".
/// </summary>
internal static class ServerExceptionFilters
{
    /// <summary>
    /// Adds the filters. They go at index 0, which is the outermost position, so a user filter inside still sees the raw
    /// exception. The tool filter is skipped when the server replaces the tool-call pipeline with an explicit alternate
    /// handler, because the SDK refuses <c>CallToolFilters</c> in that case.
    /// </summary>
    public static void AddUnlessAlternateToolHandler(McpServerOptions options)
    {
        var filters = options.Filters.Request;

#pragma warning disable MCPEXP002 // Only reads the experimental handler to avoid a startup failure; nothing experimental is exposed.
        if (options.Handlers.CallToolWithAlternateHandler is null)
#pragma warning restore MCPEXP002
        {
            filters.CallToolFilters.Insert(0, WrapExceptions<CallToolRequestParams, CallToolResult>);
        }

        filters.GetPromptFilters.Insert(0, WrapExceptions<GetPromptRequestParams, GetPromptResult>);
        filters.ReadResourceFilters.Insert(0, WrapExceptions<ReadResourceRequestParams, ReadResourceResult>);
    }

    private static McpRequestHandler<TParams, TResult> WrapExceptions<TParams, TResult>(McpRequestHandler<TParams, TResult> next) =>
        async (request, cancellationToken) =>
        {
            try
            {
                return await next(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ThrowDetailed(ex, cancellationToken);
                throw;
            }
        };

    /// <summary>
    /// Throws a detailed <see cref="McpException"/> for an unhandled handler failure the SDK would hide. For exceptions
    /// the SDK already handles (an <see cref="McpException"/>, MRTR input, or cancellation of the request), it rethrows
    /// them unchanged, or their unwrapped inner exception when they arrived inside an invocation wrapper.
    /// </summary>
    private static void ThrowDetailed(Exception exception, CancellationToken cancellationToken)
    {
        var unwrapped = Unwrap(exception);
        if (ShouldPassThrough(unwrapped, cancellationToken))
        {
            if (!ReferenceEquals(unwrapped, exception))
            {
                ExceptionDispatchInfo.Capture(unwrapped).Throw();
            }

            return;
        }

        var message = string.IsNullOrEmpty(unwrapped.Message)
            ? unwrapped.GetType().Name
            : $"{unwrapped.GetType().Name}: {Printable.Truncate(unwrapped.Message)}";
        throw new McpException(message, unwrapped);
    }

    /// <summary>Whether <paramref name="unwrapped"/> is an exception the SDK already reports or handles itself.</summary>
    internal static bool ShouldPassThrough(Exception unwrapped, CancellationToken cancellationToken) =>
        unwrapped is McpException or InputRequiredException
        || (unwrapped is OperationCanceledException && cancellationToken.IsCancellationRequested);

    /// <summary>Unwraps a single <see cref="TargetInvocationException"/> or single-inner <see cref="AggregateException"/>, once.</summary>
    private static Exception Unwrap(Exception exception) => exception switch
    {
        TargetInvocationException { InnerException: { } inner } => inner,
        AggregateException { InnerExceptions: [{ } inner] } => inner,
        _ => exception,
    };
}
