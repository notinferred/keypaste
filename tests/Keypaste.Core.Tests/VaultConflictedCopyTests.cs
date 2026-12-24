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
    [InlineData("vault (Dan's conflicted copy 2026-11-09).kdbx", true)]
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
            Assert.Equal(GroupOutcome.Recycled, vault.DeleteGroup(_work));
            vault.EmptyRecycleBin();
        });

        var report = MergeCopy();

        Assert.Equal("edited", PasswordKept("stripe"));
        Assert.Null(PasswordKept("github"));
        Assert.Equal(_stripe, Assert.Single(report.Kept).Item);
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
