using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>
/// Changing a vault's master password and keyfile from Settings, then locking, reopening and
/// restoring through the unlock screen.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every change is made by the form and every result is read from the file.</b> A reopen goes
/// through a separate <see cref="ClaimedVault.Open(string, ReadOnlySpan{char}, string?)"/> or through the unlock
/// screen, never through what a view model says it did.
/// </para>
/// <para>
/// Every refusal asserts the vault byte for byte and the backup list unchanged, after asserting that
/// the step it refused was reached.
/// </para>
/// </remarks>
[Trait("Level", "Integration")]
public sealed class VaultAccessTests : IDisposable
{
    private const string _master = "correct-horse-battery-staple";
    private const string _later = "a-later-master-password";

    private readonly string _directory;
    private readonly string _home;
    private readonly string _vaultPath;
    private readonly string _keyA;
    private readonly string _keyB;
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly FakeVaultFilePicker _picker = new();
    private readonly SaidNotices _said = new();

    public VaultAccessTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-access-app-tests-").FullName;
        _home = Directory.CreateDirectory(Path.Combine(_directory, "home")).FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");
        _keyA = Path.Combine(_directory, "a.key");
        _keyB = Path.Combine(_directory, "b.key");
        File.WriteAllBytes(_keyA, RandomNumberGenerator.GetBytes(32));
        File.WriteAllBytes(_keyB, RandomNumberGenerator.GetBytes(32));

        using (var vault = ClaimedVault.Create(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "github", Password = "gh" });
            vault.Save();
        }

        RecentVaults.Save(KeypasteHome.RecentPath(_home), [new RecentVault(_vaultPath, AppClock.Start)]);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ------------------------------------------------------------------ the journeys

    [Fact]
    public void Unlock_methods_name_each_method_and_what_it_is_now()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;

        Assert.Equal("Always", access.PasswordState);
        Assert.Equal("Off", access.KeyfileState);
        Assert.False(access.KeyfileIsOn);
        Assert.False(access.IsFormOpen);
        Assert.Null(access.FormMethod);
    }

    [Fact]
    public void Each_change_opens_its_own_method_form_with_its_change_already_chosen()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;

        access.ChangeMethodCommand.Execute(UnlockMethod.Password);
        Assert.True(access.IsFormOpen);
        Assert.True(access.ChangesPassword);
        Assert.False(access.ChangesKeyfile);
        Assert.True(access.SetPassword);
        Assert.True(access.KeepKeyfile);

        // Another method's Change… swaps the form for that method's, forgetting the one before.
        access.ChangeMethodCommand.Execute(UnlockMethod.KeyFile);
        Assert.True(access.ChangesKeyfile);
        Assert.False(access.ChangesPassword);
        Assert.False(access.SetPassword);
        Assert.True(access.AttachKeyfile);

        access.CloseFormCommand.Press();
        Assert.False(access.IsFormOpen);
        Assert.Null(access.FormMethod);
        Assert.True(access.KeepKeyfile);
    }

    [Fact]
    public async Task A_key_file_added_through_its_change_shows_in_its_row()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;
        _picker.KeyfilePath = _keyA;

        access.ChangeMethodCommand.Execute(UnlockMethod.KeyFile);
        Enter(access, _master);
        await access.ChooseKeyfileCommand.PressAsync();
        await Confirm(access);

        Assert.False(access.IsFormOpen);
        Assert.Null(access.FormMethod);
        Assert.True(access.KeyfileIsOn);
        Assert.Equal("a.key", access.KeyfileState);
    }

    [Fact]
    public void Cancelling_the_form_closes_it_and_forgets_what_was_typed()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;
        access.ChangeMethodCommand.Execute(UnlockMethod.Password);
        Enter(access, _master, _later);

        access.CloseFormCommand.Press();

        Assert.False(access.IsFormOpen);
        Assert.Equal(0, access.CurrentMaskedLength);
        Assert.Equal(0, access.NewMaskedLength);
    }

    [Fact]
    public async Task A_finished_change_closes_the_form_and_says_what_it_did()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;
        access.ChangeMethodCommand.Execute(UnlockMethod.Password);
        Enter(access, _master, _later);
        access.ReviewCommand.Press();

        await access.ChangeAsync();

        Assert.False(access.IsFormOpen);
        Assert.StartsWith("Changed.", _said.Last, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_shows_one_section_at_a_time()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);

        Assert.True(settings.ShowsGeneral);

        settings.Section = SettingsSectionChoice.ThisVault;

        Assert.False(settings.ShowsGeneral);
        Assert.True(settings.ShowsThisVault);
    }

    [Fact]
    public async Task A_change_through_a_link_names_the_folder_beside_the_link_that_still_holds_copies()
    {
        var link = Path.Combine(_directory, "linked.kdbx");
        try
        {
            File.CreateSymbolicLink(link, _vaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"this machine cannot create symbolic links: {ex.Message}");
        }

        var beside = Directory.CreateDirectory(link + ".backups").FullName;
        File.Copy(_vaultPath, Path.Combine(beside, "linked.20200101T000000Z.kdbx"));
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(link, master.Value, null));
        }

        using var settings = Settings(session);
        var access = settings.Access;
        Enter(access, _master, _later);
        await Confirm(access);

        Assert.Contains($"kept at {VaultBackups.DirectoryFor(link)}", _said.Last, StringComparison.Ordinal);
        Assert.EndsWith($"Older copies are also in {beside}.", _said.Last, StringComparison.Ordinal);
    }

    /// <summary>The confirmation names what older copies still open with, only what this vault has, and its button names the change.</summary>
    [Fact]
    public async Task The_confirmation_says_what_older_copies_open_with_and_names_the_change()
    {
        using var session = Unlocked(_master);

        using (var adding = Settings(session))
        {
            var access = adding.Access;
            _picker.KeyfilePath = _keyA;
            Enter(access, _master);
            await access.ChooseKeyfileCommand.PressAsync();
            Says(access, "Backups still open with the current master password alone. If it may have leaked, delete them.", "Add key file", saysWhatOpens: true);
            await access.ChangeAsync();
        }

        using (var replacing = Settings(session))
        {
            var access = replacing.Access;
            _picker.KeyfilePath = _keyB;
            Enter(access, _master);
            await access.ChooseKeyfileCommand.PressAsync();
            Says(access, "Backups still open with the current password and key file. If they may have leaked, delete them.", "Change key file", saysWhatOpens: true);
        }

        using (var both = Settings(session))
        {
            var access = both.Access;
            Enter(access, _master, _later);
            Says(access, "Backups still open with the current password and key file. If they may have leaked, delete them.", "Change master password", saysWhatOpens: false);
            access.CancelCommand.Press();
            Enter(access, _master, _later);
            access.RemoveKeyfile = true;
            Says(access, "Backups still open with the current password and key file. If they may have leaked, delete them.", "Change access", saysWhatOpens: true);
        }

        static void Says(VaultAccessViewModel access, string cost, string label, bool saysWhatOpens)
        {
            access.ReviewCommand.Press();
            Assert.True(access.IsConfirming);
            Assert.Equal((cost, label, saysWhatOpens), (access.BackupCost, access.ConfirmLabel, access.SaysWhatOpens));
        }
    }

    [Fact]
    public async Task A_password_changed_in_settings_keeps_the_app_open_and_only_the_new_one_opens_after_a_lock()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;

        Enter(access, _master, _later);
        access.ReviewCommand.Press();

        Assert.True(access.IsConfirming);
        Assert.Equal("Backups still open with the current master password. If it may have leaked, delete them.", access.BackupCost);
        Assert.Equal("Change master password", access.ConfirmLabel);
        Assert.False(access.SaysWhatOpens);

        await access.ChangeAsync();

        Assert.StartsWith("Changed.", _said.Last, StringComparison.Ordinal);
        Assert.True(session.IsUnlocked);
        Assert.Equal(0, access.CurrentMaskedLength);
        Assert.Equal(0, access.NewMaskedLength);

        // The vault the session carries on with is not the sealed one: it still saves.
        session.Unlocked!.AddEntry(new VaultEntry { Title = "after", Password = "saved" });
        session.Unlocked.Save();
        session.Lock(VaultLockReason.Manual);

        AssertRefused(_vaultPath, _master, null);

        var landed = 0;
        using var unlock = new UnlockViewModel(session, _home, _picker, () => landed++);
        Assert.Equal(_vaultPath, unlock.SelectedPath);

        Type(unlock, _master);
        await unlock.UnlockAsync();
        Assert.Equal(0, landed);
        Assert.Equal("Wrong password or key file.", unlock.Message);

        Type(unlock, _later);
        await unlock.UnlockAsync();
        Assert.Equal(1, landed);
        Assert.Equal("saved", session.Unlocked!.Find("after")?.Password);
    }

    [Fact]
    public async Task A_keyfile_added_replaced_and_removed_in_settings_is_what_the_next_unlock_needs()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;

        // Add.
        _picker.KeyfilePath = _keyA;
        Enter(access, _master);
        await access.ChooseKeyfileCommand.PressAsync();
        Assert.True(access.AttachKeyfile);
        Assert.Contains("a.key", access.KeyfileWarning, StringComparison.Ordinal);
        await Confirm(access);

        Assert.Equal(_keyA, session.Unlocked!.KeyfilePath);
        Assert.Equal(_keyA, Remembered().KeyfilePath);
        session.Lock(VaultLockReason.Manual);
        AssertRefused(_vaultPath, _master, null);

        // The unlock screen offers the remembered keyfile, and without it the password is refused.
        var landed = 0;
        using (var unlock = new UnlockViewModel(session, _home, _picker, () => landed++))
        {
            Assert.Equal(_keyA, unlock.KeyfilePath);

            unlock.ClearKeyfileCommand.Press();
            Type(unlock, _master);
            await unlock.UnlockAsync();
            Assert.Equal(0, landed);

            _picker.KeyfilePath = _keyA;
            await unlock.ChooseKeyfileAsync();
            Type(unlock, _master);
            await unlock.UnlockAsync();
            Assert.Equal(1, landed);
        }

        // Replace.
        using (var again = Settings(session))
        {
            Assert.True(again.Access.HasKeyfile);
            _picker.KeyfilePath = _keyB;
            Enter(again.Access, _master);
            await again.Access.ChooseKeyfileCommand.PressAsync();
            await Confirm(again.Access);
            Assert.StartsWith("Changed.", _said.Last, StringComparison.Ordinal);
        }

        AssertRefused(_vaultPath, _master, _keyA);
        AssertOpens(_vaultPath, _master, _keyB);

        // Remove.
        using (var last = Settings(session))
        {
            Enter(last.Access, _master);
            last.Access.RemoveKeyfile = true;
            await Confirm(last.Access);
            Assert.StartsWith("Changed.", _said.Last, StringComparison.Ordinal);
        }

        Assert.Null(session.Unlocked!.KeyfilePath);
        Assert.Null(Remembered().KeyfilePath);
        AssertRefused(_vaultPath, _master, _keyB);
        AssertOpens(_vaultPath, _master, null);
    }

    [Fact]
    public async Task A_keyfile_created_in_settings_is_written_at_once_and_needed_only_after_the_change()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;
        var created = Path.Combine(_directory, "vault.keyx");
        _picker.NewKeyfilePath = created;

        Enter(access, _master);
        await access.CreateKeyfileCommand.PressAsync();

        Assert.Equal("vault.keyx", _picker.SuggestedKeyfileName);
        Assert.Equal(new KeyfileInspection(KeyfileOutcome.Accepted, KeyfileForm.Xml), VaultKeyfile.Inspect(created));
        Assert.True(access.AttachKeyfile);
        Assert.Equal(created, access.NewKeyfilePath);
        Assert.Contains("Keep a copy", access.KeyfileWarning, StringComparison.Ordinal);
        Assert.Contains("vault's folder", access.KeyfileWarning, StringComparison.Ordinal);
        AssertOpens(_vaultPath, _master, null);

        await Confirm(access);

        Assert.Equal(created, session.Unlocked!.KeyfilePath);
        Assert.Equal(created, Remembered().KeyfilePath);
        AssertRefused(_vaultPath, _master, null);
        AssertOpens(_vaultPath, _master, created);
    }

    [Fact]
    public async Task A_keyfile_is_never_created_over_a_file_in_settings()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;
        var before = File.ReadAllBytes(_keyA);
        _picker.NewKeyfilePath = _keyA;

        await access.CreateKeyfileCommand.PressAsync();

        Assert.Equal(1, _picker.NewKeyfileCalls);
        Assert.Equal(before, File.ReadAllBytes(_keyA));
        Assert.False(access.AttachKeyfile);
        Assert.Contains("won't replace it", access.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_backup_made_under_the_earlier_password_and_keyfile_is_restored_from_the_unlock_screen()
    {
        using var session = Unlocked(_master);

        using (var first = Settings(session))
        {
            _picker.KeyfilePath = _keyA;
            Enter(first.Access, _master);
            await first.Access.ChooseKeyfileCommand.PressAsync();
            await Confirm(first.Access);
        }

        using (var second = Settings(session))
        {
            Enter(second.Access, _master, _later);
            await Confirm(second.Access);
        }

        // The newest copy was kept by the second change, so it opens with the password and keyfile
        // the vault had between the two.
        var newest = VaultBackups.List(_vaultPath)[0];
        AssertOpens(newest.Path, _master, _keyA);
        session.Lock(VaultLockReason.Manual);

        var landed = 0;
        using var unlock = new UnlockViewModel(session, _home, _picker, () => landed++);
        Assert.Equal(_keyA, unlock.KeyfilePath);

        unlock.StartRestoreCommand.Press();
        var restore = Assert.IsType<RestoreBackupViewModel>(unlock.Restore);
        Assert.Equal(_keyA, restore.KeyfilePath);
        Assert.Equal(newest.Path, restore.Selected!.Backup.Path);

        Enter(restore, _master);
        await restore.CheckAsync();
        Assert.True(restore.IsConfirming);

        await restore.ConfirmAsync();

        Assert.Equal(1, landed);
        Assert.True(session.IsUnlocked);
        Assert.Equal(_keyA, session.Unlocked!.KeyfilePath);
        session.Lock(VaultLockReason.Manual);

        AssertOpens(_vaultPath, _master, _keyA);
        AssertRefused(_vaultPath, _later, _keyA);
    }

    // ------------------------------------------------------------------ refusals leave the vault as it was

    [Fact]
    public async Task A_wrong_current_password_changes_nothing()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var before = Snapshot();

        Enter(settings.Access, "not-the-password", _later);
        await Confirm(settings.Access);

        Assert.Equal("That isn't the vault's current password. Nothing was changed. Type it again.", _said.Last);
        Assert.Equal(before, Snapshot());
        Assert.True(session.IsUnlocked);
        Assert.Equal(0, settings.Access.CurrentMaskedLength);
        Assert.Equal(0, settings.Access.NewMaskedLength);
    }

    [Fact]
    public void A_cancelled_confirmation_changes_nothing_and_forgets_every_password()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;
        var before = Snapshot();

        Enter(access, _master, _later);
        access.ReviewCommand.Press();
        Assert.True(access.IsConfirming);

        access.CancelCommand.Press();

        Assert.False(access.IsConfirming);
        Assert.False(access.SetPassword);
        Assert.Equal(0, access.CurrentMaskedLength);
        Assert.Equal(0, access.NewMaskedLength);
        Assert.Equal(0, access.ConfirmMaskedLength);
        Assert.Equal(before, Snapshot());
    }

    /// <summary>A vault that opens with its key file alone adds its first master password: nothing there is called a change of one, and its backups open with the key file.</summary>
    [Fact]
    public void A_first_master_password_is_added_not_changed()
    {
        ForeignEdit.InFile(_vaultPath, _master, database =>
        {
            database.MasterKey = new KeePassLib.Keys.CompositeKey();
            database.MasterKey.AddUserKey(new KeePassLib.Keys.KcpKeyFile(_keyA));
        });
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_vaultPath, [], _keyA));
        using var settings = Settings(session);
        var access = settings.Access;
        access.ChangeMethodCommand.Execute(UnlockMethod.Password);
        Enter(access, string.Empty, _later);
        access.ReviewCommand.Press();

        Assert.Equal("Add master password", access.ConfirmLabel);
        Assert.Equal("Backups still open with the current key file alone. If it may have leaked, delete them.", access.BackupCost);
    }

    /// <summary>Cancel on the confirmation gives the form back as it opened: the passwords gone, and the new one can be typed again and reviewed.</summary>
    [Fact]
    public void A_cancelled_confirmation_gives_the_form_back_ready_for_another_password()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;
        access.ChangeMethodCommand.Execute(UnlockMethod.Password);
        TypeAll();
        access.ReviewCommand.Press();
        access.CancelCommand.Press();

        Assert.True(access is { ShowsForm: true, IsEditing: true, ChangesPassword: true });
        Assert.Equal((0, 0, 0), (access.CurrentMaskedLength, access.NewMaskedLength, access.ConfirmMaskedLength));
        Assert.False(access.ReviewCommand.CanExecute(null));

        TypeAll();
        Assert.True(access.ReviewCommand.CanExecute(null));

        void TypeAll()
        {
            foreach (var c in _master)
            {
                access.TypeCurrent(c);
            }

            foreach (var c in _later)
            {
                access.TypeNew(c);
                access.TypeConfirm(c);
            }
        }
    }

    [Fact]
    public async Task A_mismatched_confirmation_changes_nothing()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var before = Snapshot();

        Enter(settings.Access, _master, _later, "a-different-one");
        await Confirm(settings.Access);

        Assert.Equal("Those two new passwords aren't the same. Nothing was changed. Type them again.", _said.Last);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task A_keyfile_keyed_by_its_hash_is_refused_at_the_picker_and_by_the_core()
    {
        var document = Path.Combine(_directory, "notes.txt");
        File.WriteAllText(document, "an ordinary document someone might edit");

        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var before = Snapshot();

        _picker.KeyfilePath = document;
        Enter(settings.Access, _master);
        await settings.Access.ChooseKeyfileCommand.PressAsync();

        Assert.Equal(1, _picker.KeyfileCalls);
        Assert.Null(settings.Access.NewKeyfilePath);
        Assert.Contains("won't attach that file", settings.Access.Message, StringComparison.Ordinal);

        // The screen is not the only guard: the session's own route to the core refuses it too.
        using (var current = TempVault.Secret(_master))
        {
            var result = session.ChangeAccess(
                current.Value, new VaultAccessChange(false, AccessKeyfileChange.Attach, document), default, default);

            Assert.Equal(AccessChangeOutcome.Refused, result.Outcome);
            Assert.Equal(VaultAccessOutcome.KeyfileIsFragile, result.Result!.Outcome);
        }

        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task A_vault_changed_on_disk_since_the_unlock_is_left_alone()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);

        using (var elsewhere = ClaimedVault.Open(_vaultPath, _master))
        {
            elsewhere.AddEntry(new VaultEntry { Title = "from KeePassXC", Password = "x" });
            elsewhere.Save();
        }

        var before = Snapshot();

        Enter(settings.Access, _master, _later);
        await Confirm(settings.Access);

        Assert.StartsWith("The vault file changed since it was unlocked", _said.Last, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());
        AssertOpens(_vaultPath, _master, null);
    }

    [Fact]
    public async Task A_failed_save_leaves_the_vault_byte_identical()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);

        // The change keeps a copy first; a file where the backup directory must go fails that step.
        File.WriteAllText(VaultBackups.DirectoryFor(_vaultPath), "not a directory");
        var before = Snapshot();

        Enter(settings.Access, _master, _later);
        await Confirm(settings.Access);

        Assert.False(_said.Last.StartsWith("Changed.", StringComparison.Ordinal), _said.Last);
        Assert.Equal(before, Snapshot());
        AssertOpens(_vaultPath, _master, null);
        Assert.True(session.IsUnlocked);
    }

    // ------------------------------------------------------------------ the form

    /// <summary>Each step of the form announces what reads it, or a binding keeps a stale summary or button.</summary>
    [Fact]
    public void Each_step_announces_the_lines_and_buttons_that_read_it()
    {
        using var session = Unlocked(_master);
        using var settings = Settings(session);
        var access = settings.Access;
        var raised = new List<string>();
        access.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);
        var asked = new List<string>();
        access.ReviewCommand.CanExecuteChanged += (_, _) => asked.Add("review");
        access.ConfirmCommand.CanExecuteChanged += (_, _) => asked.Add("confirm");

        Enter(access, _master, _later);
        access.RemoveKeyfile = true;

        string[] entered =
        [
            nameof(VaultAccessViewModel.CurrentMaskedLength), nameof(VaultAccessViewModel.NewMaskedLength),
            nameof(VaultAccessViewModel.ConfirmMaskedLength), nameof(VaultAccessViewModel.SetPassword),
            nameof(VaultAccessViewModel.KeepKeyfile), nameof(VaultAccessViewModel.RemoveKeyfile), nameof(VaultAccessViewModel.Summary),
        ];
        Assert.Empty(entered.Except(raised));
        Assert.Contains("review", asked);

        raised.Clear();
        asked.Clear();
        access.ReviewCommand.Press();

        string[] reviewed = [nameof(VaultAccessViewModel.IsConfirming), nameof(VaultAccessViewModel.IsEditing)];
        Assert.Empty(reviewed.Except(raised));
        Assert.Equal(["confirm", "review"], asked.Distinct().Order(StringComparer.Ordinal));

        raised.Clear();
        access.CancelCommand.Press();

        string[] cancelled =
        [
            nameof(VaultAccessViewModel.IsConfirming), nameof(VaultAccessViewModel.IsEditing), nameof(VaultAccessViewModel.SetPassword),
            nameof(VaultAccessViewModel.KeepKeyfile), nameof(VaultAccessViewModel.RemoveKeyfile),
            nameof(VaultAccessViewModel.CurrentMaskedLength), nameof(VaultAccessViewModel.NewMaskedLength),
            nameof(VaultAccessViewModel.Factors), nameof(VaultAccessViewModel.Summary),
        ];
        Assert.Empty(cancelled.Except(raised));
    }

    /// <summary>A reopen that fails after the change was written locks with its own reason and says why.</summary>
    [Fact]
    public async Task A_reopen_that_fails_after_a_committed_password_change_locks_says_why_and_the_new_password_opens_it()
    {
        VaultLockReason? reason = null;
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _home)
        {
            ReopenAfterAccessChange = (_, _, _, _, _) => throw new VaultException("The vault did not open again."),
        };
        session.Locked += (_, locked) => reason = locked;

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_vaultPath, master.Value));
        }

        AccessChangeResult result;
        using (var current = TempVault.Secret(_master))
        using (var next = TempVault.Secret(_later))
        {
            result = session.ChangeAccess(current.Value, new VaultAccessChange(true, AccessKeyfileChange.Keep), next.Value, next.Value);
        }

        Assert.Equal(AccessChangeOutcome.ChangedAndLocked, result.Outcome);
        var raised = Assert.NotNull(reason);
        Assert.Equal(VaultLockReason.AccessChanged, raised);
        Assert.False(session.IsUnlocked);
        AssertRefused(_vaultPath, _master, null);
        AssertOpens(_vaultPath, _later, null);

        var landed = 0;
        using var unlock = new UnlockViewModel(session, _home, _picker, () => landed++, message: App.LockMessage(raised), lockedBy: raised);
        Assert.Equal(App.AccessChangedMessage, unlock.Message);

        Type(unlock, _later);
        await unlock.UnlockAsync();
        Assert.Equal(1, landed);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>A file that arrives while the change is saved refuses it, and Reload is named only where the window offers it.</summary>
    [Theory]
    [InlineData("2", "Nothing was changed. A newer keypaste saved this vault, and this version can’t take that in. The file wasn’t changed, and what’s open here stays open. Update keypaste.")]
    [InlineData(null, "Another program saved this vault meanwhile, and keypaste has merged its save. Nothing else was changed. Try again.")]
    [InlineData("changing", "Another program saved this vault, and keypaste hasn't taken that in yet, so nothing was changed. It tries again by itself. Then try again.")]
    public async Task A_change_another_save_refuses_says_what_helps(string? format, string said)
    {
        var theirs = Path.Combine(_directory, "theirs.kdbx");
        File.Copy(_vaultPath, theirs);

        using (var other = ClaimedVault.Open(theirs, _master))
        {
            other.AddEntry(new VaultEntry { Title = "theirs", Password = "x" });
            other.Save();
        }

        if (format == "2")
        {
            ForeignEdit.InFile(theirs, _master, database => database.RootGroup.CustomData.Set("keypaste.format", format));
        }

        using var session = Unlocked(_master);
        session.MergeThrough(session.CurrentUnlock!.Value.Lifetime, (open, swap) =>
        {
            if (format == "changing")
            {
                File.Copy(_keyA, _vaultPath, overwrite: true);
                return new VaultMergeSave(VaultMergeSaveOutcome.ChangedAgain, "changing") { FileDigest = new byte[32] };
            }

            var merged = open.MergeAnotherSave();
            Assert.True(merged.Copy is null || swap(merged.Copy));
            return merged;
        });
        session.Unlocked!.WhenWritten = () => File.Copy(theirs, _vaultPath, overwrite: true);
        using var settings = Settings(session);
        settings.Access.ChangeMethodCommand.Execute(UnlockMethod.Password);
        Enter(settings.Access, _master, _later);
        settings.Access.ReviewCommand.Press();

        await settings.Access.ChangeAsync();

        Assert.Equal(said, _said.Last);
    }

    private AppVaultSession Unlocked(string password, string? keyfile = null)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);

        using var master = TempVault.Secret(password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_vaultPath, master.Value, keyfile));

        return session;
    }

    private SettingsViewModel Settings(AppVaultSession session) =>
        new(session, _home, new DesktopPreferences(_home), _picker) { Toast = _said.Tell };

    private RecentVault Remembered() =>
        RecentVaults.Load(KeypasteHome.RecentPath(_home)).Single(vault => vault.Path == _vaultPath);

    private static void Enter(VaultAccessViewModel access, string current, string? next = null, string? confirmation = null)
    {
        foreach (var c in current)
        {
            access.TypeCurrent(c);
        }

        if (next is null)
        {
            return;
        }

        access.SetPassword = true;

        foreach (var c in next)
        {
            access.TypeNew(c);
        }

        foreach (var c in confirmation ?? next)
        {
            access.TypeConfirm(c);
        }
    }

    private static async Task Confirm(VaultAccessViewModel access)
    {
        access.ReviewCommand.Press();
        Assert.True(access.IsConfirming, access.Message);
        await access.ChangeAsync();
    }

    private static void Enter(RestoreBackupViewModel restore, string password)
    {
        foreach (var c in password)
        {
            restore.Type(c);
        }
    }

    private static void Type(UnlockViewModel unlock, string password)
    {
        unlock.ClearPassword();

        foreach (var c in password)
        {
            unlock.Type(c);
        }
    }

    /// <summary>The vault's digest and the backups beside it, so a refusal that kept a copy is caught too.</summary>
    private string Snapshot() =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_vaultPath))) + " " +
        string.Join(",", VaultBackups.List(_vaultPath).Select(backup => Path.GetFileName(backup.Path)));

    private static void AssertOpens(string path, string password, string? keyfile)
    {
        using var vault = ClaimedVault.Open(path, password, keyfile);
        Assert.NotNull(vault.Find("github"));
    }

    private static void AssertRefused(string path, string password, string? keyfile) =>
        Assert.Throws<InvalidMasterPasswordException>(() => ClaimedVault.Open(path, password, keyfile));
}
