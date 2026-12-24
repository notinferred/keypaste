using KeePassLib;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Deleting a folder: the folder and every folder inside it are gone for good, with the deletion records the file keeps, and each item in them
/// goes loose into Trash as it was. Read from the saved file through KeePassLib where another app would read it.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultFolderDeletionTests : IDisposable
{
    private const string _password = "correct horse battery staple";

    private static readonly EntryName _a = new("servers/web", "A");
    private static readonly EntryName _b = new("servers", "B");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-folder-deletion-").FullName;
    private readonly ManualClock _clock = new();

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    /// <summary>The same vault on another device.</summary>
    private string OtherPath => Path.Combine(_directory, "other.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary><c>before</c>, <c>servers</c> (B, C; <c>web</c> holding A, <c>db</c> empty) and <c>zoo</c>, saved, with A edited once so it has history.</summary>
    private Vault Servers()
    {
        var vault = ClaimedVault.Create(VaultPath, _password, _clock);
        vault.CreateGroup(string.Empty, "before", out _);
        vault.AddEntry(new VaultEntry { Title = "B", Password = "b-value", GroupPath = "servers" });
        vault.AddEntry(new VaultEntry { Title = "C", Password = "c-value", GroupPath = "servers" });
        vault.AddEntry(new VaultEntry { Title = "A", Password = "a-old", GroupPath = "servers/web" });
        vault.UpdateEntry(new VaultEntry { Title = "A", Password = "a-value", GroupPath = "servers/web" });
        vault.CreateGroup("servers", "db", out _);
        vault.AddEntry(new VaultEntry { Title = "Z", Password = "z-value", GroupPath = "zoo" });
        vault.Save();
        _clock.Advance(TimeSpan.FromMinutes(1));
        return vault;
    }

    private Vault Open(string path) => ClaimedVault.Open(path, _password, _clock);

    private static string[] Live(Vault vault) =>
        [.. vault.ReadEntries().Select(entry => $"{entry.GroupPath}/{entry.Title}").Order(StringComparer.Ordinal)];

    private static string[] Trash(Vault vault) =>
        [.. vault.ReadRecycled().Select(row => $"{row.OriginalGroupPath ?? "?"}/{row.Title}").Order(StringComparer.Ordinal)];

    private static T InFile<T>(string path, Func<PwDatabase, T> read) => ForeignEdit.Read(path, _password, read);

    private static PwGroup Bin(PwDatabase database) => database.RootGroup.FindGroup(database.RecycleBinUuid, true);

    /// <summary>Merges the open copy into another device's file and saves it, as a save that finds the file changed does.</summary>
    private static void MergeInto(Vault open, Vault file)
    {
        Assert.Equal(VaultMergeOutcome.Merged, open.MergeInto(file, out _));
        file.Save();
    }

    [Fact]
    public void The_folders_are_gone_from_the_file_with_a_deletion_record_each_and_the_items_are_loose_in_Trash_as_they_were()
    {
        Dictionary<string, PwUuid> groups = [];
        string uuid;

        using (var vault = Servers())
        {
            groups = InFile(VaultPath, database => database.RootGroup.GetGroups(true).ToDictionary(group => group.Name, group => group.Uuid));
            uuid = vault.EntryUuid(_a)!;
            var edits = new List<VaultEdit>();
            vault.Edited += (_, edit) => edits.Add(edit);

            Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("servers", out var deleted));

            Assert.Equal(3, Assert.Single(edits).Entries.Count);
            Assert.Equal(vault.ReadRecycled().Select(row => row.Id).ToHashSet(), deleted!.Items.ToHashSet());
            vault.Save();
        }

        InFile(VaultPath, database =>
        {
            Assert.Equal(["before", "zoo", "Recycle Bin"], database.RootGroup.Groups.Select(group => group.Name));
            Assert.Empty(Bin(database).Groups);
            Assert.Equal(["A", "B", "C"], Bin(database).Entries.Select(entry => entry.Strings.ReadSafe(PwDefs.TitleField)).Order(StringComparer.Ordinal));
            Assert.Equal(
                new[] { groups["servers"], groups["web"], groups["db"] }.Select(id => id.ToHexString()).Order(StringComparer.Ordinal),
                database.DeletedObjects.Select(gone => gone.Uuid.ToHexString()).Order(StringComparer.Ordinal));
            var a = Bin(database).Entries.Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "A");
            Assert.Equal(uuid, a.Uuid.ToHexString(), ignoreCase: true);
            Assert.Equal("a-value", a.Strings.ReadSafe(PwDefs.PasswordField));
            Assert.Equal(["a-old"], a.History.Select(version => version.Strings.ReadSafe(PwDefs.PasswordField)));
            return true;
        });

        using var reopened = Open(VaultPath);
        Assert.Equal(["before", "zoo"], reopened.ReadGroupPaths().Order(StringComparer.Ordinal));
        Assert.Equal(["zoo/Z"], Live(reopened));
        Assert.Equal(["?/A", "?/B", "?/C"], Trash(reopened));
    }

    [Fact]
    public void An_item_of_a_deleted_folder_is_restored_to_no_folder_with_its_history_and_the_folder_stays_gone()
    {
        using (var vault = Servers())
        {
            vault.DeleteGroup("servers");
            vault.Save();
        }

        using (var vault = Open(VaultPath))
        {
            Assert.Equal(RestoreOutcome.RestoredToRoot, vault.RestoreRecycled(vault.ReadRecycled().Single(row => row.Title == "A").Id));
            vault.Save();
        }

        using var reopened = Open(VaultPath);
        Assert.Equal(["/A", "zoo/Z"], Live(reopened));
        Assert.Contains("a-old", reopened.ReadHistory(new EntryName(string.Empty, "A"))!.Select(version => version.Fields.Password));
        Assert.DoesNotContain("servers", reopened.ReadGroupPaths());
    }

    [Fact]
    public void An_empty_folder_is_deleted_without_making_a_Trash_or_raising_the_files_version()
    {
        using (var vault = Servers())
        {
            Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("before"));
            vault.Save();
        }

        InFile(VaultPath, database =>
        {
            Assert.Null(Bin(database));
            Assert.Single(database.DeletedObjects);
            return true;
        });
        Assert.Equal(0, File.ReadAllBytes(VaultPath)[8]);
    }

    [Fact]
    public void Undo_puts_back_the_folder_its_place_and_its_items_in_the_file()
    {
        List<string> before = [];
        List<string> Tree(PwDatabase database) =>
            [.. Of(database.RootGroup).Where(line => !line.StartsWith("Recycle Bin", StringComparison.Ordinal))];
        IEnumerable<string> Of(PwGroup group) =>
        [
            .. group.Entries.Select(entry => $"{entry.Uuid.ToHexString()} {entry.Strings.ReadSafe(PwDefs.TitleField)} {entry.Strings.ReadSafe(PwDefs.PasswordField)} {entry.History.UCount} {entry.PreviousParentGroup.ToHexString()}"),
            .. group.Groups.SelectMany(child => Of(child).Prepend($"{child.Name} {child.Uuid.ToHexString()} {child.IconId} {child.Notes}")),
        ];

        Servers().Dispose();
        ForeignEdit.InFile(VaultPath, _password, database =>
        {
            var servers = database.RootGroup.Groups.Single(group => group.Name == "servers");
            servers.Notes = "racks";
            servers.IconId = PwIcon.Drive;
        });

        using (var vault = Open(VaultPath))
        {
            before = InFile(VaultPath, Tree);
            Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("servers", out var deleted));
            vault.Save();
            Assert.Equal(GroupOutcome.Restored, vault.RestoreDeletedGroup(deleted!));
            vault.Save();

            // Once: the same undo a second time finds the folder there.
            Assert.Equal(GroupOutcome.DestinationOccupied, vault.RestoreDeletedGroup(deleted!));
        }

        Assert.Equal(before, InFile(VaultPath, Tree));
        InFile(VaultPath, database =>
        {
            Assert.Empty(database.DeletedObjects);
            Assert.Empty(Bin(database).Entries);
            return true;
        });
    }

    /// <summary>An undo is all or nothing: a taken name, a parent gone or an item no longer in Trash changes nothing.</summary>
    [Theory]
    [InlineData("name")]
    [InlineData("parent")]
    [InlineData("purged")]
    [InlineData("restored")]
    public void An_undo_the_vault_has_no_room_for_changes_nothing(string since)
    {
        using var vault = Servers();
        var path = since == "parent" ? "servers/web" : "servers";
        vault.DeleteGroup(path, out var deleted);

        switch (since)
        {
            case "name":
                vault.CreateGroup(string.Empty, "servers", out _);
                break;
            case "parent":
                vault.DeleteGroup("servers");
                break;
            case "purged":
                vault.PurgeRecycled(vault.ReadRecycled().Single(row => row.Title == "A").Id);
                break;
            default:
                vault.RestoreRecycled(vault.ReadRecycled().Single(row => row.Title == "A").Id);
                break;
        }

        var (live, trash, groups, tombstones) = (Live(vault), Trash(vault), vault.ReadGroupPaths(), vault.TombstoneCount);

        Assert.NotEqual(GroupOutcome.Restored, vault.RestoreDeletedGroup(deleted!));

        Assert.Equal(live, Live(vault));
        Assert.Equal(trash, Trash(vault));
        Assert.Equal(groups, vault.ReadGroupPaths());
        Assert.Equal(tombstones, vault.TombstoneCount);
    }

    /// <summary>Another KeePass program can keep the recycle bin inside a folder; deleting that folder would take Trash with it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_folder_that_holds_the_recycle_bin_is_refused_as_that_and_nothing_changes(bool recycles)
    {
        using (var made = Servers())
        {
            made.RemoveEntry(_b, out _);
            made.SetRecyclesDeletedEntries(recycles);
            made.Save();
        }

        ForeignEdit.MoveRecycleBinInto(VaultPath, _password, "zoo");
        using var vault = Open(VaultPath);
        var (live, trash, groups) = (Live(vault), Trash(vault), vault.ReadGroupPaths());

        Assert.Equal(GroupOutcome.HoldsRecycleBin, vault.DeleteGroup("zoo", out var deleted));

        Assert.Null(deleted);
        Assert.Equal((live, trash, groups), (Live(vault), Trash(vault), vault.ReadGroupPaths()), (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2) && a.Item3.SequenceEqual(b.Item3));
        Assert.Single(trash);
    }

    /// <summary>A project's variables are deleted in Projects, never as a folder, so no route here can take a project's items from it.</summary>
    [Theory]
    [InlineData("env")]
    [InlineData("env/billing")]
    [InlineData("env/billing/dev")]
    [InlineData(".keypaste")]
    public void A_projects_group_and_keypastes_own_are_not_folders_to_delete(string path)
    {
        using var vault = Servers();
        vault.AddEntry(new VaultEntry { Title = "TOKEN", Password = "t", GroupPath = "env/billing/dev" });
        vault.AddGroupUnchecked(string.Empty, ".keypaste");
        var live = Live(vault);

        Assert.Equal(GroupOutcome.NameReserved, vault.DeleteGroup(path));

        Assert.Equal(live, Live(vault));
        Assert.Empty(vault.ReadRecycled());
    }

    [Fact]
    public void A_vault_with_no_Trash_deletes_only_an_empty_folder()
    {
        using var vault = Servers();
        vault.SetRecyclesDeletedEntries(false);
        var live = Live(vault);

        Assert.Equal(GroupOutcome.NotEmpty, vault.DeleteGroup("servers"));
        Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("servers/db"));

        Assert.Equal(live, Live(vault));
        Assert.Empty(vault.ReadRecycled());
        Assert.Equal(1, vault.TombstoneCount);
    }

    /// <summary>A folder an earlier version or KeePassXC left whole in Trash keeps its items listed and restorable where they were, and Empty Trash takes it.</summary>
    [Fact]
    public void A_folder_already_in_Trash_stays_listed_restorable_and_emptied_beside_a_new_deletion()
    {
        using (var vault = Servers())
        {
            vault.RecycleGroupUnchecked("servers");
            vault.DeleteGroup("zoo");
            vault.Save();
        }

        using (var vault = Open(VaultPath))
        {
            Assert.Equal(["?/Z", "servers/B", "servers/C", "servers/web/A"], Trash(vault));
            Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(vault.ReadRecycled().Single(row => row.Title == "A").Id));
            Assert.Equal(["servers/web/A"], Live(vault));

            vault.EmptyRecycleBin();
            vault.Save();
        }

        InFile(VaultPath, database =>
        {
            Assert.Empty(Bin(database).Groups);
            Assert.Empty(Bin(database).Entries);
            return true;
        });
    }

    // ---------------------------------------------------------------- two devices

    /// <summary>Whichever device's copy the other's is merged into, a folder one deleted stays deleted and its items stay in Trash.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_deleted_folder_stays_deleted_after_a_merge(bool deletedHere)
    {
        Servers().Dispose();
        File.Copy(VaultPath, OtherPath);
        using var here = Open(VaultPath);
        using var there = Open(OtherPath);
        (deletedHere ? here : there).DeleteGroup("servers");

        MergeInto(here, there);

        using var merged = Open(OtherPath);
        Assert.Equal(["before", "zoo"], merged.ReadGroupPaths().Order(StringComparer.Ordinal));
        Assert.Equal(["?/A", "?/B", "?/C"], Trash(merged));
        Assert.Equal(3, merged.TombstoneCount);
    }

    /// <summary>The other device put an item in the folder before it saw the deletion: the folder stays for that item, and nothing is lost.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void An_item_the_other_device_added_or_moved_to_a_deleted_folder_keeps_it(bool deletedHere, bool deletedLast)
    {
        Servers().Dispose();
        File.Copy(VaultPath, OtherPath);
        using var here = Open(VaultPath);
        using var there = Open(OtherPath);
        var (deleter, adder) = deletedHere ? (here, there) : (there, here);

        void Add()
        {
            adder.AddEntry(new VaultEntry { Title = "NEW", Password = "new-value", GroupPath = "servers/web" });
            Assert.Equal(OrganizeOutcome.Moved, adder.MoveEntry(new EntryName("zoo", "Z"), "servers/web", out _));
        }

        if (!deletedLast)
        {
            deleter.DeleteGroup("servers");
            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        Add();

        if (deletedLast)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            deleter.DeleteGroup("servers");
        }

        MergeInto(here, there);

        using var merged = Open(OtherPath);
        Assert.Equal(["servers/web/NEW", "servers/web/Z"], Live(merged));
        Assert.Equal("new-value", merged.Find(new EntryName("servers/web", "NEW"))?.Password);

        // The folders stay, so what was deleted with them can go home; the empty one inside does not come back.
        Assert.Equal(["servers/B", "servers/C", "servers/web/A"], Trash(merged));
        Assert.Equal(["before", "servers", "servers/web", "zoo"], merged.ReadGroupPaths().Order(StringComparer.Ordinal));
        InFile(OtherPath, database =>
        {
            var live = database.RootGroup.GetGroups(true).Select(group => group.Uuid.ToHexString()).ToHashSet();
            Assert.DoesNotContain(database.DeletedObjects, gone => live.Contains(gone.Uuid.ToHexString()));
            return true;
        });
    }

    /// <summary>The other device edited an item in the folder after the deletion: the edit is kept in Trash, and the folder does not come back empty.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_item_edited_on_the_other_device_keeps_its_edit_in_Trash_and_brings_back_no_empty_folder(bool deletedHere)
    {
        Servers().Dispose();
        File.Copy(VaultPath, OtherPath);
        using var here = Open(VaultPath);
        using var there = Open(OtherPath);
        var (deleter, editor) = deletedHere ? (here, there) : (there, here);
        deleter.DeleteGroup("servers");
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(editor.UpdateEntry(new VaultEntry { Title = "A", Password = "a-edited", GroupPath = "servers/web" }));

        MergeInto(here, there);

        using var merged = Open(OtherPath);
        Assert.Equal(["zoo/Z"], Live(merged));
        Assert.Equal(["?/A", "?/B", "?/C"], Trash(merged));
        Assert.Equal("a-edited", merged.ReadRecycledField(merged.ReadRecycled().Single(row => row.Title == "A").Id, PwDefs.PasswordField));
        Assert.Equal(["before", "zoo"], merged.ReadGroupPaths().Order(StringComparer.Ordinal));
    }

    /// <summary>The other device renamed the folder after the deletion: that is a change to the folder itself, so it stays.</summary>
    [Fact]
    public void A_folder_the_other_device_renamed_after_the_deletion_stays()
    {
        Servers().Dispose();
        File.Copy(VaultPath, OtherPath);
        using var here = Open(VaultPath);
        using var there = Open(OtherPath);
        here.DeleteGroup("servers/web");
        _clock.Advance(TimeSpan.FromMinutes(1));
        there.RenameGroup("servers/web", "sites", out _);

        MergeInto(here, there);

        using var merged = Open(OtherPath);
        Assert.Contains("servers/sites", merged.ReadGroupPaths());
        Assert.Equal(["servers/sites/A"], Trash(merged));
    }

    /// <summary>An undone deletion holds on a device that had merged the deletion already, for an empty folder too, whichever copy merges into which.</summary>
    [Theory]
    [InlineData("servers", true)]
    [InlineData("servers", false)]
    [InlineData("before", true)]
    [InlineData("before", false)]
    public void An_undo_holds_on_a_device_that_had_merged_the_deletion(string folder, bool undoneHere)
    {
        Servers().Dispose();
        using var undoer = Open(VaultPath);
        undoer.DeleteGroup(folder, out var deleted);
        undoer.Save();
        File.Copy(VaultPath, OtherPath);
        using var other = Open(OtherPath);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(GroupOutcome.Restored, undoer.RestoreDeletedGroup(deleted!));

        MergeInto(undoneHere ? undoer : other, undoneHere ? other : undoer);

        using var merged = Open(undoneHere ? OtherPath : VaultPath);
        Assert.Equal(["before", "servers", "servers/db", "servers/web", "zoo"], merged.ReadGroupPaths().Order(StringComparer.Ordinal));
        Assert.Equal(["servers/B", "servers/C", "servers/web/A", "zoo/Z"], Live(merged));
        Assert.Empty(merged.ReadRecycled());
        Assert.Equal(0, merged.TombstoneCount);
    }
}
