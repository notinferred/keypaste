using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The app over a vault a person marked read-only: a change is refused with the reason and taken back, a lock saves no use count and says
/// nothing of it, and the same unlock writes again once the mark is off.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ReadOnlyVaultSessionTests
{
    private static readonly EntryName _example = new(string.Empty, "example");

    [Theory]
    [InlineData(ReadOnlyMark.File, "Read-only: this vault's file can't be written.")]
    [InlineData(ReadOnlyMark.Locked, "Read-only: this vault's file is locked.")]
    [InlineData(ReadOnlyMark.Folder, "Read-only: this vault's folder can't be written.")]
    public void A_change_is_refused_and_taken_back_and_made_once_the_mark_is_off(string kind, string note)
    {
        using var fixture = new TempVault();
        using var session = Unlocked(fixture.Path_, TempVault.Password, fixture.Home);
        var before = File.ReadAllBytes(fixture.Path_);
        Assert.True(session.Changes.Allowed);

        using (ReadOnlyMark.Put(kind, fixture.Path_))
        {
            Assert.Null(session.Changes.ReadOnlyNote);

            var write = session.Write(Star, starred => starred);

            Assert.Equal(WriteOutcome.Failed, write.Outcome);
            Assert.Equal(note, session.Changes.ReadOnlyNote);
            Assert.Equal($"Couldn't save: {ReadOnlyMark.Why(kind)}.", write.Problem("star it again"));
            Assert.Equal(ReadOnlyMark.Why(kind), write.Why);
            Assert.False(session.HasUnsaved);
            Assert.DoesNotContain(Favorites.Tag, session.Unlocked!.Tags(_example)!);
            Assert.Equal(before, File.ReadAllBytes(fixture.Path_));
        }

        Assert.Equal(WriteOutcome.Saved, session.Write(Star, starred => starred).Outcome);
        Assert.True(session.Changes.Allowed);
    }

    [Fact]
    public async Task A_lock_after_a_copy_leaves_the_file_and_says_nothing_was_lost()
    {
        using var fixture = new TempVault();
        using var session = Unlocked(fixture.Path_, TempVault.Password, fixture.Home);
        List<DroppedEdit> lost = [];
        session.NotSavedAtLock += (_, dropped) => lost.Add(dropped);
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, fixture.Path_);
        var before = File.ReadAllBytes(fixture.Path_);
        Assert.True(session.CountUse(_example));

        await session.LockAsync(VaultLockReason.Manual);
        await session.LockFinished.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Equal(before, File.ReadAllBytes(fixture.Path_));
        Assert.Empty(lost);
        Assert.False(session.TakeUsesNotSaved());
    }

    /// <summary>A vault that needs its first upgrade asks nothing it could not do: it opens to read, and stays as it was.</summary>
    [Fact]
    public void A_read_only_vault_that_needs_its_first_upgrade_opens_to_read()
    {
        using var fixture = new TempVault();
        var path = UpgradeFixture.Copy(Directory.CreateDirectory(Path.Combine(fixture.Home, "old")).FullName);
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, path);
        var before = File.ReadAllBytes(path);

        using (var session = Unlocked(path, UpgradeFixture.Password, fixture.Home))
        {
            Assert.Equal("Read-only: this vault's file can't be written.", session.Changes.ReadOnlyNote);
            Assert.NotNull(session.Unlocked!.Find(new EntryName("env/shop", "API_KEY")));
            Assert.Equal(SavedRead.Current, session.Unlocked.ReadSaved(out _));
            Assert.Equal(WriteOutcome.Failed, session.Write(vault => vault.AddTag(new EntryName("env/shop", "API_KEY"), Favorites.Tag), added => added).Outcome);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        mark.Dispose();
        using var again = new AppVaultSession(CheapKeyDerivation.Policy, TimeProvider.System, home: fixture.Home);
        using var master = TempVault.Secret(UpgradeFixture.Password);
        Assert.Equal(UnlockOutcome.NeedsUpgrade, again.TryUnlock(path, master.Value));
    }

    private static bool Star(Vault vault) => vault.AddTag(_example, Favorites.Tag);

    private static AppVaultSession Unlocked(string path, string password, string home)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, TimeProvider.System, home: home);
        using var master = TempVault.Secret(password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
        return session;
    }
}
