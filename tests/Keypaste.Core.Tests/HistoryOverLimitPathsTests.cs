using Keypaste.Core.Import;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The rule of <see cref="HistoryOverLimitTests"/> where a lock's save, a merge, an upgrade or an import carries the versions.</summary>
[Trait("Level", "Integration")]
public sealed class HistoryOverLimitPathsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-overlimit-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string FilePath => Path.Combine(_directory, "file.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A copy's use is saved at a lock with no edit made, so nobody changed the item.</summary>
    [Fact]
    public void A_save_that_edits_nothing_keeps_the_versions_written_last_in_the_file()
    {
        HistoryOverLimitFile.Write(VaultPath, bySize: false);

        using (var vault = ClaimedVault.Open(VaultPath, HistoryOverLimitFile.Password))
        {
            Assert.True(vault.CountUse(HistoryOverLimitFile.Item, DateTimeOffset.UtcNow));
            Assert.True(vault.SaveUses());
        }

        Assert.Equal(["v1", "v2"], HistoryOverLimitFile.VersionsIn(VaultPath));
    }

    /// <summary>The open copy never held v2: only the other program's file does, and the merge's own open drops it.</summary>
    [Fact]
    public void A_merge_keeps_the_versions_the_other_program_wrote_last()
    {
        HistoryOverLimitFile.WithoutLimits(FilePath, bySize: false);
        File.Copy(FilePath, VaultPath);
        ForeignEdit.InFile(VaultPath, HistoryOverLimitFile.Password, database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single();
            entry.History.RemoveAt(2);
        });
        HistoryOverLimitFile.Limit(FilePath, bySize: false);

        using (var open = ClaimedVault.Open(VaultPath, HistoryOverLimitFile.Password))
        using (var file = ClaimedVault.Open(FilePath, HistoryOverLimitFile.Password))
        {
            Assert.Equal(VaultMergeOutcome.Merged, open.MergeInto(file, out _));
            file.Save();
        }

        Assert.Equal(["v1", "v2"], HistoryOverLimitFile.VersionsIn(FilePath));
    }

    [Fact]
    public void An_upgrade_keeps_the_versions_written_last()
    {
        HistoryOverLimitFile.Write(VaultPath, bySize: false);

        using (var vault = ClaimedVault.Open(VaultPath, HistoryOverLimitFile.Password))
        {
            Assert.NotNull(VaultUpgrade.Run(vault));
        }

        Assert.Equal(["v1", "v2"], HistoryOverLimitFile.VersionsIn(VaultPath));
    }

    /// <summary>The item arrives whole from a vault without limits; the save into a vault with them is what trims it.</summary>
    [Fact]
    public void A_save_after_an_import_keeps_the_versions_written_last()
    {
        HistoryOverLimitFile.WithoutLimits(FilePath, bySize: false);
        HistoryOverLimitFile.Write(VaultPath, bySize: false);
        EntryName imported = new("moved/servers", "production");

        using (var vault = ClaimedVault.Open(VaultPath, HistoryOverLimitFile.Password))
        {
            Assert.True(vault.RemoveEntry(HistoryOverLimitFile.Item, out _) is DeletionOutcome.Recycled);
            Assert.True(vault.PurgeRecycled(vault.ReadRecycled().Single().Id));

            using (var source = KdbxImport.Open(FilePath, HistoryOverLimitFile.Password, null))
            {
                source.ApplyTo(vault, source.DefaultPlan(vault, "moved"));
            }

            Assert.Equal(["v0", "v1", "v2"], HistoryOverLimitFile.VersionsListed(vault, imported));
            vault.Save();
            Assert.Equal(["v1", "v2"], HistoryOverLimitFile.VersionsListed(vault, imported));
        }
    }
}
