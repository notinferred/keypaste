using System.Text;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Import;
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

    private Vault Open() => ClaimedVault.Open(VaultPath, _master, _clock);

    private static PwEntry Entry(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == _item.Title);
}
