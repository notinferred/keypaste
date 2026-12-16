namespace Keypaste.Desktop.ViewModels;

/// <summary>Where the vault screen is.</summary>
internal enum FirstRunStep
{
    /// <summary>The KeePass files found on this computer, to open one of them, then Create a vault.</summary>
    Choose,

    /// <summary>The unlock screen's own form: creating a vault, or opening a KeePass file.</summary>
    Form,
}

/// <summary>
/// The vault screen of a computer that has opened no vault, offering only what keypaste can't work without. Where KeePass files are
/// found, such as the databases KeePassXC last opened, they come first, then Create a vault; with none, the create form at once.
/// Open a file… and the terms of use are links at the screen's foot.
/// </summary>
internal sealed partial class FirstRunViewModel : ObservableObject
{
    private readonly UnlockViewModel _unlock;

    /// <param name="unlock">The unlock screen whose form creates or opens the vault.</param>
    internal FirstRunViewModel(UnlockViewModel unlock)
    {
        ArgumentNullException.ThrowIfNull(unlock);
        _unlock = unlock;

        if (FoundFiles)
        {
            Step = FirstRunStep.Choose;
        }
        else
        {
            CreateVault();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoosing), nameof(ShowsOwnStep))]
    internal partial FirstRunStep Step { get; private set; }

    internal bool IsChoosing => Step == FirstRunStep.Choose;

    /// <summary>Whether the screen draws the found files itself, rather than the unlock screen's form.</summary>
    internal bool ShowsOwnStep => Step != FirstRunStep.Form;

    /// <summary>The KeePass files found on this computer: the databases KeePassXC last opened.</summary>
    internal IReadOnlyList<KeePassXcDatabaseItem> KeePassXc => _unlock.KeePassXc;

    /// <summary>Whether any KeePass file was found, so the form has the list to go back to.</summary>
    internal bool FoundFiles => KeePassXc.Count > 0;

    /// <summary>Opens the found file the person picked.</summary>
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

    /// <summary>The create form, at a new file in the person's documents.</summary>
    [RelayCommand]
    private void CreateVault()
    {
        _unlock.BeginCreateHere();
        Step = FirstRunStep.Form;
    }

    /// <summary>Open a file…: the system's open panel, and the form on the file chosen, leaving the create form; choosing none leaves the screen as it was.</summary>
    [RelayCommand]
    private async Task ChooseFileAsync() => await _unlock.BrowseAsync().ConfigureAwait(true);

    /// <summary>Back from the form, to the found files, or with none found from opening a file to the create form.</summary>
    [RelayCommand]
    private async Task BackAsync()
    {
        if (_unlock.IsCreating)
        {
            await _unlock.CancelCreateAsync().ConfigureAwait(true);
        }

        _unlock.SelectedPath = null;

        if (FoundFiles)
        {
            Step = FirstRunStep.Choose;
        }
        else
        {
            CreateVault();
        }
    }

    /// <summary>Shows the form, as a vault chosen or handed to the screen does whatever step was showing.</summary>
    internal void ShowForm() => Step = FirstRunStep.Form;
}
