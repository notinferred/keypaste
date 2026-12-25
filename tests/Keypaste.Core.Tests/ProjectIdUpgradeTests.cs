using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What the upgrade works out for an earlier format's projects: the IDs every copy agrees on, and what stays refused where a copy missed a change.</summary>
[Trait("Level", "Unit")]
public sealed class ProjectIdUpgradeTests
{
    private const string _root = "00112233445566778899AABBCCDDEEFF";

    [Fact]
    public void Copies_upgraded_apart_give_each_project_and_stage_the_same_ids()
    {
        var mine = Plan([], Item("AA", 1, "env:shop:prod"), Item("BB", 2, "env:shop"));
        var theirs = Plan([], Item("BB", 2, "env:shop"), Item("AA", 1, "env:shop:prod"), Item("CC", 9, "env:shop:beta"));

        var one = Assert.Single(mine.Records);
        var other = Assert.Single(theirs.Records);
        Assert.Equal(ProjectIds.Calculated(_root, "AA", "shop"), one.Id);
        Assert.Equal(one.Id, other.Id);
        Assert.Equal(["beta", "dev", "prod"], other.Stages.Select(stage => stage.Name));
        Assert.Subset(other.Stages.ToHashSet(), one.Stages.ToHashSet());
        Assert.All(mine.Links.Values, links => Assert.Equal(LinkState.Member, Assert.Single(links.Links).State));
    }

    [Fact]
    public void An_id_a_record_already_gave_stays_and_the_calculated_one_leads_to_it()
    {
        ProjectRecord[] records =
        [
            new("randomaa", "shop", [new("stageaaa", "prod")], []) { Entry = Guid.NewGuid() },
            new("randombb", "shop", [new("stagebbb", "prod")], []) { Entry = Guid.NewGuid() },
        ];
        var plan = Plan(records, Item("AA", 1, "env:shop:prod"));

        var written = Assert.Single(plan.Records);
        Assert.Equal("randomaa", written.Id);
        var link = Assert.Single(plan.Links["AA"].Links);
        Assert.Equal(("randomaa", "stageaaa"), (link.Project, link.Stage));

        ProjectMemberships memberships = new([written, records[1]], () => [Item("AA", 1, "env:shop:prod") with { Identity = plan.Links["AA"] }]);
        var calculated = ProjectIds.Calculated(_root, "AA", "shop");
        Assert.Equal(StageMembership.Member, memberships.Of("AA", calculated, ProjectIds.CalculatedStage(calculated, "prod")));
        Assert.Equal(StageMembership.Member, memberships.Of("AA", "randombb", "stagebbb"));
    }

    [Fact]
    public void A_project_renamed_before_the_upgrade_keeps_refusals_from_a_copy_that_missed_it_and_no_yes()
    {
        var before = Assert.Single(Plan([], Item("AA", 1, "env:shop:prod")).Records);
        var renamed = Item("AA", 1, "env:store:live") with { EarlierNamed = [new ProjectMembership("shop", "prod")], HasHistory = true };
        var plan = Plan([], renamed);

        var written = Assert.Single(plan.Records);
        Assert.NotEqual(before.Id, written.Id);
        ProjectMemberships memberships = new(plan.Records, () => [renamed with { Identity = plan.Links["AA"] }]);
        Assert.Equal(StageMembership.Asks, memberships.Of("AA", before.Id, Assert.Single(before.Stages).Id));
        Assert.Equal(StageMembership.Member, memberships.Of("AA", written.Id));
    }

    [Fact]
    public void An_earlier_name_another_project_goes_by_now_leads_only_to_that_project()
    {
        var plan = Plan([], Item("AA", 1, "env:shop"), Item("BB", 2, "env:store") with { EarlierNamed = [new ProjectMembership("shop", "dev")], HasHistory = true });
        var shop = plan.Records.Single(record => record.Name == "shop");
        ProjectMemberships memberships = new(plan.Records, () => []);

        Assert.Equal([shop.Id], memberships.IdsOf("shop"));
        Assert.DoesNotContain(plan.Records.SelectMany(record => record.Earlier), alias => alias.Id == shop.Id);
    }

    [Fact]
    public void A_project_left_only_in_the_Trash_is_deleted_and_its_items_are_linked_as_left()
    {
        var plan = Plan([new("randomaa", "gone", [], [])], Item("AA", 1, "env:shop") with { InTrash = true });
        ProjectMemberships memberships = new(plan.Records, () => []);

        Assert.Empty(memberships.IdsOf("shop"));
        Assert.Empty(memberships.IdsOf("gone"));
        Assert.True(memberships.Knows("randomaa"));
        Assert.Equal(LinkState.Left, Assert.Single(plan.Links["AA"].Links).State);
    }

    [Fact]
    public void A_vault_that_holds_links_is_left_as_it_is()
    {
        var plan = Plan([new("randomaa", "gone", [], [])], Item("AA", 1, "env:shop") with { Identity = new ItemIdentity("AA", 3, []) });

        Assert.Empty(plan.Records);
        Assert.Empty(plan.Links);
    }

    [Fact]
    public void A_restored_project_takes_a_new_id_that_references_and_refusals_follow_and_a_yes_does_not()
    {
        ProjectRecord deleted = new("oldshop2", "shop", [new("oldprod2", "prod")], []) { Earlier = [new("oldshop2", "")] };
        ProjectRecord restored = new("newshop2", "shop", [new("newprod2", "prod")], []) { Earlier = [new("oldshop2", "newshop2"), new("oldprod2", "newprod2")] };
        ProjectMemberships memberships = new([deleted, restored], () => [Item("AA", 1, "env:shop:prod") with { Identity = new ItemIdentity("AA", 2, [new ItemLink("newshop2", "newprod2", "env:shop:prod", LinkState.Member)]) }]);

        Assert.Equal(["newshop2"], memberships.IdsOf("shop"));
        Assert.Equal(StageMembership.Member, memberships.Of("AA", "newshop2", "newprod2"));
        Assert.Equal(StageMembership.Asks, memberships.Of("AA", "oldshop2", "oldprod2"));
        Assert.Equal(StageMembership.Asks, memberships.Of("AA", "oldshop2"));
    }

    private static ProjectIdPlan Plan(IReadOnlyList<ProjectRecord> records, params IdentifiedItem[] items) =>
        ProjectIdUpgrade.Plan(records, new ProjectIdSeeds(_root, items), items);

    private static IdentifiedItem Item(string uuid, int second, params string[] tags) =>
        new(uuid, tags, null) { Created = new DateTime(2026, 1, 1, 0, 0, second, DateTimeKind.Utc) };
}
