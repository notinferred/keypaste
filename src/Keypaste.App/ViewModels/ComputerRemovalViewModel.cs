using Keypaste.App.Resources;
using Keypaste.Core.Removal;

namespace Keypaste.App.ViewModels;

/// <summary>Where Uninstall keypaste… stands.</summary>
internal enum RemovalStage
{
    /// <summary>Nothing shows.</summary>
    Idle,

    /// <summary>keypaste is asking each AI tool and reading each browser.</summary>
    Looking,

    /// <summary>The list of what will be removed waits for the person's word.</summary>
    Confirming,

    /// <summary>keypaste is removing what the person agreed to.</summary>
    Removing,

    /// <summary>Something could not be removed or checked, and the person reads what before quitting or staying.</summary>
    Unfinished,
}

/// <summary>
/// Help › Uninstall keypaste…, over the window or the unlock screen: finds what keypaste added, lists it,
/// removes it on the person's word and quits, or says what it could not remove or check first.
/// </summary>
internal sealed partial class ComputerRemovalViewModel : ObservableObject, IDisposable
{
    private readonly Func<ComputerRemoval> _removal;
    private readonly Action _stopSettingUpBrowsers;
    private readonly Action _resumeSettingUpBrowsers;
    private readonly Action _quit;
    private ComputerRemoval? _finding;
    private RemovalPlan? _plan;
    private bool _browsersStopped;
    private bool _disposed;

    /// <param name="removal">Finds and removes what keypaste added.</param>
    /// <param name="keptFolder">keypaste's own folder, which stays.</param>
    /// <param name="stopSettingUpBrowsers">Stops the app's own check, which would set each browser up again before the app quits.</param>
    /// <param name="resumeSettingUpBrowsers">Starts that check again once the person stays after an unfinished removal.</param>
    /// <param name="quit">Quits the app.</param>
    internal ComputerRemovalViewModel(Func<ComputerRemoval> removal, string keptFolder, Action stopSettingUpBrowsers, Action resumeSettingUpBrowsers, Action quit)
    {
        ArgumentNullException.ThrowIfNull(removal);
        ArgumentException.ThrowIfNullOrEmpty(keptFolder);
        ArgumentNullException.ThrowIfNull(stopSettingUpBrowsers);
        ArgumentNullException.ThrowIfNull(resumeSettingUpBrowsers);
        ArgumentNullException.ThrowIfNull(quit);

        _removal = removal;
        Kept = UseText.VaultsAndFolderStay(keptFolder);
        _stopSettingUpBrowsers = stopSettingUpBrowsers;
        _resumeSettingUpBrowsers = resumeSettingUpBrowsers;
        _quit = quit;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLooking), nameof(IsConfirming), nameof(IsRemoving), nameof(IsUnfinished), nameof(ShowsForm), nameof(Status), nameof(IsOpen))]
    [NotifyCanExecuteChangedFor(nameof(AskCommand), nameof(CancelCommand), nameof(RemoveCommand), nameof(CloseCommand))]
    internal partial RemovalStage Stage { get; private set; }

    internal bool IsLooking => Stage == RemovalStage.Looking;

    internal bool IsConfirming => Stage == RemovalStage.Confirming;

    internal bool IsRemoving => Stage == RemovalStage.Removing;

    internal bool IsUnfinished => Stage == RemovalStage.Unfinished;

    internal bool ShowsForm => Stage is RemovalStage.Confirming or RemovalStage.Removing or RemovalStage.Unfinished;

    /// <summary>Whether the dialog shows: a look, a list, a removal, or what the last look found.</summary>
    internal bool IsOpen => Stage != RemovalStage.Idle || Found is not null;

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

    /// <summary>What stays, and what the person does afterwards.</summary>
    internal string Kept { get; }

    /// <summary>Each thing the removal takes out, in the person's words.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Listed { get; private set; } = [];

    /// <summary>What keypaste could not read and leaves, each with why.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnchecked))]
    internal partial IReadOnlyList<string> Unchecked { get; private set; } = [];

    internal bool HasUnchecked => Unchecked.Count > 0;

    /// <summary>What sits where keypaste writes but is not keypaste's, such as the person's own login entry, each with why it stays.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLeftAlone))]
    internal partial IReadOnlyList<string> LeftAlone { get; private set; } = [];

    internal bool HasLeftAlone => LeftAlone.Count > 0;

    /// <summary>Whether removing the terminal link opens the system's administrator dialog.</summary>
    [ObservableProperty]
    internal partial bool AsksForAdministrator { get; private set; }

    /// <summary>What could not be removed or checked, each with why.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> NotRemoved { get; private set; } = [];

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
        var plan = await Task.Run(removal.Plan).ConfigureAwait(true);

        if (Stage != RemovalStage.Looking)
        {
            return;
        }

        _finding = removal;
        _plan = plan;
        Listed = [.. plan.Steps.Select(Listing)];
        Unchecked = [.. plan.Unchecked.Select(note => UseText.CouldNotCheck(note.Name, Sentence(note.Reason)))];
        LeftAlone = [.. plan.LeftAlone.Select(note => UseText.Leaves(note.Name, Sentence(note.Reason)))];
        AsksForAdministrator = OperatingSystem.IsMacOS() && plan.Steps.Any(step => step.Kind == RemovalKind.TerminalLink);

        if (plan.IsEmpty)
        {
            Found = string.Join(' ', [Strings.KeypasteAddedNothingHereThatNeedsRemoving, .. Unchecked, .. LeftAlone]);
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
            _quit();
            return;
        }

        NotRemoved = [.. notRemoved.Select(result => $"{Listing(result.Step)}: {Sentence(result.Reason!)}"), .. Unchecked];
        Stage = RemovalStage.Unfinished;

        // Settings or the unlock screen went away while it removed, so no one stays to read it.
        if (_disposed)
        {
            ResumeBrowsers();
        }
    }

    private bool CanRemove() => Stage == RemovalStage.Confirming;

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

    [RelayCommand]
    private void Quit() => _quit();

    private void ResumeBrowsers()
    {
        if (_browsersStopped)
        {
            _browsersStopped = false;
            _resumeSettingUpBrowsers();
        }
    }

    private static string Listing(RemovalStep step) => step switch
    {
        { Kind: RemovalKind.AiTool } => UseText.KeypasteIn(step.Name),
        { Kind: RemovalKind.Browser } => UseText.BrowserFillIn(step.Name),
        { Kind: RemovalKind.TerminalLink, Restores: { } backup } => UseText.KeypasteCommandAtPuttingBack(step.Name, backup),
        { Kind: RemovalKind.TerminalLink } => UseText.KeypasteCommandAt(step.Name),
        { Kind: RemovalKind.LinkHandler } => Strings.KeypasteLinksOpeningInKeypaste,
        _ => Strings.OpenAtLogin,
    };

    private static string Sentence(string reason) =>
        reason.Length == 0 ? reason : char.ToUpperInvariant(reason[0]) + reason[1..].TrimEnd('.') + ".";
}
