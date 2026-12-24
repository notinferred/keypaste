using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Infrastructure;

namespace Keypaste.Mcp;

/// <summary>
/// Everything the server was told on its command line, validated.
/// </summary>
/// <remarks>
/// <para>
/// Read with <see cref="Syntax"/>, the syntax every verb uses, and every rule this configures
/// (<see cref="EntryExposure"/>, <see cref="VaultLocation"/>, <see cref="KeypasteHome"/>) lives in the core.
/// </para>
/// <para>
/// Anything malformed is fatal. A typo in <c>--expose</c> must never leave a <em>different</em>
/// exposure quietly in force than the one the human wrote, because on this path the difference could
/// be a wider one.
/// </para>
/// </remarks>
internal sealed record ServerOptions
{
    private static readonly Option<string[]> _vault = Syntax.Values(
        "--vault",
        "path",
        "a vault to ask, once for each vault this agent may reach, or set KEYPASTE_VAULT; without either, the vault chosen in the keypaste app or with `keypaste use`");

    private static readonly Option<bool> _allVaults = Syntax.Flag(
        "--all-vaults",
        "ask every vault of this computer's local account, as app.toml lists them each time the bridge starts, in place of --vault");

    private static readonly Option<string[]> _expose = Syntax.Values(
        "--expose",
        "glob",
        "what this agent can see at most: a group/title glob reaches whole items, tag:env:<project>[:<stage>] the "
            + "variables of items tagged into it; tag:env:* by default");

    private static readonly Option<string> _clientLabel =
        Syntax.Value("--client-label", "name", "the agent's name: its settings follow it, and the audit log uses it");

    private static readonly Option<bool> _allowRun = Syntax.Flag(
        "--allow-run", "offer the run tool, which starts a command you approve with secrets in its environment if the agent's settings let it run commands; a command can still reveal them");

    private static readonly Option<string> _auditLog = Syntax.Value(
        "--audit-log",
        "path",
        "where this bridge records a call it refuses itself or that no app answered, or set KEYPASTE_HOME; "
            + "the app records the calls it answers in its own log");

    private static readonly Option<string> _approver =
        Syntax.Value("--approver", "name", "which pipe to ask instead of the vault's own, or set KEYPASTE_APPROVER");

    private static readonly Argument<string?> _help = new("help") { Arity = ArgumentArity.ZeroOrOne, Hidden = true };

    private static readonly Command _root = new("keypaste")
    {
        Syntax.Help,
        new Verb(
            "mcp",
            "the MCP server your AI tools start\n\n"
                + "it lets an AI agent ask for one credential, with your approval and a full audit trail. an AI tool starts it; "
                + "you do not run it yourself, and `keypaste setup` connects this computer's AI tools to your vault.\n\n"
                + "nothing is released unless a person says yes to that specific request, or allowed that kind of value for "
                + "agents on this computer. requests go to the keypaste app while it has the vault unlocked, so no agent can cause "
                + "a master password prompt to appear. with the vault not open in the app, every request is denied. `keypaste agents` lists agents and turns run on or off.")
        {
            _help, _vault, _allVaults, _expose, _clientLabel, _allowRun, _auditLog, _approver,
        },
    };

    /// <summary>What <c>keypaste mcp --help</c> prints.</summary>
    internal static string Usage { get; } = Render();

    /// <summary>The vaults this bridge serves, in the order named; none when no vault was named or chosen.</summary>
    /// <remarks>
    /// Each pipe is resolved at startup, so a malformed name is a startup failure; connecting waits for the first call that
    /// needs an answer, as <see cref="ApproverConnection"/> explains.
    /// </remarks>
    internal required IReadOnlyList<BridgeVault> Vaults { get; init; }

    /// <summary>What this server may name at all.</summary>
    internal required EntryExposure Exposure { get; init; }

    /// <summary>keypaste's home, where the app claims each vault it opens.</summary>
    internal required string Home { get; init; }

    /// <summary>Where the audit trail is appended.</summary>
    internal required string AuditPath { get; init; }

    /// <summary>What to call this client in the audit log, or null.</summary>
    internal string? ClientLabel { get; init; }

    /// <summary>Whether <c>--help</c> was asked for.</summary>
    internal bool WantsHelp { get; init; }

    /// <summary>Whether <c>--allow-run</c> was given: the run tool is offered only then.</summary>
    internal bool AllowRun { get; init; }

    /// <summary>Parses the command line of a bridge whose local account holds no vault.</summary>
    internal static bool TryParse(
        string[] argv,
        string? vaultFromEnvironment,
        string? homeFromEnvironment,
        string? approverFromEnvironment,
        string? chosenVault,
        [NotNullWhen(true)] out ServerOptions? options,
        out string error) =>
        TryParse(argv, vaultFromEnvironment, homeFromEnvironment, approverFromEnvironment, chosenVault, static () => [], out options, out error);

    /// <summary>Parses the command line.</summary>
    /// <param name="argv">The arguments, excluding the program name.</param>
    /// <param name="vaultFromEnvironment">The value of <c>KEYPASTE_VAULT</c>, or null.</param>
    /// <param name="homeFromEnvironment">The value of <c>KEYPASTE_HOME</c>, or null.</param>
    /// <param name="approverFromEnvironment">The value of <c>KEYPASTE_APPROVER</c>, or null.</param>
    /// <param name="chosenVault">The vault chosen in <c>app.toml</c>, or null.</param>
    /// <param name="accountVaults">Reads the vaults the local account holds in <c>app.toml</c>, only under <c>--all-vaults</c>.</param>
    /// <param name="options">The parsed options, on success.</param>
    /// <param name="error">A message naming the problem, or empty on success.</param>
    /// <returns><see langword="true"/> when the server may start.</returns>
    internal static bool TryParse(
        string[] argv,
        string? vaultFromEnvironment,
        string? homeFromEnvironment,
        string? approverFromEnvironment,
        string? chosenVault,
        Func<IReadOnlyList<string>> accountVaults,
        [NotNullWhen(true)] out ServerOptions? options,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentNullException.ThrowIfNull(accountVaults);

        options = null;

        string[] args = ["mcp", .. argv];
        var line = _root.Parse(args, Syntax.Parsing);

        if (Syntax.Problem(line, args) is { } problem)
        {
            error = problem;
            return false;
        }

        error = string.Empty;

        if (line.GetValue(Syntax.Help) || line.GetValue(_help) is "help")
        {
            options = Help();
            return true;
        }

        if (line.GetValue(_help) is { } unexpected)
        {
            error = $"unexpected argument '{unexpected}'";
            return false;
        }

        var named = line.GetValue(_vault) ?? [];
        var allVaults = line.GetValue(_allVaults);
        var label = line.GetValue(_clientLabel);
        var auditPath = line.GetValue(_auditLog);
        var approver = line.GetValue(_approver);
        var allowRun = line.GetValue(_allowRun);
        var globs = line.GetValue(_expose) ?? [];

        // No globs means the default, applied here and on purpose. EntryExposure itself treats an
        // empty set as "nothing", so "the user said nothing" can never collapse into "everything".
        if (!EntryExposure.TryCreate(globs.Length == 0 ? [EntryExposure.DefaultGlob] : globs,
                out var exposure, out var globError))
        {
            error = $"--expose: {globError}";
            return false;
        }

        // Held to the owner's rule for agent names, so a label the owner would reject on attach,
        // or that run could not be turned on for, stops the bridge at startup instead.
        if (label is not null && !AgentNames.IsNamed(label))
        {
            error = $"--client-label must be 1 to {AgentNames.MaximumLength} characters with no quote, backslash, slash or control character, and not \"*\"";
            return false;
        }

        // A missing vault is deliberately not fatal. Malformed configuration should stop the
        // server; absent state should not, because a server that starts and says "no vault is
        // configured" is diagnosable, and one that exits leaves the client's log as the only clue.
        List<string> paths = [];

        if (allVaults)
        {
            if (named.Length > 0)
            {
                error = "--all-vaults: it asks every vault of the local account, so it goes with no --vault";
                return false;
            }

            // A pinned pipe is one owner's, so it cannot stand for every vault.
            if (approver is { Length: > 0 } || approverFromEnvironment is { Length: > 0 })
            {
                error = "--approver: it names one vault's owner, so it can't go with --all-vaults";
                return false;
            }

            // The account's list alone, read now: neither KEYPASTE_VAULT nor the chosen vault widens it, and a vault the account
            // no longer holds is not asked once this bridge starts again.
            foreach (var path in accountVaults().Where(held => held.Length > 0).Select(Path.GetFullPath))
            {
                if (!paths.Any(held => PathIdentity.SameFile(held, path)))
                {
                    paths.Add(path);
                }
            }
        }
        else if (named.Length == 0)
        {
            if (VaultLocation.TryResolve(null, vaultFromEnvironment, chosenVault, out var resolved, out _))
            {
                paths.Add(resolved);
            }
        }
        else
        {
            foreach (var path in named.Select(Path.GetFullPath))
            {
                if (!paths.Any(held => PathIdentity.SameFile(held, path)))
                {
                    paths.Add(path);
                }
            }
        }

        if (paths.Count > LocalAccount.MaximumVaults)
        {
            error = $"--vault: at most {LocalAccount.MaximumVaults} vaults";
            return false;
        }

        // A pinned pipe is one owner's, so it cannot stand for several vaults.
        if (paths.Count > 1 && (approver is { Length: > 0 } || approverFromEnvironment is { Length: > 0 }))
        {
            error = "--approver: it names one vault's owner, so it goes with one --vault";
            return false;
        }

        var home = KeypasteHome.Resolve(homeFromEnvironment);
        List<BridgeVault> vaults = [];

        try
        {
            // Checked even with no vault to ask through it, so a malformed name never waits for one.
            _ = ApproverEndpoint.Resolve(approver, approverFromEnvironment, null);

            foreach (var path in paths)
            {
                var identity = VaultIdentity.Of(home, path);
                vaults.Add(new BridgeVault(
                    BridgeVault.NameFor(path, vaults),
                    path,
                    identity.Key,
                    ApproverEndpoint.Resolve(approver, approverFromEnvironment, identity)!,
                    LockedAppEndpoint.NameFor(identity)));
            }
        }
        catch (ArgumentException ex)
        {
            error = $"--approver: {ex.Message}";
            return false;
        }

        if (vaults.Select(vault => ApproverEndpoint.SocketPathProblem(vault.PipeName)).FirstOrDefault(problem => problem is not null) is { } unreachable)
        {
            error = $"keypaste {ApproverEndpoint.OutOfReach}: {unreachable}";
            return false;
        }

        var homeLog = KeypasteHome.AuditPath(homeFromEnvironment);
        var log = auditPath is { Length: > 0 } ? Path.GetFullPath(auditPath) : homeLog;

        options = new ServerOptions
        {
            Vaults = vaults,
            Home = home,
            Exposure = exposure,
            ClientLabel = label,
            AllowRun = allowRun,
            AuditPath = log,
        };

        return true;
    }

    private static string Render()
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        Syntax.WriteHelp(writer, _root.Parse(["mcp"], Syntax.Parsing), text => text, text => text);
        return writer.ToString().TrimEnd();
    }

    private static ServerOptions Help() => new()
    {
        Vaults = [],
        Home = string.Empty,
        Exposure = EntryExposure.Default,
        AuditPath = string.Empty,
        WantsHelp = true,
    };
}
