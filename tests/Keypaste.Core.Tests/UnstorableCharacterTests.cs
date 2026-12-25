using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Import;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A value the file keeps as plain text takes only the characters it can hold: any other is refused where it enters, naming the field, with
/// the vault's other changes free to be saved. A value the file protects holds every character, and an import leaves out only the character.
/// </summary>
[Trait("Level", "Integration")]
public sealed class UnstorableCharacterTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _held = "secret\u0001text";
    private const string _rule = "holds a character keypaste can't store";

    private static readonly EntryName _item = new("work", "router");
    private static readonly EntryName _other = new("work", "mail");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-unstorable-").FullName;

    public UnstorableCharacterTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);
        vault.AddEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Username = "sam", Password = "p", Notes = "before" });
        vault.AddEntry(new VaultEntry { GroupPath = _other.GroupPath, Title = _other.Title, Username = "sam", Password = "p", Notes = "" });
        vault.SetFields(_item, [new FieldWrite("PLAIN", "before", Protect: false), new FieldWrite("HIDDEN", _held, Protect: true)]);
        vault.Save();
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("add", "Notes")]
    [InlineData("create", "Username")]
    [InlineData("create a field", "PLAIN")]
    [InlineData("replace", "Website")]
    [InlineData("edit a username", "Username")]
    [InlineData("edit notes", "Notes")]
    [InlineData("edit a field", "PLAIN")]
    [InlineData("unhide a field in an edit", "HIDDEN")]
    [InlineData("set a field", "PLAIN")]
    [InlineData("unhide a field", "HIDDEN")]
    [InlineData("browser", "Username")]
    public void A_plain_value_is_refused_where_it_enters_and_the_other_changes_are_saved(string writer, string field)
    {
        using var vault = Open();
        vault.EditItem(_other, new ItemEdit { Username = "kim" });
        var made = new VaultEntry { GroupPath = "work", Title = "new", Username = "sam", Password = "p" };

        var refusal = Assert.Throws<VaultException>(() =>
        {
            switch (writer)
            {
                case "add":
                    vault.AddEntry(made with { GroupPath = "another", Notes = _held });
                    break;
                case "create":
                    vault.CreateEntry(made with { Username = _held }, [], []);
                    break;
                case "create a field":
                    vault.CreateEntry(made, [new FieldWrite("PLAIN", _held, Protect: false)], []);
                    break;
                case "replace":
                    vault.UpdateEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Url = _held });
                    break;
                case "edit a username":
                    vault.EditItem(_item, new ItemEdit { Username = _held });
                    break;
                case "edit notes":
                    vault.EditItem(_item, new ItemEdit { Title = "renamed", Notes = _held });
                    break;
                case "edit a field":
                    vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("PLAIN", "PLAIN", _held)] });
                    break;
                case "unhide a field in an edit":
                    vault.EditItem(_item, new ItemEdit { Fields = [new FieldEdit("HIDDEN", "HIDDEN", Protect: false)] });
                    break;
                case "set a field":
                    vault.SetFields(_item, [new FieldWrite("HIDDEN", "changed"), new FieldWrite("PLAIN", _held)]);
                    break;
                case "unhide a field":
                    vault.SetFields(_item, [new FieldWrite("HIDDEN", null, Protect: false)]);
                    break;
                default:
                    vault.AddBrowserLogin(made with { Username = _held }, draft: false);
                    break;
            }

            vault.Save();
        });

        Assert.Equal($"The {field} field {_rule}. Delete that character, or type the text again.", refusal.Message);
        vault.Save();

        using var reopened = Open();
        Assert.Equal("kim", reopened.Find(_other)!.Username);
        Assert.Equal("before", reopened.Find(_item)!.Notes);
        Assert.Equal("before", reopened.ReadField(_item, "PLAIN"));
        Assert.Equal(_held, reopened.ReadField(_item, "HIDDEN"));
        Assert.Empty(reopened.ReadHistory(_item)!.Skip(1));
        Assert.Null(reopened.Find(new EntryName("work", "new")));
        Assert.DoesNotContain("another", reopened.ReadGroupPaths());
    }

    /// <summary>Half an emoji and U+FFFF are no control characters, so only this rule refuses them.</summary>
    [Fact]
    public void A_name_is_refused_wherever_one_is_given()
    {
        using var vault = Open();

        // An attribute's text can't hold half an emoji.
        foreach (var name in (string[])["half \ud83d", "none \uffff"])
        {
            RefusesName(vault, name);
        }
    }

    private static void RefusesName(Vault vault, string name)
    {
        Assert.False(VaultNameRules.IsValidTitle(name, out var title));
        Assert.Equal($"the item title {_rule}", title);
        Assert.False(VaultNameRules.IsValidGroupName(name, out _));
        Assert.False(VaultNameRules.IsValidAttachmentName(name, out _));
        Assert.False(FieldNameRules.IsWritable(name, out var field));
        Assert.Equal($"the field name {_rule}", field);
        Assert.False(TagRules.IsValid(name, out var tag));
        Assert.Equal($"a tag {_rule}", tag);
        Assert.Equal(OrganizeOutcome.NameRefused, vault.RenameEntry(_item, name, out _));
        Assert.Throws<VaultException>(() => vault.AddEntry(new VaultEntry { GroupPath = name, Title = "new" }));
        Assert.DoesNotContain(vault.ReadGroupPaths(), path => path.StartsWith(name[..4], StringComparison.Ordinal));
    }

    [Fact]
    public void Text_the_file_can_hold_is_taken()
    {
        const string text = "tab\tline\nemoji \ud83d\ude00 \u0085";

        using (var vault = Open())
        {
            vault.EditItem(_item, new ItemEdit { Notes = text, Password = _held });
            vault.Save();
        }

        using var reopened = Open();
        Assert.Equal(text, reopened.Find(_item)!.Notes);
        Assert.Equal(_held, reopened.Find(_item)!.Password);
    }

    /// <summary>A vault that protects its notes holds the character, and a copy into one that doesn't can't: the save names the item, and an edit frees it.</summary>
    [Fact]
    public void An_item_copied_from_another_vault_with_one_is_named_at_the_save_and_an_edit_frees_the_vault()
    {
        var source = Path.Combine(_directory, "source.kdbx");
        File.Copy(VaultPath, source);
        ProtectNotes(source);
        using var vault = Open();
        var before = File.ReadAllBytes(VaultPath);

        using (var opened = KdbxImport.Open(source, _master, null))
        {
            opened.ApplyTo(vault, opened.DefaultPlan(vault, "copied"));
        }

        var copied = vault.ReadEntries().Select(EntryName.Of).Single(name => name.GroupPath.StartsWith("copied", StringComparison.Ordinal) && name.Title == _item.Title);
        var refusal = Assert.Throws<VaultException>(vault.Save);
        Assert.Equal($"keypaste did not save: the Notes field of 'router' {_rule}. Edit the item to delete that character, then save again.", refusal.Message);
        Assert.Equal(before, File.ReadAllBytes(VaultPath));

        vault.EditItem(copied, new ItemEdit { Notes = "after" });
        vault.Save();

        using var reopened = Open();
        Assert.Equal("after", reopened.Find(copied)!.Notes);
        Assert.True(reopened.RestoreRevision(copied, 0));
        Assert.Equal("secrettext", reopened.Find(copied)!.Notes);
    }

    [Fact]
    public void An_export_lands_without_the_character_and_says_which_text_had_one()
    {
        var file = Path.Combine(_directory, "export.csv");
        File.WriteAllText(file, $"url,username,password,totp,extra,name,grouping,fav\r\nhttps://example.com,sam,{_held},,{_held},new,,0\r\nhttps://example.org,kim,p,,fine,second,,0\r\n");

        using (var vault = Open())
        {
            using var source = ExportImport.Open(file, ExportImport.Readers)!;
            var plan = source.Plan(vault, "LastPass");

            var loss = Assert.Single(plan.Losses);
            Assert.Equal(("a character in the notes", "keypaste can't store it"), (loss.Part, loss.Reason));
            source.Commit(vault, plan, saving => saving.Save());
        }

        using var reopened = Open();
        Assert.Equal("secrettext", reopened.Find(new EntryName("LastPass", "new"))!.Notes);
        Assert.Equal(_held, reopened.Find(new EntryName("LastPass", "new"))!.Password);
        Assert.Equal("fine", reopened.Find(new EntryName("LastPass", "second"))!.Notes);
    }

    private Vault Open() => ClaimedVault.Open(VaultPath, _master);

    private static void ProtectNotes(string path)
    {
        PwDatabase database = new();
        KeePassLib.Keys.CompositeKey key = new();
        key.AddUserKey(new KeePassLib.Keys.KcpPassword(_master));
        database.Open(KeePassLib.Serialization.IOConnectionInfo.FromPath(path), key, null);
        database.MemoryProtection.ProtectNotes = true;
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == _item.Title)
            .Strings.Set(PwDefs.NotesField, new ProtectedString(true, _held));
        database.Save(null);
        database.Close();
    }
}
