using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels;

/// <summary>The lock screen's one column and first run: what the column shows, creating a vault in two steps, and how the screen hands over once a vault opens.</summary>
internal sealed partial class UnlockViewModel
{
    /// <summary>First run, on a computer that has opened no vault; null once any vault was opened here.</summary>
    internal FirstRunViewModel? FirstRun { get; private set; }

    /// <summary>Whether first run draws its own step rather than the form.</summary>
    internal bool ShowsFirstRunStep => FirstRun is { ShowsOwnStep: true };

    /// <summary>Whether the form is first run's: 104 and 105's headings and Back, rather than the lock screen's.</summary>
    internal bool IsFirstRunForm => FirstRun is not null;

    /// <summary>Whether the lock screen draws its locked vault: the form opens a vault outside first run.</summary>
    internal bool ShowsLockedVault => IsOpening && FirstRun is null;

    /// <summary>Whether first run opens the chosen file, drawn as Open a KeePass file.</summary>
    internal bool ShowsOpenFile => IsOpening && FirstRun is not null;

    /// <summary>Whether the column has nothing to open: no vault is chosen outside first run, as when the chosen one is missing.</summary>
    internal bool ShowsNoVault => ShowsWelcome && FirstRun is null;

    /// <summary>Makes the terminal step a Mac's first run shows once the vault is open, or null where none is offered.</summary>
    internal Func<TerminalStepViewModel?>? TerminalStep { get; init; }

    /// <summary>The vaults Open another vault… lists: the ones this computer opened, but the one on screen.</summary>
    internal IReadOnlyList<RecentVaultItem> OtherVaults =>
        [.. Recent.Where(row => _selectedPath is null || !string.Equals(row.Path, _selectedPath, PathIdentity.Comparison))];

    /// <summary>The Touch ID or Windows Hello button's words.</summary>
    internal string QuickUnlockButtonLabel => QuickUnlockName == MachineQuickUnlock.TouchIdName ? Strings.UseTouchId : Strings.UseWindowsHello;

    /// <summary>Whether the column shows Unlock under the field: where no Touch ID or Windows Hello leads, or a key file or YubiKey is chosen.</summary>
    internal bool ShowsUnlockButton => !IsAsleep && (!OffersQuickUnlock || HasKeyfile || UsesHardwareKey);

    /// <summary>The key the field says unlocks: Return on a Mac, Enter elsewhere.</summary>
#pragma warning disable CA1822
    internal string ReturnHint => OperatingSystem.IsMacOS() ? Strings.ReturnUnlocks : Strings.EnterUnlocks;
#pragma warning restore CA1822

    /// <summary>Whether the field says Return unlocks: something is typed and Return presses Unlock.</summary>
    internal bool ShowsReturnHint => MaskedLength > 0 && UnlocksOnReturn && !Busy;

    /// <summary>Shows first run's form step, as a vault chosen or handed to the screen does.</summary>
    private void FollowSelection()
    {
        if (_selectedPath is not null && FirstRun is { ShowsOwnStep: true, IsTerminal: false } first)
        {
            first.ShowForm();
        }

        OnPropertyChanged(nameof(OtherVaults));
        OnPropertyChanged(nameof(ShowsNoVault));
    }

    // Creating opened from a menu while first run shows its own step shows the form, as choosing a vault does.
    partial void OnIsCreatingChanged(bool value)
    {
        if (value && FirstRun is { ShowsOwnStep: true, IsTerminal: false } first)
        {
            first.ShowForm();
        }
    }

    private void StartFirstRun()
    {
        if (Recent.Count == 0 && _selectedPath is null)
        {
            FirstRun = new FirstRunViewModel(this);
            FirstRun.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(FirstRunViewModel.Step))
                {
                    OnPropertyChanged(nameof(ShowsFirstRunStep));
                }
            };
        }
    }

    /// <summary>Hands the open vault over: through first run's terminal step where it shows one, otherwise to the window at once.</summary>
    private void Land()
    {
        if (FirstRun is { } first)
        {
            first.Opened(TerminalStep?.Invoke(), _unlocked);
            return;
        }

        _unlocked();
    }

    // Creating: the name, where it is saved and the master password twice, then how it unlocks.

    /// <summary>Whether creating has moved on to how the vault unlocks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCreatingDetails))]
    internal partial bool IsChoosingMethods { get; private set; }

    /// <summary>Whether creating asks the name, the place and the master password.</summary>
    internal bool IsCreatingDetails => IsCreating && !IsChoosingMethods;

    /// <summary>The new vault's name, which names its file.</summary>
    internal string NewVaultTitle
    {
        get => NewVaultPath is { } path ? System.IO.Path.GetFileNameWithoutExtension(path) : string.Empty;
        set
        {
            if (NewVaultPath is { } path && System.IO.Path.GetDirectoryName(path) is { } folder)
            {
                NewVaultPath = System.IO.Path.Combine(folder, value.Trim() + ".kdbx");
                OnPropertyChanged(nameof(SavedIn));
            }
        }
    }

    /// <summary>The folder the chosen file is in, the home folder written as ~, under its name on first run's Open a KeePass file.</summary>
    internal string SelectedFolder => SelectedPath is { } path && System.IO.Path.GetDirectoryName(path) is { } folder ? Shown(HomeShort(folder)) : string.Empty;

    /// <summary>Where the new vault is saved, the home folder written as ~.</summary>
    internal string SavedIn => NewVaultPath is { } path ? Shown(HomeShort(path)) : string.Empty;

    /// <summary>The system's save panel, for another place or name.</summary>
    [RelayCommand]
    private async Task ChangeLocationAsync()
    {
        if (await _picker.PickNewAsync().ConfigureAwait(true) is { } path)
        {
            NewVaultPath = System.IO.Path.GetFullPath(path);
            OnPropertyChanged(nameof(NewVaultTitle));
            OnPropertyChanged(nameof(SavedIn));
            Message = string.Empty;
        }
    }

    /// <summary>Opens the create form for a vault named Personal in the person's documents, or Personal 2 and on where that is taken.</summary>
    internal void BeginCreateHere()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        folder = folder.Length > 0 ? folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = System.IO.Path.Combine(folder, "Personal.kdbx");

        for (var n = 2; VaultCreation.Inspect(path) == VaultDestination.Occupied; n++)
        {
            path = System.IO.Path.Combine(folder, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Personal {n}.kdbx"));
        }

        BeginCreate(path);
    }

    /// <summary>The first create step's Create vault: on to how the vault unlocks, once both passwords match.</summary>
    [RelayCommand]
    private void ChooseMethods()
    {
        if (_new.Length == 0)
        {
            Fail(ExplainCreation(VaultCreationOutcome.EmptyPassword, null));
            return;
        }

        if (!_new.ValueEquals(_confirm))
        {
            Fail(ExplainCreation(VaultCreationOutcome.PasswordsDoNotMatch, null));
            return;
        }

        Message = string.Empty;
        IsChoosingMethods = true;
    }

    /// <summary>Back from creating: from how it unlocks to the name and passwords, then out of creating.</summary>
    [RelayCommand]
    private async Task BackFromCreateAsync()
    {
        if (IsChoosingMethods)
        {
            IsChoosingMethods = false;
            return;
        }

        if (FirstRun is { } first)
        {
            first.BackCommand.Execute(null);
            return;
        }

        await CancelCreateAsync().ConfigureAwait(true);
    }

    /// <summary>Back from first run's Open a KeePass file, to the welcome.</summary>
    [RelayCommand]
    private void BackFromOpen() => FirstRun?.BackCommand.Execute(null);

    /// <summary>Whether this computer offers Touch ID or Windows Hello, so how a new vault unlocks lists it.</summary>
    internal bool OffersQuickUnlockSetup => _session.QuickUnlock is not null;

    /// <summary>The quick unlock's row: Touch ID or Windows Hello.</summary>
    internal string QuickUnlockSetupName => QuickUnlockName;

    /// <summary>What the quick unlock's row says under its name.</summary>
    internal string QuickUnlockSetupNote => QuickUnlockName == MachineQuickUnlock.TouchIdName ? Strings.InsteadOfTypingOnThisMac : Strings.InsteadOfTypingOnThisComputer;

    /// <summary>Whether the new vault is kept for Touch ID or Windows Hello once made; on unless the person turns it off.</summary>
    [ObservableProperty]
    internal partial bool KeepsQuickUnlock { get; set; } = true;

    /// <summary>The key file switch: on once a key file is chosen or made, or while the person is choosing one.</summary>
    internal bool WantsKeyfile
    {
        get => HasKeyfile || _wantsKeyfile;
        set
        {
            _wantsKeyfile = value;

            if (!value)
            {
                KeyfilePath = null;
                _createdKeyfile = null;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(AsksForKeyfile));
        }
    }

    private bool _wantsKeyfile;

    /// <summary>Whether the key file row offers Choose… and Create…: switched on with none chosen yet.</summary>
    internal bool AsksForKeyfile => _wantsKeyfile && !HasKeyfile;

    /// <summary>The hardware key switch: on asks for the YubiKey in slot 2 until another is chosen.</summary>
    internal bool WantsHardwareKey
    {
        get => UsesHardwareKey;
        set
        {
            HardwareKeySlot = value && OffersHardwareKey ? HardwareKeySlot ?? 2 : null;
            OnPropertyChanged();
        }
    }

    // Strength, as KeePass estimates the new master password while it is typed.

    /// <summary>How strong the new master password is, in one word, or nothing while it is empty.</summary>
    internal string NewStrength => NewStrengthLevel switch
    {
        null => string.Empty,
        PasswordStrengthLevel.Strong => Strings.StrengthStrong,
        PasswordStrengthLevel.Good => Strings.StrengthGood,
        _ => Strings.StrengthWeak,
    };

    /// <summary>How much of the meter is filled, from 0 to 1: full at 128 bits, as the generator's.</summary>
    internal double NewStrengthShare => Math.Min(1, (_newBits ?? 0) / 128d);

    internal bool NewIsWeak => NewStrengthLevel == PasswordStrengthLevel.Weak;

    internal bool NewIsGood => NewStrengthLevel == PasswordStrengthLevel.Good;

    internal bool NewIsStrong => NewStrengthLevel == PasswordStrengthLevel.Strong;

    private uint? _newBits;

    private PasswordStrengthLevel? NewStrengthLevel => _newBits is { } bits ? PasswordStrength.LevelOf(bits) : null;

    private void RateNew()
    {
        _newBits = _new.Length == 0 ? null : PasswordStrength.EstimateBits(_new.Value);
        OnPropertyChanged(nameof(NewStrength));
        OnPropertyChanged(nameof(NewStrengthShare));
        OnPropertyChanged(nameof(NewIsWeak));
        OnPropertyChanged(nameof(NewIsGood));
        OnPropertyChanged(nameof(NewIsStrong));
    }

    private static string HomeShort(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        return home.Length > 0 && path.StartsWith(home + System.IO.Path.DirectorySeparatorChar, PathIdentity.Comparison)
            ? "~" + path[home.Length..]
            : path;
    }
}
