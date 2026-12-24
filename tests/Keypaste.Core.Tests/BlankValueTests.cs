using System.Text;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Import;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A value of only spaces, tabs or line breaks is a value: it is saved and read back as it was given, and stops no later save.</summary>
[Trait("Level", "Integration")]
public sealed class BlankValueTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _item = new("work", "router");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-blanks-").FullName;

    public BlankValueTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);
        vault.AddEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Username = "sam", Password = "p", Notes = "before" });
        vault.Save();
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(" ")]
    [InlineData("  ")]
    [InlineData("\t")]
    [InlineData("\n")]
    [InlineData(" \n\t\n ")]
    public void A_blank_value_is_kept_exactly_in_every_plain_place_and_in_history(string blank)
    {
        using (var vault = Open())
        {
            vault.EditItem(_item, new ItemEdit { Username = blank, Url = blank, Notes = blank });
            vault.SetFields(_item, [new FieldWrite("Region", blank, Protect: false, Type: FieldType.Text), new FieldWrite("Key", blank, Type: FieldType.Secret)]);
            vault.Save();
        }

        using (var vault = Open())
        {
            AssertHolds(vault);
            vault.EditItem(_item, new ItemEdit { Username = "kim", Url = "", Notes = "after" });
            vault.Save();
        }

        using var reopened = Open();
        var kept = reopened.ReadHistory(_item)![0].Fields;
        Assert.Equal((blank, blank, blank), (kept.Username, kept.Url, kept.Notes));
        Assert.Equal((blank, FieldType.Text), (reopened.ReadField(_item, "Region"), reopened.Fields(_item)!.Single(field => field.Name == "Region").Type));

        void AssertHolds(Vault vault)
        {
            var entry = vault.Find(_item)!;
            Assert.Equal((blank, blank, blank), (entry.Username, entry.Url, entry.Notes));
            Assert.Equal((blank, blank), (vault.ReadField(_item, "Region"), vault.ReadField(_item, "Key")));
        }
    }

    [Fact]
    public void A_blank_note_in_an_export_is_imported()
    {
        var path = Path.Combine(_directory, "export.csv");
        File.WriteAllText(path, "url,username,password,totp,extra,name,grouping,fav\r\nhttps://example.com,sam,p,,\"  \",new,,0\r\n", new UTF8Encoding(false));

        using (var vault = Open())
        {
            using var source = ExportImport.Open(path, ExportImport.Readers)!;
            source.Commit(vault, source.Plan(vault, "LastPass"), saving => saving.Save());
        }

        using var reopened = Open();
        Assert.Equal("  ", reopened.Find(new EntryName("LastPass", "new"))!.Notes);
    }

    [Fact]
    public async Task A_blank_value_an_agent_supplies_for_a_plain_field_is_saved()
    {
        using var owner = new SuppliedValueOwner();
        EntryName item = new("work", "github");
        owner.Vault.SetFields(item, [new FieldWrite("Separator", ",", Protect: false, Type: FieldType.Text)]);
        owner.Vault.Save();
        owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        owner.Channel.AnswerSupplied = _ => (0, true);

        var reply = await owner.SaveAsync(new SaveRequest { Item = "work/github", Field = "Separator", Reason = "a tab", Exposure = ["**"], Value = "\t" });

        Assert.True(reply.Decision == AuditDecision.Granted, reply.Reason);
        Assert.Equal("\t", owner.Reopened(vault => vault.ReadField(item, "Separator")));
    }

    private Vault Open() => ClaimedVault.Open(VaultPath, _master);
}
