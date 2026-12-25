using System.Globalization;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The upgrade gives every project, stage and tagged item its ID in the save that writes the format number, and two copies upgraded apart
/// agree on them, so a merge of both leaves one of each project, every member a member and every refusal in force.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectIdsAtUpgradeTests : IDisposable
{
    private const string _password = "pw";

    private static readonly EntryName _foo = new("env/shop", "FOO");
    private static readonly EntryName _bar = new("env/shop", "BAR");
    private static readonly EntryName _database = new("logins", "database");
    private static readonly EntryName _ledger = new("logins", "ledger");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-upgrade-ids-").FullName;
    private int _copies;

    private string A => Path.Combine(_directory, "a.kdbx");

    private string B => Path.Combine(_directory, "b.kdbx");

    /// <summary>One vault of keypaste 1.0.2 on two computers: a <c>.env</c> item and a login in shop, a login in bank, and one of a deleted project in the Trash.</summary>
    public ProjectIdsAtUpgradeTests()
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
            var logins = new PwGroup(true, true, "logins", PwIcon.Folder);
            var bin = new PwGroup(true, true, "Recycle Bin", PwIcon.TrashBin);
            database.RootGroup.AddGroup(env, true);
            database.RootGroup.AddGroup(logins, true);
            database.RootGroup.AddGroup(bin, true);
            database.RecycleBinEnabled = true;
            database.RecycleBinUuid = bin.Uuid;
            env.AddGroup(shop, true);
            AddItem(shop, ".env", "env:shop", ("FOO", "foo-1"), ("BAR", "bar-1"));
            AddItem(logins, "database", "env:shop:prod", (PwDefs.PasswordField, "db-1"));
            AddItem(logins, "ledger", "env:bank", (PwDefs.PasswordField, "ledger-1"));
            AddItem(bin, "gone", "env:gone", (PwDefs.PasswordField, "gone-1"));
        });
        File.Copy(A, B);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void One_save_gives_every_project_stage_and_item_its_id_and_the_format_number_after_a_copy()
    {
        var before = File.ReadAllBytes(A);
        long? saves;
        VaultUpgradeReport report;

        using (var vault = Open(A, 2))
        {
            saves = vault.SaveCount;
            report = VaultUpgrade.Run(vault)!;
            Assert.Equal((saves ?? 0) + 1, vault.SaveCount);
        }

        Assert.Equal(before, File.ReadAllBytes(report.Backup!.Path));
        Assert.Equal(VaultFormat.Written, UpgradeVersion(A));

        using var upgraded = Open(A, 3);
        var memberships = ProjectMemberships.Read(upgraded);
        var shop = Assert.Single(memberships.IdsOf("shop"));
        Assert.All(new[] { _foo, _bar, _database }, item => Assert.Equal(StageMembership.Member, memberships.Of(upgraded.EntryUuid(item)!, shop)));
        Assert.Equal(StageMembership.Member, memberships.Of(upgraded.EntryUuid(_database)!, shop, Assert.Single(memberships.StageIdsOf(shop, "prod"))));
        Assert.Equal(StageMembership.NotIn, memberships.Of(upgraded.EntryUuid(_ledger)!, shop));
        Assert.Empty(memberships.IdsOf("gone"));
    }

    [Fact]
    public void Two_copies_upgraded_and_edited_apart_merge_in_either_order_and_again_into_one_of_each_project()
    {
        Upgrade(A, 2);
        Upgrade(B, 3);
        var shop = Id(A, "shop");
        Assert.Equal(shop, Id(B, "shop"));
        Assert.Equal(Id(A, "bank"), Id(B, "bank"));

        Edit(A, 4, vault =>
        {
            Assert.True(vault.SetFields(_foo, [new FieldWrite("FOO", "foo-a")]));
            Assert.True(ProjectRename.Preview(vault, "shop", "store").TryApply(vault, out var problem), problem);
        });
        Edit(B, 5, vault =>
        {
            Assert.True(vault.SetFields(_bar, [new FieldWrite("BAR", "bar-b")]));
            vault.RemoveTags(_ledger, ["env:bank"]);
            vault.AddTag(_ledger, "env:shop:prod");
        });

        InEitherOrder(vault =>
        {
            var memberships = ProjectMemberships.Read(vault);
            Assert.Equal([shop], memberships.IdsOf("store"));
            Assert.Empty(memberships.IdsOf("shop"));
            var items = vault.ReadEntries().ToDictionary(entry => entry.Title, entry => entry.Uuid!);
            Assert.Equal(["BAR", "FOO", "database", "ledger"], items.Keys.Order(StringComparer.Ordinal));
            Assert.All(items.Values, item => Assert.NotEqual(StageMembership.NotIn, memberships.Of(item, shop)));
            Assert.All(new[] { "FOO", "BAR", "database" }, title => Assert.Equal(StageMembership.Member, memberships.Of(items[title], shop)));
            Assert.All(new[] { "FOO", "BAR", "database" }, title => Assert.Equal(StageMembership.NotIn, memberships.Of(items[title], Id(B, "bank"))));
            var values = vault.ReadEntries().ToDictionary(entry => entry.Title, entry => vault.ReadField(new EntryName(entry.GroupPath, entry.Title), entry.Title) ?? entry.Password, StringComparer.Ordinal);
            Assert.Equal(("foo-a", "bar-b"), (values["FOO"], values["BAR"]));
        });
    }

    /// <summary>An older keypaste renamed the project on B before either copy was upgraded, so B calculates another ID and keeps the one A calculates as earlier.</summary>
    [Fact]
    public void A_project_an_older_keypaste_renamed_on_one_copy_is_still_reached_by_a_refusal_made_on_the_other()
    {
        ForeignEdit.InFile(B, _password, database =>
        {
            foreach (var entry in database.RootGroup.GetEntries(true).Where(entry => entry.Tags.Any(tag => tag.StartsWith("env:shop", StringComparison.Ordinal))).ToList())
            {
                entry.CreateBackup(database);
                entry.Tags = [.. entry.Tags.Select(tag => tag.Replace("env:shop", "env:store", StringComparison.Ordinal))];
                entry.LastModificationTime = Day(2).UtcDateTime;
            }

            var folder = database.RootGroup.Groups.Single(group => group.Name == "env").Groups.Single();
            folder.Name = "store";
            folder.LastModificationTime = Day(2).UtcDateTime;
        });
        Upgrade(A, 3);
        Upgrade(B, 4);
        var (shop, store) = (Id(A, "shop"), Id(B, "store"));

        InEitherOrder(vault =>
        {
            var memberships = ProjectMemberships.Read(vault);

            foreach (var item in vault.ReadEntries().Where(entry => entry.Title != "ledger"))
            {
                Assert.True(memberships.Of(item.Uuid!, shop) != StageMembership.NotIn, $"shop doesn't reach {item.Path}: {string.Join(' ', Shown(vault))}");
                Assert.True(memberships.Of(item.Uuid!, store) != StageMembership.NotIn, $"store doesn't reach {item.Path}: {string.Join(' ', Shown(vault))}");
            }

            Assert.All(new[] { shop, store }, project => Assert.Equal(StageMembership.NotIn, memberships.Of(vault.EntryUuid(_ledger)!, project)));
        });
    }

    [Fact]
    public void A_conflicted_copy_from_before_the_upgrade_joins_the_same_projects()
    {
        ForeignEdit.InFile(B, _password, database =>
        {
            var home = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == ".env");
            home.CreateBackup(database);
            home.Strings.Set("FOO", new ProtectedString(true, "foo-b"));
            home.LastModificationTime = Day(4).UtcDateTime;
            AddItem(database.RootGroup.Groups.Single(group => group.Name == "logins"), "mailer", "env:mail", (PwDefs.PasswordField, "mailer-1"));
        });
        var upgraded = Copied(B);
        Upgrade(upgraded, 5);
        Upgrade(A, 3);
        var (shop, mail) = (Id(A, "shop"), Id(upgraded, "mail"));

        using (var vault = Open(A, 5))
        {
            var merged = vault.MergeConflictedCopy(B, save: true);
            Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
        }

        using var reopened = Open(A, 6);
        var memberships = ProjectMemberships.Read(reopened);
        Assert.Equal([shop], memberships.IdsOf("shop"));
        Assert.Equal([mail], memberships.IdsOf("mail"));
        Assert.Equal(StageMembership.Member, memberships.Of(reopened.EntryUuid(new EntryName("logins", "mailer"))!, mail));
        Assert.Equal(["BAR", "FOO", "database", "ledger", "mailer"], reopened.ReadEntries().Select(entry => entry.Title).Order(StringComparer.Ordinal));
        Assert.Equal("foo-1", reopened.ReadField(_foo, "FOO"));
        Assert.Equal("foo-b", reopened.ReadEnvDifferenceValue(Assert.Single(reopened.EnvDifferences())));
        Assert.All(new[] { _foo, _bar, _database }, item => Assert.Equal(StageMembership.Member, memberships.Of(reopened.EntryUuid(item)!, shop)));
    }

    [Fact]
    public void An_upgrade_whose_save_fails_halfway_leaves_the_file_and_gives_the_same_ids_the_next_time()
    {
        var before = File.ReadAllBytes(A);

        using (var vault = Open(A, 2))
        {
            vault.WhileWriting = _ => throw new IOException("No space left on device", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
            Assert.ThrowsAny<Exception>(() => VaultUpgrade.Run(vault));
        }

        Assert.Equal(before, File.ReadAllBytes(A));
        Assert.Null(UpgradeVersion(A));
        Upgrade(A, 3);
        Upgrade(B, 4);
        Assert.Equal(Id(B, "shop"), Id(A, "shop"));
    }

    [Fact]
    public void A_read_only_vault_answers_by_the_ids_the_upgrade_will_give()
    {
        var before = File.ReadAllBytes(A);
        string shop;

        using (ReadOnlyMark.Put(ReadOnlyMark.File, A))
        using (var vault = Open(A, 2))
        {
            Assert.Null(VaultUpgrade.Run(vault));
            var memberships = ProjectMemberships.Read(vault);
            shop = Assert.Single(memberships.IdsOf("shop"));
            Assert.Equal(StageMembership.Member, memberships.Of(vault.EntryUuid(_foo)!, shop));
        }

        Assert.Equal(before, File.ReadAllBytes(A));
        Upgrade(B, 3);
        Assert.Equal(Id(B, "shop"), shop);
    }

    private static DateTimeOffset Day(int day) => new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day - 1);

    private static Vault Open(string path, int day) => ClaimedVault.Open(path, _password, new ManualClock(Day(day)));

    private static string? UpgradeVersion(string path) => ForeignEdit.Read(path, _password, database => database.RootGroup.CustomData.Get(VaultFormat.Key));

    private static void Upgrade(string path, int day)
    {
        using var vault = Open(path, day);
        VaultUpgrade.Run(vault);
    }

    private static void Edit(string path, int day, Action<Vault> edit)
    {
        using var vault = Open(path, day);
        edit(vault);
        vault.Save();
    }

    private static string Id(string path, string project)
    {
        using var vault = Open(path, 10);
        return Assert.Single(ProjectMemberships.Read(vault).IdsOf(project));
    }

    private static void AddItem(PwGroup group, string title, string tag, params (string Name, string Value)[] fields)
    {
        var at = Day(1).UtcDateTime;
        var item = new PwEntry(true, true) { CreationTime = at, LastModificationTime = at, LastAccessTime = at, LocationChanged = at, ExpiryTime = at };
        item.Strings.Set(PwDefs.TitleField, new ProtectedString(false, title));
        item.AddTag(tag);

        foreach (var (name, value) in fields)
        {
            item.Strings.Set(name, new ProtectedString(true, value));
        }

        group.AddEntry(item, true);
    }

    /// <summary>Merges the two copies each way, and each result with the other copy again, and gives every result to <paramref name="check"/>.</summary>
    private void InEitherOrder(Action<Vault> check)
    {
        List<IReadOnlyList<string>> results = [];

        foreach (var (from, into) in ((string, string)[])[(A, B), (B, A)])
        {
            var merged = Copied(into);

            foreach (var source in new[] { from, from, into })
            {
                MergeCopy(merged, Copied(source));
                using var reopened = Open(merged, 21);
                check(reopened);
                results.Add(Shown(reopened));
            }
        }

        Assert.All(results, result => Assert.Equal(results[0], result));
    }

    private static void MergeCopy(string path, string copy)
    {
        using var vault = Open(path, 20);
        var outcome = vault.MergeConflictedCopy(copy, save: true);
        Assert.True(outcome.Outcome == VaultMergeSaveOutcome.Saved, outcome.Reason);
    }

    private static IReadOnlyList<string> Shown(Vault vault)
    {
        var memberships = ProjectMemberships.Read(vault);
        return
        [
            .. vault.ReadEntries().Select(entry =>
                $"{entry.Path} {entry.Uuid} {string.Join(',', memberships.PlacesOf(entry.Uuid!).Select(place => $"{place.ProjectId}/{place.StageId}={place.Membership}").Order(StringComparer.Ordinal))}")
                .Order(StringComparer.Ordinal),
        ];
    }

    private string Copied(string path)
    {
        var copy = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"copy-{++_copies}.kdbx"));
        File.Copy(path, copy);
        return copy;
    }
}
