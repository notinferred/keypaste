using System.Globalization;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A vault with one <c>.env</c> item, upgraded, edited and merged in the orders that could bring back an old value or a deleted one.</summary>
[Trait("Level", "Integration")]
public sealed class UpgradeMergeTests : IDisposable
{
    private const string _password = "pw";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-upgrade-merge-").FullName;
    private int _copies;

    private string A => Path.Combine(_directory, "a.kdbx");

    private string B => Path.Combine(_directory, "b.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A .env item that keeps a note stays in its folder without its variables. KeePassXC's merge takes the older keypaste's later edit of it whole, the old FOO included.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_value_set_after_the_upgrade_stays_when_KeePassXC_merges_an_edit_of_another_variable(bool intoUpgraded)
    {
        Seed(note: true);
        Upgrade(A, 2);
        Set(A, 3, "FOO", "foo-3");
        OldEdit(B, 5, "BAR", "bar-5");
        var (target, source) = intoUpgraded ? (A, B) : (B, A);

        KeePassXcModel.Merge(target, source, _password);
        Upgrade(target, 6);

        Assert.Equal("BAR=bar-5 FOO=foo-3", Run(target));
    }

    /// <summary>The same through keypaste's own merge.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    [InlineData(0)]
    public void A_value_set_after_the_upgrade_stays_when_keypaste_merges_an_edit_of_another_variable(int historyLimit)
    {
        Seed(note: true, historyLimit);
        Upgrade(A, 2);
        Set(A, 3, "FOO", "foo-3");
        OldEdit(B, 5, "BAR", "bar-5");

        MergeCopy(A, B, 6);

        Assert.Equal("BAR=bar-5 FOO=foo-3", Run(A));
    }

    /// <summary>FOO was removed from .env by keypaste 1.0.2, then the vault was upgraded; an untouched old copy still has it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_variable_removed_before_the_upgrade_stays_removed_when_an_untouched_old_copy_is_merged(bool copyUpgraded)
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", null);
        Upgrade(A, 4);

        if (copyUpgraded)
        {
            Upgrade(B, 5);
        }

        MergeCopy(A, B, 6);

        Assert.Equal("BAR=bar-1", Run(A));
    }

    /// <summary>The value was set by a computer whose clock is ahead, and the person deletes the variable for good.</summary>
    [Fact]
    public void A_variable_deleted_for_good_stays_deleted_though_its_value_was_set_by_a_clock_ahead()
    {
        Seed(note: false);
        OldEdit(A, 10, "FOO", "foo-ahead");
        Upgrade(A, 5);
        RemoveForGood(A, 5, "FOO");

        Upgrade(A, 6);

        Assert.Equal("BAR=bar-1", Run(A));
    }

    /// <summary>Neither copy had a Trash, so each upgrade makes one; KeePassXC keeps the target's and brings the other in as a folder.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_upgraded_copies_KeePassXC_merges_give_a_command_the_later_value(bool intoFirst)
    {
        Seed(note: false);
        Upgrade(A, 2);
        Upgrade(B, 3);
        Set(A, 4, "FOO", "foo-4");
        var (target, source) = intoFirst ? (A, B) : (B, A);

        KeePassXcModel.Merge(target, source, _password);
        Upgrade(target, 6);

        Assert.Equal("BAR=bar-1 FOO=foo-4", Run(target));
    }

    /// <summary>Each copy made a Trash of its own before its upgrade, so KeePassXC brings one in as an ordinary folder with the .env item in it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_upgraded_copies_with_a_Trash_each_give_a_command_the_later_value(bool intoFirst)
    {
        Seed(note: false);
        AddTrash(A);
        AddTrash(B);
        Upgrade(A, 2);
        Upgrade(B, 3);
        Set(A, 4, "FOO", "foo-4");
        var (target, source) = intoFirst ? (A, B) : (B, A);

        KeePassXcModel.Merge(target, source, _password);
        Upgrade(target, 6);

        Assert.Equal("BAR=bar-1 FOO=foo-4", Run(target));
    }

    /// <summary>Two copies upgraded apart each make a record of the project, under the same IDs, and one then renames a stage.</summary>
    [Fact]
    public void A_stage_renamed_after_two_upgrades_goes_by_one_name_once_the_copies_are_merged()
    {
        Seed(note: false);
        ForeignEdit.InFile(A, _password, database => database.RootGroup.GetEntries(true).Single(IsHome).AddTag("env:shop:prod"));
        File.Copy(A, B, overwrite: true);
        Upgrade(A, 2);
        Upgrade(B, 3);
        var stage = string.Empty;
        InKeypaste(A, 4, vault =>
        {
            stage = Assert.Single(ProjectMemberships.Read(vault).StageIdsOf(Assert.Single(ProjectMemberships.Read(vault).IdsOf("shop")), "prod"));
            Assert.True(StageRename.Preview(vault, "shop", "prod", "live").TryApply(vault, out var problem), problem);
        });

        MergeCopy(A, B, 6);

        using var merged = Open(A, 7);
        var places = ProjectMemberships.Read(merged).Places;
        Assert.Equal(["live"], places.Projects.SelectMany(project => project.Stages).Single(each => each.Key == places.KeyOf(stage)).Names);
    }

    /// <summary>KeePassXC, open on a copy no keypaste upgraded, merges the upgraded one in.</summary>
    [Fact]
    public void An_upgraded_copy_KeePassXC_merges_into_an_old_one_gives_a_command_the_later_value()
    {
        Seed(note: false);
        Upgrade(A, 2);
        Set(A, 4, "FOO", "foo-4");

        KeePassXcModel.Merge(B, A, _password);
        Upgrade(B, 6);

        Assert.Equal("BAR=bar-1 FOO=foo-4", Run(B));
    }

    /// <summary>The vault's own folder was renamed after the upgrade; an old copy nobody touched is merged.</summary>
    [Fact]
    public void An_untouched_old_copy_does_not_undo_a_change_of_the_vaults_top_folder()
    {
        Seed(note: false);
        Upgrade(A, 2);
        ForeignEdit.InFile(A, _password, database =>
        {
            database.RootGroup.Name = "Renamed";
            database.RootGroup.Notes = "a note";
            database.RootGroup.LastModificationTime = Day(4).UtcDateTime;
        });
        Set(A, 5, "FOO", "foo-5");

        MergeCopy(A, B, 6);

        Assert.Equal("Renamed a note", ForeignEdit.Read(A, _password, database => $"{database.RootGroup.Name} {database.RootGroup.Notes}"));
    }

    /// <summary>The copy from before the upgrade opens and is the file byte for byte, even for a vault whose upgrade only adds IDs.</summary>
    [Fact]
    public void The_copy_kept_before_the_upgrade_is_the_file_as_it_was_and_opens()
    {
        Seed(note: false);
        var before = File.ReadAllBytes(A);
        string kept;

        using (var vault = Open(A, 2))
        {
            kept = VaultUpgrade.Run(vault)!.Backup!.Path;
        }

        Assert.Equal(before, File.ReadAllBytes(kept));
        Assert.Contains("foo-1", Values(kept));
    }

    /// <summary>The item is moved to another project in keypaste; KeePassXC 2.8 puts its old version back while keypaste has a change of it open.</summary>
    [Fact]
    public void An_old_version_put_back_in_KeePassXC_never_joins_its_old_project_through_a_merge()
    {
        ManualClock clock = new();
        EntryName item = new("logins", "database");
        string shop;

        using (var vault = ClaimedVault.Create(A, _password, clock))
        {
            foreach (var (title, tag) in new[] { ("database", "env:shop:prod"), ("mail", "env:shop:prod"), ("ledger", "env:bank") })
            {
                vault.AddEntry(new VaultEntry { GroupPath = "logins", Title = title, Password = "p" });
                vault.AddTag(new EntryName("logins", title), tag);
            }

            vault.Save();
            shop = Assert.Single(ProjectMemberships.Read(vault).IdsOf("shop"));
            clock.Advance(TimeSpan.FromHours(1));
            vault.RemoveTags(item, ["env:shop:prod"]);
            clock.Advance(TimeSpan.FromHours(1));
            vault.AddTag(item, "env:bank");
            vault.Save();
        }

        using var open = ClaimedVault.Open(A, _password, clock);
        clock.Advance(TimeSpan.FromHours(1));
        open.SetFields(item, [new FieldWrite("API_KEY", "mine", Protect: true)]);
        clock.Advance(TimeSpan.FromHours(1));
        ForeignEdit.InFile(A, _password, database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "database");
            var index = entry.History.ToList().FindIndex(version => version.HasTag("env:shop:prod"));
            KeePassXcModel.Restore(entry, index, clock.GetUtcNow().UtcDateTime, keepsCustomData: true);
        });

        var saved = open.MergeAnotherSave();

        using var merged = saved.Copy!;
        var memberships = ProjectMemberships.Read(merged);
        Assert.Equal(StageMembership.Asks, memberships.Of(merged.EntryUuid(item)!, shop));
        Assert.Contains("mine", Values(A));
    }

    /// <summary>A rule for a stage is made for its ID, so an item added to the stage since has it, and one added under the stage's old name has not.</summary>
    [Theory]
    [InlineData("live", true)]
    [InlineData("prod", false)]
    public void A_stage_renamed_in_one_copy_keeps_its_name_when_the_other_changed_the_record_later(string added, bool isIn)
    {
        ManualClock clock = new();

        using (var vault = ClaimedVault.Create(A, _password, clock))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "logins", Title = "database", Password = "p" });
            vault.AddTag(new EntryName("logins", "database"), "env:shop:prod");
            vault.SetFields(new EntryName("logins", "database"), [new FieldWrite("API_KEY", "one", Protect: true)]);
            vault.Save();
        }

        File.Copy(A, B);
        string shop;
        string stage;
        clock.Advance(TimeSpan.FromHours(1));

        using (var vault = ClaimedVault.Open(A, _password, clock))
        {
            shop = Assert.Single(ProjectMemberships.Read(vault).IdsOf("shop"));
            stage = Assert.Single(ProjectMemberships.Read(vault).StageIdsOf(shop, "prod"));
            Assert.True(StageRename.Preview(vault, "shop", "prod", "live").TryApply(vault, out var problem), problem);
            vault.Save();
        }

        clock.Advance(TimeSpan.FromHours(1));

        using (var vault = ClaimedVault.Open(B, _password, clock))
        {
            ProjectRecords.Ensure(vault, "shop");
            vault.Save();
        }

        clock.Advance(TimeSpan.FromHours(1));

        using (var vault = ClaimedVault.Open(A, _password, clock))
        {
            Assert.Equal(VaultMergeSaveOutcome.Saved, vault.MergeConflictedCopy(B, save: true).Outcome);
        }

        using var merged = ClaimedVault.Open(A, _password, clock);
        merged.AddEntry(new VaultEntry { GroupPath = "logins", Title = "queue", Password = "p" });
        merged.AddTag(new EntryName("logins", "queue"), $"env:shop:{added}");
        var memberships = ProjectMemberships.Read(merged);
        Assert.Equal(isIn ? StageMembership.Member : StageMembership.NotIn, memberships.Of(merged.EntryUuid(new EntryName("logins", "queue"))!, shop, stage));
    }

    /// <summary>A variable's own item deleted for good stays deleted when an older keypaste's later edit of another variable reaches the .env item.</summary>
    [Fact]
    public void A_variable_deleted_for_good_stays_deleted_when_an_old_copy_changed_another_later()
    {
        Seed(note: true);
        Upgrade(A, 2);
        RemoveForGood(A, 3, "FOO");
        OldEdit(B, 5, "BAR", "bar-5");

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 6);

        Assert.Equal("BAR=bar-5", Run(A));
    }

    /// <summary>The person took FOO out of the old copy and later set it there again, to the value it had: that is the last thing anyone set.</summary>
    [Fact]
    public void A_value_removed_and_set_again_in_an_old_copy_counts_from_when_it_was_set_again()
    {
        Seed(note: true);
        Upgrade(A, 2);
        Set(A, 4, "FOO", "foo-4");
        OldEdit(B, 3, "FOO", null);
        OldEdit(B, 5, "FOO", "foo-1");

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 6);

        Assert.Equal("BAR=bar-1 FOO=foo-1", Run(A));
        Assert.Contains("foo-4", Values(A));
    }

    /// <summary>
    /// KeePassXC lists both copies' versions of .env in one history. The later one has the first FOO again, which a person may have set again there or
    /// never touched, so both values stay in use and a command asks, once.
    /// </summary>
    [Theory]
    [InlineData("foo-1")]
    [InlineData("foo-3")]
    public void A_value_set_before_the_upgrade_is_offered_when_KeePassXC_merges_a_later_edit_beside_it(string picked)
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", "foo-3");
        Upgrade(A, 4);
        OldEdit(B, 5, "BAR", "bar-5");

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 6);

        Assert.Contains("is on more than one item", Run(A), StringComparison.Ordinal);
        Assert.Superset(new HashSet<string> { "foo-1", "foo-3", "bar-5" }, Live(A));
        Assert.Superset(new HashSet<string> { "bar-1" }, Values(A));

        var other = ForeignEdit.Read(A, _password, database => database.RootGroup.GetEntries(true)
            .Where(entry => entry.ParentGroup.Name == "shop" && entry.Strings.Exists("FOO") && entry.Strings.ReadSafe("FOO") != picked)
            .Select(entry => new EntryName("env/shop", entry.Strings.ReadSafe(PwDefs.TitleField)) { Uuid = entry.Uuid.ToHexString() }).Single());
        InKeypaste(A, 7, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(other, out _)));
        Upgrade(A, 8);
        MergeCopy(A, B, 9);

        Assert.Equal($"BAR=bar-5 FOO={picked}", Run(A));
        Assert.Superset(new HashSet<string> { "foo-1", "foo-3", "bar-1", "bar-5" }, Values(A));
    }

    /// <summary>FOO was removed, then set again in both copies by an older keypaste, so no item holds it. The copy KeePassXC keeps whole has the older FOO beside a later BAR.</summary>
    [Fact]
    public void A_variable_without_an_item_is_offered_with_each_value_that_may_be_the_later()
    {
        Seed(note: true);
        OldEdit(B, 2, "FOO", null);
        MergeCopy(A, B, 3);
        OldKeypasteSets(B, 5, "FOO", "foo-5");
        OldKeypasteSets(A, 6, "FOO", "foo-6");
        OldKeypasteSets(B, 8, "BAR", "bar-8");

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 9);

        Assert.Contains("is on more than one item", Run(A), StringComparison.Ordinal);
        Assert.Superset(new HashSet<string> { "foo-5", "foo-6", "bar-8" }, Live(A));
    }

    /// <summary>The history from the upgrade on was trimmed, so only the item itself still says the upgrade took FOO out and no person did.</summary>
    [Fact]
    public void A_note_edited_until_the_history_has_no_split_removes_no_variable()
    {
        Seed(note: true);
        Upgrade(A, 2);

        ForeignEdit.InFile(A, _password, database =>
        {
            var home = database.RootGroup.GetEntries(true).Single(IsHome);
            home.CreateBackup(null);
            home.Strings.Set(PwDefs.NotesField, new ProtectedString(false, "another note"));
            home.LastModificationTime = Day(5).UtcDateTime;

            foreach (var version in home.History.Where(version => !version.Strings.Exists("FOO")).ToList())
            {
                home.History.Remove(version);
            }
        });
        Upgrade(A, 6);

        Assert.Equal("BAR=bar-1 FOO=foo-1", Run(A));
    }

    /// <summary>keypaste merged the older copy already, so KeePassXC merging it again brings nothing new and there is nothing to ask.</summary>
    [Fact]
    public void Merging_the_same_older_copy_again_in_KeePassXC_asks_nothing()
    {
        Seed(note: false, -1, trash: false);
        OldKeypasteSets(A, 2, "BAR", "bar-2");
        MergeCopy(A, B, 3);
        OldKeypasteSets(B, 4, "FOO", "foo-4");
        MergeCopy(A, B, 5);

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 7);

        Assert.Equal("BAR=bar-2 FOO=foo-4", Run(A));
    }

    /// <summary>One copy removed FOO after the other had changed it, so the removal is the later of the two and the changed value stays in the history of .env alone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_variable_removed_after_the_other_copy_changed_it_goes_and_its_value_stays_in_history(bool note)
    {
        Seed(note);
        OldEdit(A, 5, "FOO", null);
        Upgrade(A, 6);
        OldEdit(B, 3, "FOO", "foo-3");

        MergeCopy(A, B, 7);
        Upgrade(A, 8);

        Assert.Equal("BAR=bar-1", Run(A));
        Assert.Contains("foo-3", Values(A));
        Assert.DoesNotContain(ForeignEdit.Read(A, _password, database => database.RootGroup.GetEntries(true).Select(entry => entry.Strings.ReadSafe(PwDefs.TitleField)).ToList()), title => title == "FOO");
    }

    /// <summary>An older keypaste changed FOO in one copy, before its upgrade and after it, then BAR in the other.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_last_value_of_each_variable_stays_when_an_older_keypaste_changed_both_copies(bool trash)
    {
        Seed(note: false, -1, trash);
        OldKeypasteSets(A, 2, "FOO", "foo-2");
        Upgrade(A, 3);
        OldKeypasteSets(A, 7, "FOO", "foo-7");
        OldKeypasteSets(B, 8, "BAR", "bar-8");

        MergeCopy(A, B, 10);
        Upgrade(A, 11);

        Assert.Equal("BAR=bar-8 FOO=foo-7", Run(A));
    }

    /// <summary>An older keypaste removed BAR and both copies have that; it then set FOO in one and BAR again in the other.</summary>
    [Fact]
    public void A_variable_set_again_in_one_copy_stays_when_the_other_changed_beside_its_removal()
    {
        Seed(note: true);
        OldEdit(A, 2, "BAR", null);
        KeePassXcModel.Merge(B, A, _password);
        OldEdit(A, 5, "FOO", "foo-5");
        OldEdit(B, 6, "BAR", "bar-6");

        MergeCopy(A, B, 7);
        Upgrade(A, 8);

        Assert.Equal("BAR=bar-6 FOO=foo-5", Run(A));
    }

    /// <summary>KeePassXC 2.7 trims a history to its limit whatever keypaste marked in it, so the version from before the upgrade is gone.</summary>
    [Fact]
    public void A_value_set_after_the_upgrade_stays_when_the_history_from_before_it_was_trimmed()
    {
        Seed(note: true);
        Upgrade(A, 2);
        Set(A, 3, "FOO", "foo-3");
        OldEdit(B, 5, "BAR", "bar-5");
        KeePassXcModel.Merge(A, B, _password);
        ForeignEdit.InFile(A, _password, database =>
        {
            var history = database.RootGroup.GetEntries(true).Single(IsHome).History;

            while (history.UCount > 1)
            {
                history.RemoveAt(0);
            }
        });

        Upgrade(A, 6);

        Assert.Equal("BAR=bar-5 FOO=foo-3", Run(A));
    }

    /// <summary>The person put the .env item in the Trash, or removed its last variable, before the upgrade; an old copy still has it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void A_home_item_deleted_before_the_upgrade_gives_nothing_back_when_an_old_copy_is_merged(bool inTrash, bool copyUpgraded)
    {
        Seed(note: false);

        if (inTrash)
        {
            InTrash(A, 3);
        }
        else
        {
            OldEdit(A, 3, "FOO", null);
            OldEdit(A, 4, "BAR", null);
        }

        Upgrade(A, 5);

        if (copyUpgraded)
        {
            Upgrade(B, 6);
        }

        MergeCopy(A, B, 7);

        Assert.DoesNotContain("foo-1", Live(A));
        Assert.DoesNotContain("bar-1", Live(A));
        Assert.Contains("foo-1", Values(A));
        Assert.Contains("bar-1", Values(A));
    }

    /// <summary>A .env item put in the Trash before the upgrade and back after it gives its variables again, and a merge with a copy that deleted them keeps them.</summary>
    [Fact]
    public void A_home_item_put_back_from_the_Trash_gives_its_variables_again()
    {
        Seed(note: false);
        InTrash(A, 3);
        Upgrade(A, 4);
        File.Copy(A, B, overwrite: true);
        ForeignEdit.InFile(A, _password, database =>
        {
            var home = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == ".env");
            home.ParentGroup.Entries.Remove(home);
            database.RootGroup.Groups.Single(group => group.Name == "env").Groups.Single().AddEntry(home, true);
            home.LocationChanged = Day(5).UtcDateTime;
        });

        Upgrade(A, 6);
        Assert.Equal("BAR=bar-1 FOO=foo-1", Run(A));

        MergeCopy(A, B, 7);
        Assert.Equal("BAR=bar-1 FOO=foo-1", Run(A));
    }

    /// <summary>KeePassXC's merge applies no deletion, so an upgraded old copy's item for a variable removed before the upgrade arrives live.</summary>
    [Fact]
    public void A_variable_removed_before_the_upgrade_goes_again_when_KeePassXC_brings_it_back()
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", null);
        Upgrade(A, 4);
        Upgrade(B, 5);

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 6);

        Assert.Equal("BAR=bar-1", Run(A));
        Assert.Contains("foo-1", Values(A));
    }

    /// <summary>KeePassXC 2.7 drops the custom data of the version an edit replaces, and with it what says the upgrade took the variables out.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_note_edited_in_KeePassXC_after_the_upgrade_removes_no_variable(int edits)
    {
        Seed(note: true);
        Upgrade(A, 2);

        for (var edit = 0; edit < edits; edit++)
        {
            ForeignEdit.InFile(A, _password, database => KeePassXcModel.Edit(
                database.RootGroup.GetEntries(true).Single(IsHome),
                Day(3 + edit).UtcDateTime,
                keepsCustomData: false,
                home => home.Strings.Set(PwDefs.NotesField, new ProtectedString(false, $"note {edit}"))));
        }

        Upgrade(A, 6);

        Assert.Equal("BAR=bar-1 FOO=foo-1", Run(A));
    }

    /// <summary>An old copy removed a variable after the vault was upgraded, and KeePassXC merges it: the item the upgrade made goes with it, unless it was changed since.</summary>
    [Theory]
    [InlineData(false, "BAR=bar-1")]
    [InlineData(true, "BAR=bar-1 FOO=foo-2")]
    public void A_variable_an_old_copy_removed_after_the_upgrade_goes_when_KeePassXC_merges_it(bool changed, string expected)
    {
        Seed(note: true);
        Upgrade(A, 2);

        if (changed)
        {
            Set(A, 3, "FOO", "foo-2");
        }

        OldEdit(B, 5, "FOO", null);

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 6);

        Assert.Equal(expected, Run(A));
        Assert.Contains("foo-1", Values(A));
    }

    /// <summary>Each upgrade that makes a Trash makes the same one, so what one copy deletes is not live in another after KeePassXC merges them.</summary>
    [Fact]
    public void An_item_deleted_in_one_upgraded_copy_is_not_live_in_another_KeePassXC_merges_it_into()
    {
        Seed(note: false);
        File.Copy(A, B, overwrite: true);
        Upgrade(A, 2);
        InKeypaste(A, 3, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", "FOO"), out _)));

        KeePassXcModel.Merge(B, A, _password);
        Upgrade(B, 5);

        Assert.Equal("BAR=bar-1", Run(B));
        Assert.Single(ForeignEdit.Read(B, _password, database => database.RootGroup.GetGroups(true).Where(group => group.Name == "Recycle Bin").ToList()));
    }

    /// <summary>The vault turned its Trash off after the upgrade; an old copy nobody touched, whose conversion makes a Trash, is merged.</summary>
    [Fact]
    public void An_untouched_old_copy_does_not_change_the_Trash_or_a_record()
    {
        Seed(note: false);
        Upgrade(A, 2);
        ForeignEdit.InFile(A, _password, database =>
        {
            database.RootGroup.FindGroup(database.RecycleBinUuid, true).Name = "Bin";
            database.RootGroup.FindGroup(database.RecycleBinUuid, true).LastModificationTime = Day(4).UtcDateTime;
        });

        MergeCopy(A, B, 6);

        Assert.Equal("Bin", ForeignEdit.Read(A, _password, database => database.RootGroup.FindGroup(database.RecycleBinUuid, true).Name));
    }

    /// <summary>An older keypaste's edit reaches a variable the person deleted here, which only the vault can say.</summary>
    [Fact]
    public void The_vault_names_an_item_in_the_Trash_that_took_a_later_value()
    {
        Seed(note: false);
        Upgrade(A, 2);
        InKeypaste(A, 3, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", "FOO"), out _)));
        OldEdit(B, 5, "FOO", "foo-5");
        KeePassXcModel.Merge(A, B, _password);

        using var vault = Open(A, 6);
        VaultUpgrade.Run(vault);

        Assert.Equal("FOO", Assert.Single(vault.ValuesTakenInTrash).Title);
    }

    /// <summary>
    /// Random runs over two copies of a vault an older keypaste wrote: edits by it and by this one, upgrades, a variable removed before any
    /// upgrade, and merges by keypaste and by KeePassXC, with a .env item that goes or stays and the Trash on, on with none made yet, or off.
    /// Whatever the order, a command gets the value set last and none of a removed variable, and every value set is still in the file.
    /// </summary>
    [Theory]
    [MemberData(nameof(Runs))]
    public void Any_order_of_edits_upgrades_and_merges_leaves_the_value_set_last(int seed, bool note, bool trash, bool hasTrash)
    {
#pragma warning disable CA5394
        Random random = new(seed);
        Seed(note, -1, trash);

        if (hasTrash)
        {
            AddTrash(A);
            File.Copy(A, B, overwrite: true);
        }

        string[] names = ["FOO", "BAR"];
        Dictionary<string, string> last = new(StringComparer.Ordinal) { ["FOO"] = "foo-1", ["BAR"] = "bar-1" };
        List<string> set = ["foo-1", "bar-1"];
        List<string> steps = [];
        HashSet<string> upgraded = [];

        // The changes an older keypaste made on .env items that each copy holds.
        Dictionary<string, HashSet<int>> held = new(StringComparer.Ordinal) { [A] = [], [B] = [] };
        bool KeepsBoth() => held[A].IsSubsetOf(held[B]) || held[B].IsSubsetOf(held[A]);

        // Whether KeePassXC listed two copies' own changes in one history, where a value that comes back may be either copy's: only then may keypaste ask.
        var mixed = false;

        // KeePassXC keeps one of two .env items changed apart whole, and before any upgrade that is what each variable is, as it was in 1.0.2.
        Dictionary<string, HashSet<string>> kept = new(StringComparer.Ordinal) { ["FOO"] = [], ["BAR"] = [] };
        void MergeInKeePassXc(string into, string from)
        {
            var isApart = !KeepsBoth();
            KeePassXcModel.Merge(into, from, _password);
            held[into].UnionWith(held[from]);
            mixed |= isApart;

            if (isApart && !upgraded.Contains(into) && !upgraded.Contains(from))
            {
                foreach (var each in names)
                {
                    kept[each].Add(HomeValue(into, each));
                }
            }

            if (upgraded.Contains(from))
            {
                upgraded.Add(into);
            }
        }

        // The copy a removal in the other has not reached: an older keypaste changing its .env item, still whole, is one setting the variable again.
        string? unaware = null;
        var madeHome = false;

        // Short runs: a value wrongly in use is overwritten by the next edit of it.
        var length = random.Next(3, 11);

        for (var step = 0; step < length; step++)
        {
            var day = step + 2;
            var path = random.Next(2) == 0 ? A : B;
            var other = path == A ? B : A;
            var name = names[random.Next(names.Length)];
            var value = string.Create(CultureInfo.InvariantCulture, $"{name}-{step}");
            var kind = random.Next(8);

            switch (kind)
            {
                case 0 or 1 when path != unaware:
                    steps.Add($"{step} old {Path.GetFileName(path)} {name}");
                    madeHome |= OldKeypasteSets(path, day, name, value);
                    held[path].Add(step);
                    last[name] = value;
                    kept[name].Clear();
                    set.Add(value);
                    break;
                case 2:
                    steps.Add($"{step} new {Path.GetFileName(path)} {name}");
                    Upgrade(path, day);
                    upgraded.Add(path);

                    if (ItemOf(path, name) is { } item)
                    {
                        InKeypaste(path, day, vault => Assert.True(vault.SetFields(item, [new FieldWrite(name, value, Protect: true)])));
                        last[name] = value;
                        kept[name].Clear();
                        set.Add(value);
                    }

                    break;
                case 3 when upgraded.Count == 0 && set.Count == 2 && last.Count == 2:
                    steps.Add($"{step} old {Path.GetFileName(path)} removes {name}");
                    OldEdit(path, day, name, null);
                    held[path].Add(step);
                    last.Remove(name);
                    unaware = other;
                    break;
                case 4 or 5:
                    steps.Add($"{step} keypaste merges {Path.GetFileName(other)} into {Path.GetFileName(path)}");
                    MergeCopy(path, other, day);
                    held[path].UnionWith(held[other]);
                    upgraded.Add(path);
                    unaware = path == unaware ? null : unaware;
                    break;

                case 6 or 7:
                    steps.Add($"{step} KeePassXC merges {Path.GetFileName(other)} into {Path.GetFileName(path)}");
                    MergeInKeePassXc(path, other);
                    unaware = path == unaware ? null : unaware;
                    break;
                default:
                    steps.Add($"{step} upgrade {Path.GetFileName(path)}");
                    Upgrade(path, day);
                    upgraded.Add(path);
                    break;
            }
        }

        if (random.Next(2) == 0)
        {
            steps.Add("KeePassXC merges b.kdbx into a.kdbx");
            MergeInKeePassXc(A, B);
        }
        else
        {
            steps.Add("keypaste merges b.kdbx into a.kdbx");
            MergeCopy(A, B, 40);
        }
#pragma warning restore CA5394

        Upgrade(A, 41);
        var expected = string.Join(' ', last.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));
        var values = Values(A);
        var got = Run(A);

        // A variable removed and set again on a .env item of its own is one the other copy may still have on the first, and the person then picks between the two.
        var live = Live(A);
        var isAsked = (madeHome || mixed) && got.Contains("is on more than one item", StringComparison.Ordinal)
            && last.All(pair => live.Contains(pair.Value) || kept[pair.Key].Overlaps(live));
        var isKept = got.Split(' ').All(each => each.Split('=').Length == 2) && got.Split(' ').Select(each => each.Split('=')).ToDictionary(each => each[0], each => each[1], StringComparer.Ordinal) is var inUse
            && names.All(each => inUse.GetValueOrDefault(each) == last.GetValueOrDefault(each) || kept[each].Contains(inUse.GetValueOrDefault(each) ?? string.Empty));
        Assert.True(expected == got || isAsked || isKept, $"expected {expected}, got {got}, after {string.Join("; ", steps)}");
        Assert.True(set.TrueForAll(values.Contains), $"lost {string.Join(' ', set.Where(value => !values.Contains(value)))}, after {string.Join("; ", steps)}");
    }

    public static TheoryData<int, bool, bool, bool> Runs()
    {
        TheoryData<int, bool, bool, bool> runs = [];

        for (var seed = 1; seed <= 300; seed++)
        {
            runs.Add(seed, seed % 2 == 0, seed % 6 > 1, seed % 6 > 3);
        }

        return runs;
    }

    private static DateTimeOffset Day(int day) => new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day - 1);

    private static Vault Open(string path, int day) => ClaimedVault.Open(path, _password, new ManualClock(Day(day)));

    private static void InKeypaste(string path, int day, Action<Vault> work)
    {
        using var vault = Open(path, day);
        work(vault);
        vault.Save();
    }

    private static void Upgrade(string path, int day)
    {
        using var vault = Open(path, day);
        VaultUpgrade.Run(vault);
    }

    private static void Set(string path, int day, string name, string value) =>
        InKeypaste(path, day, vault => Assert.True(vault.SetFields(new EntryName("env/shop", name), [new FieldWrite(name, value)])));

    private static void RemoveForGood(string path, int day, string name) =>
        InKeypaste(path, day, vault =>
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", name), out var recycled));
            Assert.True(vault.PurgeRecycled(recycled));
        });

    private void MergeCopy(string into, string from, int day)
    {
        var copy = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"copy-{++_copies}.kdbx"));
        File.Copy(from, copy);
        using var vault = Open(into, day);
        var merged = vault.MergeConflictedCopy(copy, save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
    }

    /// <summary>What a command run in <c>shop/dev</c> gets, or why it gets nothing.</summary>
    private static string Run(string path)
    {
        using var vault = Open(path, 50);
        var resolved = EnvResolution.Resolve(vault, "shop", "dev", TimeProvider.System);
        return resolved.Outcome == EnvOutcome.Resolved
            ? string.Join(' ', resolved.Variables.Select(variable => $"{variable.Key}={variable.Value}").Order(StringComparer.Ordinal))
            : $"{resolved.Outcome}: {string.Join(' ', resolved.Problems)}";
    }

    /// <summary>Every value the file holds anywhere, its histories and Trash included.</summary>
    private static HashSet<string> Values(string path) =>
        ForeignEdit.Read(path, _password, database => database.RootGroup.GetEntries(true)
            .SelectMany(entry => entry.History.Append(entry)).SelectMany(entry => entry.Strings).Select(field => field.Value.ReadString()).ToHashSet(StringComparer.Ordinal));

    private static EntryName? ItemOf(string path, string name)
    {
        using var vault = Open(path, 50);
        return vault.ReadEntries().Where(entry => entry.GroupPath == "env/shop" && entry.Title == name).Select(entry => new EntryName(entry.GroupPath, entry.Title) { Uuid = entry.Uuid }).FirstOrDefault();
    }

    /// <summary>Every value an item outside the Trash holds now.</summary>
    private static HashSet<string> Live(string path) =>
        ForeignEdit.Read(path, _password, database => database.RootGroup.GetEntries(true).Where(entry => !entry.ParentGroup.Uuid.Equals(database.RecycleBinUuid))
            .SelectMany(entry => entry.Strings).Select(field => field.Value.ReadString()).ToHashSet(StringComparer.Ordinal));

    private static void AddTrash(string path) =>
        ForeignEdit.InFile(path, _password, database =>
        {
            var bin = new PwGroup(true, true, "Recycle Bin", PwIcon.TrashBin);
            database.RootGroup.AddGroup(bin, true);
            database.RecycleBinUuid = bin.Uuid;
        });

    /// <summary>An older keypaste puts the .env item in the Trash.</summary>
    private static void InTrash(string path, int day) =>
        ForeignEdit.InFile(path, _password, database =>
        {
            var bin = new PwGroup(true, true, "Recycle Bin", PwIcon.TrashBin);
            database.RootGroup.AddGroup(bin, true);
            database.RecycleBinUuid = bin.Uuid;
            var home = database.RootGroup.GetEntries(true).Single(IsHome);
            home.ParentGroup.Entries.Remove(home);
            bin.AddEntry(home, true);
            home.LocationChanged = Day(day).UtcDateTime;
        });

    /// <summary>What a .env item no upgrade split has for a variable, or an empty text.</summary>
    private static string HomeValue(string path, string name) =>
        ForeignEdit.Read(path, _password, database => database.RootGroup.GetEntries(true).Where(IsHome).Select(home => home.Strings.ReadSafe(name)).FirstOrDefault() ?? string.Empty);

    private static bool IsHome(PwEntry entry) => entry.Strings.ReadSafe(PwDefs.TitleField) == ".env" && entry.ParentGroup.Name == "shop";

    private static void OldEdit(string path, int day, string name, string? value) =>
        ForeignEdit.InFile(path, _password, database => Change(database.RootGroup.GetEntries(true).Single(IsHome), day, name, value));

    /// <summary>Keypaste 1.0.2 sets a variable: on the live item that has it, else on the project's .env item, made when there is none.</summary>
    /// <returns>Whether it made one.</returns>
    private static bool OldKeypasteSets(string path, int day, string name, string value)
    {
        var made = false;
        ForeignEdit.InFile(path, _password, database =>
        {
            var shop = database.RootGroup.Groups.Single(group => group.Name == "env").Groups.Single(group => group.Name == "shop");
            var holder = shop.Entries.FirstOrDefault(entry => entry.Strings.Exists(name) && entry.HasTag("env:shop")) ?? shop.Entries.FirstOrDefault(IsHome);

            if (holder is null)
            {
                AddHome(shop, day, (name, value));
                made = true;
            }
            else
            {
                Change(holder, day, name, value);
            }
        });
        return made;
    }

    private static void Change(PwEntry entry, int day, string name, string? value)
    {
        entry.CreateBackup(null);

        if (value is null)
        {
            entry.Strings.Remove(name);
        }
        else
        {
            entry.Strings.Set(name, new ProtectedString(true, value));
        }

        entry.LastModificationTime = Day(day).UtcDateTime;
    }

    private static PwEntry AddHome(PwGroup shop, int day, params (string Name, string Value)[] variables)
    {
        var at = Day(day).UtcDateTime;
        var home = new PwEntry(true, true) { CreationTime = at, LastModificationTime = at, LastAccessTime = at, LocationChanged = at, ExpiryTime = at };
        home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env"));
        home.AddTag("env:shop");

        foreach (var (name, value) in variables)
        {
            home.Strings.Set(name, new ProtectedString(true, value));
        }

        shop.AddEntry(home, true);
        return home;
    }

    /// <summary>The vault keypaste 1.0.2 made on day 1 with FOO and BAR on <c>env/shop/.env</c>, as two copies.</summary>
    private void Seed(bool note, int historyLimit = 10, bool trash = true)
    {
        using (var vault = ClaimedVault.Create(A, _password, new ManualClock(Day(1))))
        {
            vault.Save();
        }

        ForeignEdit.InFile(A, _password, database =>
        {
            database.HistoryMaxItems = historyLimit;
            database.RecycleBinEnabled = trash;
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var env = new PwGroup(true, true, "env", PwIcon.Folder);
            var shop = new PwGroup(true, true, "shop", PwIcon.Folder);
            database.RootGroup.AddGroup(env, true);
            env.AddGroup(shop, true);
            var home = AddHome(shop, 1, ("FOO", "foo-1"), ("BAR", "bar-1"));

            if (note)
            {
                home.Strings.Set(PwDefs.NotesField, new ProtectedString(false, "ask Sam before a change"));
            }
        });
        File.Copy(A, B);
    }
}
