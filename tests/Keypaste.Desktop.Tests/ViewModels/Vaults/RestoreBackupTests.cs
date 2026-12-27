using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recent;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Shell;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Vaults;

/// <summary>
/// Restoring a whole-vault backup from the locked screen, from the save that made the backup to the
/// vault the restore lands in.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every backup here was made by a save through a screen.</b> A backup planted beside a fixture
/// would test a reader; what is under test is the journey — change a credential in the app, lock,
/// restore the copy that change left behind, and read the earlier value in the vault the app then
/// opens. The damaged backups are real ones, damaged afterwards.
/// </para>
/// <para>
/// <b>What the file holds is asserted by opening it again</b>, through a separate
/// <see cref="ClaimedVault.Open(string, ReadOnlySpan{char})"/> or by its digest, never by what a view model says it did. Every refusal
/// asserts the live file byte for byte, and asserts first that the step it refused was reached.
/// </para>
/// </remarks>
[Trait("Level", "UI")]
public sealed class RestoreBackupTests : IDisposable
{
    private const string _master = "correct-horse-battery-staple";
    private const string _entry = "servers/production";

    private readonly string _directory;
    private readonly string _home;
    private readonly string _vaultPath;
    private readonly ManualClock _clock = new(AppClock.Start);

    public RestoreBackupTests()
    {
        _directory = Directory.CreateTempSubdirectory("keypaste-restore-app-tests-").FullName;
        _home = Directory.CreateDirectory(Path.Combine(_directory, "home")).FullName;
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using (var vault = ClaimedVault.Create(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "production", GroupPath = "servers", Password = "v0" });
            ProjectVariables.Set(vault, "billing", "API_KEY", "k0");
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

    // ------------------------------------------------------------------ the journey

    [Fact]
    public async Task A_credential_changed_in_the_app_is_restored_from_the_locked_screen()
    {
        ChangeThroughTheApp("v1");
        var replaced = File.ReadAllBytes(_vaultPath);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        var landed = 0;
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => landed++);

        Assert.Equal(_vaultPath, unlock.SelectedPath);
        Assert.True(unlock.OffersRestore);

        unlock.StartRestoreCommand.Press();
        var restore = Assert.IsType<RestoreBackupViewModel>(unlock.Restore);
        Assert.False(unlock.IsOpening);

        var row = Assert.Single(restore.Rows);
        Assert.Same(row, restore.Selected);

        Enter(restore, _master);
        await restore.CheckAsync();

        Assert.True(restore.IsConfirming);
        // The variable is a field of billing's home entry, and env and env/billing are groups: counts, and no names.
        Assert.Equal("It holds 2 items and 1 project.", restore.Holds);
        Assert.DoesNotContain("production", restore.Holds + restore.Taken + restore.Replaces, StringComparison.Ordinal);
        Assert.Contains("vault.kdbx", restore.Replaces, StringComparison.Ordinal);
        Assert.Equal(replaced, File.ReadAllBytes(_vaultPath));

        await restore.ConfirmAsync();

        Assert.Equal(1, landed);
        Assert.True(session.IsUnlocked);
        Assert.Equal("v0", session.Unlocked!.Find(_entry)?.Password);
        Assert.Null(unlock.Restore);
        Assert.Contains("is kept beside it", unlock.Notice, StringComparison.Ordinal);
        Assert.DoesNotContain(Vault.OlderCopyText, unlock.Notice, StringComparison.Ordinal);

        session.Lock(VaultLockReason.Manual);

        // Read back without the app: the vault holds the earlier value, and the file the restore
        // replaced is listed and opens with the later one.
        Assert.Equal("v0", Read(_vaultPath));

        // The first unlock typed the variable, a save of its own with its own copy.
        var backups = VaultBackups.List(_vaultPath);
        Assert.Equal(3, backups.Count);
        var kept = Assert.Single(backups, backup => File.ReadAllBytes(backup.Path).AsSpan().SequenceEqual(replaced));
        Assert.Equal("v1", Read(kept.Path));
    }

    /// <summary>A file another program put back to the copy before the app's save is said once in the shell's notice, and the vault still opens.</summary>
    [Fact]
    public async Task An_older_copy_put_back_is_said_in_the_shell_once()
    {
        var older = File.ReadAllBytes(_vaultPath);
        ChangeThroughTheApp("v1");
        File.WriteAllBytes(_vaultPath, older);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        Type(unlock, _master);
        await unlock.UnlockAsync();

        Assert.True(session.IsUnlocked);
        using (var shell = new ShellViewModel(session, _home, null, notice: unlock.Notice))
        {
            Assert.StartsWith(UnlockViewModel.OlderCopyNotice, shell.Notice, StringComparison.Ordinal);
        }

        session.Lock(VaultLockReason.Manual);
        Type(unlock, _master);
        await unlock.UnlockAsync();

        Assert.True(session.IsUnlocked);
        Assert.DoesNotContain(Vault.OlderCopyText, unlock.Notice ?? string.Empty, StringComparison.Ordinal);
        session.Lock(VaultLockReason.Manual);
    }

    [Fact]
    public async Task The_notice_reaches_the_shell_once_and_does_not_survive_the_lock()
    {
        ChangeThroughTheApp("v1");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        await RestoreNewest(unlock);

        var shell = new ShellViewModel(session, _home, null, notice: unlock.Notice);
        Assert.True(shell.HasNotice);
        Assert.Equal(unlock.Notice, shell.Notice);

        session.Lock(VaultLockReason.Manual);
        shell.Dispose();

        Assert.False(shell.HasNotice);
        Assert.Null(shell.Notice);
    }

    [Fact]
    public async Task The_notice_can_be_dismissed()
    {
        ChangeThroughTheApp("v1");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });
        await RestoreNewest(unlock);

        using var shell = new ShellViewModel(session, _home, null, notice: unlock.Notice);
        shell.DismissNoticeCommand.Press();

        Assert.False(shell.HasNotice);
    }

    // ------------------------------------------------------------------ a vault that will not open

    [Fact]
    public async Task A_vault_whose_body_is_damaged_points_to_its_backups_and_is_restored()
    {
        ChangeThroughTheApp("v1");
        DamageBody(_vaultPath);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        Type(unlock, _master);
        await unlock.UnlockAsync();

        Assert.False(session.IsUnlocked);
        Assert.True(unlock.IsError);
        Assert.True(unlock.OffersRestoreLink);

        await RestoreNewest(unlock);

        // If the restored vault didn't open, the screen's line says why.
        Assert.True(session.IsUnlocked, unlock.Message);
        Assert.Equal("v0", session.Unlocked!.Find(_entry)?.Password);
    }

    /// <summary>A05: a wrong password says so and points to no backup, since another copy of the vault opens with the same password.</summary>
    [Fact]
    public Task A_wrong_password_offers_no_restore() => HeadlessSession.On(async () =>
    {
        ChangeThroughTheApp("v1");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });
        var window = new Window { Content = new LockedVaultView { DataContext = unlock } };
        window.Show();

        try
        {
            Type(unlock, "not-" + _master);
            await unlock.UnlockAsync();
            WindowInput.Drain();

            Assert.False(session.IsUnlocked);
            Assert.True(unlock.IsError);
            Assert.True(unlock.HasBackups);
            Assert.False(unlock.OffersRestoreLink);
            Assert.False(window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RestoreBackup").IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public async Task A_file_that_is_no_longer_a_vault_is_selectable_for_restore_only()
    {
        ChangeThroughTheApp("v1");
        File.WriteAllText(_vaultPath, "a sync tool's conflict note, where a vault was");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        // Still not a vault, so the offer is still refused; what changes is that it is selected.
        Assert.False(unlock.Offer(_vaultPath));
        Assert.Equal(_vaultPath, unlock.SelectedPath);
        Assert.True(unlock.IsRestoreOnly);
        Assert.False(unlock.CanTypePassword);
        Assert.Contains("kept beside it", unlock.Message, StringComparison.Ordinal);

        Type(unlock, _master);
        Assert.False(unlock.UnlockCommand.CanExecute(null));

        await RestoreNewest(unlock);

        Assert.Equal("v0", session.Unlocked!.Find(_entry)?.Password);
    }

    [Fact]
    public async Task A_missing_vault_is_restored_from_the_recent_list()
    {
        ChangeThroughTheApp("v1");
        File.Delete(_vaultPath);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        var missing = Assert.Single(unlock.Recent);
        Assert.False(missing.Exists);

        unlock.SelectedRecent = missing;

        Assert.Equal(_vaultPath, unlock.SelectedPath);
        Assert.True(unlock.IsRestoreOnly);

        unlock.StartRestoreCommand.Press();
        Enter(unlock.Restore!, _master);
        await unlock.Restore!.CheckAsync();

        Assert.Contains("no file", unlock.Restore!.Replaces, StringComparison.Ordinal);

        await unlock.Restore!.ConfirmAsync();

        Assert.Equal("v0", session.Unlocked!.Find(_entry)?.Password);
        Assert.Contains("no file to keep", unlock.Notice, StringComparison.Ordinal);
        Assert.Single(VaultBackups.List(_vaultPath));
    }

    [Fact]
    public void A_missing_vault_with_no_backups_is_still_refused()
    {
        File.Delete(_vaultPath);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        unlock.SelectedRecent = Assert.Single(unlock.Recent);

        Assert.Null(unlock.SelectedPath);
        Assert.Equal("That file isn't there any more. Locate it where it is now, or remove it from the list.", unlock.Message);
        Assert.False(unlock.StartRestoreCommand.CanExecute(null));
    }

    // ------------------------------------------------------------------ what leaves the live file alone

    /// <summary>Turning to another vault or a new one leaves the restore as Cancel does: its password goes and the vault's file is left alone.</summary>
    [Theory]
    [InlineData("another", false)]
    [InlineData("another", true)]
    [InlineData("new", false)]
    [InlineData("new", true)]
    public async Task Turning_elsewhere_ends_the_restore_and_forgets_its_password(string to, bool confirming)
    {
        ChangeThroughTheApp("v1");
        var digest = Digest(_vaultPath);
        var other = Path.Combine(_directory, "other.kdbx");
        File.Copy(_vaultPath, other);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker { NewPath = Path.Combine(_directory, "new.kdbx") }, () => { });
        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;
        Enter(restore, _master);

        if (confirming)
        {
            await restore.CheckAsync();
            Assert.True(restore.IsConfirming);
        }

        if (to == "another")
        {
            Assert.True(unlock.Offer(other));
            Assert.Equal(other, unlock.SelectedPath);
            Assert.True(unlock.IsOpening);
        }
        else
        {
            Assert.True(unlock.StartCreateCommand.CanExecute(null));
            await unlock.StartCreateAsync();
            Assert.True(unlock.IsCreating);
        }

        Assert.Null(unlock.Restore);
        Assert.Equal(0, restore.MaskedLength);
        await restore.ConfirmAsync();
        Assert.Equal(digest, Digest(_vaultPath));
        Assert.Equal(digest, Digest(other));
        Assert.False(session.IsUnlocked);
    }

    /// <summary>While a backup is checked or put back nothing turns away from it.</summary>
    [Fact]
    public async Task Nothing_turns_away_from_a_running_check()
    {
        ChangeThroughTheApp("v1");
        var other = Path.Combine(_directory, "other.kdbx");
        File.Copy(_vaultPath, other);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });
        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;
        Enter(restore, _master);
        var told = 0;
        unlock.StartCreateCommand.CanExecuteChanged += (_, _) => told++;

        var checking = restore.CheckAsync();
        Assert.True(restore.Busy);
        Assert.False(unlock.BrowseCommand.CanExecute(null));
        Assert.False(unlock.StartCreateCommand.CanExecute(null));
        unlock.SelectedPath = other;
        Assert.Equal(_vaultPath, unlock.SelectedPath);
        Assert.Same(restore, unlock.Restore);
        await checking;

        Assert.True(restore.IsConfirming);
        Assert.True(unlock.BrowseCommand.CanExecute(null));
        Assert.True(unlock.StartCreateCommand.CanExecute(null));
        Assert.Equal(2, told);
    }

    [Fact]
    public async Task Cancelling_the_confirmation_changes_nothing_and_forgets_the_password()
    {
        ChangeThroughTheApp("v1");
        var digest = Digest(_vaultPath);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;
        Enter(restore, _master);
        await restore.CheckAsync();
        Assert.True(restore.IsConfirming);

        restore.CancelCommand.Press();

        Assert.True(restore.IsChoosing);
        Assert.Equal(0, restore.MaskedLength);
        Assert.Equal(digest, Digest(_vaultPath));
        Assert.Single(VaultBackups.List(_vaultPath));

        unlock.CloseRestoreCommand.Press();

        Assert.Null(unlock.Restore);
        Assert.True(unlock.IsOpening);
        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public async Task A_wrong_password_and_a_damaged_backup_read_the_same_and_change_nothing()
    {
        ChangeThroughTheApp("v1");
        var digest = Digest(_vaultPath);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;

        Enter(restore, "not the password");
        await restore.CheckAsync();

        var wrong = restore.Message;
        Assert.NotEmpty(wrong);
        Assert.True(restore.IsChoosing);
        Assert.Equal(0, restore.MaskedLength);

        DamageBody(VaultBackups.List(_vaultPath)[0].Path);

        Enter(restore, _master);
        await restore.CheckAsync();

        Assert.Equal(wrong, restore.Message);
        Assert.True(restore.IsChoosing);
        Assert.False(restore.ConfirmCommand.CanExecute(null));
        Assert.Equal(digest, Digest(_vaultPath));
    }

    [Fact]
    public void A_backup_with_no_kdbx_header_is_marked_before_any_password_is_asked()
    {
        ChangeThroughTheApp("v1");

        var backup = VaultBackups.List(_vaultPath)[0].Path;
        var bytes = File.ReadAllBytes(backup);
        Array.Clear(bytes, 0, 8);
        File.WriteAllBytes(backup, bytes);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;

        var row = Assert.Single(restore.Rows);
        Assert.True(row.IsDamaged);
        Assert.Null(restore.Selected);

        restore.Selected = row;
        Assert.Null(restore.Selected);
        Assert.Equal("That copy is damaged, so it can't be restored.", restore.Message);
        Enter(restore, _master);

        Assert.False(restore.CheckCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_backup_changed_after_it_was_checked_is_not_restored()
    {
        ChangeThroughTheApp("v1");
        var digest = Digest(_vaultPath);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        var landed = 0;
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => landed++);

        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;
        Enter(restore, _master);
        await restore.CheckAsync();
        Assert.True(restore.IsConfirming);

        // The live vault is a real vault under the same password, so everything about the swapped
        // file would pass a fresh look except that it is not what was checked.
        File.Copy(_vaultPath, VaultBackups.List(_vaultPath)[0].Path, overwrite: true);

        await restore.ConfirmAsync();

        Assert.Equal(0, landed);
        Assert.False(session.IsUnlocked);
        Assert.Contains("Nothing was replaced", restore.Message, StringComparison.Ordinal);
        Assert.Equal(0, restore.MaskedLength);
        Assert.Equal(digest, Digest(_vaultPath));
    }

    /// <summary>A restore whose file another program took says so, and not that nothing was replaced.</summary>
    [Theory]
    [InlineData(true, "Couldn't restore: a reason. Nothing was replaced. Try again.")]
    [InlineData(false, "Couldn't restore: a reason. Try again.")]
    public async Task A_failed_restore_says_nothing_was_replaced_only_when_the_vault_is_left(bool left, string said)
    {
        ChangeThroughTheApp("v1");
        using var restore = new RestoreBackupViewModel(
            _vaultPath,
            _clock,
            () => TimeSpan.FromMinutes(5),
            post: act => act(),
            restore: _ => throw new VaultRestoreException("Couldn't restore: a reason.") { IsVaultLeft = left },
            restored: (_, _, _) => Task.CompletedTask,
            keyfilePath: null,
            pickKeyfile: () => Task.FromResult<string?>(null));
        Enter(restore, _master);
        await restore.CheckAsync();
        Assert.True(restore.IsConfirming);

        await restore.ConfirmAsync();

        Assert.Equal(said, restore.Message);
    }

    [Fact]
    public async Task A_vault_another_keypaste_process_holds_is_not_restored()
    {
        ChangeThroughTheApp("v1");
        var digest = Digest(_vaultPath);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _home);
        var landed = 0;
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => landed++);

        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;
        Enter(restore, _master);
        await restore.CheckAsync();
        Assert.True(restore.IsConfirming);

        Assert.True(VaultClaim.TryAcquire(_home, _vaultPath, OwnerKind.CommandLine, out var holder, out _));

        using (holder)
        {
            await restore.ConfirmAsync();
        }

        Assert.Equal(0, landed);
        Assert.False(session.IsUnlocked);
        Assert.Contains("a keypaste command", restore.Message, StringComparison.Ordinal);
        Assert.Contains("Nothing was replaced", restore.Message, StringComparison.Ordinal);
        Assert.Equal(0, restore.MaskedLength);
        Assert.Equal(digest, Digest(_vaultPath));
    }

    [Fact]
    public async Task A_restore_keeps_the_vault_claimed_until_the_unlock_after_it_takes_the_claim_up()
    {
        ChangeThroughTheApp("v1");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _home);
        var validated = VaultBackups.Inspect(_vaultPath, VaultBackups.List(_vaultPath)[0], _master);

        session.RestoreBackup(validated);

        Assert.False(VaultClaim.TryAcquire(_home, _vaultPath, OwnerKind.CommandLine, out _, out _));

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_vaultPath, master.Value));
        }

        Assert.Equal("v0", session.Unlocked!.Find(_entry)?.Password);
        Assert.False(VaultClaim.TryAcquire(_home, _vaultPath, OwnerKind.CommandLine, out _, out _));

        session.Lock(VaultLockReason.Manual);

        // The lock's save of the field types this unlock saw holds the claim until it finishes, as a save of uses does.
        await session.LockFinished.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(VaultClaim.TryAcquire(_home, _vaultPath, OwnerKind.CommandLine, out var free, out _));
        free.Dispose();
    }

    [Fact]
    public void A_restore_whose_unlock_is_refused_gives_the_claim_back()
    {
        ChangeThroughTheApp("v1");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _home);

        session.RestoreBackup(VaultBackups.Inspect(_vaultPath, VaultBackups.List(_vaultPath)[0], _master));

        using (var wrong = TempVault.Secret("not the password"))
        {
            Assert.Equal(UnlockOutcome.WrongPassword, session.TryUnlock(_vaultPath, wrong.Value));
        }

        Assert.True(VaultClaim.TryAcquire(_home, _vaultPath, OwnerKind.CommandLine, out var free, out _));
        free.Dispose();
    }

    // ------------------------------------------------------------------ a pending restore does not wait

    [Fact]
    public async Task A_checked_restore_left_idle_forgets_the_password()
    {
        ChangeThroughTheApp("v1");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;
        Enter(restore, _master);
        await restore.CheckAsync();
        Assert.True(restore.IsConfirming);

        _clock.Advance(session.IdleTimeout - TimeSpan.FromSeconds(1));
        Assert.True(restore.IsConfirming);

        _clock.Advance(TimeSpan.FromSeconds(2));

        Assert.True(restore.IsChoosing);
        Assert.Equal(0, restore.MaskedLength);
        Assert.False(restore.ConfirmCommand.CanExecute(null));
        Assert.NotEmpty(restore.Message);
    }

    [Fact]
    public void A_typed_password_left_idle_is_forgotten_too()
    {
        ChangeThroughTheApp("v1");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        unlock.StartRestoreCommand.Press();
        Enter(unlock.Restore!, _master);

        _clock.Advance(session.IdleTimeout + TimeSpan.FromSeconds(1));

        Assert.Equal(0, unlock.Restore!.MaskedLength);
    }

    [Fact]
    public async Task A_minimize_drops_a_pending_restore()
    {
        ChangeThroughTheApp("v1");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;
        Enter(restore, _master);
        await restore.CheckAsync();

        unlock.CancelPendingRestore();

        Assert.True(restore.IsChoosing);
        Assert.Equal(0, restore.MaskedLength);
    }

    [Fact]
    public async Task Choosing_another_copy_abandons_the_check()
    {
        ChangeThroughTheApp("v1");
        AgeBackups();
        ChangeThroughTheApp("v2");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });

        unlock.StartRestoreCommand.Press();
        var restore = unlock.Restore!;
        Assert.Equal(2, restore.Rows.Count);

        Enter(restore, _master);
        await restore.CheckAsync();
        Assert.True(restore.IsConfirming);

        restore.Selected = restore.Rows[1];

        Assert.True(restore.IsChoosing);
        Assert.Equal(0, restore.MaskedLength);
    }

    [Fact]
    public async Task Disposing_the_screen_forgets_everything_and_every_property_still_answers()
    {
        ChangeThroughTheApp("v1");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        RestoreBackupViewModel restore;

        using (var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { }))
        {
            unlock.StartRestoreCommand.Press();
            restore = unlock.Restore!;
            Enter(restore, _master);
            await restore.CheckAsync();
            Assert.True(restore.IsConfirming);
        }

        Assert.Empty(restore.Rows);
        Assert.Null(restore.Selected);
        Assert.Equal(0, restore.MaskedLength);
        Assert.True(restore.IsChoosing);
        Assert.Empty(restore.Taken);
        Assert.Empty(restore.Holds);
        Assert.Empty(restore.Replaces);
        Assert.False(restore.ConfirmCommand.CanExecute(null));

        // Expiry arriving after the screen has gone must do nothing, and must not throw.
        _clock.Advance(session.IdleTimeout + TimeSpan.FromSeconds(1));
        Assert.Empty(restore.Message);
    }

    /// <summary>Opening the panel and checking a copy announce what reads them, or a binding keeps the form.</summary>
    [Fact]
    public async Task Opening_the_panel_and_checking_a_copy_announce_the_lines_and_buttons_that_read_them()
    {
        ChangeThroughTheApp("v1");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });
        var raised = new List<string>();
        unlock.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);
        var asked = new List<string>();
        unlock.BrowseCommand.CanExecuteChanged += (_, _) => asked.Add("browse");
        unlock.CloseRestoreCommand.CanExecuteChanged += (_, _) => asked.Add("close");

        unlock.StartRestoreCommand.Press();

        string[] opened =
        [
            nameof(UnlockViewModel.Restore), nameof(UnlockViewModel.IsRestoring), nameof(UnlockViewModel.IsOpening),
            nameof(UnlockViewModel.OffersRestore),
        ];
        Assert.Empty(opened.Except(raised));
        Assert.Equal(["browse", "close"], asked.Distinct().Order(StringComparer.Ordinal));

        var restore = unlock.Restore!;
        raised.Clear();
        asked.Clear();
        restore.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);
        restore.CheckCommand.CanExecuteChanged += (_, _) => asked.Add("check");
        restore.ConfirmCommand.CanExecuteChanged += (_, _) => asked.Add("confirm");

        Enter(restore, _master);

        Assert.Contains(nameof(RestoreBackupViewModel.MaskedLength), raised);
        Assert.Contains("check", asked);

        raised.Clear();
        asked.Clear();
        await restore.CheckAsync();

        string[] checkedCopy =
        [
            nameof(RestoreBackupViewModel.IsChoosing), nameof(RestoreBackupViewModel.IsConfirming), nameof(RestoreBackupViewModel.Taken),
            nameof(RestoreBackupViewModel.Holds), nameof(RestoreBackupViewModel.Replaces),
        ];
        Assert.Empty(checkedCopy.Except(raised));
        Assert.Contains("confirm", asked);
        Assert.True(restore.ConfirmCommand.CanExecute(null));
    }

    // ------------------------------------------------------------------ fixtures

    /// <summary>Changes the password on the Entries screen and locks, which is a real save and so a real backup.</summary>
    [Fact]
    public Task Restoring_puts_Cancel_first() => HeadlessSession.On(async () =>
    {
        ChangeThroughTheApp("v1");

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock);
        using var unlock = new UnlockViewModel(session, _home, new FakeVaultFilePicker(), () => { });
        var window = new Window { Content = new UnlockView { DataContext = unlock } };
        window.Show();

        unlock.StartRestoreCommand.Press();
        Enter(unlock.Restore!, _master);
        await unlock.Restore!.CheckAsync();
        WindowInput.Drain();

        Assert.True(unlock.Restore!.IsConfirming);
        ConfirmationButtons.AssertCancelComesFirst(window);
        window.Close();
    });

    private void ChangeThroughTheApp(string password)
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(_vaultPath, master.Value));
        }

        using var countdown = new ClipboardCountdown(new FakeClipboard(), new ManualClock(AppClock.Start));
        using var entries = new EntriesViewModel(session, countdown);

        entries.Selected = entries.Rows.Single(row => row.Path == _entry);
        var detail = entries.Detail!;

        detail.EditCommand.Press();
        detail.NewPassword.Clear();

        foreach (var c in password)
        {
            detail.NewPassword.Type(c);
        }

        detail.SaveCommand.Press();

        session.Lock(VaultLockReason.Manual);

        // The lock saves the field types the unlock saw on a thread of its own, holding the vault's claim, and disposing waits for it only so long.
        session.LockFinished.Wait(TestContext.Current.CancellationToken);

        Assert.Equal(password, Read(_vaultPath));
    }

    private static async Task RestoreNewest(UnlockViewModel unlock)
    {
        unlock.StartRestoreCommand.Press();
        var restore = Assert.IsType<RestoreBackupViewModel>(unlock.Restore);

        Enter(restore, _master);
        await restore.CheckAsync();
        Assert.True(restore.IsConfirming, restore.Message);

        await restore.ConfirmAsync();

        // A restore that put the backup in place closes its form; one that didn't keeps it, saying why.
        Assert.True(unlock.Restore is null, unlock.Restore?.Message);
    }

    /// <summary>Moves every backup's stamp back an hour, so the next save is outside the floor.</summary>
    private void AgeBackups()
    {
        foreach (var backup in VaultBackups.List(_vaultPath).Reverse())
        {
            var stamp = (backup.TakenAt - TimeSpan.FromHours(1))
                .ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);

            File.Move(backup.Path, Path.Combine(Path.GetDirectoryName(backup.Path)!, $"vault.{stamp}.kdbx"));
        }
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
        foreach (var c in password)
        {
            unlock.Type(c);
        }
    }

    private static string Read(string path)
    {
        using var vault = ClaimedVault.Open(path, _master);
        return vault.Find(_entry)?.Password ?? throw new InvalidOperationException("no entry");
    }

    private static void DamageBody(string path)
    {
        var bytes = File.ReadAllBytes(path);

        for (var index = bytes.Length * 2 / 3; index < (bytes.Length * 2 / 3) + 64; index++)
        {
            bytes[index] ^= 0xFF;
        }

        File.WriteAllBytes(path, bytes);
    }

    private static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
