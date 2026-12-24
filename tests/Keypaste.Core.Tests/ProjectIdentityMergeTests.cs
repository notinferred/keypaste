using System.Globalization;
using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Two copies of a vault changed apart and merged, by keypaste in either order and again, or by another app: every project keeps its
/// members, a refusal goes on reaching what it reached, and nothing an agent was allowed reaches another project.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectIdentityMergeTests : IDisposable
{
    private const string _password = EnvStoreTests.MasterPassword;

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-identity-merge-").FullName;
    private readonly ManualClock _clock = new();
    private int _copies;

    public ProjectIdentityMergeTests()
    {
        using var vault = ClaimedVault.Create(Mine, _password, _clock);
        Add(vault, "database", "env:shop:prod");
        Add(vault, "mail", "env:shop:prod");
        Add(vault, "ledger", "env:bank");
        Add(vault, "loose");
        vault.Save();
        Shop = Assert.Single(ProjectMemberships.Read(vault).IdsOf("shop"));
        Bank = Assert.Single(ProjectMemberships.Read(vault).IdsOf("bank"));
        File.Copy(Mine, Theirs);
    }

    private string Mine => Path.Combine(_directory, "mine.kdbx");

    private string Theirs => Path.Combine(_directory, "theirs.kdbx");

    private string Shop { get; }

    private string Bank { get; }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_rename_and_an_edit_made_apart_leave_one_renamed_project_with_every_member()
    {
        Edit(Mine, vault => Rename(vault, "shop", "store"));
        Edit(Theirs, vault =>
        {
            vault.SetFields(Item("database"), [new FieldWrite("DATABASE_URL", "their-value", Protect: true)]);
            ProjectRecords.Ensure(vault, "shop");
        });

        InBothOrders(merged =>
        {
            var memberships = ProjectMemberships.Read(merged);
            Assert.Equal(["bank", "store"], ProjectRecords.Read(merged).Select(record => record.Name).Order(StringComparer.Ordinal));
            Assert.Equal([Shop], memberships.IdsOf("store"));
            Assert.Equal(StageMembership.Member, memberships.Of(Uuid(merged, "database"), Shop));
            Assert.Equal(StageMembership.Member, memberships.Of(Uuid(merged, "mail"), Shop));
            Assert.Equal("their-value", merged.ReadField(Item("database"), "DATABASE_URL"));
        });
    }

    [Fact]
    public void A_rename_on_one_computer_and_a_delete_on_the_other_lose_no_item_and_open_no_project()
    {
        Edit(Mine, vault => Rename(vault, "shop", "store"));
        Edit(Theirs, vault => Assert.True(ProjectDeletion.Preview(vault, "shop").TryApply(vault, out var problem), problem));

        InBothOrders(merged =>
        {
            var memberships = ProjectMemberships.Read(merged);

            foreach (var title in new[] { "database", "mail" })
            {
                Assert.NotNull(merged.Find(Item(title)));
                Assert.NotEqual(StageMembership.NotIn, memberships.Of(Uuid(merged, title), Shop));
                Assert.Equal(StageMembership.NotIn, memberships.Of(Uuid(merged, title), Bank));
            }
        });
    }

    [Fact]
    public void Two_projects_made_apart_under_one_name_each_keep_their_own_members()
    {
        Edit(Mine, vault => Add(vault, "my-login", "env:new"));
        Edit(Theirs, vault => Add(vault, "their-login", "env:new"));

        InBothOrders(merged =>
        {
            var memberships = ProjectMemberships.Read(merged);
            Assert.Equal(2, memberships.IdsOf("new").Count);

            foreach (var title in new[] { "my-login", "their-login" })
            {
                var uuid = Uuid(merged, title);
                Assert.Single(memberships.IdsOf("new"), id => memberships.Of(uuid, id) == StageMembership.Member);
                Assert.Single(memberships.IdsOf("new"), id => memberships.Of(uuid, id) == StageMembership.Asks);
            }

            // The person's commands go by the name, so both answer.
            Assert.Equal(2, ProjectCatalog.Read(merged).Find("new")!.Environments.Single().Members.Count);
        });
    }

    [Fact]
    public void An_item_moved_to_different_projects_apart_follows_the_later_move_and_keeps_the_others_refusals()
    {
        Edit(Mine, vault =>
        {
            vault.RemoveTags(Item("database"), ["env:shop:prod"]);
            vault.AddTag(Item("database"), "env:bank");
        });
        Edit(Theirs, vault =>
        {
            vault.RemoveTags(Item("database"), ["env:shop:prod"]);
            vault.AddTag(Item("database"), "env:other");
        });

        InBothOrders(merged =>
        {
            var memberships = ProjectMemberships.Read(merged);
            var item = Uuid(merged, "database");
            Assert.Equal(StageMembership.Member, memberships.Of(item, Assert.Single(memberships.IdsOf("other"))));
            Assert.Equal(StageMembership.Left, memberships.Of(item, Bank));
            Assert.NotEqual(StageMembership.Member, memberships.Of(item, Shop));
        });
    }

    [Fact]
    public void A_deleted_mark_and_other_ids_survive_a_merge_with_a_later_edit_of_the_record()
    {
        Edit(Mine, vault => Write(vault, "shop", "keypaste.earlier", $$"""[{"id":"{{Shop}}","is":""}]"""));
        Edit(Theirs, vault => Write(vault, "shop", "keypaste.same", $$"""[{"id":"sameshop","is":"{{Shop}}"}]"""));

        InBothOrders(merged =>
        {
            var memberships = ProjectMemberships.Read(merged);
            Assert.Empty(memberships.IdsOf("shop"));
            Assert.Equal(StageMembership.Asks, memberships.Of(Uuid(merged, "database"), "sameshop"));
        });
    }

    [Fact]
    public void Stages_and_required_marks_join_with_the_later_choice_winning()
    {
        Edit(Mine, vault =>
        {
            Assert.True(ProjectRecords.SetRequired(vault, "shop", "prod", "DEBUG", true));
            Assert.True(ProjectRecords.SetRequired(vault, "shop", "prod", "TRACE", true));
            Assert.True(ProjectRecords.SetRequired(vault, "shop", null, "API_URL", true));
            Assert.True(ProjectRecords.SetRequired(vault, "shop", null, "OLD_URL", true));
            vault.AddTag(Item("loose"), "env:shop:mine");
        });
        File.Copy(Mine, Theirs, overwrite: true);
        Edit(Mine, vault =>
        {
            Assert.True(ProjectRecords.SetRequired(vault, "shop", "prod", "DEBUG", false));
            Assert.True(ProjectRecords.SetRequired(vault, "shop", null, "OLD_URL", false));
        });
        Edit(Theirs, vault =>
        {
            Assert.True(ProjectRecords.SetRequired(vault, "shop", "prod", "VERBOSE", true));
            vault.AddTag(Item("loose"), "env:shop:theirs");
        });

        InBothOrders(merged =>
        {
            Assert.False(ProjectRecords.IsRequired(merged, "shop", "prod", "DEBUG"));
            Assert.True(ProjectRecords.IsRequired(merged, "shop", "prod", "TRACE"));
            Assert.False(ProjectRecords.IsRequired(merged, "shop", "mine", "TRACE"));
            Assert.True(ProjectRecords.IsRequired(merged, "shop", "prod", "API_URL"));
            Assert.True(ProjectRecords.IsRequired(merged, "shop", "theirs", "API_URL"));
            Assert.False(ProjectRecords.IsRequired(merged, "shop", "prod", "OLD_URL"));
            Assert.True(ProjectRecords.IsRequired(merged, "shop", "prod", "VERBOSE"));
            Assert.Equal(["mine", "prod", "theirs"], ProjectRecords.Find(merged, "shop")!.Stages.Select(stage => stage.Name).Order(StringComparer.Ordinal));
        });
    }

    [Fact]
    public void Renaming_a_variable_in_keypaste_moves_its_required_mark()
    {
        using var vault = Open(Mine);
        vault.SetFields(Item("database"), [new FieldWrite("DEBUG", "1", Protect: true)]);
        vault.AddTag(Item("loose"), "env:shop:dev");
        Assert.True(ProjectRecords.SetRequired(vault, "shop", "dev", "DEBUG", true));

        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(Item("database"), new ItemEdit { Fields = [new FieldEdit("DEBUG", "DEBUG_MODE")] }).Outcome);
        Assert.True(ProjectRecords.IsRequired(vault, "shop", "dev", "DEBUG_MODE"));
        Assert.False(ProjectRecords.IsRequired(vault, "shop", "dev", "DEBUG"));
    }

    [Fact]
    public void A_lost_project_record_comes_back_from_its_members_under_the_same_ids()
    {
        string prod;
        using (var vault = Open(Mine))
        {
            prod = Assert.Single(ProjectMemberships.Read(vault).StageIdsOf(Shop, "prod"));
        }

        _clock.Advance(TimeSpan.FromHours(1));
        ForeignEdit.InFile(Mine, _password, database =>
        {
            foreach (var record in database.RootGroup.GetEntries(true).Where(entry => entry.ParentGroup.Name == "projects").ToList())
            {
                record.ParentGroup.Entries.Remove(record);
            }
        });

        using var reopened = Open(Mine);
        var memberships = ProjectMemberships.Read(reopened);
        Assert.Equal([Shop], memberships.IdsOf("shop"));
        Assert.Equal([prod], memberships.StageIdsOf(Shop, "prod"));
        Assert.Equal(StageMembership.Member, memberships.Of(Uuid(reopened, "database"), Shop, prod));
        Assert.Equal(StageMembership.Member, memberships.Of(Uuid(reopened, "ledger"), Bank));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_old_version_another_app_put_back_asks_and_keeps_refusals_where_the_item_was(bool keepsCustomData)
    {
        Edit(Mine, vault =>
        {
            vault.RemoveTags(Item("database"), ["env:shop:prod"]);
            vault.AddTag(Item("database"), "env:bank");
        });
        _clock.Advance(TimeSpan.FromHours(1));
        ForeignEdit.InFile(Mine, _password, database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "database");
            var tagged = entry.History.Select((version, index) => (version, index)).Last(pair => pair.version.HasTag("env:shop:prod")).index;
            KeePassXcModel.Restore(entry, tagged, _clock.GetUtcNow().UtcDateTime, keepsCustomData);
        });

        Edit(Mine, _ => { });
        using var vault = Open(Mine);
        var memberships = ProjectMemberships.Read(vault);
        Assert.Equal(StageMembership.Asks, memberships.Of(Uuid(vault, "database"), Shop));
        Assert.NotEqual(StageMembership.NotIn, memberships.Of(Uuid(vault, "database"), Bank));
        Assert.NotEqual(StageMembership.Member, memberships.Of(Uuid(vault, "database"), Bank));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_link_another_app_wiped_asks_after_any_merge_with_the_copy_that_has_it(bool byKeypaste)
    {
        _clock.Advance(TimeSpan.FromHours(1));
        ForeignEdit.InFile(Theirs, _password, database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "database");
            KeePassXcModel.Edit(entry, _clock.GetUtcNow().UtcDateTime, keepsCustomData: false, wiped =>
            {
                KeePassXcModel.Wipe(wiped);
                wiped.Strings.Set(PwDefs.PasswordField, new ProtectedString(true, "rotated"));
            });
        });

        if (byKeypaste)
        {
            Merge(Mine, Theirs);
        }
        else
        {
            KeePassXcModel.Merge(Mine, Theirs, _password);
        }

        using var merged = Open(Mine);
        Assert.Equal("rotated", merged.Find(Item("database"))!.Password);
        Assert.Equal(StageMembership.Asks, ProjectMemberships.Read(merged).Of(Uuid(merged, "database"), Shop));
        Assert.Equal(StageMembership.Member, ProjectMemberships.Read(merged).Of(Uuid(merged, "mail"), Shop));
    }

    [Fact]
    public void A_merge_by_another_app_brings_back_what_the_older_copy_of_the_record_held()
    {
        Edit(Mine, vault =>
        {
            Rename(vault, "shop", "store");
            Assert.True(ProjectRecords.SetRequired(vault, "store", "prod", "DEBUG", true));
        });
        Edit(Theirs, vault =>
        {
            Add(vault, "beta", "env:shop:beta");
            ProjectRecords.Ensure(vault, "shop");
        });

        KeePassXcModel.Merge(Mine, Theirs, _password);

        using var merged = Open(Mine);
        var memberships = ProjectMemberships.Read(merged);
        Assert.Equal([Shop], memberships.IdsOf("store"));
        Assert.Single(memberships.StageIdsOf(Shop, "beta"));
        Assert.True(ProjectRecords.IsRequired(merged, "store", "prod", "DEBUG"));
        Assert.Equal(StageMembership.Member, memberships.Of(Uuid(merged, "database"), Shop));
        Assert.Equal(StageMembership.Member, memberships.Of(Uuid(merged, "beta"), Shop));
    }

    [Fact]
    public void A_save_that_fails_halfway_through_a_rename_leaves_the_file_as_it_was_and_the_open_vault_whole()
    {
        var before = File.ReadAllBytes(Mine);

        using (var vault = Open(Mine))
        {
            Rename(vault, "shop", "store");
            vault.WhileWriting = _ => throw new IOException("No space left on device", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
            Assert.ThrowsAny<Exception>(vault.Save);
            Assert.Equal(before, File.ReadAllBytes(Mine));

            var held = ProjectMemberships.Read(vault);
            Assert.Equal([Shop], held.IdsOf("store"));
            Assert.Equal(StageMembership.Member, held.Of(Uuid(vault, "database"), Shop));

            vault.WhileWriting = null;
            vault.Save();
        }

        using var reopened = Open(Mine);
        Assert.Equal([Shop], ProjectMemberships.Read(reopened).IdsOf("store"));
        Assert.Equal(StageMembership.Member, ProjectMemberships.Read(reopened).Of(Uuid(reopened, "database"), Shop));
    }

    [Fact]
    public void A_project_whose_record_was_renamed_and_its_items_not_yet_keeps_its_members()
    {
        using var vault = Open(Mine);
        ProjectRecords.Rename(vault, "shop", "store");

        Assert.Equal(StageMembership.Member, ProjectMemberships.Read(vault).Of(Uuid(vault, "database"), Shop));
        Assert.Equal(StageMembership.Member, ProjectMemberships.Read(vault).Of(Uuid(vault, "mail"), Shop));
    }

    [Fact]
    public void A_read_only_vault_gives_a_new_variable_no_id_and_writes_nothing()
    {
        Edit(Mine, vault => vault.SetFields(Item("database"), [new FieldWrite("DATABASE_URL", "value", Protect: true)]));
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, Mine);
        using var vault = Open(Mine);
        var before = File.ReadAllBytes(Mine);

        Assert.False(ProjectRecords.Ensure(vault, "shop").Changed);
        Assert.Empty(ProjectRecords.Find(vault, "shop")!.Variables);
        Assert.Equal(StageMembership.Member, ProjectMemberships.Read(vault).Of(Uuid(vault, "database"), Shop));
        Assert.Equal(before, File.ReadAllBytes(Mine));
    }

    [Fact]
    public void Two_records_of_one_project_renamed_apart_go_by_the_later_name()
    {
        ForeignEdit.InFile(Theirs, _password, database =>
        {
            foreach (var record in database.RootGroup.GetEntries(true).Where(entry => entry.ParentGroup.Name == "projects").ToList())
            {
                record.ParentGroup.Entries.Remove(record);
            }
        });
        Edit(Mine, vault => Rename(vault, "shop", "store"));
        Edit(Theirs, vault => Rename(vault, "shop", "shelf"));

        InBothOrders(merged =>
        {
            var memberships = ProjectMemberships.Read(merged);
            Assert.Equal([Shop], memberships.IdsOf("shelf"));
            Assert.Empty(memberships.IdsOf("store"));
            Assert.All(ProjectRecords.Read(merged).Where(record => record.Id == Shop), record => Assert.Equal("shelf", record.Name));
            Assert.NotEqual(StageMembership.NotIn, memberships.Of(Uuid(merged, "database"), Shop));
        });
    }

    [Fact]
    public void A_move_another_apps_merge_put_behind_the_other_copys_keeps_its_refusals()
    {
        Edit(Mine, vault =>
        {
            vault.RemoveTags(Item("database"), ["env:shop:prod"]);
            vault.AddTag(Item("database"), "env:bank");
        });
        Edit(Theirs, vault =>
        {
            vault.RemoveTags(Item("database"), ["env:shop:prod"]);
            vault.AddTag(Item("database"), "env:other");
        });

        KeePassXcModel.Merge(Mine, Theirs, _password);

        using var merged = Open(Mine);
        Assert.Equal(StageMembership.Left, ProjectMemberships.Read(merged).Of(Uuid(merged, "database"), Bank));
    }

    [Fact]
    public void An_item_with_no_link_left_is_reached_by_refusals_while_the_project_has_no_record()
    {
        string prod;
        using (var vault = Open(Mine))
        {
            prod = Assert.Single(ProjectMemberships.Read(vault).StageIdsOf(Shop, "prod"));
        }

        _clock.Advance(TimeSpan.FromHours(1));
        ForeignEdit.InFile(Mine, _password, database =>
        {
            foreach (var record in database.RootGroup.GetEntries(true).Where(entry => entry.ParentGroup.Name == "projects").ToList())
            {
                record.ParentGroup.Entries.Remove(record);
            }

            foreach (var entry in database.RootGroup.GetEntries(true).Where(entry => entry.HasTag("env:shop:prod")))
            {
                // The other link was in question, so it doesn't make the record again.
                if (entry.Strings.ReadSafe(PwDefs.TitleField) == "mail")
                {
                    entry.CustomData.Set("keypaste.identity", entry.CustomData.Get("keypaste.identity").Replace("\"member\"", "\"ask\"", StringComparison.Ordinal));
                }
                else
                {
                    KeePassXcModel.Edit(entry, _clock.GetUtcNow().UtcDateTime, keepsCustomData: false, KeePassXcModel.Wipe);
                    entry.History.Clear();
                }
            }
        });

        using var reopened = Open(Mine);
        var memberships = ProjectMemberships.Read(reopened);
        Assert.True(memberships.Knows(Shop));
        Assert.Equal(StageMembership.Asks, memberships.Of(Uuid(reopened, "database"), Shop, prod));
        Assert.Equal(StageMembership.Asks, memberships.Of(Uuid(reopened, "database"), Shop));
        Assert.Equal(StageMembership.NotIn, memberships.Of(Uuid(reopened, "ledger"), Shop));
    }

    [Fact]
    public void A_project_made_again_after_its_record_was_lost_has_the_lost_ones_refusals_and_none_of_its_yeses()
    {
        ForeignEdit.InFile(Mine, _password, database =>
        {
            foreach (var record in database.RootGroup.GetEntries(true).Where(entry => entry.ParentGroup.Name == "projects").ToList())
            {
                record.ParentGroup.Entries.Remove(record);
            }

            foreach (var entry in database.RootGroup.GetEntries(true).Where(entry => entry.HasTag("env:shop:prod")))
            {
                entry.CustomData.Set("keypaste.identity", entry.CustomData.Get("keypaste.identity").Replace("\"member\"", "\"left\"", StringComparison.Ordinal));
            }
        });
        Edit(Mine, vault => Add(vault, "fresh", "env:shop:prod"));

        using var reopened = Open(Mine);
        var memberships = ProjectMemberships.Read(reopened);
        var made = Assert.Single(memberships.IdsOf("shop"));
        Assert.NotEqual(Shop, made);
        Assert.Equal(StageMembership.Member, memberships.Of(Uuid(reopened, "fresh"), made));
        Assert.Equal(StageMembership.Asks, memberships.Of(Uuid(reopened, "fresh"), Shop));
    }

    [Fact]
    public void Refusals_of_every_project_of_a_name_reach_an_item_put_back_from_before_its_tag()
    {
        Edit(Mine, vault => Add(vault, "my-login", "env:new"));
        Edit(Theirs, vault => Add(vault, "their-login", "env:new"));
        Merge(Mine, Theirs);
        _clock.Advance(TimeSpan.FromHours(1));
        ForeignEdit.InFile(Mine, _password, database =>
        {
            var entry = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "their-login");
            KeePassXcModel.Edit(entry, _clock.GetUtcNow().UtcDateTime, keepsCustomData: false, KeePassXcModel.Wipe);
            _clock.Advance(TimeSpan.FromHours(1));
            KeePassXcModel.Edit(entry, _clock.GetUtcNow().UtcDateTime, keepsCustomData: false, untagged => untagged.Tags = []);

            foreach (var version in entry.History)
            {
                KeePassXcModel.Wipe(version);
            }
        });

        Edit(Mine, _ => { });
        using var reopened = Open(Mine);
        var memberships = ProjectMemberships.Read(reopened);
        Assert.Equal(2, memberships.IdsOf("new").Count);
        Assert.All(memberships.IdsOf("new"), id => Assert.Equal(StageMembership.Left, memberships.Of(Uuid(reopened, "their-login"), id)));
    }

    private void InBothOrders(Action<Vault> check)
    {
        var second = Copied(Theirs);
        var mine = Copied(Mine);
        Merge(Mine, Theirs);
        Merge(second, mine);
        var first = Checked(Mine, check);
        Assert.Equal(first, Checked(second, check));

        Merge(Mine, second);
        Merge(Mine, Theirs);
        Assert.Equal(first, Checked(Mine, check));
    }

    private IReadOnlyList<string> Checked(string path, Action<Vault> check)
    {
        using var vault = Open(path);
        check(vault);
        return Shown(vault);
    }

    /// <summary>Every item, where it is and what it is to each project, in text two copies can be compared by.</summary>
    private static IReadOnlyList<string> Shown(Vault vault)
    {
        var memberships = ProjectMemberships.Read(vault);
        return
        [
            .. vault.ReadEntries().Select(entry => string.Create(
                CultureInfo.InvariantCulture,
                $"{entry.Path} {entry.Uuid} {string.Join(',', memberships.PlacesOf(entry.Uuid!).Select(place => $"{place.ProjectId}/{place.StageId}={place.Membership}").Order(StringComparer.Ordinal))}"))
                .Order(StringComparer.Ordinal),
        ];
    }

    private void Merge(string into, string from)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        using var vault = Open(into);
        var merged = vault.MergeConflictedCopy(Copied(from), save: true);
        Assert.True(merged.Outcome == VaultMergeSaveOutcome.Saved, merged.Reason);
    }

    private string Copied(string path)
    {
        var copy = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"copy-{++_copies}.kdbx"));
        File.Copy(path, copy);
        return copy;
    }

    private void Edit(string path, Action<Vault> edit)
    {
        _clock.Advance(TimeSpan.FromHours(1));
        using var vault = Open(path);
        edit(vault);
        vault.Save();
    }

    private Vault Open(string path) => ClaimedVault.Open(path, _password, _clock);

    private static EntryName Item(string title) => new("logins", title);

    private static string Uuid(Vault vault, string title) => vault.EntryUuid(Item(title))!;

    private static void Rename(Vault vault, string project, string renamed) =>
        Assert.True(ProjectRename.Preview(vault, project, renamed).TryApply(vault, out var problem), problem);

    private static void Add(Vault vault, string title, params string[] tags)
    {
        vault.AddEntry(new VaultEntry { GroupPath = "logins", Title = title, Password = "merge-sentinel" });

        foreach (var tag in tags)
        {
            vault.AddTag(Item(title), tag);
        }
    }

    private static void Write(Vault vault, string project, string field, string value) =>
        vault.WriteProjectRecord(ProjectRecords.Find(vault, project)!.Entry, project, new Dictionary<string, string>(StringComparer.Ordinal) { [field] = value });
}
