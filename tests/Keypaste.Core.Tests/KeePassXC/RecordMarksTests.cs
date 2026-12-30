using System.Xml.Linq;
using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests.KeePassXC;

/// <summary>
/// A vault holding keypaste's records is KDBX 4.1, which KeePassXC 2.7 opens with every record and mark kept through its own save:
/// each record's note, <c>BrowserHideEntry</c> and <c>QualityCheck</c> off, and an item's own two marks. Runs where keepassxc-cli is
/// installed, which CI requires.
/// </summary>
[Trait("Level", "Process")]
public sealed class RecordMarksTests
{
    private const string _record = "agent-rules";
    private const string _recordValue = "SENTINEL-RECORD-156g";
    private const string _generated = "SENTINEL-GENERATED-156g";

    [Fact]
    public void KeePassXC_2_7_opens_a_KDBX_4_1_vault_of_records_and_keeps_every_record_and_mark_through_its_own_save()
    {
        Assert.True(KeePassXcCli.Version >= new Version(2, 7), $"law 14 is tested against KeePassXC 2.7 or later, not {KeePassXcCli.Version}");
        using var file = new KeePassXcVault();
        var item = new EntryName("work", "github");
        string generated;

        using (var vault = file.Create())
        {
            vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Password = "123456", Url = "https://github.com" });
            vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "gitlab", Password = "old" });
            Assert.True(vault.SetLeftOutOfChecks(item, leftOut: true));
            Assert.True(vault.SetHiddenFromBrowsers(item, hidden: true));
            Assert.True(vault.WriteRecord(new EntryName(ReservedGroups.Keys, _record), AcafIds.Agent, "key", _recordValue));
            using var value = new SecretBuffer();
            value.Append(_generated);
            generated = vault.KeepGenerated(value, vault.EntryUuid(item));
            vault.Save();
        }

        file.AssertKdbx4();
        Assert.Equal(1, File.ReadAllBytes(file.Path_)[8]);
        AssertMarked(file.Current());

        KeePassXcCli.Run("edit", file.Path_, "-u", "edited-in-keepassxc", "work/gitlab");

        AssertMarked(file.Current());
        Assert.Equal(1, File.ReadAllBytes(file.Path_)[8]);

        using (var vault = file.Open())
        {
            Assert.Equal(new ItemExclusions(LeftOutOfChecks: true, HiddenFromBrowsers: true), vault.ReadExclusions(item));
            Assert.Equal(_recordValue, Assert.Single(vault.ReadRecords(ReservedGroups.Keys, "key")).Value);
            Assert.Equal(generated, Assert.Single(vault.ReadGeneratorHistory()).Id);
            Assert.Equal("edited-in-keepassxc", vault.Find(new EntryName("work", "gitlab"))!.Username);
            vault.Save();
        }

        AssertMarked(file.Current());
    }

    /// <summary>The mark of a hidden note is the item's own data, which KeePassXC keeps when it saves the vault and when it edits the item.</summary>
    [Theory]
    [InlineData("work/github")]
    [InlineData("work/gitlab")]
    public void KeePassXC_keeps_which_notes_are_hidden_through_its_own_save(string edited)
    {
        using var file = new KeePassXcVault();
        var item = new EntryName("work", "github");

        using (var vault = file.Create())
        {
            vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "github", Password = "123456", Notes = "own lines" });
            vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "gitlab", Password = "old" });
            Assert.True(vault.SetFields(item, [new FieldWrite("Runbook", "custom lines", Type: FieldType.Note)]));
            Assert.True(vault.SetNoteHidden(item, "Notes", hidden: true));
            Assert.True(vault.SetNoteHidden(item, "Runbook", hidden: true));
            vault.Save();
        }

        KeePassXcCli.Run("edit", file.Path_, "-u", "edited-in-keepassxc", edited);

        Assert.Equal("[\"Notes\",\"Runbook\"]", CustomData(KeePassXcVault.Entry(file.Current(), "github"), "keypaste.hidden-notes"));
        using var reopened = file.Open();
        Assert.True(FieldDisplay.StartsHidden(reopened.NotesField(item)!, ItemKind.Login));
        Assert.True(FieldDisplay.StartsHidden(reopened.Fields(item)!.Single(field => field.Name == "Runbook"), ItemKind.Login));
    }

    /// <summary>What KeePassXC reads of the vault: each record noted, hidden from browsers and out of reports, the group hidden, and the item's own marks.</summary>
    private static void AssertMarked(XDocument export)
    {
        var group = export.Descendants("Group").Single(candidate => (string?)candidate.Element("Name") == ReservedGroups.Root);
        Assert.Equal("true", CustomData(group, "BrowserHideEntry"));

        var records = group.Descendants("Entry").ToList();
        Assert.Equal(2, records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal("False", (string?)record.Element("QualityCheck"));
            Assert.Equal("true", CustomData(record, "BrowserHideEntry"));
            Assert.EndsWith("keypaste reads and writes it; do not edit, move or delete it.", KeePassXcVault.StringValue(record, "Notes"), StringComparison.Ordinal);
        });
        Assert.Equal(_recordValue, KeePassXcVault.StringValue(KeePassXcVault.Entry(export, _record), "key"));
        Assert.Contains(records, record => KeePassXcVault.StringValue(record, "Password") == _generated);

        var item = KeePassXcVault.Entry(export, "github");
        Assert.Equal("False", (string?)item.Element("QualityCheck"));
        Assert.Equal("true", CustomData(item, "BrowserHideEntry"));
        Assert.Null(KeePassXcVault.Entry(export, "gitlab").Element("QualityCheck"));
    }

    private static string? CustomData(XElement element, string key) =>
        (string?)element.Elements("CustomData").Elements("Item").FirstOrDefault(item => (string?)item.Element("Key") == key)?.Element("Value");
}
