using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Core.Upgrades;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>The app's unlock upgrades a vault keypaste 1.0.2 wrote before anything reads it, and says so once; a newer vault is refused.</summary>
[Trait("Level", "Integration")]
public sealed class VaultUpgradeUnlockTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-upgrade-unlock-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void An_unlock_upgrades_the_vault_and_keeps_its_notice_for_the_shell_once()
    {
        var path = UpgradeFixture.Copy(_directory);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: Path.Combine(_directory, "home"));

        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, UpgradeFixture.Password));

        var notice = session.TakeUpgradeNotice();
        Assert.NotNull(notice);
        Assert.StartsWith("keypaste upgraded this vault to its new format.", notice, StringComparison.Ordinal);
        Assert.Contains(Assert.Single(VaultBackups.List(path), backup => backup.KeptApart).Path, notice, StringComparison.Ordinal);
        Assert.EndsWith(UpgradeNotice.OldDevices, notice, StringComparison.Ordinal);
        Assert.Null(session.TakeUpgradeNotice());
        Assert.Null(session.Unlocked!.Find(UpgradeFixture.Home));
        Assert.Equal("sk-live-1", session.Unlocked.ReadField(new EntryName("env/shop", "API_KEY"), "API_KEY"));
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(path));
    }

    [Fact]
    public void A_vault_a_newer_keypaste_wrote_is_not_unlocked()
    {
        var path = UpgradeFixture.Copy(_directory);
        UpgradeFixture.WriteFormat(path, "2");
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: Path.Combine(_directory, "home"));

        Assert.Equal(UnlockOutcome.NewerFormat, session.TryUnlock(path, UpgradeFixture.Password));
        Assert.Null(session.Unlocked);
    }
}
