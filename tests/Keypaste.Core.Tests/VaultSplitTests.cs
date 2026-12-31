using System.Diagnostics;
using System.Globalization;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Splitting a <c>.env</c> item of keypaste 1.0.2 into one item per variable, on copies of one vault upgraded apart and merged, or edited by
/// an older keypaste after the split: every copy makes the same items, whose values stay in use, and what differs is listed or, between two upgraded copies, on two items.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultSplitTests : IDisposable
{
    private const string _password = "pw";

    private static readonly EntryName _foo = new("env/shop", "FOO");
    private static readonly EntryName _bar = new("env/shop", "BAR");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-split-").FullName;
    private int _copies;

    /// <summary>The vault on computer A, made on day 1 with <c>FOO=foo-1</c> and <c>BAR=bar-1</c> on <c>env/shop/.env</c>.</summary>
    private string A => Path.Combine(_directory, "a.kdbx");

    /// <summary>The same vault on computer B.</summary>
    private string B => Path.Combine(_directory, "b.kdbx");

    public VaultSplitTests()
    {
        using (var vault = ClaimedVault.Create(A, _password, new ManualClock(Day(1))))
        {
            vault.Save();
        }

        ForeignEdit.InFile(A, _password, database =>
        {
            database.RootGroup.CustomData.Remove(VaultFormat.Key);
            var env = new PwGroup(true, true, "env", PwIcon.Folder);
            var shop = new PwGroup(true, true, "shop", PwIcon.Folder);
            database.RootGroup.AddGroup(env, true);
            env.AddGroup(shop, true);
            AddHome(shop, ".env", "env:shop", ("FOO", "foo-1"), ("BAR", "bar-1"));
        });
        File.Copy(A, B);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>The expected values are Python's <c>uuid.uuid5</c> of the formula docs/kdbx.md gives.</summary>
    [Theory]
    [InlineData("00112233-4455-6677-8899-aabbccddeeff", "API_KEY", "56c71ed1-e6ab-512d-9f06-49fa7c909b5b")]
    [InlineData("00112233-4455-6677-8899-aabbccddeeff", "api_key", "244df298-fe73-51b7-bf27-8534dd8ab96e")]
    [InlineData("ff112233-4455-6677-8899-aabbccddeeff", "API_KEY", "e0d29e8a-1744-528a-b3f9-6fde2ef19a18")]
    public void A_split_items_uuid_follows_from_the_home_items_uuid_and_the_variables_name(string home, string variable, string expected) =>
        Assert.Equal(new Guid(expected), SplitVariable.IdOf(new Guid(home), variable));

    [Fact]
    public void Two_copies_upgraded_apart_hold_the_same_items_though_one_renamed_and_moved_the_home_item()
    {
        ForeignEdit.InFile(B, _password, database =>
        {
            var home = Home(database);
            home.CreateBackup(database);
            home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, ".env (2)"));
            home.Tags = ["env:store"];
            home.ParentGroup.Name = "store";
            home.LastModificationTime = Day(2).UtcDateTime;
        });

        Upgrade(A, 2);
        Upgrade(B, 5);

        Assert.Equal(Ids(A), Ids(B));
        Assert.Equal(2, Ids(A).Count);
    }

    [Fact]
    public void Two_stages_and_two_variables_never_share_an_item()
    {
        ForeignEdit.InFile(A, _password, database =>
            AddHome(Home(database).ParentGroup, ".env.prod", "env:shop:prod", ("FOO", "foo-prod"), ("foo", "lower")));

        Upgrade(A, 2);

        var ids = Ids(A);
        Assert.Equal(4, ids.Count);
        Assert.Equal(["BAR", "FOO", "FOO (2)", "foo"], Live(A).Select(item => item.Title).Order(StringComparer.Ordinal));
        Assert.Equal("env:shop:prod", Live(A).Single(item => item.Value == "foo-prod").Tags);
    }

    /// <summary>A second item of the stage joins the item the first one's variable was given, and a title counts as taken only while an item there has it.</summary>
    [Fact]
    public void What_one_item_leaves_in_the_folder_is_what_the_next_one_finds()
    {
        ForeignEdit.InFile(A, _password, database =>
        {
            var shop = Home(database).ParentGroup;
            AddHome(shop, ".env (2)", "env:shop", ("FOO", "foo-1"), ("BAR", "bar-other"));
            AddHome(shop, "BAR", "env:shop", ("lower", "one"));
        });

        Upgrade(A, 2);

        Assert.Equal(
            ["BAR (2)=bar-other", "BAR=bar-1", "FOO=foo-1", "lower=one"],
            Live(A).Select(item => $"{item.Title}={item.Value}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void With_the_trash_off_two_items_kept_in_place_get_two_titles()
    {
        ForeignEdit.InFile(A, _password, database =>
        {
            database.RecycleBinEnabled = false;
            AddHome(Home(database).ParentGroup, ".env", "env:shop:prod", ("FOO", "foo-prod"));
        });

        Upgrade(A, 2);

        Assert.Equal(
            [".env (before 1.1.0)", ".env (before 1.1.0) (2)"],
            ForeignEdit.Read(A, _password, database => database.RootGroup.GetEntries(true).Select(entry => entry.Strings.ReadSafe(PwDefs.TitleField)).Where(title => title.StartsWith(".env", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList()));
    }

    /// <summary>Eight times the variables take about eight times as long, where work that reads the project again for each would take sixty-four.</summary>
    [Fact]
    public void A_project_of_eight_times_the_variables_is_not_split_in_the_square_of_the_time()
    {
        _ = QuickestSplit(1000);
        var small = QuickestSplit(1000);
        var large = QuickestSplit(8000);

        Assert.True(large < small * 16, $"1,000 variables took {small.TotalMilliseconds:F0} ms and 8,000 took {large.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public void Each_value_is_dated_when_it_last_changed_with_its_earlier_values_in_its_history()
    {
        OldEdit(A, 3, "FOO", "foo-3");
        OldEdit(A, 4, "FOO", "foo-4");
        OldEdit(A, 5, "OTHER", "other-5");

        Upgrade(A, 9);

        Assert.Equal(("foo-4", Day(4)), Current(A, "FOO"));
        Assert.Equal(["foo-1@1", "foo-3@3"], History(A, "FOO"));
        Assert.Equal(("bar-1", Day(1)), Current(A, "BAR"));
        Assert.Empty(History(A, "BAR"));
        Assert.Equal(("other-5", Day(5)), Current(A, "OTHER"));
    }

    /// <summary>A value removed and set again counts from when it was set again.</summary>
    [Fact]
    public void A_value_set_again_after_it_was_removed_is_dated_when_it_came_back()
    {
        OldEdit(A, 3, "FOO", null);
        OldEdit(A, 4, "FOO", "foo-1");

        Upgrade(A, 9);

        Assert.Equal(("foo-1", Day(4)), Current(A, "FOO"));
    }

    /// <summary>Both copies' upgrades took one BAR, so the value set since stays; they took two values of FOO, so a run asks for one of them.</summary>
    [Fact]
    public void Two_values_two_upgrades_took_are_both_live_and_a_value_set_since_beats_the_one_both_took()
    {
        Upgrade(A, 2);
        Set(A, 2, _bar, "bar-2");
        OldEdit(B, 3, "FOO", "foo-3");
        Upgrade(B, 4);

        InEitherOrder((path, report) =>
        {
            Assert.Equal("bar-2", Current(path, "BAR").Value);
            Assert.Equal(["foo-1", "foo-3"], Live(path).Where(item => item.Field == "FOO").Select(item => item.Value).Order(StringComparer.Ordinal));
            Assert.Equal(["env:shop", "env:shop"], Live(path).Where(item => item.Field == "FOO").Select(item => item.Tags));
            Assert.Contains("bar-1@1", History(path, "BAR"));
            Assert.Empty(report.Conflicts);
            Assert.Empty(Listed(path));

            using var vault = Open(path, 30);
            Assert.Contains("is on more than one item", string.Join(' ', EnvResolution.Resolve(vault, "shop", "dev", TimeProvider.System).Problems), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Two_copies_upgraded_apart_merge_into_the_same_items_without_a_conflict()
    {
        OldEdit(A, 3, "FOO", "foo-3");
        File.Copy(A, B, overwrite: true);
        ForeignEdit.InFile(A, _password, AddDeploy);
        File.Copy(A, B, overwrite: true);
        Upgrade(A, 5);
        Upgrade(B, 7);

        Assert.Equal(Live(A), Live(B));
        InEitherOrder((path, report) =>
        {
            Assert.Equal(Live(A), Live(path));
            Assert.Empty(report.Conflicts);
            Assert.Empty(report.Combined);
            Assert.Empty(report.Kept);
        });
    }

    /// <summary>B, still on 1.0.2, put the stage in another project before it upgraded: its tags are the later ones, and nothing conflicts.</summary>
    [Fact]
    public void Tags_an_older_keypaste_changed_reach_the_split_item_of_a_copy_upgraded_before()
    {
        Upgrade(A, 2);
        ForeignEdit.InFile(B, _password, database =>
        {
            var home = Home(database);
            home.CreateBackup(database);
            home.Tags = ["env:shop", "rotate"];
            home.LastModificationTime = Day(3).UtcDateTime;
        });
        Upgrade(B, 4);

        InEitherOrder((path, report) =>
        {
            Assert.Equal(["env:shop;rotate", "env:shop;rotate"], Live(path).Select(item => item.Tags));
            Assert.Empty(report.Conflicts);
        });
    }

    [Fact]
    public void Splitting_again_changes_nothing()
    {
        OldEdit(A, 3, "FOO", "foo-3");
        Upgrade(A, 5);
        var settled = File.ReadAllBytes(A);

        using (var vault = Open(A, 9))
        {
            Assert.Null(VaultUpgrade.Run(vault));
        }

        Assert.Equal(settled, File.ReadAllBytes(A));
    }

    /// <summary>A <c>.env</c> item back in its folder with another value goes to the Trash again, and the value is listed whatever its date.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    public void A_home_item_that_comes_back_never_replaces_a_value(int day)
    {
        Upgrade(A, 2);
        Set(A, 4, _foo, "foo-own");
        BringBack(A, day, "FOO", "foo-old");

        Upgrade(A, 8);

        Assert.Equal("foo-own", Current(A, "FOO").Value);
        Assert.Equal(("bar-1", Day(1)), Current(A, "BAR"));
        Assert.Equal(2, Live(A).Count);
        Assert.Equal("FOO=foo-old", Listed(A));

        var settled = File.ReadAllBytes(A);
        Upgrade(A, 9);
        Assert.Equal(settled, File.ReadAllBytes(A));
    }

    [Theory]
    [InlineData("renamed")]
    [InlineData("moved")]
    [InlineData("field renamed")]
    public void A_split_item_found_elsewhere_or_under_another_name_takes_the_listed_value_and_no_second_one_is_made(string change)
    {
        Upgrade(A, 2);
        var before = Ids(A);
        using (var vault = Open(A, 3))
        {
            switch (change)
            {
                case "renamed":
                    Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_foo, new ItemEdit { Title = "Payment key" }).Outcome);
                    break;
                case "moved":
                    Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "keys", out _));
                    Assert.Equal(OrganizeOutcome.Moved, vault.MoveEntry(_foo, "keys", out _));
                    break;
                default:
                    Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_foo, new ItemEdit { Title = "BAZ", Fields = [new FieldEdit("FOO", "BAZ")] }).Outcome);
                    break;
            }

            vault.Save();
        }

        BringBack(A, 6, "FOO", "foo-6");
        Upgrade(A, 8);
        Assert.Equal("FOO=foo-6", Listed(A));
        TakeAll(A, 8);

        Assert.Equal(before, Ids(A));
        var field = change == "field renamed" ? "BAZ" : "FOO";
        Assert.Equal("foo-6", Live(A).Single(item => item.Field == field).Value);
        Upgrade(B, 9);
        InEitherOrder((path, _) => Assert.Equal(before, Ids(path)), samePlace: change != "moved");
    }

    /// <summary>The split sets the <c>.env</c> item aside in the Trash, where a merge then puts an older keypaste's edit of it.</summary>
    [Fact]
    public void An_older_keypastes_edit_that_a_merge_puts_in_the_trash_is_listed()
    {
        Upgrade(A, 2);
        OldEdit(B, 3, "FOO", "foo-3");
        OldEdit(B, 4, "QUX", "qux-4");

        InEitherOrder((path, _) =>
        {
            Assert.Equal("FOO=foo-3 QUX=qux-4", Listed(path));
            AssertRunGets(path, ("BAR", "bar-1"), ("FOO", "foo-1"));
        });

        TakeAll(A, B, 6);
        InEitherOrder((path, _) =>
        {
            Assert.Empty(Listed(path));
            Assert.Contains("foo-1@1", History(path, "FOO"));
            AssertRunGets(path, ("BAR", "bar-1"), ("FOO", "foo-3"), ("QUX", "qux-4"));
        });
    }

    /// <summary>An edit made before the other computer upgraded, and merged after, is listed all the same.</summary>
    [Fact]
    public void An_older_keypastes_edit_made_before_the_upgrade_and_merged_after_it_is_listed()
    {
        OldEdit(B, 2, "FOO", "foo-2");
        OldEdit(B, 3, "QUX", "qux-3");
        Upgrade(A, 5);

        InEitherOrder((path, _) =>
        {
            Assert.Equal("FOO=foo-2 QUX=qux-3", Listed(path));
            AssertRunGets(path, ("BAR", "bar-1"), ("FOO", "foo-1"));
        });
    }

    [Fact]
    public void With_the_trash_off_an_older_keypastes_edit_of_the_item_kept_in_place_is_listed()
    {
        foreach (var path in (string[])[A, B])
        {
            ForeignEdit.InFile(path, _password, database => database.RecycleBinEnabled = false);
        }

        Upgrade(A, 2);
        OldEdit(B, 3, "FOO", "foo-3");
        OldEdit(B, 4, "QUX", "qux-4");

        InEitherOrder((path, _) =>
        {
            Assert.Equal("FOO=foo-3 QUX=qux-4", Listed(path));
            AssertRunGets(path, ("BAR", "bar-1"), ("FOO", "foo-1"));
        });
    }

    [Fact]
    public void A_split_item_in_the_trash_stays_there_as_it_was_and_a_new_value_is_listed()
    {
        Upgrade(A, 2);
        Remove(A, 3, _foo, forGood: false);
        OldEdit(B, 4, "FOO", "foo-4");

        InEitherOrder((path, _) =>
        {
            Assert.Equal(["BAR"], Live(path).Select(item => item.Field));
            Assert.Equal("foo-1", InTrash(path, "FOO"));
            Assert.Equal("FOO=foo-4", Listed(path));
            AssertRunGets(path, ("BAR", "bar-1"));
        });
    }

    /// <summary>The upgrade of one copy makes the item again where the <c>.env</c> item was, which is no move, so the person's stays.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public void A_split_item_put_in_the_trash_stays_there_when_the_other_copy_is_upgraded_apart(int upgraded)
    {
        Upgrade(A, 2);
        Remove(A, 3, _foo, forGood: false);
        Upgrade(B, upgraded);

        InEitherOrder((path, _) =>
        {
            Assert.Equal(["BAR"], Live(path).Select(item => item.Field));
            Assert.Equal("foo-1", InTrash(path, "FOO"));
        });
    }

    [Fact]
    public void Two_values_set_in_one_second_leave_the_same_one_in_use_whichever_copy_merges()
    {
        Upgrade(A, 2);
        Upgrade(B, 2);
        Set(A, 4, _foo, "foo-a");
        Set(B, 4, _foo, "foo-b");
        Set(A, 4, _bar, "bar-a");
        Set(B, 4, _bar, "bar-b");
        List<string> kept = [];

        InEitherOrder((path, report) =>
        {
            Assert.Equal(2, report.Conflicts.Count);
            Assert.Equal(["foo-a", "foo-b"], History(path, "FOO").Append(Current(path, "FOO").Value).Select(value => value.Split('@')[0]).Where(value => value != "foo-1").Distinct().Order(StringComparer.Ordinal));
            kept.Add($"{Current(path, "FOO").Value} {Current(path, "BAR").Value}");
        });

        Assert.Equal(kept[0], kept[1]);
    }

    [Fact]
    public void One_value_set_on_both_copies_on_different_days_is_no_conflict()
    {
        Upgrade(A, 2);
        Upgrade(B, 2);
        Set(A, 3, _foo, "foo-both");
        Set(B, 4, _foo, "foo-both");

        InEitherOrder((path, report) =>
        {
            Assert.Empty(report.Conflicts);
            Assert.Equal(("foo-both", Day(4)), Current(path, "FOO"));
        });
    }

    [Fact]
    public void A_split_item_numbered_on_one_copy_for_another_item_of_its_name_there_is_no_conflict()
    {
        ForeignEdit.InFile(B, _password, database => AddHome(Home(database).ParentGroup, "FOO", "ops", ("NOTE", "mine")));
        Upgrade(A, 2);
        Upgrade(B, 3);
        Assert.Equal("FOO (2)", Live(B).Single(item => item.Field == "FOO").Title);

        InEitherOrder((path, report) =>
        {
            Assert.Empty(report.Conflicts);
            Assert.Equal([("FOO", "mine"), ("FOO (2)", "foo-1")], Live(path).Where(item => item.Title.StartsWith("FOO", StringComparison.Ordinal)).Select(item => (item.Title, item.Value)).Order());
        });
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void A_split_item_deleted_for_good_comes_back_only_when_a_listed_value_is_taken(int day)
    {
        Upgrade(A, 2);
        Remove(A, 3, _foo, forGood: true);
        var gone = File.ReadAllBytes(A);
        Upgrade(A, 4);
        Assert.Equal(gone, File.ReadAllBytes(A));

        OldEdit(B, day, "FOO", "foo-late");

        InEitherOrder((path, _) =>
        {
            Assert.Equal(["BAR"], Live(path).Select(item => item.Field));
            Assert.Equal("FOO=foo-late", Listed(path));
        });

        TakeAll(A, B, 5);
        Assert.Equal(["BAR", "FOO"], Live(A).Select(item => item.Field));
        Assert.False(ForeignEdit.Read(A, _password, database => database.DeletedObjects.Any(deleted => deleted.Uuid.Equals(SplitId(database, "FOO")))));
    }

    [Fact]
    public void A_home_item_the_person_deleted_before_the_upgrade_stays_deleted()
    {
        Remove(A, 2, new EntryName("env/shop", ".env"), forGood: false);

        Upgrade(A, 3);
        Upgrade(A, 4);

        Assert.Empty(Live(A));
    }

    /// <summary>A variable the stage had already on another item with the same value stays there, and isn't made again once the person deletes that item.</summary>
    [Fact]
    public void A_variable_that_joined_another_item_stays_deleted_with_it()
    {
        ForeignEdit.InFile(A, _password, database =>
            AddHome(Home(database).ParentGroup, "FOO", "env:shop", ("FOO", "foo-1")).LastModificationTime = Day(2).UtcDateTime);
        Upgrade(A, 3);
        Assert.Equal(("foo-1", Day(2)), Current(A, "FOO"));

        Remove(A, 4, _foo, forGood: true);
        Upgrade(A, 5);

        Assert.Equal(["BAR"], Live(A).Select(item => item.Field));
    }

    /// <summary>With another value there the two stay beside each other, as they did on two items before.</summary>
    [Fact]
    public void A_variable_another_item_has_with_another_value_is_on_both()
    {
        ForeignEdit.InFile(A, _password, database =>
            AddHome(Home(database).ParentGroup, "FOO", "env:shop", ("FOO", "foo-mine")).LastModificationTime = Day(2).UtcDateTime);

        Upgrade(A, 3);
        Upgrade(A, 4);

        Assert.Equal(["foo-1", "foo-mine"], Live(A).Where(item => item.Field == "FOO").Select(item => item.Value).Order(StringComparer.Ordinal));
        Assert.Empty(Listed(A));
    }

    [Fact]
    public void A_variable_an_older_keypaste_removed_stays_when_the_upgraded_copy_changed_it()
    {
        Upgrade(A, 2);
        Set(A, 3, _bar, "bar-3");
        OldEdit(B, 4, "BAR", null);

        InEitherOrder(IsListed);

        Upgrade(B, 5);
        InEitherOrder(IsListed);

        static void IsListed(string path, VaultMergeReport report)
        {
            Assert.Equal("BAR=(removed)", Listed(path));
            AssertRunGets(path, ("BAR", "bar-3"), ("FOO", "foo-1"));
        }
    }

    /// <summary>A computer whose clock is behind stamps its change earlier than the value it replaced; it is listed as any other.</summary>
    [Fact]
    public void A_value_set_by_a_clock_that_was_behind_is_listed()
    {
        OldEdit(A, 5, "FOO", "foo-5");
        File.Copy(A, B, overwrite: true);
        Upgrade(A, 6);
        OldEdit(B, 2, "FOO", "foo-behind");

        InEitherOrder((path, _) =>
        {
            Assert.Equal(("foo-5", Day(5)), Current(path, "FOO"));
            Assert.Equal("FOO=foo-behind", Listed(path));
        });
        Upgrade(B, 7);
        InEitherOrder((path, _) => Assert.Equal(["foo-5", "foo-behind"], Live(path).Where(item => item.Field == "FOO").Select(item => item.Value).Order(StringComparer.Ordinal)));
    }

    /// <summary>The <c>.env</c> item set aside keeps its value, which never replaces one the person set since, whatever the clock said.</summary>
    [Fact]
    public void A_value_the_person_sets_while_the_clock_is_behind_stays_at_every_later_open()
    {
        OldEdit(A, 5, "FOO", "foo-5");
        Upgrade(A, 6);
        Set(A, 3, _foo, "foo-mine");

        Upgrade(A, 4);
        Upgrade(A, 9);

        Assert.Equal("foo-mine", Current(A, "FOO").Value);
    }

    /// <summary>keypaste dates each edit after every version it keeps, 1.0.0 to 1.0.2 included, so an edit after a date far ahead is later still.</summary>
    [Fact]
    public void A_value_set_after_a_clock_ran_ahead_stays_and_each_older_keypastes_value_is_listed()
    {
        OldEdit(A, 5000, "FOO", "foo-ahead");
        Upgrade(A, 3);
        File.Copy(A, B, overwrite: true);
        Set(A, 4, _foo, "foo-4");
        Upgrade(A, 5);
        BringBack(B, 5001, "FOO", "foo-6");
        Upgrade(B, 6);
        BringBack(B, 5002, "FOO", "foo-7");
        Upgrade(B, 8);

        Assert.Equal("foo-4", Current(A, "FOO").Value);
        Assert.Contains(History(A, "FOO"), version => version.StartsWith("foo-ahead@", StringComparison.Ordinal));
        Assert.Equal(("foo-ahead", Day(5000)), Current(B, "FOO"));
        Assert.Equal("FOO=foo-6 FOO=foo-7", Listed(B));
        TakeAll(B, 9);
        Assert.Equal("FOO=foo-6 FOO=foo-7", Listed(B));
    }

    [Fact]
    public void A_value_taken_keeps_its_protection_and_a_note_the_person_hid_stays_hidden()
    {
        ForeignEdit.InFile(A, _password, database =>
        {
            var home = Home(database);
            home.Strings.Set("MEMO", new ProtectedString(true, "one\ntwo"));
            home.CustomData.Set("keypaste.fields", """[{"name":"MEMO","type":"multiline"}]""");
            home.CustomData.Set("keypaste.hidden-notes", """["MEMO"]""");
        });
        Upgrade(A, 2);
        BringBack(A, 4, "MEMO", "three\nfour");
        BringBack(A, 5, "FOO", "foo-5");

        Upgrade(A, 6);
        TakeAll(A, 6);

        using var vault = Open(A, 7);
        var memo = vault.Fields(new EntryName("env/shop", "MEMO"))!.Single();
        Assert.Equal((FieldType.Secret, true), (memo.Type!.Value, memo.IsProtected));
        Assert.Equal("three\nfour", vault.ReadField(new EntryName("env/shop", "MEMO"), "MEMO"));
        Assert.Equal((FieldType.Secret, true), (vault.Fields(_foo)!.Single().Type!.Value, vault.Fields(_foo)!.Single().IsProtected));
        Assert.Null(VaultUpgrade.Run(vault));
    }

    [Fact]
    public void An_upgrade_whose_save_failed_leaves_the_file_and_makes_the_same_items_the_next_time()
    {
        OldEdit(A, 3, "FOO", "foo-3");
        File.Copy(A, B, overwrite: true);
        var before = File.ReadAllBytes(A);

        using (var vault = Open(A, 4))
        {
            vault.AddBeforeEachSave(_ => throw new VaultException("There is not enough space on the disk."));
            Assert.Throws<VaultException>(() => VaultUpgrade.Run(vault));
        }

        Assert.Equal(before, File.ReadAllBytes(A));
        Upgrade(A, 5);
        Upgrade(B, 6);
        Assert.Equal(Live(B), Live(A));
    }

    /// <summary>Only A exported the project from 1.0.2, so only A's vault holds its record: after both upgrade and merge, its IDs still name the variables.</summary>
    [Fact]
    public void A_project_record_only_one_copy_had_still_names_the_split_items_after_a_merge()
    {
        string barId;
        using (var vault = Open(A, 2))
        {
            Assert.NotNull(ProjectRecords.Ensure(vault, "shop"));
            barId = ProjectRecords.Find(vault, "shop")!.VariableId(vault.Find(new EntryName("env/shop", ".env"))!.Uuid, "BAR")!;
            vault.Save();
        }

        Upgrade(A, 3);
        Upgrade(B, 4);

        InEitherOrder((path, _) =>
        {
            using var vault = Open(path, 6);
            Assert.Equal(barId, ProjectRecords.Find(vault, "shop")!.VariableId(vault.Find(_bar)!.Uuid, "BAR"));
            AssertRunGets(vault, ("BAR", "bar-1"), ("FOO", "foo-1"));
        });
    }

    private static DateTimeOffset Day(int day) => new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day - 1);

    private static Vault Open(string path, int day) => ClaimedVault.Open(path, _password, new ManualClock(Day(day)));

    /// <summary>The shortest of three conversions of a project with this many variables, as anything else the computer does only makes one longer.</summary>
    private TimeSpan QuickestSplit(int variables)
    {
        var path = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"sized-{_copies++}.kdbx"));
        File.Copy(B, path);
        ForeignEdit.InFile(path, _password, database =>
        {
            foreach (var each in Enumerable.Range(1, variables))
            {
                Home(database).Strings.Set(string.Create(CultureInfo.InvariantCulture, $"KEY_{each}"), new ProtectedString(true, "value"));
            }
        });

        return Enumerable.Range(0, 3).Min(_ =>
        {
            using var vault = Open(path, 2);
            var started = Stopwatch.GetTimestamp();
            Assert.Equal(variables + 2, vault.ConvertToCurrentFormat().VariablesSplit);
            return Stopwatch.GetElapsedTime(started);
        });
    }

    private static void Upgrade(string path, int day)
    {
        using var vault = Open(path, day);
        VaultUpgrade.Run(vault);
    }

    /// <summary>What waits for the person: each variable with what the old <c>.env</c> item has for it.</summary>
    private static string Listed(string path)
    {
        using var vault = Open(path, 30);
        return string.Join(' ', vault.EnvDifferences().Select(difference => $"{difference.Key}={difference.EnvValue ?? "(removed)"}"));
    }

    private static void TakeAll(string path, int day)
    {
        using var vault = Open(path, day);
        vault.TakeAllEnvDifferences();
        vault.Save();
    }

    /// <summary>Merges a copy into the file and takes every difference it brought.</summary>
    private static void TakeAll(string path, string copy, int day)
    {
        using (var opened = Open(copy, day))
        using (var file = Open(path, day))
        {
            Assert.Equal(VaultMergeOutcome.Merged, opened.MergeInto(file, out _));
            file.Save();
        }

        TakeAll(path, day);
    }

    private static void Set(string path, int day, EntryName item, string value)
    {
        using var vault = Open(path, day);
        Assert.True(vault.SetFields(item, [new FieldWrite(item.Title, value)]));
        vault.Save();
    }

    private static void Remove(string path, int day, EntryName item, bool forGood)
    {
        using var vault = Open(path, day);
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(item, out var recycled));

        if (forGood)
        {
            Assert.True(vault.PurgeRecycled(recycled));
        }

        vault.Save();
    }

    private static PwEntry AddHome(PwGroup group, string title, string tag, params (string Name, string Value)[] variables)
    {
        var at = Day(1).UtcDateTime;
        var home = new PwEntry(true, true) { CreationTime = at, LastModificationTime = at, LastAccessTime = at, LocationChanged = at, ExpiryTime = at };
        home.Strings.Set(PwDefs.TitleField, new ProtectedString(false, title));
        home.AddTag(tag);
        foreach (var (name, value) in variables)
        {
            home.Strings.Set(name, new ProtectedString(true, value));
        }

        group.AddEntry(home, true);
        return home;
    }

    private static void AddDeploy(PwDatabase database)
    {
        var deploy = AddHome(database.RootGroup, "Deploy", "ops");
        deploy.Strings.Set("SHOP_FOO", new ProtectedString(true, FieldReferences.To(new EntryName("env/shop", ".env") { Uuid = Home(database).Uuid.ToHexString() }, "FOO")));
    }

    /// <summary>The home item wherever it is: the one whose UUID the split items' are made from.</summary>
    private static PwEntry Home(PwDatabase database) =>
        database.RootGroup.GetEntries(true).Where(entry => entry.Strings.ReadSafe(PwDefs.TitleField).StartsWith(".env", StringComparison.Ordinal))
            .OrderBy(entry => entry.Strings.ReadSafe(PwDefs.TitleField).StartsWith(".env.", StringComparison.Ordinal)).First();

    private static PwUuid SplitId(PwDatabase database, string variable) =>
        new(SplitVariable.IdOf(new Guid(Home(database).Uuid.UuidBytes, bigEndian: true), variable).ToByteArray(bigEndian: true));

    private static void Edit(PwEntry home, int day, string name, string? value)
    {
        home.CreateBackup(null);

        if (value is null)
        {
            home.Strings.Remove(name);
        }
        else
        {
            home.Strings.Set(name, new ProtectedString(true, value));
        }

        home.LastModificationTime = Day(day).UtcDateTime;
    }

    /// <summary>An edit of the home item by keypaste 1.0.2, which keeps a revision; null removes the variable.</summary>
    private static void OldEdit(string path, int day, string name, string? value) =>
        ForeignEdit.InFile(path, _password, database => Edit(Home(database), day, name, value));

    /// <summary>Puts the home item back in its folder with a value set on that day, as a merge with an older keypaste's copy does.</summary>
    private static void BringBack(string path, int day, string name, string value) =>
        ForeignEdit.InFile(path, _password, database =>
        {
            var home = Home(database);
            home.ParentGroup.Entries.Remove(home);
            database.RootGroup.Groups.Single(group => group.Name == "env").Groups.Single(group => group.Name == "shop").AddEntry(home, true);
            Edit(home, day, name, value);
        });

    /// <summary>Merges the two copies each way, checks both ways leave the same live items, no two under one UUID, and settle, and gives each result to <paramref name="check"/>.</summary>
    /// <param name="check">Checks one merged file and what the merge reported.</param>
    /// <param name="samePlace">False leaves each item's group out of the comparison, since the merge's own rule for a move, not the split, decides it.</param>
    private void InEitherOrder(Action<string, VaultMergeReport> check, bool samePlace = true)
    {
        List<string> results = [];

        foreach (var (open, file) in ((string, string)[])[(A, B), (B, A)])
        {
            var mine = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"mine-{_copies}.kdbx"));
            var merged = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"merged-{_copies++}.kdbx"));
            File.Copy(open, mine);
            File.Copy(file, merged);
            var report = Merge(mine, merged);

            Assert.True(ForeignEdit.Read(merged, _password, database => database.RootGroup.GetEntries(true).Select(entry => entry.Uuid).ToList() is var ids && ids.Distinct().Count() == ids.Count));
            check(merged, report);
            var settled = Live(merged);
            Upgrade(merged, 21);
            Assert.Equal(settled, Live(merged));
            results.Add(merged);
        }

        Assert.Equal(Compared(results[0]), Compared(results[1]));

        List<Item> Compared(string path) => Live(path).ConvertAll(item => samePlace ? item : item with { Group = string.Empty });
    }

    private static VaultMergeReport Merge(string open, string file)
    {
        using var opened = Open(open, 20);
        using var other = Open(file, 20);
        Assert.Equal(VaultMergeOutcome.Merged, opened.MergeInto(other, out var report));
        other.Save();
        return report!;
    }

    private sealed record Item(string Id, string Group, string Title, string Field, string Value, string Tags, DateTime Changed);

    /// <summary>Every live item but keypaste's own records, one row for each custom field.</summary>
    private static List<Item> Live(string path) =>
        ForeignEdit.Read(path, _password, database =>
            Entries(database, recycled: false).SelectMany(entry => Variables(entry).Select(field => new Item(
                entry.Uuid.ToHexString(),
                entry.ParentGroup.Name,
                entry.Strings.ReadSafe(PwDefs.TitleField),
                field,
                entry.Strings.ReadSafe(field),
                string.Join(';', entry.Tags.Order(StringComparer.Ordinal)),
                entry.LastModificationTime)))
                .OrderBy(item => item.Field, StringComparer.Ordinal).ThenBy(item => item.Id, StringComparer.Ordinal).ToList());

    private static IEnumerable<string> Variables(PwEntry entry) =>
        entry.Strings.Select(field => field.Key).Where(name => !PwDefs.IsStandardField(name));

    private static IEnumerable<PwEntry> Entries(PwDatabase database, bool recycled)
    {
        var bin = database.RootGroup.FindGroup(database.RecycleBinUuid, true);
        return database.RootGroup.GetEntries(true).Where(entry =>
            (bin is not null && (entry.ParentGroup == bin || entry.ParentGroup.IsContainedIn(bin))) == recycled
            && !entry.ParentGroup.GetFullPath("/", false).StartsWith(".keypaste", StringComparison.Ordinal)
            && !entry.Strings.ReadSafe(PwDefs.TitleField).StartsWith(".env", StringComparison.Ordinal));
    }

    private static List<string> Ids(string path) => [.. Live(path).Select(item => item.Id).Order(StringComparer.Ordinal)];

    private static (string Value, DateTimeOffset Changed) Current(string path, string field)
    {
        var item = Live(path).Single(item => item.Field == field);
        return (item.Value, new DateTimeOffset(item.Changed));
    }

    /// <summary>An item's earlier values, each with the day it is dated.</summary>
    private static List<string> History(string path, string field) =>
        ForeignEdit.Read(path, _password, database =>
            Entries(database, recycled: false).Single(entry => entry.Strings.Exists(field)).History
                .Select(version => string.Create(CultureInfo.InvariantCulture, $"{version.Strings.ReadSafe(field)}@{(version.LastModificationTime - Day(1).UtcDateTime).Days + 1}")).ToList());

    private static string InTrash(string path, string field) =>
        ForeignEdit.Read(path, _password, database => Entries(database, recycled: true).Single(entry => entry.Strings.Exists(field)).Strings.ReadSafe(field));

    private static void AssertRunGets(string path, params (string Name, string Value)[] expected)
    {
        using var vault = Open(path, 30);
        AssertRunGets(vault, expected);
    }

    private static void AssertRunGets(Vault vault, params (string Name, string Value)[] expected)
    {
        var resolved = EnvResolution.Resolve(vault, "shop", "dev", TimeProvider.System);
        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Equal(expected, resolved.Variables.Select(variable => (variable.Key, variable.Value)).OrderBy(variable => variable.Key, StringComparer.Ordinal));
    }
}
