using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>Smart groups live in the root group's custom data, which KeePassXC keeps through its own saves, in a file still KDBX 4.0.</summary>
[Trait("Level", "Process")]
public sealed class SmartGroupsRoundTripTests
{
    [Fact]
    public void KeePassXC_keeps_keypastes_smart_groups_through_its_own_save()
    {
        using var file = new KeePassXcVault();
        SmartGroup[] groups = [SmartGroups.New("work", [new(SmartRule.TagIs, "work")]), SmartGroups.New("Expiring", [new(SmartRule.ExpiresWithin, "30")])];

        using (var vault = file.Create())
        {
            vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Password = "github-value" });
            vault.WriteSmartGroups(groups);
            vault.Save();
        }

        var root = KeePassXcCli.Export(file.Path_).Descendants("Root").Single().Element("Group")!;
        Assert.Contains(root.Element("CustomData")!.Elements("Item"), item => (string?)item.Element("Key") == SmartGroups.CustomDataKey);

        // KeePassXC writes the whole file again, so what it keeps of the root group is what it read.
        KeePassXcCli.Run("mkdir", file.Path_, "toolmade");

        using (var vault = file.Open())
        {
            Assert.Equal(groups, vault.ReadSmartGroups());
            Assert.Contains("toolmade", vault.ReadGroupPaths());
        }

        file.AssertKdbx4();
        Assert.Equal(["github-value"], KeePassXcCli.Show(file.Path_, "Work/github", "Password"));
    }
}
