using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Removal;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>
/// Help › Uninstall keypaste…, over the window or the unlock screen: finds what keypaste added, lists it, removes it on the person's word and
/// quits, after which the app and keypaste's folder go too where <see cref="App"/> can remove them. It says first what it can't remove, and
/// what it could not remove or check once it has tried.
/// </summary>
internal sealed partial class ComputerRemovalViewModel : ObservableObject, IDisposable
{
    /// <summary>keypaste's guide to uninstalling, which says what to remove by hand.</summary>
    internal static readonly Uri Guide = new(AppCommands.HelpAddress + "uninstall-keypaste/");

    // How many of the person's own files a line names before it counts them.
    private const int _namedFiles = 3;

    // The command as a person types it.
    private const string _command = "keypaste";

    private readonly Func<ComputerRemoval> _removal;
    private readonly string _home;
    private readonly Action _stopSettingUpBrowsers;
    private readonly Action _resumeSettingUpBrowsers;
    private readonly Action _quit;
    private readonly InstallRoute _route;
    private ComputerRemoval? _finding;
    private RemovalPlan? _plan;
    private RemovalChoice? _settings;
    private RemovalChoice? _log;
    private readonly TimeProvider _clock;
    private HomeContents? _contents;
    private bool _browsersStopped;
    private bool _disposed;

    /// <param name="removal">Finds and removes what keypaste added.</param>
    /// <param name="keptFolder">keypaste's own folder, holding the mark a finished removal leaves (<see cref="UninstalledMark"/>); it goes with the app, or stays with it.</param>
    /// <param name="route">How this copy was installed, whose own removal finishes the job.</param>
    /// <param name="clock">Stamps the mark a finished removal leaves.</param>
    /// <param name="stopSettingUpBrowsers">Stops the app's own check, which would set each browser up again before the app quits.</param>
    /// <param name="resumeSettingUpBrowsers">Starts that check again once the person stays after an unfinished removal.</param>
    /// <param name="quit">Quits the app and leaves it where it is.</param>
    /// <param name="vaults">The vaults this computer knows, by path, which stay.</param>
    internal ComputerRemovalViewModel(
        Func<ComputerRemoval> removal,
        string keptFolder,
        InstallRoute route,
        TimeProvider clock,
        Action stopSettingUpBrowsers,
        Action resumeSettingUpBrowsers,
        Action quit,
        IReadOnlyList<string>? vaults = null)
    {
        ArgumentNullException.ThrowIfNull(removal);
        ArgumentException.ThrowIfNullOrEmpty(keptFolder);
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(stopSettingUpBrowsers);
        ArgumentNullException.ThrowIfNull(resumeSettingUpBrowsers);
        ArgumentNullException.ThrowIfNull(quit);

        _removal = removal;
        _home = keptFolder;
        _clock = clock;
        _route = route;
        VaultsStay = vaults is [_] ? Strings.YourVaultAndItsBackupsStay : Strings.YourVaultsAndTheirBackupsStay;
        _stopSettingUpBrowsers = stopSettingUpBrowsers;
        _resumeSettingUpBrowsers = resumeSettingUpBrowsers;
        _quit = quit;
    }

    /// <summary>What removes the app and keypaste's folder once the app has quit; null where keypaste can't, so the person does it and the folder stays.</summary>
    internal AppRemoval? App { get; init; }

    /// <summary>A login entry being added must be in the plan before the person agrees to remove it.</summary>
    internal Task LoginReady { get; init; } = Task.CompletedTask;

    /// <summary>Whether this computer is signed in and Offline mode keeps keypaste from ending that on the server, which the list then says.</summary>
    internal Func<bool> SignInStaysOnServer { get; init; } = () => false;

    /// <summary>Ends this computer's sign-in and quits, with <see cref="App"/> waiting to remove the app where it can, or calls the action it is given when the person stays.</summary>
    internal Action<Action> QuitThenRemove { get; init; } = _ => { };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLooking), nameof(IsConfirming), nameof(IsRemoving), nameof(IsUnfinished), nameof(CanStay), nameof(ShowsForm), nameof(Status), nameof(IsOpen), nameof(Title))]
    [NotifyCanExecuteChangedFor(nameof(AskCommand), nameof(CancelCommand), nameof(RemoveCommand), nameof(CloseCommand))]
    internal partial RemovalStage Stage { get; private set; }

    internal bool IsLooking => Stage == RemovalStage.Looking;

    internal bool IsConfirming => Stage == RemovalStage.Confirming;

    internal bool IsRemoving => Stage == RemovalStage.Removing;

    internal bool IsUnfinished => Stage is RemovalStage.Unfinished or RemovalStage.ToolsLeft;

    /// <summary>Whether the person can stay in keypaste after what is left: not when only AI tools are, since keypaste goes all the same.</summary>
    internal bool CanStay => Stage == RemovalStage.Unfinished;

    /// <summary>Whether quitting now finishes it: all that is left is in AI tools, and the person was told so.</summary>
    internal bool FinishesAtQuit => Stage == RemovalStage.ToolsLeft;

    /// <summary>Whether it has started removing, so what comes of it has to be seen, whatever screen a lock or an unlock shows.</summary>
    internal bool HasBegun => IsRemoving || IsUnfinished;

    internal bool ShowsForm => IsConfirming || IsRemoving || IsUnfinished;

    /// <summary>Whether the dialog shows: a look, a list, a removal, or what the last look found.</summary>
    internal bool IsOpen => Stage != RemovalStage.Idle || Found is not null;

    /// <summary>The sheet's title: the question, what an unfinished removal came to, or its menu's name while it looks and removes.</summary>
    internal string Title => Stage switch
    {
        RemovalStage.Confirming => Strings.RemoveKeypasteFromThisComputerAsked,
        RemovalStage.Unfinished or RemovalStage.ToolsLeft => Strings.KeypasteCouldntRemoveAllOfIt,
        _ => Strings.UninstallKeypaste,
    };

    /// <summary>The row's line: what the action does, what it is doing now, or what the last look found.</summary>
    internal string Status => Stage switch
    {
        RemovalStage.Looking => Strings.LookingForWhatKeypasteAddedToThisComputer,
        RemovalStage.Removing => Strings.RemovingKeypasteFromThisComputer,
        _ => Found ?? Strings.RemoveKeypasteFromThisComputerHelp,
    };

    /// <summary>What the last look found when it found nothing to remove; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(IsOpen))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    internal partial string? Found { get; private set; }

    /// <summary>The line under the title: the vaults stay.</summary>
    internal string VaultsStay { get; }

    /// <summary>The table: the app, the AI tools and browsers on one row, and the two parts of keypaste's folder the person can keep; a row with nothing behind it isn't there.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<RemovalRow> Rows { get; private set; } = [];

    /// <summary>
    /// What applies on this computer alone, a line each: the administrator's password, the other people who lose keypaste, then what stays and
    /// why, such as the person's own files in keypaste's folder and what keypaste could not check.
    /// </summary>
    [ObservableProperty]
    internal partial IReadOnlyList<RemovalLine> Lines { get; private set; } = [];

    /// <summary>What is still there after a removal that didn't finish, each with why, in the same table.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<RemovalRow> NotRemoved { get; private set; } = [];

    /// <summary>What an unfinished removal could not check.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<RemovalLine> NotChecked { get; private set; } = [];

    /// <summary>What a removal takes of keypaste's folder once the parts the person keeps are left out.</summary>
    /// <param name="home">The folder, read now.</param>
    /// <returns>What goes.</returns>
    internal HomeContents Taken(HomeContents home)
    {
        ArgumentNullException.ThrowIfNull(home);
        return home.Keeping(settings: _settings is { Goes: false }, log: _log is { Goes: false });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (IsUnfinished)
        {
            ResumeBrowsers();
        }
    }

    /// <summary>Looks for what keypaste added and lists it, or says there is nothing.</summary>
    [RelayCommand(CanExecute = nameof(CanAsk))]
    private async Task AskAsync()
    {
        Found = null;
        var removal = _removal();
        Stage = RemovalStage.Looking;
        await LoginReady.ConfigureAwait(true);
        var (plan, contents) = await Task.Run(() => (removal.Plan(), HomeContents.Read(_home))).ConfigureAwait(true);

        if (Stage != RemovalStage.Looking)
        {
            return;
        }

        _finding = removal;
        _plan = plan;
        _contents = contents;
        Rows = [.. Going(plan), .. StillConnected(plan.ToolsLeft), .. Folder(contents, choices: App is not null && contents.StaysBecause is null)];
        List<RemovalLine> leftAlone = [.. plan.LeftAlone.Select(note => new RemovalLine(UseText.Leaves(note.Name, Sentence(note.Reason))))];
        List<RemovalLine> unread = [.. NotRead(plan), .. MayHold(plan.ToolsLeft)];
        Lines = [.. Warnings(plan), .. SignInStaysOnServer() ? [new RemovalLine(Strings.OfflineSoSignInStaysOnServer)] : Array.Empty<RemovalLine>(), .. App is null ? [] : FolderStays(contents), .. Originals(plan.Originals), .. leftAlone, .. unread];

        if (plan.IsEmpty && App is null)
        {
            if (plan.Unchecked.Count == 0)
            {
                LeaveUninstalledMark();
            }

            Found = string.Join(' ', [Strings.KeypasteAddedNothingHereThatNeedsRemoving, UseText.FinishRemoval(_route), .. unread.Concat(leftAlone).Select(line => line.Text)]);
            Stage = RemovalStage.Idle;
            return;
        }

        Stage = RemovalStage.Confirming;
    }

    private bool CanAsk() => Stage == RemovalStage.Idle;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        _finding = null;
        _plan = null;
        Stage = RemovalStage.Idle;
    }

    private bool CanCancel() => Stage is RemovalStage.Looking or RemovalStage.Confirming;

    /// <summary>Removes what the list showed, then quits, or says what it could not remove or check first.</summary>
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemoveAsync()
    {
        if (_finding is not { } removal || _plan is not { } plan)
        {
            return;
        }

        Stage = RemovalStage.Removing;
        _browsersStopped = true;
        _stopSettingUpBrowsers();
        var results = await Task.Run(() => removal.Remove(plan)).ConfigureAwait(true);
        List<ToolLeft> tools = [.. plan.ToolsLeft, .. results.Select(result => result.ToolLeft).OfType<ToolLeft>()];
        var notRemoved = results.Where(result => result is { Removed: false, ToolLeft: null }).ToList();
        NotChecked = [.. NotRead(plan), .. MayHold(tools)];

        if (notRemoved.Count == 0 && plan.Unchecked.Count == 0)
        {
            if (tools.Count == 0)
            {
                Finish();
                return;
            }

            // Shown before the app goes, since no window can say it after.
            NotRemoved = [.. StillConnected(tools), App is null ? new(Strings.TheApp, UseText.YouRemoveIt(_route), Typed: _route.RemoveCommand) : new(Strings.TheApp, Strings.RemovedOnceYouQuit), .. App is null ? Folder(_contents!, choices: false) : []];
            Stage = RemovalStage.ToolsLeft;
        }
        else
        {
            NotRemoved = [.. StillConnected(tools), .. notRemoved.Select(result => Left(result.Step, Sentence(result.Reason!))), new(Strings.TheApp, App is null ? UseText.YouRemoveIt(_route) : Strings.StaysUntilTheRestIsRemoved, Typed: App is null ? _route.RemoveCommand : null), .. Folder(_contents!, choices: false)];
            Stage = RemovalStage.Unfinished;
        }

        // The app went away while it removed, so no one stays to read it.
        if (_disposed)
        {
            ResumeBrowsers();
        }
    }

    // What keypaste added is gone, or named for the person, so the app and its folder go too.
    private void Finish()
    {
        LeaveUninstalledMark();

        // Without the mark nothing tells the removal that keypaste was not opened again, so it would not start.
        if (App is not null && !UninstalledMark.IsLeft(_home))
        {
            ShowAppStayed();
            return;
        }

        // A second quit while this one signs out finds nothing to finish.
        Stage = RemovalStage.Removing;
        QuitThenRemove(Stay);
    }

    private bool CanRemove() => Stage == RemovalStage.Confirming;

    /// <summary>Says the app could not be removed, in the app started again after its removal failed.</summary>
    internal void ShowAppStayed()
    {
        UninstalledMark.Clear(_home);
        _browsersStopped = true;
        NotRemoved = [new(Strings.TheApp, UseText.YouRemoveIt(_route), Typed: _route.RemoveCommand), .. Folder(_contents ?? HomeContents.Read(_home), choices: false)];
        NotChecked = [];
        Stage = RemovalStage.Unfinished;
    }

    // The person was asked about something else that quitting would lose, and stays.
    private void Stay()
    {
        UninstalledMark.Clear(_home);
        ResumeBrowsers();
        _finding = null;
        _plan = null;
        Stage = RemovalStage.Idle;
    }

    /// <summary>Puts the removal away: stops a look, forgets what the last look found, or stays in keypaste after an unfinished removal.</summary>
    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        if (Stage == RemovalStage.Unfinished)
        {
            ResumeBrowsers();
        }

        _finding = null;
        _plan = null;
        Found = null;
        Stage = RemovalStage.Idle;
    }

    private bool CanClose() => Stage is RemovalStage.Looking or RemovalStage.Unfinished || (Stage == RemovalStage.Idle && Found is not null);

    /// <summary>Quits, for this window's button and every other quit the person makes; the app then goes when all that is left is in AI tools, and stays when anything else is.</summary>
    [RelayCommand]
    private void Quit()
    {
        if (FinishesAtQuit)
        {
            Finish();
            return;
        }

        _quit();
    }

    // Until the person opens keypaste again, no request starts it while the way it was installed removes its files.
    private void LeaveUninstalledMark() => UninstalledMark.Leave(_home, _clock.GetUtcNow());

    private void ResumeBrowsers()
    {
        if (_browsersStopped)
        {
            _browsersStopped = false;
            _resumeSettingUpBrowsers();
        }
    }

    // What goes: the app with its command where keypaste removes both, else what it can remove of its own and what the person does.
    private IEnumerable<RemovalRow> Going(RemovalPlan plan)
    {
        if (App is { } app)
        {
            yield return new RemovalRow(app.RemovesTheCommand || plan.Own.Any(step => step.Kind == RemovalKind.TerminalLink) ? Strings.TheAppAndItsCommand : Strings.TheApp, Strings.RemovalRemoved);
        }
        else
        {
            yield return new RemovalRow(Strings.TheApp, UseText.YouRemoveIt(_route), Typed: _route.RemoveCommand);

            if (plan.Own.Count > 0)
            {
                yield return new RemovalRow(UseText.Listed([.. plan.Own.Select(Name)]), Strings.RemovalRemoved);
            }
        }

        if (plan.Connected.Count > 0)
        {
            yield return new RemovalRow(UseText.Listed(plan.Connected), Strings.RemovalDisconnected);
        }
    }

    // The two parts of keypaste's folder, each with the tick that keeps it, or said to stay where the folder does.
    private List<RemovalRow> Folder(HomeContents contents, bool choices)
    {
        var does = OperatingSystem.IsWindows() ? Strings.MoveToRecycleBin : Strings.MoveToTrash;
        RemovalChoice? Choice(string row) => choices ? new RemovalChoice(UseText.RemovalChoice(row, does)) : null;
        _settings = contents.HasSettings ? Choice(Strings.SettingsAndAgentRules) : null;
        _log = contents.HasLog ? Choice(Strings.ActivityLog) : null;
        List<RemovalRow> rows = [];

        if (contents.HasSettings)
        {
            rows.Add(new RemovalRow(Strings.SettingsAndAgentRules, choices ? does : Strings.RemovalStays, Choice: _settings));
        }

        if (contents.HasLog)
        {
            rows.Add(new RemovalRow(Strings.ActivityLog, choices ? does : Strings.RemovalStays, Choice: _log));
        }

        return rows;
    }

    private IEnumerable<RemovalLine> Warnings(RemovalPlan plan)
    {
        if (App is { AsksForAdministrator: true })
        {
            yield return new RemovalLine(Strings.YourComputerAsksForAnAdministratorsPassword);
        }
        else if (plan.Own.Any(step => step is { Kind: RemovalKind.TerminalLink, AsksForAdministrator: true }))
        {
            yield return new RemovalLine(Strings.MacOSAsksForAnAdministratorsPassword);
        }

        if (App is { ForEveryone: true })
        {
            yield return new RemovalLine(Strings.ThisRemovesKeypasteForEveryone);
        }
    }

    private IEnumerable<RemovalLine> FolderStays(HomeContents contents)
    {
        var folder = Shown(HomeFolder.Shorten(_home));
        string[] others = [.. contents.Others.Select(Shown)];

        if (contents.StaysBecause is { } why)
        {
            yield return new RemovalLine(UseText.FolderStays(folder, why));
        }
        else if (others.Length > _namedFiles)
        {
            yield return new RemovalLine(UseText.NotKeypastesCounted(others.Length, folder), string.Join(Environment.NewLine, others));
        }
        else if (others.Length > 0)
        {
            yield return new RemovalLine(UseText.NotKeypastes(others, folder));
        }
    }

    private static IEnumerable<RemovalLine> Originals(IReadOnlyList<ToolOriginal> originals)
    {
        if (originals.Count > 0)
        {
            yield return new RemovalLine(UseText.OriginalSettingsStay([.. originals.Select(original => original.Tool)]), string.Join(Environment.NewLine, originals.Select(original => Shown(HomeFolder.Shorten(original.Path)))));
        }
    }

    private static IEnumerable<RemovalLine> NotRead(RemovalPlan plan) => plan.Unchecked.Select(note => new RemovalLine(UseText.CouldNotCheck(note.Name, Sentence(note.Reason))));

    private static IEnumerable<RemovalRow> StillConnected(IEnumerable<ToolLeft> tools) => tools.Where(tool => tool.Holds)
        .Select(tool => new RemovalRow(tool.Tool, Strings.RemovalStillConnected, Reason: $"{Shown(Sentence(tool.Reason))} {UseText.DeleteByHand(tool.Entry, FileOf(tool), known: true)}"));

    private static IEnumerable<RemovalLine> MayHold(IEnumerable<ToolLeft> tools) => tools.Where(tool => !tool.Holds)
        .Select(tool => new RemovalLine($"{UseText.CouldNotCheck(tool.Tool, Shown(Sentence(Shortened(tool))))} {UseText.DeleteByHand(tool.Entry, tool.Path is null ? null : Strings.ThatFile, known: false)}"));

    private static string? FileOf(ToolLeft tool) => tool.Path is { } path ? Shown(HomeFolder.Shorten(path)) : null;

    // Why a file didn't read names it.
    private static string Shortened(ToolLeft tool) => tool.Path is { } path ? tool.Reason.Replace(path, HomeFolder.Shorten(path), StringComparison.Ordinal) : tool.Reason;

    private static RemovalRow Left(RemovalStep step, string reason) => step.Kind == RemovalKind.TerminalLink
        ? new(UseText.KeypasteCommandAt(Shown(HomeFolder.Shorten(step.Name))), Strings.RemovalStillThere, Typed: _command, Reason: reason)
        : new(Name(step), step.Connects ? Strings.RemovalStillConnected : Strings.RemovalStillThere, Reason: reason);

    private static string Name(RemovalStep step) => step.Kind switch
    {
        RemovalKind.AiTool or RemovalKind.Browser => step.Name,
        RemovalKind.TerminalLink => Strings.TheKeypasteCommand,
        RemovalKind.LinkHandler => Strings.KeypasteLinksOpeningInKeypaste,
        RemovalKind.MenuEntry => Strings.KeypasteInTheApplicationsMenu,
        RemovalKind.WindowsHelloKey => Strings.KeypastesWindowsHelloKey,
        RemovalKind.TouchIdKeys => Strings.KeypastesTouchIdKeys,
        _ => Strings.OpenAtLogin,
    };

    private static string Shown(string path) => DisplayTextSanitizer.Sanitize(path).Text;

    private static string Sentence(string reason) =>
        reason.Length == 0 ? reason : char.ToUpperInvariant(reason[0]) + reason[1..].TrimEnd('.') + ".";
}
