using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Launch;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Infrastructure;
using Keypaste.Local;
using Keypaste.Mcp.Tools;
using Keypaste.Messages.Ipc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp;

/// <summary>
/// The MCP bridge, which <c>keypaste mcp</c> enters through <see cref="RunAsync"/> before any vault
/// access: five tools over stdio, denying everything.
/// </summary>
/// <remarks>
/// <para>
/// Started by an MCP client rather than by a person — see <c>docs/mcp-setup.md</c>. While it serves,
/// its stdin and stdout are the JSON-RPC stream, which is why nothing but the help it prints instead
/// of serving may write to <see cref="Console.Out"/>: one stray line corrupts the protocol and the
/// failure looks like the client is broken. Diagnostics go to <see cref="Console.Error"/>, which
/// Claude Desktop captures in <c>mcp-server-keypaste.log</c>.
/// </para>
/// <para>
/// No <c>ILoggerFactory</c> is supplied, deliberately: the SDK's usual sample wires a console logger,
/// whose default target is standard output. Passing null removes the possibility rather than
/// configuring around it.
/// </para>
/// </remarks>
public static class BridgeEntry
{
    internal const int ExitSuccess = 0;
    internal const int ExitRefusedToStart = 1;

    private static readonly TimeSpan _announceEvery = TimeSpan.FromSeconds(30);

    public static async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        _ = MemoryDumps.TryPrevent();

        var home = Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable);

        if (!ServerOptions.TryParse(
                args,
                Environment.GetEnvironmentVariable(VaultLocation.EnvironmentVariable),
                home,
                Environment.GetEnvironmentVariable(ApproverEndpoint.EnvironmentVariable),
                ChosenVault.Read(home),
                () => LocalAccount.Vaults(home),
                out var options,
                out var error))
        {
            await Console.Error.WriteLineAsync($"keypaste mcp: {error}").ConfigureAwait(false);
            await Console.Error.WriteLineAsync("see keypaste mcp --help").ConfigureAwait(false);
            return ExitRefusedToStart;
        }

        if (options.WantsHelp)
        {
            await Console.Out.WriteLineAsync(ServerOptions.Usage).ConfigureAwait(false);
            return ExitSuccess;
        }

        // The audit log is a precondition, so an unwritable one stops the server rather than
        // surfacing later as a mysterious per-call refusal (docs/security-model.md laws 3 and 7).
        if (!AuditLog.TryOpen(options.AuditPath, TimeProvider.System, out var audit, out var auditError))
        {
            await Console.Error.WriteLineAsync($"keypaste mcp: {auditError}").ConfigureAwait(false);
            return ExitRefusedToStart;
        }

        using (audit)
        {
            if (audit.TightenedPermissions)
            {
                await Console.Error
                    .WriteLineAsync($"keypaste mcp: tightened permissions on {audit.Path} to owner-only.")
                    .ConfigureAwait(false);
            }

            await ServeAsync(options, audit, KeypasteHome.Resolve(home)).ConfigureAwait(false);
        }

        return ExitSuccess;
    }

    private static async Task ServeAsync(ServerOptions options, AuditLog audit, string home)
    {
        // Windows answers only while no read waits on the input.
        if (OperatingSystem.IsWindows())
        {
            _ = InputPeer.OfThisProcess();
        }

        using var inputEnded = new CancellationTokenSource();

        // Nothing connects here: a client spawns the bridge long before anybody unlocks the vault, so
        // each owner is reached on the first call that needs it, and told the bridge is loaded once the client has said who it is.
        // A request that finds keypaste closed starts the app installed with this bridge, which opens no vault (law 11).
        // Each attach says who the client is once the handshake has named it, for the owners' display alone (THREATS.md T-3).
        McpServer? named = null;
        await using var vaults = BridgeVaults.Connect(options, inputEnded.Token, ClosedApp.ForThisProcess(home), () => named is null ? null : McpAudit.AttachIdentity(named.ClientInfo, options), InputPeer.OfThisProcess);

        // Every child of this process is a run's, or the app a request started, which is spared, so orphans a run leaves behind can be found.
        CapturedLaunch.AdoptOrphans();

        var handOvers = new HandOvers(TimeProvider.System);
        var serverOptions = McpOptionsFor(options, vaults, audit, handOvers);
        Task? announcing = null;
        serverOptions.Handlers.NotificationHandlers =
        [
            new(NotificationMethods.InitializedNotification, (_, _) =>
            {
                announcing ??= vaults.AnnounceAsync(_announceEvery);
                return ValueTask.CompletedTask;
            }),
        ];

        await using var written = new StdioServerTransport(serverOptions, loggerFactory: null);
        await using var transport = new HandingTransport(written, handOvers);
        await using var server = McpServer.Create(transport, serverOptions, loggerFactory: null, serviceProvider: null);
        named = server;

        // The server waits for the calls in flight once the client closes standard input, so a call
        // still waiting for the owner is withdrawn then, as one the client gives up on is.
        _ = EndWithInputAsync(transport.MessageReader.Completion, inputEnded);

        await server.RunAsync().ConfigureAwait(false);

        if (announcing is not null)
        {
            await inputEnded.CancelAsync().ConfigureAwait(false);
            await announcing.ConfigureAwait(false);
        }
    }

    /// <summary>What the bridge tells an MCP client it is, and the whole set of tools it serves over <paramref name="vaults"/>.</summary>
    /// <param name="options">How the bridge was started.</param>
    /// <param name="vaults">The vaults every tool reaches.</param>
    /// <param name="audit">Where each tool records the calls no owner recorded.</param>
    /// <param name="handOvers">Where an answer that gives a value waits for its write, by a <see cref="HandingTransport"/> over the same ones.</param>
    /// <param name="listing">Where find's overview reads names, when not from <paramref name="vaults"/>.</param>
    internal static McpServerOptions McpOptionsFor(ServerOptions options, BridgeVaults vaults, AuditLog audit, HandOvers handOvers, BridgeVaults? listing = null)
    {
        var serverOptions = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "keypaste", Version = CoreInfo.Version },
            ServerInstructions = ToolText.ServerInstructions
                + (vaults.Several ? ToolText.VaultsInstructions : string.Empty),
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            ToolCollection = [],
        };

        serverOptions.Filters.Message.IncomingFilters.Add(ReadableRequests.Filter);

        // Registered explicitly rather than by scanning the assembly: these are the whole surface.
        serverOptions.ToolCollection.Add(new FindTool(vaults, listing ?? vaults, options, audit));
        serverOptions.ToolCollection.Add(new RunTool(options, vaults, audit));

        // The save reply omits the value the person enters for an agent (docs/security-model.md law 2).
        serverOptions.ToolCollection.Add(new AskTool(options, vaults, audit, handOvers));
        serverOptions.ToolCollection.Add(new SaveTool(options, vaults, audit));
        serverOptions.ToolCollection.Add(new ChangeTool(options, vaults, audit));
        serverOptions.Handlers.CallToolHandler = RetiredTools.AnswerAsync;

        return serverOptions;
    }

    /// <summary>Cancels <paramref name="inputEnded"/> once the transport has handed over the last message the client sent.</summary>
    /// <param name="read">Completes when the client's input has ended and every message in it was read.</param>
    /// <param name="inputEnded">What withdraws the exchanges still in flight.</param>
    private static async Task EndWithInputAsync(Task read, CancellationTokenSource inputEnded)
    {
        try
        {
            await read.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Input that ended on an error has ended all the same.
        }

        try
        {
            await inputEnded.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The bridge had already finished, so nothing was left in flight to withdraw.
        }
    }
}
