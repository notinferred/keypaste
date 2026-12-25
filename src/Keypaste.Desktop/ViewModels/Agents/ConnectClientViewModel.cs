using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// One AI tool in the Connect sheet: Add it for me, which connects the tool to the vaults the person chooses, all of them by
/// default, and its server entry to copy under Set it up by hand; or Disconnect; or Vaults' Change…, which saves another choice
/// of vaults the same way. Once connected, it checks that the tool can reach keypaste.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing is written before the person has seen what it changes.</b> The plan is composed in core
/// (<see cref="McpClientSetup"/>) when the tool is opened, and the sheet shows the lines it adds and to which file, or the command it runs;
/// Add it for me runs that same plan object, so the steps described and the steps run cannot differ. A tool with no command
/// of its own has only keypaste's entry in its file changed, with the first original kept beside it. Inside an AppImage the
/// link a tool starts is made or replaced first, as a step of the same plan.
/// </para>
/// <para>
/// <b>The tool is registered under its own id</b>, offering run and every item, because the owner holds
/// each agent to its settings, which follow that name.
/// </para>
/// <para>
/// <b>The check goes through the bridge the tool would start</b> and lists what the tool may see, as the tool would,
/// so it meets this app's session and its audit log. It asks for no value.
/// </para>
/// <para>
/// <b>Cursor and VS Code can add keypaste themselves.</b> Their install link carries the entry Add it for me would write
/// (<see cref="McpInstallLink"/>), so Open in the tool is offered beside it, until the tool is connected.
/// </para>
/// </remarks>
internal sealed partial class ConnectClientViewModel : ObservableObject, IDisposable
{
    private readonly AppVaultSession _session;
    private readonly ClientConnector _connector;
    private readonly Action? _ran;
    private readonly ClipboardCountdown? _clipboard;
    private readonly IWebLauncher? _web;
    private readonly CancellationTokenSource _closing = new();
    private readonly Action<string>? _saved;
    private readonly string? _narrower;

    private McpServerRegistration? _pendingRegistration;

    // Whether the plan's edit first copies the file it changes, so the result can say a copy was kept.
    private bool _copies;
    private McpConnectionCheck? _check;
    private bool _disposed;
    private bool _composes;
    private int _previews;

    /// <param name="session">The vault the tool is connected to.</param>
    /// <param name="connector">The machine, the tools' own commands, the bridge and the check.</param>
    /// <param name="client">The tool.</param>
    /// <param name="removes">Whether it disconnects the tool rather than connecting it.</param>
    /// <param name="ran">Called once a plan has run, whatever came of it.</param>
    /// <param name="clipboard">Where Copy puts the tool's server entry, or null to offer no copy.</param>
    /// <param name="web">What opens the tool's install link, or null to offer no opening.</param>
    /// <param name="accountVaults">The vaults of the local account the tool may also be allowed, or null for the one in view alone.</param>
    /// <param name="current">What the tool's registration reaches now, which the choice starts from; null for a tool not connected.</param>
    /// <param name="changesReach">Whether it only changes which vaults a connected tool reaches, behind Save.</param>
    /// <param name="saved">Called with what Save did, once it has.</param>
    /// <param name="narrower">The narrower <c>--expose</c> the tool's registration holds now, which connecting replaces; null for none.</param>
    internal ConnectClientViewModel(
        AppVaultSession session,
        ClientConnector connector,
        McpClient client,
        bool removes,
        Action? ran = null,
        ClipboardCountdown? clipboard = null,
        IWebLauncher? web = null,
        IReadOnlyList<string>? accountVaults = null,
        McpVaultReach? current = null,
        bool changesReach = false,
        Action<string>? saved = null,
        string? narrower = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(client);

        _session = session;
        _connector = connector;
        _ran = ran;
        _clipboard = clipboard;
        _web = web;
        _saved = saved;
        _narrower = removes ? null : narrower;
        Client = client;
        Removes = removes;
        ChangesReach = changesReach && !removes;
        OffersAllVaults = McpServerLocator.TryPinAllVaults(connector.Machine, session.Home, connector.ApproverOverride, out _);
        Vaults = Choices(session.VaultPath, accountVaults ?? [], current);
        ReachesAll = OffersAllVaults && (current is null || current.AllVaults);
        ConfigText = ConnectSheetViewModel.ServerEntry(client.Id);
        ByHandLines = ConnectSheetViewModel.ServerLines(client.Id);

        foreach (var vault in Vaults)
        {
            vault.PropertyChanged += (_, _) => Compose();
        }

        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync, () => Pending is not null && !IsRunning);
        OpenInstallLinkCommand = new AsyncRelayCommand(OpenInstallLinkAsync, () => OffersInstallLink && _web is not null);
        CopyConfigCommand = new AsyncRelayCommand(CopyConfigAsync, () => _clipboard is not null);
        ChooseReachCommand = new RelayCommand<ConnectVault?>(ChooseReach);
        ConnectAgainCommand = new AsyncRelayCommand(ConnectAgainAsync, () => HasFailure);
        _composes = true;
    }

    /// <summary>The tool it connects or disconnects.</summary>
    internal McpClient Client { get; }

    /// <summary>Whether it disconnects the tool.</summary>
    internal bool Removes { get; }

    /// <summary>Whether it changes which vaults a connected tool reaches, behind Cancel and Save, rather than connecting it.</summary>
    internal bool ChangesReach { get; }

    /// <summary>What the sheet is headed by.</summary>
    internal string Title =>
        Removes ? UseText.DisconnectAsked(Client.DisplayName)
        : ChangesReach ? UseText.VaultsCanReach(Client.DisplayName)
        : $"Connect {Client.DisplayName}";

    /// <summary>The server entry for the tool's MCP configuration, under the tool's own id, for setting it up by hand.</summary>
    internal string ConfigText { get; }

    /// <summary>Whether the entry to copy is offered: connecting, not disconnecting or changing its vaults.</summary>
    internal bool ShowsConfig => !Removes && !ChangesReach;

    /// <summary>Whether Set it up by hand, holding the entry, is open; closed at first, since Add it for me leads.</summary>
    [ObservableProperty]
    internal partial bool SetsUpByHand { get; set; }

    /// <summary>
    /// The vaults Only these may allow: the one in view first, then the others the local account holds and any other the tool
    /// reaches now; those it reaches now are chosen, else the one in view.
    /// </summary>
    internal IReadOnlyList<ConnectVault> Vaults { get; }

    /// <summary>Whether a choice of vaults is offered: changing them, or connecting with more than one to choose from.</summary>
    internal bool ChoosesVaults => !Removes && (ChangesReach || Vaults.Count > 1);

    /// <summary>
    /// Whether All vaults can be registered: under keypaste's usual home with no pipe set, since a tool may start the bridge
    /// without either, and only the usual home's account and pipes are then found.
    /// </summary>
    internal bool OffersAllVaults { get; }

    /// <summary>Why All vaults can't be chosen here, under the choice; empty while it can.</summary>
    internal string AllVaultsUnavailable => OffersAllVaults
        ? string.Empty
        : $"All vaults works only while keypaste uses its usual home and pipes, so {Client.DisplayName} can reach only the vaults ticked.";

    /// <summary>Whether All vaults is chosen: every vault of the local account, read each time the tool starts keypaste.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReachesOnlyThese))]
    internal partial bool ReachesAll { get; set; }

    /// <summary>Whether Only these is chosen, which shows the vaults to tick.</summary>
    internal bool ReachesOnlyThese
    {
        get => !ReachesAll;
        set => ReachesAll = !value;
    }

    partial void OnReachesAllChanged(bool value)
    {
        if (value && !OffersAllVaults)
        {
            ReachesAll = false;
            return;
        }

        Compose();
    }

    // The choice the pane opens with is composed by the first PreviewAsync, not while the pane is still being made.
    private void Compose()
    {
        if (_composes)
        {
            Choosing = PreviewAsync();
        }
    }

    /// <summary>Whether it is one of several tools the sheet connects together, each a row naming what it changes, with its lines behind Show lines.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsByHand))]
    internal partial bool IsOneOfSeveral { get; set; }

    /// <summary>Whether Set it up by hand is offered: always for one tool, and only for one that failed among several.</summary>
    internal bool ShowsByHand => ShowsConfig && !Reaches && (!IsOneOfSeveral || HasFailure);

    /// <summary>Chooses the vaults <paramref name="other"/> reaches and composes the plan once, or leaves a choice that is already the same.</summary>
    /// <returns>Whether the choice changed, its plan being composed in <see cref="Choosing"/>.</returns>
    internal bool ReachAs(ConnectClientViewModel other)
    {
        ArgumentNullException.ThrowIfNull(other);

        var reached = other.Vaults.Where(vault => vault.IsChosen).ToList();
        bool Chosen(ConnectVault vault) => reached.Any(each => ChosenVault.Same(each.Path, vault.Path));

        if (ReachesAll == other.ReachesAll && Vaults.All(vault => vault.IsChosen == Chosen(vault)))
        {
            return false;
        }

        _composes = false;

        foreach (var vault in Vaults)
        {
            vault.IsChosen = Chosen(vault);
        }

        ReachesAll = other.ReachesAll;
        _composes = true;
        Compose();
        return true;
    }

    /// <summary>The plan composed again after the person last changed which vaults are chosen.</summary>
    internal Task Choosing { get; private set; } = Task.CompletedTask;

    /// <summary>Where the tool's file is, as one muted line under the entry; empty for a tool set up by its own command.</summary>
    [ObservableProperty]
    internal partial string ConfigPlace { get; private set; } = string.Empty;

    /// <summary>What Save or Disconnect changes, and that connecting or Save replaces a narrower reach; empty where the lines shown say it all.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsActionNote))]
    internal partial string ActionNote { get; private set; } = string.Empty;

    /// <summary>Exactly what the action runs or writes, as core composed it.</summary>
    [ObservableProperty]
    internal partial string Preview { get; private set; } = string.Empty;

    /// <summary>The plan and what else it does, with full paths, as the note's tooltip.</summary>
    [ObservableProperty]
    internal partial string ActionTip { get; private set; } = string.Empty;

    /// <summary>The action's words: Add it for me, Disconnect, or Save.</summary>
    internal string ActionLabel => Removes ? UseText.Disconnect(Client.DisplayName) : ChangesReach ? Resources.Strings.Save : UseText.ConnectTool(Client.DisplayName);

    /// <summary>Whether it connects the tool, rather than disconnecting it or changing its vaults.</summary>
    internal bool Connects => !Removes && !ChangesReach;

    /// <summary>What heads the lines the plan adds: the lines keypaste adds to a file, or the tool's command it runs.</summary>
    internal string AddsHeading =>
        !HasPlan ? string.Empty
        : AddsCommand ? Resources.Strings.KeypasteRunsThisCommand : Resources.Strings.KeypasteAddsTheseLines;

    /// <summary>What the plan changes, a line for each step, as the tool's row among several names it: the file or link it writes, or the command it runs.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Changes { get; private set; } = [];

    /// <summary>Everything the plan adds or runs, exactly, as Show lines opens it: a link it makes first, then the lines or the commands.</summary>
    [ObservableProperty]
    internal partial string RowLines { get; private set; } = string.Empty;

    /// <summary>Whether the row's lines are open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinesLabel), nameof(LinesName))]
    internal partial bool ShowsLines { get; private set; }

    /// <summary>What opens or closes the row's lines: Show lines or Hide lines.</summary>
    internal string LinesLabel => ShowsLines ? Resources.Strings.HideLines : Resources.Strings.ShowLines;

    /// <summary><see cref="LinesLabel"/> with the tool it is for, since each row has one.</summary>
    internal string LinesName => UseText.LinesFor(Client.DisplayName, ShowsLines);

    [RelayCommand]
    private void ToggleLines() => ShowsLines = !ShowsLines;

    /// <summary>The file the plan edits, shortened to the home; empty for a tool's own command.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddsCommand), nameof(AddsHeading))]
    internal partial string AddsPlace { get; private set; } = string.Empty;

    /// <summary>Exactly what the plan adds, each line marked +, or the command it runs.</summary>
    [ObservableProperty]
    internal partial string AddedLines { get; private set; } = string.Empty;

    /// <summary>What heads the entry to paste by hand, naming the tool's settings.</summary>
    internal string ByHandHeading => UseText.AddTheseLinesTo(Client.DisplayName);

    /// <summary>The entry to paste by hand, as the lines go into the tool's servers.</summary>
    internal string ByHandLines { get; }

    /// <summary>Which vaults it will reach, as the Reaches row says it.</summary>
    internal string ReachWords => ReachesAll ? Resources.Strings.AllVaults : string.Join(", ", Vaults.Where(vault => vault.IsChosen).Select(vault => vault.Name));

    /// <summary>The Reaches row's menu while there is a choice: All vaults, then each vault, ticked while it is reached.</summary>
    internal IReadOnlyList<AgentMenuChoice> ReachMenu =>
    [
        .. OffersAllVaults ? [AgentMenuChoice.Of(Resources.Strings.AllVaults, ReachesAll, ChooseReachCommand, null)] : Array.Empty<AgentMenuChoice>(),
        .. Vaults.Select(vault => AgentMenuChoice.Of(vault.Name, !ReachesAll && vault.IsChosen, ChooseReachCommand, vault)),
    ];

    /// <summary>Whether the Reaches row offers its menu: connecting, with more than one vault to choose from.</summary>
    internal bool ChoosesReach => Connects && ChoosesVaults;

    /// <summary>Chooses All vaults, or ticks or unticks one vault, which chooses Only these.</summary>
    internal RelayCommand<ConnectVault?> ChooseReachCommand { get; }

    /// <summary>That keypaste kept the file as it was beside it, once a connection edited a file it first copied; else empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeptCopy))]
    internal partial string KeptCopy { get; private set; } = string.Empty;

    /// <summary>Whether the plan waits on Connect: its lines, the Reaches row, Cancel and Connect show.</summary>
    internal bool IsReady => Connects && Registered is null && !HasFailure && !SetsUpByHand;

    /// <summary>Whether connecting failed or the check found the tool can't reach keypaste, so Connect again is offered.</summary>
    internal bool HasFailure => Connects && !IsRunning && ((Registered is null && HasMessage) || (HasCheckMessage && !Reaches));

    /// <summary>Whether the tool's command is gone or doesn't start, so there is nothing to connect until it does.</summary>
    [ObservableProperty]
    internal partial bool CannotStart { get; private set; }

    /// <summary>Whether the Reaches row shows: connecting, before it has run, so a choice that left no vault can be made again.</summary>
    internal bool ShowsReach => Connects && Registered is null;

    /// <summary>Whether <see cref="ActionNote"/> shows, under the plan's lines or over Save, before the person runs it; Disconnect says it in its form.</summary>
    internal bool ShowsActionNote => HasPlan && ActionNote.Length > 0 && !Removes && (ChangesReach || IsReady);

    /// <summary>Whether the plan's lines or the note under them show.</summary>
    internal bool ShowsPlan => IsReady || ShowsActionNote;

    /// <summary>Whether anything about what the action did shows, or the entry to add by hand.</summary>
    internal bool ShowsResult => HasCheckMessage || HasRunFailure || ShowsMessageLine || HasKeptCopy || ShowsByHand;

    /// <summary>Whether a failure says why, as a warning, rather than the line under a result.</summary>
    internal bool HasRunFailure => HasFailure && Registered is null;

    /// <summary>Whether a connection's result shows its line under the check, muted.</summary>
    internal bool HasRunResult => Connects && Registered is not null && HasMessage;

    /// <summary>Whether what connecting does is a tool's own command, drawn plain, rather than lines added to a file.</summary>
    internal bool AddsCommand => AddsPlace.Length == 0;

    internal bool HasKeptCopy => KeptCopy.Length > 0;

    /// <summary>Whether what the last action did shows as a line: a connection's result under its check, or any other action's.</summary>
    internal bool ShowsMessageLine => HasMessage && (HasRunResult || !Connects);

    /// <summary>Composes the plan again after a failure and shows it, for Connect to run.</summary>
    internal AsyncRelayCommand ConnectAgainCommand { get; }

    /// <summary>Whether Disconnect waits in DESIGN's Confirmation form: its plan is ready and has not run.</summary>
    internal bool ConfirmsRemoval => Removes && HasPlan && !HasMessage;

    /// <summary>The form's one boxed statement: what Disconnect removes, and that the tool's rules here stay.</summary>
    internal string RemovalStatement => UseText.DisconnectStatement(Client.DisplayName);

    /// <summary>What Disconnect changes, over its lines: the lines it removes from a file, or the tool's command it runs.</summary>
    [ObservableProperty]
    internal partial string RemovalHeading { get; private set; } = string.Empty;

    /// <summary>Whether Disconnect removes lines from a file, drawn struck through, rather than running the tool's command.</summary>
    internal bool RemovesLines => RemovalPlace.Length > 0;

    /// <summary>The file Disconnect edits, shortened to the home; empty for a tool's own command.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemovesLines))]
    internal partial string RemovalPlace { get; private set; } = string.Empty;

    /// <summary>Exactly what goes: keypaste's entry as the file starts it, or the command run.</summary>
    [ObservableProperty]
    internal partial string RemovedLines { get; private set; } = string.Empty;

    /// <summary>Whether a plan is ready to run.</summary>
    internal bool HasPlan => Pending is not null;

    /// <summary>What the last action did, or why it could not.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage), nameof(ConfirmsRemoval))]
    internal partial string Message { get; private set; } = string.Empty;

    internal bool HasMessage => Message.Length > 0;

    /// <summary>Whether the tool can reach keypaste, as the check found it, never a value; empty before it runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCheckMessage))]
    internal partial string CheckMessage { get; private set; } = string.Empty;

    internal bool HasCheckMessage => CheckMessage.Length > 0;

    /// <summary>Whether the check found the tool can reach keypaste.</summary>
    [ObservableProperty]
    internal partial bool Reaches { get; private set; }

    internal bool IsChecking => _check is not null;

    /// <summary>Whether the action is running the plan.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    internal partial bool IsRunning { get; private set; }

    /// <summary>Whether a plan or a check is running, which Done may not interrupt.</summary>
    internal bool IsBusy => IsRunning || IsChecking;

    /// <summary>The registration the action ran, which the check starts.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersInstallLink))]
    [NotifyCanExecuteChangedFor(nameof(OpenInstallLinkCommand))]
    internal partial McpServerRegistration? Registered { get; private set; }

    /// <summary>Runs the plan described, and only that.</summary>
    internal AsyncRelayCommand ConfirmCommand { get; }

    /// <summary>Copies the server entry.</summary>
    internal AsyncRelayCommand CopyConfigCommand { get; }

    /// <summary>The check started after the tool was connected, or a completed task.</summary>
    internal Task Checking { get; private set; } = Task.CompletedTask;

    /// <summary>The link that has the tool add keypaste itself, holding the entry the action would write; null for a tool that takes none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersInstallLink))]
    [NotifyCanExecuteChangedFor(nameof(OpenInstallLinkCommand))]
    internal partial string? InstallLink { get; private set; }

    /// <summary>Whether Open in the tool is offered: until the tool is connected, and never for a change of its vaults.</summary>
    internal bool OffersInstallLink => InstallLink is not null && Registered is null && !ChangesReach;

    internal string OpenInstallLinkLabel => $"Open in {Client.DisplayName}";

    /// <summary>Hands the link to the system, which opens it in the tool.</summary>
    internal AsyncRelayCommand OpenInstallLinkCommand { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlan), nameof(ConfirmsRemoval), nameof(AddsHeading))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private partial McpSetupPlan? Pending { get; set; }

    /// <summary>Composes the plan the action runs; nothing is written.</summary>
    /// <summary>The plan that would run, or null.</summary>
    internal McpSetupPlan? Plan => Pending;

    /// <summary>Whether a tool whose configuration was read and holds no keypaste gets no command that clears an earlier entry.</summary>
    internal bool ClearsOnlyWhatIsThere { get; init; }

    /// <summary>Where the tool can be told not to ask its own question before finding and asking, or null.</summary>
    internal McpOwnQuestion? OwnQuestion { get; private set; }

    /// <summary>Whether connecting also stops that question; only for a person who chose it.</summary>
    internal bool StopsOwnQuestion { get; set; }

    /// <summary>Why that question was left as it was although the tool is connected, or null.</summary>
    internal string? OwnQuestionProblem { get; private set; }

    internal Task PreviewAsync() => Removes ? PreviewRemoveAsync() : PreviewConnectAsync();

    private async Task PreviewConnectAsync()
    {
        Forget();
        InstallLink = null;
        var preview = ++_previews;

        // A tool may start the bridge without KEYPASTE_HOME or KEYPASTE_APPROVER, and Gemini CLI strips both. The vaults
        // chosen are pinned even when one is the chosen vault, so the tool keeps reaching those alone whatever is opened or
        // chosen later.
        List<string> chosen = [.. Vaults.Where(vault => vault.IsChosen).Select(vault => vault.Path)];
        McpServerPins? pins;

        if (_session.VaultPath is null)
        {
            Message = $"Unlock a vault before connecting {Client.DisplayName} to it.";
            return;
        }

        if (ReachesAll)
        {
            if (!McpServerLocator.TryPinAllVaults(_connector.Machine, _session.Home, _connector.ApproverOverride, out pins))
            {
                Message = AllVaultsUnavailable;
                return;
            }
        }
        else if (chosen.Count == 0)
        {
            Message = $"Choose a vault {Client.DisplayName} may reach.";
            return;
        }
        else if (!McpServerLocator.TryPin(_connector.Machine, _session.Home, _connector.ApproverOverride, chosen, chosenVault: null, out pins))
        {
            Message = chosen.Count > 1
                ? $"{Client.DisplayName} can reach several vaults only while keypaste uses its usual home and pipes. Choose one vault."
                : $"Unlock a vault before connecting {Client.DisplayName} to it.";
            return;
        }

        var found = _connector.FindServer();

        if (found.Target is not { } target)
        {
            Message = Sentence(found.Error ?? $"{CliProgram.FileName} was not found");
            return;
        }

        if (!McpServerRegistration.TryCreate(target.Server, pins, Client.Id, [], out var registration, out var error))
        {
            Message = Sentence(error);
            return;
        }

        var client = Client;
        var machine = _connector.Machine;
        var (detection, holdsNone) = await Task.Run(() => (
            McpClientSetup.Detect(client, machine, _connector.Runner),
            ClearsOnlyWhatIsThere && McpClientConfig.Read(client, machine).Presence == McpEntryPresence.Absent)).ConfigureAwait(true);

        // A choice changed while the tool was looked for has composed its own plan, which this one must not replace.
        if (preview != _previews)
        {
            return;
        }

        if (!detection.Found)
        {
            CannotStart = true;
            Message = NotFound(client, detection);
            return;
        }

        // Inside an AppImage the registration starts a link only the action makes, so the tool's own link would start nothing.
        if (target.Link is null && !ChangesReach && McpInstallLink.TryCreate(client, machine.Platform, registration, out var installLink, out _))
        {
            InstallLink = installLink;
        }

        if (!McpClientSetup.TryConnect(client, detection, registration, target.Link, out var plan, out var refusal))
        {
            // keypaste can't change this tool's settings itself, so the entry to paste by hand is what is left.
            Message = Sentence(refusal);
            SetsUpByHand = true;
            return;
        }

        OwnQuestion = detection.OwnQuestion;
        Pending = holdsNone ? plan.WithoutClearing() : plan;
        _pendingRegistration = registration;
        Describe(Pending, ConnectNotes(client, target));
    }

    /// <summary>
    /// The vault in view, then each other vault the account holds, then any other the tool reaches now; those it reaches now
    /// are chosen, or the one in view when it reaches every vault, none or it is not connected.
    /// </summary>
    private static List<ConnectVault> Choices(string? inView, IReadOnlyList<string> accountVaults, McpVaultReach? current)
    {
        IReadOnlyList<string> reached = current is { AllVaults: false, VaultPaths.Count: > 0 } ? current.VaultPaths : inView is null ? [] : [inView];
        List<ConnectVault> choices = [];

        IEnumerable<string> listed = inView is null ? accountVaults : accountVaults.Prepend(inView);

        foreach (var vault in listed.Concat(reached))
        {
            if (!choices.Any(choice => ChosenVault.Same(choice.Path, vault)))
            {
                choices.Add(new ConnectVault(vault, chosen: reached.Any(path => ChosenVault.Same(path, vault))));
            }
        }

        return choices;
    }

    private async Task PreviewRemoveAsync()
    {
        Forget();

        var client = Client;
        var machine = _connector.Machine;
        var detection = await Task.Run(() => McpClientSetup.Detect(client, machine, _connector.Runner)).ConfigureAwait(true);

        if (!detection.Found)
        {
            Message = NotFound(client, detection);
            return;
        }

        if (detection.Problem is { } problem)
        {
            Message = Sentence(problem);
            return;
        }

        var reading = await Task.Run(() => McpClientConfig.Read(client, machine)).ConfigureAwait(true);
        var plan = McpClientSetup.Remove(client, detection, reading);

        if (plan.IsNotConnected)
        {
            Message = NotConnected(client);
            return;
        }

        Pending = plan;
        Describe(plan, []);
        DescribeRemoval(plan, reading);
    }

    /// <summary>Fills the form's lines from the plan: the entry the file holds for keypaste, or the tool's command.</summary>
    private void DescribeRemoval(McpSetupPlan plan, McpEntryReading reading)
    {
        if (plan.Steps.OfType<McpConfigEdit>().FirstOrDefault() is { } edit)
        {
            RemovalHeading = Resources.Strings.KeypasteRemovesTheseLines;
            RemovalPlace = HomeFolder.Shorten(edit.Path, _connector.Machine.Home);
            RemovedLines = reading.Launch is { } launch
                ? $"\"{McpClientCatalog.ServerName}\": {{ \"command\": {Quoted(launch.Command)}, \"args\": [{string.Join(", ", launch.Arguments.Select(Quoted))}] }}"
                : $"\"{McpClientCatalog.ServerName}\": {{ … }}";
        }
        else
        {
            RemovalHeading = Resources.Strings.KeypasteRunsThisCommand;
            RemovalPlace = string.Empty;
            RemovedLines = plan.Display;
        }

        OnPropertyChanged(nameof(ConfirmsRemoval));

        static string Quoted(string text) => $"\"{System.Text.Json.JsonEncodedText.Encode(text).Value}\"";
    }

    private async Task ConfirmAsync()
    {
        if (Pending is not { } plan)
        {
            return;
        }

        if (StopsOwnQuestion && OwnQuestion is { } question)
        {
            plan = plan.Stopping(question);
        }

        var registration = _pendingRegistration;
        var copies = _copies;
        IsRunning = true;
        McpSetupResult result;

        try
        {
            result = await Task.Run(() => McpClientSetup.Apply(plan, _connector.Runner)).ConfigureAwait(true);
        }
        finally
        {
            IsRunning = false;
        }

        Forget();
        OwnQuestionProblem = result.OwnQuestionProblem;

        var removing = plan.Action == McpSetupAction.Remove;
        var client = plan.Client;
        var name = client.DisplayName;
        Message = result.Status switch
        {
            McpSetupStatus.Done when removing => $"Disconnected. {name} can no longer start keypaste for this vault." + Afterwards(client, removing),
            McpSetupStatus.Done when ChangesReach => $"Saved. {name} can reach {Reached(registration)}." + Afterwards(client, removing),
            McpSetupStatus.Done => $"Connected {name} to {(registration?.AllVaults == true ? "all your vaults" : registration?.VaultPaths.Count > 1 ? "these vaults" : "this vault")}." + Afterwards(client, removing),
            McpSetupStatus.NotConnected => NotConnected(client),
            McpSetupStatus.NotInstalled => $"{name} could not be started, so nothing was changed. Check that it is installed, then try again.",
            McpSetupStatus.LinkFailed when plan.Steps.OfType<McpBridgeLink>().FirstOrDefault() is { } link =>
                $"keypaste could not {link.Verb} {link.Link.LinkPath}: {result.Said}. Nothing else was changed. Correct that, then try again.",
            McpSetupStatus.Refused when client.Wiring == McpWiring.ConfigFile && result.Said is { } reason => Sentence(reason),
            _ => $"{name} refused" + (result.Said is { } said ? $": {said}" : "."),
        };

        // A refusal comes after the run made the link, so the tool's own link now starts this copy.
        if (result.Status == McpSetupStatus.Refused
            && InstallLink is null
            && registration is not null
            && plan.Steps.OfType<McpBridgeLink>().Any()
            && McpInstallLink.TryCreate(client, _connector.Machine.Platform, registration, out var installLink, out _))
        {
            InstallLink = installLink;
        }

        Registered = result.Status == McpSetupStatus.Done && !removing ? registration : null;
        KeptCopy = Registered is not null && !ChangesReach && copies ? Resources.Strings.KeypasteKeptACopyOfTheFile : string.Empty;
        _ran?.Invoke();

        // A saved change needs no check: the tool was connected before, and the sheet closes on what Save said.
        if (ChangesReach && Registered is not null)
        {
            _saved?.Invoke(Message);
            return;
        }

        if (Registered is { } connected)
        {
            Checking = CheckAsync(connected);
            await Checking.ConfigureAwait(true);
        }
    }

    private async Task OpenInstallLinkAsync()
    {
        if (InstallLink is not { } link || _web is null)
        {
            return;
        }

#pragma warning disable RS0030 // The install link the person asked to open.
        if (!await _web.OpenAsync(new Uri(link)).ConfigureAwait(true))
#pragma warning restore RS0030
        {
            Message = $"Your system didn't open {Client.DisplayName}. Copy the entry above into its MCP configuration instead.";
        }
    }

    private async Task CopyConfigAsync()
    {
        if (_clipboard is not null)
        {
            await _clipboard.CopyPlainAsync(ConfigText, Resources.Strings.ConfigurationCopied).ConfigureAwait(true);
        }
    }

    /// <summary>Lists through the bridge the tool would start, and says in one line whether the tool can reach keypaste.</summary>
    private async Task CheckAsync(McpServerRegistration registration)
    {
        var check = await Task.Run(() => _connector.StartCheck(registration)).ConfigureAwait(true);

        if (check is null)
        {
            Said(reaches: false, $"{Client.DisplayName} can't start keypaste from {registration.Server.Path}. Add it again, then restart {Client.DisplayName}.");
            return;
        }

        if (_disposed)
        {
            await check.DisposeAsync().ConfigureAwait(true);
            return;
        }

        SetCheck(check);
        McpCheckListing listing;

        try
        {
            listing = await check.ListAsync(_closing.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_disposed)
        {
            return;
        }
        finally
        {
            SetCheck(null);
            await check.DisposeAsync().ConfigureAwait(true);
        }

        Said(
            listing.Problem is null,
            listing.Problem is { } problem
                ? $"{Client.DisplayName} can't reach keypaste: {problem.TrimEnd('.')}. Add it again, then restart {Client.DisplayName}."
                : $"{Client.DisplayName} can reach keypaste.");
    }

    private void Said(bool reaches, string message)
    {
        Reaches = reaches;
        CheckMessage = message;
    }

    private void SetCheck(McpConnectionCheck? check)
    {
        _check = check;
        OnPropertyChanged(nameof(IsChecking));
        OnPropertyChanged(nameof(IsBusy));
    }

    private static string Reached(McpServerRegistration? registration) =>
        registration is null || registration.AllVaults
            ? "all your vaults"
            : string.Join(", ", registration.VaultPaths.Select(System.IO.Path.GetFileNameWithoutExtension));

    /// <summary>Why the tool picked can't be used: its command is there but doesn't start, which Agents finds without starting it, or it is gone.</summary>
    private static string NotFound(McpClient client, McpClientDetection detection) => client.Executable switch
    {
        { } command when detection.Program is not null => $"keypaste found {client.DisplayName}, but its {command} command doesn't start. Reinstall {client.DisplayName}, then try again.",
        { } command => $"{client.DisplayName} is not installed here: its {command} command was not found. Install it, then try again.",
        _ => $"{client.DisplayName} is not installed here.",
    };

    private static string NotConnected(McpClient client) => $"{client.DisplayName} is not connected; there is nothing to remove.";

    /// <summary>What a connect plan does besides its edit or commands: a link it makes first, and where the tool starts keypaste.</summary>
    private static List<string> ConnectNotes(McpClient client, McpBridgeTarget target)
    {
        List<string> notes = [];

        if (target.Link is { } link)
        {
            notes.Add(link.Change switch
            {
                McpLinkChange.Create => $"It first creates {link.Link.LinkPath}, which starts this AppImage.",
                McpLinkChange.Repoint => $"It first re-points {link.Link.LinkPath} from {link.Was} to this AppImage.",
                _ => $"It first replaces {link.Link.LinkPath}, which is {link.Was}, keeping it as {link.Link.BackupPath}.",
            });
        }

        if (client.StartsOnlyInTrustedFolders)
        {
            notes.Add(Trusted(client));
        }

        if (target.Note is { } note)
        {
            notes.Add(note + ".");
        }

        return notes;
    }

    /// <summary>Says in one line what the plan changes, with its whole display and every full path in the tooltip.</summary>
    private void Describe(McpSetupPlan plan, List<string> notes)
    {
        var verb = ActionLabel;

        if (plan.Steps.OfType<McpConfigEdit>().FirstOrDefault() is { } edit)
        {
            var exists = File.Exists(edit.Path);
            AddsPlace = HomeFolder.Shorten(edit.Path, _connector.Machine.Home);
            AddedLines = edit.Entry is { } entry ? Added(edit.ServersKey, entry) : string.Empty;
            _copies = exists && edit.Backup is not null;
            ConfigPlace = Removes ? string.Empty : UseText.GoesIn(HomeFolder.Shorten(edit.Path, _connector.Machine.Home));
            ActionNote = Connects ? string.Empty
                : exists ? $"{verb} edits {HomeFolder.Shorten(edit.Path, _connector.Machine.Home)} and keeps a backup."
                : $"{verb} creates {HomeFolder.Shorten(edit.Path, _connector.Machine.Home)}.";
            notes.Insert(0, exists
                ? $"Changes only keypaste's part of {edit.Path}, and keeps the first original as {edit.Backup ?? McpConfigFile.BackupPath(edit.Path)}."
                : $"Creates {edit.Path} holding only keypaste's part.");
        }
        else
        {
            AddsPlace = string.Empty;
            AddedLines = plan.Display;
            _copies = false;
            ConfigPlace = string.Empty;
            ActionNote = Connects ? string.Empty : $"{verb} runs {Client.DisplayName}'s own command.";
        }

        Changes = [.. plan.Steps.Select(step => step switch
        {
            McpConfigEdit file => HomeFolder.Shorten(file.Path, _connector.Machine.Home),
            McpBridgeLink link => HomeFolder.Shorten(link.Link.LinkPath, _connector.Machine.Home),
            _ => step.Display,
        })];
        RowLines = string.Join('\n', plan.Steps.Select(step => step is McpConfigEdit ? AddedLines : step.Display));

        if (_narrower is { } narrower)
        {
            var replaced = Sentence(McpClientSetup.ExposureReplaced(narrower));
            ActionNote = $"{ActionNote} {replaced}".TrimStart();
            notes.Add(replaced);
        }

        Preview = plan.Display;
        ActionTip = string.Join('\n', [plan.Display, .. notes]);
    }

    private static string Afterwards(McpClient client, bool removing)
    {
        var notes = string.Empty;

        if (!removing && client.StartsOnlyInTrustedFolders)
        {
            notes += " " + Trusted(client);
        }

        if (client.LoadStep is { } step)
        {
            notes += $" {Sentence($"{step} to {(removing ? "finish" : "load it")}")}";
        }

        return notes;
    }

    private static string Trusted(McpClient client) => $"{client.DisplayName} starts keypaste only in folders you have trusted.";

    // keypaste is written in lower case even where it begins a sentence.
    private static string Sentence(string text)
    {
        var opened = text.StartsWith(CliProgram.FileName, StringComparison.Ordinal) ? text : char.ToUpperInvariant(text[0]) + text[1..];
        return opened.EndsWith('.', StringComparison.Ordinal) ? opened : opened + ".";
    }

    /// <summary>Drops a plan that was described but not run, so an edit can never run an old one.</summary>
    private void Forget()
    {
        CannotStart = false;
        Pending = null;
        _pendingRegistration = null;
        ConfigPlace = string.Empty;
        AddsPlace = string.Empty;
        AddedLines = string.Empty;
        Changes = [];
        RowLines = string.Empty;
        ActionNote = string.Empty;
        Preview = string.Empty;
        ActionTip = string.Empty;
        Message = string.Empty;
    }

    /// <summary>The lines an edit adds to the tool's servers, each marked +, the entry on one line as the file holds it.</summary>
    private static string Added(string serversKey, System.Text.Json.Nodes.JsonObject entry) =>
        string.Join('\n', [$"+ \"{serversKey}\": {{", $"+   \"{McpClientCatalog.ServerName}\": {ConnectSheetViewModel.OneLine(entry)}", "+ }"]);

    /// <summary>All vaults; or, from All vaults, that vault alone; or, among the vaults ticked, that one ticked or unticked.</summary>
    private void ChooseReach(ConnectVault? vault)
    {
        if (vault is null)
        {
            ReachesAll = true;
        }
        else if (ReachesAll)
        {
            foreach (var each in Vaults)
            {
                each.IsChosen = ReferenceEquals(each, vault);
            }

            ReachesAll = false;
        }
        else
        {
            vault.IsChosen = !vault.IsChosen;
        }

        OnPropertyChanged(nameof(ReachWords));
        OnPropertyChanged(nameof(ReachMenu));
    }

    /// <summary>Composes the plan again and shows it, as when the sheet opened; it runs only once Connect is pressed again.</summary>
    private async Task ConnectAgainAsync()
    {
        Registered = null;
        Said(reaches: false, string.Empty);
        KeptCopy = string.Empty;
        await PreviewAsync().ConfigureAwait(true);
    }

    // What a connecting part's state rests on, so the views that show by it are told when it changes.
    private static readonly HashSet<string> _states = new(StringComparer.Ordinal)
    {
        nameof(Registered), nameof(Message), nameof(CheckMessage), nameof(Reaches), nameof(SetsUpByHand), nameof(IsRunning), nameof(ReachesAll), nameof(HasPlan),
        nameof(HasKeptCopy), nameof(ShowsByHand),
    };

    /// <inheritdoc/>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is { } name && _states.Contains(name))
        {
            foreach (var derived in new[] { nameof(IsReady), nameof(HasFailure), nameof(ShowsReach), nameof(HasRunFailure), nameof(HasRunResult), nameof(ShowsMessageLine), nameof(ShowsActionNote), nameof(ShowsByHand), nameof(ShowsPlan), nameof(ShowsResult), nameof(ReachWords), nameof(ReachMenu) })
            {
                base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(derived));
            }

            ConnectAgainCommand?.NotifyCanExecuteChanged();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _closing.Cancel();

        // A check still listing ends with the sheet: its bridge's input closes.
        if (_check is { } check)
        {
            _check = null;
            _ = check.DisposeAsync().AsTask();
        }
    }
}
