using System.Collections.ObjectModel;
using Keypaste.Core;
using Keypaste.Core.Clients;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Vaults;

/// <summary>
/// The unlock screen: which vault, and the master password.
/// </summary>
/// <remarks>
/// <b>This object owns the <see cref="SecretBuffer"/>.</b> Not the control — Avalonia does not
/// dispose controls, so a buffer living on one would be leaked by design, and a buffer in the visual
/// tree is exactly what <see cref="Controls.MaskedInput"/> exists to avoid. This is
/// <see cref="IDisposable"/> and the shell disposes it on every route out.
/// </remarks>
internal sealed partial class UnlockViewModel : ObservableObject, IDisposable, IUnlockForm
{
    private readonly AppVaultSession _session;
    private readonly string? _home;
    private readonly Action _unlocked;
    private readonly IVaultFilePicker _picker;
    private readonly Action<Action> _post;
    private readonly Func<IReadOnlyList<string>>? _keePassXcConfigs;
    private readonly Func<SecretBuffer, Task<PasteOutcome>>? _paste;
    private readonly Func<ClientConnector?>? _tools;
    private (string From, string To)? _toolsToMove;

    private SecretBuffer _master = new();
    private SecretBuffer _new = new();
    private SecretBuffer _confirm = new();
    private IReadOnlyList<RecentVault> _remembered = [];
    private string? _selectedPath;
    private string _message = string.Empty;
    private string? _heldMessage;
    private bool _disposed;
    private bool _relisting;

    internal CaptureWarning CaptureWarning { get; init; } = new();

    internal UnlockViewModel(
        AppVaultSession session,
        string? home,
        IVaultFilePicker picker,
        Action unlocked,
        Action<Action>? post = null,
        string? message = null,
        VaultLockReason? lockedBy = null,
        Func<IReadOnlyList<string>>? keePassXcConfigs = null,
        Func<SecretBuffer, Task<PasteOutcome>>? paste = null,
        Func<ClientConnector?>? tools = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(picker);
        ArgumentNullException.ThrowIfNull(unlocked);

        _session = session;
        _home = home;
        _picker = picker;
        _unlocked = unlocked;
        _post = post ?? (action => action());
        _keePassXcConfigs = keePassXcConfigs;
        _paste = paste;
        _tools = tools;

        ResumeCommand = new AsyncRelayCommand(ResumeAsync, () => !Busy && OffersQuickUnlock);
        BrowseCommand = new AsyncRelayCommand(BrowseAsync, () => CanMoveOn && (!IsCreating || OffersOpenAFile));
        LocateMissingCommand = new AsyncRelayCommand(LocateMissingAsync);
        ForgetMissingCommand = new RelayCommand(ForgetMissing);
        StartCreateCommand = new AsyncRelayCommand(StartCreateAsync, () => CanMoveOn && !IsCreating);
        CancelCreateCommand = new AsyncRelayCommand(CancelCreateAsync, () => !Busy);
        StartRestoreCommand = new RelayCommand(StartRestore, () => CanMoveOn && OffersRestore);
        CloseRestoreCommand = new RelayCommand(CloseRestore, () => Restore is { Busy: false });
        ChooseKeyfileCommand = new AsyncRelayCommand(ChooseKeyfileAsync, () => !Busy);
        ClearKeyfileCommand = new RelayCommand(() => KeyfilePath = null, () => !Busy && KeyfilePath is not null);
        UseHardwareKeyCommand = new RelayCommand(() => HardwareKeySlot = 2, () => !Busy && OffersHardwareKey && HardwareKeySlot is null);
        SwitchSlotCommand = new RelayCommand(() => HardwareKeySlot = HardwareKeySlot == 1 ? 2 : 1, () => !Busy && HardwareKeySlot is not null);
        ClearHardwareKeyCommand = new RelayCommand(() => HardwareKeySlot = null, () => !Busy && HardwareKeySlot is not null);
        CancelTouchCommand = new RelayCommand(_session.CancelHardwareKeyWait, () => IsWaitingForTouch);

        _session.WaitingForTouch += OnWaitingForTouch;
        _session.HolderLeft += OnHolderLeft;
        Reload();
        StartFirstRun();
        LockNote = lockedBy is { } reason ? DescribeLock(reason, session.Clock.GetLocalNow(), session.IdleTimeout) : string.Empty;

        if (message is not null)
        {
            Message = message;
        }
    }

    /// <summary>Why the vault on this screen was locked, when this screen follows a lock; otherwise empty.</summary>
    internal string LockNote { get; }

    internal bool HasLockNote => LockNote.Length > 0;

    /// <summary>The form's heading: the selected vault's name, its file muted under it.</summary>
    internal string Heading => _selectedPath is null
        ? string.Empty
        : Shown(System.IO.Path.GetFileNameWithoutExtension(_selectedPath));

    /// <summary>What the person knows the quick unlock as, such as "Windows Hello", or empty where the app offers none.</summary>
    internal string QuickUnlockName => _session.QuickUnlock?.Name ?? string.Empty;

    /// <summary>The quick unlock button's label, one of the screen's literal labels.</summary>
    internal string QuickUnlockLabel => QuickUnlockName != MachineQuickUnlock.TouchIdName
        ? Strings.UnlockWithWindowsHello
        : _session.QuickUnlock!.AsksPasswordNow() ? Strings.UnlockWithYourMacPassword : Strings.UnlockWithTouchId;

    /// <summary>What the screen says while Windows Hello or Touch ID asks to keep this unlock for a quick one: a password that was typed was right, and this is for the next unlock after a lock.</summary>
    internal string KeepingNote =>
        $"{(_passwordWasRight ? "Password correct. " : string.Empty)}Confirm to use {(_session.QuickUnlock?.AsksPasswordNow() == true ? "your Mac password" : QuickUnlockName)} next time.";

    private bool _passwordWasRight;

    /// <summary>Whether the selected vault has a quick unlock copy, so the screen offers to unlock it without its password.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersQuickUnlock), nameof(LeadsWithQuickUnlock))]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    internal partial bool Resumable { get; private set; }

    /// <summary>Whether the screen offers its quick unlock, beside the master password, which always stays.</summary>
    internal bool OffersQuickUnlock => Resumable && IsOpening && !IsRestoreOnly && _selectedPath is not null && !IsAsleep;

    /// <summary>Whether Unlock is the form's filled action, which it is unless a YubiKey waits for a touch.</summary>
    internal bool UnlockIsPrimary => !IsWaitingForTouch;

    /// <summary>Whether the person began the master password, or a quick unlock failed, so the screen no longer leads with the quick unlock.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LeadsWithQuickUnlock))]
    internal partial bool UsesPassword { get; private set; }

    /// <summary>Whether the quick unlock is the way in the screen leads with: offered, and the password not begun.</summary>
    internal bool LeadsWithQuickUnlock => OffersQuickUnlock && !UsesPassword;

    /// <summary>Whether Return asks Windows Hello or Touch ID: offered, with nothing typed and no key file or YubiKey chosen, so there is nothing else to try.</summary>
    internal bool ReturnAsksQuickUnlock => OffersQuickUnlock && _master.Length == 0 && KeyfilePath is null && HardwareKeySlot is null;

    /// <summary>Whether Return presses Unlock: the form is open and Return does not ask the quick unlock.</summary>
    internal bool UnlocksOnReturn => IsOpening && !ReturnAsksQuickUnlock;

    // What decides what the column shows, and what it shows, so each is raised whenever one of these changes.
    private static readonly HashSet<string> _columnInputs =
    [
        nameof(MaskedLength), nameof(KeyfilePath), nameof(HardwareKeySlot), nameof(OffersQuickUnlock), nameof(IsOpening), nameof(IsCreating),
        nameof(IsAsleep), nameof(Busy), nameof(Restore), nameof(UpgradeAsk), nameof(SelectedPath),
    ];

    private static readonly string[] _columnShows =
    [
        nameof(ShowsUnlockButton), nameof(ShowsLockedVault), nameof(ShowsOpenFile), nameof(ShowsNoVault),
        nameof(ShowsFirstRunStep), nameof(SelectedFolder), nameof(OffersBackFromCreate), nameof(OffersOpenAFile), nameof(CardPasswordLabel),
    ];

    // What decides where Return goes, so both answers are raised whenever one of these changes.
    private static readonly HashSet<string> _returnInputs =
        [nameof(MaskedLength), nameof(KeyfilePath), nameof(HardwareKeySlot), nameof(OffersQuickUnlock), nameof(IsOpening)];

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPropertyChanged(e);

        if (e.PropertyName is { } name && _returnInputs.Contains(name))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ReturnAsksQuickUnlock)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(UnlocksOnReturn)));
        }

        if (e.PropertyName is nameof(CanTypePassword))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(TakesPassword)));
        }

        if (e.PropertyName is { } input && _columnInputs.Contains(input))
        {
            foreach (var shown in _columnShows)
            {
                base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(shown));
            }
        }
    }

    /// <summary>Opens the selected vault without its password, once the person answers Windows Hello or Touch ID.</summary>
    internal AsyncRelayCommand ResumeCommand { get; }

    /// <summary>Whether Windows Hello or Touch ID is asking, once the password was right and before the vault opens, to keep this unlock for a quick one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepingNote))]
    internal partial bool IsKeepingQuickUnlock { get; private set; }

    /// <summary>The databases KeePassXC last opened, offered while no vault is selected.</summary>
    internal IReadOnlyList<KeePassXcDatabaseItem> KeePassXc { get; private set; } = [];

    /// <summary>Whether the welcome lists KeePassXC's databases.</summary>
    internal bool OffersKeePassXc => _selectedPath is null && KeePassXc.Count > 0;

    /// <summary>Choosing a database KeePassXC opened goes to the ordinary unlock with its path.</summary>
    internal KeePassXcDatabaseItem? SelectedKeePassXc
    {
        get => null;
        set
        {
            if (value is not null)
            {
                Offer(value.Path);
                OnPropertyChanged(nameof(SelectedKeePassXc));
            }
        }
    }

    /// <summary>The vaults this machine has opened, most recent first.</summary>
    internal IReadOnlyList<RecentVaultItem> Recent => _recent;

    // One collection changed in place, so the sidebar keeps its rows and its highlight as rows come and go.
    private readonly System.Collections.ObjectModel.ObservableCollection<RecentVaultItem> _recent = [];

    /// <summary>Whether the screen lists vaults this computer opened, as locked sidebar rows.</summary>
    internal bool HasRecent => Recent.Count > 0;

    /// <summary>Opens the picker for an existing vault, from Browse or <c>Ctrl/Cmd+O</c>.</summary>
    /// <remarks>Off wherever no control opens a file, so the chord cannot reach past the lock screen's create form or a restore form; the vault screen's create form offers Open a file…, and the chord with it.</remarks>
    internal AsyncRelayCommand BrowseCommand { get; }

    /// <summary>Opens the save picker and, if a path comes back, shows the create fields.</summary>
    internal AsyncRelayCommand StartCreateCommand { get; }

    /// <summary>Abandons the create form and forgets both passwords.</summary>
    internal AsyncRelayCommand CancelCreateCommand { get; }

    /// <summary>Opens the restore panel for the selected vault's backups.</summary>
    internal RelayCommand StartRestoreCommand { get; }

    /// <summary>Leaves the restore panel, forgetting whatever was typed into it.</summary>
    internal RelayCommand CloseRestoreCommand { get; }

    /// <summary>The restore panel, while it is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRestoring), nameof(IsOpening), nameof(OffersQuickUnlock), nameof(OffersRestore), nameof(HasLooseError), nameof(ShowsWelcome))]
    [NotifyPropertyChangedFor(nameof(LeadsWithQuickUnlock), nameof(OffersRestoreLink), nameof(CanOpenAnother), nameof(UnlockRuns))]
    [NotifyCanExecuteChangedFor(nameof(CloseRestoreCommand), nameof(BrowseCommand), nameof(StartCreateCommand), nameof(StartRestoreCommand), nameof(ResumeCommand))]
    internal partial RestoreBackupViewModel? Restore { get; private set; }

    internal bool IsRestoring => Restore is not null;

    // A backup being checked or put back, or an upgrade, reads the password and writes the file, so nothing here may end it.
    private bool StepRuns => Restore is { Busy: true } || (Busy && IsAskingUpgrade);

    /// <summary>Whether another vault can be chosen: any time but while a restore or an upgrade runs.</summary>
    internal bool CanOpenAnother => !StepRuns;

    /// <summary>Whether an unlock runs, when the foot's links are off but keep their look, rather than an upgrade, when they are drawn off.</summary>
    internal bool UnlockRuns => Busy && !StepRuns;

    // Whether the person can turn to another vault from here, which leaves a restore or an upgrade's question as their Cancel and Not now do.
    private bool CanMoveOn => !Busy && !StepRuns;

    /// <summary>Leaves a restore or an upgrade's question about the vault on screen and wipes its password, unless either runs.</summary>
    /// <returns>Whether nothing holds the screen now.</returns>
    private bool LeaveStep()
    {
        if (StepRuns)
        {
            return false;
        }

        if (IsRestoring)
        {
            CloseRestore();
        }

        if (IsAskingUpgrade)
        {
            NotNow();
        }

        return true;
    }

    private void OnRestoreChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RestoreBackupViewModel.Busy))
        {
            OnPropertyChanged(nameof(CanOpenAnother));
            OnPropertyChanged(nameof(UnlockRuns));
            CloseRestoreCommand.NotifyCanExecuteChanged();
            BrowseCommand.NotifyCanExecuteChanged();
            StartCreateCommand.NotifyCanExecuteChanged();
            StartRestoreCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Help › Uninstall keypaste… over the unlock screen, made when asked; none offers no removal.</summary>
    internal Func<ComputerRemovalViewModel?> ComputerRemoval { get; init; } = () => null;

    /// <summary>The removal drawn over the unlock screen, from its first look until it is put away.</summary>
    [ObservableProperty]
    internal partial ComputerRemovalViewModel? Removal { get; private set; }

    /// <summary>Whether a removal can be asked for here: no unlock or create is under way and none is already open.</summary>
    internal bool CanAskRemoval => !Busy && Removal is not { IsOpen: true };

    /// <summary>Opens Uninstall keypaste… over the unlock screen and starts its look.</summary>
    internal void AskRemoval()
    {
        if (!CanAskRemoval || ComputerRemoval() is not { } removal)
        {
            return;
        }

        Removal?.Dispose();
        Removal = removal;
        removal.AskCommand.Press();
    }

    /// <summary>Lets go of a removal that has begun, for the screen shown next; null when none has.</summary>
    internal ComputerRemovalViewModel? HandOverRemoval()
    {
        if (Removal is not { HasBegun: true } removal)
        {
            return null;
        }

        Removal = null;
        return removal;
    }

    /// <summary>Shows the removal the screen before this one handed over.</summary>
    internal void TakeRemoval(ComputerRemovalViewModel? removal) => Removal = removal;

    /// <summary>Says over the unlock screen that the app could not be removed.</summary>
    internal void ShowAppStayed()
    {
        Removal?.Dispose();
        Removal = ComputerRemoval();
        Removal?.ShowAppStayed();
    }

    /// <summary>Whether the selected vault has backups that keypaste's saves left beside it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersRestore), nameof(OffersRestoreLink))]
    [NotifyCanExecuteChangedFor(nameof(StartRestoreCommand))]
    internal partial bool HasBackups { get; private set; }

    /// <summary>Whether a backup can be restored from here, as File › Restore a backup… does.</summary>
    internal bool OffersRestore => HasBackups && !IsCreating && Restore is null;

    /// <summary>Whether "Restore a backup…" shows under the form: for a vault that couldn't be read, or one only a backup can bring back; not
    /// for a wrong password, which a backup made under the same password wouldn't open either.</summary>
    internal bool OffersRestoreLink => OffersRestore && IsOpening && (IsRestoreOnly || (IsError && !_keyRefused));

    // Whether what the screen says is that the key given was wrong, as against a file that couldn't be read.
    private bool _keyRefused;

    /// <summary>
    /// Whether the selection is a path with no readable vault at it, chosen only because it has
    /// backups. There is nothing to unlock, so the password field and the button stay off.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersQuickUnlock), nameof(CanTypePassword), nameof(LeadsWithQuickUnlock), nameof(OffersRestoreLink))]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand), nameof(UnlockCommand))]
    internal partial bool IsRestoreOnly { get; private set; }

    internal bool CanTypePassword => _selectedPath is not null && !IsRestoreOnly && !IsAsleep;

    /// <summary>Whether the form's password field takes typing now: not while an unlock runs or a key waits for its touch, as the drawings show it at rest.</summary>
    internal bool TakesPassword => CanTypePassword && !Busy;

    /// <summary>
    /// What the shell says once on opening: what a restore did, that the vault's keyfile is one
    /// edit from lost (T-28), that the file is older than a copy this computer saw, and what the unlock's upgrade did. It waits until it is closed.
    /// </summary>
    internal string? Notice { get; private set; }

    /// <summary>What the shell mentions on opening and lets go by itself: that agents and the CLI now use this vault, which Settings keeps showing.</summary>
    internal string? News { get; private set; }

    /// <summary>What the shell says when the vault's file is older than a copy this computer opened or saved.</summary>
    internal const string OlderCopyNotice = Vault.OlderCopyText +
        " If you didn't expect it, look for the newer copy in your sync or backup program's history, or lock keypaste " +
        "and choose Restore a backup on the unlock screen to see the copies keypaste kept before its saves.";

    private string? OlderCopy() => _session.Unlocked is { IsOlderCopy: true } ? OlderCopyNotice : null;

    /// <summary>What the shell says after an unlock: that the file is older than a copy this computer saw, and what the unlock's upgrade did.</summary>
    private string? Unlocked()
    {
        var upgrade = _session.TakeUpgrade();
        UpgradeBackup = upgrade.Vault?.Backup?.Path;
        return string.Join(' ', new[] { OlderCopy(), Resources.UseText.Upgraded(upgrade) }.OfType<string>()) is { Length: > 0 } notice ? notice : null;
    }

    /// <summary>The copy of the vault kept before the unlock's upgrade, which the shell's notice offers to show; null when none was kept.</summary>
    internal string? UpgradeBackup { get; private set; }

    /// <summary>What the form asks before a vault's one-time upgrade, while it asks; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAskingUpgrade), nameof(IsOpening), nameof(ShowsWelcome), nameof(UpgradeCopyFolder))]
    [NotifyPropertyChangedFor(nameof(CanOpenAnother), nameof(UnlockRuns), nameof(OffersRestoreLink))]
    internal partial string? UpgradeAsk { get; private set; }

    /// <summary>Whether the form asks before a vault's one-time upgrade, in the password's place.</summary>
    internal bool IsAskingUpgrade => UpgradeAsk is not null;

    /// <summary>Where the upgrade keeps its copy of the file, the home folder written as ~, while it asks.</summary>
    internal string UpgradeCopyFolder => UpgradeAsk is not null && _selectedPath is { } path ? Shown(HomeFolder.Shorten(VaultBackups.DirectoryFor(path))) : string.Empty;

    // How many locks the session had had when the form asked.
    private long _upgradeAskedAfter;

    // The vault the person said Upgrade now for, which the next unlock upgrades without asking again.
    private string? _upgradeAllowed;

    // How the unlock that asked runs again once the person says Upgrade now, and the password a restore's unlock keeps for it.
    private Func<Task>? _upgradeAgain;
    private SecretBuffer? _upgradeSecret;

    /// <summary>Upgrade now: unlocks the vault again the way that asked, upgrading it.</summary>
    [RelayCommand]
    internal async Task UpgradeNowAsync()
    {
        // The password is still held for the ask, and a lock since then takes it back as it does an open vault.
        if (_session.LocksSoFar != _upgradeAskedAfter)
        {
            NotNow();
            return;
        }

        var again = _upgradeAgain;
        _upgradeAgain = null;
        _upgradeAllowed = _selectedPath;
        UpgradeFailed = false;

        // The ask stays while the upgrade runs, and again if the upgraded file couldn't be saved, so the person can try again or say Not now.
        if (again is not null)
        {
            Busy = true;

            try
            {
                await again().ConfigureAwait(true);
            }
            finally
            {
                Busy = false;
            }
        }

        if (!UpgradeFailed)
        {
            UpgradeAsk = null;
            ForgetUpgradeSecret();
        }
    }

    /// <summary>Whether the upgrade the person said Upgrade now for failed, so the ask offers Try again.</summary>
    [ObservableProperty]
    internal partial bool UpgradeFailed { get; private set; }

    /// <summary>What the ask says once <see cref="UpgradeFailed"/>.</summary>
    [ObservableProperty]
    internal partial string UpgradeProblem { get; private set; } = Strings.CouldntSaveTheUpgradeCheckTheFileCanBeWritten;

    /// <summary>Not now: the vault stays locked and unchanged.</summary>
    [RelayCommand]
    internal void NotNow()
    {
        UpgradeAsk = null;
        UpgradeFailed = false;
        _upgradeAgain = null;
        _upgradeAllowed = null;
        ForgetUpgradeSecret();
        ResetPassword();
    }

    /// <summary>Asks before the vault's first upgrade, and keeps how to unlock it again once the person says Upgrade now.</summary>
    private void AskUpgrade(string path, Func<Task> again)
    {
        _upgradeAgain = again;
        _upgradeAskedAfter = _session.LocksSoFar;
        UpgradeAsk = Core.Upgrades.UpgradeNotice.Ask(path);
    }

    private void ForgetUpgradeSecret()
    {
        _upgradeSecret?.Dispose();
        _upgradeSecret = null;
    }

    /// <summary>What the shell says when the first create or unlock chose this vault for agents and the CLI.</summary>
    internal const string ChosenNotice =
        "Agents and the keypaste CLI now use this vault when no --vault is given. Settings changes it.";

    /// <summary>Asks for a keyfile, for opening, creating or restoring alike.</summary>
    internal AsyncRelayCommand ChooseKeyfileCommand { get; }

    /// <summary>Stops using a keyfile.</summary>
    internal RelayCommand ClearKeyfileCommand { get; }

    /// <summary>
    /// The keyfile the vault needs as well as, or instead of, a password, or <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Selecting a remembered vault fills this with the keyfile it last opened with, and a successful
    /// open or create remembers it again. The file's location is recorded, never its contents (T-27).
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyfileName), nameof(HasKeyfile), nameof(KeyfileFolder), nameof(IsKeyfileMissing), nameof(KeyfileHelp))]
    [NotifyCanExecuteChangedFor(nameof(UnlockCommand), nameof(ClearKeyfileCommand))]
    internal partial string? KeyfilePath { get; private set; }

    /// <summary>The keyfile's name. The full path is a tooltip, as a vault's is.</summary>
    internal string KeyfileName =>
        KeyfilePath is null ? string.Empty : System.IO.Path.GetFileName(KeyfilePath);

    internal bool HasKeyfile => KeyfilePath is not null;

    /// <summary>The key file's folder, the home folder written as ~, muted after its name.</summary>
    internal string KeyfileFolder => KeyfilePath is { } path && System.IO.Path.GetDirectoryName(path) is { } folder ? Shown(HomeFolder.Shorten(folder)) : string.Empty;

    /// <summary>Whether the key file used last is gone from where it was, so the screen says so before any unlock is tried.</summary>
    internal bool IsKeyfileMissing => KeyfilePath is { } path && !System.IO.File.Exists(path);

    /// <summary>The line under the key file's row while it is missing; otherwise empty.</summary>
    internal string KeyfileHelp => IsKeyfileMissing ? $"Not found in {KeyfileFolder}." : string.Empty;

    /// <summary>Whether this build reaches hardware keys, so the screen offers one.</summary>
    internal bool OffersHardwareKey => _session.HardwareKeys is not null;

    /// <summary>Asks for the YubiKey as well, in slot 2 until another is chosen.</summary>
    internal RelayCommand UseHardwareKeyCommand { get; }

    /// <summary>Moves between the YubiKey's two slots.</summary>
    internal RelayCommand SwitchSlotCommand { get; }

    /// <summary>Stops asking for the YubiKey.</summary>
    internal RelayCommand ClearHardwareKeyCommand { get; }

    /// <summary>Stops waiting for a touch, so the unlock fails and opens nothing.</summary>
    internal RelayCommand CancelTouchCommand { get; }

    /// <summary>
    /// The YubiKey slot the vault needs as well, or <see langword="null"/>. Selecting a remembered
    /// vault fills it with the slot that vault last opened with, and a successful open remembers it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesHardwareKey), nameof(HardwareKeyLabel), nameof(HardwareKeySlotText), nameof(OtherSlotLabel))]
    [NotifyCanExecuteChangedFor(nameof(UnlockCommand), nameof(UseHardwareKeyCommand), nameof(SwitchSlotCommand), nameof(ClearHardwareKeyCommand))]
    internal partial int? HardwareKeySlot { get; private set; }

    internal bool UsesHardwareKey => HardwareKeySlot is not null;

    internal string HardwareKeyLabel => HardwareKeySlot is { } slot ? Invariant($"YubiKey · slot {slot}") : string.Empty;

    /// <summary>The slot the hardware key answers in, muted after its name.</summary>
    internal string HardwareKeySlotText => HardwareKeySlot is { } slot ? Invariant($"slot {slot}") : string.Empty;

    internal string OtherSlotLabel => HardwareKeySlot == 1 ? "Use slot 2" : "Use slot 1";

    /// <summary>Whether the YubiKey is waiting to be touched.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnlockIsPrimary), nameof(IsUnlocking))]
    [NotifyCanExecuteChangedFor(nameof(CancelTouchCommand))]
    internal partial bool IsWaitingForTouch { get; private set; }

    /// <summary>Whether the create fields are showing instead of the unlock ones.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpening), nameof(OffersQuickUnlock), nameof(OffersRestore), nameof(ShowsWelcome))]
    [NotifyPropertyChangedFor(nameof(HasLooseError), nameof(LeadsWithQuickUnlock), nameof(OffersRestoreLink))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand), nameof(BrowseCommand), nameof(StartCreateCommand), nameof(StartRestoreCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    internal partial bool IsCreating { get; private set; }

    /// <summary>The other half of <see cref="IsCreating"/>, for the open controls' visibility.</summary>
    internal bool IsOpening => !IsCreating && Restore is null && UpgradeAsk is null;

    /// <summary>Whether the screen welcomes rather than asks for a vault: nothing is chosen to open.</summary>
    internal bool ShowsWelcome => IsOpening && _selectedPath is null;

    /// <summary>The file name the new vault will have, under the heading.</summary>
    internal string NewVaultName =>
        NewVaultPath is null ? string.Empty : System.IO.Path.GetFileName(NewVaultPath);

    /// <summary>How many characters are in the new-password field.</summary>
    internal int NewMaskedLength => _new.Length;

    /// <summary>How many characters are in the confirmation field.</summary>
    internal int ConfirmMaskedLength => _confirm.Length;

    /// <summary>The vault about to be opened.</summary>
    public string? SelectedPath
    {
        get => _selectedPath;
        set
        {
            // A restore or an upgrade's question is about the vault it began on, and its password is never tried on another.
            if (!string.Equals(_selectedPath, value, StringComparison.Ordinal) && !LeaveStep())
            {
                OnPropertyChanged(nameof(SelectedRecent));
                return;
            }

            if (SetProperty(ref _selectedPath, value))
            {
                ListChosenElsewhere();
                OnPropertyChanged(nameof(Heading));
                OnPropertyChanged(nameof(SelectedRecent));
                OnPropertyChanged(nameof(OffersQuickUnlock));
                OnPropertyChanged(nameof(OffersKeePassXc));
                OnPropertyChanged(nameof(CanTypePassword));
                OnPropertyChanged(nameof(SelectedName));
                OnPropertyChanged(nameof(SelectedLocation));
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(ShowsWelcome));
                OnPropertyChanged(nameof(LeadsWithQuickUnlock));
                OnPropertyChanged(nameof(HasLooseError));
                OnPropertyChanged(nameof(SelectedHue));
                ListWaiting();
                FollowSelection();
                ResumeCommand.NotifyCanExecuteChanged();
                UnlockCommand.NotifyCanExecuteChanged();
                Message = string.Empty;
                NewFileLocation = null;
                Owner = string.Empty;
                UsesPassword = false;
                KeyfilePath = RememberedKeyfile(value);
                HardwareKeySlot = OffersHardwareKey ? Remembered(value)?.HardwareKeySlot : null;
                Look();
            }
        }
    }

    /// <summary>The selected vault's file name, under the heading.</summary>
    internal string SelectedName =>
        _selectedPath is null ? string.Empty : Shown(System.IO.Path.GetFileName(_selectedPath));

    /// <summary>What picks the selected vault's tile's hue, as its sidebar row's.</summary>
    internal Guid SelectedHue => _selectedPath is null ? Guid.Empty : VaultHue.Of(System.IO.Path.GetFileNameWithoutExtension(_selectedPath));

    /// <summary>The selected vault's full path, every character of it visible, for the heading's tooltip.</summary>
    internal string? SelectedLocation => _selectedPath is null ? null : DisplayTextSanitizer.Escaped(_selectedPath);

    internal bool HasSelection => _selectedPath is not null;

    /// <summary>Where a file handed here is when keypaste has not opened it, every character of it visible, until another is selected: typing does not clear it, because it is what tells a look-alike from the person's vault.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewFileNotice), nameof(Lede), nameof(LedeIsPath))]
    internal partial string? NewFileLocation { get; private set; }

    /// <summary>What a screen reader hears of it.</summary>
    internal string? NewFileNotice => NewFileLocation is { } location ? $"keypaste hasn't opened this file before: {location}" : null;

    /// <summary>The listed vault whose file is gone, while the screen says so and offers to locate or remove it; otherwise null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissing))]
    internal partial string? MissingPath { get; private set; }

    internal bool HasMissing => MissingPath is not null;

    /// <summary>Asks where the missing vault is now, and lists that file in its place everywhere it was listed.</summary>
    internal AsyncRelayCommand LocateMissingCommand { get; }

    /// <summary>Forgets the missing vault everywhere it was listed.</summary>
    internal RelayCommand ForgetMissingCommand { get; }

    /// <summary>The row the recent list has selected, which drives <see cref="SelectedPath"/>.</summary>
    internal RecentVaultItem? SelectedRecent
    {
        get => Recent.FirstOrDefault(item =>
            string.Equals(item.Path, _selectedPath, PathIdentity.Comparison));

        set
        {
            // While the list itself changes, the sidebar's reports of its selection are its own, not the person's choice.
            if (_relisting)
            {
                return;
            }

            if (value is { Exists: true })
            {
                SelectedPath = value.Path;
            }
            else if (value is not null && !OfferForRestore(value.Path, "That file isn't there any more"))
            {
                // Nothing stays selected, so the screen shows what to do about the missing file rather than another vault's form.
                SelectedPath = null;
                Fail("That file isn't there any more. Locate it where it is now, or remove it from the list.");
                MissingPath = value.Path;
            }
        }
    }

    /// <summary>The requests waiting for the selected vault's unlock, oldest first, as Waiting to unlock lists them (GL-130).</summary>
    internal ObservableCollection<WaitingRow> Waiting { get; } = [];

    /// <summary>Whether any request waits for the selected vault's unlock.</summary>
    internal bool HasWaiting => Waiting.Count > 0;

    /// <summary>
    /// Every request waiting, for this vault or another, as the unlock card lists them: a request for another vault keeps the card on the
    /// vault whose password is half typed, and shows its row there with its vault named.
    /// </summary>
    internal ObservableCollection<WaitingRow> WaitingAnywhere { get; } = [];

    /// <summary>Whether any request waits, for any vault.</summary>
    internal bool HasWaitingAnywhere => WaitingAnywhere.Count > 0;

    /// <summary>Whether the form's vault is open, as it is once its waiting rows leave because it unlocked rather than because they expired.</summary>
    internal bool IsVaultUnlocked => _session.IsUnlocked;

    private IReadOnlyList<UnlockWait> _waitingEverywhere = [];
    private DateTimeOffset _waitingAt;

    /// <summary>Lists the requests among <paramref name="waiting"/> that wait for the selected vault, each with its time left at <paramref name="now"/>.</summary>
    /// <param name="waiting">Every request waiting, for any vault.</param>
    /// <param name="now">What time it is.</param>
    public void ShowWaiting(IReadOnlyList<UnlockWait> waiting, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(waiting);

        _waitingEverywhere = waiting;
        _waitingAt = now;
        ListWaiting();
    }

    private void ListWaiting()
    {
        var mine = _selectedPath is { } selected ? _waitingEverywhere.Where(request => PathIdentity.SameFile(request.Vault, selected)).ToList() : [];

        foreach (var gone in Waiting.Where(row => !mine.Any(request => request.Token == row.Token)).ToList())
        {
            Waiting.Remove(gone);
        }

        foreach (var request in mine.Where(request => !Waiting.Any(row => row.Token == request.Token)))
        {
            Waiting.Add(new WaitingRow(request));
        }

        foreach (var row in Waiting)
        {
            row.Tick(_waitingAt);
        }

        // Asked again, the same thing is one sentence on the card.
        var sentences = _waitingEverywhere.DistinctBy(request => (request.Kind, request.Requester, request.Asked, request.Vault)).ToList();

        foreach (var gone in WaitingAnywhere.Where(row => !sentences.Any(request => request.Token == row.Token)).ToList())
        {
            WaitingAnywhere.Remove(gone);
        }

        foreach (var request in sentences.Where(request => !WaitingAnywhere.Any(row => row.Token == request.Token)))
        {
            WaitingAnywhere.Add(new WaitingRow(request));
        }

        foreach (var row in WaitingAnywhere)
        {
            row.Elsewhere = _selectedPath is { } shown && PathIdentity.SameFile(row.Vault, shown) ? string.Empty : Shown(System.IO.Path.GetFileNameWithoutExtension(row.Vault));
            row.Tick(_waitingAt);
        }

        OnPropertyChanged(nameof(HasWaiting));
        OnPropertyChanged(nameof(HasWaitingAnywhere));
    }

    /// <summary>
    /// Whether the password field, Windows Hello and Touch ID sleep, as they do once an agent's or a terminal's request brought this screen
    /// forward: nothing can be typed or asked, and nothing takes the keyboard, until the person presses Unlock (THREATS.md T-7).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTypePassword), nameof(OffersQuickUnlock), nameof(LeadsWithQuickUnlock), nameof(ReturnAsksQuickUnlock), nameof(UnlocksOnReturn))]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand), nameof(UnlockCommand))]
    internal partial bool IsAsleep { get; private set; }

    /// <summary>Whether this form was disposed, as a vault's form in the list's room is once the vault opens or the person leaves it.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>Raised once the person's press of Unlock wakes the screen, so the window comes in front and asks the quick unlock at once.</summary>
    public event EventHandler? Woken;

    /// <summary>The asleep screen's Unlock: the person's press, which wakes the field and the quick unlock.</summary>
    internal RelayCommand WakeCommand => _wakeCommand ??= new RelayCommand(() =>
    {
        Wake();
        Woken?.Invoke(this, EventArgs.Empty);
    });

    private RelayCommand? _wakeCommand;

    /// <summary>Puts the field and the quick unlock to sleep, unless the person has begun typing or something is under way here.</summary>
    public void Sleep()
    {
        if (IsFree && _master.Length == 0 && KeyfilePath is null && HardwareKeySlot is null)
        {
            IsAsleep = true;
        }
    }

    /// <summary>Wakes the field and the quick unlock: the person's press, or a browser's row, which their own click made (THREATS.md T-69).</summary>
    internal void Wake() => IsAsleep = false;

    /// <summary>Says that a <c>keypaste:</c> link waits for the unlock, which acts on it once a vault opens.</summary>
    internal void SayLinkWaits(HandedLinkKind kind) =>
        Message = kind == HandedLinkKind.Share ? Resources.Strings.UnlockToOpenTheShareLink : Resources.Strings.UnlockToFinishSigningIn;

    /// <summary>How many characters have been typed. The control renders this many dots.</summary>
    internal int MaskedLength => _master.Length;

    /// <summary>What the master password's eye shows: what was typed, read only while shown.</summary>
    internal TypedReveal MasterRevealed => _masterRevealed ??= new(this, nameof(MaskedLength), () => _master);

    /// <summary>What the new master password's eye shows.</summary>
    internal TypedReveal NewRevealed => _newRevealed ??= new(this, nameof(NewMaskedLength), () => _new);

    /// <summary>What the confirmation's eye shows.</summary>
    internal TypedReveal ConfirmRevealed => _confirmRevealed ??= new(this, nameof(ConfirmMaskedLength), () => _confirm);

    private TypedReveal? _masterRevealed;
    private TypedReveal? _newRevealed;
    private TypedReveal? _confirmRevealed;

    /// <summary>One calm sentence, or nothing: a note, or with <see cref="IsError"/> what was refused.</summary>
    internal string Message
    {
        get => _message;
        set => Say(value, failed: false);
    }

    internal bool HasMessage => _message.Length > 0;

    /// <summary>Whether <see cref="Message"/> says something was refused or failed, which the screen draws in red.</summary>
    internal bool IsError => Failed && HasMessage;

    /// <summary>Whether the second password didn't match the first, which marks Type it again until the next keystroke in either.</summary>
    [ObservableProperty]
    internal partial bool IsConfirmRefused { get; private set; }

    /// <summary>Whether what the screen says is that a typed password may be wrong, which marks and shakes the field until the next keystroke.</summary>
    [ObservableProperty]
    internal partial bool IsPasswordRefused { get; private set; }

    /// <summary>Whether what the screen says is that the chosen key file may be wrong or can't be used, which marks its chip.</summary>
    [ObservableProperty]
    internal partial bool IsKeyfileRefused { get; private set; }

    /// <summary>Whether what the screen says is that the YubiKey's slot may be wrong, which marks its chip.</summary>
    [ObservableProperty]
    internal partial bool IsHardwareKeyRefused { get; private set; }

    /// <summary>A note, drawn in the quiet slot below the form.</summary>
    internal bool HasNote => HasMessage && !Failed;

    /// <summary>A refusal with no field to sit under: nothing is selected, so there is no password field.</summary>
    internal bool HasLooseError => IsError && IsOpening && !HasSelection;

    /// <summary>
    /// Which process holds the selected vault, from the claim that refused the last unlock, or
    /// nothing. Unlike <see cref="Message"/> it stays while the person types.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwner))]
    internal partial string Owner { get; private set; } = string.Empty;

    internal bool HasOwner => Owner.Length > 0;

    /// <summary>Whether Argon2 is running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand), nameof(UnlockCommand), nameof(BrowseCommand), nameof(StartCreateCommand))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand), nameof(CancelCreateCommand), nameof(StartRestoreCommand), nameof(ChooseKeyfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearKeyfileCommand), nameof(UseHardwareKeyCommand), nameof(SwitchSlotCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearHardwareKeyCommand))]
    [NotifyPropertyChangedFor(nameof(IsUnlocking), nameof(TakesPassword), nameof(CanOpenAnother), nameof(UnlockRuns))]
    internal partial bool Busy { get; private set; }

    /// <summary>Whether Unlock says it is working, rather than that a YubiKey waits for its touch.</summary>
    internal bool IsUnlocking => Busy && !IsWaitingForTouch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsError), nameof(HasNote), nameof(HasLooseError), nameof(OffersRestoreLink))]
    private partial bool Failed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewVaultName))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private partial string? NewVaultPath { get; set; }

    // A keyfile or a hardware key alone is a whole answer: KeePassXC makes vaults with no password.
    private bool CanUnlock =>
        !Busy && CanTypePassword && !IsKeyfileMissing && (_master.Length > 0 || KeyfilePath is not null || HardwareKeySlot is not null);

    // The confirmation is not required to be non-empty here: an empty one that does not match is
    // VaultCreation's refusal to make, not a reason to grey out the button and explain nothing.
    // Create vault waits for both passwords, as A03 draws it: with one typed there is nothing yet to compare.
    private bool CanCreate => !Busy && IsCreating && NewVaultPath is not null && _new.Length > 0 && _confirm.Length > 0;

    /// <summary>Where the master password is typed, behind its field's caret.</summary>
    internal FormSecret MasterInput => _masterInput ??= new(() => _master, EditMaster, PasteIntoAsync, () => MasterRevealed);

    /// <summary>Where the new master password is typed.</summary>
    internal FormSecret NewInput => _newInput ??= new(() => _new, EditCreation, PasteIntoAsync, () => NewRevealed);

    /// <summary>Where the new master password is typed again.</summary>
    internal FormSecret ConfirmInput => _confirmInput ??= new(() => _confirm, EditCreation, PasteIntoAsync, () => ConfirmRevealed);

    private FormSecret? _masterInput;
    private FormSecret? _newInput;
    private FormSecret? _confirmInput;

    /// <summary>Appends one typed character to the master password.</summary>
    internal void Type(char c) => MasterInput.Type(c);

    /// <summary>Removes the master password's last character.</summary>
    internal void Backspace() => MasterInput.Backspace();

    internal void ClearPassword() => MasterInput.Clear();

    /// <summary>Appends one character to the new master password.</summary>
    internal void TypeNew(char c) => NewInput.Type(c);

    /// <summary>Empties the new master password.</summary>
    internal void ClearNew() => NewInput.Clear();

    /// <summary>Appends one character to the confirmation.</summary>
    internal void TypeConfirm(char c) => ConfirmInput.Type(c);

    /// <summary>Removes the last character of the confirmation.</summary>
    internal void BackspaceConfirm() => ConfirmInput.Backspace();

    /// <summary>Empties the confirmation.</summary>
    internal void ClearConfirm() => ConfirmInput.Clear();

    // A character added means a password is used, as typing or pasting one always did; removing one does not.
    private void EditMaster(Action edit)
    {
        if (_disposed)
        {
            return;
        }

        var before = _master.Length;
        edit();

        if (_master.Length > before)
        {
            UsesPassword = true;
        }

        AfterTyping();
    }

    /// <summary>
    /// Reads the clipboard into a buffer of the paste's own, and appends it only once the
    /// clipboard has answered and nothing is reading the fields, so an unlock or create never sees half a paste.
    /// </summary>
    private async Task PasteIntoAsync(Action<SecretBuffer> append)
    {
        if (_disposed || Busy || _paste is null)
        {
            return;
        }

        using var pasted = new SecretBuffer();
        var outcome = await _paste(pasted).ConfigureAwait(true);

        if (_disposed || Busy)
        {
            return;
        }

        if (outcome == PasteOutcome.Pasted)
        {
            append(pasted);
        }
        else
        {
            Message = SecretField.NoteFor(outcome);
        }
    }

    private void EditCreation(Action edit)
    {
        if (_disposed)
        {
            return;
        }

        edit();
        IsConfirmRefused = false;
        RateNew();
        OnPropertyChanged(nameof(NewMaskedLength));
        OnPropertyChanged(nameof(ConfirmMaskedLength));
        CreateCommand.NotifyCanExecuteChanged();

        if (HasMessage)
        {
            Message = string.Empty;
        }
    }

    /// <summary>
    /// Offers a file the user dropped or picked, answering "is that a vault?" before asking for a
    /// password.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <returns><see langword="true"/> when it is a KDBX vault and is now selected.</returns>
    internal bool Offer(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!File.Exists(path))
        {
            if (!OfferForRestore(path, "That file isn't there any more"))
            {
                Fail("That file isn't there any more. Choose it from where it is now.");
            }

            return false;
        }

        if (!KdbxHeader.IsVaultFile(path))
        {
            if (!OfferForRestore(path, "That isn't a readable KeePass vault"))
            {
                Fail("That isn't a KeePass vault. Choose a .kdbx file.");
            }

            return false;
        }

        SelectedPath = System.IO.Path.GetFullPath(path);
        return true;
    }

    /// <summary>Whether this screen is doing nothing a file arriving could get in the way of.</summary>
    private bool IsFree => !_disposed && !Busy && IsOpening && !IsWaitingForTouch;

    /// <summary>Whether dropping <paramref name="path"/> here would select it: a vault, or a damaged one with backups beside it.</summary>
    internal bool TakesDrop(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return IsFree && (KdbxHeader.IsVaultFile(path) || VaultBackups.List(System.IO.Path.GetFullPath(path)).Count > 0);
    }

    /// <summary>What the drop's caption says.</summary>
    internal static string DropCaption(string path) => $"Open {DropName(path)}";

    /// <summary>The file's name as the drop's caption shows it, set in the monospace there.</summary>
    internal static string DropName(string path) => Shown(System.IO.Path.GetFileName(path));

    /// <summary>Selects a file the person dropped here; a password typed for another vault is not carried over to it.</summary>
    /// <returns><see langword="true"/> when it is a vault and is now selected.</returns>
    internal bool TakeDrop(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!IsFree)
        {
            return false;
        }

        var before = _selectedPath;
        var taken = Offer(path);

        if (!string.Equals(before, _selectedPath, PathIdentity.Comparison))
        {
            ResetPassword();
        }

        return taken;
    }

    /// <summary>
    /// Offers a file the system or a second start named, which only ever selects it: it never unlocks anything, and never
    /// takes the place of the vault a password is being typed for (THREATS.md T-29). It does take the create form's place,
    /// since the person asked for that file, asking first when a name or password is typed there.
    /// </summary>
    internal void TakeHanded(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (_disposed)
        {
            return;
        }

        var name = Shown(System.IO.Path.GetFileName(path));

        if (!HandedFile.IsLocal(path))
        {
            Fail($"keypaste won't open {name} from a network location it was handed. Choose it with Open a vault instead.");
            return;
        }

        if (IsCreating && !Busy && !LeftCreateFor(path, name))
        {
            return;
        }

        if (HandedWait() is not null)
        {
            Message = $"{name} was left unopened.";
            return;
        }

        var taken = Offer(path);

        // Offered for restore counts too: that selects the file, with nothing else on the screen saying where it is.
        if (string.Equals(_selectedPath, System.IO.Path.GetFullPath(path), PathIdentity.Comparison) && Remembered(_selectedPath) is null)
        {
            NewFileLocation = DisplayTextSanitizer.Escaped(_selectedPath!);
        }

        if (taken)
        {
            FileChosen?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Selects the vault a request waits for, only where nothing is typed or under way here, saying nothing either way.</summary>
    internal void OfferWaiting(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!_disposed && HandedWait() is null && HandedFile.IsLocal(path))
        {
            Offer(path);
        }
    }

    private string? HandedWait() =>
        !IsOpening ? "this form is open"
        : !IsFree ? "a vault is opening"
        : _master.Length > 0 ? "a password is typed here"
        : null;

    private static string Shown(string text) => DisplayTextSanitizer.Sanitize(text).Text;

    /// <summary>Offers a file the import dialog handed over to keep editing in place, with the keyfile and YubiKey slot it opens with.</summary>
    /// <returns><see langword="true"/> when it is a KDBX vault and is now selected.</returns>
    internal bool Offer(string path, string? keyfile, int? hardwareKeySlot = null)
    {
        if (!Offer(path))
        {
            return false;
        }

        if (keyfile is not null)
        {
            KeyfilePath = System.IO.Path.GetFullPath(keyfile);
        }

        if (hardwareKeySlot is not null && OffersHardwareKey)
        {
            HardwareKeySlot = hardwareKeySlot;
        }

        return true;
    }

    /// <summary>
    /// Selects a path that holds no readable vault, for restoring only, when backups sit beside it.
    /// </summary>
    /// <remarks>
    /// A damaged or missing vault is the case backups exist for, and
    /// refusing to select one would leave its backups unreachable from the only screen that can
    /// restore them. Nothing here can be unlocked, and <see cref="Offer(string)"/> still answers false.
    /// </remarks>
    private bool OfferForRestore(string path, string why)
    {
        var full = System.IO.Path.GetFullPath(path);
        var backups = VaultBackups.List(full).Count;

        if (backups == 0)
        {
            return false;
        }

        SelectedPath = full;
        Message = UseText.BackupsKeptBeside(backups, why);
        return true;
    }

    /// <summary>Reads what the selection is: whether anything can be unlocked, whether it has backups, and whether its quick unlock can open it.</summary>
    private void Look()
    {
        HasBackups = _selectedPath is { } path && VaultBackups.List(path).Count > 0;
        IsRestoreOnly = _selectedPath is { } selected && !KdbxHeader.IsVaultFile(selected);
        Resumable = _session.CanResume(_selectedPath);
    }

    /// <summary>Drops a restore that is waiting on a confirmation, as the computer's sleep and screen lock do to an open vault.</summary>
    internal void CancelPendingRestore() => Restore?.CancelPending();

    private void StartRestore()
    {
        if (_disposed || _selectedPath is not { } path || !LeaveStep())
        {
            return;
        }

        ResetPassword();
        Message = string.Empty;
        Restore = new RestoreBackupViewModel(
            path, _session.Clock, () => _session.IdleTimeout, _post, _session.RestoreBackup, OnRestoredAsync, KeyfilePath, _picker.PickKeyfileAsync,
            HardwareKeySlot is { } slot ? () => _session.NewHardwareKey(slot) : null,
            _paste);
        Restore.PropertyChanged += OnRestoreChanged;
    }

    private void CloseRestore()
    {
        Restore?.Dispose();
        Restore = null;
        Look();
    }

    /// <summary>Opens the vault a restore has just put in place, with the password that was checked.</summary>
    private async Task OnRestoredAsync(VaultRestoreReport report, SecretBuffer password, string? keyfile)
    {
        if (_disposed || _selectedPath is not { } path)
        {
            return;
        }

        void ShowForm()
        {
            CloseRestore();
            KeyfilePath = keyfile;
        }

        var slot = HardwareKeySlot;
        var outcome = await OpenAsync(path, password, keyfile, slot, ShowForm).ConfigureAwait(true);

        ShowForm();

        // A backup from before the upgrade is asked about as any first upgrade is, its checked password kept until the answer.
        if (outcome == UnlockOutcome.NeedsUpgrade)
        {
            ForgetUpgradeSecret();
            var kept = new SecretBuffer();
            kept.Append(password.Value);
            _upgradeSecret = kept;
            AskUpgrade(path, () => OnRestoredAsync(report, kept, keyfile));
            return;
        }

        if (outcome != UnlockOutcome.Opened)
        {
            Message = "The backup was restored. Unlock it with the password, key file and YubiKey that backup was made under.";
            return;
        }

        Notice = Describe(report);
        Remember(path, keyfile, slot);
        Land();
    }

    /// <summary>
    /// Opens the vault with its password, off the UI thread. While Windows Hello or Touch ID asks whether to keep the unlock for a quick one,
    /// which comes before the vault opens, the form is in view saying so, with the password, which was right, already wiped.
    /// </summary>
    /// <param name="path">The vault.</param>
    /// <param name="password">Its password, which stays the caller's.</param>
    /// <param name="keyfile">Its key file, or null.</param>
    /// <param name="slot">Its YubiKey's slot, or null.</param>
    /// <param name="showForm">Brings the form into view as the ask comes up, where another step covers it.</param>
    private async Task<UnlockOutcome> OpenAsync(string path, SecretBuffer password, string? keyfile, int? slot, Action? showForm = null)
    {
        var asks = !string.Equals(_upgradeAllowed, path, StringComparison.Ordinal);
        _upgradeAllowed = null;
        var asked = _session.LocksSoFar;
        var keeping = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var opening = Task.Run(() => _session.TryUnlock(path, password.Value, keyfile, slot, asksBeforeUpgrade: asks, asked: asked, keeping: keeping.SetResult));

        if (await Task.WhenAny(opening, keeping.Task).ConfigureAwait(true) == opening || _disposed)
        {
            return await opening.ConfigureAwait(true);
        }

        var busy = Busy;
        Busy = true;
        _passwordWasRight = password.Length > 0;
        showForm?.Invoke();
        UpgradeAsk = null;
        ForgetUpgradeSecret();
        ResetPassword();
        IsKeepingQuickUnlock = true;
        var ended = await keeping.Task.ConfigureAwait(true);

        try
        {
            // The system's prompt can stay up after a lock ended the unlock, and its answer does nothing then, so the form doesn't wait for it.
            return await Task.WhenAny(opening, ended).ConfigureAwait(true) == ended ? UnlockOutcome.LockedMeanwhile : await opening.ConfigureAwait(true);
        }
        finally
        {
            IsKeepingQuickUnlock = false;
            Busy = busy;
        }
    }

    /// <summary>Hands the open vault over, from a screen replaced meanwhile too, so the app shows it or locks it; one a lock has closed since leaves the form.</summary>
    private void Land()
    {
        if (_session.IsUnlocked)
        {
            _unlocked();
        }
        else if (!_disposed)
        {
            Look();
        }
    }

    /// <summary>
    /// Asks Windows Hello or Touch ID at once where the screen leads with it, for an act of the person's own that brought the window forward.
    /// An agent's or a terminal's request never calls this, and it asks nothing while the screen sleeps (THREATS T-7); the answer is still the person's fingerprint, face or PIN (T-44).
    /// </summary>
    public void AskQuickUnlockAtOnce()
    {
        if (AsksQuickUnlockAtOnce)
        {
            ResumeCommand.Execute(null);
        }
    }

    /// <summary>Whether <see cref="AskQuickUnlockAtOnce"/> would ask: the screen leads with Windows Hello or Touch ID, and nothing is under way.</summary>
    internal bool AsksQuickUnlockAtOnce => LeadsWithQuickUnlock && ResumeCommand.CanExecute(null);

    /// <summary>Opens the selected vault from its quick unlock copy, once the person answers Windows Hello or Touch ID.</summary>
    /// <remarks><c>internal</c> for the reason <see cref="UnlockAsync"/> is.</remarks>
    internal async Task ResumeAsync()
    {
        if (_disposed || _selectedPath is not { } path || !OffersQuickUnlock)
        {
            return;
        }

        Busy = true;
        Message = string.Empty;
        Owner = string.Empty;

        try
        {
            var asks = !string.Equals(_upgradeAllowed, path, StringComparison.Ordinal);
            _upgradeAllowed = null;
            var asked = _session.LocksSoFar;
            var outcome = await Task.Run(() => _session.TryResume(path, asksBeforeUpgrade: asks, asked: asked)).ConfigureAwait(true);

            if (outcome == UnlockOutcome.NeedsUpgrade)
            {
                AskUpgrade(path, ResumeAsync);
                return;
            }

            if (outcome == UnlockOutcome.Opened)
            {
                var keyfile = _session.Read(vault => vault.KeyfilePath, null);
                Remember(path, keyfile, _session.HardwareKeySlot);
                ResetPassword();
                Notice = Unlocked();
                _unlocked();
                return;
            }

            Resumable = _session.CanResume(path);

            if (outcome == UnlockOutcome.LockedMeanwhile)
            {
                return;
            }

            // A cancel leaves the quick unlock where it stood, so the person can ask it again or choose the password.
            if (!(outcome == UnlockOutcome.QuickUnlockRefused && _session.LastQuickUnlock == QuickUnlockOutcome.Cancelled))
            {
                UsesPassword = true;
            }

            if (ExplainResume(outcome) is { } refusal)
            {
                Fail(refusal);
            }

            if (outcome == UnlockOutcome.HeldElsewhere)
            {
                ShowOwner();
            }
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Why a quick unlock opened nothing, or null when the person cancelled it and knows.</summary>
    private string? ExplainResume(UnlockOutcome outcome) => outcome switch
    {
        UnlockOutcome.HeldElsewhere => HeldElsewhere(),
        UnlockOutcome.HardwareKeyFailed => ExplainHardwareKey(_session.LastHardwareKeyFailure, HardwareKeySlot),
        UnlockOutcome.KeyChanged =>
            $"This vault's password or key file was changed after it locked, so {QuickUnlockName} can't unlock it. Unlock it with the new ones.",
        UnlockOutcome.QuickUnlockRefused => _session.LastQuickUnlock switch
        {
            QuickUnlockOutcome.Cancelled => null,
            QuickUnlockOutcome.Unavailable => $"{QuickUnlockName} isn't available right now. Enter the master password to unlock.",
            QuickUnlockOutcome.Unreadable or QuickUnlockOutcome.None =>
                $"{QuickUnlockName} can't unlock this vault any more. Enter the master password; {QuickUnlockName} is offered again after that.",
            _ => $"{QuickUnlockName} didn't unlock this vault. Try again, or enter the master password.",
        },
        UnlockOutcome.UpgradeStopped => ExplainStoppedUpgrade(),
        _ => Explain(outcome),
    };

    private string ExplainStoppedUpgrade() => string.Join(
        ' ',
        [
            Strings.CouldntUpgradeThisVault,
            .. _session.IsUpgradeFileUnchanged ? [Strings.TheFileWasntChanged] : Array.Empty<string>(),
            .. _session.IsUpgradeReported ? [Strings.ACrashReportWasKept] : Array.Empty<string>(),
        ]);

    private static string Describe(VaultRestoreReport report)
    {
        static string When(VaultBackup backup) =>
            Keypaste.Desktop.Globalization.PersonTime.Moment(backup.TakenAt.ToLocalTime());

        var kept = report switch
        {
            { Preserved: { } preserved } =>
                $"The vault it replaced is kept beside it as the backup from {When(preserved)}.",
            { AlreadyKeptAs: { } already } =>
                $"The vault it replaced was already kept, as the backup from {When(already)}.",
            _ => "There was no file to keep.",
        };

        var restored = $"Restored the backup from {When(report.Restored)}. {kept} " +
            "This vault opens with the master password that backup was made under.";

        return report.Unflushed ? $"{restored} {Vault.UnflushedText}" : restored;
    }

    /// <summary>Forgets every vault, as File › Open recent › Clear menu asks.</summary>
    internal void ForgetAll()
    {
        RememberedVaults.ClearRecent(_home);
        Reload();
    }

    /// <summary>Forgets one vault everywhere it was listed, as <see cref="RememberedVaults.Forget"/> does, and lists what is left.</summary>
    internal void Forget(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        RememberedVaults.Forget(_home, path);
        _remembered = RecentVaults.Load(KeypasteHome.RecentPath(_home));

        if (_selectedPath is not null && string.Equals(_selectedPath, System.IO.Path.GetFullPath(path), PathIdentity.Comparison))
        {
            SelectedPath = null;
        }

        Project();
    }

    /// <summary>
    /// Opens the selected vault.
    /// </summary>
    /// <remarks>
    /// <c>internal</c> rather than private because <see cref="UnlockCommand"/> is an
    /// <see cref="System.Windows.Input.ICommand"/>, whose <c>Execute</c> returns void — so a test
    /// driving the command cannot know when the unlock finished, and would be asserting against a
    /// race. The command still wraps this; the seam only exists so a test can await the same work
    /// the button does.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanUnlock))]
    internal async Task UnlockAsync()
    {
        if (_disposed || _selectedPath is not { } path)
        {
            return;
        }

        Busy = true;
        Message = string.Empty;
        Owner = string.Empty;

        try
        {
            // Off the UI thread: Argon2 takes a good fraction of a second and a hardware key waits
            // for its touch, and the window must keep painting meanwhile.
            var keyfile = KeyfilePath;
            var slot = HardwareKeySlot;
            var typed = _master.Length > 0;
            var outcome = await OpenAsync(path, _master, keyfile, slot).ConfigureAwait(true);

            if (outcome == UnlockOutcome.NeedsUpgrade)
            {
                AskUpgrade(path, UnlockAsync);
                return;
            }

            // The upgrade failed or couldn't save the file: the vault is unchanged, the ask stays with Try again, and the password waits for it.
            if (outcome is UnlockOutcome.UpgradeFailed or UnlockOutcome.UpgradeStopped && IsAskingUpgrade)
            {
                UpgradeProblem = outcome == UnlockOutcome.UpgradeStopped ? ExplainStoppedUpgrade() : Strings.CouldntSaveTheUpgradeCheckTheFileCanBeWritten;
                UpgradeFailed = true;
                _upgradeAgain = UnlockAsync;
                return;
            }

            if (outcome == UnlockOutcome.Opened)
            {
                Remember(path, keyfile, slot);
                ResetPassword();
                Notice = Unlocked();
                Land();
                return;
            }

            if (outcome == UnlockOutcome.HeldElsewhere)
            {
                Fail(HeldElsewhere());
                ShowOwner();
                ResetPassword();
                return;
            }

            // The lock wins over the unlock, as over an open vault: the form is as it was before the password was typed, less a quick unlock the lock dropped.
            if (outcome == UnlockOutcome.LockedMeanwhile)
            {
                ResetPassword();
                Resumable = _session.CanResume(path);
                return;
            }

            if (outcome == UnlockOutcome.HardwareKeyFailed)
            {
                Fail(ExplainHardwareKey(_session.LastHardwareKeyFailure, slot));
                ResetPassword();
                return;
            }

            Fail(outcome switch
            {
                UnlockOutcome.KeyfileUnusable when keyfile is not null => ExplainKeyfile(VaultKeyfile.Inspect(keyfile).Outcome),
                UnlockOutcome.UpgradeStopped => ExplainStoppedUpgrade(),
                _ => Explain(outcome, slot is not null),
            });
            // A vault can't say which part of its key was wrong, so each part that was given is marked; a password never typed is not.
            IsPasswordRefused = outcome == UnlockOutcome.WrongPassword && typed;
            _keyRefused = outcome == UnlockOutcome.WrongPassword;
            OnPropertyChanged(nameof(OffersRestoreLink));
            IsKeyfileRefused = (outcome == UnlockOutcome.WrongPassword && keyfile is not null) || outcome == UnlockOutcome.KeyfileUnusable;
            IsHardwareKeyRefused = outcome == UnlockOutcome.WrongPassword && slot is not null;
            ResetPassword();
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// Asks where an existing vault is, and offers whatever comes back.
    /// </summary>
    /// <remarks>
    /// A cancelled picker answers null and this does nothing at all — no message, because choosing
    /// not to choose is not a failure.
    /// </remarks>
    /// <returns>Whether a vault was chosen.</returns>
    internal async Task<bool> BrowseAsync()
    {
        if (_disposed)
        {
            return false;
        }

        if (await _picker.PickExistingAsync().ConfigureAwait(true) is { } path && LeaveStep() && Offer(path))
        {
            FileChosen?.Invoke(this, EventArgs.Empty);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Asks where the missing vault is now; a vault picked there takes its place on every list and in every AI tool pinned to
    /// its old place, and is selected.
    /// </summary>
    internal async Task LocateMissingAsync()
    {
        if (_disposed || MissingPath is not { } missing || await _picker.PickExistingAsync().ConfigureAwait(true) is not { } path)
        {
            return;
        }

        var located = KdbxHeader.IsVaultFile(path);

        // Moved before it is offered, so the selection reads the key file the missing entry was opened with.
        if (located)
        {
            RememberedVaults.Relocate(_home, missing, path);
            _remembered = RecentVaults.Load(KeypasteHome.RecentPath(_home));
            Project();

            // Handed on before any scan, so an unlock faster than the scan still moves the tools; the shell finds which.
            _toolsToMove = _tools is null ? null : (missing, System.IO.Path.GetFullPath(path));
        }

        if (Offer(path))
        {
            FileChosen?.Invoke(this, EventArgs.Empty);
        }

        if (located && _tools?.Invoke() is { } tools)
        {
            await NoteToolsToMoveAsync(tools, missing, System.IO.Path.GetFullPath(path)).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// The AI tools pinned to a located vault's old place, which the shell points at the new one once this vault opens there,
    /// so a different file picked by mistake never takes their pin; null when there are none or another file was opened.
    /// </summary>
    internal (string From, string To)? ToolsToMove =>
        _toolsToMove is { } move && ChosenVault.Same(_session.VaultPath, move.To) ? move : null;

    // Finding the pinned tools only reads their files; a file that can't be read leaves the tools to keypaste doctor.
    private async Task NoteToolsToMoveAsync(ClientConnector tools, string from, string to)
    {
        IReadOnlyList<McpClient> pinned;

        try
        {
            pinned = await Task.Run(() => McpVaultMove.Pinned(tools.Machine, from)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (_disposed || pinned.Count == 0)
        {
            return;
        }

        var said = $"Once it opens, keypaste points {ShellViewModel.Listed([.. pinned.Select(tool => tool.DisplayName)])} at this new place.";
        Message = Message.Length > 0 ? $"{Message} {said}" : said;
    }


    private void ForgetMissing()
    {
        if (MissingPath is { } missing)
        {
            Forget(missing);
            Message = string.Empty;
        }
    }

    /// <summary>A vault was picked in the system's open panel, which took the keyboard while it was up.</summary>
    internal event EventHandler? FileChosen;

    /// <summary>
    /// Asks where a new vault should go, and opens the create fields if somewhere came back.
    /// </summary>
    /// <remarks>
    /// The occupied-path refusal is answered here as well as inside the create itself, so a person
    /// learns the file is taken while the picker is still fresh in mind rather than after typing a
    /// master password twice. It is <see cref="VaultCreation"/> that decides, not a second copy of
    /// the rule.
    /// </remarks>
    internal async Task StartCreateAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (await _picker.PickNewAsync().ConfigureAwait(true) is { } path)
        {
            BeginCreate(path);
        }
    }

    /// <summary>Opens the create fields for a new vault at <paramref name="path"/>, unless a file is there already.</summary>
    internal void BeginCreate(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        // Left first, so the form says why where the name is taken.
        if (_disposed || !LeaveStep())
        {
            return;
        }

        var full = System.IO.Path.GetFullPath(path);

        if (VaultCreation.Inspect(full) == VaultDestination.Occupied)
        {
            Fail("There's already a file there. Choose a name that isn't taken.");
            return;
        }

        NewVaultPath = full;
        _createOpenedAt = full;
        Message = string.Empty;
        KeyfilePath = null;
        HardwareKeySlot = null;
        IsCreating = true;
        OnPropertyChanged(nameof(NewVaultTitle));
        OnPropertyChanged(nameof(SavedIn));
    }

    /// <summary>
    /// Makes the vault and opens the session on it.
    /// </summary>
    /// <remarks>
    /// <c>internal</c> for the same reason <see cref="UnlockAsync"/> is: a test driving the command
    /// cannot know when the work finished, and would be asserting against a race.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanCreate))]
    internal async Task CreateAsync()
    {
        if (_disposed || NewVaultPath is not { } path)
        {
            return;
        }

        // Refused before any work and with both passwords kept, so a typo costs one field rather than the pair.
        if (_new.Length == 0 || !_new.ValueEquals(_confirm))
        {
            Fail(ExplainCreation(_new.Length == 0 ? VaultCreationOutcome.EmptyPassword : VaultCreationOutcome.PasswordsDoNotMatch, null));
            IsConfirmRefused = _new.Length > 0;
            return;
        }

        Busy = true;
        Message = string.Empty;

        try
        {
            // Off the UI thread: creating derives an Argon2 key as opening does, which would stop the
            // window painting for a good fraction of a second.
            var keyfile = KeyfilePath;
            var slot = HardwareKeySlot;
            var asked = _session.LocksSoFar;
            var outcome = await Task.Run(() => _session.TryCreate(path, _new.Value, _confirm.Value, keyfile, slot, asked: asked))
                .ConfigureAwait(true);

            if (outcome == VaultCreationOutcome.Created)
            {
                Remember(path, keyfile, slot);
                ResetCreation();
                IsCreating = false;

                // A lock that arrived meanwhile left the new vault locked, on its own unlock form. A new vault starts with its password alone.
                if (_session.IsUnlocked)
                {
                    _unlocked();
                }
                else
                {
                    Offer(path, keyfile, slot);
                }

                return;
            }

            Fail(_session.HeldElsewhere is not null ? HeldElsewhere()
                : _session.LastHardwareKeyFailure is { } keyFailure ? ExplainCreationKey(keyFailure, slot)
                : ExplainCreation(outcome, slot));
            ShowOwner();

            // The passwords go whatever the answer was. A refusal means starting the pair again,
            // which is what `keypaste init` makes a person do and is the only way the buffers are
            // not left holding a master password while somebody decides what to do next.
            ResetCreation();
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Leaves the create form, forgetting both passwords and the chosen path.</summary>
    internal Task CancelCreateAsync()
    {
        if (!_disposed)
        {
            ResetCreation();
            NewVaultPath = null;
            Message = string.Empty;
            KeyfilePath = RememberedKeyfile(_selectedPath);
            HardwareKeySlot = OffersHardwareKey ? Remembered(_selectedPath)?.HardwareKeySlot : null;
            IsCreating = false;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Asks for a keyfile and takes it only if it is one, saying why not at once rather than after a
    /// password has been typed.
    /// </summary>
    internal async Task ChooseKeyfileAsync()
    {
        if (_disposed || await _picker.PickKeyfileAsync().ConfigureAwait(true) is not { } picked)
        {
            return;
        }

        var full = System.IO.Path.GetFullPath(picked);
        var inspection = VaultKeyfile.Inspect(full);

        if (!inspection.Accepted)
        {
            Fail(ExplainKeyfile(inspection.Outcome));
            return;
        }

        KeyfilePath = full;
        Message = inspection.IsFragile ? FragileNotice(full)! : string.Empty;
    }

    /// <summary>What a person is told about a keyfile keypaste just made for <paramref name="vault"/>: to keep a copy elsewhere, and when it sits in the vault's folder.</summary>
    /// <param name="keyfile">The keyfile.</param>
    /// <param name="vault">The vault it protects.</param>
    internal static string CreatedKeyfileNote(string keyfile, string vault)
    {
        var name = System.IO.Path.GetFileName(keyfile);
        var note = $"keypaste saved {name}. Keep a copy somewhere other than this computer: without it the vault can't be opened, and nothing recovers it.";

        return string.Equals(System.IO.Path.GetDirectoryName(keyfile), System.IO.Path.GetDirectoryName(vault), PathIdentity.Comparison)
            ? $"{note} It's in the vault's folder, so whoever copies that folder gets the vault and its key file together."
            : note;
    }

    /// <summary>Why no keyfile was made, in the register of <see cref="Explain"/>.</summary>
    internal static string ExplainKeyfileCreation(KeyfileCreationOutcome outcome) => outcome switch
    {
        KeyfileCreationOutcome.PathAlreadyExists => "There's already a file there, and keypaste won't replace it. Choose a name that isn't taken.",
        KeyfileCreationOutcome.Unsupported => "This build of keypaste can't read a KeePass XML key file, so it won't make one. Choose a key file you already have.",
        _ => "The key file couldn't be saved there. Choose another folder.",
    };

    /// <summary>The T-28 warning for a keyfile keyed by its hash, or null for any other.</summary>
    private static string? FragileNotice(string? keyfile) =>
        keyfile is not null && VaultKeyfile.Inspect(keyfile).IsFragile
            ? UseText.FragileKeyFile(System.IO.Path.GetFileName(keyfile))
            : null;

    /// <summary>Why a file cannot be used as a keyfile, in the register of <see cref="Explain"/>.</summary>
    internal static string ExplainKeyfile(KeyfileOutcome outcome) => outcome switch
    {
        KeyfileOutcome.Missing => "That key file isn't there any more. Choose it from where it is now.",
        KeyfileOutcome.Unreadable => "That key file couldn't be read. Check that you can open it, then choose it again.",
        KeyfileOutcome.Empty => "That file is empty, so it can't be a key file. Choose another.",
        KeyfileOutcome.IsAVault => "That's a KeePass vault, not a key file.",
        KeyfileOutcome.XmlUnreadable =>
            "That's a KeePass XML key file, and this build of keypaste can't read one: it would use the wrong key. Nothing was opened. Open this vault in KeePassXC instead.",
        _ => "That file can't be used as a key file. Choose another.",
    };

    private string? RememberedKeyfile(string? vaultPath) => Remembered(vaultPath)?.KeyfilePath;

    // A request names its vault by the file's own path, which differs from the one it was opened by where a folder is a link.
    private RecentVault? Remembered(string? vaultPath) =>
        vaultPath is null
            ? null
            : _remembered.FirstOrDefault(vault => string.Equals(vault.Path, vaultPath, PathIdentity.Comparison))
                ?? _remembered.FirstOrDefault(vault => ChosenVault.Same(vault.Path, vaultPath));

    /// <summary>Why a hardware key gave no answer, in the register of <see cref="Explain"/>.</summary>
    internal static string ExplainHardwareKey(HardwareKeyException? failure, int? slot) => failure?.Failure switch
    {
        HardwareKeyFailure.NotFound => "No YubiKey found. Plug it in and unlock again.",
        HardwareKeyFailure.MoreThanOne => "More than one YubiKey is plugged in. Leave only the one this vault uses.",
        HardwareKeyFailure.SlotNotConfigured =>
            Invariant($"That YubiKey's slot {slot} isn't set up for challenge-response. If the vault uses the other slot, switch to it."),
        HardwareKeyFailure.TimedOut => "The YubiKey wasn't touched in time. Unlock again and touch it when it flashes.",
        HardwareKeyFailure.Cancelled => "Stopped waiting for the YubiKey. Nothing was opened.",
        _ => failure?.Message ?? "The YubiKey didn't answer. Plug it in again, then try again.",
    };

    /// <summary>
    /// What went wrong making a vault, in the same register as <see cref="Explain"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="VaultCreationOutcome.Created"/> has no sentence because it is not a problem, and
    /// the core's own failure text is not shown: a person at this screen can act on "choose another
    /// name" and cannot act on a writer's exception message.
    /// </remarks>
    private static string ExplainCreation(VaultCreationOutcome outcome, int? slot) => outcome switch
    {
        VaultCreationOutcome.PathAlreadyExists => "There's already a file there. Choose a name that isn't taken.",
        VaultCreationOutcome.EmptyPassword => "A vault needs a master password. Type one.",
        VaultCreationOutcome.PasswordsDoNotMatch => "The passwords don’t match.",
        VaultCreationOutcome.KeyfileUnusable => "That key file can't be used. Choose it again, or another.",
        VaultCreationOutcome.KeyfileIsFragile =>
            "keypaste won't make a vault that needs this file: it is keyed by the file's exact bytes, so one edit to it loses the vault. Choose a KeePass key file.",
        VaultCreationOutcome.KeyfileIsThisVault => "A vault can't be its own key file. Choose another file.",
        VaultCreationOutcome.HardwareKeyNotFound =>
            Invariant($"No YubiKey with slot {slot} programmed is plugged in. Plug it in, or program the slot for HMAC-SHA1 challenge-response in YubiKey Manager."),
        _ => "That vault couldn't be created. Check that you can write to that folder, then try again.",
    };

    /// <summary>Why a YubiKey gave the new vault's first save no answer, so no vault was made.</summary>
    private static string ExplainCreationKey(HardwareKeyException failure, int? slot) => failure.Failure switch
    {
        HardwareKeyFailure.NotFound => "No YubiKey found. Plug it in and create the vault again.",
        HardwareKeyFailure.MoreThanOne => "More than one YubiKey is plugged in. Leave only the one the vault will use.",
        HardwareKeyFailure.SlotNotConfigured =>
            Invariant($"That YubiKey's slot {slot} isn't set up for challenge-response. Program it in YubiKey Manager, or switch to the other slot."),
        HardwareKeyFailure.TimedOut => "The YubiKey wasn't touched in time. Create the vault again and touch it when it flashes.",
        HardwareKeyFailure.Cancelled => "Stopped waiting for the YubiKey. No vault was created.",
        _ => failure.Message,
    };

    private string HeldElsewhere()
    {
        var reason = _session.HeldElsewhere ?? "another keypaste process has this vault open.";
        return _heldMessage = char.ToUpperInvariant(reason[0]) + reason[1..];
    }

    private void ShowOwner() =>
        Owner = _session.HeldBy is { } holder ? new AuthorityStatus.HeldBy(holder).Holder : string.Empty;

    /// <summary>The lock note for <paramref name="reason"/>, or empty where the screen already says why.</summary>
    internal static string DescribeLock(VaultLockReason reason, DateTimeOffset at, TimeSpan idleTimeout)
    {
        var time = Keypaste.Desktop.Globalization.PersonTime.Clock(at);

        return reason switch
        {
            VaultLockReason.Idle => $"Locked at {time} · idle {Duration(idleTimeout)}",
            VaultLockReason.Manual => $"Locked at {time} · by you",
            VaultLockReason.Closed => $"Locked at {time} · window closed",
            VaultLockReason.Slept => $"Locked at {time} · computer slept",
            VaultLockReason.ScreenLocked => $"Locked at {time} · screen locked",
            VaultLockReason.Requested => $"Locked at {time} · from the terminal",
            _ => string.Empty,
        };
    }

    private static string Duration(TimeSpan span)
    {
        var minutes = (int)Math.Round(span.TotalMinutes);

        return minutes switch
        {
            < 60 => UseText.Minutes(minutes),
            _ when minutes % 60 == 0 => UseText.Hours(minutes / 60),
            _ => $"{UseText.Hours(minutes / 60)} {UseText.Minutes(minutes % 60)}",
        };
    }

    /// <summary>
    /// What went wrong opening, in words that do not shout: red text under the field and never an
    /// icon or a dialog, because a mistyped password is routine.
    /// </summary>
    /// <remarks>A KDBX file does not record which factors it needs, so a refusal names every one the person could have got wrong.</remarks>
    private static string Explain(UnlockOutcome outcome, bool withHardwareKey = false) => outcome switch
    {
        UnlockOutcome.WrongPassword when withHardwareKey => "Wrong password, key file or YubiKey slot.",
        UnlockOutcome.WrongPassword => "Wrong password or key file.",
        UnlockOutcome.KeyfileUnusable => "That key file can't be used. Choose it again, or another.",
        UnlockOutcome.NotFound => "That file isn't there any more. Choose it from where it is now.",
        UnlockOutcome.NotAKdbx => "That isn't a KeePass vault. Choose a .kdbx file.",
        UnlockOutcome.NewerFormat => Core.Upgrades.VaultFormatTooNewException.Text,
        UnlockOutcome.DamagedFormat => Core.Upgrades.VaultFormatDamagedException.Text,
        UnlockOutcome.UpgradeFileChanged =>
            "Another program saved this vault while keypaste was upgrading it, so nothing was changed. Unlock it again.",
        UnlockOutcome.UpgradeFailed =>
            "This vault needs a one-time upgrade to keypaste's new format, and keypaste couldn't save it. Check that you can write the file and its folder, then try again.",
        _ => "That vault couldn't be opened. Check that you can read the file, then try again.",
    };

    private void Remember(string path, string? keyfile, int? hardwareKeySlot = null)
    {
        var recent = KeypasteHome.RecentPath(_home);
        _remembered = RecentVaults.Remember(RecentVaults.Load(recent), path, DateTimeOffset.UtcNow, keyfile, hardwareKeySlot);
        RecentVaults.Save(recent, _remembered);
        News = ChosenVault.Choose(_home, path, onlyIfNone: true) == ChooseOutcome.Chosen ? ChosenNotice : null;
        Project();
    }

    private void OnHolderLeft(object? sender, EventArgs e) => _post(() =>
    {
        if (!_disposed)
        {
            ShowOwner();

            if (Failed && _message == _heldMessage)
            {
                Message = string.Empty;
            }

            _heldMessage = null;
        }
    });

    private void OnWaitingForTouch(object? sender, bool waiting) => _post(() =>
    {
        if (!_disposed)
        {
            IsWaitingForTouch = waiting;
        }
    });

    private void Reload()
    {
        _remembered = RecentVaults.Load(KeypasteHome.RecentPath(_home));
        Project();

        // The most recent vault that still exists is pre-selected, so the common case is launch,
        // type, Enter — with no mouse and no arrow keys.
        SelectedPath = _remembered.FirstOrDefault(vault => File.Exists(vault.Path))?.Path;

        if (_selectedPath is null)
        {
            KeePassXc = _keePassXcConfigs is null
                ? []
                : [.. KeePassXcDatabases.ReadAll(_keePassXcConfigs()).Select(path => new KeePassXcDatabaseItem(path))];
            OnPropertyChanged(nameof(KeePassXc));
            OnPropertyChanged(nameof(OffersKeePassXc));
        }
    }

    private void Project()
    {
        var listed = _remembered.Select(vault => new RecentVaultItem(vault.Path, File.Exists(vault.Path)));
        Relist(_selectedPath is { } chosen && Remembered(chosen) is null ? [new RecentVaultItem(chosen, File.Exists(chosen)), .. listed] : [.. listed]);
    }

    private void Relist(IReadOnlyList<RecentVaultItem> listed)
    {
        _relisting = true;

        try
        {
            for (var index = 0; index < listed.Count; index++)
            {
                if (index < _recent.Count && ReferenceEquals(_recent[index], listed[index]))
                {
                    continue;
                }

                var at = _recent.IndexOf(listed[index]);

                if (at > index)
                {
                    _recent.Move(at, index);
                }
                else
                {
                    _recent.Insert(index, listed[index]);
                }
            }

            while (_recent.Count > listed.Count)
            {
                _recent.RemoveAt(_recent.Count - 1);
            }
        }
        finally
        {
            _relisting = false;
        }

        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(SelectedRecent));
    }

    /// <summary>
    /// Lists a vault chosen here that this computer has not opened, dropped, handed or picked, first while it is chosen, so the sidebar shows where
    /// it is. The remembered rows are kept as they are, the same objects and no file checked again, so a selection keeps its highlight.
    /// </summary>
    private void ListChosenElsewhere()
    {
        var remembered = Recent.Where(row => Remembered(row.Path) is not null);
        var chosen = _selectedPath is { } path && Remembered(path) is null
            ? Recent.FirstOrDefault(row => string.Equals(row.Path, path, PathIdentity.Comparison)) ?? new RecentVaultItem(path, File.Exists(path))
            : null;
        IReadOnlyList<RecentVaultItem> listed = chosen is null ? [.. remembered] : [chosen, .. remembered];

        if (!listed.SequenceEqual(Recent))
        {
            Relist(listed);
        }
    }

    private void Fail(string text) => Say(text, failed: true);

    private void Say(string text, bool failed)
    {
        // Whatever the screen says next, it no longer says the file is missing or the password was wrong.
        MissingPath = null;
        IsPasswordRefused = false;
        _keyRefused = false;
        IsKeyfileRefused = false;
        IsHardwareKeyRefused = false;
        Failed = failed;

        if (SetProperty(ref _message, text, nameof(Message)))
        {
            OnPropertyChanged(nameof(HasMessage));
            OnPropertyChanged(nameof(IsError));
            OnPropertyChanged(nameof(HasNote));
            OnPropertyChanged(nameof(HasLooseError));
            OnPropertyChanged(nameof(OffersRestoreLink));
        }
    }

    private void AfterTyping()
    {
        OnPropertyChanged(nameof(MaskedLength));
        UnlockCommand.NotifyCanExecuteChanged();

        if (HasMessage)
        {
            Message = string.Empty;
        }
    }

    /// <summary>Drops what is typed, unless an unlock is trying it.</summary>
    internal void ClearTyped()
    {
        if (!_disposed && !Busy && _master.Length > 0)
        {
            ResetPassword();
        }
    }

    /// <summary>
    /// Zeroes the buffer and starts a fresh one.
    /// </summary>
    /// <remarks>
    /// Called on success and on every failure. A wrong password is the path people take most and
    /// the one that would be easiest to leave holding a password until the next keystroke.
    /// </remarks>
    private void ResetPassword()
    {
        _master.Dispose();
        _master = new SecretBuffer();
        OnPropertyChanged(nameof(MaskedLength));
        UnlockCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Zeroes both creation buffers and starts fresh ones.
    /// </summary>
    /// <remarks>
    /// Called after a create whatever it decided, and on cancel. Every path out of the create form
    /// runs through here, which is the only way neither field is left holding a master password.
    /// </remarks>
    private void ResetCreation()
    {
        CloseHandedDiscardAsk();
        _new.Dispose();
        _confirm.Dispose();
        _new = new SecretBuffer();
        _confirm = new SecretBuffer();
        RateNew();
        OnPropertyChanged(nameof(NewMaskedLength));
        OnPropertyChanged(nameof(ConfirmMaskedLength));
        CreateCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session.WaitingForTouch -= OnWaitingForTouch;
        _session.HolderLeft -= OnHolderLeft;
        Restore?.Dispose();
        Removal?.Dispose();
        ForgetUpgradeSecret();
        _master.Dispose();
        _new.Dispose();
        _confirm.Dispose();
    }
}
