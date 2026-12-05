using KeePassLib;
using KeePassLib.Security;
using Keypaste.App.ViewModels;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests;

/// <summary>
/// One rule gives an item its kind, and every reader shares it: the app's rows and places, agents' searches (<c>find_access</c>'s index),
/// their rules' field categories and smart groups give each entry of one table the same kind, whichever app wrote it.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ItemKindsTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _number = "SENTINEL-KIND-NUMBER";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-item-kinds-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>An entry as another KeePass app wrote it: what it holds, and the kind the rule gives it.</summary>
    private sealed record Written(string Title, ItemKind Expected, PwIcon Icon = PwIcon.Key, bool CustomIcon = false, string[]? Tags = null, string? Kept = null, string Username = "", string Url = "", string Password = "", string Notes = "");

    private static readonly Written[] _table =
    [
        new("world icon", ItemKind.Login, PwIcon.World, Password: "p"),
        new("multikeys icon", ItemKind.ApiKey, PwIcon.MultiKeys, Password: "p"),
        new("disk icon", ItemKind.Database, PwIcon.Disk, Password: "p"),
        new("server icon", ItemKind.Server, PwIcon.NetworkServer, Password: "p"),
        new("notepad icon", ItemKind.SecureNote, PwIcon.Notepad, Password: "p"),
        new("money icon", ItemKind.Card, PwIcon.Money, Password: "p"),
        new("identity icon", ItemKind.Identity, PwIcon.Identity, Password: "p"),
        new("terminal icon", ItemKind.SshKey, PwIcon.TerminalEncrypted, Password: "p"),
        new("wireless icon", ItemKind.Wifi, PwIcon.IRCommunication, Password: "p"),
        new("console icon", ItemKind.Environment, PwIcon.Console, Password: "p"),
        new("card tag", ItemKind.Card, PwIcon.World, Tags: ["Credit Card"], Username: "u"),
        new("identity tag", ItemKind.Identity, Tags: ["identity"], Password: "p"),
        new("custom icon", ItemKind.None, PwIcon.Money, CustomIcon: true, Password: "p"),
        new("custom icon login", ItemKind.Login, PwIcon.Money, CustomIcon: true, Username: "u"),
        new("username only", ItemKind.Login, Username: "u", Password: "p"),
        new("website only", ItemKind.Login, Url: "https://example.com"),
        new("notes only", ItemKind.SecureNote, Notes: "n"),
        new("password only", ItemKind.None, Password: "p"),
        new("blank", ItemKind.None),
        new("project password", ItemKind.Environment, Tags: ["env:acme:prod"], Password: "p"),
        new("project login", ItemKind.Login, Tags: ["env:acme"], Username: "u", Password: "p"),
        new("kept over icon and tag", ItemKind.ApiKey, PwIcon.Money, Tags: ["Credit Card"], Kept: "api_key", Password: "p"),
        new("kept unknown", ItemKind.Login, Kept: "rocket", Username: "u"),
        new("kept none", ItemKind.Card, Tags: ["Credit Card"], Kept: "none", Password: "p"),
    ];

    [Fact]
    public void Every_reader_gives_each_entry_the_same_kind()
    {
        var path = Path.Combine(_directory, "kinds.kdbx");
        using (var created = ClaimedVault.Create(path, _master))
        {
            created.Save();
        }

        Write(path);

        using var vault = ClaimedVault.Open(path, _master);
        AssertEveryReaderGivesTheTablesKind(vault);
    }

    /// <summary>
    /// The kind a save keeps for each entry without one is the kind every reader already gave it, so no agent's rule moves, and
    /// the save gives no entry a new modification time or history version.
    /// </summary>
    [Fact]
    public void A_save_keeps_each_inferred_kind_and_every_reader_still_gives_the_same_kind()
    {
        var path = Path.Combine(_directory, "kept.kdbx");
        using (var created = ClaimedVault.Create(path, _master))
        {
            created.Save();
        }

        Write(path);
        var before = Stored(path);

        using (var vault = ClaimedVault.Open(path, _master))
        {
            vault.Save();
        }

        var after = Stored(path);
        foreach (var written in _table)
        {
            var expected = written.Kept ?? (written.Expected == ItemKind.None ? null : ItemKinds.Name(written.Expected));
            Assert.Equal((written.Title, expected), (written.Title, after[written.Title].Kept));
            Assert.Equal((written.Title, before[written.Title].Modified, before[written.Title].Versions), (written.Title, after[written.Title].Modified, after[written.Title].Versions));
        }

        using var reopened = ClaimedVault.Open(path, _master);
        AssertEveryReaderGivesTheTablesKind(reopened);
    }

    private static void AssertEveryReaderGivesTheTablesKind(Vault vault)
    {
        var source = new VaultCredentialSource(() => vault);
        Assert.Equal(SavedRead.Current, vault.ReadSavedIndex(showsUsername: true, showsLinkedHosts: false, out var index));
        var smart = SmartGroups.ItemsOf(vault);

        foreach (var written in _table)
        {
            var name = new EntryName(string.Empty, written.Title);
            var entry = vault.Find(name)!;
            var indexed = index!.Single(item => item.Listing.Name.Title == written.Title);
            var smartItem = smart.Single(item => item.Name.Title == written.Title);
            var tags = written.Tags ?? [];
            var expectedCategory = tags.Any(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.Member) ? FieldCategory.ProjectVariable
                : written.Expected == ItemKind.Card ? FieldCategory.Card
                : written.Expected == ItemKind.Identity ? FieldCategory.Identity
                : FieldCategory.CustomField;

            Assert.Equal((written.Title, written.Expected), (written.Title, entry.Kind));
            Assert.Equal((written.Title, SmartGroups.KindName(written.Expected)), (written.Title, EntryKinds.Of(entry).ToString()));
            Assert.Equal((written.Title, written.Expected), (written.Title, indexed.Kind));
            Assert.Contains(AccessIndex.Find(index!, new AccessQuery(Kind: written.Expected), limit: _table.Length), found => found.Entry.Listing.Name.Title == written.Title);
            Assert.Equal((written.Title, expectedCategory), (written.Title, FieldCategories.Of("Number", source.Tags(name), source.Kind(name), source.IsProtected(name, "Number"))));
            Assert.Equal((written.Title, SmartGroups.KindName(written.Expected)), (written.Title, smartItem.Kind));
            Assert.True(SmartGroups.Matches(SmartGroups.New("kind", [new SmartCondition(SmartRule.KindIs, SmartGroups.KindName(written.Expected))]), smartItem, DateTimeOffset.UtcNow, TimeZoneInfo.Utc), written.Title);
        }
    }

    /// <summary>Each entry's kept kind, modification time and number of history versions, by title, as another KeePass app reads them.</summary>
    private static Dictionary<string, (string? Kept, DateTime Modified, uint Versions)> Stored(string path)
    {
        Dictionary<string, (string?, DateTime, uint)> stored = [];
        ForeignEdit.InFile(path, _master, database =>
        {
            foreach (var entry in database.RootGroup.GetEntries(true))
            {
                stored[entry.Strings.ReadSafe(PwDefs.TitleField)] = (entry.CustomData.Get(ItemKinds.CustomDataKey), entry.LastModificationTime, entry.History.UCount);
            }
        });
        return stored;
    }

    /// <summary>Writes the table's entries as another KeePass app does, each with a protected Number field.</summary>
    private static void Write(string path) => ForeignEdit.InFile(path, _master, database =>
    {
        var custom = new PwUuid(true);
        database.CustomIcons.Add(new PwCustomIcon(custom, [0x89, 0x50, 0x4E, 0x47]));

        foreach (var written in _table)
        {
            PwEntry entry = new(true, true);
            entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, written.Title));
            entry.Strings.Set(PwDefs.UserNameField, new ProtectedString(false, written.Username));
            entry.Strings.Set(PwDefs.UrlField, new ProtectedString(false, written.Url));
            entry.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, written.Password));
            entry.Strings.Set(PwDefs.NotesField, new ProtectedString(false, written.Notes));
            entry.Strings.Set("Number", new ProtectedString(true, _number));
            entry.IconId = written.Icon;

            if (written.CustomIcon)
            {
                entry.CustomIconUuid = custom;
            }

            foreach (var tag in written.Tags ?? [])
            {
                entry.AddTag(tag);
            }

            if (written.Kept is { } kept)
            {
                entry.CustomData.Set(ItemKinds.CustomDataKey, kept);
            }

            database.RootGroup.AddEntry(entry, true);
        }
    });
}
