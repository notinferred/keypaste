using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using Keypaste.Core.Recommendations;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// keypaste's records in its own groups are marked as its own in the file, so other KeePass apps neither offer them to a browser
/// nor report them as weak passwords, and the marks make such a vault KDBX 4.1; an item's own marks leave it out of the same two.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultRecordMarksTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _keyRecord = "agent-rules";
    private const string _tokenNotes = """{"name":"ci"}""";

    private static readonly EntryName _github = new("Work", "github");
    private static readonly DateTimeOffset _checkedAt = new(2026, 7, 26, 14, 3, 11, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-record-marks-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    [Fact]
    public void A_vault_without_records_stays_KDBX_4_0()
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "Work", Password = "pw" });
            vault.Save();
        }

        Assert.Equal(0, MinorVersion());
    }

    [Fact]
    public void A_file_an_earlier_keypaste_wrote_is_marked_at_its_first_save_and_never_again()
    {
        SeedAsEarlierKeypaste();
        Assert.Equal(0, MinorVersion());
        var seeded = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        Read(database =>
        {
            foreach (var title in new[] { _keyRecord, "token" })
            {
                seeded[title] = Entry(database, title).LastModificationTime;
            }
        });

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            vault.Save();
        }

        Assert.Equal(1, MinorVersion());
        var marked = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        Read(database =>
        {
            var root = Group(database, ".keypaste");
            Assert.Equal("true", root.CustomData.Get("BrowserHideEntry"));
            Assert.StartsWith("keypaste's records for this vault.", root.Notes, StringComparison.Ordinal);

            var key = Entry(database, _keyRecord);
            Assert.False(key.QualityCheck);
            Assert.Equal("true", key.CustomData.Get("BrowserHideEntry"));
            Assert.Equal("A key keypaste keeps for this vault. keypaste reads and writes it; do not edit, move or delete it.", key.Strings.ReadSafe(PwDefs.NotesField));
            Assert.Equal(0u, key.History.UCount);

            // A token keeps its data in its notes, so its group's notes say what it is.
            var token = Entry(database, "token");
            Assert.False(token.QualityCheck);
            Assert.Equal(_tokenNotes, token.Strings.ReadSafe(PwDefs.NotesField));
            Assert.StartsWith("A scoped token's verifier", Group(database, "tokens").Notes, StringComparison.Ordinal);

            // A group keypaste did not write, by its exact name, is a person's, and keeps what it holds as it was.
            var person = Entry(database, "person's");
            Assert.True(person.QualityCheck);
            Assert.Null(person.CustomData.Get("BrowserHideEntry"));
            Assert.Equal(string.Empty, person.Strings.ReadSafe(PwDefs.NotesField));

            // Only what keypaste wrote is marked: an entry another app put in keypaste's own groups is left as it is.
            foreach (var title in new[] { "kept in keys", "loose" })
            {
                Assert.True(Entry(database, title).QualityCheck);
                Assert.Null(Entry(database, title).CustomData.Get("BrowserHideEntry"));
                Assert.Equal(string.Empty, Entry(database, title).Strings.ReadSafe(PwDefs.NotesField));
            }

            // The marks are no change to a record: its modification time stays, so they never outdate another copy's change to it.
            foreach (var entry in new[] { key, token })
            {
                var title = entry.Strings.ReadSafe(PwDefs.TitleField);
                Assert.Equal(seeded[title], entry.LastModificationTime);
                marked[title] = entry.LastModificationTime;
            }
        });

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "gitlab", GroupPath = "Work", Password = "pw" });
            vault.Save();
        }

        Read(database =>
        {
            foreach (var (title, at) in marked)
            {
                Assert.Equal(at, Entry(database, title).LastModificationTime);
                Assert.Equal(0u, Entry(database, title).History.UCount);
            }
        });
    }

    [Fact]
    public void A_record_is_never_offered_to_a_browser_reported_weak_or_listed()
    {
        SeedAsEarlierKeypaste();
        using var vault = ClaimedVault.Open(VaultPath, _master);
        vault.Save();

        Assert.Equal(SavedRead.Current, vault.ReadSavedBrowserItems(out var items));
        Assert.Equal(["github"], items!.Select(item => item.Name.Title));

        var report = PasswordHealthCheck.Check(vault, _checkedAt);
        Assert.Equal(["github"], report.Items.Select(item => item.Entry.Title));
        Assert.DoesNotContain(report.Findings, finding => finding.Entry.GroupPath.StartsWith(ReservedGroups.Root, StringComparison.Ordinal));

        Assert.DoesNotContain(vault.ReadEntries(), entry => ReservedGroups.IsReserved(entry.GroupPath));
    }

    [Fact]
    public void An_item_left_out_of_checks_and_hidden_from_browsers_keeps_both_marks_in_the_file_and_can_be_put_back()
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "Work", Password = "123456", Url = "https://github.com" });
            Assert.True(vault.SetLeftOutOfChecks(_github, leftOut: true));
            Assert.True(vault.SetHiddenFromBrowsers(_github, hidden: true));
            Assert.False(vault.SetLeftOutOfChecks(_github, leftOut: true));
            vault.Save();
        }

        Assert.Equal(1, MinorVersion());

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Equal(new ItemExclusions(LeftOutOfChecks: true, HiddenFromBrowsers: true), vault.ReadExclusions(_github));
            Assert.Equal(2, vault.ReadHistory(_github)!.Count);

            var report = PasswordHealthCheck.Check(vault, _checkedAt);
            Assert.Empty(report.Findings);
            Assert.True(Assert.Single(report.Items).LeftOut);

            Assert.Equal(SavedRead.Current, vault.ReadSavedBrowserItems(out var items));
            Assert.Equal(Keypaste.Core.Browser.BrowserNarrowing.Hidden, Assert.Single(items!).Narrowing);

            Assert.True(vault.SetLeftOutOfChecks(_github, leftOut: false));
            Assert.True(vault.SetHiddenFromBrowsers(_github, hidden: false));
            vault.Save();
        }

        Assert.Equal(0, MinorVersion());

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Equal(new ItemExclusions(false, false), vault.ReadExclusions(_github));
            Assert.Equal(PasswordProblem.Weak, Assert.Single(PasswordHealthCheck.Scan(vault, _checkedAt)).Problem);
        }
    }

    /// <summary>KeePassXC 2.6 left an item out of its reports with <c>KnownBad</c>; putting the item back in Security's checks drops it too.</summary>
    [Fact]
    public void Putting_an_item_back_in_the_checks_drops_KeePassXCs_older_mark()
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "Work", Password = "123456" });
            vault.Save();
        }

        InFile(database => Entry(database, "github").CustomData.Set("KnownBad", "true"));

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.True(vault.ReadExclusions(_github)!.LeftOutOfChecks);
            Assert.True(vault.SetLeftOutOfChecks(_github, leftOut: false));
            Assert.False(vault.ReadExclusions(_github)!.LeftOutOfChecks);
        }
    }

    /// <summary>A vault saved as KDBX 4.1 for its records keeps where a recycled entry came from, so Restore after a reopen finds its group.</summary>
    [Fact]
    public void A_KDBX_4_1_save_keeps_where_a_recycled_entry_came_from()
    {
        SeedAsEarlierKeypaste();

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_github, out _));
            vault.Save();
        }

        Assert.Equal(1, MinorVersion());
        Read(database => Assert.Equal(Group(database, "Work").Uuid, Entry(database, "github").PreviousParentGroup));

        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.Equal("Work", Assert.Single(reopened.ReadRecycled(), row => row.Title == "github").OriginalGroupPath);
    }

    /// <summary>A folder's own <c>BrowserHideEntry</c>, as KeePassXC sets it, hides the item whatever the item's own mark says.</summary>
    [Fact]
    public void An_item_in_a_folder_hidden_from_browsers_reads_as_hidden_by_its_folder()
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "Work", Password = "pw" });
            vault.Save();
        }

        InFile(database => Group(database, "Work").CustomData.Set("BrowserHideEntry", "true"));

        using var reopened = ClaimedVault.Open(VaultPath, _master);
        Assert.Equal(new ItemExclusions(false, false) { HiddenByFolder = true }, reopened.ReadExclusions(_github));
    }

    /// <summary>A vault as keypaste 1.0.0 left it: KDBX 4.0, its records unmarked, a token's data in its notes, and a person's own <c>.Keypaste</c> group.</summary>
    private void SeedAsEarlierKeypaste()
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "Work", Password = "a long and unguessable passphrase of many words", Url = "https://github.com" });
            vault.Save();
        }

        InFile(database =>
        {
            var root = Add(database.RootGroup, ".keypaste");
            var keys = Add(root, "keys");
            Add(keys, _keyRecord, "key", "123456", notes: null);
            Add(keys, "kept in keys", "key", "123456", notes: null);
            Add(root, "loose", "key", "123456", notes: null);
            Add(Add(root, "tokens"), "token", "count", "1", notes: _tokenNotes);
            Add(Add(database.RootGroup, ".Keypaste"), "person's", "key", "123456", notes: null);
        });
    }

    private static PwGroup Add(PwGroup parent, string name)
    {
        var group = new PwGroup(true, true, name, PwIcon.Folder);
        parent.AddGroup(group, true);
        return group;
    }

    private static void Add(PwGroup group, string title, string field, string password, string? notes)
    {
        var entry = new PwEntry(true, true);
        entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, title));
        entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, password));
        entry.Strings.Set(field, new ProtectedString(false, "value"));

        if (notes is not null)
        {
            entry.Strings.Set(PwDefs.NotesField, new ProtectedString(false, notes));
        }

        group.AddEntry(entry, true);
    }

    private int MinorVersion() => File.ReadAllBytes(VaultPath)[8];

    private void InFile(Action<PwDatabase> work) => Open(database =>
    {
        work(database);
        database.Save(null);
    });

    private void Read(Action<PwDatabase> check) => Open(check);

    private void Open(Action<PwDatabase> use)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_master), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(VaultPath), key, null);
            use(database);
        }
        finally
        {
            database.Close();
        }
    }

    private static PwGroup Group(PwDatabase database, string name) =>
        database.RootGroup.GetGroups(true).Single(group => group.Name == name);

    private static PwEntry Entry(PwDatabase database, string title) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title);
}
