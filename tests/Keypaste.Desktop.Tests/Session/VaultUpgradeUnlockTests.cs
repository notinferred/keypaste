using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Core.Upgrades;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app asks before a vault's first upgrade and leaves it locked and unchanged on Not now; Upgrade now upgrades it before anything reads
/// it and says so once, with the copy to show; a newer vault is refused.
/// </summary>
[Trait("Level", "Integration")]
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
            "keypaste upgraded this vault; update keypaste on every device that uses it.\n11 fields got a type; check the guesses.\n5 project variables moved to items of their own.",
            unlock.Notice,
            StringComparison.Ordinal);
        Assert.Null(session.TakeUpgradeNotice());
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
        Assert.True(unlock.IsAskingUpgrade);
        Assert.False(session.IsUnlocked);
        Assert.Equal(before, File.ReadAllBytes(path));

        await unlock.UpgradeNowAsync();

        Assert.False(unlock.UpgradeFailed);
        Assert.False(unlock.IsAskingUpgrade);
        Assert.True(session.IsUnlocked);
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(path));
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

    private static void Type(UnlockViewModel unlock)
    {
        foreach (var c in UpgradeFixture.Password)
        {
            unlock.Type(c);
        }
    }
}
