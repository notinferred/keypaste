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

        Assert.Equal("BAR=bar-1 FOO=foo-3", Run(target));
        Assert.Equal("BAR=bar-5", Listed(target));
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

        Assert.Equal("BAR=bar-1 FOO=foo-3", Run(A));

        // Without a history, nothing tells whether FOO had another value before the older copy's, so it is listed too.
        Assert.Equal(historyLimit == 0 ? "BAR=bar-5 FOO=foo-1" : "BAR=bar-5", Listed(A));
    }

    /// <summary>
    /// The upgrade dates what it changes just after the version before, in every copy alike, which is no evidence that a copy had seen an
    /// edit made in the second of the last change both share: the edit stays though the other copy deleted its item.
    /// </summary>
    [Theory]
    [InlineData(true, true, true, 10)]
    [InlineData(true, true, true, 0)]
    [InlineData(true, true, false, 10)]
    [InlineData(true, true, false, 0)]
    [InlineData(true, false, true, 10)]
    [InlineData(true, false, true, 0)]
    [InlineData(true, false, false, 10)]
    [InlineData(true, false, false, 0)]
    [InlineData(false, true, true, 10)]
    [InlineData(false, true, true, 0)]
    [InlineData(false, true, false, 10)]
    [InlineData(false, true, false, 0)]
    [InlineData(false, false, true, 10)]
    [InlineData(false, false, true, 0)]
    [InlineData(false, false, false, 10)]
    [InlineData(false, false, false, 0)]
    public void An_edit_in_the_second_of_the_last_shared_change_outlives_a_deletion_that_never_saw_it(bool deletedInVault, bool copyUpgraded, bool note, int historyLimit)
    {
        Seed(note, historyLimit);
        ForeignEdit.InFile(A, _password, database =>
        {
            var before = Day(-5).UtcDateTime;
            var logins = new PwGroup(true, true, "logins", PwIcon.Folder);
            var stripe = new PwEntry(true, true) { CreationTime = before, LastModificationTime = before, LocationChanged = before };
            stripe.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "stripe"));
            stripe.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "stripe-0"));
            database.RootGroup.AddGroup(logins, true);
            logins.AddEntry(stripe, true);
        });
        File.Copy(A, B, overwrite: true);
        ForeignEdit.InFile(deletedInVault ? B : A, _password, database => Change(Stripe(database), 1, PwDefs.PasswordField, "edited", historyLimit));
        Upgrade(A, 2);

        if (copyUpgraded)
        {
            Upgrade(B, 2);
        }

        ForeignEdit.InFile(deletedInVault ? A : B, _password, database =>
        {
            var stripe = Stripe(database);
            stripe.ParentGroup.Entries.Remove(stripe);
            database.DeletedObjects.Add(new PwDeletedObject(stripe.Uuid, Day(3).UtcDateTime));
        });

        VaultMergeReport? report;

        using (var vault = Open(A, 6))
        {
            report = vault.MergeConflictedCopy(B, save: true).Report;
        }

        Assert.NotNull(report);
        Assert.Empty(report.Removed);
        Assert.Equal(new MergeKeptItem(new EntryName("logins", "stripe"), DeletedInFile: deletedInVault, Recycled: true), Assert.Single(report.Kept));
        Assert.Equal("edited", ForeignEdit.Read(A, _password, database => Stripe(database).Strings.ReadSafe(PwDefs.PasswordField)));

        static PwEntry Stripe(PwDatabase database) => database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "stripe");
    }

    /// <summary>FOO was removed from .env by keypaste 1.0.2, then the vault was upgraded; an untouched old copy still has it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_variable_removed_before_the_upgrade_is_not_back_unsaid_when_an_untouched_old_copy_is_merged(bool copyUpgraded)
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", null);
        Upgrade(A, 4);

        if (copyUpgraded)
        {
            Upgrade(B, 5);
        }

        MergeCopy(A, B, 6);

        Assert.Equal(copyUpgraded ? "BAR=bar-1 FOO=foo-1" : "BAR=bar-1", Run(A));
        Assert.Equal(copyUpgraded ? "FOO=(removed)" : string.Empty, Listed(A));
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

    /// <summary>Two copies upgraded apart; one renames a stage, the other then changes the project's own record.</summary>
    [Fact]
    public void A_stage_renamed_after_two_upgrades_keeps_its_name_when_the_other_copys_record_changed_later()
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
        InKeypaste(B, 5, vault =>
        {
            vault.AddTag(new EntryName("env/shop", "FOO"), "env:shop:test");
            ProjectRecords.Ensure(vault, "shop");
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

        Assert.Equal("BAR=bar-1", Run(A));
        Assert.Equal("BAR=bar-5", Listed(A));
    }

    /// <summary>The person took FOO out of the old copy and later set it there again, to the value it had: that is the last thing anyone set.</summary>
    /// <summary>Two copies upgraded apart took different values, both stayed on items, and the copy that never saw the second one removed the variable.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_removal_in_a_copy_that_never_saw_the_other_value_is_listed_when_that_one_is_left(bool inKeePassXc)
    {
        Seed(note: false);
        OldEdit(A, 2, "FOO", "foo-2");
        Upgrade(A, 3);
        Upgrade(B, 3);
        MergeCopy(B, A, 4);
        Assert.Equal(2, InUse(B, "FOO").Count);
        InKeypaste(A, 5, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", "FOO"))));

        if (inKeePassXc)
        {
            KeePassXcModel.Merge(B, A, _password);
            Upgrade(B, 6);
        }
        else
        {
            MergeCopy(B, A, 6);
        }

        Assert.Single(InUse(B, "FOO"));
        Assert.Contains("FOO=(removed)", Listed(B), StringComparison.Ordinal);
    }

    [Fact]
    public void Deleting_one_of_two_items_in_keypaste_picks_the_other_and_lists_nothing()
    {
        Seed(note: false);
        OldEdit(A, 2, "FOO", "foo-2");
        Upgrade(A, 3);
        Upgrade(B, 3);
        MergeCopy(B, A, 4);

        InKeypaste(B, 5, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", "FOO"))));
        Upgrade(B, 6);

        Assert.Single(InUse(B, "FOO"));
        Assert.Empty(Listed(B));
    }

    /// <summary>Two copies hold FOO on two items, and each person deletes the item the other keeps.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_copies_that_each_keep_the_item_the_other_deleted_list_both_values(bool inKeePassXc)
    {
        OnTwoItemsInBoth();
        Deletes(A, 6, "FOO");
        Deletes(B, 7, "FOO (2)");

        MergeAndUpgrade(A, B, 8, inKeePassXc);

        Assert.Empty(InUse(A, "FOO"));
        Assert.Equal(["FOO=foo-1", "FOO=foo-2"], Listed(A).Split(' ').Order(StringComparer.Ordinal));

        InKeypaste(A, 9, vault => Assert.All(vault.EnvDifferences(), difference => Assert.True(vault.LeaveEnvDifference(difference))));
        Assert.Empty(Listed(A));
        Upgrade(A, 10);
        Assert.Empty(Listed(A));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_copies_that_each_deleted_the_others_item_use_the_value_taken_after(bool inKeePassXc)
    {
        OnTwoItemsInBoth();
        Deletes(A, 6, "FOO");
        Deletes(B, 7, "FOO (2)");
        MergeAndUpgrade(A, B, 8, inKeePassXc);

        InKeypaste(A, 9, vault => Assert.True(vault.TakeEnvDifference(vault.EnvDifferences().Single(difference => vault.ReadEnvDifferenceValue(difference) == "foo-2"))));

        Assert.Equal(["foo-2"], InUse(A, "FOO"));
        Assert.Contains("foo-1", Values(A));
    }

    /// <summary>FOO is on three items and each copy's person deletes a different one: the third, which both kept, is in use and nothing is asked.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Two_copies_that_each_deleted_another_of_three_items_use_the_one_both_kept(bool intoFirst, bool inKeePassXc)
    {
        OnTwoItemsInBoth();
        ForeignEdit.InFile(A, _password, database =>
        {
            PwEntry third = new(true, true);
            third.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "FOO (3)"));
            third.Strings.Set("FOO", new ProtectedString(true, "foo-3"));
            third.AddTag("env:shop");
            Shop(database).AddEntry(third, true);
        });
        Upgrade(A, 5);
        File.Copy(A, B, overwrite: true);
        Assert.Equal(["foo-1", "foo-2", "foo-3"], InUse(B, "FOO").Order(StringComparer.Ordinal));

        Deletes(A, 6, "FOO");
        Deletes(B, 7, "FOO (2)");
        var into = intoFirst ? A : B;
        MergeAndUpgrade(into, intoFirst ? B : A, 8, inKeePassXc);

        Assert.Equal(["foo-3"], InUse(into, "FOO"));
        Assert.Empty(Listed(into));
        Assert.Superset(new HashSet<string>(["foo-1", "foo-2"], StringComparer.Ordinal), Values(into));
    }

    /// <summary>One person deleted both items, one after the other, which leaves the variable on none on purpose.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Deleting_both_items_of_a_variable_in_one_copy_lists_nothing(bool inKeePassXc)
    {
        OnTwoItemsInBoth();
        Deletes(B, 6, "FOO");
        Deletes(B, 7, "FOO (2)");
        Upgrade(B, 8);
        Assert.Empty(Listed(B));

        MergeAndUpgrade(A, B, 9, inKeePassXc);

        Assert.Empty(InUse(A, "FOO"));
        Assert.Empty(Listed(A));
    }

    /// <summary>The kept item got another value after the other copy deleted it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_value_set_on_the_kept_item_after_the_other_copy_deleted_it_is_used_or_listed(bool inKeePassXc)
    {
        OnTwoItemsInBoth();
        Deletes(B, 6, "FOO (2)");
        InKeypaste(A, 7, vault => Assert.True(vault.SetFields(new EntryName("env/shop", "FOO (2)"), [new FieldWrite("FOO", "foo-7")])));
        Deletes(A, 8, "FOO");

        MergeAndUpgrade(A, B, 9, inKeePassXc);

        Assert.True(InUse(A, "FOO") is ["foo-7"] || Listed(A).Contains("FOO=foo-7", StringComparison.Ordinal), $"{Run(A)}, listed {Listed(A)}, {Dump(A)}");
    }

    /// <summary>
    /// Random runs on two copies with FOO on two items: persons delete one, or both, and set values, and the copies merge either way by either app.
    /// What the last of them set or kept is in use or listed, FOO is on none unsaid only where the last thing anyone did was to delete its last item, and no value is lost.
    /// </summary>
    [Theory]
    [MemberData(nameof(PickRuns))]
    public void Any_order_of_picks_and_values_on_two_copies_leaves_no_variable_gone_unsaid(int seed)
    {
#pragma warning disable CA5394
        Random random = new(seed);
        OnTwoItemsInBoth();
        HashSet<string> set = ["foo-1", "foo-2"];
        List<string> steps = [];
        Dictionary<string, HashSet<string>> had = OwnItems(A).ToDictionary(item => item.Key, item => new HashSet<string>([item.Value], StringComparer.Ordinal), StringComparer.Ordinal);

        // For the last thing done, the values one of which must be shown: what was set, or, for each item kept, what it ever had, as the other copy may have set it.
        List<HashSet<string>> wanted = [];
        var length = random.Next(2, 10);

        for (var step = 0; step < length; step++)
        {
            var day = step + 6;
            var path = random.Next(2) == 0 ? A : B;
            var held = OwnItems(path);

            switch (random.Next(8))
            {
                case 0 or 1 or 2 when held.Count > 0:
                    var deleted = held.Keys.Order(StringComparer.Ordinal).ElementAt(random.Next(held.Count));
                    steps.Add($"{day} {Path.GetFileName(path)} deletes {deleted}={held[deleted]}");
                    Deletes(path, day, deleted);
                    held.Remove(deleted);
                    wanted = [.. held.Keys.Select(kept => had[kept])];
                    break;
                case 3 or 4 when held.Count > 0:
                    var title = held.Keys.Order(StringComparer.Ordinal).ElementAt(random.Next(held.Count));
                    var value = string.Create(CultureInfo.InvariantCulture, $"foo-{day}");
                    steps.Add($"{day} {Path.GetFileName(path)} sets {title}={value}");
                    InKeypaste(path, day, vault => Assert.True(vault.SetFields(new EntryName("env/shop", title), [new FieldWrite("FOO", value)])));
                    set.Add(value);
                    had[title].Add(value);
                    wanted = [[value]];
                    break;
                default:
                    Merge(path, path == A ? B : A, day, random.Next(2) == 0);
                    break;
            }
        }

        Merge(A, B, 40, random.Next(2) == 0);
        Check(A);
        Merge(B, A, 42, random.Next(2) == 0);
        Check(B);

        void Merge(string into, string from, int day, bool inKeePassXc)
        {
            steps.Add($"{day} {(inKeePassXc ? "KeePassXC" : "keypaste")} merges {Path.GetFileName(from)} into {Path.GetFileName(into)}");
            MergeAndUpgrade(into, from, day, inKeePassXc);
        }
#pragma warning restore CA5394

        void Check(string path)
        {
            var (inUse, listed, after) = (InUse(path, "FOO"), Listed(path).Split(' '), $"after {string.Join("; ", steps)} {Dump(path)}");
            Assert.True(wanted.TrueForAll(values => values.Any(value => inUse.Contains(value) || listed.Contains($"FOO={value}"))), $"{string.Join(" and ", wanted.Select(values => string.Join('/', values)))} is neither in use nor listed: {string.Join(' ', inUse)}, listed {string.Join(' ', listed)}, {after}");
            Assert.True(set.IsSubsetOf(Values(path)), $"lost {string.Join(' ', set.Except(Values(path)))}, {after}");
        }
    }

    public static TheoryData<int> PickRuns() => [.. Enumerable.Range(1, 300)];

    /// <summary>With the Trash off nothing is thrown away: the item stays without the variable, whose value its history keeps.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_removal_taken_with_the_Trash_off_keeps_the_item_and_its_history(bool all)
    {
        Seed(note: false, trash: false);
        Upgrade(A, 2);
        InKeypaste(A, 3, vault => Assert.True(vault.SetFields(new EntryName("env/shop", "FOO"), [new FieldWrite("FOO", "foo-3")])));
        OldEdit(B, 4, "FOO", null);
        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 5);
        Assert.Equal("FOO=(removed)", Listed(A));

        InKeypaste(A, 6, vault => Assert.True(all ? vault.TakeAllEnvDifferences() == 1 : vault.TakeEnvDifference(vault.EnvDifferences().Single())));

        Assert.Equal("BAR=bar-1", Run(A));
        Assert.Empty(Listed(A));
        Assert.Superset(new HashSet<string> { "foo-1", "foo-3" }, OwnHistory(A));

        Upgrade(A, 7);
        Assert.Equal("BAR=bar-1", Run(A));
        Assert.Empty(Listed(A));

        static HashSet<string> OwnHistory(string path) => ForeignEdit.Read(path, _password, database =>
            Shop(database).Entries.Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "FOO").History.Select(version => version.Strings.ReadSafe("FOO")).ToHashSet(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_value_set_after_another_copy_took_a_removal_with_the_Trash_off_is_used_or_listed(bool inKeePassXc)
    {
        Seed(note: false, trash: false);
        var old = Path.Combine(_directory, "old.kdbx");
        File.Copy(A, old);
        Upgrade(A, 2);
        File.Copy(A, B, overwrite: true);
        OldEdit(old, 3, "FOO", null);
        KeePassXcModel.Merge(B, old, _password);
        Upgrade(B, 4);
        InKeypaste(B, 4, vault => Assert.Equal(1, vault.TakeAllEnvDifferences()));
        InKeypaste(A, 6, vault => Assert.True(vault.SetFields(new EntryName("env/shop", "FOO"), [new FieldWrite("FOO", "foo-6")])));

        MergeAndUpgrade(A, B, 7, inKeePassXc);

        Assert.True(InUse(A, "FOO") is ["foo-6"] || Listed(A).Contains("FOO=foo-6", StringComparison.Ordinal), $"{Run(A)}, listed {Listed(A)}, {Dump(A)}");
    }

    /// <summary>Someone made a new .env item and put the old one in the Trash, all before the upgrade.</summary>
    [Fact]
    public void An_env_item_replaced_by_another_before_the_upgrade_lists_nothing()
    {
        Seed(note: false);
        ForeignEdit.InFile(A, _password, database => AddHome(Shop(database), 2, ("FOO", "foo-2"), ("BAR", "bar-1")));
        Move(A, 3, toTrash: true);
        var left = InUse(A, "FOO");

        Upgrade(A, 4);

        Assert.Equal(left, InUse(A, "FOO"));
        Assert.Empty(Listed(A));
    }

    /// <summary>The .env item came back with the value its variable had, so nothing was asked there, and the other copy's item then replaced that value.</summary>
    [Fact]
    public void A_value_brought_back_where_it_was_in_use_is_shown_once_another_copys_replaces_it()
    {
        Seed(note: false);
        OldEdit(B, 3, "BAR", "bar-3");
        Upgrade(B, 5);
        OldEdit(A, 8, "BAR", "bar-8");
        Upgrade(A, 9);
        Move(B, 10, toTrash: false);
        Upgrade(B, 11);
        Assert.Empty(Listed(B));

        MergeCopy(A, B, 12);

        Assert.Contains("bar-8", InUse(A, "BAR"));
        Assert.True(InUse(A, "BAR").Contains("bar-3") || Listed(A).Contains("BAR=bar-3", StringComparison.Ordinal), Dump(A));
    }

    /// <summary>One copy took the .env item back out of the Trash after the other had set a value.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_env_item_brought_back_after_another_copy_set_a_value_is_listed_with_what_it_holds(bool inKeePassXc)
    {
        Seed(note: false);
        Upgrade(A, 2);
        Upgrade(B, 3);
        Set(B, 4, "BAR", "bar-4");
        Move(A, 6, toTrash: false);

        if (inKeePassXc)
        {
            KeePassXcModel.Merge(B, A, _password);
            Upgrade(B, 8);
        }
        else
        {
            MergeCopy(B, A, 8);
        }

        Assert.Equal(["bar-4"], InUse(B, "BAR"));
        Assert.Contains("BAR=bar-1", Listed(B), StringComparison.Ordinal);
    }

    /// <summary>The merge keeps the item changed last whole, whose value was set before the other copy put its own back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_value_put_back_before_one_copy_was_upgraded_is_shown_when_the_other_changed_its_item_later(bool inKeePassXc)
    {
        Seed(note: false);
        Upgrade(A, 2);
        OldEdit(B, 3, "FOO", "foo-3");
        Set(A, 4, "FOO", "foo-4");
        OldEdit(B, 5, "FOO", "foo-1");
        InKeypaste(A, 6, vault => Assert.True(vault.AddTag(ItemOf(A, "FOO")!, "note")));
        Upgrade(B, 7);

        if (inKeePassXc)
        {
            KeePassXcModel.Merge(A, B, _password);
            Upgrade(A, 8);
        }
        else
        {
            MergeCopy(A, B, 8);
        }

        Assert.Contains("foo-4", InUse(A, "FOO"));
        Assert.True(InUse(A, "FOO").Count > 1 || Listed(A).Contains("FOO=foo-1", StringComparison.Ordinal), Dump(A));
    }

    [Fact]
    public void A_value_removed_and_set_again_in_an_old_copy_is_listed()
    {
        Seed(note: true);
        Upgrade(A, 2);
        Set(A, 4, "FOO", "foo-4");
        OldEdit(B, 3, "FOO", null);
        OldEdit(B, 5, "FOO", "foo-1");

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 6);

        Assert.Equal("BAR=bar-1 FOO=foo-4", Run(A));
        Assert.Equal("FOO=(removed) FOO=foo-1", Listed(A));
        Assert.Contains("foo-4", Values(A));
    }

    /// <summary>The older copy still has the first FOO beside a later BAR: both are listed with their dates, and an answer holds after the next edit there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_answer_holds_after_an_old_copy_changes_another_variable_again(bool take)
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", "foo-3");
        Upgrade(A, 4);
        OldEdit(B, 5, "BAR", "bar-5");
        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 6);
        Assert.Equal("BAR=bar-1 FOO=foo-3", Run(A));

        InKeypaste(A, 7, vault =>
        {
            var differences = vault.EnvDifferences();
            Assert.Equal(["BAR bar-1@1 bar-5@5", "FOO foo-3@3 foo-1@1 or 5"], differences.Select(each =>
                $"{each.Key} {vault.ReadField(each.Item!, each.Field!)}@{On(each.Changed!.Value)} {vault.ReadEnvDifferenceValue(each)}@{On(each.EnvChanged)}{(each.EnvChangedAgain is { } again ? $" or {On(again)}" : string.Empty)}"));
            Assert.All(differences, each => Assert.Equal(("shop", "dev", EnvDifferenceKind.Changed), (each.Project, Assert.Single(each.Environments), each.Kind)));
            Assert.All(differences, each => Assert.True(take ? vault.TakeEnvDifference(each) : vault.LeaveEnvDifference(each)));
            Assert.All(differences, each => Assert.False(vault.TakeEnvDifference(each)));
            Assert.Equal(0, vault.EnvDifferenceCount);
        });
        OldEdit(B, 8, "BAZ", "baz-8");
        MergeCopy(A, B, 9);

        Assert.Equal(take ? "BAR=bar-5 FOO=foo-1" : "BAR=bar-1 FOO=foo-3", Run(A));
        Assert.Equal("BAZ=baz-8", Listed(A));
        Assert.Superset(new HashSet<string> { "foo-1", "foo-3", "bar-1", "bar-5" }, Values(A));

        static int On(DateTimeOffset at) => (at - Day(1)).Days + 1;
    }

    /// <summary>The older copy removed FOO, set it again and then changed BAR; each step that differs is listed.</summary>
    [Fact]
    public void Every_state_an_old_copy_left_is_listed()
    {
        Seed(note: true);
        OldEdit(B, 2, "FOO", null);
        MergeCopy(A, B, 3);
        OldKeypasteSets(B, 5, "FOO", "foo-5");
        OldKeypasteSets(A, 6, "FOO", "foo-6");
        OldKeypasteSets(B, 8, "BAR", "bar-8");

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 9);

        Assert.Equal("BAR=bar-1 FOO=foo-6", Run(A));
        Assert.Equal("BAR=bar-8 FOO=(removed) FOO=foo-5", Listed(A));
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

    /// <summary>keypaste merged the older copy already, so KeePassXC merging it again brings nothing new and nothing more is listed.</summary>
    [Fact]
    public void Merging_the_same_older_copy_again_in_KeePassXC_lists_nothing_more()
    {
        Seed(note: false, -1, trash: false);
        OldKeypasteSets(A, 2, "BAR", "bar-2");
        MergeCopy(A, B, 3);
        OldKeypasteSets(B, 4, "FOO", "foo-4");
        MergeCopy(A, B, 5);

        Assert.Equal("BAR=bar-1 FOO=foo-4", Listed(A));
        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 7);

        Assert.Equal("BAR=bar-2 FOO=foo-1", Run(A));
        Assert.Equal("BAR=bar-1 FOO=foo-4", Listed(A));
    }

    /// <summary>One copy removed FOO after the other had changed it, so it stays without an item and the value is listed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_variable_removed_after_the_other_copy_changed_it_is_listed_and_not_used(bool note)
    {
        Seed(note);
        OldEdit(A, 5, "FOO", null);
        Upgrade(A, 6);
        OldEdit(B, 3, "FOO", "foo-3");

        MergeCopy(A, B, 7);
        Upgrade(A, 8);

        Assert.Equal("BAR=bar-1", Run(A));
        Assert.Equal("FOO=foo-3", Listed(A));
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

        Assert.Equal("BAR=bar-1 FOO=foo-7", Run(A));
        Assert.Equal("BAR=bar-8 FOO=foo-1 FOO=foo-2", Listed(A));
    }

    /// <summary>An older keypaste removed BAR and both copies have that; it then set FOO in one and BAR again in the other.</summary>
    [Fact]
    public void A_variable_set_again_in_one_copy_is_listed_when_the_other_changed_beside_its_removal()
    {
        Seed(note: true);
        OldEdit(A, 2, "BAR", null);
        KeePassXcModel.Merge(B, A, _password);
        OldEdit(A, 5, "FOO", "foo-5");
        OldEdit(B, 6, "BAR", "bar-6");

        MergeCopy(A, B, 7);
        Upgrade(A, 8);

        Assert.Equal("FOO=foo-5", Run(A));
        Assert.Equal("BAR=bar-6 FOO=foo-1", Listed(A));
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

        Assert.Equal("BAR=bar-1 FOO=foo-3", Run(A));
        Assert.Equal("BAR=bar-5 FOO=foo-1", Listed(A));
    }

    /// <summary>The person put the .env item in the Trash, or removed its last variable, before the upgrade; an old copy still has it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void A_home_item_deleted_before_the_upgrade_gives_nothing_back_unsaid_when_an_old_copy_is_merged(bool inTrash, bool copyUpgraded)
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

        Assert.Equal(copyUpgraded, Live(A).Contains("foo-1"));
        Assert.Equal(copyUpgraded, Live(A).Contains("bar-1"));
        Assert.Equal(copyUpgraded ? "BAR=(removed) FOO=(removed)" : string.Empty, Listed(A));
        Assert.Contains("foo-1", Values(A));
        Assert.Contains("bar-1", Values(A));
    }

    /// <summary>A .env item put in the Trash before the upgrade and back after it has its variables listed, and once taken a merge with a copy that deleted them keeps them.</summary>
    [Fact]
    public void A_home_item_put_back_from_the_Trash_has_its_variables_listed()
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
        Assert.Equal("BAR=bar-1 FOO=foo-1", Listed(A));
        Assert.DoesNotContain("foo-1", Run(A), StringComparison.Ordinal);

        TakeAll(A, 6);
        Assert.Equal("BAR=bar-1 FOO=foo-1", Run(A));

        MergeCopy(A, B, 7);
        Assert.Equal("BAR=bar-1 FOO=foo-1", Run(A));
    }

    /// <summary>KeePassXC's merge applies no deletion, so an upgraded old copy's item for a variable removed before the upgrade arrives live.</summary>
    [Fact]
    public void A_variable_removed_before_the_upgrade_is_listed_when_KeePassXC_brings_it_back()
    {
        Seed(note: false);
        OldEdit(A, 3, "FOO", null);
        Upgrade(A, 4);
        Upgrade(B, 5);

        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 6);

        Assert.Equal("BAR=bar-1 FOO=foo-1", Run(A));
        Assert.Equal("FOO=(removed)", Listed(A));
        TakeAll(A, 7);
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
        Assert.Empty(Listed(A));
    }

    /// <summary>An old copy removed a variable after the vault was upgraded, and KeePassXC merges it: the item the upgrade made stays.</summary>
    [Theory]
    [InlineData(false, "BAR=bar-1 FOO=foo-1")]
    [InlineData(true, "BAR=bar-1 FOO=foo-2")]
    public void A_variable_an_old_copy_removed_after_the_upgrade_stays_and_is_listed(bool changed, string expected)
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
        Assert.Equal("FOO=(removed)", Listed(A));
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

    /// <summary>An older keypaste's edit reaches a variable the person deleted here: it is listed, and the item stays in the Trash as it was until it is taken.</summary>
    [Fact]
    public void A_value_an_old_copy_sets_for_a_deleted_variable_is_listed_and_restores_it_only_when_taken()
    {
        Seed(note: false);
        Upgrade(A, 2);
        InKeypaste(A, 3, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", "FOO"), out _)));
        OldEdit(B, 5, "FOO", "foo-5");
        KeePassXcModel.Merge(A, B, _password);
        Upgrade(A, 6);

        Assert.Equal("BAR=bar-1", Run(A));
        Assert.Equal("FOO=foo-5", Listed(A));
        TakeAll(A, 7);
        Assert.Equal("BAR=bar-1 FOO=foo-5", Run(A));
    }

    /// <summary>Each of two copies answered another variable. Whichever app merges, either way, both answers hold and no record is lost.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Answers_in_two_copies_both_hold_once_the_copies_are_merged(bool intoFirst, bool inKeePassXc)
    {
        Seed(note: false);
        var old = Path.Combine(_directory, "old.kdbx");
        File.Copy(A, old);
        OldEdit(old, 5, "FOO", "foo-5");
        OldEdit(old, 6, "BAR", "bar-6");
        Upgrade(A, 2);
        File.Copy(A, B, overwrite: true);

        foreach (var (path, key, takes) in new[] { (A, "FOO", false), (B, "BAR", true) })
        {
            MergeCopy(path, old, 7);
            Assert.Equal("BAR=bar-6 FOO=foo-5", Listed(path));
            InKeypaste(path, 8, vault =>
            {
                var difference = vault.EnvDifferences().Single(each => each.Key == key);
                Assert.True(takes ? vault.TakeEnvDifference(difference) : vault.LeaveEnvDifference(difference));
            });
        }

        List<string> read = [.. Readings(A), .. Readings(B)];
        var (target, source) = intoFirst ? (A, B) : (B, A);

        if (inKeePassXc)
        {
            KeePassXcModel.Merge(target, source, _password);
        }
        else
        {
            MergeCopy(target, source, 9);
        }

        Upgrade(target, 10);

        Assert.Empty(Listed(target));
        Assert.Equal("BAR=bar-6 FOO=foo-1", Run(target));
        Assert.Superset(read.ToHashSet(StringComparer.Ordinal), Readings(target).ToHashSet(StringComparer.Ordinal));

        static List<string> Readings(string path) => ForeignEdit.Read(path, _password, database =>
            database.RootGroup.GetEntries(true).Where(entry => entry.Strings.Exists("keypaste.env-read")).Select(entry => entry.Uuid.ToHexString()).ToList());
    }

    /// <summary>What says which values were seen, and a value that waits, are protected as a value is, and no record names a value or a fingerprint outside those fields.</summary>
    [Fact]
    public void The_records_of_an_old_home_item_are_protected_and_never_listed_as_items()
    {
        Seed(note: false);
        Upgrade(A, 2);
        OldEdit(B, 5, "FOO", "foo-5");
        MergeCopy(A, B, 6);

        var records = ForeignEdit.Read(A, _password, database => database.RootGroup.GetEntries(true).Where(entry => entry.Strings.Exists("keypaste.env-item")).Select(entry => (
            Shown: entry.Strings.Where(field => !field.Value.IsProtected).Select(field => field.Key).Order(StringComparer.Ordinal).ToList(),
            Text: string.Join(' ', entry.Strings.Where(field => !field.Value.IsProtected).Select(field => field.Value.ReadString())),
            Waits: entry.Strings.ReadSafe("keypaste.env-value"))).ToList());

        Assert.Contains(records, record => record.Waits == "foo-5");
        Assert.All(records, record =>
        {
            Assert.Equal(["Notes", "Title", "URL", "UserName", "keypaste.env-item"], record.Shown);
            Assert.DoesNotContain("foo-", record.Text, StringComparison.Ordinal);
        });

        using var vault = Open(A, 7);
        Assert.DoesNotContain(vault.ReadEntries(), entry => entry.GroupPath.StartsWith(".keypaste", StringComparison.Ordinal));
        Assert.DoesNotContain("foo-", Assert.Single(vault.EnvDifferences()).ToString(), StringComparison.Ordinal);
    }

    /// <summary>Random runs over two upgraded copies that share a Trash, edited in keypaste and KeePassXC and merged by either: the value set last is the one a command gets.</summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void Any_order_of_edits_and_merges_by_either_app_after_the_upgrade_leaves_the_value_set_last(int seed)
    {
#pragma warning disable CA5394
        Random random = new(seed);
        Seed(note: false, historyLimit: -1);
        AddTrash(A);
        File.Copy(A, B, overwrite: true);
        Upgrade(A, 2);
        Upgrade(B, 3);
        Dictionary<string, string> last = new(StringComparer.Ordinal) { ["FOO"] = "foo-1", ["BAR"] = "bar-1" };
        List<string> set = ["foo-1", "bar-1"];
        List<string> steps = [];

        for (var day = 4; day < 34; day++)
        {
            var path = random.Next(2) == 0 ? A : B;
            var other = path == A ? B : A;
            var name = random.Next(2) == 0 ? "FOO" : "BAR";
            var value = string.Create(CultureInfo.InvariantCulture, $"{name}-{day}");
            var kind = random.Next(5);
            steps.Add($"{day} {(kind == 0 ? "keypaste edits" : kind < 3 ? "KeePassXC edits" : kind == 3 ? "keypaste merges into" : "KeePassXC merges into")} {Path.GetFileName(path)} {name}");

            if (kind < 3)
            {
                last[name] = value;
                set.Add(value);
            }

            switch (kind)
            {
                case 0:
                    Set(path, day, name, value);
                    break;
                case 1:
                case 2:
                    ForeignEdit.InFile(path, _password, database => KeePassXcModel.Edit(
                        database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == name),
                        Day(day).UtcDateTime,
                        keepsCustomData: kind == 2,
                        entry => entry.Strings.Set(name, new ProtectedString(true, value))));
                    break;
                case 3:
                    MergeCopy(path, other, day);
                    break;
                default:
                    KeePassXcModel.Merge(path, other, _password);
                    break;
            }

            if (random.Next(2) == 0)
            {
                Upgrade(path, day);
            }
        }
#pragma warning restore CA5394

        MergeCopy(A, B, 40);
        Upgrade(A, 41);
        var values = Values(A);
        Assert.True($"BAR={last["BAR"]} FOO={last["FOO"]}" == Run(A), $"expected {last["BAR"]} {last["FOO"]}, got {Run(A)}, after {string.Join("; ", steps)}");
        Assert.True(set.TrueForAll(values.Contains), $"lost {string.Join(' ', set.Where(value => !values.Contains(value)))}, after {string.Join("; ", steps)}");
    }

    /// <summary>The .env item put in the Trash on one copy and changed on the other: each variable is gone, listed, or its item is named.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void An_env_item_put_in_the_Trash_on_one_copy_and_changed_on_the_other_is_listed_or_named(bool isUpgraded, bool intoChanged)
    {
        Seed(note: false);
        Move(B, 5, toTrash: true);
        OldKeypasteSets(A, 7, "BAR", "bar-7");

        if (isUpgraded)
        {
            Upgrade(A, 8);
        }

        var (into, from) = intoChanged ? (A, B) : (B, A);
        VaultMergeReport report;

        using (var vault = Open(into, 40))
        {
            var merged = vault.MergeConflictedCopy(from, save: true);
            Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
            report = merged.Report!;
        }

        Upgrade(into, 41);
        var named = $"conflicts {report.Conflicts.Count}, kept {report.Kept.Count}, removed {report.Removed.Count}, places {string.Join(",", report.Places.Select(place => place.Item.Title + ":" + place.Outcome))}";
        Assert.True(InUse(into, "FOO").Count == 0 || Listed(into).Contains("FOO=", StringComparison.Ordinal), $"FOO {string.Join(",", InUse(into, "FOO"))}, listed [{Listed(into)}], {named}");
    }

    public static TheoryData<int> Seeds() => [.. Enumerable.Range(1, 100)];

    /// <summary>
    /// Random runs over two copies of a vault an older keypaste wrote. Each edits, removes and puts back variables in either keypaste, edits a
    /// note, attaches a file, deletes and restores the .env item, answers what is listed, upgrades, and merges by keypaste or by KeePassXC, with the
    /// Trash on, on with none made yet, or off, and with a history that keeps everything, ten versions or three. Whatever the order, a
    /// value other than the last one is never in use without the vault saying so, and no value is nowhere that no app's own history limit dropped.
    /// </summary>
    [Theory]
    [MemberData(nameof(Runs))]
    public void Any_order_of_edits_upgrades_and_merges_shows_what_is_not_the_last_value_and_loses_none(int seed, bool note, bool trash, bool hasTrash, int limit)
    {
#pragma warning disable CA5394
        Random random = new(seed);
        Seed(note, limit, trash);

        if (hasTrash)
        {
            AddTrash(A);
            File.Copy(A, B, overwrite: true);
        }

        string[] names = ["FOO", "BAR"];
        Dictionary<string, string?> last = new(StringComparer.Ordinal) { ["FOO"] = "foo-1", ["BAR"] = "bar-1" };
        HashSet<string> set = ["foo-1", "bar-1"];
        HashSet<string> dropped = [];
        HashSet<string> upgraded = [];
        List<string> steps = [];

        // KeePassXC keeps one of two .env items changed apart whole, and before any upgrade that is what each variable is, as it was in 1.0.2.
        Dictionary<string, HashSet<string?>> kept = new(StringComparer.Ordinal) { ["FOO"] = [], ["BAR"] = [] };

        // Which .env item was last put in the Trash or back, by variable, while nothing else changed the variable since.
        Dictionary<string, PwUuid> moved = new(StringComparer.Ordinal);

        var length = random.Next(3, 13);

        for (var step = 0; step < length; step++)
        {
            var day = step + 2;
            var path = random.Next(2) == 0 ? A : B;
            var other = path == A ? B : A;
            var name = names[random.Next(names.Length)];
            Step(random.Next(16), path, other, name, day);
        }

        Merge(A, B, 40, random.Next(2) == 0);
        Check(A);
        Merge(B, A, 42, random.Next(2) == 0);
        Check(B);

        void Step(int kind, string path, string other, string name, int day)
        {
            switch (kind)
            {
                case 0 or 1 or 2:
                    var value = string.Create(CultureInfo.InvariantCulture, $"{name}-{day}");
                    Say($"{day} old {Path.GetFileName(path)} {name}");
                    Edit(path, () => OldKeypasteSets(path, day, name, value));
                    Last(name, value);
                    break;
                case 3:
                    List<string> earlier = [.. set.Where(each => each.StartsWith(name, StringComparison.OrdinalIgnoreCase) && !InUse(path, name).Contains(each)).Order(StringComparer.Ordinal)];

                    if (earlier.Count > 0)
                    {
                        var back = earlier[random.Next(earlier.Count)];
                        Say($"{day} old {Path.GetFileName(path)} back to {back}");
                        Edit(path, () => OldKeypasteSets(path, day, name, back));
                        Last(name, back);
                    }

                    break;
                case 4 or 5:
                    var mine = string.Create(CultureInfo.InvariantCulture, $"{name}-{day}");
                    Upgraded(path, day);

                    if (ItemOf(path, name) is { } item)
                    {
                        Say($"{day} new {Path.GetFileName(path)} {name}");
                        Edit(path, () => InKeypaste(path, day, vault => Assert.True(vault.SetFields(item, [new FieldWrite(name, mine, Protect: true)]))));
                        Last(name, mine);
                    }

                    break;
                case 6:
                    if (InUse(path, name) is { Count: > 0 } holding)
                    {
                        Say($"{day} old {Path.GetFileName(path)} removes {name}");

                        // Taken off one of the variable's items, while the other copy has it on another.
                        var isElsewhere = !HomeValues(path, inTrash: false).ContainsKey(name) && !InUse(path, name).Exists(value => value == last[name]);
                        Edit(path, () => OldKeypasteRemoves(path, day, name));
                        kept[name] = isElsewhere ? [last[name]] : [];
                        moved.Remove(name);

                        // On two items there, it was taken off one of them.
                        if (holding.Count > 1)
                        {
                            kept[name].Add(null);
                        }

                        last[name] = InUse(path, name).FirstOrDefault();
                    }

                    break;
                case 7:
                    Say($"{day} note or file {Path.GetFileName(path)}");
                    var isNote = random.Next(2) == 0;
                    Edit(path, () => OnHome(path, home =>
                    {
                        if (isNote)
                        {
                            home.Strings.Set(PwDefs.NotesField, new ProtectedString(false, $"note {day}"));
                        }
                        else
                        {
                            home.Binaries.Set("setup.txt", new ProtectedBinary(false, [(byte)day]));
                        }
                    }, day));
                    break;
                case 8:
                    var held = HomeValues(path, inTrash: false);

                    // With the Trash off an older keypaste deletes it for good.
                    if (held.Count > 0 && trash)
                    {
                        Say($"{day} old {Path.GetFileName(path)} deletes .env");
                        var trashed = Move(path, day, toTrash: true);

                        foreach (var each in held.Keys)
                        {
                            last[each] = InUse(path, each).FirstOrDefault();

                            // On an item of its own there, the variable is what it was.
                            if (last[each] is null)
                            {
                                moved[each] = trashed;
                                kept[each].Clear();
                            }
                        }
                    }

                    break;
                case 9:
                    var returned = HomeValues(path, inTrash: true);

                    if (returned.Count > 0)
                    {
                        Say($"{day} {Path.GetFileName(path)} restores .env");
                        var restored = Move(path, day, toTrash: false);

                        foreach (var (each, back) in returned)
                        {
                            moved[each] = restored;
                            last[each] = back;
                            kept[each].Clear();
                        }
                    }

                    break;
                case 10 or 11:
                    Merge(path, other, day, inKeePassXc: false);
                    break;
                case 12 or 13:
                    Merge(path, other, day, inKeePassXc: true);
                    break;
                case 14:
                    Upgraded(path, day);
                    Answer(path, day);
                    break;
                default:
                    Say($"{day} upgrade {Path.GetFileName(path)}");
                    Upgraded(path, day);
                    break;
            }
        }

        void Say(string step) => steps.Add(step);

        void Last(string name, string value)
        {
            last[name] = value;
            kept[name].Clear();
            moved.Remove(name);
            set.Add(value);
        }

        // An app drops an item's earliest versions past the vault's limit when it changes the item.
        void Edit(string path, Action edit)
        {
            var before = Values(path);
            edit();
            dropped.UnionWith(limit < 0 ? [] : before.Except(Values(path)));
        }

        void Upgraded(string path, int day)
        {
            var before = Values(path);
            Upgrade(path, day);
            upgraded.Add(path);
            Kept(path, before, []);
        }

        // Nothing is gone, or, with a limit, no value that was in use or was set last.
        void Kept(string path, HashSet<string> before, IEnumerable<string> current)
        {
            var gone = before.Intersect(set).Except(Values(path)).ToHashSet(StringComparer.Ordinal);
            Assert.True(limit < 0 ? gone.Count == 0 : !gone.Overlaps(current.Concat(last.Values.OfType<string>())), $"lost {string.Join(' ', gone)}, after {string.Join("; ", steps)}");
            dropped.UnionWith(gone);
        }

        void Merge(string into, string from, int day, bool inKeePassXc)
        {
            Say($"{day} {(inKeePassXc ? "KeePassXC" : "keypaste")} merges {Path.GetFileName(from)} into {Path.GetFileName(into)}");
            HashSet<string> before = [.. Values(into), .. Values(from)];

            if (!inKeePassXc)
            {
                // A value one copy has in use and the other replaced itself is an earlier one of the merged item, which the limit counts.
                List<string> current = [.. names.SelectMany(name => InUse(into, name).Except(Replaced(from, name)).Concat(InUse(from, name).Except(Replaced(into, name))))];
                MergeCopy(into, from, day);
                upgraded.Add(into);
                Kept(into, before, current);
                MovedApart(into, null);

                if (day >= 40)
                {
                    Upgraded(into, day + 1);
                }

                return;
            }

            var places = moved.Values.Distinct().ToDictionary(home => home, home => PlacedAt(from, home));

            var isOld = !upgraded.Contains(into) && !upgraded.Contains(from);
            KeePassXcModel.Merge(into, from, _password);
            dropped.UnionWith(limit < 0 ? [] : before.Except(Values(into)));

            foreach (var name in isOld ? names : [])
            {
                kept[name].Add(InUse(into, name).FirstOrDefault());
            }

            MovedApart(into, places);

            if (upgraded.Contains(from))
            {
                upgraded.Add(into);
            }

            if (day >= 40)
            {
                Upgraded(into, day + 1);
            }
        }

        // A .env item in the Trash says nothing of a variable another .env item holds. KeePassXC leaves out when an item was moved where both
        // copies have it in one group, and takes one copy's version whole, so a variable another copy brought back can be missing from it.
        void MovedApart(string into, Dictionary<PwUuid, DateTime?>? places)
        {
            foreach (var (name, home) in moved)
            {
                var isElsewhere = last[name] is null && !IsOnItemOf(into, home, name);
                var isLeftOut = places is not null && (PlacedAt(into, home) < places[home] || (last[name] is { } back && LacksAsOld(into, home, name, back)));

                if (isElsewhere || isLeftOut)
                {
                    kept[name].UnionWith(InUse(into, name).DefaultIfEmpty());
                }
            }
        }

        void Answer(string path, int day)
        {
            var before = Values(path);
            using var vault = Open(path, day);
            var differences = vault.EnvDifferences();

            if (differences.Count == 0)
            {
                return;
            }

            var answered = differences[random.Next(differences.Count)];
            var takes = random.Next(2) == 0;
            var other = vault.ReadEnvDifferenceValue(answered);
            var held = answered.Item is { } item ? vault.ReadField(item, answered.Field!) : null;
            Say($"{day} {Path.GetFileName(path)} {(takes ? "takes" : "leaves")} {answered.Key}={other ?? "(removed)"}");
            Assert.True(takes ? vault.TakeEnvDifference(answered) : vault.LeaveEnvDifference(answered));
            vault.Save();
            dropped.UnionWith(limit < 0 ? [] : before.Except(Values(path)));

            moved.Remove(answered.Key);

            if (takes)
            {
                last[answered.Key] = other;
                kept[answered.Key].Clear();
            }
            else if (last[answered.Key] == other)
            {
                last[answered.Key] = held;
            }
            else
            {
                kept[answered.Key].Add(held);
            }
        }
#pragma warning restore CA5394

        void Check(string path)
        {
            var after = $"after {string.Join("; ", steps)} {Dump(path)}";
            var listed = Listed(path);

            foreach (var name in names)
            {
                var inUse = InUse(path, name);
                var isShown = inUse.Count > 1 || listed.Contains(name + "=", StringComparison.Ordinal);
                var isLast = inUse.FirstOrDefault() == last[name] || kept[name].Contains(inUse.FirstOrDefault());
                Assert.True(isShown || isLast || (last[name] is { } gone && dropped.Contains(gone)), $"{name} is {inUse.FirstOrDefault() ?? "gone"} and not {last[name] ?? "removed"}, and nothing says so, {after}");
            }

            var values = Values(path);
            Assert.True(set.Except(dropped).All(values.Contains), $"lost {string.Join(' ', set.Except(dropped).Where(value => !values.Contains(value)))}, {after}");
        }
    }

    public static TheoryData<int, bool, bool, bool, int> Runs()
    {
        TheoryData<int, bool, bool, bool, int> runs = [];

        for (var seed = 1; seed <= 300; seed++)
        {
            runs.Add(seed, seed % 2 == 0, seed % 6 > 1, seed % 6 > 3, (seed / 6 % 3) switch { 0 => -1, 1 => 10, _ => 3 });
        }

        return runs;
    }

    private static string Dump(string path) => ForeignEdit.Read(path, _password, database => string.Join(" // ", database.RootGroup.GetEntries(true)
        .Where(entry => entry.Strings.Any(field => field.Key is "keypaste.env-item" or "FOO" or "BAR") || entry.Strings.ReadSafe("Title").StartsWith(".env", StringComparison.Ordinal))
        .Select(entry => $"[{entry.ParentGroup.Name}:{entry.LocationChanged:dd} {string.Join(" < ", entry.History.Append(entry).Select(version => $"{version.LastModificationTime:dd.ss} {string.Join(",", version.Strings.Where(field => field.Key is not ("Notes" or "keypaste.env-item" or "UserName" or "Password" or "URL")).Select(field => field.Value.ReadString().Replace('\n', '|')))}"))}]")));

    /// <summary>What each item of the project outside the Trash has for a variable: one is in use, and with two a command asks.</summary>
    private static List<string> InUse(string path, string name) =>
        ForeignEdit.Read(path, _password, database => Shop(database).Entries.Where(entry => entry.HasTag("env:shop") && entry.Strings.Exists(name)).Select(entry => entry.Strings.ReadSafe(name)).ToList());

    /// <summary>What a .env item in its folder, or one in the Trash, has for each variable.</summary>
    private static Dictionary<string, string> HomeValues(string path, bool inTrash) =>
        ForeignEdit.Read(path, _password, database => Homes(database).Where(home => inTrash ? home.ParentGroup.Uuid.Equals(database.RecycleBinUuid) : ReferenceEquals(home.ParentGroup, Shop(database))).Take(1)
            .SelectMany(home => home.Strings).Where(field => !PwDefs.IsStandardField(field.Key)).ToDictionary(field => field.Key, field => field.Value.ReadString(), StringComparer.Ordinal));

    /// <summary>Changes a .env item in its folder as any app does, keeping the version before.</summary>
    private static void OnHome(string path, Action<PwEntry> change, int day) =>
        ForeignEdit.InFile(path, _password, database =>
        {
            if (Homes(database).FirstOrDefault(home => ReferenceEquals(home.ParentGroup, Shop(database))) is { } home)
            {
                Revise(home, day, database.HistoryMaxItems);
                change(home);
            }
        });

    /// <summary>Puts a .env item in the Trash, made where there is none, or back in its folder.</summary>
    private static PwUuid Move(string path, int day, bool toTrash)
    {
        var moved = PwUuid.Zero;
        ForeignEdit.InFile(path, _password, database =>
        {
            var home = Homes(database).First(each => toTrash ? ReferenceEquals(each.ParentGroup, Shop(database)) : each.ParentGroup.Uuid.Equals(database.RecycleBinUuid));

            if (toTrash && database.RootGroup.FindGroup(database.RecycleBinUuid, true) is null)
            {
                var bin = new PwGroup(true, true, "Recycle Bin", PwIcon.TrashBin);
                database.RootGroup.AddGroup(bin, true);
                database.RecycleBinUuid = bin.Uuid;
            }

            home.ParentGroup.Entries.Remove(home);
            (toTrash ? database.RootGroup.FindGroup(database.RecycleBinUuid, true) : Shop(database)).AddEntry(home, true);
            home.LocationChanged = Day(day).UtcDateTime;
            moved = home.Uuid;
        });
        return moved;
    }

    private static DateTime? PlacedAt(string path, PwUuid home) =>
        ForeignEdit.Read(path, _password, database => database.RootGroup.FindEntry(home, true)?.LocationChanged);

    /// <summary>Whether a .env item, still one, has another value for a variable, or none.</summary>
    private static bool LacksAsOld(string path, PwUuid home, string name, string value) =>
        ForeignEdit.Read(path, _password, database => Homes(database).Any(each => each.Uuid.Equals(home) && each.Strings.ReadSafe(name) != value));

    /// <summary>Whether a variable is in use on a .env item, or on the item the upgrade made from it.</summary>
    private static bool IsOnItemOf(string path, PwUuid home, string name) =>
        ForeignEdit.Read(path, _password, database => Shop(database).Entries.Any(entry => entry.Strings.Exists(name)
            && (entry.Uuid.Equals(home) || new Guid(entry.Uuid.UuidBytes, bigEndian: true) == SplitVariable.IdOf(new Guid(home.UuidBytes, bigEndian: true), name))));

    /// <summary>The values a variable had on its items in use before the ones it has.</summary>
    private static List<string> Replaced(string path, string name) =>
        ForeignEdit.Read(path, _password, database => Shop(database).Entries.SelectMany(entry => entry.History).Where(version => version.Strings.Exists(name)).Select(version => version.Strings.ReadSafe(name)).ToList());

    private static void OldKeypasteRemoves(string path, int day, string name) =>
        ForeignEdit.InFile(path, _password, database => Change(Shop(database).Entries.First(entry => entry.HasTag("env:shop") && entry.Strings.Exists(name)), day, name, null, database.HistoryMaxItems));

    private static PwGroup Shop(PwDatabase database) => database.RootGroup.Groups.Single(group => group.Name == "env").Groups.Single(group => group.Name == "shop");

    private static IEnumerable<PwEntry> Homes(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Where(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == ".env").OrderBy(entry => entry.Uuid.ToHexString(), StringComparer.Ordinal);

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

    /// <summary>What waits for the person: each variable with what the old .env item has for it.</summary>
    private static string Listed(string path)
    {
        using var vault = Open(path, 50);
        return string.Join(' ', vault.EnvDifferences().Select(difference => $"{difference.Key}={vault.ReadEnvDifferenceValue(difference) ?? "(removed)"}"));
    }

    private static void TakeAll(string path, int day)
    {
        using var vault = Open(path, day);
        vault.TakeAllEnvDifferences();
        vault.Save();
    }

    /// <summary>Every value the file holds anywhere, its histories and Trash included.</summary>
    private static HashSet<string> Values(string path) =>
        ForeignEdit.Read(path, _password, database => database.RootGroup.GetEntries(true)
            .SelectMany(entry => entry.History.Append(entry)).SelectMany(entry => entry.Strings).Select(field => field.Value.ReadString()).ToHashSet(StringComparer.Ordinal));

    /// <summary>Both copies with FOO on two items, <c>foo-1</c> and <c>foo-2</c>, as two upgrades made apart leave it.</summary>
    private void OnTwoItemsInBoth()
    {
        Seed(note: false);
        OldEdit(A, 2, "FOO", "foo-2");
        Upgrade(A, 3);
        Upgrade(B, 3);
        MergeCopy(B, A, 4);
        Assert.Equal(["foo-1", "foo-2"], InUse(B, "FOO").Order(StringComparer.Ordinal));
        File.Copy(B, A, overwrite: true);
    }

    /// <summary>The items outside the Trash that hold FOO, by title, each with its value.</summary>
    private static Dictionary<string, string> OwnItems(string path) => ForeignEdit.Read(path, _password, database =>
        Shop(database).Entries.Where(entry => entry.HasTag("env:shop") && entry.Strings.Exists("FOO")).ToDictionary(entry => entry.Strings.ReadSafe(PwDefs.TitleField), entry => entry.Strings.ReadSafe("FOO"), StringComparer.Ordinal));

    private static void Deletes(string path, int day, string title) =>
        InKeypaste(path, day, vault => Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("env/shop", title))));

    private void MergeAndUpgrade(string into, string from, int day, bool inKeePassXc)
    {
        if (inKeePassXc)
        {
            KeePassXcModel.Merge(into, from, _password);
        }
        else
        {
            MergeCopy(into, from, day);
        }

        Upgrade(into, day);
    }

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

    private static bool IsHome(PwEntry entry) => entry.Strings.ReadSafe(PwDefs.TitleField).StartsWith(".env", StringComparison.Ordinal) && entry.ParentGroup.Name == "shop";

    private static void OldEdit(string path, int day, string name, string? value) =>
        ForeignEdit.InFile(path, _password, database => Change(database.RootGroup.GetEntries(true).Single(IsHome), day, name, value, database.HistoryMaxItems));

    /// <summary>Keypaste 1.0.2 sets a variable: on the live item that has it, else on the project's .env item, made when there is none.</summary>
    private static void OldKeypasteSets(string path, int day, string name, string value) =>
        ForeignEdit.InFile(path, _password, database =>
        {
            var holder = Shop(database).Entries.FirstOrDefault(entry => entry.Strings.Exists(name) && entry.HasTag("env:shop"))
                ?? Homes(database).FirstOrDefault(home => ReferenceEquals(home.ParentGroup, Shop(database)));

            if (holder is null)
            {
                AddHome(Shop(database), day, (name, value));
            }
            else
            {
                Change(holder, day, name, value, database.HistoryMaxItems);
            }
        });

    /// <summary>Keeps the version before an edit, no more of them than the vault's limit, as every app does.</summary>
    private static void Revise(PwEntry entry, int day, int limit)
    {
        entry.CreateBackup(null);

        while (limit >= 0 && entry.History.UCount > limit)
        {
            entry.History.RemoveAt(0);
        }

        entry.LastModificationTime = Day(day).UtcDateTime;
    }

    private static void Change(PwEntry entry, int day, string name, string? value, int limit)
    {
        Revise(entry, day, limit);

        if (value is null)
        {
            entry.Strings.Remove(name);
        }
        else
        {
            entry.Strings.Set(name, new ProtectedString(true, value));
        }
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
