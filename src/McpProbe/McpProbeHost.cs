using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using McpProbe.Internal;
using McpProbe.Linting;
using McpProbe.Snapshots;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpProbe;

/// <summary>
/// Runs an MCP server built with the official SDK in memory and connects a client to it.
/// </summary>
/// <remarks>
/// The server and client talk over in-process pipes, using the same JSON-RPC code paths as a real
/// stdio connection. Dispose the host to stop the server.
/// </remarks>
/// <example>
/// <code>
/// await using var probe = await McpProbeHost.StartAsync(mcp => mcp.WithTools&lt;MyTools&gt;());
/// var tools = await probe.Client.ListToolsAsync();
/// </code>
/// </example>
public sealed class McpProbeHost : IAsyncDisposable
{
    private readonly Pipe _clientToServer;
    private readonly Pipe _serverToClient;
    private readonly ServiceProvider _services;
    private readonly CancellationTokenSource _serverCts;
    private readonly Task _serverTask;
    private McpClient? _client;
    private ElicitationScript? _elicitation;
    private SamplingScript? _sampling;
    private int _disposed;

    private McpProbeHost(Pipe clientToServer, Pipe serverToClient, ServiceProvider services, McpServer server, CancellationTokenSource serverCts, Task serverTask)
    {
        _clientToServer = clientToServer;
        _serverToClient = serverToClient;
        _services = services;
        Server = server;
        _serverCts = serverCts;
        _serverTask = serverTask;
    }

    /// <summary>
    /// Gets the client connected to the in-memory server.
    /// </summary>
    public McpClient Client => _client ?? throw new InvalidOperationException("The client is not connected yet.");

    /// <summary>
    /// Gets the in-memory server instance.
    /// </summary>
    public McpServer Server { get; }

    /// <summary>
    /// Gets the server's service provider.
    /// </summary>
    public IServiceProvider Services => _services;

    /// <summary>
    /// Gets the script that records elicitation requests and answers them, for use with
    /// <see cref="McpAssert.That(ElicitationScript)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <see cref="McpProbeHostOptions.EnableElicitation"/> was not set to <see langword="true"/> when the host started.
    /// </exception>
    public ElicitationScript Elicitation => _elicitation ??
        throw new InvalidOperationException(
            "Elicitation is not enabled for this host. Set McpProbeHostOptions.EnableElicitation to true to use probe.Elicitation.");

    /// <summary>
    /// Gets the script that records sampling requests and answers them, for use with
    /// <see cref="McpAssert.That(SamplingScript)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <see cref="McpProbeHostOptions.EnableSampling"/> was not set to <see langword="true"/> when the host started.
    /// </exception>
    public SamplingScript Sampling => _sampling ??
        throw new InvalidOperationException(
            "Sampling is not enabled for this host. Set McpProbeHostOptions.EnableSampling to true to use probe.Sampling.");

    /// <summary>
    /// Builds and starts an in-memory MCP server and returns a host with a connected client.
    /// </summary>
    /// <param name="configureServer">Registers tools, prompts, resources and handlers, for example <c>mcp =&gt; mcp.WithTools&lt;MyTools&gt;()</c>.</param>
    /// <param name="cancellationToken">Cancels the connection handshake.</param>
    /// <returns>A started host. Dispose it to stop the server.</returns>
    public static Task<McpProbeHost> StartAsync(Action<IMcpServerBuilder> configureServer, CancellationToken cancellationToken = default) =>
        StartAsync(configureServer, options: null, cancellationToken);

    /// <summary>
    /// Builds and starts an in-memory MCP server and returns a host with a connected client.
    /// </summary>
    /// <param name="configureServer">Registers tools, prompts, resources and handlers, for example <c>mcp =&gt; mcp.WithTools&lt;MyTools&gt;()</c>.</param>
    /// <param name="options">Extra services, server options, client options and logging.</param>
    /// <param name="cancellationToken">Cancels the connection handshake.</param>
    /// <returns>A started host. Dispose it to stop the server.</returns>
    public static async Task<McpProbeHost> StartAsync(Action<IMcpServerBuilder> configureServer, McpProbeHostOptions? options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configureServer);

        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        var loggerFactory = options?.LoggerFactory;

        var services = new ServiceCollection();
        options?.ConfigureServices?.Invoke(services);

        var builder = services
            .AddMcpServer(serverOptions => options?.ConfigureServer?.Invoke(serverOptions))
            .WithStreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream());
        configureServer(builder);

        // PostConfigure runs after every Configure callback, and the filters go to index 0, so they end up outside the
        // caller's own filters (even ones the caller adds with PostConfigure or inserts at 0).
        if (options?.IncludeServerExceptions ?? true)
        {
            services.PostConfigure<McpServerOptions>(ServerExceptionFilters.AddUnlessAlternateToolHandler);
        }

        // Tools may take ILogger<T>; make that resolvable even when the caller registered no logging.
        if (loggerFactory is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(loggerFactory));
        }

        services.TryAddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.TryAdd(ServiceDescriptor.Singleton(typeof(ILogger<>), typeof(NullLogger<>)));

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var serverCts = new CancellationTokenSource();
        McpProbeHost? host = null;
        try
        {
            var server = provider.GetRequiredService<McpServer>();
            var serverTask = server.RunAsync(serverCts.Token);
            host = new McpProbeHost(clientToServer, serverToClient, provider, server, serverCts, serverTask);

            var transport = new StreamClientTransport(
                serverInput: clientToServer.Writer.AsStream(),
                serverOutput: serverToClient.Reader.AsStream(),
                loggerFactory);

            var clientOptions = options?.ClientOptions;
            ElicitationScript? elicitation = null;
            SamplingScript? sampling = null;

            if (options?.EnableElicitation ?? false)
            {
                var existingHandler = clientOptions?.Handlers?.ElicitationHandler;
                if (existingHandler is not null)
                {
                    throw new ArgumentException(
                        "McpProbeHostOptions.EnableElicitation is true, but ClientOptions.Handlers.ElicitationHandler is already set. " +
                        "Remove the handler and use probe.Elicitation instead, or set EnableElicitation to false.",
                        nameof(options));
                }

                elicitation = new ElicitationScript();
                host._elicitation = elicitation;
            }

#pragma warning disable MCP9005 // Checking the caller's own (deprecated) sampling handler before replacing it.
            if (options?.EnableSampling ?? false)
            {
                var existingHandler = clientOptions?.Handlers?.SamplingHandler;
                if (existingHandler is not null)
                {
                    throw new ArgumentException(
                        "McpProbeHostOptions.EnableSampling is true, but ClientOptions.Handlers.SamplingHandler is already set. " +
                        "Remove the handler and use probe.Sampling instead, or set EnableSampling to false.",
                        nameof(options));
                }

                sampling = new SamplingScript();
                host._sampling = sampling;
            }
#pragma warning restore MCP9005

            if (elicitation is not null || sampling is not null)
            {
                clientOptions = CloneClientOptions(clientOptions, elicitation, sampling);
            }

            host._client = await McpClient.CreateAsync(transport, clientOptions, loggerFactory, cancellationToken).ConfigureAwait(false);
            return host;
        }
        catch
        {
            // Clean up, but keep the original exception: it says why the server didn't start.
            try
            {
                if (host is not null)
                {
                    await host.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    serverCts.Dispose();
                    await provider.DisposeAsync().ConfigureAwait(false);
                }
            }
#pragma warning disable CA1031 // A cleanup failure must not hide the startup failure.
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            throw;
        }
    }

    /// <summary>
    /// Builds a copy of <paramref name="clientOptions"/> (or fresh options when <see langword="null"/>) with
    /// <c>Handlers.ElicitationHandler</c> and/or <c>Handlers.SamplingHandler</c> set to handlers backed by
    /// <paramref name="elicitation"/> and <paramref name="sampling"/>, whichever are non-null. For the one not
    /// enabled, the caller's existing handler/capability (if any) is carried over unchanged.
    /// </summary>
    private static McpClientOptions CloneClientOptions(McpClientOptions? clientOptions, ElicitationScript? elicitation, SamplingScript? sampling)
    {
        var baseOptions = clientOptions ?? new McpClientOptions();
        var sourceHandlers = baseOptions.Handlers;
#pragma warning disable MCP9005 // Carries over the caller's own (deprecated) sampling handler unchanged when sampling isn't enabled here.
        var clonedHandlers = new McpClientHandlers
        {
            NotificationHandlers = sourceHandlers?.NotificationHandlers,
            RootsHandler = sourceHandlers?.RootsHandler,
            SamplingHandler = sampling is not null
                ? (request, _, _) => ValueTask.FromResult(sampling.Handle(request!))
                : sourceHandlers?.SamplingHandler,
            ElicitationHandler = elicitation is not null
                ? (request, _) => ValueTask.FromResult(elicitation.Handle(request!))
                : sourceHandlers?.ElicitationHandler,
        };
#pragma warning restore MCP9005

        var sourceCapabilities = baseOptions.Capabilities;
#pragma warning disable MCP9005 // Carries over the caller's own (deprecated) sampling capability unchanged when sampling isn't enabled here.
        var clonedCapabilities = new ClientCapabilities
        {
            Experimental = sourceCapabilities?.Experimental,
            Roots = sourceCapabilities?.Roots,
            Extensions = sourceCapabilities?.Extensions,
            // The script can answer both form and url mode requests, so advertise both unless the caller already
            // chose a narrower elicitation capability.
            Elicitation = elicitation is not null
                ? (sourceCapabilities?.Elicitation ?? new ElicitationCapability
                {
                    Form = new FormElicitationCapability(),
                    Url = new UrlElicitationCapability(),
                })
                : sourceCapabilities?.Elicitation,
            Sampling = sampling is not null
                ? (sourceCapabilities?.Sampling ?? new SamplingCapability())
                : sourceCapabilities?.Sampling,
        };
#pragma warning restore MCP9005

        return new McpClientOptions
        {
            ClientInfo = baseOptions.ClientInfo,
            Capabilities = clonedCapabilities,
            InitializeMeta = baseOptions.InitializeMeta,
            ProtocolVersion = baseOptions.ProtocolVersion,
            InitializationTimeout = baseOptions.InitializationTimeout,
            TimeProvider = baseOptions.TimeProvider,
            DiscoverProbeTimeout = baseOptions.DiscoverProbeTimeout,
            Handlers = clonedHandlers,
        };
    }

    /// <summary>
    /// Checks the server's tool surface against a snapshot file. See <see cref="ToolSnapshot"/> for the workflow.
    /// </summary>
    /// <param name="snapshotPath">The snapshot path. Relative paths resolve against <see cref="SnapshotOptions.Directory"/> or the calling source file's directory.</param>
    /// <param name="options">Snapshot options.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <param name="callerFilePath">Filled in by the compiler.</param>
    /// <returns>The diff between the snapshot and the current surface.</returns>
    /// <exception cref="McpProbeSnapshotException">The check failed.</exception>
    public Task<ToolSurfaceDiff> VerifyToolSnapshotAsync(
        string snapshotPath = ToolSnapshot.DefaultFileName,
        SnapshotOptions? options = null,
        CancellationToken cancellationToken = default,
        [CallerFilePath] string callerFilePath = "") =>
        ToolSnapshot.VerifyAsync(Client, snapshotPath, options, cancellationToken, callerFilePath);

    /// <summary>
    /// Checks the server's tool surface against a snapshot file, using the default file name.
    /// See <see cref="ToolSnapshot"/> for the workflow.
    /// </summary>
    /// <param name="snapshotOptions">Snapshot options.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <param name="callerFilePath">Filled in by the compiler.</param>
    /// <returns>The diff between the snapshot and the current surface.</returns>
    /// <exception cref="McpProbeSnapshotException">The check failed.</exception>
    public Task<ToolSurfaceDiff> VerifyToolSnapshotAsync(
        SnapshotOptions snapshotOptions,
        CancellationToken cancellationToken = default,
        [CallerFilePath] string callerFilePath = "")
    {
        ArgumentNullException.ThrowIfNull(snapshotOptions);
        return VerifyToolSnapshotAsync(ToolSnapshot.DefaultFileName, snapshotOptions, cancellationToken, callerFilePath);
    }

    /// <summary>
    /// Lists the server's tools and lints them, and lints its prompts when the server declares the prompts capability.
    /// </summary>
    /// <param name="options">Lint options.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The lint report. Call <see cref="LintReport.ThrowIfFailed"/> to fail a test on findings.</returns>
    public async Task<LintReport> LintToolsAsync(LintOptions? options = null, CancellationToken cancellationToken = default)
    {
        var contracts = await ListedContracts.ListAsync(Client, options?.LintResources ?? false, cancellationToken).ConfigureAwait(false);
        var surface = ToolSurface.FromTools(contracts.Tools ?? []);
        return ToolLinter.Lint(surface, contracts, options);
    }

    /// <summary>
    /// Stops the server and disposes the client and the server's services.
    /// </summary>
    /// <returns>A task that completes when the server has stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_client is not null)
        {
            await _client.DisposeAsync().ConfigureAwait(false);
        }

        await _serverCts.CancelAsync().ConfigureAwait(false);
        await _clientToServer.Writer.CompleteAsync().ConfigureAwait(false);
        await _serverToClient.Writer.CompleteAsync().ConfigureAwait(false);

        try
        {
            await _serverTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected: the server stops when its token is canceled.
        }

        await _services.DisposeAsync().ConfigureAwait(false);
        _serverCts.Dispose();
    }
}
