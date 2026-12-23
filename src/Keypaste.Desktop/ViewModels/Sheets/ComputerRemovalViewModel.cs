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

    // How many lines Removed shows before it counts the rest.
    private const int _shownRemoved = 3;

    // The command as a person types it.
    private const string _command = "keypaste";

    private readonly Func<ComputerRemoval> _removal;
    private readonly string _home;
    private readonly Action _stopSettingUpBrowsers;
    private readonly Action _resumeSettingUpBrowsers;
    private readonly Action _quit;
    private readonly string _finish;
    private readonly List<RemovalRow> _kept;
    private ComputerRemoval? _finding;
    private RemovalPlan? _plan;
    private List<RemovalRow> _unchecked = [];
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
    /// <param name="signedIn">Whether this computer is signed in to a keypaste account, which stays.</param>
    internal ComputerRemovalViewModel(
        Func<ComputerRemoval> removal,
        string keptFolder,
        InstallRoute route,
        TimeProvider clock,
        Action stopSettingUpBrowsers,
        Action resumeSettingUpBrowsers,
        Action quit,
        IReadOnlyList<string>? vaults = null,
        bool signedIn = false)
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
        _finish = UseText.FinishRemoval(route);
        VaultsStay = vaults is [_] ? Strings.YourVaultFileStaysSentence : Strings.YourVaultFilesStaySentence;
        _kept = [vaults is [var only] ? new RemovalRow("file", UseText.VaultAndItsBackups(System.IO.Path.GetFileNameWithoutExtension(Shown(only))), Shown(HomeFolder.Shorten(only))) : new RemovalRow("file", Strings.YourVaultsAndTheirBackups)];

        if (signedIn)
        {
            _kept.Add(new RemovalRow("user", Strings.YourKeypasteAccount));
        }

        _stopSettingUpBrowsers = stopSettingUpBrowsers;
        _resumeSettingUpBrowsers = resumeSettingUpBrowsers;
        _quit = quit;
    }

    /// <summary>What removes the app and keypaste's folder once the app has quit; null where keypaste can't, so the person does it and the folder stays.</summary>
    internal AppRemoval? App { get; init; }

    /// <summary>Ends this computer's sign-in on the service, before its file goes.</summary>
    internal Func<Task> SignOut { get; init; } = () => Task.CompletedTask;

    /// <summary>Quits the app with <see cref="App"/> waiting to remove it, or calls the action it is given when the person stays.</summary>
    internal Action<Action> QuitThenRemove { get; init; } = _ => { };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLooking), nameof(IsConfirming), nameof(IsRemoving), nameof(IsUnfinished), nameof(ShowsForm), nameof(Status), nameof(IsOpen), nameof(Title))]
    [NotifyCanExecuteChangedFor(nameof(AskCommand), nameof(CancelCommand), nameof(RemoveCommand), nameof(CloseCommand))]
    internal partial RemovalStage Stage { get; private set; }

    internal bool IsLooking => Stage == RemovalStage.Looking;

    internal bool IsConfirming => Stage == RemovalStage.Confirming;

    internal bool IsRemoving => Stage == RemovalStage.Removing;

    internal bool IsUnfinished => Stage == RemovalStage.Unfinished;

    internal bool ShowsForm => Stage is RemovalStage.Confirming or RemovalStage.Removing or RemovalStage.Unfinished;

    /// <summary>Whether the dialog shows: a look, a list, a removal, or what the last look found.</summary>
    internal bool IsOpen => Stage != RemovalStage.Idle || Found is not null;

    /// <summary>The sheet's title: the question, what an unfinished removal came to, or its menu's name while it looks and removes.</summary>
    internal string Title => Stage switch
    {
        RemovalStage.Confirming => Strings.RemoveKeypasteFromThisComputerAsked,
        RemovalStage.Unfinished => Strings.KeypasteCouldntRemoveAllOfIt,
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

    /// <summary>The sheet's one statement: the vault files stay.</summary>
    internal string VaultsStay { get; }

    /// <summary>
    /// What the removal takes out, the AI tools on one line and the browsers on another; past three lines, keypaste's folder on its own line
    /// and the rest counted on a last one.
    /// </summary>
    [ObservableProperty]
    internal partial IReadOnlyList<RemovalRow> Removed { get; private set; } = [];

    /// <summary>
    /// What stays: the vaults and their backups, the account this computer is signed in to, keypaste's folder where the app stays, the files
    /// there and the AI tools' first settings that are the person's, then what sits where keypaste writes but isn't keypaste's, such as the
    /// person's own login entry, and what it could not check, each with why.
    /// </summary>
    [ObservableProperty]
    internal partial IReadOnlyList<RemovalRow> Stays { get; private set; } = [];

    /// <summary>What says the system asks for an administrator's password on the way; null when it doesn't.</summary>
    [ObservableProperty]
    internal partial string? AsksForAdministrator { get; private set; }

    /// <summary>Whether other people on this computer lose keypaste too.</summary>
    internal bool RemovesForEveryone => App is { ForEveryone: true };

    /// <summary>What the person does to remove the app, where keypaste can't or couldn't; null when it goes on its own.</summary>
    internal string? Finish => App is null || AppStayed ? _finish : null;

    /// <summary>Whether the app is among what could not be removed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Finish))]
    internal partial bool AppStayed { get; private set; }

    /// <summary>What could not be removed or checked, each with why.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<RemovalRow> NotRemoved { get; private set; } = [];

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (Stage == RemovalStage.Unfinished)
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
        var (plan, contents) = await Task.Run(() => (removal.Plan(), HomeContents.Read(_home))).ConfigureAwait(true);

        if (Stage != RemovalStage.Looking)
        {
            return;
        }

        _finding = removal;
        _plan = plan;
        _contents = contents;
        _unchecked = [.. plan.Unchecked.Select(note => new RemovalRow("info", UseText.CouldNotCheck(note.Name, Sentence(note.Reason))))];
        List<RemovalRow> leftAlone = [.. plan.LeftAlone.Select(note => new RemovalRow("info", UseText.Leaves(note.Name, Sentence(note.Reason))))];
        Removed = Counted(Lines(plan.Steps), App is not null && contents.StaysBecause is null ? Folder() : null);
        Stays = [.. _kept, .. FolderStays(contents), .. Originals(plan.Originals), .. leftAlone, .. _unchecked];
        AsksForAdministrator = App is { AsksForAdministrator: true } ? Strings.YourComputerAsksForAnAdministratorsPassword
            : OperatingSystem.IsMacOS() && plan.Steps.Any(step => step.Kind == RemovalKind.TerminalLink) ? Strings.MacOSAsksForAnAdministratorsPassword
            : null;

        if (plan.IsEmpty && App is null)
        {
            if (plan.Unchecked.Count == 0)
            {
                LeaveUninstalledMark();
            }

            Found = string.Join(' ', [Strings.KeypasteAddedNothingHereThatNeedsRemoving, _finish, .. _unchecked.Concat(leftAlone).Select(row => row.Text)]);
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
        var notRemoved = results.Where(result => !result.Removed).ToList();

        if (notRemoved.Count == 0 && plan.Unchecked.Count == 0)
        {
            LeaveUninstalledMark();

            if (App is null)
            {
                _quit();
                return;
            }

            if (UninstalledMark.IsLeft(_home))
            {
                if (_contents is { StaysBecause: null })
                {
                    await SignOut().ConfigureAwait(true);
                }

                QuitThenRemove(Stay);
                return;
            }

            // Without the mark nothing tells the removal that keypaste was not opened again, so it would not start.
            ShowAppStayed();
            return;
        }

        NotRemoved = [.. notRemoved.Select(result => Left(result.Step, Sentence(result.Reason!))), .. _unchecked, .. App is null ? [] : AppAndFolder(Strings.ItStaysUntilTheRestIsRemoved)];
        Stage = RemovalStage.Unfinished;

        // Settings or the unlock screen went away while it removed, so no one stays to read it.
        if (_disposed)
        {
            ResumeBrowsers();
        }
    }

    private bool CanRemove() => Stage == RemovalStage.Confirming;

    /// <summary>Says the app could not be removed, in the app started again after its removal failed.</summary>
    internal void ShowAppStayed()
    {
        _browsersStopped = true;
        NotRemoved = AppAndFolder(Strings.ItCouldntBeRemoved);
        AppStayed = true;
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
        AppStayed = false;
        Stage = RemovalStage.Idle;
    }

    private bool CanClose() => Stage is RemovalStage.Looking or RemovalStage.Unfinished || (Stage == RemovalStage.Idle && Found is not null);

    [RelayCommand]
    private void Quit() => _quit();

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

    /// <summary>The steps as lines, in the plan's order: the AI tools together, the browsers together and each other thing alone.</summary>
    private static List<RemovalRow> Lines(IReadOnlyList<RemovalStep> steps)
    {
        List<RemovalRow> lines = [];

        foreach (var kind in steps.GroupBy(step => step.Kind))
        {
            string[] names = [.. kind.Select(step => step.Name)];
            lines.Add(kind.Key switch
            {
                RemovalKind.AiTool => new RemovalRow(Icon(kind.Key), UseText.KeypasteIn(UseText.Listed(names))),
                RemovalKind.Browser => new RemovalRow(Icon(kind.Key), UseText.BrowserFillIn(UseText.Listed(names))),
                RemovalKind.TerminalLink => new RemovalRow(Icon(kind.Key), Strings.TheKeypasteCommand, Shown(HomeFolder.Shorten(names[0])), Typed: _command),
                _ => new RemovalRow(Icon(kind.Key), Name(kind.First())),
            });
        }

        return lines;
    }

    private RemovalRow Folder(string? reason = null) => new("folder", Strings.YourSettingsAgentRulesAndActivityLog, Shown(HomeFolder.Shorten(_home)), reason);

    private List<RemovalRow> AppAndFolder(string reason) => [new("app-window", Strings.TheKeypasteApp, Reason: reason), Folder()];

    private List<RemovalRow> FolderStays(HomeContents contents)
    {
        if (App is null)
        {
            return [Folder()];
        }

        if (contents.StaysBecause is { } why)
        {
            return [Folder(Sentence(why))];
        }

        string[] others = [.. contents.Others.Select(Shown)];

        return others.Length switch
        {
            0 => [],
            <= _shownRemoved => [new("file", UseText.Listed(others), Shown(HomeFolder.Shorten(_home)), UseText.KeypasteDidntPutThere(others.Length))],
            _ => [new("file", UseText.OtherFiles(others.Length), Shown(HomeFolder.Shorten(_home)), UseText.KeypasteDidntPutThere(others.Length), string.Join(Environment.NewLine, others))],
        };
    }

    private static List<RemovalRow> Originals(IReadOnlyList<ToolOriginal> originals) => originals.Count == 0
        ? []
        : [new("file", UseText.OriginalSettingsOf(UseText.Listed([.. originals.Select(original => original.Tool)])), originals is [var only] ? Shown(HomeFolder.Shorten(only.Path)) : null, Strings.CopiedBeforeKeypastesFirstChange, originals.Count == 1 ? null : string.Join(Environment.NewLine, originals.Select(original => Shown(HomeFolder.Shorten(original.Path)))))];

    // keypaste's folder is never counted with the rest: it holds the activity log.
    private static List<RemovalRow> Counted(List<RemovalRow> lines, RemovalRow? folder) => lines.Count <= _shownRemoved
        ? [.. lines, .. Given(folder)]
        : [.. lines.Take(_shownRemoved), .. Given(folder), new RemovalRow("ellipsis", UseText.AndMore(lines.Count - _shownRemoved), Rest: string.Join(Environment.NewLine, lines.Skip(_shownRemoved).Select(line => line.Text)))];

    private static List<RemovalRow> Given(RemovalRow? row) => row is null ? [] : [row];

    private static RemovalRow Left(RemovalStep step, string reason) =>
        new(Icon(step.Kind), step.Kind == RemovalKind.TerminalLink ? UseText.KeypasteCommandAt(Shown(HomeFolder.Shorten(step.Name))) : Name(step), Reason: reason, Typed: step.Kind == RemovalKind.TerminalLink ? _command : null);

    private static string Name(RemovalStep step) => step.Kind switch
    {
        RemovalKind.AiTool => UseText.KeypasteIn(step.Name),
        RemovalKind.Browser => UseText.BrowserFillIn(step.Name),
        RemovalKind.LinkHandler => Strings.KeypasteLinksOpeningInKeypaste,
        RemovalKind.MenuEntry => Strings.KeypasteInTheApplicationsMenu,
        RemovalKind.WindowsHelloKey => Strings.KeypastesWindowsHelloKey,
        RemovalKind.TouchIdKeys => Strings.KeypastesTouchIdKeys,
        _ => Strings.OpenAtLogin,
    };

    private static string Icon(RemovalKind kind) => kind switch
    {
        RemovalKind.AiTool => "plug",
        RemovalKind.Browser => "globe",
        RemovalKind.TerminalLink => "terminal",
        RemovalKind.LinkHandler => "link",
        RemovalKind.MenuEntry => "app-window",
        RemovalKind.WindowsHelloKey or RemovalKind.TouchIdKeys => "fingerprint",
        _ => "play",
    };

    private static string Shown(string path) => DisplayTextSanitizer.Sanitize(path).Text;

    private static string Sentence(string reason) =>
        reason.Length == 0 ? reason : char.ToUpperInvariant(reason[0]) + reason[1..].TrimEnd('.') + ".";
}
