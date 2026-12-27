using System.Xml.Linq;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>What KeePassXC itself does with an item's history at the vault's limits, on files no keypaste trimmed.</summary>
[Trait("Level", "Process")]
public sealed class HistoryLimitsTests : IDisposable
{
    private static readonly KeePassXcKey _key = new(HistoryOverLimitFile.Password, null);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-keepassxc-limits-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Opening_and_editing_another_item_drops_nothing()
    {
        HistoryOverLimitFile.Write(VaultPath, bySize: false);
        KeePassXcCli.Run(_key, "add", VaultPath, "servers/other", "-u", "x");

        Assert.Equal(["v0", "v1", "v2"], Versions());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_edit_keeps_the_versions_written_last_whatever_their_clocks(bool bySize)
    {
        HistoryOverLimitFile.Write(VaultPath, bySize);
        KeePassXcCli.Run(_key, "edit", VaultPath, "servers/production", "-u", "v4");

        Assert.Equal(["v2", "v3"], Versions());
    }

    /// <summary>An item larger than the size limit keeps no history in KeePassXC either.</summary>
    [Fact]
    public void An_edit_of_an_item_larger_than_the_size_limit_leaves_it_no_history()
    {
        HistoryOverLimitFile.Write(VaultPath, bySize: true);
        var large = Path.Combine(_directory, "large.bin");
        var bytes = new byte[7_000_000];
        new Random(2).NextBytes(bytes);
        File.WriteAllBytes(large, bytes);
        KeePassXcCli.Run(_key, "attachment-import", VaultPath, "servers/production", "large.bin", large);
        KeePassXcCli.Run(_key, "edit", VaultPath, "servers/production", "-u", "v4");

        Assert.Empty(Versions());
    }

    private IReadOnlyList<string?> Versions() =>
        [.. XDocument.Parse(KeePassXcCli.Run(_key, "export", VaultPath, "-f", "xml")).Descendants("Entry")
            .Single(entry => entry.Parent!.Name != "History" && KeePassXcVault.StringValue(entry, "Title") == "production")
            .Elements("History").Elements("Entry").Select(version => KeePassXcVault.StringValue(version, "UserName"))];
}
