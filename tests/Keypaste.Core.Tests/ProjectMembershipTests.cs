using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What an item is to a project and its stages, for what agents may do: a member only while its tag and its hidden link agree, and a
/// question or refusals alone wherever another app, a copy or an old version left them apart.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectMembershipTests : IDisposable
{
    private const string _password = EnvStoreTests.MasterPassword;
    private static readonly EntryName _login = new("logins", "database");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-membership-").FullName;
    private readonly ManualClock _clock = new();
    private readonly string _item;
    private readonly string _shop;
    private readonly string _prod;

    public ProjectMembershipTests()
    {
        using var vault = ClaimedVault.Create(Path_, _password, _clock);
        Add(vault, "database", "env:shop:prod");
        Add(vault, "loose");
        vault.Save();

        _item = vault.EntryUuid(_login)!;
        var memberships = ProjectMemberships.Read(vault);
        _shop = Assert.Single(memberships.IdsOf("shop"));
        _prod = Assert.Single(memberships.StageIdsOf(_shop, "prod"));
    }

    private string Path_ => Path.Combine(_directory, "vault.kdbx");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void An_item_tagged_in_keypaste_is_a_member_of_its_stage_and_its_project_and_of_nothing_else()
    {
        using var vault = Open();
        var memberships = ProjectMemberships.Read(vault);

        Assert.Equal(StageMembership.Member, memberships.Of(_item, _shop, _prod));
        Assert.Equal(StageMembership.Member, memberships.Of(_item, _shop));
        Assert.Equal(StageMembership.NotIn, memberships.Of(_item, _shop, "aaaaaaaa"));
        Assert.Equal(StageMembership.NotIn, memberships.Of(_item, "aaaaaaaa"));
        Assert.Equal(StageMembership.NotIn, memberships.Of(Uuid(vault, "loose"), _shop));
        Assert.Equal([new ProjectItemPlace(_shop, _prod, "shop", "prod", StageMembership.Member)], memberships.PlacesOf(_item));
        Assert.True(memberships.Knows(_shop) && memberships.Knows(_prod));
        Assert.False(memberships.Knows("aaaaaaaa"));
    }

    [Fact]
    public void Taking_the_tag_off_in_keypaste_takes_the_item_out_and_putting_it_back_puts_it_in()
    {
        using var vault = Open();

        Assert.True(vault.RemoveTags(_login, ["env:shop:prod"]));
        Assert.Equal(StageMembership.NotIn, ProjectMemberships.Read(vault).Of(_item, _shop));

        Assert.True(vault.AddTag(_login, "env:shop:prod"));
        Assert.Equal(StageMembership.Member, ProjectMemberships.Read(vault).Of(_item, _shop, _prod));
    }

    [Fact]
    public void A_tag_another_app_moved_asks_in_the_new_project_and_leaves_refusals_on_the_old_one()
    {
        using (var vault = Open())
        {
            Add(vault, "other", "env:bank");
            vault.Save();
        }

        Elsewhere("database", entry => Retag(entry, "env:bank"));

        using var moved = Open();
        var memberships = ProjectMemberships.Read(moved);
        var bank = Assert.Single(memberships.IdsOf("bank"));
        Assert.Equal(StageMembership.Asks, memberships.Of(_item, bank));
        Assert.Equal(StageMembership.Left, memberships.Of(_item, _shop, _prod));
        Assert.Equal(StageMembership.Member, memberships.Of(Uuid(moved, "other"), bank));

        Assert.True(moved.ConfirmMemberships(_login));
        memberships = ProjectMemberships.Read(moved);
        Assert.Equal(StageMembership.Member, memberships.Of(_item, bank));
        Assert.Equal(StageMembership.NotIn, memberships.Of(_item, _shop));
        Assert.False(moved.ConfirmMemberships(_login));
    }

    [Fact]
    public void An_item_another_app_made_joins_a_project_that_has_members_and_asks_in_one_that_has_none()
    {
        ForeignEdit.InFile(Path_, _password, database => database.RootGroup.AddEntry(Made("made", "env:shop:prod"), true));

        using (var joined = Open())
        {
            Assert.Equal(StageMembership.Member, ProjectMemberships.Read(joined).Of(Uuid(joined, "made", ""), _shop, _prod));
            joined.RemoveTags(_login, ["env:shop:prod"]);
            joined.RemoveTags(new EntryName("", "made"), ["env:shop:prod"]);
            joined.Save();
        }

        ForeignEdit.InFile(Path_, _password, database => database.RootGroup.AddEntry(Made("late", "env:shop:prod"), true));

        using var asked = Open();
        Assert.Equal(StageMembership.Asks, ProjectMemberships.Read(asked).Of(Uuid(asked, "late", ""), _shop, _prod));
    }

    [Fact]
    public void A_link_another_app_wiped_asks_rather_than_joining_again()
    {
        Elsewhere("database", entry =>
        {
            foreach (var key in entry.CustomData.Select(item => item.Key).ToList())
            {
                entry.CustomData.Remove(key);
            }
        });

        using var vault = Open();
        Assert.Equal(StageMembership.Asks, ProjectMemberships.Read(vault).Of(_item, _shop, _prod));
    }

    [Fact]
    public void A_copy_another_app_made_asks_and_one_made_in_keypaste_is_left_with_refusals_alone()
    {
        ForeignEdit.InFile(Path_, _password, database =>
        {
            var original = database.RootGroup.GetEntries(true).Single(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == "database");
            var copy = original.CloneDeep();
            copy.SetUuid(new PwUuid(true), false);
            copy.History.Clear();
            copy.Strings.Set(PwDefs.TitleField, new ProtectedString(false, "copied"));
            original.ParentGroup.AddEntry(copy, true);
        });

        using var vault = Open();
        Assert.Equal(StageMembership.Asks, ProjectMemberships.Read(vault).Of(Uuid(vault, "copied"), _shop, _prod));

        Assert.Equal(OrganizeOutcome.Copied, vault.CloneEntry(_login, out var made, out _));
        Assert.Equal(StageMembership.Left, ProjectMemberships.Read(vault).Of(vault.EntryUuid(made!)!, _shop, _prod));
    }

    [Fact]
    public void An_old_version_put_back_asks_until_the_person_confirms_it()
    {
        using var vault = Open();
        vault.RemoveTags(_login, ["env:shop:prod"]);
        vault.AddTag(_login, "env:bank");
        Assert.True(vault.RestoreRevision(_login, 1));

        var memberships = ProjectMemberships.Read(vault);
        Assert.Equal(StageMembership.Asks, memberships.Of(_item, _shop, _prod));
        Assert.Equal(StageMembership.Left, memberships.Of(_item, Assert.Single(memberships.IdsOf("bank"))));

        vault.ConfirmMemberships(_login);
        Assert.Equal(StageMembership.Member, ProjectMemberships.Read(vault).Of(_item, _shop, _prod));
    }

    [Fact]
    public void A_project_without_an_id_answers_by_its_name_until_keypaste_first_writes_for_it()
    {
        ForeignEdit.InFile(Path_, _password, database => database.RootGroup.AddEntry(Made("made", "env:bank"), true));

        using var vault = Open();
        var made = Uuid(vault, "made", "");
        var memberships = ProjectMemberships.Read(vault);
        Assert.Empty(memberships.IdsOf("bank"));
        Assert.Equal(StageMembership.Member, memberships.OfNamed(made, "bank"));
        Assert.Equal(StageMembership.NotIn, memberships.OfNamed(_item, "bank"));

        Assert.True(ProjectRecords.Ensure(vault, "bank").Changed);
        memberships = ProjectMemberships.Read(vault);
        Assert.Equal(StageMembership.Member, memberships.Of(made, Assert.Single(memberships.IdsOf("bank"))));
    }

    [Fact]
    public void A_rename_in_keypaste_keeps_a_member_a_member_and_a_question_a_question()
    {
        using (var vault = Open())
        {
            Add(vault, "other", "env:bank");
            vault.Save();
        }

        Elsewhere("other", entry => Retag(entry, "env:shop:prod"));

        using var renamed = Open();
        Assert.True(ProjectRename.Preview(renamed, "shop", "store").TryApply(renamed, out var problem), problem);
        var memberships = ProjectMemberships.Read(renamed);
        Assert.Equal([_shop], memberships.IdsOf("store"));
        Assert.Equal(StageMembership.Member, memberships.Of(_item, _shop, _prod));
        Assert.Equal(StageMembership.Asks, memberships.Of(Uuid(renamed, "other"), _shop, _prod));

        Assert.True(StageRename.Preview(renamed, "store", "prod", "live").TryApply(renamed, out problem), problem);
        memberships = ProjectMemberships.Read(renamed);
        Assert.Equal([_prod], memberships.StageIdsOf(_shop, "live"));
        Assert.Equal(StageMembership.Member, memberships.Of(_item, _shop, _prod));
        Assert.Equal(StageMembership.Asks, memberships.Of(Uuid(renamed, "other"), _shop, _prod));
    }

    [Fact]
    public void A_name_taken_by_another_project_asks_where_a_tag_still_spells_the_old_one()
    {
        ForeignEdit.InFile(Path_, _password, database => database.RootGroup.AddEntry(Made("late", "env:shop:prod"), true));

        using var vault = Open();
        Assert.True(ProjectRename.Preview(vault, "shop", "store").TryApply(vault, out var problem), problem);
        vault.Save();
        Elsewhere("database", entry => Retag(entry, "env:shop:prod"));

        using var reopened = Open();
        Assert.Equal(StageMembership.NotIn, ProjectMemberships.Read(reopened).Of(Uuid(reopened, "loose"), _shop));
        reopened.AddTag(new EntryName("logins", "loose"), "env:shop:prod");
        var memberships = ProjectMemberships.Read(reopened);
        var taken = Assert.Single(memberships.IdsOf("shop"));
        Assert.NotEqual(_shop, taken);
        Assert.NotEqual(StageMembership.Member, memberships.Of(_item, _shop));
        Assert.NotEqual(StageMembership.Member, memberships.Of(_item, taken));
    }

    [Fact]
    public void Same_ids_are_one_project_and_an_earlier_id_leads_refusals_alone()
    {
        using var vault = Open();
        var record = ProjectRecords.Find(vault, "shop")!;
        Write(vault, record, "keypaste.same", $$"""[{"id":"sameshop","is":"{{_shop}}"},{"id":"sameprod","is":"{{_prod}}"}]""");
        Write(vault, record, "keypaste.earlier", $$"""[{"id":"oldshop2","is":"{{_shop}}"},{"id":"gonegone","is":""}]""");

        var memberships = ProjectMemberships.Read(vault);
        Assert.Equal(StageMembership.Member, memberships.Of(_item, "sameshop", "sameprod"));
        Assert.Equal(StageMembership.Asks, memberships.Of(_item, "oldshop2"));
        Assert.True(memberships.Knows("gonegone"));
        Assert.Equal(_shop, ProjectRecords.FindById(vault, "sameshop")!.Id);
        Assert.Equal(_shop, ProjectRecords.FindById(vault, "oldshop2")!.Id);
    }

    [Fact]
    public void A_deleted_project_has_no_members_and_its_name_starts_a_new_one()
    {
        using var vault = Open();
        Write(vault, ProjectRecords.Find(vault, "shop")!, "keypaste.earlier", $$"""[{"id":"{{_shop}}","is":""}]""");

        var memberships = ProjectMemberships.Read(vault);
        Assert.Equal(StageMembership.Asks, memberships.Of(_item, _shop));
        Assert.Empty(memberships.IdsOf("shop"));

        vault.AddTag(new EntryName("logins", "loose"), "env:shop:prod");
        memberships = ProjectMemberships.Read(vault);
        var made = Assert.Single(memberships.IdsOf("shop"));
        Assert.NotEqual(_shop, made);
        Assert.Equal(StageMembership.Member, memberships.Of(Uuid(vault, "loose"), made));
        Assert.NotEqual(StageMembership.Member, memberships.Of(_item, made));
        Assert.Equal(StageMembership.NotIn, memberships.Of(Uuid(vault, "loose"), _shop));
    }

    [Fact]
    public void Two_projects_of_one_name_keep_their_own_members_and_a_new_item_asks_in_both()
    {
        using var vault = Open();
        vault.WriteProjectRecord(null, "shop", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["keypaste.project"] = "twinshop",
            ["keypaste.name"] = "shop",
            ["keypaste.stages"] = """[{"id":"twinprod","name":"prod"}]""",
        });
        vault.AddTag(new EntryName("logins", "loose"), "env:shop:prod");

        var memberships = ProjectMemberships.Read(vault);
        Assert.Equal(2, memberships.IdsOf("shop").Count);
        Assert.Equal(StageMembership.Member, memberships.Of(_item, _shop, _prod));
        Assert.Equal(StageMembership.Asks, memberships.Of(_item, "twinshop", "twinprod"));
        Assert.Equal(StageMembership.Asks, memberships.Of(Uuid(vault, "loose"), _shop));
        Assert.Equal(StageMembership.Asks, memberships.Of(Uuid(vault, "loose"), "twinshop"));

        vault.ConfirmMemberships(new EntryName("logins", "loose"), "twinshop");
        memberships = ProjectMemberships.Read(vault);
        Assert.Equal(StageMembership.Member, memberships.Of(Uuid(vault, "loose"), "twinshop", "twinprod"));
        Assert.NotEqual(StageMembership.Member, memberships.Of(Uuid(vault, "loose"), _shop));
    }

    [Theory]
    [InlineData("not json", 0)]
    [InlineData("[]", 0)]
    [InlineData("""{"item":"x","n":2,"in":[{"project":"NO","stage":"m4tq8vze"},{"project":"k3x9p2qa","stage":"m4tq8vze","tag":"env:shop","state":"later"}]}""", 1)]
    public void A_stored_form_keypaste_cannot_read_gives_no_membership(string stored, int links)
    {
        var read = ItemIdentity.Read(stored)!;
        Assert.Equal(links, read.Links.Count);
        Assert.DoesNotContain(read.Links, link => link.State == LinkState.Member);
        Assert.True(new IdentifiedItem("AB", ["env:shop"], read).IsUnclear);
    }

    [Fact]
    public void Calculated_ids_never_change()
    {
        // Worked out apart from keypaste, from the form docs/kdbx.md gives.
        Assert.Equal("cf7ymxzr", ProjectIds.Calculated("00112233445566778899AABBCCDDEEFF", "ffeeddccbbaa99887766554433221100", "shop"));
        Assert.Equal("3i568xvd", ProjectIds.CalculatedStage("cf7ymxzr", "prod"));
    }

    private Vault Open() => ClaimedVault.Open(Path_, _password, _clock);

    private void Elsewhere(string title, Action<PwEntry> edit)
    {
        _clock.Advance(TimeSpan.FromHours(1));
        ForeignEdit.Apply(Path_, _password, title, _clock.GetUtcNow().UtcDateTime, edit);
    }

    private static void Retag(PwEntry entry, params string[] tags) => entry.Tags = [.. tags];

    private static PwEntry Made(string title, string tag)
    {
        PwEntry entry = new(true, true);
        entry.Strings.Set(PwDefs.TitleField, new ProtectedString(false, title));
        entry.AddTag(tag);
        return entry;
    }

    private static void Add(Vault vault, string title, params string[] tags)
    {
        vault.AddEntry(new VaultEntry { GroupPath = "logins", Title = title, Password = "membership-sentinel" });

        foreach (var tag in tags)
        {
            vault.AddTag(new EntryName("logins", title), tag);
        }
    }

    private static string Uuid(Vault vault, string title, string group = "logins") => vault.EntryUuid(new EntryName(group, title))!;

    private static void Write(Vault vault, ProjectRecord record, string field, string value) =>
        vault.WriteProjectRecord(record.Entry, record.Name, new Dictionary<string, string>(StringComparer.Ordinal) { [field] = value });
}
