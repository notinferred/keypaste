using System.Globalization;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A vault with one <c>.env</c> item, upgraded, edited and merged in the orders that could bring back an old value or a deleted one.</summary>
[Trait("Level", "Integration")]
public sealed class UpgradeMergeFindingTests : IDisposable
{
    private const string _password = "pw";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-finding-").FullName;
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

    /// <summary>The value both copies had was deleted for good in the vault, and changed later in the copy.</summary>
    [Fact]
    public void A_value_set_in_a_copy_after_the_vault_deleted_the_item_is_still_somewhere()
    {
        Seed(note: false);
        Upgrade(A, 2);
        File.Copy(A, B, overwrite: true);
        RemoveForGood(A, 3, "FOO");
        Set(B, 5, "FOO", "foo-5");

        MergeCopy(A, B, 6);

        Assert.Contains("foo-5", Values(A));
    }

    /// <summary>An ordinary item, which no upgrade touches, in the same case.</summary>
    [Fact]
    public void An_ordinary_item_changed_in_a_copy_after_the_vault_deleted_it_is_still_somewhere()
    {
        Seed(note: false);
        InKeypaste(A, 2, vault =>
        {
            VaultUpgrade.Run(vault);
            vault.AddEntry(new VaultEntry { GroupPath = "logins", Title = "mail", Password = "mail-2" });
        });
        File.Copy(A, B, overwrite: true);
        InKeypaste(A, 3, vault =>
        {
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName("logins", "mail"), out var recycled));
            Assert.True(vault.PurgeRecycled(recycled));
        });
        InKeypaste(B, 5, vault => Assert.True(vault.UpdateEntry(new VaultEntry { GroupPath = "logins", Title = "mail", Password = "mail-5" })));

        MergeCopy(A, B, 6);

        Assert.Contains("mail-5", Values(A));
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

    [Fact]
    public void A_stage_renamed_in_one_copy_keeps_its_name_when_the_other_changed_the_record_later()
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
        merged.AddTag(new EntryName("logins", "queue"), "env:shop:live");
        var memberships = ProjectMemberships.Read(merged);

        // A "never" for the stage was made for its ID, so it has to reach an item added to the stage since.
        Assert.True(
            memberships.Of(merged.EntryUuid(new EntryName("logins", "queue"))!, shop, stage) != StageMembership.NotIn,
            $"live is {string.Join(' ', memberships.StageIdsOf(shop, "live"))}, prod is {string.Join(' ', memberships.StageIdsOf(shop, "prod"))}, and the renamed stage was {stage}");
        Assert.Equal([stage], memberships.StageIdsOf(shop, "live"));
    }

    /// <summary>Random runs over two copies: whatever the order, the value set last is the one a command gets, and every value set is still in the file.</summary>
    [Theory]
    [MemberData(nameof(Runs))]
    public void Any_order_of_edits_upgrades_and_merges_leaves_the_value_set_last(int seed, bool note, bool trash)
    {
#pragma warning disable CA5394
        Random random = new(seed);
        Seed(note, -1, trash);
        string[] names = ["FOO", "BAR", "BAZ"];
        Dictionary<string, string> last = new(StringComparer.Ordinal) { ["FOO"] = "foo-1", ["BAR"] = "bar-1" };
        List<string> set = ["foo-1", "bar-1"];
        List<string> steps = [];

        for (var step = 0; step < 24; step++)
        {
            var day = step + 2;
            var path = random.Next(2) == 0 ? A : B;
            var other = path == A ? B : A;
            var name = names[random.Next(3)];
            var value = string.Create(CultureInfo.InvariantCulture, $"{name}-{step}");

            switch (random.Next(5))
            {
                case 0:
                case 1:
                    steps.Add($"{step} old {Path.GetFileName(path)} {name}");
                    OldKeypasteSets(path, day, name, value);
                    last[name] = value;
                    set.Add(value);
                    break;
                case 2:
                    steps.Add($"{step} new {Path.GetFileName(path)} {name}");
                    Upgrade(path, day);

                    if (ItemOf(path, name) is { } item)
                    {
                        InKeypaste(path, day, vault => Assert.True(vault.SetFields(item, [new FieldWrite(name, value, Protect: true)])));
                        last[name] = value;
                        set.Add(value);
                    }

                    break;
                case 3:
                    steps.Add($"{step} upgrade {Path.GetFileName(path)}");
                    Upgrade(path, day);
                    break;
                default:
                    steps.Add($"{step} merge {Path.GetFileName(other)} into {Path.GetFileName(path)}");
                    MergeCopy(path, other, day);
                    break;
            }
        }
#pragma warning restore CA5394

        MergeCopy(A, B, 40);
        Upgrade(A, 41);
        var expected = string.Join(' ', last.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));
        var values = Values(A);
        var got = Run(A);

        // Each copy's old keypaste can make a .env of its own for BAZ, and the person then picks between the two.
        Assert.True(expected == got || got.Contains("Key = BAZ, Reason = is on more than one item", StringComparison.Ordinal), $"expected {expected}, got {got}, after {string.Join("; ", steps)}");
        Assert.True(set.TrueForAll(values.Contains), $"lost {string.Join(' ', set.Where(value => !values.Contains(value)))}, after {string.Join("; ", steps)}");
    }

    /// <summary>Random runs over two upgraded copies that share a Trash, edited in keypaste and KeePassXC and merged by either: the value set last is the one a command gets.</summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void Any_order_of_edits_and_merges_by_either_app_after_the_upgrade_leaves_the_value_set_last(int seed)
    {
#pragma warning disable CA5394
        Random random = new(seed);
        Seed(note: false, historyLimit: -1);
        ForeignEdit.InFile(A, _password, database =>
        {
            var bin = new PwGroup(true, true, "Recycle Bin", PwIcon.TrashBin);
            database.RootGroup.AddGroup(bin, true);
            database.RecycleBinUuid = bin.Uuid;
        });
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

    public static TheoryData<int> Seeds() => [.. Enumerable.Range(1, 100)];

    public static TheoryData<int, bool, bool> Runs()
    {
        TheoryData<int, bool, bool> runs = [];

        for (var seed = 1; seed <= 200; seed++)
        {
            runs.Add(seed, seed % 2 == 0, seed % 3 != 0);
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

    private static bool IsHome(PwEntry entry) => entry.Strings.ReadSafe(PwDefs.TitleField) == ".env" && entry.ParentGroup.Name == "shop";

    private static void OldEdit(string path, int day, string name, string? value) =>
        ForeignEdit.InFile(path, _password, database => Change(database.RootGroup.GetEntries(true).Single(IsHome), day, name, value));

    /// <summary>Keypaste 1.0.2 sets a variable: on the live item that has it, else on the project's .env item, made when there is none.</summary>
    private static void OldKeypasteSets(string path, int day, string name, string value) =>
        ForeignEdit.InFile(path, _password, database =>
        {
            var shop = database.RootGroup.Groups.Single(group => group.Name == "env").Groups.Single(group => group.Name == "shop");
            var holder = shop.Entries.FirstOrDefault(entry => entry.Strings.Exists(name) && entry.HasTag("env:shop")) ?? shop.Entries.FirstOrDefault(IsHome);

            if (holder is null)
            {
                AddHome(shop, day, (name, value));
            }
            else
            {
                Change(holder, day, name, value);
            }
        });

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
