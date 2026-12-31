using Keypaste.Core.Agents;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Local;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>What a tool's page says of which program its settings are for, and what can be set of it now.</summary>
[Trait("Level", "Unit")]
public sealed class AgentStandingTests
{
    private const string _nobody = "keypaste can’t check who made this. Any program on this computer can use the name “my-helper”, so Without asking ends when it quits.";

    [Theory]
    [InlineData(AllowHolds.NotConnected, AgentConfirmation.Yes, "Start my-helper first, so keypaste knows which program you mean. Or set Any program using this name to Gets what you set.")]
    [InlineData(AllowHolds.SeveralConnected, AgentConfirmation.Yes, "Several runs of it are connected. Quit all but one first. Or set Any program using this name to Gets what you set.")]
    [InlineData(AllowHolds.NotConfirmed, AgentConfirmation.NotAsked, "First say if this is still your my-helper. keypaste asks at its next request. Or set Any program using this name to Gets what you set.")]
    [InlineData(AllowHolds.NotConfirmed, AgentConfirmation.No, "First connect it again.")]
    public void Where_nothing_can_be_allowed_each_row_says_why_and_offers_the_rest(AllowHolds allows, AgentConfirmation confirmed, string why)
    {
        using var on = new AgentsSample().WithHelper(allows, confirmed);
        using var screen = Screen(on);

        foreach (var row in screen.Page!.Access.Everything.Concat(screen.Page.Access.Projects))
        {
            var allow = Allow(row);
            Assert.False(allow.IsChoice);
            Assert.Equal((why, $"Without asking. {why}"), (allow.Off, allow.Spoken));
            Assert.Contains(row.Choices, choice => choice.Label == why && !choice.IsRow);
            Assert.Equal(["Asks", "Never"], row.Choices.Where(choice => choice.IsChoice).Select(choice => choice.Label));
        }

        // The sheet that adds a place starts on what can be kept.
        screen.Page.Access.AddItemCommand.Execute(null);
        Assert.Equal("Asks", screen.AddPlaces!.Answer.Value);
        Assert.False(Allow(screen.AddPlaces.Answer).IsChoice);
    }

    [Fact]
    public void A_tool_connected_without_saying_which_program_it_is_is_not_told_to_start()
    {
        using var on = new AgentsSample().WithHelper(AllowHolds.NotConnected);
        on.Set(on.Agents[0] with { Standing = on.Agents[0].Standing! with { Connected = 1 } });
        using var screen = Screen(on);

        Assert.StartsWith("This computer doesn’t say which program my-helper is.", Allow(screen.Page!.Access.Projects[0]).Off, StringComparison.Ordinal);
    }

    /// <summary>A run that isn't connected any more still holds what was allowed, so that one is what to quit.</summary>
    [Fact]
    public void Where_another_run_holds_what_was_allowed_the_row_says_to_quit_that_one()
    {
        using var on = new AgentsSample().WithHelper(AllowHolds.SeveralConnected);
        on.Set(on.Agents[0] with { Standing = on.Agents[0].Standing! with { Connected = 1 } });
        using var screen = Screen(on);

        Assert.StartsWith("Another run of it still has what you allowed. Quit that one first.", Allow(screen.Page!.Access.Projects[0]).Off, StringComparison.Ordinal);
    }

    /// <summary>A program that runs under the name of a tool whose maker can be checked, and that nothing shows to be the tool, is told no names: the page says so and what to do.</summary>
    [Theory]
    [InlineData(MakerCheck.Unknown, true, true)]
    [InlineData(MakerCheck.Unknown, false, false)]
    [InlineData(MakerCheck.Matches, true, false)]
    [InlineData(MakerCheck.Differs, true, false)]
    public void A_running_program_nothing_shows_to_be_the_tool_is_to_be_restarted(MakerCheck check, bool isRunning, bool says)
    {
        using AgentsSample on = new();
        on.Set(new ConnectedAgent(AgentsSample.Claude, AgentsSample.Claude, isRunning ? AgentPresence.InSession : AgentPresence.Seen)
        {
            Maker = new AgentMaker(check, "Anthropic"),
            Standing = new AgentStanding(AgentsSample.Claude, AgentConfirmation.Yes, AllowHolds.ForItsMaker) { Maker = "Anthropic", IsChecked = true },
        });
        using var screen = Screen(on);

        Assert.Equal(says ? [new AgentPageFact("keypaste can’t tell who made the Claude Code that is running, so it shows it no names. Restart Claude Code.", IsWarning: true)] : [], screen.Page!.Facts);
    }

    [Fact]
    public void An_open_menu_names_the_run_it_showed_even_if_the_tool_restarts_before_the_press()
    {
        using var on = new AgentsSample().WithHelper();
        using var screen = Screen(on);
        var choice = Allow(screen.Page!.Access.Projects[0]);
        var tool = on.Agents[0];
        var shown = tool.Standing!;
        on.Set(tool with { Standing = shown with { NextRun = new InputPeer(4002, 1, null) } });

        choice.Command!.Execute(null);

        Assert.Equal(shown.NextRun, on.Shown!.NextRun);
    }

    [Fact]
    public void Allowed_for_a_run_a_row_says_until_the_tool_quits()
    {
        using var on = new AgentsSample().WithHelper();
        using var screen = Screen(on);
        Assert.Equal([_nobody], screen.Page!.Facts.Select(fact => fact.Words));

        Allow(screen.Page.Access.Projects[0]).Command!.Execute(null);

        var row = screen.Page.Access.Projects[0];
        Assert.Equal(("Without asking", "until my-helper quits"), (row.Value, row.Until));
        Assert.Equal("Until my-helper quits", row.Choices.Last(choice => choice.IsChosen).Label);
        Assert.Contains("until my-helper quits", row.Spoken, StringComparison.Ordinal);
        Assert.DoesNotContain(row.Choices, choice => choice.Label == Strings.UntilYouChangeIt);
    }

    [Fact]
    public void All_agents_does_not_mark_an_answer_that_ends_with_one_tool_as_lasting_until_changed()
    {
        using var on = new AgentsSample().WithThree().WithHelper();
        AccessPlace everything = new() { Vault = on.Current.Vault, InSight = true };
        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Commands, everything, null, AccessRule.Allow) { EndsWithRunOf = "my-helper" }));
        using var screen = Screen(on);

        var row = screen.Page!.Access.Everything[0];
        Assert.Equal("until my-helper quits", row.Until);
        Assert.False(row.Choices.Single(choice => choice.Label == Strings.UntilYouChangeIt).IsChosen);
    }

    [Fact]
    public void Any_program_is_chosen_and_ended_on_its_row_with_a_warning_while_it_holds()
    {
        using var on = new AgentsSample().WithHelper();
        using var screen = Screen(on);
        Assert.Contains(Row().Choices, choice => choice.Label == "Any program on this computer that uses this name then gets what you set here.");

        Row().Choices[1].Command!.Execute(null);
        Assert.True(on.Agents[0].Standing!.IsAnyProgram);
        Assert.Equal([new AgentPageFact("Any program on this computer can use the name “my-helper”, and gets what you set here.", IsWarning: true)], screen.Page!.Facts);
        Allow(screen.Page.Access.Projects[0]).Command!.Execute(null);
        Assert.Empty(screen.Page.Access.Projects[0].Until);

        Row().Choices[0].Command!.Execute(null);
        Assert.False(on.Agents[0].Standing!.IsAnyProgram);
        Assert.False(screen.Page.Facts[0].IsWarning);

        on.SaveProblem = "The vault is read-only.";
        Row().Choices[1].Command!.Execute(null);
        Assert.Equal("The vault is read-only.", screen.Problem);

        AgentSettingRow Row() => screen.Page!.Access.Also.Single(row => row.Words.Key == "any-program");
    }

    /// <summary>A tool whose maker signed it says so as before, has no choice of any program and nothing to know first.</summary>
    [Fact]
    public void A_signed_tool_shows_its_maker_alone()
    {
        using AgentsSample on = new();
        on.Set(new ConnectedAgent(AgentsSample.Claude, AgentsSample.Claude, AgentPresence.Seen)
        {
            Maker = new AgentMaker(MakerCheck.Matches, "Anthropic"),
            Standing = new AgentStanding(AgentsSample.Claude, AgentConfirmation.Yes, AllowHolds.ForItsMaker) { Maker = "Anthropic", IsChecked = true },
        });
        using var screen = Screen(on);

        Assert.StartsWith("Signed by Anthropic. ", Word.Join(screen.Page!.Where), StringComparison.Ordinal);
        Assert.Empty(screen.Page.Facts);
        Assert.DoesNotContain(screen.Page.Access.Also, row => row.Words.Key == "any-program");
        Allow(screen.Page.Access.Projects[0]).Command!.Execute(null);
        Assert.Empty(screen.Page.Access.Projects[0].Until);
    }

    [Fact]
    public void Connecting_warns_where_nobody_can_check_the_tool()
    {
        using AgentsSample on = new() { NotConnectedHere = ["gemini-cli"] };
        using var screen = Screen(on);
        screen.OpenConnect(null);
        var sheet = screen.Connect!;
        Assert.False(sheet.WarnsUnchecked);

        sheet.Tiles.Single(tile => tile.Name == "Gemini CLI").IsTaken = true;
        Assert.Equal("keypaste can’t check who made this. It asks each time until you allow it something while it is open. Without asking then ends when it quits.", sheet.UncheckedWarning);

        sheet.Tiles.Single(tile => tile.Name == "Claude Code").IsTaken = true;
        sheet.ContinueCommand.Execute(null);
        Assert.False(sheet.WarnsUnchecked);

        screen.OpenConnect(null);
        screen.Connect!.Tiles[^1].IsTaken = true;
        screen.Connect.ContinueCommand.Execute(null);
        Assert.True(screen.Connect.WarnsUnchecked);
    }

    /// <summary>Whether a tool can be checked is what its standing says, not whether a maker is kept for it yet: Cursor's editor can be on Windows, and its command line, which runs on Node.js, can't.</summary>
    [Theory]
    [InlineData(AgentConfirmation.NotAsked)]
    [InlineData(AgentConfirmation.Yes)]
    public void A_tool_only_some_of_whose_runs_can_be_checked_is_told_so(AgentConfirmation confirmed)
    {
        using AgentsSample on = new();
        var isConfirmed = confirmed == AgentConfirmation.Yes;
        ConnectedAgent cursor = new("cursor", "cursor", AgentPresence.Seen)
        {
            Maker = AgentMaker.Unknown,
            Standing = new AgentStanding("cursor", confirmed, isConfirmed ? AllowHolds.ForItsMaker : AllowHolds.NotConfirmed) { Maker = isConfirmed ? "Anysphere" : null, IsChecked = true, CanBeAnyProgram = true },
        };
        on.Set(cursor);
        on.Keep(Who.AllAgents, "dev", AccessRule.Allow);
        using var screen = Screen(on);
        Assert.DoesNotContain(screen.Page!.Facts, fact => fact.Words.Contains("can’t check", StringComparison.Ordinal));
        Assert.DoesNotContain("quits", screen.Page.Access.Projects[0].Until, StringComparison.Ordinal);

        on.Set(cursor with { Presence = AgentPresence.InSession });
        Assert.Equal("keypaste can’t tell who made the Cursor that is running, so it shows it no names. Restart Cursor. Or set Any program using this name to Gets what you set.", screen.Page.Facts[0].Words);
    }

    /// <summary>A tool whose Allows count for no run yet gets four values at most, so more isn't offered and the menu says why.</summary>
    [Fact]
    public void More_values_at_once_are_offered_only_where_the_tool_gets_them()
    {
        using var on = new AgentsSample().WithHelper();
        using var screen = Screen(on);
        Assert.Equal(6, Most().Count(choice => choice.IsChoice));

        on.Set(on.Agents[0] with { Standing = on.Agents[0].Standing! with { Run = null } });
        const string why = "Up to 4 until you let it do something without asking.";
        Assert.Equal(["One at a time", "Up to 2", "Up to 3", "Up to 4"], Most().Where(choice => choice.IsChoice).Select(choice => choice.Label));
        Assert.Equal(["Up to 5", "Up to 6"], Most().Where(choice => choice.Off == why).Select(choice => choice.Label));
        Assert.Contains(Most(), choice => choice.Label == why && !choice.IsRow);

        IReadOnlyList<AgentSettingChoice> Most() => screen.Page!.Access.Also.Single(row => row.Words.Key == "together").Choices;
    }

    /// <summary>The open sheet that adds a place follows the tool: it offers Without asking once the tool runs, and takes the choice back once another run would get it.</summary>
    [Fact]
    public async Task The_sheet_that_adds_a_place_follows_the_tool()
    {
        using var on = new AgentsSample().WithHelper(AllowHolds.NotConnected);
        using var screen = Screen(on);
        screen.Page!.Access.AddItemCommand.Execute(null);
        var sheet = screen.AddPlaces!;
        Assert.False(Allow(sheet.Answer).IsChoice);

        on.WithHelper();
        Assert.Equal(("Asks", string.Empty), (sheet.Answer.Value, sheet.Problem));
        Allow(sheet.Answer).Command!.Execute(null);

        Restart(4002);
        Assert.Equal(("Asks", "This tool quit or was started again, so your choice is back to Asks."), (sheet.Answer.Value, sheet.Problem));
        Allow(sheet.Answer).Command!.Execute(null);
        Assert.False(sheet.HasProblem);

        on.WithHelper(AllowHolds.NotConnected);
        Assert.Equal("Asks", sheet.Answer.Value);
        Assert.False(Allow(sheet.Answer).IsChoice);

        Restart(4003);
        Allow(sheet.Answer).Command!.Execute(null);
        sheet.Rows.First(row => !row.IsHeading).Toggle();
        await sheet.AddCommand.ExecuteAsync(null);
        Assert.Null(screen.Sheet);
        Assert.Equal(4003, on.Shown!.NextRun!.Pid);

        void Restart(int pid) => on.Set(on.Agents[0] with { Standing = on.WithHelper().Agents[0].Standing! with { NextRun = new InputPeer(pid, 1, null) } });
    }

    /// <summary>The sheet that connects a tool follows one that is connected or let go meanwhile, so it offers only what is left to do.</summary>
    [Fact]
    public void The_sheet_that_connects_a_tool_follows_what_is_connected()
    {
        using AgentsSample on = new();
        using var screen = Screen(on);
        screen.OpenConnect(null);
        var sheet = screen.Connect!;
        var tile = sheet.Tiles.Single(each => each.Name == "Gemini CLI");
        tile.IsTaken = true;
        List<string?> told = [];
        sheet.PropertyChanged += (_, changed) => told.Add(changed.PropertyName);
        Assert.Equal((false, true), (sheet.ConnectsHere, sheet.SetsUpNext));

        on.NotConnectedHere = ["gemini-cli"];
        on.WithClaude();
        Assert.Equal((true, false), (sheet.ConnectsHere, sheet.SetsUpNext));
        Assert.Contains(nameof(sheet.ConnectsHere), told);
        Assert.Contains(nameof(sheet.SetsUpNext), told);

        on.NotConnectedHere = [];
        on.WithHelper(name: "gemini-cli");
        Assert.Equal((false, false, false, "Connected"), (sheet.ConnectsHere, sheet.SetsUpNext, tile.CanTake, tile.Small));

        on.Drop("gemini-cli");
        Assert.Equal((true, true, string.Empty), (sheet.SetsUpNext, tile.CanTake, tile.Small));
    }

    private static AgentsViewModel Screen(AgentsSample on)
    {
        AgentsViewModel screen = new(on, on, null, on.Clock, () => { });
        screen.Tabs.Chosen = AgentTab.Access;
        return screen;
    }

    private static AgentSettingChoice Allow(AgentSettingRow row) => row.Choices.Single(choice => choice.Label == "Without asking");
}
