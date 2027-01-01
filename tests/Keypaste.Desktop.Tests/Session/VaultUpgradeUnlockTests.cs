using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Core.Upgrades;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app asks before a vault's first upgrade and leaves it locked and unchanged on Not now; Upgrade now upgrades it before anything reads
/// it and says so once, with the copy to show; a newer vault is refused.
/// </summary>
[Trait("Level", "Integration")]
[Collection(nameof(UnexpectedErrors))]
public sealed class VaultUpgradeUnlockTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-upgrade-unlock-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task The_form_asks_first_and_not_now_leaves_the_vault_locked_and_unchanged()
    {
        var path = UpgradeFixture.Copy(_directory);
        var before = File.ReadAllBytes(path);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: Path.Combine(_directory, "home"));
        using var unlock = new UnlockViewModel(session, Path.Combine(_directory, "home"), new FakeVaultFilePicker(), () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);

        await unlock.UnlockAsync();

        Assert.True(unlock.IsAskingUpgrade);
        Assert.False(unlock.IsOpening);
        Assert.Equal(UpgradeNotice.Ask(path), unlock.UpgradeAsk);
        Assert.Contains(VaultBackups.DirectoryFor(path), unlock.UpgradeAsk, StringComparison.Ordinal);
        Assert.Contains(UpgradeNotice.OldDevices, unlock.UpgradeAsk, StringComparison.Ordinal);
        Assert.False(session.IsUnlocked);

        unlock.NotNowCommand.Execute(null);

        Assert.False(unlock.IsAskingUpgrade);
        Assert.False(session.IsUnlocked);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(VaultBackups.List(path));
    }

    [Fact]
    public async Task Upgrade_now_upgrades_the_vault_and_the_notice_names_each_change_once()
    {
        var path = UpgradeFixture.Copy(_directory);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: Path.Combine(_directory, "home"));
        using var unlock = new UnlockViewModel(session, Path.Combine(_directory, "home"), new FakeVaultFilePicker(), () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);
        await unlock.UnlockAsync();

        await unlock.UpgradeNowAsync();

        Assert.True(session.IsUnlocked);
        var kept = Assert.Single(VaultBackups.List(path), backup => backup.KeptApart);
        Assert.Equal(kept.Path, unlock.UpgradeBackup);
        Assert.StartsWith(
            "Vault upgraded. Update keypaste on your other devices.\n11 fields got a type: check the guesses.\n5 project variables became items of their own.",
            unlock.Notice,
            StringComparison.Ordinal);
        Assert.Equal(default, session.TakeUpgrade());
        Assert.Null(session.Unlocked!.Find(UpgradeFixture.Home));
        Assert.Equal("sk-live-1", session.Unlocked.ReadField(new EntryName("env/shop", "API_KEY"), "API_KEY"));
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(path));
    }

    /// <summary>The ask holds the typed password, so a lock while it waits takes that back: Upgrade now opens nothing, and the vault asks for its password.</summary>
    [Fact]
    public async Task Upgrade_now_after_a_lock_opens_nothing_and_forgets_the_password()
    {
        var path = UpgradeFixture.Copy(_directory);
        var before = File.ReadAllBytes(path);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: Path.Combine(_directory, "home"));
        using var unlock = new UnlockViewModel(session, Path.Combine(_directory, "home"), new FakeVaultFilePicker(), () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);
        await unlock.UnlockAsync();
        Assert.True(unlock.IsAskingUpgrade);

        session.Lock(VaultLockReason.Slept);
        await unlock.UpgradeNowAsync();

        Assert.False(session.IsUnlocked);
        Assert.Equal((false, 0), (unlock.IsAskingUpgrade, unlock.MaskedLength));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    /// <summary>An upgrade that can't save the file keeps the ask, with Try again, and the vault locked and unchanged; Try again upgrades it once it can.</summary>
    [Fact]
    public async Task An_upgrade_that_cant_save_keeps_the_ask_and_try_again_upgrades_it()
    {
        var path = UpgradeFixture.Copy(_directory);
        var before = File.ReadAllBytes(path);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: Path.Combine(_directory, "home"));
        using var unlock = new UnlockViewModel(session, Path.Combine(_directory, "home"), new FakeVaultFilePicker(), () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);
        await unlock.UnlockAsync();

        // A file where the copy kept before the upgrade must go stops the save on every platform, as a folder keypaste can't write does.
        var backups = VaultBackups.DirectoryFor(path);
        File.WriteAllText(backups, "not a directory");
        await unlock.UpgradeNowAsync();
        File.Delete(backups);

        Assert.True(unlock.UpgradeFailed);
        Assert.Equal("Couldn’t save the upgrade. Check the file can be written.", unlock.UpgradeProblem);
        Assert.True(unlock.IsAskingUpgrade);
        Assert.False(session.IsUnlocked);
        Assert.Equal(before, File.ReadAllBytes(path));

        await unlock.UpgradeNowAsync();

        Assert.False(unlock.UpgradeFailed);
        Assert.False(unlock.IsAskingUpgrade);
        Assert.True(session.IsUnlocked);
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(path));
    }

    /// <summary>
    /// The upgrade is asked about one vault with its password held. Turning to another vault, a new one or a backup is Not now: the question and
    /// the password go, so Upgrade now can never try them on the vault chosen next.
    /// </summary>
    [Theory]
    [InlineData("another", false)]
    [InlineData("another", true)]
    [InlineData("file", false)]
    [InlineData("new", false)]
    [InlineData("new", true)]
    [InlineData("backup", true)]
    public async Task Turning_elsewhere_ends_the_ask_and_forgets_the_password(string to, bool failed)
    {
        var path = UpgradeFixture.Copy(_directory);
        var home = Path.Combine(_directory, "home");
        var other = Path.Combine(_directory, "other.kdbx");
        File.Copy(path, other);
        var before = File.ReadAllBytes(path);
        var backups = VaultBackups.DirectoryFor(path);
        File.WriteAllText(backups, "not a directory");
        var picker = new FakeVaultFilePicker { ExistingPath = other, NewPath = Path.Combine(_directory, "new.kdbx") };
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home);
        using var unlock = new UnlockViewModel(session, home, picker, () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);
        await unlock.UnlockAsync();

        if (failed)
        {
            await unlock.UpgradeNowAsync();
            Assert.True(unlock.UpgradeFailed);
        }

        File.Delete(backups);
        Assert.True(unlock.IsAskingUpgrade);
        Assert.True(unlock.MaskedLength > 0);

        switch (to)
        {
            case "another":
                Assert.True(unlock.Offer(other));
                Assert.Equal(other, unlock.SelectedPath);
                break;
            case "file":
                Assert.True(unlock.BrowseCommand.CanExecute(null));
                Assert.True(await unlock.BrowseAsync());
                Assert.Equal(other, unlock.SelectedPath);
                break;
            case "new":
                Assert.True(unlock.StartCreateCommand.CanExecute(null));
                await unlock.StartCreateAsync();
                Assert.True(unlock.IsCreating);
                break;
            default:
                Directory.CreateDirectory(backups);
                File.Copy(path, Path.Combine(backups, "vault.20261216T194700Z.kdbx"));
                unlock.SelectedPath = null;
                Assert.True(unlock.Offer(path));
                Type(unlock);
                await unlock.UnlockAsync();
                Assert.True(unlock.IsAskingUpgrade);
                Assert.True(unlock.OffersRestore);
                Assert.True(unlock.StartRestoreCommand.CanExecute(null));
                unlock.StartRestoreCommand.Press();
                Assert.True(unlock.IsRestoring);
                break;
        }

        Assert.Equal((false, false, 0), (unlock.IsAskingUpgrade, unlock.UpgradeFailed, unlock.MaskedLength));
        await unlock.UpgradeNowAsync();
        Assert.False(session.IsUnlocked);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(before, File.ReadAllBytes(other));
    }

    /// <summary>While the upgrade runs it reads the password and writes the file, so nothing turns away from it: the links are off and a vault chosen anyway is not taken.</summary>
    [Fact]
    public async Task Nothing_turns_away_from_a_running_upgrade()
    {
        var path = UpgradeFixture.Copy(_directory);
        var home = Path.Combine(_directory, "home");
        var other = Path.Combine(_directory, "other.kdbx");
        File.Copy(path, other);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home);
        using var unlock = new UnlockViewModel(session, home, new FakeVaultFilePicker(), () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);
        await unlock.UnlockAsync();
        List<(bool Create, bool Browse, string? Chosen)> running = [];
        unlock.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(unlock.Busy) && unlock.Busy && running.Count == 0)
            {
                unlock.SelectedPath = other;
                running.Add((unlock.StartCreateCommand.CanExecute(null), unlock.BrowseCommand.CanExecute(null), unlock.SelectedPath));
            }
        };

        await unlock.UpgradeNowAsync();

        Assert.Equal((false, false, path), Assert.Single(running));
        Assert.True(session.IsUnlocked);
        Assert.Equal(path, session.VaultPath);
        Assert.NotEqual(VaultFormat.Written, UpgradeFixture.FormatIn(other));
    }

    [Fact]
    public void A_vault_a_newer_keypaste_wrote_is_not_unlocked()
    {
        var path = UpgradeFixture.Copy(_directory);
        UpgradeFixture.WriteFormat(path, "2");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: Path.Combine(_directory, "home"));

        Assert.Equal(UnlockOutcome.NewerFormat, session.TryUnlock(path, UpgradeFixture.Password, asksBeforeUpgrade: true));
        Assert.Null(session.Unlocked);
    }

    [Fact]
    public void A_vault_with_a_damaged_format_mark_says_so_at_the_unlock()
    {
        var path = UpgradeFixture.Copy(_directory);
        UpgradeFixture.WriteFormat(path, "abc");
        var home = Path.Combine(_directory, "home");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home);
        using var unlock = new UnlockViewModel(session, home, new FakeVaultFilePicker(), () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);

        unlock.UnlockCommand.Press();

        Assert.Equal("The mark that says which format this vault is in is damaged, so keypaste can't read it. KeePassXC still opens it, and you can restore a backup in keypaste.", unlock.Message);
        Assert.False(session.IsUnlocked);
    }

    /// <summary>1.1.2 could not open this vault again once KeePassXC merged its two copies.</summary>
    [Fact]
    public async Task A_merged_vault_a_released_keypaste_could_no_longer_open_opens()
    {
        var path = UpgradeFixture.CopyMerged(_directory);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: Path.Combine(_directory, "home"));
        using var unlock = new UnlockViewModel(session, Path.Combine(_directory, "home"), new FakeVaultFilePicker(), () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);

        await unlock.UnlockAsync();

        Assert.True(session.IsUnlocked);
        Assert.Equal("key-1", session.Unlocked!.ReadField(new EntryName("env/shop", "API_KEY"), "API_KEY"));
    }

    /// <summary>An error nobody expected, in a vault's first upgrade or a later one: the person is told the upgrade failed, a crash report is kept, the vault stays locked and as it was, and its claim is free.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task An_unexpected_error_in_the_upgrade_fails_it_and_leaves_the_vault_locked_and_unchanged(bool first, bool reports)
    {
        var path = first ? UpgradeFixture.Copy(_directory) : UpgradeFixture.CopyMerged(_directory);
        var home = Path.Combine(_directory, "home");
        var before = File.ReadAllBytes(path);
        var clock = new FailingClock(new ManualClock(AppClock.Start));
        using var crashes = new CrashReporting(home, new DesktopPreferences(home), endpoint: null);
        Assert.Null(crashes.SetSending(reports));
        crashes.HookUpgrades();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: home);
        using var unlock = new UnlockViewModel(session, home, new FakeVaultFilePicker(), () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);

        if (first)
        {
            await unlock.UnlockAsync();
            Assert.True(unlock.IsAskingUpgrade);
        }

        clock.Fails = true;
        await (first ? unlock.UpgradeNowAsync() : unlock.UnlockAsync());
        clock.Fails = false;

        Assert.False(session.IsUnlocked);
        Assert.Equal(first, unlock.UpgradeFailed);
        Assert.Equal(
            "keypaste couldn’t upgrade this vault. The file wasn’t changed." + (reports ? " A crash report was kept." : string.Empty),
            first ? unlock.UpgradeProblem : unlock.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(VaultBackups.List(path));
        Assert.Equal(reports ? 1 : 0, crashes.Waiting().Count);

        foreach (var report in crashes.Waiting().Select(waiting => waiting.Text))
        {
            Assert.Contains("\"kind\":\"unexpected\",\"site\":\"VaultUpgrade.Run\"", report, StringComparison.Ordinal);
            Assert.Contains("\"type\":\"System.InvalidOperationException\"", report, StringComparison.Ordinal);
            Assert.DoesNotContain(FailingClock.Message, report, StringComparison.Ordinal);
        }

        using (var other = Core.Ownership.VaultClaim.TryAcquire(home, path, Core.Ownership.OwnerKind.CommandLine, out var claim, out _) ? claim : null)
        {
            Assert.NotNull(other);
        }

        if (!first)
        {
            Type(unlock);
        }

        await (first ? unlock.UpgradeNowAsync() : unlock.UnlockAsync());
        Assert.True(session.IsUnlocked);
    }

    private int TimesTheConversionAsks(string path)
    {
        var copy = Path.Combine(_directory, "counted.kdbx");
        File.Copy(path, copy);
        var clock = new FailingClock(new ManualClock(AppClock.Start)) { Fails = true, LetsThrough = int.MaxValue };
        using var vault = ClaimedVault.Open(copy, UpgradeFixture.Password, clock);
        clock.LetsThrough = int.MaxValue;
        vault.ConvertToCurrentFormat();
        return int.MaxValue - clock.LetsThrough;
    }

    /// <summary>An error nobody expected once the upgrade was being saved: nothing says the file can't be written, and nothing says it was not changed.</summary>
    [Fact]
    public async Task An_unexpected_error_as_the_upgrade_is_saved_says_nothing_of_the_file()
    {
        var path = UpgradeFixture.Copy(_directory);
        var home = Path.Combine(_directory, "home");
        var clock = new FailingClock(new ManualClock(AppClock.Start)) { LetsThrough = TimesTheConversionAsks(path) };
        using var crashes = new CrashReporting(home, new DesktopPreferences(home), endpoint: null);
        crashes.HookUpgrades();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: home);
        using var unlock = new UnlockViewModel(session, home, new FakeVaultFilePicker(), () => { });
        Assert.True(unlock.Offer(path));
        Type(unlock);
        await unlock.UnlockAsync();

        clock.Fails = true;
        await unlock.UpgradeNowAsync();
        clock.Fails = false;

        Assert.False(session.IsUnlocked);
        Assert.Equal("keypaste couldn’t upgrade this vault. A crash report was kept.", unlock.UpgradeProblem);
        Assert.Single(crashes.Waiting());

        await unlock.UpgradeNowAsync();
        Assert.True(session.IsUnlocked);
    }

    private static void Type(UnlockViewModel unlock)
    {
        foreach (var c in UpgradeFixture.Password)
        {
            unlock.Type(c);
        }
    }
}
