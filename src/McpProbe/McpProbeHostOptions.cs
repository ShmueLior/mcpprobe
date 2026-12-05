using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;

namespace McpProbe;

/// <summary>
/// Options for <see cref="McpProbeHost"/>.
/// </summary>
public sealed class McpProbeHostOptions
{
    /// <summary>
    /// Registers extra services the server's tools, prompts or resources depend on.
    /// Runs before the server builder callback.
    /// </summary>
    public Action<IServiceCollection>? ConfigureServices { get; set; }

    /// <summary>
    /// Configures the server options (server info, instructions, capabilities).
    /// </summary>
    public Action<McpServerOptions>? ConfigureServer { get; set; }

    /// <summary>
    /// Options for the connected client. When <see langword="null"/>, SDK defaults are used.
    /// </summary>
    public McpClientOptions? ClientOptions { get; set; }

    /// <summary>
    /// Logger factory used by both the server and the client. Defaults to a no-op logger factory.
    /// </summary>
    public ILoggerFactory? LoggerFactory { get; set; }

    /// <summary>
    /// Whether the in-memory server shows the real exception (type and message) when a tool, prompt or resource
    /// throws, instead of the SDK's generic "An error occurred invoking 'tool'." text. Defaults to <see langword="true"/>.
    /// Set it to <see langword="false"/> to see the same text a remote client would get.
    /// </summary>
    /// <remarks>
    /// The exception message is forwarded as-is (truncated), so avoid throwing exceptions that carry secrets, or
    /// turn this off. When the server configures an explicit alternate call-tool handler, tool exceptions stay generic;
    /// prompts and resources are still covered.
    /// </remarks>
    public bool IncludeServerExceptions { get; set; } = true;

    /// <summary>
    /// Whether the host installs an <see cref="ElicitationScript"/> as the client's elicitation handler, so tests can
    /// script answers with <see cref="McpProbeHost.Elicitation"/>. Defaults to <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// When <see langword="true"/>, <see cref="ClientOptions"/> must not already set
    /// <c>ClientOptions.Handlers.ElicitationHandler</c>; the host throws <see cref="ArgumentException"/> at
    /// <see cref="McpProbeHost.StartAsync(System.Action{Microsoft.Extensions.DependencyInjection.IMcpServerBuilder}, McpProbeHostOptions?, System.Threading.CancellationToken)"/>
    /// if it does.
    /// </remarks>
    public bool EnableElicitation { get; set; }

    /// <summary>
    /// Whether the host installs a <see cref="SamplingScript"/> as the client's sampling handler, so tests can
    /// script answers with <see cref="McpProbeHost.Sampling"/>. Defaults to <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// When <see langword="true"/>, <see cref="ClientOptions"/> must not already set
    /// <c>ClientOptions.Handlers.SamplingHandler</c>; the host throws <see cref="ArgumentException"/> at
    /// <see cref="McpProbeHost.StartAsync(System.Action{Microsoft.Extensions.DependencyInjection.IMcpServerBuilder}, McpProbeHostOptions?, System.Threading.CancellationToken)"/>
    /// if it does. Sampling is deprecated by the MCP spec as of 2026-07-28, but McpProbe still supports it.
    /// </remarks>
    public bool EnableSampling { get; set; }
}
