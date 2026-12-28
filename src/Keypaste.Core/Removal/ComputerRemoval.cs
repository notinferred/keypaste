using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Processes;

namespace Keypaste.Core.Removal;

/// <summary>What removing keypaste from this computer takes out.</summary>
public enum RemovalKind
{
    /// <summary>keypaste's entry in an AI tool's configuration.</summary>
    AiTool,

    /// <summary>keypaste's manifest where a browser looks for the program its extension starts.</summary>
    Browser,

    /// <summary>The link a terminal finds <c>keypaste</c> through.</summary>
    TerminalLink,

    /// <summary>The entry that starts the app at login.</summary>
    OpenAtLogin,

    /// <summary>On Linux, the entry and default that hand <c>keypaste:</c> links to the app.</summary>
    LinkHandler,

    /// <summary>On Linux, the applications menu's entry and icons a bare AppImage wrote.</summary>
    MenuEntry,

    /// <summary>On Windows, the Windows Hello key quick unlock made.</summary>
    WindowsHelloKey,

    /// <summary>On macOS, the keys Touch ID's quick unlock left in the keychain.</summary>
    TouchIdKeys,
}

/// <summary>One thing keypaste added to this computer.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Name">How the person knows it: the AI tool's name, the browsers that share one manifest, the link's path, Open at login, <c>keypaste:</c> links, the applications menu, Windows Hello key, or Touch ID keys.</param>
public sealed record RemovalStep(RemovalKind Kind, string Name)
{
    /// <summary>Gets where a replacement kept what was at the terminal link's path, which its removal puts back; otherwise null.</summary>
    public string? Restores { get; init; }

    /// <summary>Gets whether removing it asks for an administrator's password.</summary>
    public bool AsksForAdministrator { get; init; }

    /// <summary>Gets whether it is keypaste's place in another program, an AI tool or a browser.</summary>
    public bool Connects => Kind is RemovalKind.AiTool or RemovalKind.Browser;

    /// <summary>Gets each program its name joins: the browsers that share one manifest apart, everything else itself.</summary>
    internal IReadOnlyList<string> Products => Browser is { } browser ? [browser.ToString(), .. SharesWith.Select(other => other.ToString())] : [Name];

    internal IReadOnlyList<HostBrowser> SharesWith { get; init; } = [];

    internal McpClient? Tool { get; init; }

    internal McpSetupPlan? ToolPlan { get; init; }

    internal HostBrowser? Browser { get; init; }
}

/// <summary>Something a removal leaves as it is, and why.</summary>
/// <param name="Name">How the person knows it, as <see cref="RemovalStep.Name"/>.</param>
/// <param name="Reason">Why keypaste leaves it.</param>
public sealed record RemovalNote(string Name, string Reason);

/// <summary>An AI tool keypaste can't be taken out of, which the person does by hand; it never holds the rest of the removal back.</summary>
/// <param name="Tool">The tool's name.</param>
/// <param name="Reason">Why keypaste can't, or why it cannot tell whether it is there.</param>
/// <param name="Holds">Whether the tool's settings were read and hold keypaste; false when they could not be read.</param>
/// <param name="Entry">What to delete in the file, as the person finds it there.</param>
/// <param name="Path">The tool's settings file, or null when keypaste cannot tell which one it reads.</param>
public sealed record ToolLeft(string Tool, string Reason, bool Holds, string Entry, string? Path);

/// <summary>The copy of an AI tool's settings file as it was before keypaste.</summary>
/// <param name="Tool">The AI tool's name.</param>
/// <param name="Path">Where the copy is.</param>
public sealed record ToolOriginal(string Tool, string Path);

/// <summary>What a removal would take out, read when asked.</summary>
/// <param name="Steps">What it removes, AI tools first, then browsers, the terminal link, Open at login, <c>keypaste:</c> links, the applications menu's entry, the Windows Hello key and Touch ID keys.</param>
/// <param name="Unchecked">What keypaste could not read, but for an AI tool, so it cannot tell whether keypaste is there, and leaves; the removal is then unfinished.</param>
/// <param name="LeftAlone">What sits where keypaste writes but is not what keypaste wrote, such as the person's own login entry, and a quick unlock key keypaste could not check, which opens nothing by itself; each stays without leaving the removal unfinished.</param>
public sealed record RemovalPlan(IReadOnlyList<RemovalStep> Steps, IReadOnlyList<RemovalNote> Unchecked, IReadOnlyList<RemovalNote> LeftAlone)
{
    /// <summary>Gets the AI tools already known to be left for the person, none of them a step.</summary>
    public IReadOnlyList<ToolLeft> ToolsLeft { get; init; } = [];

    /// <summary>Gets whether there is nothing to remove, by keypaste or by hand from an AI tool.</summary>
    public bool IsEmpty => Steps.Count == 0 && ToolsLeft.Count == 0;

    /// <summary>Gets the AI tools whose settings file keypaste copied before its first change, each with where that copy is, which stays.</summary>
    public IReadOnlyList<ToolOriginal> Originals { get; init; } = [];

    /// <summary>Gets each AI tool and browser it disconnects from keypaste, by name.</summary>
    public IReadOnlyList<string> Connected => [.. Steps.Where(step => step.Connects).SelectMany(step => step.Products)];

    /// <summary>Gets what it removes of keypaste's own, such as the terminal link and Open at login.</summary>
    public IReadOnlyList<RemovalStep> Own => [.. Steps.Where(step => !step.Connects)];
}

/// <summary>What removing one step did.</summary>
/// <param name="Step">The step.</param>
/// <param name="Reason">Why it is still there, for the person; null when it is gone.</param>
public sealed record RemovalResult(RemovalStep Step, string? Reason)
{
    /// <summary>Gets whether it is gone.</summary>
    public bool Removed => Reason is null;

    /// <summary>Gets the AI tool the person takes keypaste out of by hand, when the step was one and keypaste is still there; otherwise null.</summary>
    public ToolLeft? ToolLeft { get; init; }

    /// <summary>Gets whether the terminal link's removal put back what was at its path before keypaste.</summary>
    public bool Restored { get; init; }
}

/// <summary>
/// Removes what keypaste added to this computer outside its own folder: its entry in each AI tool, its manifest in each
/// browser, the terminal link it wrote, Open at login, on Linux the handler for <c>keypaste:</c> links and a bare AppImage's menu entry, on Windows its Windows Hello key, and on macOS Touch ID's keys. Vaults, their backups and <c>~/.keypaste</c> are never touched; <see cref="AppRemoval"/> removes keypaste itself and its folder.
/// </summary>
/// <remarks>
/// Each part is removed by the code that adds it, so a removal touches exactly what keypaste would: a tool's own command or
/// keypaste's entry in its file, keypaste's manifest and never another program's, a link only while keypaste wrote it, and a
/// login entry only while it is exactly what keypaste writes.
/// </remarks>
public sealed class ComputerRemoval
{
    private const string _openAtLogin = "Open at login";
    private const string _links = "keypaste: links";
    private const string _helloKey = "Windows Hello key";
    private const string _menu = "the applications menu";
    private const string _touchIdKeys = "Touch ID keys";

    private readonly McpClientMachine _machine;
    private readonly IProcessRunner _runner;

    /// <summary>Initializes a removal from one user's computer.</summary>
    /// <param name="machine">Where the AI tools and their files are.</param>
    /// <param name="runner">Runs the own command of each AI tool keypaste is taken out of, as it is removed.</param>
    public ComputerRemoval(McpClientMachine machine, IProcessRunner runner)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(runner);

        _machine = machine;
        _runner = runner;
    }

    /// <summary>Gets the browsers' manifests; null where there are none, or where <see cref="BrowsersUnreadable"/> says why they could not be read.</summary>
    public BrowserHosts? Browsers { get; init; }

    /// <summary>Gets why the browsers' manifests could not be read, which leaves browser fill unchecked; null when they could.</summary>
    public string? BrowsersUnreadable { get; init; }

    /// <summary>Gets the terminal link, or null where keypaste writes none.</summary>
    public ICliLink? TerminalLink { get; init; }

    /// <summary>Gets the login entry, or null where there is no per-user mechanism.</summary>
    public ILoginItem? Login { get; init; }

    /// <summary>Gets the handler for <c>keypaste:</c> links, or null where keypaste writes none.</summary>
    public XdgLinkHandler? LinkHandler { get; init; }

    /// <summary>Gets keypaste's Windows Hello key, or null where keypaste makes none.</summary>
    public IWindowsHelloKey? WindowsHelloKey { get; init; }

    /// <summary>Gets the applications menu's entry a bare AppImage writes, or null where keypaste writes none.</summary>
    public XdgMenuEntry? MenuEntry { get; init; }

    /// <summary>Gets Touch ID's keys in the keychain, or null where this program cannot reach them.</summary>
    public ITouchIdKeys? TouchIdKeys { get; init; }

    /// <summary>Finds what keypaste added, starting no AI tool: each one's own settings file says whether it holds keypaste.</summary>
    /// <returns>What a removal would take out, and the tools it can't take keypaste out of. A tool whose command turns out not to start is among the steps, and <see cref="Remove"/> says so.</returns>
    public RemovalPlan Plan()
    {
        var steps = new List<RemovalStep>();
        var unread = new List<RemovalNote>();
        var leftAlone = new List<RemovalNote>();
        var toolsLeft = new List<ToolLeft>();

        foreach (var client in McpClientCatalog.For(_machine.Platform))
        {
            // The settings first: a tool that holds nothing is no one's concern, and one that holds keypaste is, found or not.
            var reading = McpClientConfig.Read(client, _machine);

            if (reading.Presence == McpEntryPresence.Absent)
            {
                continue;
            }

            var detection = McpClientSetup.Locate(client, _machine);

            if (reading.Presence == McpEntryPresence.Unknown)
            {
                if (reading.Path is not null || detection.Found)
                {
                    toolsLeft.Add(LeftIn(client, reading, reading.Reason!));
                }
            }
            else if (detection is { Found: true, Problem: null })
            {
                steps.Add(new RemovalStep(RemovalKind.AiTool, client.DisplayName) { Tool = client, ToolPlan = McpClientSetup.Remove(client, detection, reading) });
            }
            else
            {
                toolsLeft.Add(LeftIn(client, reading, detection.Problem ?? $"its command, {client.Executable}, was not found"));
            }
        }

        // Browsers that read one manifest are one step, named together.
        var named = new HashSet<HostBrowser>();

        if (BrowsersUnreadable is { } unreadable)
        {
            unread.Add(new RemovalNote("browser fill", unreadable));
        }

        foreach (var status in Browsers?.Read() ?? [])
        {
            if (!named.Contains(status.Browser) && Browsers!.HoldsKeypastes(status.Browser))
            {
                named.Add(status.Browser);
                named.UnionWith(status.SharesWith);
                steps.Add(new RemovalStep(RemovalKind.Browser, string.Join(" and ", [status.Browser, .. status.SharesWith])) { Browser = status.Browser, SharesWith = status.SharesWith });
            }
        }

        if (TerminalLink?.Read() is { State: CliLinkState.ThisCopy or CliLinkState.OtherCopy } link)
        {
            steps.Add(new RemovalStep(RemovalKind.TerminalLink, link.LinkPath) { Restores = link.BackupExists ? link.BackupPath : null, AsksForAdministrator = TerminalLink.RemovalAsksForAdministrator });
        }

        Look(Login?.Entry, RemovalKind.OpenAtLogin, _openAtLogin, Login?.Place);
        Look(LinkHandler?.Entry, RemovalKind.LinkHandler, _links, LinkHandler?.EntryPath);
        Look(MenuEntry?.Entry, RemovalKind.MenuEntry, _menu, MenuEntry?.EntryPath);

        switch (WindowsHelloKey?.Read())
        {
            case { Presence: WindowsHelloKeyPresence.Present }:
                steps.Add(new RemovalStep(RemovalKind.WindowsHelloKey, _helloKey));
                break;
            case { Presence: WindowsHelloKeyPresence.Unknown } reading:
                leftAlone.Add(Unchecked(_helloKey, reading.Reason ?? "Windows did not say whether keypaste's key is there"));
                break;
        }

        string? keychainUnread = null;

        if (TouchIdKeys is { } keys && keys.Any(out keychainUnread))
        {
            steps.Add(new RemovalStep(RemovalKind.TouchIdKeys, _touchIdKeys));
        }
        else if (keychainUnread is { } why)
        {
            leftAlone.Add(Unchecked(_touchIdKeys, why));
        }

        void Look(LoginEntry? entry, RemovalKind kind, string name, string? place)
        {
            if (entry == LoginEntry.Keypaste)
            {
                steps.Add(new RemovalStep(kind, name));
            }
            else if (entry == LoginEntry.NotKeypaste)
            {
                leftAlone.Add(new RemovalNote(name, $"{place} is not an entry keypaste wrote"));
            }
        }

        return new RemovalPlan(steps, unread, leftAlone) { Originals = Originals(), ToolsLeft = toolsLeft };

        // A key left behind opens nothing without the copy it unseals, which ends with the app that kept it, so not checking it finishes the removal.
        static RemovalNote Unchecked(string name, string why) => new(name, $"not checked ({why}); a key left there opens nothing");
    }

    /// <summary>Removes each step of <paramref name="plan"/>, going on past one that fails.</summary>
    /// <param name="plan">What <see cref="Plan"/> found and the person agreed to remove.</param>
    /// <returns>What happened to each step, in the plan's order. A step that <see cref="RemovalStep.AsksForAdministrator"/> waits for the person to answer the system's dialog.</returns>
    public IReadOnlyList<RemovalResult> Remove(RemovalPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return [.. plan.Steps.Select(Removing)];
    }

    // One tool can read another's file, so each copy is named once.
    private List<ToolOriginal> Originals() =>
    [
        .. McpClientCatalog.For(_machine.Platform)
            .Select(client => (client.DisplayName, File: client.Configuration?.PathOn(_machine)))
            .Where(tool => tool.File is not null)
            .Select(tool => new ToolOriginal(tool.DisplayName, McpConfigFile.BackupPath(tool.File!)))
            .Where(original => File.Exists(original.Path))
            .DistinctBy(original => original.Path, StringComparer.Ordinal),
    ];

    private static ToolLeft LeftIn(McpClient client, McpEntryReading reading, string reason) =>
        new(client.DisplayName, reason, reading.Presence == McpEntryPresence.Present, client.Configuration!.KeypasteEntry, reading.Path);

    // The tool's own settings decide, whatever its command answered.
    private RemovalResult ToolOutcome(RemovalStep step, McpSetupResult result)
    {
        var reading = McpClientConfig.Read(step.Tool!, _machine);

        if (reading.Presence == McpEntryPresence.Absent)
        {
            return new RemovalResult(step, Reason: null);
        }

        var reason = result.Status switch
        {
            McpSetupStatus.NotInstalled => $"{step.Name} could not be started",
            McpSetupStatus.Done or McpSetupStatus.NotConnected => reading.Reason ?? $"{step.Name} said it was removed, but it is still there",
            _ => result.Said is { } said ? $"{step.Name} refused: {said}" : $"{step.Name} refused",
        };

        return new RemovalResult(step, reason) { ToolLeft = LeftIn(step.Tool!, reading, reason) };
    }

    private static string? BrowserOutcome(HostChange change) => change.Outcome switch
    {
        HostOutcome.Off or HostOutcome.Unchanged => null,
        HostOutcome.LeftOther => "another program now answers it, so keypaste left it",
        _ => change.Reason ?? "it could not be removed",
    };

    private static RemovalResult LinkOutcome(RemovalStep step, CliLinkResult result) => new(step, result switch
    {
        { Outcome: CliLinkOutcome.Removed } => null,
        { Outcome: CliLinkOutcome.Cancelled } => "the administrator dialog was cancelled",
        { Refusal: CliLinkRefusal.NotKeypaste } => "it is no longer keypaste's link, so keypaste left it",
        _ => result.Reason ?? "it could not be removed",
    })
    {
        Restored = result.Restored,
    };

    // Asked again as it is removed, since the person may have written their own entry since the plan was read.
    private static string? EntryOutcome(LoginEntry entry, Func<bool> remove) => entry switch
    {
        LoginEntry.None => null,
        LoginEntry.NotKeypaste => "it is no longer keypaste's entry, so keypaste left it",
        _ => remove() ? null : "it could not be removed",
    };

    private RemovalResult Removing(RemovalStep step) => step.Kind switch
    {
        RemovalKind.AiTool => ToolOutcome(step, McpClientSetup.Apply(step.ToolPlan!, _runner)),
        RemovalKind.TerminalLink when TerminalLink is not null => LinkOutcome(step, TerminalLink.Unlink()),
        _ => new RemovalResult(step, step.Kind switch
        {
            RemovalKind.Browser when Browsers is not null => BrowserOutcome(Browsers.TakeOut(step.Browser!.Value)),
            RemovalKind.OpenAtLogin when Login is not null => EntryOutcome(Login.Entry, Login.Disable),
            RemovalKind.LinkHandler when LinkHandler is not null => EntryOutcome(LinkHandler.Entry, LinkHandler.Remove),
            RemovalKind.WindowsHelloKey when WindowsHelloKey is not null => WindowsHelloKey.Delete(),
            RemovalKind.MenuEntry when MenuEntry is not null => EntryOutcome(MenuEntry.Entry, MenuEntry.Remove),
            RemovalKind.TouchIdKeys when TouchIdKeys is not null => TouchIdKeys.DeleteAll(),
            _ => "keypaste no longer knows where it is",
        }),
    };
}
