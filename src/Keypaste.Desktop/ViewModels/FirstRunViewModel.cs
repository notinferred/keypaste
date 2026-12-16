namespace Keypaste.Desktop.ViewModels;

/// <summary>Where first run is.</summary>
internal enum FirstRunStep
{
    /// <summary>The wordmark, one line, Get started and Open a KeePass file.</summary>
    Welcome,

    /// <summary>The four ideas, one at a time.</summary>
    Tour,

    /// <summary>One line linking the terms of use; nothing is agreed here.</summary>
    Terms,

    /// <summary>The databases KeePassXC last opened, to open one of them or choose another file.</summary>
    Choose,

    /// <summary>The unlock screen's own form: creating a vault and how it unlocks, or opening a KeePass file.</summary>
    Form,

    /// <summary>On a Mac, after the vault is made or opened: the switch that lets a terminal run keypaste.</summary>
    Terminal,
}

/// <summary>
/// First run, on the unlock screen of a computer that has opened no vault: welcome, the tour, the terms, then creating a vault or
/// opening a KeePass file in the screen's own form, and on a Mac the terminal step once the vault is open.
/// </summary>
internal sealed partial class FirstRunViewModel : ObservableObject
{
    private readonly UnlockViewModel _unlock;
    private Action? _done;

    /// <param name="unlock">The unlock screen whose form creates or opens the vault.</param>
    internal FirstRunViewModel(UnlockViewModel unlock)
    {
        ArgumentNullException.ThrowIfNull(unlock);
        _unlock = unlock;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcome), nameof(IsTour), nameof(IsTerms), nameof(IsChoosing), nameof(IsTerminal), nameof(ShowsOwnStep))]
    internal partial FirstRunStep Step { get; private set; }

    internal bool IsWelcome => Step == FirstRunStep.Welcome;

    internal bool IsTour => Step == FirstRunStep.Tour;

    internal bool IsTerms => Step == FirstRunStep.Terms;

    internal bool IsChoosing => Step == FirstRunStep.Choose;

    internal bool IsTerminal => Step == FirstRunStep.Terminal;

    /// <summary>Whether first run draws the step itself, rather than the unlock screen's form.</summary>
    internal bool ShowsOwnStep => Step != FirstRunStep.Form;

    /// <summary>The tour while it shows, from its first card each time it is entered.</summary>
    [ObservableProperty]
    internal partial TourViewModel? Tour { get; private set; }

    /// <summary>The terminal step, once the vault is open on a Mac that offers it.</summary>
    [ObservableProperty]
    internal partial TerminalStepViewModel? Terminal { get; private set; }

    /// <summary>The databases KeePassXC last opened, which Open a KeePass file lists first.</summary>
    internal IReadOnlyList<KeePassXcDatabaseItem> KeePassXc => _unlock.KeePassXc;

    /// <summary>Opens the vault KeePassXC last opened that the person picked.</summary>
    internal KeePassXcDatabaseItem? SelectedKeePassXc
    {
        get => null;
        set
        {
            if (value is not null && _unlock.Offer(value.Path))
            {
                Step = FirstRunStep.Form;
            }

            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private void GetStarted() => ShowTour();

    /// <summary>Open a KeePass file: KeePassXC's own databases where it has any, otherwise the system's open panel at once.</summary>
    [RelayCommand]
    private async Task OpenKeePassFileAsync()
    {
        if (KeePassXc.Count > 0)
        {
            Step = FirstRunStep.Choose;
            return;
        }

        await ChooseFileAsync().ConfigureAwait(true);
    }

    /// <summary>Asks for a file in the system's open panel and opens the form on it.</summary>
    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        await _unlock.BrowseAsync().ConfigureAwait(true);

        if (_unlock.HasSelection)
        {
            Step = FirstRunStep.Form;
        }
    }

    /// <summary>The terms step's Continue: the create form, at a new file in the person's documents.</summary>
    [RelayCommand]
    private void Continue()
    {
        _unlock.BeginCreateHere();
        Step = FirstRunStep.Form;
    }

    /// <summary>Back, from the step after the welcome.</summary>
    [RelayCommand]
    private void Back()
    {
        switch (Step)
        {
            case FirstRunStep.Terms:
                ShowTour();
                Tour!.ToLast();
                break;
            case FirstRunStep.Form when _unlock.IsCreating:
                _unlock.CancelCreateAsync();
                Step = FirstRunStep.Terms;
                break;
            default:
                _unlock.SelectedPath = null;
                Step = FirstRunStep.Welcome;
                break;
        }
    }

    /// <summary>Shows the form, as a vault chosen or handed to the screen does whatever step was showing.</summary>
    internal void ShowForm() => Step = FirstRunStep.Form;

    /// <summary>Called by the unlock screen once the vault is open: the terminal step where one is offered, otherwise the vault at once.</summary>
    /// <param name="terminal">The terminal step, or null where none is offered.</param>
    /// <param name="done">Shows the vault.</param>
    internal void Opened(TerminalStepViewModel? terminal, Action done)
    {
        ArgumentNullException.ThrowIfNull(done);

        if (terminal is null)
        {
            done();
            return;
        }

        _done = done;
        Terminal = terminal;
        Step = FirstRunStep.Terminal;
    }

    /// <summary>The terminal step's Continue: the vault.</summary>
    [RelayCommand]
    private void Finish()
    {
        var done = _done;
        _done = null;
        done?.Invoke();
    }

    private void ShowTour()
    {
        Tour = new TourViewModel(_ => Step = FirstRunStep.Terms, () => Step = FirstRunStep.Welcome);
        Step = FirstRunStep.Tour;
    }
}
