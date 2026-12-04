using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>The kind keypaste keeps for an item KeePassXC made reaches KeePassXC unchanged in time and history, and KeePassXC's own edit keeps it.</summary>
[Trait("Level", "Process")]
public sealed class KindsTests
{
    [Fact]
    public void A_save_keeps_the_kind_of_KeePassXCs_item_with_no_new_time_or_version_and_KeePassXCs_edit_keeps_it()
    {
        using var file = new KeePassXcVault();
        using (var vault = file.Create())
        {
            vault.Save();
        }

        KeePassXcCli.Run("mkdir", file.Path_, "work");
        KeePassXcCli.Run("add", file.Path_, "work/github", "-u", "alice", "--url", "https://github.com");
        var before = Written(file);
        Assert.Null(before.Kind);

        using (var vault = file.Open())
        {
            vault.Save();
        }

        Assert.Equal(before with { Kind = "login" }, Written(file));

        KeePassXcCli.Run("edit", file.Path_, "-u", "bob", "work/github");

        Assert.Equal("login", Written(file).Kind);
        using var reopened = file.Open();
        Assert.Equal(ItemKind.Login, reopened.Find(new EntryName("work", "github"))!.Kind);
    }

    /// <summary>The entry's kept kind, modification time and number of history versions, as KeePassXC exports them.</summary>
    private static (string? Kind, string Modified, int Versions) Written(KeePassXcVault file)
    {
        var entry = KeePassXcCli.Export(file.Path_).Descendants("Entry").First(each => KeePassXcVault.StringValue(each, "Title") == "github");
        var kind = entry.Element("CustomData")?.Elements("Item").FirstOrDefault(item => (string?)item.Element("Key") == ItemKinds.CustomDataKey)?.Element("Value")?.Value;
        return (kind, entry.Element("Times")!.Element("LastModificationTime")!.Value, entry.Element("History")?.Elements("Entry").Count() ?? 0);
    }
}
