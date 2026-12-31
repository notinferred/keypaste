using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Keypaste.Core.Settings;
using Keypaste.Messages.Ipc;

namespace Keypaste.Core.Clients;

/// <summary>How keypaste gets itself registered with one MCP client.</summary>
public enum McpWiring
{
    /// <summary>
    /// The client ships its own command for this, and keypaste calls it.
    /// </summary>
    /// <remarks>
    /// Always preferred where it exists: the tool's own command knows its scopes and its schema, and a running Claude
    /// Code rewrites <c>~/.claude.json</c> continuously, so its own command is the one writer that cannot race it.
    /// </remarks>
    OwnCli,

    /// <summary>
    /// The client has no command that adds and removes a server, so keypaste edits its configuration file.
    /// </summary>
    /// <remarks>
    /// keypaste edits only its own entry, keeps the first original beside the file, and checks every other byte before
    /// and after.
    /// </remarks>
    ConfigFile,
}

/// <summary>The operating systems a client runs on.</summary>
[Flags]
public enum McpClientPlatforms
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>Windows.</summary>
    Windows = 1,

    /// <summary>macOS.</summary>
    MacOS = 2,

    /// <summary>Linux.</summary>
    Linux = 4,

    /// <summary>Every platform keypaste runs on.</summary>
    All = Windows | MacOS | Linux,
}

/// <summary>One MCP client keypaste knows how to wire itself into.</summary>
/// <param name="Id">What the user types after <c>--tool</c>, and the audit log's client label.</param>
/// <param name="DisplayName">What the user reads.</param>
/// <param name="Wiring">Whether keypaste calls the tool's command or edits its file.</param>
/// <param name="Executable">
/// The client's own command, for <see cref="McpWiring.OwnCli"/>, found as <see cref="McpClientProgram"/> says. This
/// doubles as the detector: if it is not found or its <c>--version</c> cannot be started, the client is not installed.
/// </param>
public sealed record McpClient(
    string Id,
    string DisplayName,
    McpWiring Wiring,
    string? Executable)
{
    /// <summary>Who signs the program that starts the bridge, for a tool that was tried and found signed; null for any other, whose maker is then unknown.</summary>
    public ToolMaker? Maker { get; init; }

    /// <summary>Whether a part of the tool runs on Node.js, as Cursor's command line does with the editor's own configuration, so its maker's signature can't be asked of every run.</summary>
    internal bool AlsoRunsOnNode { get; init; }

    /// <summary>The platforms the client runs on.</summary>
    public McpClientPlatforms Platforms { get; init; } = McpClientPlatforms.All;

    /// <summary>
    /// The folders the tool's own installers put <see cref="Executable"/> in, searched after <c>PATH</c> by the macOS
    /// app (<see cref="McpClientMachine.LooksInInstallFolders"/>). A leading <c>~/</c> is the machine's home.
    /// </summary>
    public IReadOnlyList<string> InstallFolders { get; init; } = [];

    /// <summary>The file the tool keeps its MCP servers in, which <see cref="McpClientConfig"/> reads.</summary>
    public McpConfigLocation? Configuration { get; init; }

    /// <summary>What follows <c>mcp add</c> and <c>mcp remove</c> to choose the person's own configuration.</summary>
    public IReadOnlyList<string> Scope { get; init; } = [];

    /// <summary>What else <c>mcp add</c> needs, after <see cref="Scope"/>.</summary>
    public IReadOnlyList<string> AddOptions { get; init; } = [];

    /// <summary>Whether the program goes before <c>--</c> and only its arguments after it, as Gemini CLI reads them.</summary>
    public bool ProgramBeforeSeparator { get; init; }

    /// <summary>For a client configured by file, whether its entry names its transport, <c>"type": "stdio"</c>.</summary>
    public bool TypedEntry { get; init; }

    /// <summary>For a client configured by file, a command of its own whose presence on <c>PATH</c> shows it is installed. It is never started.</summary>
    public string? Launcher { get; init; }

    /// <summary>For a client configured by file, its app bundle, which the macOS app looks for in <c>/Applications</c> and <c>~/Applications</c>.</summary>
    public string? MacApp { get; init; }

    /// <summary>What the client expands in a server's command and arguments on every platform, so a registration holding it would start something else.</summary>
    public IReadOnlyList<string> Expands { get; init; } = [];

    /// <summary>What the client also expands on Windows.</summary>
    public IReadOnlyList<string> ExpandsOnWindows { get; init; } = [];

    /// <summary>Whether the client starts MCP servers only in folders the person has trusted.</summary>
    public bool StartsOnlyInTrustedFolders { get; init; }

    /// <summary>How the client can be told not to ask its own question before <c>find</c> and <c>ask</c>; null when it can't be limited to those two.</summary>
    public McpOwnQuestionFormat? OwnQuestion { get; init; }

    /// <summary>The file <see cref="OwnQuestion"/> is kept in on a machine, or null when the machine doesn't say where.</summary>
    public Func<McpClientMachine, string?>? OwnQuestionFile { get; init; }

    /// <summary>What makes a client that is already open notice that keypaste was added or removed; null where its documentation names nothing.</summary>
    public string? LoadStep { get; init; }

    /// <summary>What a person types in the client so it loads keypaste while it is open, or null where it has to be started again.</summary>
    public string? LoadCommand { get; init; }

    /// <summary>Whether its agent can run a command or edit a file on this computer once the person allows it, so it can set keypaste up when asked.</summary>
    public bool CanSetItselfUp { get; init; } = true;

    /// <summary>The link the client opens to add keypaste itself, which <see cref="McpInstallLink"/> composes.</summary>
    public McpInstallLinkFormat InstallLink { get; init; }

    /// <summary>Whether the client runs on <paramref name="platform"/>.</summary>
    public bool RunsOn(McpClientPlatform platform) => (Platforms & Flag(platform)) != 0;

    /// <summary>What the client expands on <paramref name="platform"/>.</summary>
    public IReadOnlyList<string> ExpansionMarkers(McpClientPlatform platform) =>
        platform == McpClientPlatform.Windows ? [.. Expands, .. ExpandsOnWindows] : Expands;

    /// <summary>The arguments that register keypaste with this client.</summary>
    /// <remarks>
    /// The server argv follows <c>--</c> so nothing in it can be read as a flag of the client's own command, because a
    /// vault path is user data and may begin with a dash. Gemini CLI takes the program before <c>--</c>, and that is an
    /// absolute path, which never does.
    /// </remarks>
    public IReadOnlyList<string> AddArguments(McpServerRegistration server)
    {
        ArgumentNullException.ThrowIfNull(server);

        var line = server.CommandLine();
        List<string> arguments = ["mcp", "add", .. Scope, .. AddOptions, McpClientCatalog.ServerName];

        if (ProgramBeforeSeparator)
        {
            arguments.AddRange([line[0], "--", .. line.Skip(1)]);
        }
        else
        {
            arguments.AddRange(["--", .. line]);
        }

        return arguments;
    }

    /// <summary>The arguments that remove keypaste from this client, leaving the rest alone.</summary>
    public IReadOnlyList<string> RemoveArguments() => ["mcp", "remove", .. Scope, McpClientCatalog.ServerName];

    /// <summary>Claude Code's ID.</summary>
    public const string ClaudeCodeId = "claude-code";

    internal const string ClaudeDesktopId = "claude-desktop";

    private static McpClientPlatforms Flag(McpClientPlatform platform) => platform switch
    {
        McpClientPlatform.Windows => McpClientPlatforms.Windows,
        McpClientPlatform.MacOS => McpClientPlatforms.MacOS,
        _ => McpClientPlatforms.Linux,
    };
}

/// <summary>How a client starts the bridge: an executable and any arguments that come before ours.</summary>
/// <param name="Path">Absolute path to <c>keypaste</c>, or to the Linux link that starts the AppImage carrying it.</param>
/// <param name="Arguments">What selects the bridge: <see cref="McpServerLocator.BridgeArgument"/>.</param>
public sealed record McpServerCommand(string Path, IReadOnlyList<string> Arguments);

/// <summary>What a registration fixes with the bridge's own flags rather than leaving to the environment it starts in.</summary>
/// <param name="VaultPaths">
/// The vaults for <c>--vault</c>, one flag each, which the tool may reach through one bridge; none so the bridge uses the
/// vault the person chose, or every vault of the local account under <see cref="AllVaults"/>.
/// </param>
/// <param name="AuditLogPath">The log for <c>--audit-log</c>, or null for the one under the bridge's own home.</param>
/// <param name="ApproverName">The pipe for <c>--approver</c>, or null for the one the bridge derives; only with one vault.</param>
public sealed record McpServerPins(IReadOnlyList<string> VaultPaths, string? AuditLogPath, string? ApproverName)
{
    /// <summary>Nothing pinned: the bridge follows the chosen vault, under the home it resolves.</summary>
    public static McpServerPins None { get; } = new(VaultPaths: [], AuditLogPath: null, ApproverName: null);

    /// <summary>Every vault of the local account, as the bridge reads them at each start, under the home it resolves.</summary>
    public static McpServerPins EveryVault { get; } = None with { AllVaults = true };

    /// <summary>Whether <c>--all-vaults</c> is pinned in place of any <c>--vault</c>.</summary>
    public bool AllVaults { get; init; }

    /// <summary>Whether the two pin the same vaults, in order, or both every vault, the same log and the same pipe.</summary>
    public bool Equals(McpServerPins? other) =>
        other is not null
        && AllVaults == other.AllVaults
        && VaultPaths.SequenceEqual(other.VaultPaths, StringComparer.Ordinal)
        && string.Equals(AuditLogPath, other.AuditLogPath, StringComparison.Ordinal)
        && string.Equals(ApproverName, other.ApproverName, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(AllVaults, VaultPaths.Count, AuditLogPath, ApproverName);
}

/// <summary>
/// What keypaste asks a client to launch: the bridge, and the flags that bound it.
/// </summary>
/// <remarks>
/// The bridge is registered with no <c>--expose</c>, because what an agent with a name sees, gets and runs
/// is decided by the vault it asks, for every request.
/// </remarks>
/// <param name="Server">How to start <c>keypaste mcp</c>.</param>
/// <param name="VaultPaths">The absolute vaults the bridge is pinned to, each with a <c>--vault</c> of its own; none for none.</param>
/// <param name="AuditLogPath">The absolute log the bridge is pinned to with <c>--audit-log</c>, or null for none.</param>
/// <param name="ApproverName">The pipe the bridge is pinned to with <c>--approver</c>, or null for none.</param>
/// <param name="ClientLabel">What this client is called in the audit log.</param>
/// <param name="Expose">The globs a registration made before holds, or none.</param>
public sealed record McpServerRegistration(
    McpServerCommand Server,
    IReadOnlyList<string> VaultPaths,
    string? AuditLogPath,
    string? ApproverName,
    string ClientLabel,
    IReadOnlyList<string> Expose)
{
    /// <summary>The longest label the audit log keeps as written.</summary>
    public const int MaximumLabelLength = 64;

    /// <summary>Whether the bridge is started with <c>--all-vaults</c>, reaching every vault of the local account it reads at each start.</summary>
    public bool AllVaults { get; init; }

    /// <summary>
    /// Builds a registration the bridge will accept, or says why not before anything is written.
    /// </summary>
    /// <remarks>
    /// The globs go through the bridge's own <see cref="EntryExposure"/> rule and the approver through
    /// <see cref="ApproverEndpoint"/>'s, because a client configured with one the bridge refuses would fail on every
    /// launch, far from the person who typed it. A label must survive the audit log's sanitizer unchanged, so the name a
    /// person chose is the name the log and the prompt show.
    /// </remarks>
    public static bool TryCreate(
        McpServerCommand server,
        McpServerPins pins,
        string clientLabel,
        IReadOnlyList<string> expose,
        [NotNullWhen(true)] out McpServerRegistration? registration,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(pins);
        ArgumentNullException.ThrowIfNull(clientLabel);
        ArgumentNullException.ThrowIfNull(expose);

        registration = null;

        if (clientLabel.Length == 0 || EntryNameSanitizer.Sanitize(clientLabel, MaximumLabelLength).WasAltered)
        {
            error = $"a label is 1 to {MaximumLabelLength} characters the audit log keeps as written: "
                + "no control, invisible or structural characters";
            return false;
        }

        if (expose.Count > 0 && !EntryExposure.TryCreate(expose, out _, out var globError))
        {
            error = $"what agents can see: {globError}";
            return false;
        }

        if (pins.ApproverName is { } approver && !ApproverEndpoint.IsValidName(approver, out var approverError))
        {
            error = $"approver: {approverError}";
            return false;
        }

        // The bridge refuses one pipe for several vaults, since it is one owner's.
        if (pins.ApproverName is not null && (pins.VaultPaths.Count > 1 || pins.AllVaults))
        {
            error = "approver: it names one vault's owner, so it goes with one vault";
            return false;
        }

        if (pins.AllVaults && pins.VaultPaths.Count > 0)
        {
            error = "all vaults: it reaches every vault of the local account, so it names none";
            return false;
        }

        if (pins.VaultPaths.Count > LocalAccount.MaximumVaults)
        {
            error = $"at most {LocalAccount.MaximumVaults} vaults";
            return false;
        }

        registration = new McpServerRegistration(
            server,
            [.. pins.VaultPaths.Where(path => path.Length > 0).Select(System.IO.Path.GetFullPath).Distinct(StringComparer.Ordinal)],
            Absolute(pins.AuditLogPath),
            pins.ApproverName,
            clientLabel,
            [.. expose])
        {
            AllVaults = pins.AllVaults,
        };
        error = string.Empty;
        return true;
    }

    /// <summary>The full argv a client should launch, executable first.</summary>
    public IReadOnlyList<string> CommandLine()
    {
        List<string> line = [Server.Path, .. Server.Arguments];

        if (AllVaults)
        {
            line.Add(McpVaultReach.AllVaultsOption);
        }

        foreach (var vault in VaultPaths)
        {
            line.Add(McpVaultReach.VaultOption);
            line.Add(vault);
        }

        if (AuditLogPath is not null)
        {
            line.Add("--audit-log");
            line.Add(AuditLogPath);
        }

        if (ApproverName is not null)
        {
            line.Add("--approver");
            line.Add(ApproverName);
        }

        line.Add("--client-label");
        line.Add(ClientLabel);

        foreach (var glob in Expose)
        {
            line.Add("--expose");
            line.Add(glob);
        }

        return line;
    }

    /// <summary>The entry a client configured by file starts the bridge from.</summary>
    /// <param name="typed">Whether the entry names its transport, as VS Code's does.</param>
    public JsonObject FileEntry(bool typed)
    {
        var entry = new JsonObject();

        if (typed)
        {
            entry["type"] = "stdio";
        }

        entry["command"] = Server.Path;
        entry["args"] = new JsonArray([.. CommandLine().Skip(1).Select(argument => (JsonNode?)JsonValue.Create(argument))]);

        return entry;
    }

    private static string? Absolute(string? path) => string.IsNullOrEmpty(path) ? null : System.IO.Path.GetFullPath(path);
}

/// <summary>Every client keypaste knows about, and nothing about this machine.</summary>
/// <remarks>
/// Pure on purpose: it holds the knowledge, and <see cref="McpClientSetup"/> does the probing and
/// the running for both <c>keypaste setup</c> and the desktop's Connect (the one-core rule in docs/ARCHITECTURE.md).
/// </remarks>
public static class McpClientCatalog
{
    /// <summary>The name keypaste registers itself under, in every client.</summary>
    public const string ServerName = "keypaste";

    /// <summary>
    /// The clients, in the order <c>keypaste setup</c> reports them: those with a command of their own, then those
    /// configured by file.
    /// </summary>
    public static IReadOnlyList<McpClient> All { get; } =
    [
        new(McpClient.ClaudeCodeId, "Claude Code", McpWiring.OwnCli, "claude")
        {
            Maker = ToolMaker.Anthropic,
            // The native installer, then the Homebrew cask (code.claude.com/docs/en/setup).
            InstallFolders = ["~/.local/bin", "/opt/homebrew/bin", "/usr/local/bin"],
            Configuration = McpConfigLocation.ClaudeCode,
            LoadStep = "start a new Claude Code session",
            OwnQuestion = McpOwnQuestionFormat.AllowedTools,
            OwnQuestionFile = McpConfigLocation.ClaudeCodeSettings,
            Scope = ["--scope", "user"],
            AddOptions = ["--transport", "stdio"],
            Expands = ["${"],
        },
        new("codex", "Codex", McpWiring.OwnCli, "codex")
        {
            Maker = ToolMaker.OpenAI,
            // The standalone installer, then the Homebrew cask and npm under Homebrew's or nodejs.org's Node (github.com/openai/codex).
            InstallFolders = ["~/.local/bin", "/opt/homebrew/bin", "/usr/local/bin"],
            Configuration = McpConfigLocation.Codex,
            LoadStep = "start a new Codex session",
            OwnQuestion = McpOwnQuestionFormat.ToolTables,
            OwnQuestionFile = McpConfigLocation.Codex.PathOn,
        },
        new("gemini-cli", "Gemini CLI", McpWiring.OwnCli, "gemini")
        {
            // npm under Homebrew's or nodejs.org's Node and Homebrew, then MacPorts (github.com/google-gemini/gemini-cli).
            InstallFolders = ["/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin"],
            Configuration = McpConfigLocation.GeminiCli,
            LoadStep = "enter /mcp reload in Gemini CLI",
            LoadCommand = "/mcp reload",
            OwnQuestion = McpOwnQuestionFormat.PolicyFile,
            OwnQuestionFile = McpConfigLocation.GeminiPolicy,
            Scope = ["--scope", "user"],
            ProgramBeforeSeparator = true,
            Expands = ["$"],
            ExpandsOnWindows = ["%"],
            StartsOnlyInTrustedFolders = true,
        },
        new("devin", "Devin", McpWiring.OwnCli, "devin")
        {
            // Its install script, then the Homebrew cask devin-cli (docs.devin.ai).
            InstallFolders = ["~/.local/bin", "/opt/homebrew/bin", "/usr/local/bin"],
            Configuration = McpConfigLocation.Devin,
            LoadStep = "start a new Devin session",
            OwnQuestion = McpOwnQuestionFormat.AllowedTools,
            OwnQuestionFile = McpConfigLocation.DevinSettings,
            Scope = ["-s", "user"],
            Expands = ["${"],
        },
        new("vscode", "VS Code", McpWiring.ConfigFile, Executable: null)
        {
            Configuration = McpConfigLocation.VsCode,
            TypedEntry = true,
            Launcher = "code",
            MacApp = "Visual Studio Code.app",
            Expands = ["${"],
            InstallLink = McpInstallLinkFormat.VsCode,
        },
        new("cursor", "Cursor", McpWiring.ConfigFile, Executable: null)
        {
            Maker = ToolMaker.Anysphere,
            AlsoRunsOnNode = true,
            Configuration = McpConfigLocation.Cursor,
            LoadStep = "restart Cursor",
            Launcher = "cursor",
            MacApp = "Cursor.app",
            Expands = ["${"],
            InstallLink = McpInstallLinkFormat.Cursor,
        },
        new(McpClient.ClaudeDesktopId, "Claude Desktop", McpWiring.ConfigFile, Executable: null)
        {
            Platforms = McpClientPlatforms.Windows | McpClientPlatforms.MacOS,
            Configuration = McpConfigLocation.ClaudeDesktop,
            LoadStep = "restart Claude Desktop",
            CanSetItselfUp = false,
            MacApp = "Claude.app",
        },
    ];

    /// <summary>The clients that run on <paramref name="platform"/>, in the order <see cref="All"/> has them.</summary>
    public static IReadOnlyList<McpClient> For(McpClientPlatform platform) => [.. All.Where(client => client.RunsOn(platform))];

    /// <summary>Finds a client by the id a user typed, or null.</summary>
    public static McpClient? Find(string id)
    {
        foreach (var client in All)
        {
            if (string.Equals(client.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return client;
            }
        }

        return null;
    }
}
