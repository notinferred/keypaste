using System.Security.Cryptography;
using System.Text;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Approval;
using Keypaste.Core.Import;
using Keypaste.Core.Internal;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A value the file keeps as plain text comes back from XML with <c>\n</c> for <c>\r\n</c> and a lone <c>\r</c>, so keypaste gives it those line
/// ends as it saves. A value the file protects keeps its own.
/// </summary>
[Trait("Level", "Integration")]
public sealed class LineEndTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _key = "-----BEGIN PRIVATE KEY-----\r\nMC4CAQAwBQYDK2VwBCIEIA==\r\n-----END PRIVATE KEY-----\r\n";

    private static readonly EntryName _item = new("work", "router");
    private static readonly EntryName _other = new("work", "mail");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-line-ends-").FullName;
    private readonly ManualClock _clock = new();

    public LineEndTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master, _clock);
        vault.AddEntry(new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Username = "sam", Password = "p", Notes = "before" });
        vault.AddEntry(new VaultEntry { GroupPath = _other.GroupPath, Title = _other.Title, Username = "sam", Password = "p", Notes = "" });
        vault.Save();
    }

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("add")]
    [InlineData("edit")]
    [InlineData("replace")]
    [InlineData("import")]
    public void Notes_with_another_systems_line_ends_are_saved_from_every_writer(string writer)
    {
        const string written = "one\r\ntwo\rthree\nfour\r\n\r\nfive\r";
        const string kept = "one\ntwo\nthree\nfour\n\nfive\n";
        var name = writer is "add" or "import" ? new EntryName(writer == "import" ? "LastPass" : "work", "new") : _item;

        using (var vault = Open())
        {
            switch (writer)
            {
                case "add":
                    vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Username = "", Password = "", Notes = written });
                    break;
                case "edit":
                    vault.EditItem(name, new ItemEdit { Notes = written });
                    break;
                case "replace":
                    vault.UpdateEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Username = "sam", Password = "p", Notes = written });
                    break;
                default:
                    Import(vault, written);
                    break;
            }

            vault.Save();
            Assert.Equal(kept, vault.Find(name)!.Notes);
            vault.EditItem(_other, new ItemEdit { Username = "kim" });
            vault.Save();
        }

        using var reopened = Open();
        Assert.Equal(kept, reopened.Find(name)!.Notes);
        Assert.Equal("kim", reopened.Find(_other)!.Username);
    }

    /// <summary>What a file protects is written as bytes, so a private key, a Note and any protected field are kept to the letter.</summary>
    [Fact]
    public void A_protected_value_keeps_its_own_line_ends_and_a_plain_one_takes_the_files()
    {
        using (var vault = Open())
        {
            vault.SetFields(_item,
            [
                new FieldWrite("Key", _key, Type: FieldType.PrivateKey),
                new FieldWrite("Runbook", "a\r\nb\rc\nd", Type: FieldType.Note),
                new FieldWrite("Certificate", "a\r\nb", Type: FieldType.Certificate),
                new FieldWrite("Plain", "a\r\nb\rc", Protect: false),
            ]);
            vault.Save();
        }

        using var reopened = Open();
        Assert.Equal(_key, reopened.ReadField(_item, "Key"));
        Assert.Equal("a\r\nb\rc\nd", reopened.ReadField(_item, "Runbook"));
        Assert.Equal("a\r\nb", reopened.ReadField(_item, "Certificate"));
        Assert.Equal("a\nb\nc", reopened.ReadField(_item, "Plain"));
    }

    /// <summary>A type shown in the clear holds for the value keypaste typed, and the file's line ends are the same value: the type stays, in the item and in a version put back.</summary>
    [Theory]
    [InlineData(FieldType.Text)]
    [InlineData(FieldType.Url)]
    [InlineData(FieldType.Email)]
    [InlineData(FieldType.Date)]
    [InlineData(FieldType.Checkbox)]
    public void A_plain_field_keeps_its_type_when_it_takes_the_files_line_ends(FieldType type)
    {
        using (var vault = Open())
        {
            vault.SetFields(_item, [new FieldWrite("Region", "old\r\nlines", Protect: false, Type: type), new FieldWrite("Other", "x", Type: FieldType.Secret)]);
            vault.SetFields(_item, [new FieldWrite("Region", "new\r\nlines\r", Protect: false, Type: type)]);
            vault.Save();
            Assert.Equal((type, false), TypeOf(vault, _item, "Region"));
        }

        using var reopened = Open();
        Assert.Equal((type, false), TypeOf(reopened, _item, "Region"));
        Assert.Equal((FieldType.Secret, true), TypeOf(reopened, _item, "Other"));

        var versions = reopened.ReadHistory(_item)!;
        var old = versions.Single(version => version.CustomFields.Any(field => field.Name == "Region"));
        Assert.True(reopened.RestoreRevision(_item, versions.ToList().IndexOf(old)));
        Assert.Equal("old\nlines", reopened.ReadField(_item, "Region"));
        Assert.Equal((type, false), TypeOf(reopened, _item, "Region"));
    }

    [Fact]
    public void A_project_variable_and_an_identitys_address_keep_their_types()
    {
        EntryName variable = new("env/shop", "BANNER");
        EntryName identity = new("work", "sam");

        using (var vault = Open())
        {
            vault.AddEntry(new VaultEntry { GroupPath = variable.GroupPath, Title = variable.Title, Username = "", Password = "", Notes = "" });
            vault.SetFields(variable, [new FieldWrite("BANNER", "one\r\ntwo", Protect: false, Type: FieldType.Text)]);
            vault.AddEntry(new VaultEntry { GroupPath = identity.GroupPath, Title = identity.Title, Username = "", Password = "", Notes = "", Kind = ItemKind.Identity });
            vault.SetFields(identity, [new FieldWrite(KindFieldNames.Address, "1 High Street\r\nLeeds", Protect: false, Type: FieldType.Text)]);
            vault.Save();
        }

        using var reopened = Open();
        Assert.Equal((FieldType.Text, false), TypeOf(reopened, variable, "BANNER"));
        Assert.Equal((FieldType.Text, false), TypeOf(reopened, identity, KindFieldNames.Address));
    }

    /// <summary>Who typed or supplied a value is bound to that value too, and still holds for it with the file's line ends.</summary>
    [Fact]
    public void A_value_an_agent_supplied_or_asked_for_still_says_so()
    {
        TypedMark mark = new("claude-code", "Claude Code", new DateOnly(2027, 1, 2));

        using (var vault = Open())
        {
            vault.EditItem(_item, new ItemEdit { Notes = "one\r\ntwo" });
            vault.SetFields(_item, [new FieldWrite("Region", "one\r\ntwo", Protect: false, Type: FieldType.Text)]);
            vault.MarkSuppliedBy(_item, PwDefs.NotesField, mark);
            vault.MarkTypedFor(_item, "Region", mark);
            vault.Save();
        }

        using var reopened = Open();
        Assert.Equal(mark, reopened.SuppliedBy(_item, PwDefs.NotesField));
        Assert.Equal(mark, reopened.TypedFor(_item, "Region"));
        Assert.Null(reopened.SuppliedBy(_item, "Region"));
    }

    /// <summary>A value another program put there never had the type, and changing its line ends gives it none.</summary>
    [Fact]
    public void A_type_that_no_longer_held_is_not_brought_back()
    {
        const string stored = """[{"name":"Region","type":"text","fingerprint":"AAAAAAAAAAAAAAAAAAAAAA=="}]""";
        PwEntry entry = new(true, true);
        entry.Strings.Set("Region", new ProtectedString(false, "one\r\ntwo"));
        entry.CustomData.Set("keypaste.fields", stored);

        KeePassInterop.GiveLineEndsTheFileKeeps(entry, ["Region"]);

        Assert.Equal("one\ntwo", entry.Strings.ReadSafe("Region"));
        Assert.Equal(stored, entry.CustomData.Get("keypaste.fields"));
    }

    /// <summary>A mark made for a value another program has since replaced names nobody, and changing the new value's line ends doesn't bind it again.</summary>
    [Theory]
    [InlineData("keypaste.supplied-by")]
    [InlineData("keypaste.typed-for")]
    public void A_mark_that_no_longer_held_is_not_brought_back(string marks)
    {
        var stored = MarkOf("Region", "another value");
        PwEntry entry = new(true, true);
        entry.Strings.Set("Region", new ProtectedString(false, "one\r\ntwo"));
        entry.CustomData.Set(marks, stored);

        KeePassInterop.GiveLineEndsTheFileKeeps(entry, ["Region"]);

        Assert.Equal("one\ntwo", entry.Strings.ReadSafe("Region"));
        Assert.Equal(stored, entry.CustomData.Get(marks));
    }

    /// <summary>Two copies of a vault that each save the same marked notes with the file's line ends write the same mark, so merging them finds no conflict.</summary>
    [Fact]
    public void Two_copies_that_each_renewed_a_mark_merge_without_a_conflict()
    {
        const string lines = "one\r\ntwo";
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            database.MemoryProtection.ProtectNotes = true;
            Entry(database).Strings.Set(PwDefs.NotesField, new ProtectedString(true, lines));
            Entry(database).CustomData.Set("keypaste.supplied-by", MarkOf(PwDefs.NotesField, lines));
        });
        var copyPath = Path.Combine(_directory, "copy.kdbx");
        File.Copy(VaultPath, copyPath);

        foreach (var path in new[] { VaultPath, copyPath })
        {
            using var copy = ClaimedVault.Open(path, _master, _clock);
            copy.AddEntry(new VaultEntry { Title = Path.GetFileName(path), Password = "p" });
            copy.Save();
        }

        using var vault = Open();
        var merge = vault.MergeConflictedCopy(copyPath, save: false, TestContext.Current.CancellationToken);

        Assert.Equal(VaultMergeSaveOutcome.Unchanged, merge.Outcome);
        Assert.Empty(merge.Report!.Conflicts);
        Assert.True(merge.Report.TookFromOpenCopy);
        Assert.Equal("one\ntwo", vault.Find(_item)!.Notes);
        Assert.Equal("claude-code", vault.SuppliedBy(_item, PwDefs.NotesField)!.Agent);
    }

    /// <summary>
    /// A file whose notes are protected, as KeePass on Windows writes one with that setting on, brings their <c>\r\n</c> in, in the item and its
    /// versions. KeePassLib writes them in plain text again, so any save has to give them the file's line ends, and changes nothing else.
    /// </summary>
    [Fact]
    public void A_file_that_already_holds_such_notes_saves_again_with_every_line_and_date_kept()
    {
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            database.MemoryProtection.ProtectNotes = true;
            var entry = Entry(database);
            entry.Strings.Set(PwDefs.NotesField, new ProtectedString(true, "old\r\nlines"));
            entry.CreateBackup(null);
            entry.Strings.Set(PwDefs.NotesField, new ProtectedString(true, "new\r\nlines\ralone"));
        });
        var modified = ForeignEdit.Read(VaultPath, _master, database => Entry(database).LastModificationTime);

        using (var vault = Open())
        {
            Assert.Equal("new\r\nlines\ralone", vault.Find(_item)!.Notes);
            vault.EditItem(_other, new ItemEdit { Username = "kim" });
            vault.Save();
        }

        var (notes, versions, after) = ForeignEdit.Read(VaultPath, _master, database =>
            (Entry(database).Strings.ReadSafe(PwDefs.NotesField), Entry(database).History.Select(version => version.Strings.ReadSafe(PwDefs.NotesField)).ToList(), Entry(database).LastModificationTime));
        Assert.Equal("new\nlines\nalone", notes);
        Assert.Equal(["old\nlines"], versions);
        Assert.Equal(modified, after);

        using var reopened = Open();
        Assert.True(reopened.NotesField(_item)!.IsMarkedHidden);
    }

    /// <summary>The read-back still refuses a note whose line break was lost, the smallest change of this kind.</summary>
    [Fact]
    public void A_save_that_would_lose_a_line_break_is_refused()
    {
        using (var vault = Open())
        {
            vault.EditItem(_item, new ItemEdit { Notes = "one two" });
            vault.Save();
        }

        var joined = File.ReadAllBytes(VaultPath);

        using (var vault = Open())
        {
            vault.EditItem(_item, new ItemEdit { Notes = "one\r\ntwo" });
            vault.AfterSerializing = _ => [.. joined];

            var failure = Assert.Throws<VaultException>(vault.Save);
            Assert.Contains("not the open vault", failure.Message, StringComparison.Ordinal);
        }

        Assert.Equal(joined, File.ReadAllBytes(VaultPath));
    }

    private void Import(Vault vault, string notes)
    {
        var path = Path.Combine(_directory, "export.csv");
        File.WriteAllText(path, $"url,username,password,totp,extra,name,grouping,fav\r\nhttps://example.com,sam,p,,\"{notes}\",new,,0\r\n", new UTF8Encoding(false));
        using var source = ExportImport.Open(path, ExportImport.Readers)!;
        source.Commit(vault, source.Plan(vault, "LastPass"), saving => saving.Save());
    }

    private static (FieldType? Type, bool Hidden) TypeOf(Vault vault, EntryName name, string field)
    {
        var held = vault.Fields(name)!.Single(held => held.Name == field);
        return (held.Type, FieldTypes.StartsHidden(held, vault.Find(name)!.Kind));
    }

    /// <summary>A mark as keypaste stores it, bound to this value: a salt, then the value's keyed hash cut to 16 bytes.</summary>
    private static string MarkOf(string field, string value)
    {
        var salt = new byte[16];
        var check = $"{Convert.ToBase64String(salt)}.{Convert.ToBase64String(HMACSHA256.HashData(salt, Encoding.UTF8.GetBytes(value)).AsSpan(0, 16))}";
        return $$$"""{"{{{field}}}":{"agent":"claude-code","client":"Claude Code","on":"2027-01-02","check":"{{{check}}}"}}""";
    }

    private Vault Open() => ClaimedVault.Open(VaultPath, _master, _clock);

    private static PwEntry Entry(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == _item.Title);
}
