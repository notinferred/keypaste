using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>
/// Changing what unlocks the open vault: its master password, its keyfile, its YubiKey, or several,
/// behind the current password and a confirmation that says what the change costs the backups.
/// </summary>
/// <remarks>
/// <para>
/// Every rule is <see cref="Vault.ChangeAccess(VaultAccessChange, ReadOnlySpan{char}, ReadOnlySpan{char})"/>'s
/// and every byte moves in the session. This asks, confirms and reports.
/// </para>
/// <para>
/// <b>This object owns three master-password buffers</b>, for <see cref="UnlockViewModel"/>'s
/// reason, and zeroes all three on every outcome, on cancel and on disposal. It needs no expiry of
/// its own: the form lives in the unlocked shell, so idleness locks the session and the lock
/// disposes this.
/// </para>
/// </remarks>
internal sealed partial class VaultAccessViewModel : ObservableObject, IDisposable
{
    private readonly AppVaultSession _session;
    private readonly string? _home;
    private readonly IVaultFilePicker? _picker;
    private readonly Func<SecretBuffer, Task<PasteOutcome>>? _paste;

    private SecretBuffer _current = new();
    private SecretBuffer _new = new();
    private SecretBuffer _confirm = new();
    private bool _setPassword;
    private bool _createdKeyfile;
    private bool _disposed;

    internal VaultAccessViewModel(AppVaultSession session, string? home, IVaultFilePicker? picker, Func<SecretBuffer, Task<PasteOutcome>>? paste = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        _session = session;
        _home = home;
        _picker = picker;
        _paste = paste;

        session.Changes.Follow(ChangeMethodCommand);
        ConfirmCommand = new AsyncRelayCommand(ChangeAsync, () => IsConfirming && !Busy);
        CancelCommand = new RelayCommand(BackToForm, () => IsConfirming && !Busy);
        ChooseKeyfileCommand = new AsyncRelayCommand(ChooseKeyfileAsync, () => IsEditing && _picker is not null);
        CreateKeyfileCommand = new AsyncRelayCommand(CreateKeyfileAsync, () => IsEditing && _picker is not null);
    }

    /// <summary>Makes the change.</summary>
    internal AsyncRelayCommand ConfirmCommand { get; }

    /// <summary>Leaves the confirmation, forgetting every password typed.</summary>
    internal RelayCommand CancelCommand { get; }

    /// <summary>Asks for the keyfile to attach.</summary>
    internal AsyncRelayCommand ChooseKeyfileCommand { get; }

    /// <summary>Makes a new keyfile where the person chooses, to attach.</summary>
    internal AsyncRelayCommand CreateKeyfileCommand { get; }

    /// <summary>What unlocks the vault now, read from the vault each time.</summary>
    internal string Factors => Now is { } now ? $"This vault {Opens(now)}" : string.Empty;

    /// <summary>The key file's pop-up: keep it, add or replace one, or stop using it.</summary>
    internal IReadOnlyList<AccessChangeChoice> KeyfileChanges =>
        HasKeyfile
            ? [new(KeyfileChoice.Keep, Strings.KeepAsItIs), new(KeyfileChoice.Attach, AttachLabel), new(KeyfileChoice.Remove, Strings.StopUsingAKeyFile)]
            : [new(KeyfileChoice.Keep, Strings.KeepAsItIs), new(KeyfileChoice.Attach, AttachLabel)];

    internal AccessChangeChoice? KeyfileChange
    {
        get => KeyfileChanges.FirstOrDefault(choice => choice.Choice == Keyfile);
        set
        {
            if (value is not null)
            {
                Choose(true, value.Choice);
            }
        }
    }

    /// <summary>The YubiKey's pop-up: keep it, add one or use another slot, or stop using it.</summary>
    internal IReadOnlyList<AccessChangeChoice> HardwareKeyChanges =>
        HasHardwareKey
            ? [new(KeyfileChoice.Keep, Strings.KeepAsItIs), new(KeyfileChoice.Attach, AttachHardwareKeyLabel), new(KeyfileChoice.Remove, Strings.StopUsingTheYubiKey)]
            : [new(KeyfileChoice.Keep, Strings.KeepAsItIs), new(KeyfileChoice.Attach, AttachHardwareKeyLabel)];

    internal AccessChangeChoice? HardwareKeyChange
    {
        get => HardwareKeyChanges.FirstOrDefault(choice => choice.Choice == HardwareKey);
        set
        {
            if (value is not null)
            {
                ChooseHardwareKey(true, value.Choice);
            }
        }
    }

    /// <summary>Whether the open vault has a keyfile, so that removing one is offered.</summary>
    internal bool HasKeyfile => Now?.Keyfile is not null;

    internal string AttachLabel => HasKeyfile ? "Use a different key file" : "Add a key file";

    /// <summary>What leaving would lose: a password typed or a keyfile chosen, or null.</summary>
    internal string? UnsavedDraft =>
        _current.Length > 0 || _new.Length > 0 || _confirm.Length > 0 || NewKeyfilePath is not null
            ? "this change to the vault's access"
            : null;

    internal int CurrentMaskedLength => _current.Length;

    internal int NewMaskedLength => _new.Length;

    internal int ConfirmMaskedLength => _confirm.Length;

    /// <summary>What the current master password's eye shows: what was typed, read only while shown.</summary>
    internal TypedReveal CurrentRevealed => _currentRevealed ??= new(this, nameof(CurrentMaskedLength), () => _current);

    /// <summary>What the new master password's eye shows.</summary>
    internal TypedReveal NewRevealed => _newRevealed ??= new(this, nameof(NewMaskedLength), () => _new);

    /// <summary>What the confirmation's eye shows.</summary>
    internal TypedReveal ConfirmRevealed => _confirmRevealed ??= new(this, nameof(ConfirmMaskedLength), () => _confirm);

    private TypedReveal? _currentRevealed;
    private TypedReveal? _newRevealed;
    private TypedReveal? _confirmRevealed;

    /// <summary>Whether the form, rather than the confirmation, is showing.</summary>
    internal bool IsEditing => !IsConfirming && !Busy;

    /// <summary>Whether the form that changes what unlocks the vault is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsForm))]
    internal partial bool IsFormOpen { get; private set; }

    /// <summary>The method whose form is open in place under Unlock methods, or null while none is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangesPassword), nameof(ChangesKeyfile), nameof(ChangesHardwareKey))]
    internal partial UnlockMethod? FormMethod { get; private set; }

    internal bool ChangesPassword => FormMethod == UnlockMethod.Password;

    internal bool ChangesKeyfile => FormMethod == UnlockMethod.KeyFile;

    internal bool ChangesHardwareKey => FormMethod == UnlockMethod.HardwareKey;

    /// <summary>The master password's state in its row: needed at every unlock, or not used.</summary>
    internal string PasswordState => Now?.Password == true ? Strings.Always : Strings.Off;

    /// <summary>The master password row's button: Add… while the vault has none, Change… once it has one.</summary>
    internal string PasswordAction => Now is { Password: false } ? Strings.AddEllipsis : Strings.ChangeEllipsis;

    /// <summary>What a screen reader calls that button, whose own word is the same in every row.</summary>
    internal string PasswordActionName => Now is { Password: false } ? Strings.AddAMasterPassword : Strings.ChangeTheMasterPassword;

    /// <summary>The key file's state in its row: off, or the file's name.</summary>
    internal string KeyfileState => Now?.Keyfile is { } keyfile ? Path.GetFileName(keyfile) : Strings.Off;

    internal bool KeyfileIsOn => Now?.Keyfile is not null;

    /// <summary>The key file row's button: Add… while the vault has none, Change… once it has one.</summary>
    internal string KeyfileAction => KeyfileIsOn ? Strings.ChangeEllipsis : Strings.AddEllipsis;

    internal string KeyfileActionName => KeyfileIsOn ? Strings.ChangeTheKeyFile : Strings.AddAKeyFile;

    /// <summary>The hardware key row's button: Add… while the vault needs none, Change… once it needs one.</summary>
    internal string HardwareKeyAction => HasHardwareKey ? Strings.ChangeEllipsis : Strings.AddEllipsis;

    internal string HardwareKeyActionName => HasHardwareKey ? Strings.ChangeTheYubiKey : Strings.AddAYubiKey;

    /// <summary>The YubiKey's state in its row: off, or the slot it answers from.</summary>
    internal string HardwareKeyState => Now?.Slot is { } slot ? UseText.YubiKeySlot(slot) : Strings.Off;

    /// <summary>Whether the YubiKey's row shows: this build reaches hardware keys, or the vault already needs one.</summary>
    internal bool ShowsHardwareKeyRow => OffersHardwareKey || HasHardwareKey;

    /// <summary>Whether the Windows Hello or Touch ID row shows: this computer offers a quick unlock.</summary>
    internal bool ShowsQuickUnlockRow => _session.QuickUnlock is not null;

    /// <summary>The quick unlock's name, its row's label: Windows Hello or Touch ID.</summary>
    internal string QuickUnlockName => _session.QuickUnlock?.Name ?? string.Empty;

    /// <summary>The quick unlock's state in its row: on or off for this vault on this computer.</summary>
    internal string QuickUnlockState => QuickUnlockOn ? Strings.On : Strings.Off;

    /// <summary>Whether this computer unlocks the vault with Touch ID or Windows Hello: the row's switch.</summary>
    internal bool QuickUnlockOn => _session.UsesQuickUnlock;

    /// <summary>Turns the quick unlock off for this vault, or on once the person answers it.</summary>
    [RelayCommand]
    private async Task ChangeQuickUnlockAsync()
    {
        if (Busy || IsConfirming || _session.QuickUnlock is null)
        {
            return;
        }

        if (_session.UsesQuickUnlock)
        {
            if (!_session.StopQuickUnlock())
            {
                Toast?.Invoke(UseText.NotTurnedOff(QuickUnlockName), ToastTone.Warning);
            }
        }
        else
        {
            Busy = true;

            try
            {
                if (await Task.Run(_session.TurnOnQuickUnlock).ConfigureAwait(true) is not (QuickUnlockOutcome.Done or QuickUnlockOutcome.Cancelled))
                {
                    Toast?.Invoke(UseText.NotTurnedOn(QuickUnlockName), ToastTone.Warning);
                }
            }
            finally
            {
                Busy = false;
            }
        }

        OnPropertyChanged(nameof(QuickUnlockState));
        OnPropertyChanged(nameof(QuickUnlockOn));
    }

    private bool CanChange => _session.Changes.Allowed;

    /// <summary>Opens one method's form in place, the change it starts already chosen: a new password, or a key file or YubiKey added where none is.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private void ChangeMethod(UnlockMethod method)
    {
        if (Busy || IsConfirming)
        {
            return;
        }

        Forget();
        FormMethod = method;
        IsFormOpen = true;
        StartChange();
    }

    /// <summary>Leaves the confirmation for the form, its passwords forgotten and the change it starts chosen again.</summary>
    private void BackToForm()
    {
        Forget();
        StartChange();
    }

    private void StartChange()
    {
        switch (FormMethod)
        {
            case UnlockMethod.Password:
                SetPassword = true;
                break;
            case UnlockMethod.KeyFile:
                Choose(true, HasKeyfile ? KeyfileChoice.Keep : KeyfileChoice.Attach);
                break;
            case UnlockMethod.HardwareKey:
                ChooseHardwareKey(true, HasHardwareKey ? KeyfileChoice.Keep : KeyfileChoice.Attach);
                break;
        }
    }

    [RelayCommand]
    private void CloseForm()
    {
        if (IsEditing)
        {
            Forget();
            IsFormOpen = false;
            FormMethod = null;
        }
    }

    /// <summary>Whether the change is being made, when one line stands in place of the form and its confirmation.</summary>
    internal bool IsChanging => IsConfirming && Busy;

    /// <summary>Whether the form's box shows, for its fields or its confirmation.</summary>
    internal bool ShowsForm => IsFormOpen && !IsChanging;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(IsChanging), nameof(ShowsForm))]
    [NotifyPropertyChangedFor(nameof(BackupCost), nameof(SaysWhatOpens), nameof(ConfirmLabel), nameof(Summary))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand), nameof(CancelCommand), nameof(ReviewCommand), nameof(ChooseKeyfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(CreateKeyfileCommand))]
    internal partial bool IsConfirming { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(IsChanging), nameof(ShowsForm))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand), nameof(CancelCommand), nameof(ReviewCommand), nameof(ChooseKeyfileCommand))]
    [NotifyCanExecuteChangedFor(nameof(CreateKeyfileCommand))]
    internal partial bool Busy { get; private set; }

    /// <summary>Whether the change sets a new master password.</summary>
    internal bool SetPassword
    {
        get => _setPassword;
        set
        {
            if (IsEditing && SetProperty(ref _setPassword, value))
            {
                OnPropertyChanged(nameof(Summary));
                ReviewCommand.NotifyCanExecuteChanged();

                if (!value)
                {
                    ResetNew();
                }
            }
        }
    }

    internal bool KeepKeyfile
    {
        get => Keyfile == KeyfileChoice.Keep;
        set => Choose(value, KeyfileChoice.Keep);
    }

    internal bool AttachKeyfile
    {
        get => Keyfile == KeyfileChoice.Attach;
        set => Choose(value, KeyfileChoice.Attach);
    }

    internal bool RemoveKeyfile
    {
        get => Keyfile == KeyfileChoice.Remove;
        set => Choose(value, KeyfileChoice.Remove);
    }

    /// <summary>Whether this build reaches hardware keys, so a YubiKey can be added.</summary>
    internal bool OffersHardwareKey => _session.HardwareKeys is not null;

    /// <summary>Whether the open vault needs a YubiKey, so that removing one is offered.</summary>
    internal bool HasHardwareKey => Now?.Slot is not null;

    internal string AttachHardwareKeyLabel => HasHardwareKey ? "Use a different YubiKey slot" : "Add a YubiKey";

    internal bool AttachHardwareKey
    {
        get => HardwareKey == KeyfileChoice.Attach;
        set => ChooseHardwareKey(value, KeyfileChoice.Attach);
    }

    internal bool RemoveHardwareKey
    {
        get => HardwareKey == KeyfileChoice.Remove;
        set => ChooseHardwareKey(value, KeyfileChoice.Remove);
    }

    /// <summary>Whether the YubiKey to add answers from slot 1.</summary>
    internal bool NewSlotOne
    {
        get => NewSlot == 1;
        set => ChooseSlot(value, 1);
    }

    /// <summary>Whether the YubiKey to add answers from slot 2.</summary>
    internal bool NewSlotTwo
    {
        get => NewSlot == 2;
        set => ChooseSlot(value, 2);
    }

    /// <summary>
    /// What adding a YubiKey costs, said before the change: a lost key locks the vault, only a spare
    /// programmed with the same secret opens it too, and every save asks the key.
    /// </summary>
    internal string HardwareKeyWarning => HardwareKey switch
    {
        KeyfileChoice.Attach =>
            "If this YubiKey is lost or broken, the vault cannot be opened: not by keypaste, not by KeePassXC, and not from any " +
            "backup made after this change. The only way back in is a second YubiKey programmed with the same secret in the same slot, " +
            "which you make with YubiKey Manager before you need it; keypaste cannot copy a secret out of a key. " +
            "Every save asks the key again, so a slot that needs a touch is touched on every save.",
        KeyfileChoice.Remove => "Afterwards the vault opens without the YubiKey. Backups already kept still need it.",
        _ => string.Empty,
    };

    internal bool HasHardwareKeyWarning => HardwareKeyWarning.Length > 0;

    /// <summary>The keyfile to attach, once one has been chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewKeyfileName), nameof(Summary), nameof(KeyfileWarning), nameof(HasKeyfileWarning))]
    [NotifyCanExecuteChangedFor(nameof(ReviewCommand))]
    internal partial string? NewKeyfilePath { get; private set; }

    internal string NewKeyfileName => NewKeyfilePath is null ? string.Empty : Path.GetFileName(NewKeyfilePath);

    /// <summary>What the confirmation says the change will do.</summary>
    internal string Summary
    {
        get
        {
            if (Now is not { } now)
            {
                return string.Empty;
            }

            var keyfileAfter = Keyfile switch
            {
                KeyfileChoice.Attach => NewKeyfilePath,
                KeyfileChoice.Remove => null,
                _ => now.Keyfile,
            };

            int? slotAfter = HardwareKey switch
            {
                KeyfileChoice.Attach => NewSlot,
                KeyfileChoice.Remove => null,
                _ => now.Slot,
            };

            return $"Afterwards the vault {Opens((_setPassword || now.Password, keyfileAfter, slotAfter))}";
        }
    }

    /// <summary>What the copies already taken still open with: everything the vault opens with now, whichever part of it changes.</summary>
    internal string BackupCost
    {
        get
        {
            if (Now is not { } now)
            {
                return string.Empty;
            }

            List<string> factors = [];

            if (now.Password)
            {
                factors.Add(now.Keyfile is null && now.Slot is null ? Strings.MasterPasswordFactor : Strings.PasswordFactor);
            }

            if (now.Keyfile is not null)
            {
                factors.Add(Strings.KeyFileFactor);
            }

            if (now.Slot is not null)
            {
                factors.Add(Strings.YubiKey);
            }

            var replaces = (now.Password && _setPassword) || (now.Keyfile is not null && Keyfile != KeyfileChoice.Keep) || (now.Slot is not null && HardwareKey != KeyfileChoice.Keep);
            return UseText.BackupsStillOpen(factors, alone: !replaces);
        }
    }

    /// <summary>Whether <see cref="Summary"/> shows: a new password alone changes nothing about what the vault asks for.</summary>
    internal bool SaysWhatOpens => Now is not { Password: true } || !SetPassword || Keyfile != KeyfileChoice.Keep || HardwareKey != KeyfileChoice.Keep;

    /// <summary>The button that makes the change, named by it.</summary>
    internal string ConfirmLabel => (_setPassword, Keyfile, HardwareKey) switch
    {
        (true, KeyfileChoice.Keep, KeyfileChoice.Keep) => Now is { Password: false } ? Strings.AddMasterPassword : Strings.ChangeMasterPassword,
        (false, KeyfileChoice.Attach, KeyfileChoice.Keep) => HasKeyfile ? Strings.ChangeKeyFile : Strings.AddKeyFile,
        (false, KeyfileChoice.Remove, KeyfileChoice.Keep) => Strings.RemoveKeyFile,
        (false, KeyfileChoice.Keep, KeyfileChoice.Attach) => HasHardwareKey ? Strings.ChangeYubiKey : Strings.AddYubiKey,
        (false, KeyfileChoice.Keep, KeyfileChoice.Remove) => Strings.RemoveYubiKey,
        _ => Strings.ChangeAccess,
    };

    /// <summary>Shown when a keyfile is being attached.</summary>
    internal string KeyfileWarning => Keyfile == KeyfileChoice.Attach && NewKeyfilePath is { } keyfile
        ? _createdKeyfile && _session.VaultPath is { } vault
            ? UnlockViewModel.CreatedKeyfileNote(keyfile, vault)
            : $"Keep a copy of {NewKeyfileName} somewhere other than beside the vault. Losing it locks the vault, and nothing recovers it."
        : string.Empty;

    internal bool HasKeyfileWarning => KeyfileWarning.Length > 0;

    /// <summary>Why the key file or paste just chosen in the open form can't be used, said under the form; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    internal partial string Message { get; private set; } = string.Empty;

    /// <summary>Where what a change came to, or a key file written, is said: the window's floating notice.</summary>
    internal Action<string, ToastTone>? Toast { get; init; }

    internal bool HasMessage => Message.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepKeyfile), nameof(AttachKeyfile), nameof(RemoveKeyfile), nameof(Summary), nameof(KeyfileWarning))]
    [NotifyPropertyChangedFor(nameof(HasKeyfileWarning), nameof(KeyfileChange))]
    [NotifyCanExecuteChangedFor(nameof(ReviewCommand))]
    private partial KeyfileChoice Keyfile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AttachHardwareKey), nameof(RemoveHardwareKey), nameof(HardwareKeyWarning))]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(HasHardwareKeyWarning), nameof(HardwareKeyChange))]
    [NotifyCanExecuteChangedFor(nameof(ReviewCommand))]
    private partial KeyfileChoice HardwareKey { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewSlotOne), nameof(NewSlotTwo), nameof(Summary))]
    private partial int NewSlot { get; set; } = 2;

    /// <summary>The open vault's factors, or null once it has locked.</summary>
    private (bool Password, string? Keyfile, int? Slot)? Now
    {
        get
        {
            try
            {
                using var read = _session.Read();
                return read.Vault is { } vault ? (vault.HasPassword, vault.KeyfilePath, vault.HardwareKey?.Slot) : null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }
    }

    private bool CanReview =>
        IsEditing
        && (_setPassword || Keyfile != KeyfileChoice.Keep || HardwareKey != KeyfileChoice.Keep)
        && (Keyfile != KeyfileChoice.Attach || NewKeyfilePath is not null)
        && (!_setPassword || _new.Length > 0)
        && (_current.Length > 0 || Now is { Password: false });

    /// <summary>Where the current master password is typed, behind its field's caret.</summary>
    internal FormSecret CurrentInput => _currentInput ??= new(() => _current, Edit, PasteIntoAsync, () => CurrentRevealed);

    /// <summary>Where the new master password is typed.</summary>
    internal FormSecret NewInput => _newInput ??= new(() => _new, Edit, PasteIntoAsync, () => NewRevealed);

    /// <summary>Where the new master password is typed again.</summary>
    internal FormSecret ConfirmInput => _confirmInput ??= new(() => _confirm, Edit, PasteIntoAsync, () => ConfirmRevealed);

    private FormSecret? _currentInput;
    private FormSecret? _newInput;
    private FormSecret? _confirmInput;

    internal void TypeCurrent(char c) => CurrentInput.Type(c);

    internal void TypeNew(char c) => NewInput.Type(c);

    internal void TypeConfirm(char c) => ConfirmInput.Type(c);

    /// <summary>Reads the clipboard into a buffer of the paste's own, as the unlock screen does, and appends it only while the form is still being edited.</summary>
    private async Task PasteIntoAsync(Action<SecretBuffer> append)
    {
        if (_disposed || !IsEditing || _paste is null)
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

    /// <summary>
    /// Makes the change. <c>internal</c> for <see cref="UnlockViewModel.UnlockAsync"/>'s reason.
    /// </summary>
    internal async Task ChangeAsync()
    {
        if (_disposed || !IsConfirming || Busy)
        {
            return;
        }

        Busy = true;

        string message;
        var changed = false;
        try
        {
            // The session owns the key it attaches, and disposes it on every outcome but a change.
#pragma warning disable CA2000
            var change = new VaultAccessChange(
                _setPassword,
                Keyfile switch
                {
                    KeyfileChoice.Attach => AccessKeyfileChange.Attach,
                    KeyfileChoice.Remove => AccessKeyfileChange.Remove,
                    _ => AccessKeyfileChange.Keep,
                },
                Keyfile == KeyfileChoice.Attach ? NewKeyfilePath : null)
            {
                HardwareKeyChange = HardwareKey switch
                {
                    KeyfileChoice.Attach => AccessHardwareKeyChange.Attach,
                    KeyfileChoice.Remove => AccessHardwareKeyChange.Remove,
                    _ => AccessHardwareKeyChange.Keep,
                },
                HardwareKey = HardwareKey == KeyfileChoice.Attach ? _session.NewHardwareKey(NewSlot) : null,
            };
#pragma warning restore CA2000

            // Argon2 several times over: the check of the current password, the core's checks of
            // the new bytes, and the reopen. Off the UI thread, as unlocking is; a YubiKey being
            // added is asked by the save there, and touched once.
            var result = await Task.Run(() => _session.ChangeAccess(_current.Value, change, _new.Value, _confirm.Value))
                .ConfigureAwait(true);

            message = Explain(result);

            if (result.Outcome == AccessChangeOutcome.Changed)
            {
                changed = true;
                RememberKeyfile();
            }
        }
        catch (VaultChangedOnDiskException)
        {
            // Looked at as a refused save looks, so Reload is named only where the window offers it.
            message = await Task.Run(_session.Merge).ConfigureAwait(true) switch
            {
                { CantBeRead: { } why } => $"{Strings.NothingWasChanged} {why}",
                { Outcome: VaultMergeSaveOutcome.KeyRefused or VaultMergeSaveOutcome.Locked } => "The vault locked before the change was made. Nothing was changed. Unlock it, then try again.",
                { Merged: true } => "Another program saved this vault meanwhile, and keypaste has merged its save. Nothing else was changed. Try again.",
                _ when !_session.OffersReload => "Another program saved this vault, and keypaste hasn't taken that in yet, so nothing was changed. It tries again by itself. Then try again.",
                _ => "The vault file changed since it was unlocked, so nothing was changed. Reload to see what changed it, then try again.",
            };
        }
        catch (VaultException e)
        {
            message = e.Message;
        }
        catch (ObjectDisposedException)
        {
            message = "The vault locked before the change was made. Nothing was changed. Unlock it, then try again.";
        }
        finally
        {
            Busy = false;
        }

        Forget();
        IsFormOpen = false;
        FormMethod = null;

        // The form has closed, so what the change came to is a report: the floating notice says it.
        if (message.Length > 0)
        {
            Toast?.Invoke(message, changed ? ToastTone.Success : ToastTone.Warning);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _current.Dispose();
        _new.Dispose();
        _confirm.Dispose();
    }

    private static string Opens((bool Password, string? Keyfile, int? Slot) factors)
    {
        var withKey = factors.Slot is { } used ? Invariant($" and the YubiKey in slot {used}") : string.Empty;

        return factors switch
        {
            (true, { } keyfile, null) => $"opens with its master password and the key file {Path.GetFileName(keyfile)}.",
            (true, { } keyfile, _) => $"opens with its master password, the key file {Path.GetFileName(keyfile)}{withKey}.",
            (true, null, _) => $"opens with its master password{withKey}.",
            (false, { } keyfile, _) => $"opens with the key file {Path.GetFileName(keyfile)}{withKey}, and has no master password.",
            (false, null, { } slot) => Invariant($"opens with the YubiKey in slot {slot} alone, and has no master password."),
            _ => "has no factor keypaste can name.",
        };
    }

    /// <summary>Where a vault opened through a link keeps copies besides its own folder, which a person deleting them has to find too.</summary>
    private string OlderCopies => _session.VaultPath is { } path && VaultBackups.Directories(path).Skip(1).ToList() is { Count: > 0 } folders
        ? $" Older copies are also in {string.Join(" and in ", folders)}."
        : string.Empty;

    private string Explain(AccessChangeResult result) => result.Outcome switch
    {
        AccessChangeOutcome.Changed =>
            $"Changed. {Factors} The previous version is kept at {result.Result?.Kept?.Path}, and opens with the old password, key file and YubiKey.{OlderCopies}",
        AccessChangeOutcome.WrongCurrentSecret => "That isn't the vault's current password. Nothing was changed. Type it again.",
        AccessChangeOutcome.Locked => "The vault locked before the change was made. Nothing was changed. Unlock it, then try again.",
        AccessChangeOutcome.ChangedAndLocked => string.Empty,
        _ => result.Result?.Outcome switch
        {
            VaultAccessOutcome.NothingToChange => "Nothing would change.",
            VaultAccessOutcome.EmptyPassword => "A new master password can't be empty. Nothing was changed. Type one.",
            VaultAccessOutcome.PasswordsDoNotMatch => "Those two new passwords aren't the same. Nothing was changed. Type them again.",
            VaultAccessOutcome.WouldLeaveNoPassword when Keyfile == KeyfileChoice.Remove =>
                "This vault's key file is all that opens it, so it can go only if a master password is set in the same change. Nothing was changed.",
            VaultAccessOutcome.WouldLeaveNoPassword =>
                "This vault has no master password or key file, so its YubiKey can go only if a master password is set in the same change. Nothing was changed.",
            VaultAccessOutcome.NoKeyfileToRemove => "This vault has no key file to remove. Nothing was changed.",
            VaultAccessOutcome.NoHardwareKeyToRemove => "This vault has no YubiKey to remove. Nothing was changed.",
            VaultAccessOutcome.HardwareKeyNotFound =>
                Invariant($"No YubiKey with slot {NewSlot} programmed is plugged in. Plug it in, or program the slot for HMAC-SHA1 challenge-response in YubiKey Manager. Nothing was changed."),
            VaultAccessOutcome.KeyfileUnusable => $"{UnlockViewModel.ExplainKeyfile(result.Result.Keyfile.Outcome)} Nothing was changed.",
            VaultAccessOutcome.KeyfileIsFragile =>
                "keypaste won't attach that file: it would be keyed by its exact bytes, so one edit to it loses the vault. Choose a KeePass key file. Nothing was changed.",
            VaultAccessOutcome.KeyfileIsThisVault => "A vault can't be its own key file, or a copy of itself. Nothing was changed. Choose another file.",
            _ => "Nothing was changed. Try again.",
        },
    };

    /// <summary>Points the recent list at the keyfile and YubiKey slot the vault now needs, so the next unlock offers them.</summary>
    private void RememberKeyfile()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return;
        }

        var recent = KeypasteHome.RecentPath(_home);
        RecentVaults.Save(
            recent,
            RecentVaults.Remember(RecentVaults.Load(recent), vault.Path, DateTimeOffset.UtcNow, vault.KeyfilePath, vault.HardwareKey?.Slot));
    }

    private async Task ChooseKeyfileAsync()
    {
        if (_disposed || _picker is null || await _picker.PickKeyfileAsync().ConfigureAwait(true) is not { } picked)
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

        if (inspection.IsFragile)
        {
            Message = "keypaste won't attach that file: it would be keyed by its exact bytes, so one edit to it loses the vault. Choose a KeePass key file.";
            return;
        }

        _createdKeyfile = false;
        NewKeyfilePath = full;
        Keyfile = KeyfileChoice.Attach;
        Message = string.Empty;
    }

    /// <summary>Makes a new keyfile where the person chooses, written at once and only where nothing is, and chooses it to attach.</summary>
    private async Task CreateKeyfileAsync()
    {
        if (_disposed || _picker is null || _session.VaultPath is not { } vault)
        {
            return;
        }

        if (await _picker.PickNewKeyfileAsync(Path.GetFileNameWithoutExtension(vault) + ".keyx").ConfigureAwait(true) is not { } picked
            || _disposed || !IsEditing)
        {
            return;
        }

        var full = Path.GetFullPath(picked);
        var outcome = VaultKeyfile.Create(full, out _);

        if (outcome != KeyfileCreationOutcome.Created)
        {
            Message = UnlockViewModel.ExplainKeyfileCreation(outcome);
            return;
        }

        _createdKeyfile = true;
        NewKeyfilePath = full;
        Keyfile = KeyfileChoice.Attach;
        Message = string.Empty;
        Toast?.Invoke($"keypaste saved {Path.GetFileName(full)}. The vault needs it only once you change access.", ToastTone.Success);
    }

    private void Choose(bool selected, KeyfileChoice choice)
    {
        if (selected && IsEditing)
        {
            Keyfile = choice;
        }
    }

    private void ChooseHardwareKey(bool selected, KeyfileChoice choice)
    {
        if (selected && IsEditing)
        {
            HardwareKey = choice;
        }
    }

    private void ChooseSlot(bool selected, int slot)
    {
        if (selected && IsEditing)
        {
            NewSlot = slot;
        }
    }

    /// <summary>Shows the confirmation for the change the form describes.</summary>
    [RelayCommand(CanExecute = nameof(CanReview))]
    private void Review()
    {
        if (_disposed || !CanReview)
        {
            return;
        }

        IsConfirming = true;
        Message = string.Empty;
    }

    private void Edit(Action edit)
    {
        if (_disposed || !IsEditing)
        {
            return;
        }

        edit();
        OnPropertyChanged(nameof(CurrentMaskedLength));
        OnPropertyChanged(nameof(NewMaskedLength));
        OnPropertyChanged(nameof(ConfirmMaskedLength));
        ReviewCommand.NotifyCanExecuteChanged();

        if (HasMessage)
        {
            Message = string.Empty;
        }
    }

    /// <summary>Zeroes all three passwords and returns to the form, on every way out of a change.</summary>
    private void Forget()
    {
        if (_disposed)
        {
            return;
        }

        _current.Dispose();
        _current = new SecretBuffer();
        OnPropertyChanged(nameof(CurrentMaskedLength));
        ReviewCommand.NotifyCanExecuteChanged();
        ResetNew();
        IsConfirming = false;
        if (SetProperty(ref _setPassword, false, nameof(SetPassword)))
        {
            OnPropertyChanged(nameof(Summary));
            ReviewCommand.NotifyCanExecuteChanged();
        }

        Keyfile = KeyfileChoice.Keep;
        HardwareKey = KeyfileChoice.Keep;
        NewSlot = 2;
        _createdKeyfile = false;
        NewKeyfilePath = null;
        Message = string.Empty;
        OnPropertyChanged(nameof(Now));
        OnPropertyChanged(nameof(Factors));
        OnPropertyChanged(nameof(PasswordState));
        OnPropertyChanged(nameof(PasswordAction));
        OnPropertyChanged(nameof(PasswordActionName));
        OnPropertyChanged(nameof(KeyfileState));
        OnPropertyChanged(nameof(KeyfileIsOn));
        OnPropertyChanged(nameof(KeyfileAction));
        OnPropertyChanged(nameof(KeyfileActionName));
        OnPropertyChanged(nameof(HardwareKeyAction));
        OnPropertyChanged(nameof(HardwareKeyActionName));
        OnPropertyChanged(nameof(HardwareKeyState));
        OnPropertyChanged(nameof(KeyfileChanges));
        OnPropertyChanged(nameof(HardwareKeyChanges));
        OnPropertyChanged(nameof(KeyfileChange));
        OnPropertyChanged(nameof(HardwareKeyChange));
        OnPropertyChanged(nameof(HasKeyfile));
        OnPropertyChanged(nameof(HasHardwareKey));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(AttachLabel));
        OnPropertyChanged(nameof(AttachHardwareKeyLabel));
        ReviewCommand.NotifyCanExecuteChanged();
    }

    private void ResetNew()
    {
        _new.Dispose();
        _confirm.Dispose();
        _new = new SecretBuffer();
        _confirm = new SecretBuffer();
        OnPropertyChanged(nameof(NewMaskedLength));
        OnPropertyChanged(nameof(ConfirmMaskedLength));
        ReviewCommand.NotifyCanExecuteChanged();
    }
}
