using System.Text;
using System.Text.RegularExpressions;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Serialization;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A sync tool's conflicted copy of a vault, reviewed and merged entry by entry into the vault's file.</summary>
[Trait("Level", "Integration")]
public sealed class VaultConflictedCopyTests : IDisposable
{
    private const string _password = "correct horse battery staple";
    private const string _work = "work";

    private static readonly EntryName _stripe = new(_work, "stripe");

    // Ahead of the real clock the vault is made on, so every change a test makes on it is later than the vault's first.
    private readonly ManualClock _clock = new(DateTimeOffset.UtcNow.AddHours(1));

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-conflicted-").FullName;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string CopyPath => Path.Combine(_directory, "vault (conflicted copy 2026-11-09 120000).kdbx");

    public VaultConflictedCopyTests()
    {
        using var vault = ClaimedVault.Create(VaultPath, _password);
        vault.AddEntry(new VaultEntry { Title = "stripe", GroupPath = _work, Username = "user", Password = "stripe-0" });
        vault.AddEntry(new VaultEntry { Title = "github", GroupPath = _work, Username = "user", Password = "github-0" });
        vault.Save();
        File.Copy(VaultPath, CopyPath);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("vault (conflicted copy 2026-11-09 120000).kdbx", true)]
    [InlineData("vault (Alex's conflicted copy 2026-11-09).kdbx", true)]
    [InlineData("vault.sync-conflict-20261109-120000-ABCDEFG.kdbx", true)]
    [InlineData("vault-other.kdbx", false)]
    [InlineData("vault 2.kdbx", false)]
    [InlineData("other (conflicted copy).kdbx", false)]
    [InlineData("vault (copy).kdbx", false)]
    public void A_conflicted_copy_is_found_by_the_names_sync_tools_give(string name, bool found)
    {
        File.Delete(CopyPath);
        File.WriteAllBytes(Path.Combine(_directory, name), [1]);

        Assert.Equal(found, Found().Count == 1);
    }

    [Theory]
    [InlineData("vault 2.kdbx", true)]
    [InlineData("vault 3.kdbx", true)]
    [InlineData("vault-JOHNS-SURFACE.kdbx", true)]
    [InlineData("vault 1.kdbx", false)]
    [InlineData("vault 02.kdbx", false)]
    [InlineData("vault2.kdbx", false)]
    [InlineData("vault two.kdbx", false)]
    public void A_copy_named_as_iCloud_Drive_or_OneDrive_names_one_is_found_when_it_holds_another_devices_changes(string name, bool found)
    {
        File.Move(CopyPath, Path.Combine(_directory, name));
        Edit(Path.Combine(_directory, name), "stripe", "phone");

        Assert.Equal(found, Found().Count == 1);
    }

    [Fact]
    public void A_second_vault_named_as_iCloud_Drive_names_a_copy_is_not_one()
    {
        File.Delete(CopyPath);
        using (var second = ClaimedVault.Create(Path.Combine(_directory, "vault 2.kdbx"), _password))
        {
            second.AddEntry(new VaultEntry { Title = "stripe", GroupPath = _work, Username = "user", Password = "second" });
            second.Save();
        }

        Assert.Empty(Found());
    }

    [Fact]
    public void An_old_copy_named_as_OneDrive_names_one_is_not_one_when_it_holds_nothing_the_vault_lacks()
    {
        File.Move(CopyPath, Path.Combine(_directory, "vault-old.kdbx"));
        Edit(VaultPath, "github", "pc");

        Assert.Empty(Found());
    }

    [Fact]
    public void A_lock_forgets_what_was_found()
    {
        var copies = new ConflictedCopies();
        using (var open = ClaimedVault.Open(VaultPath, _password))
        {
            copies.Look(open);
        }

        Assert.Equal(CopyPath, Assert.Single(copies.Found));
        copies.Clear();

        Assert.Empty(copies.Found);
    }

    /// <summary>Moved on both computers, the later move wins, and of two in one second the same one, whichever copy merges into which.</summary>
    [Theory]
    [InlineData(1, 2, "there")]
    [InlineData(2, 1, "here")]
    [InlineData(1, 1, null)]
    public void An_item_moved_on_both_copies_is_where_the_later_move_put_it(int here, int there, string? expected)
    {
        MoveInFile(VaultPath, "here", here);
        MoveInFile(CopyPath, "there", there);

        var places = PlacesMergedEitherWay();

        Assert.Equal(places[0], places[1]);
        Assert.Equal(expected ?? places[0], places[0]);
    }

    /// <summary>Moved on one computer in the second it was recycled on the other, it stays out of the Trash, whichever copy merges into which.</summary>
    [Fact]
    public void An_item_moved_in_the_second_the_other_copy_recycled_it_stays_out_of_the_Trash()
    {
        MoveInFile(VaultPath, "there", 1);
        MoveInFile(CopyPath, "Recycle Bin", 1, asBin: true);

        Assert.Equal(["there", "there"], PlacesMergedEitherWay());
    }

    private static void MoveInFile(string path, string group, int hour, bool asBin = false) => ForeignEdit.InFile(path, _password, database =>
    {
        var item = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "stripe");
        var to = new PwGroup(true, true, group, PwIcon.Folder);
        database.RootGroup.AddGroup(to, true);
        item.PreviousParentGroup = item.ParentGroup.Uuid;
        item.ParentGroup.Entries.Remove(item);
        to.AddEntry(item, true);
        item.LocationChanged = new DateTime(2030, 1, 1, hour, 0, 0, DateTimeKind.Utc);

        if (asBin)
        {
            database.RecycleBinEnabled = true;
            database.RecycleBinUuid = to.Uuid;
            database.RecycleBinChanged = item.LocationChanged;
        }
    });

    /// <summary>Where the item is once the copy is merged into the vault, and once the vault is merged into the copy.</summary>
    private string[] PlacesMergedEitherWay()
    {
        var (other, otherCopy) = (Path.Combine(_directory, "other.kdbx"), Path.Combine(_directory, "other (conflicted copy).kdbx"));
        File.Copy(CopyPath, other);
        File.Copy(VaultPath, otherCopy);
        return [Merged(VaultPath, CopyPath), Merged(other, otherCopy)];

        static string Merged(string path, string copy)
        {
            using (var open = ClaimedVault.Open(path, _password))
            {
                Assert.Equal(VaultMergeSaveOutcome.Saved, open.MergeConflictedCopy(copy, save: true).Outcome);
            }

            using var merged = ClaimedVault.Open(path, _password);
            return Assert.Single(merged.ReadEntries(), entry => entry.Title == "stripe").GroupPath;
        }
    }

    [Fact]
    public void Reviewing_says_what_would_come_in_and_writes_nothing()
    {
        Edit(CopyPath, "stripe", "phone");
        var before = File.ReadAllBytes(VaultPath);
        using var open = ClaimedVault.Open(VaultPath, _password);

        var review = open.MergeConflictedCopy(CopyPath, save: false);

        Assert.Equal(new EntryName(_work, "stripe"), Assert.Single(review.Report!.Taken));
        Assert.Equal(before, File.ReadAllBytes(VaultPath));
        Assert.True(File.Exists(CopyPath));
    }

    [Fact]
    public void Merging_keeps_both_devices_changes_and_moves_the_copy_in_with_the_backups()
    {
        Edit(CopyPath, "stripe", "phone");
        Edit(VaultPath, "github", "pc");
        using (var open = ClaimedVault.Open(VaultPath, _password))
        {
            Assert.Equal(VaultMergeSaveOutcome.Saved, open.MergeConflictedCopy(CopyPath, save: true).Outcome);
        }

        using var merged = ClaimedVault.Open(VaultPath, _password);
        Assert.Equal("phone", merged.Find(new EntryName(_work, "stripe"))!.Password);
        Assert.Equal("pc", merged.Find(new EntryName(_work, "github"))!.Password);
        Assert.False(File.Exists(CopyPath));
        Assert.True(File.Exists(Path.Combine(VaultBackups.DirectoryFor(VaultPath), Path.GetFileName(CopyPath))));
    }

    [Fact]
    public void An_entry_each_device_changed_in_a_different_field_keeps_both()
    {
        using (var phone = ClaimedVault.Open(CopyPath, _password))
        {
            Assert.True(phone.UpdateEntry(new VaultEntry { Title = "stripe", GroupPath = _work, Username = "phone-user", Password = "stripe-0" }));
            phone.Save();
        }

        Edit(VaultPath, "stripe", "pc");

        using (var open = ClaimedVault.Open(VaultPath, _password))
        {
            Assert.Equal(VaultMergeSaveOutcome.Saved, open.MergeConflictedCopy(CopyPath, save: true).Outcome);
        }

        using var merged = ClaimedVault.Open(VaultPath, _password);
        var entry = merged.Find(new EntryName(_work, "stripe"))!;
        Assert.Equal(("phone-user", "pc"), (entry.Username, entry.Password));
    }

    /// <summary>
    /// A conflicted copy's own content says nothing of what the other file had seen, so an edit one device saved survives a permanent
    /// deletion the other saved without it, whichever was later and whether or not keypaste restarted in between.
    /// </summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void An_edit_survives_a_deletion_that_never_saw_it(bool editedInVault, bool deletedLater, bool restarted)
    {
        var first = ClaimedVault.Open(VaultPath, _password, _clock);

        try
        {
            using (var second = ClaimedVault.Open(CopyPath, _password, _clock))
            {
                var (editing, deleting) = editedInVault ? (first, second) : (second, first);
                Action edit = () => { Update(editing, "stripe", "edited"); editing.Save(); };
                Action delete = () => { Purge(deleting, "stripe"); deleting.Save(); };

                (deletedLater ? edit : delete)();
                _clock.Advance(TimeSpan.FromHours(1));
                (deletedLater ? delete : edit)();
            }

            if (restarted)
            {
                first.Dispose();
                first = ClaimedVault.Open(VaultPath, _password, _clock);
            }

            var result = first.MergeConflictedCopy(CopyPath, save: true);
            Assert.Equal(VaultMergeSaveOutcome.Saved, result.Outcome);

            // An edit in the vault stamped after the copy's deletion stays where it is, so nothing is said of it.
            MergeKeptItem[] kept = editedInVault && !deletedLater ? [] : [new MergeKeptItem(_stripe, DeletedInFile: !editedInVault, Recycled: true)];
            Assert.Equal(kept, result.Report!.Kept);
        }
        finally
        {
            first.Dispose();
        }

        Assert.Equal("edited", PasswordKept("stripe"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_deletion_of_an_item_unchanged_since_the_copies_last_shared_a_change_deletes_it(bool deletedInVault)
    {
        ShareAnEditOf("github");
        Purge(deletedInVault ? VaultPath : CopyPath, "stripe");
        Change(deletedInVault ? CopyPath : VaultPath, vault => Update(vault, "github", "later"));

        var report = MergeCopy();

        Assert.Null(PasswordKept("stripe"));
        Assert.Equal("later", PasswordKept("github"));
        Assert.Empty(report.Kept);
        Assert.Equal(new MergeRemovedItem(_stripe, deletedInVault), Assert.Single(report.Removed));
    }

    /// <summary>Merging one copy makes its later change shared, which says nothing of what a second copy's deletion had seen: the item goes, and is named.</summary>
    [Fact]
    public void An_item_a_second_copy_deleted_after_the_first_was_merged_is_named()
    {
        var secondCopy = Path.Combine(_directory, "vault (conflicted copy 2026-11-10 120000).kdbx");
        ShareAnEditOf("github");
        Change(VaultPath, vault => Update(vault, "stripe", "edited"));
        Change(CopyPath, vault => Update(vault, "github", "later"));
        File.Copy(CopyPath, secondCopy);
        Purge(secondCopy, "stripe");
        MergeCopy();

        var report = MergeCopy(secondCopy);

        AssertNamedOrKept(report, "edited", deletedInFile: false);
    }

    /// <summary>An edit stamped by a clock that was behind reads as older than what the copies share, so the item goes, and is named.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_item_edited_by_a_clock_that_was_behind_is_named(bool deletedInVault)
    {
        ShareAnEditOf("github");
        var behind = new ManualClock(_clock.GetUtcNow().AddMinutes(-30));
        Purge(deletedInVault ? VaultPath : CopyPath, "stripe");
        using (var editing = ClaimedVault.Open(deletedInVault ? CopyPath : VaultPath, _password, behind))
        {
            Update(editing, "stripe", "edited");
            editing.Save();
        }

        var report = MergeCopy();

        AssertNamedOrKept(report, "edited", deletedInVault);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_edit_in_the_second_of_the_last_shared_change_is_kept(bool deletedInVault)
    {
        ShareAnEditOf("github");
        using (var editing = ClaimedVault.Open(deletedInVault ? CopyPath : VaultPath, _password, _clock))
        {
            Update(editing, "stripe", "edited");
            editing.Save();
        }

        Purge(deletedInVault ? VaultPath : CopyPath, "stripe");

        var report = MergeCopy();

        Assert.Equal("edited", PasswordKept("stripe"));
        Assert.Equal(new MergeKeptItem(_stripe, DeletedInFile: deletedInVault, Recycled: true), Assert.Single(report.Kept));
    }

    /// <summary>A generated value forgotten for good is a secret the person removed, so its deletion wins and nothing of keypaste's own is named.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_generated_value_forgotten_on_one_device_stays_forgotten(bool forgottenInVault)
    {
        var id = string.Empty;
        Change(VaultPath, vault =>
        {
            using var value = new SecretBuffer();
            PasswordGenerator.Append(PasswordRecipe.Default, value);
            id = vault.KeepGenerated(value, itemUuid: null);
        });
        File.Copy(VaultPath, CopyPath, overwrite: true);
        Change(forgottenInVault ? VaultPath : CopyPath, vault => Assert.True(vault.ForgetGenerated(id)));

        var report = MergeCopy();

        using var merged = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Empty(merged.ReadGeneratorHistory());
        Assert.Empty(merged.ReadRecycled());
        Assert.Empty(report.Kept);
        Assert.Empty(report.Removed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Items_both_copies_had_in_the_bin_stay_gone_once_one_empties_it(bool emptiedInVault)
    {
        ShareAnEditOf("github");
        Change(VaultPath, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(_stripe, out _)));
        File.Copy(VaultPath, CopyPath, overwrite: true);
        Change(emptiedInVault ? VaultPath : CopyPath, vault => Assert.Equal(1, vault.EmptyRecycleBin()));

        var report = MergeCopy();

        Assert.Null(PasswordKept("stripe"));
        Assert.Empty(report.Kept);
        Assert.Equal("stripe", Assert.Single(report.Removed).Item.Title);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_move_both_copies_share_shows_a_deletion_saw_an_earlier_one(bool deletedInVault)
    {
        Change(VaultPath, vault => Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "billing", out _)));
        Change(VaultPath, vault => Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(_stripe, "billing", out _)));
        Change(VaultPath, vault => Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(new EntryName(_work, "github"), "billing", out _)));
        File.Copy(VaultPath, CopyPath, overwrite: true);
        Change(deletedInVault ? VaultPath : CopyPath, vault =>
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("billing", "stripe"), out var recycled));
            Assert.True(vault.PurgeRecycled(recycled));
        });

        var report = MergeCopy();

        Assert.Null(PasswordKept("stripe"));
        Assert.Empty(report.Kept);
    }

    [Fact]
    public void A_vault_that_does_not_recycle_keeps_the_item_where_it_was()
    {
        ShareAnEditOf("stripe");
        Change(CopyPath, vault => Purge(vault, "stripe"));
        Change(VaultPath, vault => vault.SetRecyclesDeletedEntries(false));

        var report = MergeCopy();

        using var merged = ClaimedVault.Open(VaultPath, _password, _clock);
        Assert.Equal("shared", merged.Find(_stripe)!.Password);
        Assert.Equal(new MergeKeptItem(_stripe, DeletedInFile: false, Recycled: false), Assert.Single(report.Kept));
    }

    /// <summary>Nothing in either file shows the deletion saw the item's last change, so the item is kept in the bin and reported rather than lost.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_deletion_of_the_item_changed_last_before_the_copies_parted_keeps_it_in_the_bin(bool deletedInVault)
    {
        ShareAnEditOf("stripe");
        Purge(deletedInVault ? VaultPath : CopyPath, "stripe");

        var report = MergeCopy();

        Assert.Equal("shared", PasswordKept("stripe"));
        Assert.Equal(new MergeKeptItem(_stripe, DeletedInFile: deletedInVault, Recycled: true), Assert.Single(report.Kept));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_item_moved_on_one_device_survives_a_deletion_that_never_saw_the_move(bool deletedInVault)
    {
        Change(VaultPath, vault => Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "billing", out _)));
        ShareAnEditOf("github");
        Change(deletedInVault ? CopyPath : VaultPath, vault => Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(_stripe, "billing", out _)));
        Purge(deletedInVault ? VaultPath : CopyPath, "stripe");

        var report = MergeCopy();

        Assert.Equal("stripe-0", PasswordKept("stripe"));
        Assert.Equal("billing", Assert.Single(report.Kept).Item.GroupPath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_edit_survives_the_deletion_of_its_folder_and_the_folders_other_items_go(bool deletedInVault)
    {
        ShareAnEditOf("github");
        Change(VaultPath, vault => vault.AddEntry(new VaultEntry { Title = "home", GroupPath = "home", Password = "home-0" }));
        File.Copy(VaultPath, CopyPath, overwrite: true);
        Change(deletedInVault ? CopyPath : VaultPath, vault => Update(vault, "stripe", "edited"));
        Change(deletedInVault ? VaultPath : CopyPath, vault =>
        {
            Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup(_work));
            vault.EmptyRecycleBin();
        });

        var report = MergeCopy();

        Assert.Equal("edited", PasswordKept("stripe"));
        Assert.Null(PasswordKept("github"));
        Assert.Equal(_stripe, Assert.Single(report.Kept).Item);
    }

    [Fact]
    public void A_move_made_only_in_the_copy_reaches_the_vault()
    {
        AddFolder("billing");
        ShareAnEditOf("github");
        Change(CopyPath, vault => Move(vault, _stripe, "billing"));

        var report = MergeCopy();

        Assert.Equal("billing", FolderOf("stripe"));
        Assert.Equal(new MergePlace(new EntryName("billing", "stripe"), MergePlaceOutcome.Moved), Assert.Single(report.Places));
    }

    /// <summary>Both sides moved the item, so the later place wins and the item is named either way.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_item_moved_on_both_sides_takes_the_later_place_and_is_named(bool copyLater)
    {
        AddFolder("billing");
        AddFolder("archive");
        ShareAnEditOf("github");
        Change(copyLater ? VaultPath : CopyPath, vault => Move(vault, _stripe, copyLater ? "archive" : "billing"));
        Change(copyLater ? CopyPath : VaultPath, vault => Move(vault, _stripe, copyLater ? "billing" : "archive"));

        var report = MergeCopy();

        var place = copyLater ? "billing" : "archive";
        Assert.Equal(place, FolderOf("stripe"));
        Assert.Equal(
            new MergePlace(new EntryName(place, "stripe"), copyLater ? MergePlaceOutcome.Moved : MergePlaceOutcome.KeptInPlace),
            Assert.Single(report.Places));
    }

    [Fact]
    public void An_item_only_the_copy_put_in_the_bin_goes_to_the_bin_and_is_named()
    {
        ShareAnEditOf("github");
        Change(CopyPath, vault => Recycle(vault, _stripe));

        var report = MergeCopy();

        Assert.Null(FolderOf("stripe"));
        Assert.Equal("stripe-0", PasswordKept("stripe"));
        Assert.Equal(new MergePlace(_stripe, MergePlaceOutcome.Recycled), Assert.Single(report.Places));
    }

    /// <summary>Whichever clock was ahead, an edit the copy does not hold keeps the item where the vault has it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Recycling_in_the_copy_never_overrides_an_edit_it_did_not_see(bool recycledLater)
    {
        ShareAnEditOf("github");
        Action edit = () => Change(VaultPath, vault => Update(vault, "stripe", "edited"));
        Action recycle = () => Change(CopyPath, vault => Recycle(vault, _stripe));
        (recycledLater ? edit : recycle)();
        (recycledLater ? recycle : edit)();

        var report = MergeCopy();

        Assert.Equal(_work, FolderOf("stripe"));
        Assert.Equal("edited", PasswordKept("stripe"));
        Assert.Equal(new MergePlace(_stripe, MergePlaceOutcome.KeptFromBin), Assert.Single(report.Places));
    }

    [Fact]
    public void Recycling_in_the_copy_does_not_override_a_move_in_the_vault()
    {
        AddFolder("billing");
        ShareAnEditOf("github");
        Change(VaultPath, vault => Move(vault, _stripe, "billing"));
        Change(CopyPath, vault => Recycle(vault, _stripe));

        var report = MergeCopy();

        Assert.Equal("billing", FolderOf("stripe"));
        Assert.Equal(MergePlaceOutcome.KeptFromBin, Assert.Single(report.Places).Outcome);
    }

    [Fact]
    public void An_item_restored_only_in_the_copy_is_restored_in_the_vault()
    {
        Change(VaultPath, vault => Recycle(vault, _stripe));
        ShareAnEditOf("github");
        Change(CopyPath, vault => Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(Assert.Single(vault.ReadRecycled()).Id)));

        var report = MergeCopy();

        Assert.Equal(_work, FolderOf("stripe"));
        Assert.Equal(new MergePlace(_stripe, MergePlaceOutcome.Moved), Assert.Single(report.Places));
    }

    /// <summary>A move into a folder the vault has since put in the bin would bury the item, so it stays and is named.</summary>
    [Fact]
    public void A_move_into_a_folder_the_vault_recycled_leaves_the_item_in_place()
    {
        AddFolder("billing");
        ShareAnEditOf("github");
        Change(VaultPath, vault => vault.RecycleGroupUnchecked("billing"));
        Change(CopyPath, vault => Move(vault, _stripe, "billing"));

        var report = MergeCopy();

        Assert.Equal(_work, FolderOf("stripe"));
        Assert.Contains(new MergePlace(_stripe, MergePlaceOutcome.KeptInPlace), report.Places);
    }

    /// <summary>A folder deleted for good comes back for the item the copy moved into it, so the move is kept and nothing is buried.</summary>
    [Fact]
    public void A_move_into_a_folder_the_vault_deleted_for_good_brings_the_folder_back()
    {
        AddFolder("billing");
        ShareAnEditOf("github");
        Change(VaultPath, vault => Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("billing")));
        Change(CopyPath, vault => Move(vault, _stripe, "billing"));

        var report = MergeCopy();

        Assert.Equal("billing", FolderOf("stripe"));
        Assert.Contains(new MergePlace(new EntryName("billing", "stripe"), MergePlaceOutcome.Moved), report.Places);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("edit")]
    [InlineData("add")]
    [InlineData("rename")]
    public void A_folder_the_copy_recycled_goes_only_when_the_vault_changed_nothing_in_it(string? change)
    {
        ShareAnEditOf("github");
        if (change is not null)
        {
            Change(VaultPath, vault =>
            {
                switch (change)
                {
                    case "edit":
                        Update(vault, "stripe", "edited");
                        break;
                    case "add":
                        vault.AddEntry(new VaultEntry { Title = "new", GroupPath = _work, Password = "new-0" });
                        break;
                    default:
                        Assert.Equal(GroupOutcome.Renamed, vault.RenameGroup(_work, "office", out _));
                        break;
                }
            });
        }

        Change(CopyPath, vault => vault.RecycleGroupUnchecked(_work));

        var report = MergeCopy();

        var folder = change == "rename" ? "office" : _work;
        Assert.Equal(change is null ? null : folder, FolderOf("stripe"));
        Assert.Contains(new MergePlace(new EntryName(string.Empty, folder), change is null ? MergePlaceOutcome.Recycled : MergePlaceOutcome.KeptFromBin), report.Places);
    }

    /// <summary>
    /// Deleting a folder puts each of its items in the bin, so the merge judges each: the ones the vault left alone go to the bin, and an edited
    /// or added one stays with its folder.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("edit")]
    [InlineData("add")]
    public void A_folder_the_copy_deleted_for_good_takes_only_the_items_the_vault_left_alone(string? change)
    {
        ShareAnEditOf("github");
        // The copy shares a change made after the folder's last one, which shows its deletion saw the folder as it was.
        Change(VaultPath, vault => vault.AddEntry(new VaultEntry { Title = "home", GroupPath = "home", Password = "home-0" }));
        File.Copy(VaultPath, CopyPath, overwrite: true);
        if (change == "edit")
        {
            Change(VaultPath, vault => Update(vault, "stripe", "edited"));
        }
        else if (change == "add")
        {
            Change(VaultPath, vault => vault.AddEntry(new VaultEntry { Title = "new", GroupPath = _work, Password = "new-0" }));
        }

        Change(CopyPath, vault => Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup(_work)));

        var report = MergeCopy();

        Assert.Null(FolderOf("github"));
        Assert.Contains(new MergePlace(new EntryName(_work, "github"), MergePlaceOutcome.Recycled), report.Places);
        Assert.Equal(change == "edit" ? _work : null, FolderOf("stripe"));
        Assert.Equal(change == "add" ? _work : null, FolderOf("new"));
        using (var merged = ClaimedVault.Open(VaultPath, _password, _clock))
        {
            Assert.Equal(change is not null, merged.ReadGroupPaths().Contains(_work));
        }

        Assert.Equal(change == "edit" ? "edited" : "stripe-0", PasswordKept("stripe"));
        Assert.Equal("shared", PasswordKept("github"));
    }

    [Fact]
    public void A_folder_moved_only_in_the_copy_moves_in_the_vault()
    {
        AddFolder("clients");
        ShareAnEditOf("github");
        Change(CopyPath, vault => Assert.Equal(GroupOutcome.Moved, vault.MoveGroup(_work, "clients", out _)));

        var report = MergeCopy();

        Assert.Equal("clients/work", FolderOf("stripe"));
        Assert.Equal(new MergePlace(new EntryName("clients", _work), MergePlaceOutcome.Moved), Assert.Single(report.Places));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_empty_folder_renamed_on_one_side_survives_its_deletion_on_the_other_and_an_unchanged_one_goes(bool deletedInVault)
    {
        AddFolder("old");
        AddFolder("empty");
        ShareAnEditOf("github");
        Change(deletedInVault ? CopyPath : VaultPath, vault => Assert.Equal(GroupOutcome.Renamed, vault.RenameGroup("old", "renamed", out _)));
        Change(deletedInVault ? VaultPath : CopyPath, vault =>
        {
            Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("old"));
            Assert.Equal(GroupOutcome.Deleted, vault.DeleteGroup("empty"));
            vault.EmptyRecycleBin();
        });

        var report = MergeCopy();

        using var merged = ClaimedVault.Open(VaultPath, _password, _clock);
        var folders = merged.ReadGroupPaths();
        Assert.Contains("renamed", folders);
        Assert.DoesNotContain("empty", folders);
        Assert.Contains(new MergePlace(new EntryName(string.Empty, "renamed"), MergePlaceOutcome.FolderKept), report.Places);
        Assert.Contains(new MergePlace(new EntryName(string.Empty, "empty"), MergePlaceOutcome.FolderRemoved), report.Places);
    }

    /// <summary>Editing an item stamps its folder, so a rename made only in the copy can read as older; it is then named, not lost silently.</summary>
    [Fact]
    public void A_folders_name_in_the_copy_that_reads_as_older_is_named()
    {
        ShareAnEditOf("github");
        Change(CopyPath, vault => Assert.Equal(GroupOutcome.Renamed, vault.RenameGroup(_work, "office", out _)));
        Change(VaultPath, vault => Update(vault, "github", "later"));

        var report = MergeCopy();

        Assert.Equal(new MergePlace(new EntryName(string.Empty, _work), MergePlaceOutcome.FolderDetailsKept), Assert.Single(report.Places));
        Assert.Equal(new MergeRenamedGroup(_work, "office"), Assert.Single(report.RenamedGroups));
    }

    [Fact]
    public void A_folder_and_a_folders_name_only_the_copy_has_come_in_and_are_named()
    {
        ShareAnEditOf("github");
        Change(CopyPath, vault =>
        {
            Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "fresh", out _));
            Assert.Equal(GroupOutcome.Renamed, vault.RenameGroup(_work, "office", out _));
        });

        var report = MergeCopy();

        Assert.Equal("office", FolderOf("stripe"));
        Assert.Equivalent(
            new[]
            {
                new MergePlace(new EntryName(string.Empty, "fresh"), MergePlaceOutcome.FolderAdded),
                new MergePlace(new EntryName(string.Empty, "office"), MergePlaceOutcome.FolderDetailsTaken),
            },
            report.Places,
            strict: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_saved_search_one_side_made_is_kept_and_named(bool madeInVault)
    {
        ShareAnEditOf("github");
        Change(madeInVault ? VaultPath : CopyPath, vault => vault.WriteSmartGroups([SmartGroups.New("mine", [new SmartCondition(SmartRule.TagIs, "mine")])]));

        var report = MergeCopy();

        Assert.Equal(["mine"], SavedSearches());
        Assert.Equal(new MergeSmartGroup("mine", madeInVault ? MergeSmartGroupOutcome.Kept : MergeSmartGroupOutcome.Added), Assert.Single(report.SmartGroups));
    }

    /// <summary>Merging one copy makes its later change shared, which does not show that a second copy had ever held the vault's search.</summary>
    [Fact]
    public void A_saved_search_made_in_the_vault_survives_a_second_copy_merged_after_the_first()
    {
        var secondCopy = Path.Combine(_directory, "vault (conflicted copy 2026-11-10 120000).kdbx");
        ShareAnEditOf("github");
        Change(VaultPath, vault => vault.WriteSmartGroups([SmartGroups.New("mine", [new SmartCondition(SmartRule.TagIs, "mine")])]));
        Change(CopyPath, vault => Update(vault, "github", "later"));
        File.Copy(CopyPath, secondCopy);
        MergeCopy();

        var report = MergeCopy(secondCopy);

        Assert.Equal(["mine"], SavedSearches());
        Assert.Equal(new MergeSmartGroup("mine", MergeSmartGroupOutcome.Kept), Assert.Single(report.SmartGroups));
    }

    /// <summary>A search the vault deleted stays deleted; one the copy lacks stays in the vault, since losing a rule costs more than deleting it again.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_saved_search_only_one_side_still_has_ends_as_the_vault_has_it_and_is_named(bool deletedInVault)
    {
        Change(VaultPath, vault => vault.WriteSmartGroups([SmartGroups.New("shared", [new SmartCondition(SmartRule.TagIs, "shared")])]));
        ShareAnEditOf("github");
        Change(deletedInVault ? VaultPath : CopyPath, vault => vault.WriteSmartGroups([]));

        var report = MergeCopy();

        Assert.Equal(deletedInVault ? [] : ["shared"], SavedSearches());
        Assert.Equal(new MergeSmartGroup("shared", deletedInVault ? MergeSmartGroupOutcome.LeftOut : MergeSmartGroupOutcome.Kept), Assert.Single(report.SmartGroups));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_saved_search_changed_on_both_sides_is_the_laters_and_the_other_is_named(bool copyLater)
    {
        var search = SmartGroups.New("shared", [new SmartCondition(SmartRule.TagIs, "shared")]);
        Change(VaultPath, vault => vault.WriteSmartGroups([search]));
        ShareAnEditOf("github");
        Change(copyLater ? VaultPath : CopyPath, vault => vault.WriteSmartGroups([search with { Name = "earlier" }]));
        Change(copyLater ? CopyPath : VaultPath, vault => vault.WriteSmartGroups([search with { Name = "later" }]));

        var report = MergeCopy();

        Assert.Equal(["later"], SavedSearches());
        Assert.Equal(["earlier"], report.ReplacedSmartGroups);
    }

    /// <summary>A search an earlier keypaste saved has no date, so a copy's comes in once, dated, and a later deletion of it then holds.</summary>
    [Fact]
    public void A_saved_search_without_a_date_comes_back_once_and_its_next_deletion_holds()
    {
        ShareAnEditOf("github");
        Change(CopyPath, vault => vault.WriteSmartGroups([SmartGroups.New("undated", [new SmartCondition(SmartRule.TagIs, "undated")])]));
        Undate(CopyPath);

        Assert.Equal(MergeSmartGroupOutcome.Added, Assert.Single(MergeCopy().SmartGroups).Outcome);
        Assert.Equal(["undated"], SavedSearches());

        ShareAnEditOf("github");
        Change(VaultPath, vault => vault.WriteSmartGroups([]));
        Assert.Equal(MergeSmartGroupOutcome.LeftOut, Assert.Single(MergeCopy().SmartGroups).Outcome);
        Assert.Empty(SavedSearches());
    }

    [Fact]
    public void A_copy_that_opens_with_other_credentials_is_refused_and_left_alone()
    {
        using (var phone = ClaimedVault.Open(CopyPath, _password))
        {
            Assert.Equal(VaultAccessOutcome.Changed, phone.ChangeAccess(new VaultAccessChange(true, AccessKeyfileChange.Keep), "another password", "another password").Outcome);
        }

        var before = File.ReadAllBytes(VaultPath);
        using var open = ClaimedVault.Open(VaultPath, _password);

        Assert.Equal(VaultMergeSaveOutcome.KeyRefused, open.MergeConflictedCopy(CopyPath, save: true).Outcome);
        Assert.Equal(before, File.ReadAllBytes(VaultPath));
        Assert.True(File.Exists(CopyPath));
    }

    [Fact]
    public void A_group_holding_two_items_of_one_name_can_be_moved_and_renamed()
    {
        using var vault = ClaimedVault.Open(VaultPath, _password);
        vault.AddEntry(new VaultEntry { Title = "stripe", GroupPath = _work, Password = "second" });
        vault.AddEntry(new VaultEntry { Title = "elsewhere", GroupPath = "dest", Password = "p" });

        Assert.Equal(GroupOutcome.Renamed, vault.RenameGroup(_work, "billing", out _));
        Assert.Equal(GroupOutcome.Moved, vault.MoveGroup("billing", "dest", out _));
    }

    private IReadOnlyList<string> Found()
    {
        var copies = new ConflictedCopies();
        using var open = ClaimedVault.Open(VaultPath, _password);
        copies.Look(open);
        return copies.Found;
    }

    private static void Edit(string path, string title, string password)
    {
        using var vault = ClaimedVault.Open(path, _password);
        Assert.True(vault.UpdateEntry(new VaultEntry { Title = title, GroupPath = _work, Username = "user", Password = password }));
        vault.Save();
    }

    private static void Update(Vault vault, string title, string password) =>
        Assert.True(vault.UpdateEntry(new VaultEntry { Title = title, GroupPath = _work, Username = "user", Password = password }));

    private static void Move(Vault vault, EntryName item, string folder) => Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(item, folder, out _));

    private static void Recycle(Vault vault, EntryName item) => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(item));

    private void AddFolder(string name) => Change(VaultPath, vault => Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, name, out _)));

    /// <summary>Takes the date off every saved search in a closed file, as keypaste 1.0.2 wrote them.</summary>
    private static void Undate(string path)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_password), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(path), key, null);
            var data = database.RootGroup.CustomData;
            data.Set(SmartGroups.CustomDataKey, Regex.Replace(data.Get(SmartGroups.CustomDataKey), "\"changed\":\"[^\"]*\",", string.Empty));
            database.Save(null);
        }
        finally
        {
            database.Close();
        }
    }

    private string? FolderOf(string title)
    {
        using var vault = ClaimedVault.Open(VaultPath, _password, _clock);
        return vault.ReadEntries().SingleOrDefault(entry => entry.Title == title)?.GroupPath;
    }

    private IEnumerable<string> SavedSearches()
    {
        using var vault = ClaimedVault.Open(VaultPath, _password, _clock);
        return [.. vault.ReadSmartGroups().Select(group => group.Name)];
    }

    private static void Purge(Vault vault, string title)
    {
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(_work, title), out var recycled));
        Assert.True(vault.PurgeRecycled(recycled));
    }

    private void Purge(string path, string title) => Change(path, vault => Purge(vault, title));

    /// <summary>Opens a file an hour after the last change, changes it, saves and closes it.</summary>
    private void Change(string path, Action<Vault> change)
    {
        _clock.Advance(TimeSpan.FromHours(1));
        using var vault = ClaimedVault.Open(path, _password, _clock);
        change(vault);
        vault.Save();
    }

    /// <summary>Edits an item in the vault, then makes the copy of it anew, so the edit is the last change both hold.</summary>
    private void ShareAnEditOf(string title)
    {
        Change(VaultPath, vault => Update(vault, title, "shared"));
        File.Copy(VaultPath, CopyPath, overwrite: true);
    }

    /// <summary>The item of the edit is still in the vault or its bin, or the report names it as gone; never neither.</summary>
    private void AssertNamedOrKept(VaultMergeReport report, string password, bool deletedInFile)
    {
        if (PasswordKept("stripe") is { } kept)
        {
            Assert.Equal(password, kept);
            Assert.Equal(_stripe, Assert.Single(report.Kept).Item);
            return;
        }

        Assert.Equal(new MergeRemovedItem(_stripe, deletedInFile), Assert.Single(report.Removed));
    }

    private VaultMergeReport MergeCopy(string? copy = null)
    {
        using var open = ClaimedVault.Open(VaultPath, _password, _clock);
        var result = open.MergeConflictedCopy(copy ?? CopyPath, save: true);
        Assert.Equal(VaultMergeSaveOutcome.Saved, result.Outcome);
        return result.Report!;
    }

    /// <summary>The password of the one item of a title in the vault's file, restored first when it is in the bin; null when the file holds none.</summary>
    private string? PasswordKept(string title)
    {
        using var vault = ClaimedVault.Open(VaultPath, _password, _clock);

        foreach (var recycled in vault.ReadRecycled().Where(recycled => recycled.Title == title).ToList())
        {
            Assert.True(vault.RestoreRecycled(recycled.Id) is RestoreOutcome.Restored or RestoreOutcome.RestoredToRoot);
        }

        return vault.ReadEntries().SingleOrDefault(entry => entry.Title == title)?.Password;
    }
}
