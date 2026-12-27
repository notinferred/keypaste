using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A file holding more versions of an item than the vault's limits loses the ones written first, whatever clocks stamped them:
/// the order in the file is the order written.
/// </summary>
[Trait("Level", "Integration")]
public sealed class HistoryOverLimitTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-overlimit-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Opening_keeps_the_versions_written_last(bool bySize)
    {
        HistoryOverLimitFile.Write(VaultPath, bySize);
        Assert.Equal(["v0", "v1", "v2"], HistoryOverLimitFile.VersionsIn(VaultPath));

        using var vault = ClaimedVault.Open(VaultPath, HistoryOverLimitFile.Password);

        Assert.Equal(["v1", "v2"], HistoryOverLimitFile.VersionsListed(vault));
    }

    [Fact]
    public void A_save_of_another_item_keeps_the_versions_written_last_in_the_file()
    {
        HistoryOverLimitFile.Write(VaultPath, bySize: false);

        using (var vault = ClaimedVault.Open(VaultPath, HistoryOverLimitFile.Password))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "servers", Title = "other", Password = "p" });
            vault.Save();
        }

        Assert.Equal(["v1", "v2"], HistoryOverLimitFile.VersionsIn(VaultPath));
    }

    /// <summary>The first save of an unlock keeps the file it replaces, so a version dropped at the open is still in that copy.</summary>
    [Fact]
    public void The_backup_that_save_makes_holds_every_version()
    {
        HistoryOverLimitFile.Write(VaultPath, bySize: false);

        using (var vault = ClaimedVault.Open(VaultPath, HistoryOverLimitFile.Password))
        {
            Assert.True(vault.UpdateEntry(vault.Find(HistoryOverLimitFile.Item)! with { Username = "v4" }));
            vault.Save();
        }

        Assert.Equal(["v0", "v1", "v2"], HistoryOverLimitFile.VersionsIn(Assert.Single(VaultBackups.List(VaultPath)).Path));
    }

    /// <summary>keypaste's own edit of an item within its limits trims by position, so a clock behind costs nothing there.</summary>
    [Fact]
    public void An_edit_at_the_limit_drops_the_version_written_first()
    {
        HistoryOverLimitFile.WithoutLimits(VaultPath, bySize: false);
        ForeignXml.Edit(VaultPath, HistoryOverLimitFile.Password, xml => xml.Replace("<HistoryMaxItems>-1<", "<HistoryMaxItems>3<", StringComparison.Ordinal));

        using (var vault = ClaimedVault.Open(VaultPath, HistoryOverLimitFile.Password))
        {
            Assert.True(vault.UpdateEntry(vault.Find(HistoryOverLimitFile.Item)! with { Username = "v4" }));
            vault.Save();
        }

        Assert.Equal(["v1", "v2", "v3"], HistoryOverLimitFile.VersionsIn(VaultPath));
    }
}
