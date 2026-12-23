using System.Security.Cryptography;
using System.Text;
using KeePassLib;
using Keypaste.Core.Import;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The icons another KeePass app stores in a vault stay in the file byte for byte, with their names and dates and on the items, folders
/// and earlier revisions that show them, whatever keypaste does to the vault. keypaste never opens one, so a stored icon need not be a picture.
/// </summary>
/// <remarks>Every icon is read back from the saved file through KeePassLib, as another KeePass app reads it.</remarks>
[Trait("Level", "Integration")]
public sealed class VaultStoredIconTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly EntryName _site = new("Work", "northwind.dev");
    private static readonly EntryName _sharing = new(string.Empty, "fabrikam.com");
    private static readonly EntryName _plain = new(string.Empty, "Home router");
    private static readonly DateTime _seeded = new(2026, 7, 26, 14, 0, 0, DateTimeKind.Utc);

    private static readonly Stored _picture = new("site", new PwUuid(true), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3], new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc));
    private static readonly Stored _earlier = new(string.Empty, new PwUuid(true), Encoding.UTF8.GetBytes("<svg>not a picture KeePass writes</svg>"), null);
    private static readonly Stored _folder = new("a large one", new PwUuid(true), RandomNumberGenerator.GetBytes(400 * 1024), null);
    private static readonly Stored _unused = new("on nothing", new PwUuid(true), [0], null);

    private readonly ManualClock _clock = new(new DateTimeOffset(_seeded.AddHours(1)));
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-stored-icon-tests-").FullName;

    private string VaultPath => Path.Combine(_directory, "icons.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Editing_and_saving_keeps_every_icon_and_what_shows_it()
    {
        Seed();

        using (var vault = Open())
        {
            Assert.True(vault.UpdateEntry(_site, new VaultEntry { Title = _site.Title, GroupPath = _site.GroupPath, Username = "sam", Password = "changed", Kind = ItemKind.Card }));
            Assert.Equal(OrganizeOutcome.Renamed, vault.RenameEntry(_sharing, "contoso.com", out _));
            vault.AddEntry(new VaultEntry { Title = "added", Password = "pw", Kind = ItemKind.Login });
            vault.Save();
        }

        AssertAllHeld();
        AssertShown(_site.Title, _picture);
        AssertShown("contoso.com", _picture);
        AssertShown(_plain.Title, null);
        AssertShown("added", null);
        Assert.Contains(_earlier.Id, Read(database => Entry(database, _site.Title).History.Select(revision => revision.CustomIconUuid).ToList()));
        Assert.Equal(_folder.Id, Read(database => Entry(database, _site.Title).ParentGroup.CustomIconUuid));
    }

    [Fact]
    public void Moving_copying_deleting_and_restoring_keeps_every_icon_and_what_shows_it()
    {
        Seed();

        using (var vault = Open())
        {
            Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "Elsewhere", out _));
            Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(_sharing, "Elsewhere", out _));
            Assert.Equal(GroupOutcome.Moved, vault.MoveGroup("Work", "Elsewhere", out var moved));
            EntryName site = new(moved, _site.Title);
            Assert.Equal(OrganizeOutcome.Copied, vault.CloneEntry(site, out var copy, out _));
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(site, out var recycled));
            vault.Save();

            AssertAllHeld();
            AssertShown(_site.Title, _picture);
            AssertShown(copy!.Title, _picture);

            Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(recycled));
            vault.Save();
        }

        AssertAllHeld();
        AssertShown(_site.Title, _picture);
        AssertShown(_sharing.Title, _picture);
        Assert.Equal((_folder.Id, "Elsewhere"), Read(database => (Entry(database, _site.Title).ParentGroup.CustomIconUuid, Entry(database, _site.Title).ParentGroup.ParentGroup.Name)));
    }

    /// <summary>An item of a folder another app put in Trash whole comes back into a folder made again, which shows the icon the recycled one had.</summary>
    [Fact]
    public void Restoring_an_item_of_a_recycled_folder_makes_the_folder_again_with_its_icon()
    {
        Seed();

        using (var vault = Open())
        {
            vault.RecycleGroupUnchecked(_site.GroupPath);
            Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(Assert.Single(vault.ReadRecycled()).Id));
            Assert.NotNull(vault.Find(_site));
            vault.Save();
        }

        AssertAllHeld();
        AssertShown(_site.Title, _picture);
        Assert.Equal((_site.GroupPath, _folder.Id), Read(database => (Entry(database, _site.Title).ParentGroup.Name, Entry(database, _site.Title).ParentGroup.CustomIconUuid)));
    }

    /// <summary>The other program stores an icon of its own meanwhile, on an item this copy didn't change.</summary>
    [Fact]
    public void A_merge_keeps_the_files_icons_and_one_another_program_added()
    {
        Seed();
        Stored added = new("theirs", new PwUuid(true), RandomNumberGenerator.GetBytes(64), _seeded);
        using var open = Open();
        Assert.True(open.UpdateEntry(new VaultEntry { Title = _site.Title, GroupPath = _site.GroupPath, Username = "sam", Password = "mine" }));
        ForeignEdit.InFile(VaultPath, _master, database => database.CustomIcons.Add(added.Icon()));
        ForeignEdit.Apply(VaultPath, _master, _plain.Title, _seeded.AddHours(2), entry => entry.CustomIconUuid = added.Id);

        var merged = open.MergeAnotherSave();
        using var copy = merged.Copy;

        Assert.Equal((VaultMergeSaveOutcome.Saved, string.Empty), (merged.Outcome, merged.Reason));
        AssertAllHeld(added);
        AssertShown(_site.Title, _picture);
        AssertShown(_plain.Title, added);
        Assert.Equal("mine", Read(database => Entry(database, _site.Title).Strings.ReadSafe(PwDefs.PasswordField)));
    }

    /// <summary>The other program deleted an item this copy changed since, and its icon with it, so the merge keeps the item and brings the icon back.</summary>
    [Fact]
    public void A_merge_brings_back_the_icon_of_an_item_only_the_open_copy_holds()
    {
        Seed();
        using var open = Open();
        Assert.True(open.UpdateEntry(new VaultEntry { Title = _site.Title, GroupPath = _site.GroupPath, Username = "sam", Password = "mine" }));
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            var site = Entry(database, _site.Title);
            site.ParentGroup.Entries.Remove(site);
            database.DeletedObjects.Add(new PwDeletedObject(site.Uuid, _seeded.AddMinutes(30)));
            Entry(database, _sharing.Title).CustomIconUuid = PwUuid.Zero;
            database.CustomIcons.RemoveAll(icon => icon.Uuid.Equals(_picture.Id) || icon.Uuid.Equals(_earlier.Id));
        });

        var merged = open.MergeAnotherSave();
        using var copy = merged.Copy;

        Assert.Equal((VaultMergeSaveOutcome.Saved, string.Empty), (merged.Outcome, merged.Reason));
        AssertAllHeld();
        AssertShown(_site.Title, _picture);
    }

    /// <summary>The other program deleted a folder and its icon, and this copy added an item to it, so the merge keeps the folder and brings its icon back.</summary>
    [Fact]
    public void A_merge_brings_back_the_icon_of_a_folder_only_the_open_copy_holds()
    {
        Seed();
        using var open = Open();
        open.AddEntry(new VaultEntry { Title = "added", GroupPath = _site.GroupPath, Password = "mine" });
        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            var site = Entry(database, _site.Title);
            var folder = site.ParentGroup;
            folder.ParentGroup.Groups.Remove(folder);
            database.DeletedObjects.Add(new PwDeletedObject(site.Uuid, _seeded.AddMinutes(30)));
            database.DeletedObjects.Add(new PwDeletedObject(folder.Uuid, _seeded.AddMinutes(30)));
            database.CustomIcons.RemoveAll(icon => icon.Uuid.Equals(_folder.Id));
        });

        var merged = open.MergeAnotherSave();
        using var copy = merged.Copy;

        Assert.Equal((VaultMergeSaveOutcome.Saved, string.Empty), (merged.Outcome, merged.Reason));
        Assert.Equal((_site.GroupPath, _folder.Id), Read(database => (Entry(database, "added").ParentGroup.Name, Entry(database, "added").ParentGroup.CustomIconUuid)));
        AssertAllHeld();
    }

    /// <summary>The other program gave an item an icon before this copy changed the item's password, so the later version takes the icon too.</summary>
    [Fact]
    public void A_merge_joins_an_icon_set_on_the_older_side_to_the_later_change()
    {
        Seed();
        Stored added = new("theirs", new PwUuid(true), RandomNumberGenerator.GetBytes(64), _seeded);
        using var open = Open();
        Assert.True(open.UpdateEntry(new VaultEntry { Title = _plain.Title, GroupPath = _plain.GroupPath, Username = "sam", Password = "mine" }));
        ForeignEdit.InFile(VaultPath, _master, database => database.CustomIcons.Add(added.Icon()));
        ForeignEdit.Apply(VaultPath, _master, _plain.Title, _seeded.AddMinutes(30), entry => entry.CustomIconUuid = added.Id);

        var merged = open.MergeAnotherSave();
        using var copy = merged.Copy;

        Assert.Equal((VaultMergeSaveOutcome.Saved, string.Empty), (merged.Outcome, merged.Reason));
        AssertAllHeld(added);
        AssertShown(_plain.Title, added);
        Assert.Equal("mine", Read(database => Entry(database, _plain.Title).Strings.ReadSafe(PwDefs.PasswordField)));
    }

    /// <summary>An import takes the icons its items, folders and revisions show, and leaves the target's own as they were.</summary>
    [Fact]
    public void An_import_brings_each_icon_its_items_show_and_keeps_the_targets_own()
    {
        Seed();
        var target = Path.Combine(_directory, "target.kdbx");
        Stored own = new("own", new PwUuid(true), RandomNumberGenerator.GetBytes(64), _seeded);

        using (var vault = ClaimedVault.Create(target, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "kept", Password = "pw", Kind = ItemKind.Login });
            vault.Save();
        }

        ForeignEdit.InFile(target, _master, database =>
        {
            database.CustomIcons.Add(own.Icon());
            Entry(database, "kept").CustomIconUuid = own.Id;
        });

        using (var vault = ClaimedVault.Open(target, _master))
        using (var source = KdbxImport.Open(VaultPath, _master, null))
        {
            source.ApplyTo(vault, source.DefaultPlan(vault, null));
            vault.Save();
        }

        AssertHeld(target, [own, _picture, _earlier, _folder]);
        AssertShown("kept", own, target);
        AssertShown(_site.Title, _picture, target);
        AssertShown(_sharing.Title, _picture, target);
        Assert.Equal(_folder.Id, ForeignEdit.Read(target, _master, database => Entry(database, _site.Title).ParentGroup.CustomIconUuid));
        Assert.Contains(_earlier.Id, ForeignEdit.Read(target, _master, database => Entry(database, _site.Title).History.Select(revision => revision.CustomIconUuid).ToList()));
    }

    /// <summary>Two items sharing one icon, one of them with another icon in its history, a folder with its own, and an icon nothing shows.</summary>
    private void Seed()
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master, new ManualClock(new DateTimeOffset(_seeded))))
        {
            foreach (var name in new[] { _site, _sharing, _plain })
            {
                vault.AddEntry(new VaultEntry { Title = name.Title, GroupPath = name.GroupPath, Username = "sam", Password = "pw", Kind = ItemKind.Login });
            }

            vault.Save();
        }

        ForeignEdit.InFile(VaultPath, _master, database =>
        {
            database.CustomIcons.AddRange([_picture.Icon(), _earlier.Icon(), _folder.Icon(), _unused.Icon()]);

            var site = Entry(database, _site.Title);
            site.CustomIconUuid = _earlier.Id;
            site.CreateBackup(database);
            site.CustomIconUuid = _picture.Id;
            site.ParentGroup.CustomIconUuid = _folder.Id;
            Entry(database, _sharing.Title).CustomIconUuid = _picture.Id;
        });
        AssertAllHeld();
    }

    private Vault Open() => ClaimedVault.Open(VaultPath, _master, _clock);

    private T Read<T>(Func<PwDatabase, T> read) => ForeignEdit.Read(VaultPath, _master, read);

    private void AssertAllHeld(params Stored[] added) => AssertHeld(VaultPath, [_picture, _earlier, _folder, _unused, .. added]);

    private static void AssertHeld(string path, IEnumerable<Stored> expected)
    {
        static string Line(string name, PwUuid id, byte[] bytes, DateTime? changed) => $"{id.ToHexString()} {name} {changed:O} {bytes.Length} {Convert.ToHexString(SHA256.HashData(bytes))}";

        Assert.Equal(
            expected.Select(icon => Line(icon.Name, icon.Id, icon.Bytes, icon.Changed)).Order(StringComparer.Ordinal),
            ForeignEdit.Read(path, _master, database => database.CustomIcons.Select(icon => Line(icon.Name, icon.Uuid, icon.ImageDataPng, icon.LastModificationTime)).Order(StringComparer.Ordinal).ToList()));
    }

    private void AssertShown(string title, Stored? icon, string? path = null) =>
        Assert.Equal(icon?.Id ?? PwUuid.Zero, ForeignEdit.Read(path ?? VaultPath, _master, database => Entry(database, title).CustomIconUuid));

    private static PwEntry Entry(PwDatabase database, string title) =>
        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == title);

    /// <summary>An icon as the file holds it.</summary>
    private sealed record Stored(string Name, PwUuid Id, byte[] Bytes, DateTime? Changed)
    {
        internal PwCustomIcon Icon() => new(Id, Bytes) { Name = Name, LastModificationTime = Changed };
    }
}
