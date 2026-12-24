using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Vaults;

/// <summary>The lock screen's one column and the vault screen of a computer that has opened no vault: what the column shows, and creating a vault.</summary>
internal sealed partial class UnlockViewModel
{
    /// <summary>The vault screen, on a computer that has opened no vault; null once any vault was opened here.</summary>
    internal FirstRunViewModel? FirstRun { get; private set; }

    /// <summary>Whether the vault screen draws the KeePass files it found rather than the form.</summary>
    internal bool ShowsFirstRunStep => FirstRun is { ShowsOwnStep: true };

    /// <summary>Whether the form is the vault screen's, with its own headings and links, rather than the lock screen's.</summary>
    internal bool IsFirstRunForm => FirstRun is not null;

    /// <summary>Whether the vault screen's foot offers Open a file…: anywhere but the form opening a file already, which has its own Change….</summary>
    internal bool OffersOpenAFile => FirstRun is not null && (ShowsFirstRunStep || IsCreating);

    /// <summary>The line under the locked vault's name: why it locked, where a file this computer hasn't opened is, or Locked.</summary>
    internal string Lede => HasLockNote ? LockNote
        : LedeIsPath ? DisplayTextSanitizer.Escaped(HomeFolder.Shorten(_selectedPath!))
        : Strings.Locked;

    /// <summary>Whether the lede is the path of a file this computer hasn't opened, every character of it shown.</summary>
    internal bool LedeIsPath => !HasLockNote && NewFileLocation is not null && _selectedPath is not null;

    /// <summary>Whether the lock screen draws its locked vault: the form opens a vault outside the vault screen.</summary>
    internal bool ShowsLockedVault => IsOpening && FirstRun is null;

    /// <summary>Whether the vault screen opens the chosen file, drawn as Open a KeePass file.</summary>
    internal bool ShowsOpenFile => IsOpening && FirstRun is not null;

    /// <summary>Whether the column has nothing to open: no vault is chosen outside the vault screen, as when the chosen one is missing.</summary>
    internal bool ShowsNoVault => ShowsWelcome && FirstRun is null;

    /// <summary>The vaults Open another vault… lists: the ones this computer opened, but the one on screen.</summary>
    internal IReadOnlyList<RecentVaultItem> OtherVaults =>
        [.. Recent.Where(row => _selectedPath is null || !string.Equals(row.Path, _selectedPath, PathIdentity.Comparison))];

    /// <summary>The label over the password on the unlock card, where Touch ID or Windows Hello may be offered first.</summary>
    internal string CardPasswordLabel => (OffersQuickUnlock, CardAwaitsClick) switch
    {
        (true, true) => Strings.OrClickHereThenTypeTheVaultPassword,
        (true, false) => Strings.OrTypeTheVaultPassword,
        (false, true) => Strings.ClickHereThenTypeTheVaultPassword,
        _ => Strings.TypeTheVaultPassword,
    };

    /// <summary>Whether the unlock card is up without the keyboard, so typing goes to another app until the person clicks it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardPasswordLabel), nameof(CardClickSpoken))]
    internal partial bool CardAwaitsClick { get; set; }

    /// <summary>What a screen reader is told once as the card's line comes to ask for a click.</summary>
    internal string? CardClickSpoken => CardAwaitsClick ? CardPasswordLabel : null;

    /// <summary>The label over the password in the window, asking for a click first while the window came up without the keyboard.</summary>
    internal string PasswordLabel => WindowAwaitsClick ? Strings.ClickHereThenTypeTheVaultPassword : Strings.MasterPassword;

    /// <summary>Whether the window came up on this form over the app in use, which has the keyboard until the person clicks the window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordLabel), nameof(WindowClickSpoken))]
    internal partial bool WindowAwaitsClick { get; set; }

    /// <summary>What a screen reader is told once as the window's line comes to ask for a click.</summary>
    internal string? WindowClickSpoken => WindowAwaitsClick ? PasswordLabel : null;

    /// <summary>Whether the unlock card can open the vault: it takes the password, Touch ID or Windows Hello, but has no word for a YubiKey's touch and no way to choose a key file.</summary>
    internal bool OpensOnCard => !UsesHardwareKey && (Resumable || !IsKeyfileMissing);

    /// <summary>Whether keypaste remembers opening the vault here, and so whether it needs a key file.</summary>
    internal bool IsRemembered => Remembered(_selectedPath) is not null;

    /// <summary>The Touch ID or Windows Hello button's words.</summary>
    internal string QuickUnlockButtonLabel => QuickUnlockName == MachineQuickUnlock.TouchIdName ? Strings.UseTouchId : Strings.UseWindowsHello;

    /// <summary>Whether the column shows Unlock under the field: where no Touch ID or Windows Hello leads, or a key file or YubiKey is chosen.</summary>
    internal bool ShowsUnlockButton => !IsAsleep && (!OffersQuickUnlock || HasKeyfile || UsesHardwareKey);

    /// <summary>Shows the vault screen's form opening the vault chosen or handed to the screen, leaving a create form it opened on.</summary>
    private void FollowSelection()
    {
        if (_selectedPath is not null && FirstRun is { } first)
        {
            if (IsCreating)
            {
                _ = CancelCreateAsync();
            }

            first.ShowForm();
        }

        OnPropertyChanged(nameof(OtherVaults));
        OnPropertyChanged(nameof(ShowsNoVault));
    }

    // Creating opened from a menu while the vault screen shows its found files shows the form, as choosing a vault does.
    partial void OnIsCreatingChanged(bool value)
    {
        OnPropertyChanged(nameof(CreatesOnReturn));

        if (value && FirstRun is { ShowsOwnStep: true } first)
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
                    OnPropertyChanged(nameof(OffersOpenAFile));
                }
            };
        }
    }

    // Creating: the name, where it is saved and the master password twice; the vault starts with the password alone.

    /// <summary>Whether creating offers Back: anywhere but the vault screen that found no KeePass file, where the create form is all there is.</summary>
    internal bool OffersBackFromCreate => FirstRun is not { FoundFiles: false };

    /// <summary>Where the create form opened, so a name or place changed since counts as typed.</summary>
    private string? _createOpenedAt;

    /// <summary>The vault handed over while the create form held something typed, opened on Discard.</summary>
    private string? _handedOverCreate;

    /// <summary>The one line asking to discard what the create form holds for a handed vault, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AsksDiscardForHanded), nameof(CreatesOnReturn))]
    internal partial string? HandedDiscardAsk { get; private set; }

    internal bool AsksDiscardForHanded => HandedDiscardAsk is not null;

    /// <summary>Whether Return creates the vault: on the create form, unless it is asking about a handed vault.</summary>
    internal bool CreatesOnReturn => IsCreating && !AsksDiscardForHanded;

    private bool CreateFormTyped =>
        _new.Length > 0 || _confirm.Length > 0 || !string.Equals(NewVaultPath, _createOpenedAt, PathIdentity.Comparison);

    /// <summary>Leaves the create form for a handed vault: at once when nothing is typed there, otherwise once the person discards it.</summary>
    /// <returns><see langword="true"/> when the form is gone and the vault can be offered.</returns>
    private bool LeftCreateFor(string path, string name)
    {
        if (!KdbxHeader.IsVaultFile(path))
        {
            Fail($"keypaste can't open {name}: it isn't there, or it isn't a readable KeePass vault.");
            return false;
        }

        if (CreateFormTyped)
        {
            _handedOverCreate = path;
            HandedDiscardAsk = $"Discard the vault you started and open {name}?";
            return false;
        }

        _ = CancelCreateAsync();
        return true;
    }

    /// <summary>Discards the create form, zeroing both passwords, and offers the vault that was handed over it.</summary>
    [RelayCommand]
    private void DiscardForHanded()
    {
        if (_handedOverCreate is { } path)
        {
            _ = CancelCreateAsync();
            TakeHanded(path);
        }
    }

    /// <summary>Keeps the create form as it is, leaving the handed vault unopened.</summary>
    [RelayCommand]
    private void KeepCreating() => CloseHandedDiscardAsk();

    private void CloseHandedDiscardAsk()
    {
        _handedOverCreate = null;
        HandedDiscardAsk = null;
    }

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
    internal string SelectedFolder => SelectedPath is { } path && System.IO.Path.GetDirectoryName(path) is { } folder ? Shown(HomeFolder.Shorten(folder)) : string.Empty;

    /// <summary>Where the new vault is saved, the home folder written as ~.</summary>
    internal string SavedIn => NewVaultPath is { } path ? Shown(HomeFolder.Shorten(path)) : string.Empty;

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

    /// <summary>Back from creating: on the vault screen to the files it found, otherwise out of creating.</summary>
    [RelayCommand]
    private async Task BackFromCreateAsync()
    {
        if (FirstRun is { } first)
        {
            await first.BackCommand.ExecuteAsync(null).ConfigureAwait(true);
            return;
        }

        await CancelCreateAsync().ConfigureAwait(true);
    }

    /// <summary>Back from the vault screen's Open a KeePass file.</summary>
    [RelayCommand]
    private void BackFromOpen() => FirstRun?.BackCommand.Execute(null);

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

    private uint? _newBits;

    private PasswordStrengthLevel? NewStrengthLevel => _newBits is { } bits ? PasswordStrength.LevelOf(bits) : null;

    private void RateNew()
    {
        _newBits = _new.Length == 0 ? null : PasswordStrength.EstimateBits(_new.Value);
        OnPropertyChanged(nameof(NewStrength));
        OnPropertyChanged(nameof(NewStrengthShare));
        OnPropertyChanged(nameof(NewIsWeak));
        OnPropertyChanged(nameof(NewIsGood));
    }
}
