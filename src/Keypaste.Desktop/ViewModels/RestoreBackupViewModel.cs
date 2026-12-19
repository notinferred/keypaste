using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.HardwareKeys;
using Keypaste.Desktop.Globalization;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One backup, as the restore panel lists it.</summary>
/// <remarks>The time comes from the backup's name, which is the only one a copy keeps.</remarks>
internal sealed class BackupRow(VaultBackup backup, bool isDamaged, TimeZoneInfo zone)
{
    internal VaultBackup Backup { get; } = backup;

    internal string Taken { get; } =
        PersonTime.Moment(TimeZoneInfo.ConvertTime(backup.TakenAt, zone));

    /// <summary>The row as the backup pop-up names it.</summary>
    internal string Label => $"Backup from {Taken}";

    /// <summary>Whether the file has no KDBX header, which needs no password to find out.</summary>
    internal bool IsDamaged { get; } = isDamaged;

    /// <summary>The row's name for a screen reader, which reads a list item by its content's text.</summary>
    public override string ToString() => IsDamaged ? $"{Label}, damaged" : Label;
}

/// <summary>
/// Restoring a whole-vault backup from the locked screen: which copy, the password it was made
/// under, what it holds, and a confirmation before the vault is replaced.
/// </summary>
/// <remarks>
/// <para>
/// Every byte moves inside <see cref="VaultBackups"/>. This chooses, asks and reports.
/// </para>
/// <para>
/// <b>This object owns the backup's password</b>, for <see cref="UnlockViewModel"/>'s reason, and
/// holds it from the check until the restore so the restored vault opens without asking twice. That
/// is a correct master password one click from an unlocked vault, so it does not wait indefinitely:
/// cancelling, choosing another copy, any outcome, a minimize and a spell of idleness each zero it.
/// </para>
/// <para>
/// What the check shows is counts and the backup's own time. No entry name and no value reaches this
/// screen, which is still the locked one.
/// </para>
/// </remarks>
internal sealed partial class RestoreBackupViewModel : ObservableObject, IDisposable
{
    internal const string PasswordNote =
        "A backup opens with the master password it was made under, which may be an earlier one. " +
        "Nothing recovers a password nobody remembers.";

    internal const string OtherPrograms =
        "Close anything else that has this vault open first, KeePassXC included: it keeps its own copy and will not notice the change.";

    private const string _refused = "Wrong password, or the backup is damaged.";

    private const string _damaged = "That copy is damaged, so it can't be restored.";

    private const string _refusedWithKeyfile = "That password and key file don't open this backup, or the backup is damaged.";

    private const string _expired = "That was left waiting a while, so the password was cleared. Nothing was changed. Type it again.";

    private readonly string _vaultPath;
    private readonly TimeProvider _clock;
    private readonly Func<TimeSpan> _idleTimeout;
    private readonly Action<Action> _post;
    private readonly Func<VaultBackupSummary, VaultRestoreReport> _restore;
    private readonly Func<VaultRestoreReport, SecretBuffer, string?, Task> _restored;
    private readonly Func<Task<string?>> _pickKeyfile;
    private readonly Func<HardwareKey>? _newHardwareKey;
    private readonly Func<SecretBuffer, Task<PasteOutcome>>? _paste;

    private SecretBuffer _password = new();
    private ITimer? _expiry;
    private BackupRow? _selected;
    private bool _disposed;

    internal RestoreBackupViewModel(
        string vaultPath,
        TimeProvider clock,
        Func<TimeSpan> idleTimeout,
        Action<Action> post,
        Func<VaultBackupSummary, VaultRestoreReport> restore,
        Func<VaultRestoreReport, SecretBuffer, string?, Task> restored,
        string? keyfilePath,
        Func<Task<string?>> pickKeyfile,
        Func<HardwareKey>? newHardwareKey = null,
        Func<SecretBuffer, Task<PasteOutcome>>? paste = null)
    {
        _vaultPath = vaultPath;
        _clock = clock;
        _idleTimeout = idleTimeout;
        _post = post;
        _restore = restore;
        _restored = restored;
        _pickKeyfile = pickKeyfile;
        _newHardwareKey = newHardwareKey;
        _paste = paste;

        ConfirmCommand = new AsyncRelayCommand(ConfirmAsync, () => IsConfirming && !Busy);
        CancelCommand = new RelayCommand(() => Forget(string.Empty), () => IsConfirming && !Busy);
        ChooseKeyfileCommand = new AsyncRelayCommand(ChooseKeyfileAsync, () => IsChoosing && !Busy);
        ClearKeyfileCommand = new RelayCommand(() => SetKeyfile(null), () => IsChoosing && !Busy && KeyfilePath is not null);
        KeyfilePath = keyfilePath;

        Rows = [.. VaultBackups.List(vaultPath).Select(backup => new BackupRow(backup, !KdbxHeader.IsVaultFile(backup.Path), clock.LocalTimeZone))];
        _selected = Rows.FirstOrDefault(row => !row.IsDamaged);
    }

    internal IReadOnlyList<BackupRow> Rows { get; private set; }

    internal AsyncRelayCommand ConfirmCommand { get; }

    /// <summary>Leaves the confirmation without restoring, and forgets the password.</summary>
    internal RelayCommand CancelCommand { get; }

    /// <summary>Asks for the keyfile the backup was made under.</summary>
    internal AsyncRelayCommand ChooseKeyfileCommand { get; }

    /// <summary>Checks the backup with no keyfile.</summary>
    internal RelayCommand ClearKeyfileCommand { get; }

    /// <summary>
    /// The keyfile the backup was made under, starting as the one the unlock screen had chosen. A copy
    /// keeps the factors the vault had when it was taken, so after an access change it is the old one.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyfileName), nameof(HasKeyfile), nameof(KeyfileFolder))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(ClearKeyfileCommand))]
    internal partial string? KeyfilePath { get; private set; }

    internal string KeyfileName => KeyfilePath is null ? string.Empty : Path.GetFileName(KeyfilePath);

    internal bool HasKeyfile => KeyfilePath is not null;

    /// <summary>The key file's folder, the home folder written as ~, muted after its name.</summary>
    internal string KeyfileFolder => KeyfilePath is { } path && Path.GetDirectoryName(path) is { } folder ? UnlockViewModel.HomeShort(folder) : string.Empty;

    /// <summary>Whether the check asks the YubiKey the unlock screen had chosen, as a copy made under one needs.</summary>
    internal bool UsesHardwareKey => _newHardwareKey is not null;

    internal BackupRow? Selected
    {
        get => _selected;
        set
        {
            // A damaged copy is never chosen, however it is picked, the arrow keys on the closed list included: the choice stays, and the form says why.
            if (value is { IsDamaged: true })
            {
                Message = _damaged;
                _post(ShowKeptChoice);
                return;
            }

            if (SetProperty(ref _selected, value))
            {
                CheckCommand.NotifyCanExecuteChanged();
                // Moving the selection abandons a check made of a different copy.
                Forget(string.Empty);
            }
        }
    }

    internal int MaskedLength => _password.Length;

    // Puts the list back on the copy kept, once its own change has ended: a binding passes on only a value that differs from the last it read,
    // and that was the kept copy, so the list hears none first.
    private void ShowKeptChoice()
    {
        var kept = _selected;
        _selected = null;
        OnPropertyChanged(nameof(Selected));
        _selected = kept;
        OnPropertyChanged(nameof(Selected));
    }

    /// <summary>What the password's eye shows: what was typed, read only while shown.</summary>
    internal TypedReveal Revealed => _revealed ??= new(this, nameof(MaskedLength), () => _password);

    private TypedReveal? _revealed;

    internal bool IsChoosing => Validated is null;

    internal bool IsConfirming => Validated is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(ConfirmCommand), nameof(CancelCommand), nameof(ChooseKeyfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearKeyfileCommand))]
    internal partial bool Busy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage), nameof(IsError), nameof(HasNote))]
    internal partial string Message { get; private set; } = string.Empty;

    internal bool HasMessage => Message.Length > 0;

    /// <summary>Whether <see cref="Message"/> is a refusal, drawn in red under the password; only the idle note is not.</summary>
    internal bool IsError => HasMessage && !string.Equals(Message, _expired, StringComparison.Ordinal);

    internal bool HasNote => HasMessage && !IsError;

    internal string Taken => Validated is { } summary
        ? $"Backup taken {PersonTime.Moment(Local(summary.Backup.TakenAt))}."
        : string.Empty;

    internal string Holds => Validated is { } summary
        ? $"It holds {Count(summary.Entries, "item", "items")} and {Count(summary.EnvProjects, "project", "projects")}."
        : string.Empty;

    internal string Replaces => Validated switch
    {
        null => string.Empty,
        { Replaces: null } => "There is no file at the vault's path now, so nothing is replaced.",
        { Replaces: { } facts } =>
            $"It replaces {DisplayTextSanitizer.Sanitize(Path.GetFileName(facts.Path)).Text}, {Size(facts.Length)}, last written " +
            $"{PersonTime.Moment(Local(facts.ModifiedAt))}" +
            (KdbxHeader.IsVaultFile(facts.Path) ? "." : ", which is not readable as a vault.") +
            " That file is kept as a backup first.",
    };

    // The replaced file by when it was written: today's by its time alone.
    private string Written(DateTimeOffset at) =>
        at.Date == Local(_clock.GetUtcNow()).Date ? $"Today’s file, {PersonTime.Clock(at)}" : $"The file from {PersonTime.Moment(at)}";

    // A time in the person's zone, as this computer's clock gives it.
    private DateTimeOffset Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, _clock.LocalTimeZone);

    /// <summary>The confirmation's Taken row: when the backup was taken.</summary>
    internal string TakenAt => Validated is { } summary ? PersonTime.Moment(Local(summary.Backup.TakenAt)) : string.Empty;

    /// <summary>The confirmation's Holds row: how many items and projects the backup holds.</summary>
    internal string HoldsCount => Validated is { } summary
        ? $"{Count(summary.Entries, "item", "items")} and {Count(summary.EnvProjects, "project", "projects")}"
        : string.Empty;

    /// <summary>The confirmation's Replaces row: the file now at the vault's path, which is kept as a backup first.</summary>
    internal string ReplacesFile => Validated switch
    {
        null => string.Empty,
        { Replaces: null } => "Nothing, no file is there now",
        { Replaces: { } facts } =>
            Written(Local(facts.ModifiedAt)) +
            (KdbxHeader.IsVaultFile(facts.Path) ? string.Empty : ", not readable as a vault") + " · kept as a backup",
    };

#pragma warning disable CA1822
    internal string Note => PasswordNote;

    internal string Warning => OtherPrograms;

    /// <summary>The confirmation's one warning, short.</summary>
    internal string CloseOthersFirst => "Close KeePassXC and any other app using this vault first.";
#pragma warning restore CA1822

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoosing), nameof(IsConfirming), nameof(Taken), nameof(Holds), nameof(Replaces), nameof(TakenAt), nameof(HoldsCount), nameof(ReplacesFile))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(ChooseKeyfileCommand), nameof(ClearKeyfileCommand), nameof(ConfirmCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private partial VaultBackupSummary? Validated { get; set; }

    private bool CanCheck =>
        !Busy && IsChoosing && _selected is { IsDamaged: false }
        && (_password.Length > 0 || KeyfilePath is not null || _newHardwareKey is not null);

    /// <summary>Where the backup's password is typed, behind its field's caret.</summary>
    internal FormSecret PasswordInput => _passwordInput ??= new(() => _password, Edit, PasteIntoAsync, () => Revealed);

    private FormSecret? _passwordInput;

    internal void Type(char c) => PasswordInput.Type(c);

    internal void Backspace() => PasswordInput.Backspace();

    internal void ClearPassword() => PasswordInput.Clear();

    /// <summary>Appends what is on the clipboard to the backup's password, as the unlock field does.</summary>
    internal Task PasteAsync() => PasswordInput.Paste();

    /// <summary>Reads the clipboard into a buffer of the paste's own and hands it over once the clipboard has answered.</summary>
    private async Task PasteIntoAsync(Action<SecretBuffer> append)
    {
        if (_disposed || Busy || _paste is null)
        {
            return;
        }

        using var pasted = new SecretBuffer();
        var outcome = await _paste(pasted).ConfigureAwait(true);

        if (outcome == PasteOutcome.Pasted)
        {
            append(pasted);
        }
        else if (!_disposed)
        {
            Message = SecretField.NoteFor(outcome);
        }
    }

    /// <summary>Drops a pending restore without a word, as a minimize does.</summary>
    internal void CancelPending()
    {
        if (!_disposed && !Busy)
        {
            Forget(string.Empty);
        }
    }

    /// <summary>Opens the selected backup and, if it opens, shows what restoring it would do.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    internal async Task CheckAsync()
    {
        if (_disposed || !CanCheck || _selected is not { } row)
        {
            return;
        }

        Busy = true;
        Message = string.Empty;

        try
        {
            // Off the UI thread: Argon2 takes a good fraction of a second, as it does when unlocking.
            var keyfile = KeyfilePath;
            using var hardwareKey = _newHardwareKey?.Invoke();
            Validated = await Task.Run(() => VaultBackups.Inspect(_vaultPath, row.Backup, _password.Value, keyfile, hardwareKey))
                .ConfigureAwait(true);

            Arm();
        }
        catch (InvalidMasterPasswordException)
        {
            Forget(KeyfilePath is null ? _refused : _refusedWithKeyfile);
        }
        catch (VaultException e)
        {
            Forget(e.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Replaces the vault with the checked backup, then hands over the password that opens it.</summary>
    internal async Task ConfirmAsync()
    {
        if (_disposed || Busy || Validated is not { } validated)
        {
            return;
        }

        Busy = true;
        _expiry?.Dispose();
        _expiry = null;

        try
        {
            var report = await Task.Run(() => _restore(validated)).ConfigureAwait(true);
            await _restored(report, _password, KeyfilePath).ConfigureAwait(true);
            Forget(string.Empty);
        }
        catch (VaultChangedOnDiskException)
        {
            Forget("The vault file changed while the backup was being restored, so it was left alone. Nothing was replaced. Try again.");
        }
        catch (VaultException e)
        {
            Forget($"{e.Message} Nothing was replaced. Try again.");
        }
        finally
        {
            Busy = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Forget(string.Empty);
        _disposed = true;
        _password.Dispose();
        Selected = null;
        Rows = [];
        OnPropertyChanged(nameof(Rows));
    }

    private async Task ChooseKeyfileAsync()
    {
        if (_disposed || await _pickKeyfile().ConfigureAwait(true) is not { } picked)
        {
            return;
        }

        var full = Path.GetFullPath(picked);
        var inspection = VaultKeyfile.Inspect(full);

        if (!inspection.Accepted)
        {
            Message = UnlockViewModel.ExplainKeyfile(inspection.Outcome);
            return;
        }

        SetKeyfile(full);
    }

    private void SetKeyfile(string? keyfile)
    {
        if (_disposed || Busy || IsConfirming)
        {
            return;
        }

        KeyfilePath = keyfile;
        Message = string.Empty;
    }

    private void Edit(Action edit)
    {
        if (_disposed || Busy || IsConfirming)
        {
            return;
        }

        edit();
        Arm();
        OnPropertyChanged(nameof(MaskedLength));
        CheckCommand.NotifyCanExecuteChanged();

        if (HasMessage)
        {
            Message = string.Empty;
        }
    }

    /// <summary>Zeroes the password and drops the check, on every way out of a pending restore.</summary>
    private void Forget(string message)
    {
        if (_disposed)
        {
            return;
        }

        _expiry?.Dispose();
        _expiry = null;
        Validated = null;
        _password.Dispose();
        _password = new SecretBuffer();
        Message = message;
        OnPropertyChanged(nameof(MaskedLength));
        CheckCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Starts the idle deadline again, measured on the clock the session locks by.</summary>
    private void Arm()
    {
        _expiry?.Dispose();
        _expiry = _clock.CreateTimer(_ => _post(Expire), null, _idleTimeout(), Timeout.InfiniteTimeSpan);
    }

    private void Expire()
    {
        if (!_disposed && !Busy && (Validated is not null || _password.Length > 0))
        {
            Forget(_expired);
        }
    }

    private static string Count(int count, string one, string many) =>
        string.Create(CultureInfo.CurrentCulture, $"{count} {(count == 1 ? one : many)}");

    private static string Size(long bytes) => bytes < 1024
        ? string.Create(CultureInfo.CurrentCulture, $"{bytes} bytes")
        : string.Create(CultureInfo.CurrentCulture, $"{bytes / 1024.0:0.#} KB");
}
