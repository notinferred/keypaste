using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>An agent's Scope page over the real engine: each switch says what is found, and a press changes just that.</summary>
[Trait("Level", "Integration")]
public sealed class AgentScopeViewModelTests
{
    private static readonly Who _claude = Who.Agent(AgentsSample.Claude);
    private static readonly Who _cursor = Who.Agent("cursor");

    [Fact]
    public void What_a_pattern_shows_can_be_taken_out_of_an_agents_scope()
    {
        using var on = new AgentsSample().WithThree().Holding(ItemKind.Login, "Work", "one.example");
        on.Access.Keep(on.Current.With(new SightSentence("none", _cursor, AccessPlace.Everywhere, Sight.Unlisted)));
        on.Access.Keep(on.Current.With(new SightSentence("pattern", _cursor, new AccessPlace { Vault = on.Current.Vault, Pattern = "Work/*" }, Sight.Shown)));
        using var screen = Screen(on);
        screen.OpenAgent("cursor");

        var row = Assert.Single(screen.Page!.Scope.Picked);
        Assert.Contains("Work/*", row.Name, StringComparison.Ordinal);
        Assert.Contains(ItemKind.Login, Found(on, _cursor));
        row.TakeOutCommand.Execute(null);
        Assert.Empty(screen.Page.Scope.Picked);
        Assert.Empty(Found(on, _cursor));
    }

    [Fact]
    public void Reading_the_same_patterns_in_another_order_keeps_one_row_for_each()
    {
        using var on = new AgentsSample().WithThree().Holding(ItemKind.Login, "Work", "one.example").Holding(ItemKind.SecureNote, "Home", "two.example");
        var first = new SightSentence("work", _cursor, new AccessPlace { Vault = on.Current.Vault, Pattern = "Work/*" }, Sight.Shown);
        var second = new SightSentence("home", _cursor, new AccessPlace { Vault = on.Current.Vault, Pattern = "Home/*" }, Sight.Shown);
        var before = on.Current.Sentences;
        on.Access.Keep(before with { Seen = [.. before.Seen, first, second] });
        using var screen = Screen(on);
        screen.OpenAgent("cursor");
        var scope = screen.Page!.Scope;
        Assert.Equal(["Work/*", "Home/*"], scope.Picked.Select(row => row.Name));

        on.Access.Keep(before with { Seen = [.. before.Seen, second, first] });
        scope.Fill(_cursor, "Cursor", isBesideAll: true);
        Assert.Equal(["Home/*", "Work/*"], scope.Picked.Select(row => row.Name));
        scope.Picked[0].TakeOutCommand.Execute(null);
        Assert.Equal("Work/*", Assert.Single(scope.Picked).Name);
        Assert.Equal([ItemKind.Login], Found(on, _cursor));
    }

    [Fact]
    public void A_new_agent_finds_all_projects_and_nothing_else()
    {
        using var on = new AgentsSample("shopfront", "mobile-api").WithClaude();
        using var screen = Screen(on);
        var scope = screen.Page!.Scope;
        Assert.True(screen.Page.Tabs.ShowsScope);
        Assert.Equal(["Everything", "Projects", "Logins", "Notes", "Cards", "Other items", "Private keys and passkeys", "Read values"], All(scope).Select(row => row.Name));
        Assert.Equal([false, true, false, false, false, false, false, false], All(scope).Select(row => row.IsOn));
        Assert.Equal(("All", "Every project’s name, environments and keys"), (scope.Kinds[0].Count, scope.Kinds[0].About));
        Assert.Equal("All 4 items, and what you add later", scope.Everything[0].About);
        Assert.False(scope.HasPicked);
    }

    [Theory]
    [InlineData("Logins", ItemKind.Login)]
    [InlineData("Notes", ItemKind.SecureNote)]
    [InlineData("Cards", ItemKind.Card)]
    [InlineData("Other items", ItemKind.Database)]
    public void A_switch_turns_its_kind_on_and_off_and_no_other(string name, ItemKind kind)
    {
        using var on = new AgentsSample().WithClaude();
        on.Holding(ItemKind.Login, string.Empty, "a login").Holding(ItemKind.SecureNote, string.Empty, "a note").Holding(ItemKind.Card, string.Empty, "a card").Holding(ItemKind.Database, string.Empty, "a database");
        using var screen = Screen(on);
        var row = All(screen.Page!.Scope).Single(each => each.Name == name);

        row.AskToTurnCommand.Execute(null);
        Assert.True(row.IsOn);
        Assert.Equal(["Projects", name], All(screen.Page.Scope).Where(each => each.IsOn == true).Select(each => each.Name));
        Assert.Equal([kind], Found(on, _claude));

        row.AskToTurnCommand.Execute(null);
        Assert.False(row.IsOn);
        Assert.Empty(Found(on, _claude));
    }

    [Fact]
    public void Everything_turns_every_switch_on_but_reading_and_off_leaves_only_what_is_picked()
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);
        var scope = screen.Page!.Scope;
        scope.Everything[0].AskToTurnCommand.Execute(null);
        Assert.Equal([true, true, true, true, true, true, true, false], All(scope).Select(row => row.IsOn));
        scope.Kinds[1].AskToTurnCommand.Execute(null);
        Assert.Equal([false, true, false, true, true, true, true, false], All(scope).Select(row => row.IsOn));
        scope.Everything[0].AskToTurnCommand.Execute(null);
        scope.Everything[0].AskToTurnCommand.Execute(null);
        Assert.DoesNotContain(All(scope), row => row.IsOn != false);
    }

    [Fact]
    public void Read_values_is_a_switch_of_its_own()
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);
        var read = screen.Page!.Scope.Values[0];
        read.AskToTurnCommand.Execute(null);
        Assert.True(read.IsOn);
        Assert.True(on.Current.Reads(_claude).IsOn);
        Assert.False(on.Current.HasOwnScope(_claude));
    }

    [Fact]
    public void Unticking_all_projects_leaves_each_ticked_so_one_can_be_left_out()
    {
        using var on = new AgentsSample("shopfront", "mobile-api").WithClaude();
        using var screen = Screen(on);
        var projects = screen.Page!.Scope.Kinds[0];
        var list = projects.List!;
        Assert.Equal(["All projects", AgentsSample.Services, "mobile-api", "shopfront"], list.Select(row => row.Name));
        Assert.Equal("All projects, New ones included", list[0].Spoken);
        Assert.Equal([Strings.Ticked, Strings.TickedWithItsPlace, Strings.TickedWithItsPlace, Strings.TickedWithItsPlace], list.Select(row => row.Status));
        list[2].Toggle();
        Assert.Equal("All", projects.Count);

        var rows = list.ToList();
        list[0].Toggle();
        Assert.Equal(["Not ticked", "Ticked", "Ticked", "Ticked"], list.Select(row => row.Status));
        list[2].Toggle();
        Assert.Equal(("2 of 3", "2 projects’ names, environments and keys", true), (projects.Count, projects.About, projects.IsOn));
        Assert.Equal(rows, list);
        list[0].Toggle();
        Assert.Equal("All", projects.Count);
        projects.AskToTurnCommand.Execute(null);
        Assert.Equal(("0 of 3", false), (projects.Count, projects.IsOn));
    }

    [Fact]
    public void A_folder_and_an_item_are_picked_from_a_sheet_that_asks_for_no_answer_and_removed_from_their_rows()
    {
        using var on = new AgentsSample().WithClaude();
        on.Holding(ItemKind.Login, "Host", "one.example", "two.example").Holding(ItemKind.SecureNote, string.Empty, "release notes");
        using var screen = Screen(on);
        var scope = screen.Page!.Scope;
        scope.AddPickCommand.Execute(null);
        var sheet = screen.AddPlaces!;
        Assert.Equal(("Add a folder or item", false), (sheet.Title, sheet.HasAnswer));
        Assert.DoesNotContain(sheet.Rows, row => row.Name == Strings.Projects);
        sheet.Rows.Single(row => row.Name == "Host").Toggle();
        sheet.Rows.Single(row => row.Name == "release notes").Toggle();
        sheet.AddCommand.Execute(null);

        Assert.Null(screen.Sheet);
        Assert.Equal([("Host", "Folder, 2 items", "folder"), ("release notes", "Note", "file-text")], scope.Picked.Select(row => (row.Name, row.About, row.Icon)));
        Assert.Equal([ItemKind.Login, ItemKind.SecureNote], Found(on, _claude));
        Assert.Equal([false, true, false, false, false, false, false, false], All(scope).Select(row => row.IsOn));

        scope.AddPickCommand.Execute(null);
        Assert.DoesNotContain(screen.AddPlaces!.Rows, row => row.Name is "Host" or "release notes");
        screen.AddPlaces.CloseCommand.Execute(null);

        var item = scope.Picked[1];
        scope.Picked[0].TakeOutCommand.Execute(null);
        Assert.Same(item, Assert.Single(scope.Picked));
        item.TakeOutCommand.Execute(null);
        Assert.False(scope.HasPicked);
        Assert.Empty(Found(on, _claude));
    }

    [Fact]
    public void Beside_others_a_scope_is_one_agents_own_as_a_whole_or_follows_all_agents()
    {
        using var on = new AgentsSample().WithThree();
        on.Holding(ItemKind.Login, string.Empty, "one.example").Scope(Who.AllAgents, page => page.Turn(ScopeKind.Logins, isOn: true));
        using var screen = Screen(on);
        Assert.True(screen.Page!.Scope.ShowsRows);
        Assert.False(screen.Page.Scope.CanFollowAll);

        screen.OpenAgent("cursor");
        var scope = screen.Page.Scope;
        Assert.Equal((true, false, "Only for Cursor"), (scope.FollowsAll, scope.ShowsRows, scope.OwnHeading));

        // It starts as what it found until then, and from there on goes its own way.
        scope.AddOverrideCommand.Execute(null);
        Assert.Equal((false, true, true), (scope.FollowsAll, scope.ShowsRows, scope.CanFollowAll));
        Assert.Equal(["Projects", "Logins"], All(scope).Where(row => row.IsOn == true).Select(row => row.Name));
        Assert.Equal(1, screen.Agents.Single(row => row.Agent.Name == "cursor").Overrides);
        on.Scope(Who.AllAgents, page => page.Turn(ScopeKind.Logins, isOn: false));
        Assert.Equal([ItemKind.Login], Found(on, _cursor));
        Assert.Empty(Found(on, _claude));

        scope.FollowAllCommand.Execute(null);
        Assert.True(scope.FollowsAll);
        Assert.Empty(Found(on, _cursor));
        Assert.Equal(0, screen.Agents.Single(row => row.Agent.Name == "cursor").Overrides);
        scope.ShowAllCommand.Execute(null);
        Assert.True(screen.ShowsAll);
    }

    /// <summary>Reading is set for one agent without a scope of its own, and goes by all agents' again by itself.</summary>
    [Fact]
    public void Beside_others_reading_is_an_agents_own_apart_from_what_it_finds()
    {
        using var on = new AgentsSample().WithThree();
        using var screen = Screen(on);
        screen.OpenAgent("cursor");
        var scope = screen.Page!.Scope;
        Assert.Equal((true, false, false), (scope.FollowsReading, scope.ShowsReading, scope.CanFollowReading));
        scope.AddReadingOverrideCommand.Execute(null);
        Assert.Equal((true, true, true), (scope.FollowsAll, scope.ShowsReading, scope.CanFollowReading));
        scope.Values[0].AskToTurnCommand.Execute(null);
        Assert.Equal((true, false), (on.Current.Reads(_cursor).IsOn, on.Current.Reads(_claude).IsOn));
        Assert.True(scope.FollowsAll);
        scope.FollowAllReadingCommand.Execute(null);
        Assert.True(scope.FollowsReading);
        Assert.False(on.Current.Reads(_cursor).IsOn);
    }

    [Fact]
    public void Following_the_shared_reading_setting_leaves_the_only_agents_own_scope_in_place()
    {
        using var on = new AgentsSample().WithClaude();
        on.Scope(Who.AllAgents, page => page.Turn(ScopeKind.ReadValues, isOn: true));
        on.Scope(_claude, page => page.Turn(ScopeKind.Logins, isOn: true));
        using var screen = Screen(on);
        var scope = screen.Page!.Scope;
        Assert.True(scope.CanFollowAll);
        Assert.False(scope.CanFollowReading);
        scope.Values[0].AskToTurnCommand.Execute(null);
        Assert.True(scope.CanFollowReading);
        Assert.False(on.Current.Reads(_claude).IsOn);

        scope.FollowAllReadingCommand.Execute(null);

        Assert.True(on.Current.Reads(_claude).IsOn);
        Assert.False(scope.CanFollowReading);
        Assert.True(scope.CanFollowAll);
        Assert.True(scope.Kinds[1].IsOn);
    }

    [Fact]
    public void A_never_on_everything_is_said_over_the_switches_with_the_way_to_it()
    {
        using var on = new AgentsSample().WithClaude().Keep(_claude, "dev", AccessRule.Block);
        using var screen = Screen(on);
        Assert.False(screen.Page!.Scope.IsAllNever);
        on.Answer(_claude, AccessNodeKind.Everything, AccessRule.Block);
        Assert.True(screen.Page.Scope.IsAllNever);
        screen.Page.Scope.ShowAccessCommand.Execute(null);
        Assert.True(screen.Tabs.ShowsAccess);
        on.Keep(_claude, "dev", AccessRule.Allow);
        screen.Tabs.Chosen = AgentTab.Scope;
        Assert.False(screen.Page.Scope.IsAllNever);
    }

    [Fact]
    public void A_change_that_isnt_kept_says_why_and_leaves_the_switch()
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);
        on.SaveProblem = "The vault is read only.";
        screen.Page!.Scope.Kinds[1].AskToTurnCommand.Execute(null);
        Assert.Equal("The vault is read only.", screen.Problem);
        Assert.False(screen.Page.Scope.Kinds[1].IsOn);
    }

    /// <summary>The page in view stays as the person moves between agents, also where none is left for a while.</summary>
    [Fact]
    public void The_page_in_view_stays_between_agents()
    {
        using var on = new AgentsSample().WithThree();
        using var screen = Screen(on);
        screen.Tabs.Chosen = AgentTab.Access;
        screen.OpenAgent("cursor");
        Assert.True(screen.Page!.Tabs.ShowsAccess);
        Assert.Equal("Follows All agents", screen.Page.Access.RestWords);
        screen.Tabs.Chosen = AgentTab.Scope;
        screen.ShowAllCommand.Execute(null);
        Assert.True(screen.Page.Tabs.ShowsScope);
        Assert.True(screen.Page.Scope.Kinds[0].IsOn);
    }

    /// <summary>What an agent finds outside projects by a word in every title, which is what the switches say.</summary>
    private static List<ItemKind> Found(AgentsSample on, Who who) =>
        [.. on.Contents.Items.Where(item => item.Projects.Count == 0 && on.Current.Request(who, AccessActions.Commands, item.Id, RequestSubject.OfField("password"), new RuledType(FieldType.Secret), null) is { } asked && asked.Sees(AgentsSample.Now).Sight == Sight.Shown).Select(item => item.Kind).Distinct().Order()];

    private static List<ScopeRow> All(AgentScopeViewModel scope) => [.. scope.Everything, .. scope.Kinds, .. scope.Values];

    private static AgentsViewModel Screen(AgentsSample on) => new(on, on, null, on.Clock, () => { });
}
