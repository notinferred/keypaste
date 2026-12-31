using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>An agent's Access page over the real engine: what a row says is what a request there gets, and what is chosen on it changes just that.</summary>
[Trait("Level", "Integration")]
public sealed class AgentAccessViewModelTests
{
    private const string _still = "Still asks, because you chose Asks there:";

    private static readonly Who _claude = Who.Agent(AgentsSample.Claude);
    private static readonly Who _cursor = Who.Agent("cursor");

    [Fact]
    public void Of_one_agent_the_page_holds_the_whole_tree_and_what_else_it_may_do()
    {
        using var on = new AgentsSample("shopfront").WithClaude().WithDeeds();
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        Assert.Equal(["Everything: Asks"], Spoken(access.Everything));
        Assert.Equal(["All projects: Asks", "Production, in every project: Asks", "keypaste-services: Asks", "shopfront: Asks"], Spoken(access.Projects));
        Assert.False(access.HasOutside);
        Assert.Equal(["Values in one request: Up to 4", UseText.WithParts("Add and change items: Asks", show: false)], Spoken(access.Also));
        Assert.True(access.ShowsToday);
        Assert.Equal(["2 min ago", "8 min ago", "9:38"], access.Today.Select(row => row.When));
    }

    [Fact]
    public void A_project_opens_to_its_environments_and_a_kind_to_its_folders_and_items()
    {
        using var on = new AgentsSample().WithClaude();
        on.Holding(ItemKind.Login, "Host", "northwind.dev").Holding(ItemKind.Login, string.Empty, "loose.example").Scope(_claude, page => page.Turn(ScopeKind.Logins, isOn: true));
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        var project = Row(access.Projects, "keypaste-services");
        project.TurnCommand.Execute(null);
        Assert.True(project.IsOpen);
        Assert.Equal(["All projects", "Production, in every project", "keypaste-services", "keypaste-services dev", "keypaste-services prod"], access.Projects.Select(row => row.FullName));
        Assert.Equal([0, 1, 0, 2, 2], access.Projects.Select(row => row.Level));

        Row(access.Outside, "Logins").TurnCommand.Execute(null);
        Row(access.Outside, "Logins Host").TurnCommand.Execute(null);
        Assert.Equal([("Logins", "globe", 0), ("Host", "folder", 1), ("northwind.dev", "globe", 3), ("loose.example", "globe", 2)], access.Outside.Select(row => (Word.Join(row.Name), row.Icon!, row.Level)));
        project.TurnCommand.Execute(null);
        Assert.Equal(3, access.Projects.Count);
    }

    [Fact]
    public void An_answer_chosen_on_a_row_is_what_a_request_gets_then_and_no_other_changes()
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        Row(access.Projects, "keypaste-services").TurnCommand.Execute(null);
        var row = Row(access.Projects, "keypaste-services dev");
        Assert.Equal("Until you change it", Choice(row, "Without asking").Under);

        Choose(row, "Without asking");
        Assert.Same(row, Row(access.Projects, "keypaste-services dev"));
        Assert.Equal("keypaste-services dev: Without asking", row.Spoken);
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Decide(on, _claude, "dev"), Decide(on, _claude, "prod")));
        Assert.Equal(["Some ask", "Some ask", "Asks", "Some ask", "Without asking", "Asks", "Asks"], access.Everything.Concat(access.Projects).Select(each => each.Value));
        Assert.Equal((true, true, false), (access.Everything[0].Signs.IsFree, access.Everything[0].Signs.IsAsk, access.Everything[0].Signs.IsNo));
        // The only agent's page holds what all agents follow, one connected later too.
        Assert.Equal(AccessRule.Allow, Decide(on, _cursor, "dev"));

        Assert.Equal(["Until keypaste locks", "Until 18:00 today", "Until you change it"], row.Choices.Where(choice => choice.Label.StartsWith("Until", StringComparison.Ordinal)).Select(choice => choice.Label));
        Assert.True(Choice(row, "Until you change it").IsChosen);
        Choose(row, "Until keypaste locks");
        Assert.Equal("keypaste-services dev: Without asking, until lock", row.Spoken);
        Choose(row, "Never");
        Assert.Equal((AccessRule.Block, "Some never"), (Decide(on, _claude, "dev"), access.Everything[0].Value));
        Choose(row, "Asks");
        Assert.Equal(AccessRule.Ask, Decide(on, _claude, "dev"));
    }

    [Fact]
    public void Different_ends_in_two_environments_give_their_project_no_end()
    {
        using var on = new AgentsSample().WithClaude().Keep(_claude, "dev", AccessRule.Allow, AccessEnd.AtLock).Keep(_claude, "prod", AccessRule.Allow);
        using var screen = Screen(on);
        var projects = screen.Page!.Access.Projects;
        var project = Row(projects, "keypaste-services");
        project.TurnCommand.Execute(null);

        Assert.Equal("keypaste-services: Without asking", project.Spoken);
        Assert.Equal("until lock", Row(projects, "keypaste-services dev").Until);
        Assert.Empty(Row(projects, "keypaste-services prod").Until);
    }

    [Fact]
    public void A_project_and_its_menu_show_its_own_end_even_when_an_environment_ends_first()
    {
        using var on = new AgentsSample().WithClaude().Keep(_claude, "dev", AccessRule.Allow, AccessEnd.At(AgentsSample.Now.AddHours(1)));
        using var screen = Screen(on);
        var project = Row(screen.Page!.Access.Projects, "keypaste-services");
        Choose(project, "Without asking");
        Assert.Empty(project.Until);
        Assert.True(Choice(project, "Until you change it").IsChosen);

        Choose(project, "Until keypaste locks");
        Assert.Equal("until lock", project.Until);
        Assert.True(Choice(project, "Until keypaste locks").IsChosen);
    }

    [Fact]
    public void Choosing_an_environments_end_on_its_project_applies_it_to_the_project_too()
    {
        using var on = new AgentsSample().WithClaude().Keep(_claude, "dev", AccessRule.Allow, AccessEnd.AtLock);
        using var screen = Screen(on);
        var project = Row(screen.Page!.Access.Projects, "keypaste-services");
        Choose(project, "Without asking");
        Choose(project, "Until keypaste locks");

        var saved = Assert.Single(on.Current.Sentences.Access, sentence => sentence.Who == _claude && sentence.Place.Project is not null && sentence.Place.Stage is null);
        Assert.Equal(AccessEnd.AtLock, saved.End);
        on.SaveProblem = "The vault is read only.";
        Choose(project, "Until keypaste locks");
        Assert.False(screen.HasProblem);
        Choose(project, "Until you change it");
        Assert.Equal(on.SaveProblem, screen.Problem);
        Assert.True(Choice(project, "Until keypaste locks").IsChosen);
    }

    [Fact]
    public void An_answer_for_every_vault_keeps_its_own_end_when_it_sets_aside_a_narrower_ask()
    {
        using var on = new AgentsSample().WithClaude().Keep(Who.AllAgents, "dev", AccessRule.Allow, AccessEnd.At(AgentsSample.Now.AddHours(1))).Keep(Who.AllAgents, "prod", AccessRule.Ask);
        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Commands, AccessPlace.Everywhere, null, AccessRule.Allow) { End = AccessEnd.AtLock }));
        using var screen = Screen(on);
        var everything = screen.Page!.Access.Everything[0];

        Assert.Equal("until lock", everything.Until);
        Assert.True(Choice(everything, "Until keypaste locks").IsChosen);
        Choose(everything, "Stop asking there too");
        Assert.Equal("until lock", everything.Until);
        Assert.Equal(AccessRule.Allow, Decide(on, _claude, "prod"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Choosing_the_checked_end_keeps_the_ask_set_aside_and_the_one_added_later(bool forAll)
    {
        using var on = forAll ? new AgentsSample("shopfront").WithThree() : new AgentsSample("shopfront").WithClaude();
        on.Keep(forAll ? Who.AllAgents : _claude, "prod", AccessRule.Ask);
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        var everything = access.Everything[0];
        Choose(everything, "Without asking");
        Choose(everything, "Stop asking there too");
        Choose(Row(access.Projects, "shopfront"), "Asks");
        Assert.True(Choice(everything, "Until you change it").IsChosen);
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Decide(on, _claude, "prod"), Decide(on, _claude, "dev", "shopfront")));
        var before = on.Current.Sentences;

        Choose(everything, "Until you change it");

        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Decide(on, _claude, "prod"), Decide(on, _claude, "dev", "shopfront")));
        Assert.Same(before, on.Current.Sentences);
    }

    [Fact]
    public void A_wide_yes_names_the_asks_it_leaves_and_one_press_stops_them_too()
    {
        using var on = new AgentsSample("shopfront").WithClaude().Keep(_claude, "prod", AccessRule.Ask);
        using var screen = Screen(on);
        var everything = screen.Page!.Access.Everything[0];
        var menu = everything.Choices;
        Assert.Equal(("Everything Claude Code can see, prod included, and what you add later", "prod included"), (menu[0].Label, menu[0].Strong));
        Assert.Equal($"{_still}\nkeypaste-services prod", menu[^2].Label);
        Assert.Equal(("Stop asking there too", "keypaste-services prod"), (menu[^1].Label, menu[^1].Help));

        Choose(everything, "Without asking");
        Assert.Equal((AccessRule.Allow, AccessRule.Ask, "Some ask"), (Decide(on, _claude, "dev"), Decide(on, _claude, "prod"), everything.Value));
        Assert.Equal("Without asking", everything.Choices.First(choice => choice.IsChosen).Label);

        Choose(everything, "Stop asking there too");
        Assert.Equal((AccessRule.Allow, "Without asking"), (Decide(on, _claude, "prod"), everything.Value));
        Assert.DoesNotContain(everything.Choices, choice => choice.Label.StartsWith(_still, StringComparison.Ordinal));
        Assert.StartsWith("What’s off in Scope stays off", everything.Choices[^3].Label, StringComparison.Ordinal);
        Assert.Equal(AgentSettingChoice.Rule, everything.Choices[^2]);
        Assert.Equal(Strings.Remove, everything.Choices[^1].Label);

        // Another end leaves it unasked there, and the ask that was set aside is chosen again on its own row.
        Choose(everything, "Until keypaste locks");
        Assert.Equal((AccessRule.Allow, "until lock"), (Decide(on, _claude, "prod"), everything.Until));
        var projects = screen.Page.Access.Projects;
        Row(projects, "keypaste-services").TurnCommand.Execute(null);
        var prod = Row(projects, "keypaste-services prod");
        Assert.Equal("Without asking", prod.Value);
        Assert.Equal("Without asking", prod.Choices.Single(choice => choice.IsChosen).Label);
        Choose(prod, "Asks");
        Assert.Equal((AccessRule.Ask, "Some ask"), (Decide(on, _claude, "prod"), everything.Value));
    }

    /// <summary>What is set for something the agent can't find now, and for reading while that is off, stays in sight and can be removed.</summary>
    [Fact]
    public void Settings_no_row_is_about_are_listed_and_removed()
    {
        using var on = new AgentsSample("shopfront").WithClaude().Keep(_claude, "dev", AccessRule.Block, project: "shopfront");
        on.Scope(_claude, page => page.Turn(ScopeKind.ReadValues, isOn: true)).Answer(_claude, AccessNodeKind.ReadValues, AccessRule.Block);
        on.Scope(_claude, page => page.Turn(ScopeKind.ReadValues, isOn: false)).Scope(_claude, page => page.Choose([on.Access.Place(AgentsSample.Services, "dev").ProjectId]));
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        Assert.DoesNotContain(access.Projects, row => row.FullName.StartsWith("shopfront", StringComparison.Ordinal));
        Assert.Equal(["shopfront dev: Never", "Read values in Everything: Never"], Spoken(access.Rest));
        Choose(access.Rest[0], Strings.Remove);
        Choose(access.Rest[0], Strings.Remove);
        Assert.False(access.HasRest);
        Assert.DoesNotContain(on.Current.Sentences.Access, sentence => !sentence.IsDefault);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Settings_for_projects_known_only_by_name_keep_their_own_rows(bool isBesideAll)
    {
        using var on = isBesideAll ? new AgentsSample().WithThree() : new AgentsSample().WithClaude();
        var who = isBesideAll ? _cursor : Who.AllAgents;

        foreach (var name in new[] { "orders", "supplies" })
        {
            AccessPlace place = new() { Vault = on.Current.Vault, Names = new ProjectNames(name, "dev") };
            on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), who, AccessActions.Use, place, null, AccessRule.Block)));
        }

        using var screen = Screen(on);
        if (isBesideAll)
        {
            screen.OpenAgent("cursor");
        }

        var rows = isBesideAll ? screen.Page!.Access.Own : screen.Page!.Access.Rest;
        var orders = Row(rows, "orders dev");
        var supplies = Row(rows, "supplies dev");
        on.Keep(Who.AllAgents, "dev", AccessRule.Ask);

        Assert.Equal([orders, supplies], rows);
        Choose(orders, isBesideAll ? Strings.FollowAllAgents : Strings.Remove);
        Assert.Same(supplies, Assert.Single(rows));
    }

    [Fact]
    public void A_wide_answer_names_the_nevers_and_the_yeses_it_leaves()
    {
        using var on = new AgentsSample().WithClaude().Keep(_claude, "prod", AccessRule.Block).Keep(_claude, "dev", AccessRule.Allow);
        using var screen = Screen(on);
        var everything = screen.Page!.Access.Everything[0];
        Assert.Contains("Stays on Never, because you chose it there:\nkeypaste-services prod", everything.Choices.Select(choice => choice.Label));
        Assert.Contains("Stays on Without asking, because you chose it there:\nkeypaste-services dev", everything.Choices.Select(choice => choice.Label));
        Choose(everything, "Never");
        Assert.Equal(AccessRule.Allow, Decide(on, _claude, "dev"));
        Choose(everything, "Without asking");
        Assert.Equal(AccessRule.Block, Decide(on, _claude, "prod"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_explicit_production_ask_holds_against_a_wide_yes_until_removed(bool forAll)
    {
        using var on = forAll ? new AgentsSample().WithThree() : new AgentsSample().WithClaude();
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        var production = Row(access.Projects, "Production, in every project");
        Assert.DoesNotContain(production.Choices, choice => choice.Label == Strings.Remove);
        Choose(production, "Asks");
        Choose(access.Everything[0], "Without asking");
        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Decide(on, _claude, "dev"), Decide(on, _claude, "prod")));

        Choose(production, Strings.Remove);
        Assert.Equal((AccessRule.Allow, AccessRule.Allow), (Decide(on, _claude, "dev"), Decide(on, _claude, "prod")));
        Assert.DoesNotContain(production.Choices, choice => choice.Label == Strings.Remove);
        Choose(access.Everything[0], Strings.Remove);
        Assert.Equal(AccessRule.Ask, Decide(on, _claude, "prod"));
        Assert.DoesNotContain(on.Current.Sentences.Access, sentence => !sentence.IsDefault);
    }

    [Fact]
    public void A_kind_turned_on_after_a_wide_yes_asks()
    {
        using var on = new AgentsSample().WithClaude();
        var login = on.Northwind();
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        Choose(access.Everything[0], "Without asking");
        screen.Tabs.Chosen = AgentTab.Scope;
        screen.Page.Scope.Kinds[1].AskToTurnCommand.Execute(null);
        screen.Tabs.Chosen = AgentTab.Access;
        Assert.Equal(["Logins: Asks"], Spoken(access.Outside));
        Assert.Equal("Some ask", access.Everything[0].Value);
        Assert.Equal(AccessRule.Ask, new AgentAsk(_claude, "Claude Code", AskedFor.Command, [login]).Decide(on.Current, AgentsSample.Now).Answer);
        Assert.Equal("Logins, and what you add later", Row(access.Outside, "Logins").Choices[0].Label);
    }

    [Fact]
    public void With_chosen_projects_the_menu_says_one_ticked_later_asks()
    {
        using var on = new AgentsSample("shopfront", "mobile-api").WithClaude();
        on.Scope(_claude, page => page.Choose([.. page.Projects.Take(2).Select(project => project.Id)]));
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        Assert.Equal("The 2 projects ticked in Scope now, prod included. One you tick later asks", access.Projects[0].Choices[0].Label);
        Assert.Equal("Production in the projects ticked in Scope now. One you tick later asks", access.Projects[1].Choices[0].Label);
        Assert.Equal("Everything Claude Code can see now, prod included. A project you tick in Scope later asks", access.Everything[0].Choices[0].Label);
    }

    /// <summary>Where the only agent still has a setting of its own, its page changes it alone, and says what comes from all agents.</summary>
    [Fact]
    public void An_answer_from_all_agents_says_so_and_a_change_is_for_one_agent_alone()
    {
        using var on = new AgentsSample().WithClaude().Keep(Who.AllAgents, "dev", AccessRule.Allow).Keep(_claude, "prod", AccessRule.Ask);
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        Row(access.Projects, "keypaste-services").TurnCommand.Execute(null);
        var row = Row(access.Projects, "keypaste-services dev");
        Assert.Equal("Set for All agents. What you choose here is for Claude Code alone.", row.Choices[1].Label);
        Choose(row, "Never");
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Decide(on, _claude, "dev"), Decide(on, _cursor, "dev")));
        Assert.DoesNotContain(row.Choices, choice => choice.Label.StartsWith("Set for All agents", StringComparison.Ordinal));
    }

    [Fact]
    public void Changing_an_override_moves_it_to_its_new_place_and_leaves_one_row_for_each_setting()
    {
        using var on = new AgentsSample().WithThree().Keep(_cursor, "dev", AccessRule.Ask).Keep(_cursor, "prod", AccessRule.Block);
        using var screen = Screen(on);
        screen.OpenAgent("cursor");
        var rows = screen.Page!.Access.Own;
        var dev = Row(rows, "keypaste-services dev");
        var prod = Row(rows, "keypaste-services prod");

        Choose(dev, "Without asking");

        Assert.Equal(["keypaste-services prod: Never", "keypaste-services dev: Without asking"], Spoken(rows));
        Assert.Same(prod, rows[0]);
        Assert.Same(dev, rows[1]);
        Choose(prod, Strings.FollowAllAgents);
        Assert.Same(dev, Assert.Single(rows));
    }

    [Fact]
    public void Beside_others_an_agents_page_holds_only_its_own_and_its_row_counts_them()
    {
        using var on = new AgentsSample().WithThree().Keep(_cursor, "prod", AccessRule.Block);
        using var screen = Screen(on);
        Assert.True(screen.ShowsAll);
        Assert.Equal(["In session", "1 override", "Recently seen"], screen.Agents.Select(row => row.State));

        screen.Open(screen.Agents[1]);
        var access = screen.Page!.Access;
        Assert.Equal(["keypaste-services prod: Never"], Spoken(access.Own));
        Assert.Empty(access.Everything.Concat(access.Projects).Concat(access.Outside).Concat(access.Also));
        Assert.Equal(("Only for Cursor", Strings.TheRestFollowsAllAgents), (access.OwnHeading, access.RestWords));
        Choose(access.Own[0], Strings.FollowAllAgents);
        Assert.False(access.HasOwn);
        Assert.Equal((Strings.FollowsAllAgents, "Recently seen"), (access.RestWords, screen.Agents[1].State));
        access.ShowAllCommand.Execute(null);
        Assert.True(screen.ShowsAll);
        Assert.Null(screen.Chosen);
    }

    /// <summary>Everything an override can be about is in one sheet, and each added is a row of its own that goes back to All agents.</summary>
    [Theory]
    [InlineData("Everything")]
    [InlineData("All projects")]
    [InlineData("Production, in every project")]
    [InlineData("Private keys and passkeys")]
    [InlineData("Delete forever")]
    [InlineData("keypaste-services, all environments")]
    [InlineData("keypaste-services prod")]
    public void An_override_is_added_from_one_sheet_and_follows_all_agents_again(string name)
    {
        using var on = new AgentsSample().WithThree();
        using var screen = Screen(on);
        screen.OpenAgent("cursor");
        var access = screen.Page!.Access;
        access.OverrideChoices[0].Command!.Execute(null);
        var sheet = screen.AddPlaces!;
        Assert.Equal("Add an override", sheet.Title);
        sheet.Rows.Single(row => row.Name == name).Toggle();
        Choose(sheet.Answer, "Never");
        sheet.AddCommand.Execute(null);

        var row = Assert.Single(access.Own);
        Assert.Equal((name, "Never"), (row.FullName, row.Value));
        Assert.NotEqual(0, screen.Agents[1].Overrides);
        Choose(row, Strings.FollowAllAgents);
        Assert.False(access.HasOwn);
        Assert.Equal(0, screen.Agents[1].Overrides);
    }

    [Fact]
    public void On_all_agents_page_the_menu_names_whose_own_answer_stays_and_gives_them_this_one_in_one_press()
    {
        using var on = new AgentsSample().WithThree().Keep(_cursor, "dev", AccessRule.Ask).Keep(Who.Agent("codex"), "prod", AccessRule.Block);
        using var screen = Screen(on);
        var everything = screen.Page!.Access.Everything[0];
        Assert.Equal("Everything an agent can see, prod included, and what you add later", everything.Choices[0].Label);
        Assert.Contains("Keeps the answer you set for it alone:\nCodex and Cursor", everything.Choices.Select(choice => choice.Label));

        Choose(everything, "Without asking");
        Assert.Equal((AccessRule.Ask, AccessRule.Allow), (Decide(on, _cursor, "dev"), Decide(on, _claude, "dev")));
        Choose(everything, "Use this answer there too");
        Assert.Equal((AccessRule.Allow, AccessRule.Block), (Decide(on, _cursor, "dev"), Decide(on, Who.Agent("codex"), "prod")));

        // What is left is a Never, which only its own row changes.
        Assert.Contains("Keeps the answer you set for it alone:\nCodex", everything.Choices.Select(choice => choice.Label));
        Assert.DoesNotContain(everything.Choices, choice => choice.Label == "Use this answer there too");
    }

    [Theory]
    [InlineData(AskedFor.Read, "Read values into the conversation")]
    [InlineData(AskedFor.Save, "Save keys it was given")]
    [InlineData(AskedFor.Trash, "Move to Trash")]
    [InlineData(AskedFor.DeleteForever, "Delete forever")]
    public void The_menu_names_an_agents_exception_for_this_action_whatever_commands_get(AskedFor action, string name)
    {
        using var on = new AgentsSample().WithThree();
        on.Scope(Who.AllAgents, page => page.Turn(ScopeKind.ReadValues, isOn: true));
        on.Answer(Who.AllAgents, AccessNodeKind.Everything, AccessRule.Allow);
        var request = new AgentAsk(_cursor, "Cursor", action, [on.Database]) { KeyHasValue = false };
        var place = new AccessPlace { Vault = on.Current.Vault, InSight = true };
        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), _cursor, request.Doing, place, null, AccessRule.Ask)));
        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), _claude, request.Doing, place, null, AccessRule.Allow)));
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        Row(access.Also, "Add and change items").PressCommand.Execute(null);
        var row = Row(access.Also, name);
        Choose(row, "Without asking");
        Assert.Equal(AccessRule.Ask, request.Decide(on.Current, AgentsSample.Now).Answer);
        Assert.Equal(AccessRule.Allow, (request with { Who = _claude }).Decide(on.Current, AgentsSample.Now).Answer);
        Assert.Contains($"{Strings.KeepsItsOwnAnswer}\nCursor", row.Choices.Select(choice => choice.Label));
        Assert.Equal("Cursor", Choice(row, Strings.UseThisAnswerThereToo).Help);

        Choose(access.Everything[0], "Asks");
        Assert.Equal("Cursor", Choice(row, Strings.UseThisAnswerThereToo).Help);
        Choose(row, Strings.UseThisAnswerThereToo);
        Assert.Equal(AccessRule.Allow, request.Decide(on.Current, AgentsSample.Now).Answer);
        Assert.DoesNotContain(row.Choices, choice => choice.Label.StartsWith(Strings.KeepsItsOwnAnswer, StringComparison.Ordinal));
        Assert.Equal(AccessRule.Ask, Decide(on, _cursor, "dev"));
    }

    [Fact]
    public void How_many_values_it_may_ask_for_at_once_is_a_menu_of_what_a_card_can_show_and_can_be_one_agents_own()
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);
        var row = screen.Page!.Access.Also[0];
        Assert.Equal(["Several at once always ask you", "One at a time", "Up to 2", "Up to 3", "Up to 4", "Up to 5", "Up to 6"], row.Choices.Select(choice => choice.Label));
        Assert.Equal("Up to 4", row.Choices.Single(choice => choice.IsChosen).Label);
        Choose(row, "One at a time");
        Assert.Equal(("One at a time", 1, 1), (row.Value, on.Current.Sentences.MostTogether(_claude), on.Current.Sentences.MostTogether(Who.AllAgents)));

        on.WithThree();
        screen.OpenAgent("cursor");
        var access = screen.Page.Access;
        access.OverrideChoices[1].Command!.Execute(null);
        Assert.Equal(["Values in one request: One at a time"], Spoken(access.Own));
        Assert.Single(access.OverrideChoices);
        Choose(access.Own[0], "Up to 2");
        Assert.Equal(2, on.Current.Sentences.MostTogether(_cursor));
        Choose(access.Own[0], Strings.FollowAllAgents);
        Assert.False(access.HasOwn);
        Assert.Equal(1, on.Current.Sentences.MostTogether(_cursor));
        screen.ShowAll();
        Choose(screen.Page!.Access.Also[0], Strings.Remove);
        Assert.Empty(on.Current.Sentences.Together);
        Assert.Equal(SetRequestRules.DefaultFields, on.Current.Sentences.MostTogether(_cursor));
    }

    [Fact]
    public void Adding_and_changing_opens_its_parts_and_each_has_its_own_answer()
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);
        var also = screen.Page!.Access.Also;
        var whole = Row(also, "Add and change items");
        whole.PressCommand.Execute(null);
        Assert.True(whole.IsOpen);
        Assert.Equal(["Save keys it was given: Asks", "Move to Trash: Asks", "Delete forever: Asks"], also.Where(row => row.IsPart).Select(row => row.Spoken));
        Assert.Equal("Delete forever in everything it can see", Row(also, "Delete forever").Choices[0].Label);
        Choose(Row(also, "Delete forever"), "Never");
        Assert.Equal("Delete forever: Never", Row(also, "Delete forever").Spoken);
        Assert.Equal("Some never", whole.Value);
        whole.PressCommand.Execute(null);
        Assert.DoesNotContain(also, row => row.IsPart);
    }

    [Fact]
    public void Reading_has_a_row_only_while_it_is_on_and_opens_to_what_has_to_be_named()
    {
        using var on = new AgentsSample { KeysNotSecret = 2 }.WithClaude();
        using var screen = Screen(on);
        var also = screen.Page!.Access.Also;
        Assert.DoesNotContain(also, row => row.FullName.StartsWith("Read", StringComparison.Ordinal));
        on.Scope(_claude, page => page.Turn(ScopeKind.ReadValues, isOn: true));

        var row = Row(also, "Read values into the conversation");
        Assert.Equal("Read values into the conversation: Asks, except keys marked not secret", row.Spoken);
        Assert.Equal("Shows values in the conversation, where its AI company gets them", row.Choices[0].Label);
        row.TurnCommand.Execute(null);
        Assert.Equal(["Read values into the conversation Private keys, passkeys and setup keys: Never", "Keys marked not secret: Without asking"], Spoken(also.Skip(1).Take(2)));
        Assert.False(also[2].CanPress);
        Choose(row, "Never");
        Assert.Equal("Read values into the conversation: Never", row.Spoken);
        Assert.DoesNotContain(also, each => each.Words.Key == "not-secret");
    }

    [Fact]
    public void Private_keys_have_a_row_where_one_can_be_found_and_no_other_row_gives_them()
    {
        using var on = new AgentsSample().WithClaude();
        on.Access.Vault.CreateEntry(new VaultEntry { Title = "deploy", Kind = ItemKind.SshKey }, [new FieldWrite("Private key", "made up", Protect: true, FieldType.PrivateKey)], []);
        on.Access.Keep(on.Current.Sentences);
        using var screen = Screen(on);
        var also = screen.Page!.Access.Also;
        Assert.DoesNotContain(also, row => row.FullName == "Private keys and passkeys");
        on.Scope(_claude, page => page.Turn(ScopeKind.PrivateKeys, isOn: true));
        Choose(screen.Page.Access.Everything[0], "Without asking");
        var row = Row(also, "Private keys and passkeys");
        Assert.Equal(("Asks", "Every private key and passkey, and what you add later. No other row lets one out."), (row.Value, row.Choices[0].Label));
    }

    [Fact]
    public void An_item_added_gets_the_answer_and_can_be_removed_and_nothing_is_added_before_one_is_ticked()
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);
        var access = screen.Page!.Access;
        access.AddItemCommand.Execute(null);
        var sheet = screen.AddPlaces!;
        Assert.Equal(("Add an item", true), (sheet.Title, sheet.HasAnswer));
        Assert.False(sheet.AddCommand.CanExecute(null));
        Assert.Equal(("Asks", string.Empty), (sheet.Answer.Value, sheet.Answer.Until));
        Choose(sheet.Answer, "Without asking");
        Assert.Equal("until you change it", sheet.Answer.Until);
        sheet.Find = "DATABASE";
        sheet.Rows.First(row => !row.IsHeading).Toggle();
        sheet.Find = "nothing like it";
        Assert.True(sheet.FindsNothing);
        Choose(sheet.Answer, "Never");
        sheet.AddCommand.Execute(null);
        Assert.Null(screen.Sheet);

        Row(access.Projects, "keypaste-services").TurnCommand.Execute(null);
        var environment = access.Projects.Single(row => row.Level > 0 && row.Turns);
        Assert.Equal("Never", environment.Value);
        environment.TurnCommand.Execute(null);
        var item = access.Projects.Single(row => row.FullName.EndsWith("DATABASE_URL in env/keypaste-services/" + Word.Join(environment.Name), StringComparison.Ordinal) || row.FullName.Contains("DATABASE_URL", StringComparison.Ordinal));
        Choose(item, Strings.Remove);
        Assert.Equal("Asks", access.Everything[0].Value);
        Assert.DoesNotContain(access.Projects, row => row.FullName.Contains("DATABASE_URL", StringComparison.Ordinal));
    }

    /// <summary>A tool without a name asks under what all agents get, so that page shows though no agent is listed.</summary>
    [Fact]
    public void A_tool_without_a_name_opens_the_page_of_all_agents()
    {
        using AgentsSample on = new() { HasUnnamed = true };
        using var screen = Screen(on);
        Assert.False(screen.IsEmpty);
        Assert.True(screen.OffersAll);
        Assert.True(screen.ShowsAll);
        Choose(screen.Page!.Access.Projects[0], "Never");
        Assert.Equal(AccessRule.Block, Decide(on, _claude, "dev"));
    }

    [Fact]
    public async Task A_change_that_isnt_kept_says_why_and_leaves_the_row()
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);
        var row = screen.Page!.Access.Everything[0];
        on.SaveProblem = "The vault is read only.";
        Choose(row, "Never");
        Assert.Equal(("The vault is read only.", "Asks"), (screen.Problem, row.Value));
        on.SaveProblem = null;
        Choose(row, "Never");
        Assert.False(screen.HasProblem);
        Assert.Equal(Strings.AnotherSettingStandsInTheWay, await screen.SaveAsync(access => access.Sentences));
    }

    [Fact]
    public void Nothing_changes_until_the_person_says_which_vault_this_is()
    {
        using var on = new AgentsSample().WithClaude();
        on.Access.Keep(on.Current.Sentences with { Vaults = [Assert.Single(on.Current.Sentences.Vaults) with { Root = "another" }] });
        using var screen = Screen(on);
        var before = on.Current.Sentences;
        var access = screen.Page!.Access;
        Assert.False(access.HoldsAll);
        Assert.Empty(access.Everything.Concat(access.Projects).Concat(access.Outside));
        screen.Tabs.Chosen = AgentTab.Scope;
        screen.Page.Scope.Kinds[1].AskToTurnCommand.Execute(null);
        Assert.Equal(Strings.SayWhichVaultFirst, screen.Problem);
        Assert.Same(before, on.Current.Sentences);
        screen.OpenConnect("codex");
        Assert.False(screen.Connect!.OffersMore);
    }

    /// <summary>Whatever is chosen, in whichever order, each environment's row says what a request there gets.</summary>
    [Fact]
    public void Each_row_says_what_a_request_there_gets_after_any_choices()
    {
        Random random = new(48);
        using var on = new AgentsSample("shopfront", "mobile-api").WithClaude();
        using var screen = Screen(on);
        var access = screen.Page!.Access;

        foreach (var project in access.Projects.Where(row => row.Turns).ToList())
        {
            project.TurnCommand.Execute(null);
        }

        for (var step = 0; step < 60; step++)
        {
            List<AgentSettingRow> rows = [.. access.Everything, .. access.Projects];
            var row = rows[random.Next(rows.Count)];
            List<AgentSettingChoice> choices = [.. row.Choices.Where(choice => choice.IsChoice)];
            choices[random.Next(choices.Count)].Command!.Execute(null);

            foreach (var place in on.Places)
            {
                var says = Row(access.Projects, $"{place.Project} {place.Environment}").Value;
                Assert.Equal(says, SettingWords.Answer(Decide(on, _claude, place.Environment, place.Project)));
            }
        }
    }

    private static IEnumerable<string> Spoken(IEnumerable<AgentSettingRow> rows) => rows.Select(row => row.Spoken);

    private static AgentSettingRow Row(IEnumerable<AgentSettingRow> rows, string name) => rows.Single(row => row.FullName == name);

    private static AgentSettingChoice Choice(AgentSettingRow row, string label) => row.Choices.Single(choice => choice.Label == label);

    private static void Choose(AgentSettingRow row, string label) => Choice(row, label).Command!.Execute(null);

    private static AgentsViewModel Screen(AgentsSample on)
    {
        AgentsViewModel screen = new(on, on, null, on.Clock, () => { });
        screen.Tabs.Chosen = AgentTab.Access;
        return screen;
    }

    private static AccessRule Decide(AgentsSample on, Who who, string environment, string project = AgentsSample.Services) =>
        new AgentAsk(who, who.Name!, AskedFor.Command, [on.Database with { Item = null }]) { In = on.Access.Place(project, environment) }.Decide(on.Current, AgentsSample.Now).Answer;
}
