using CommunityToolkit.Mvvm.Input;
using Keypaste.Core.Agents;
using Keypaste.Core.Linking;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>The screens for agents over the real engine: what a page shows is what decides, and what is chosen on it changes just that.</summary>
[Trait("Level", "Integration")]
public sealed class AgentsViewModelTests
{
    private static readonly Who _cursor = Who.Agent("cursor");

    [Fact]
    public void Of_one_agent_the_page_holds_every_setting()
    {
        using AgentsSample on = new();
        on.WithClaude().WithDeeds().Keep(Who.AllAgents, "dev", AccessRule.Allow, AccessEnd.AtLock);
        using var screen = Screen(on);
        var page = screen.Page!;
        Assert.Equal("Claude Code", page.Title);
        Assert.False(screen.OffersAll);
        Assert.Equal(
            ["keypaste-services dev: Without asking, until lock", "Development: Asks once", "Production: Asks once", "Everything else: Asks", "Private keys and passkeys: Asks"],
            page.Uses.Select(row => row.Spoken));
        Assert.Equal(["Can see: All projects", UseText.WithParts("Read values into the conversation: Asks, except private keys, passkeys and setup keys", show: false), "Values in one request: Up to 4", UseText.WithParts("Add and change items: Asks", show: false)], page.Others.Select(row => row.Spoken));
        Assert.True(page.ShowsToday);
        Assert.Equal(["2 min ago", "8 min ago", "9:38"], page.Today.Select(row => row.When));
    }

    /// <summary>What is added for good is chosen by its folder too where two items have one title.</summary>
    [Fact]
    public void Two_items_of_one_title_are_added_by_their_folders()
    {
        using AgentsSample on = new();
        on.Northwind();
        on.Northwind("Personal");

        AddPlacesViewModel sheet = new("Add", on, DateTimeOffset.UnixEpoch, AllowTerms.OfAllAgents, (_, _, _) => Task.FromResult<string?>(null), () => { });

        Assert.Equal(["Northwind in Work", "Northwind in Personal"], sheet.Rows.Select(row => row.Name).Where(name => name.StartsWith("Northwind", StringComparison.Ordinal)));
    }

    /// <summary>One note says why no request is answered and does the one thing that helps; an exact reason takes the general one's place.</summary>
    [Theory]
    [InlineData(false, null, "Agents can’t reach this vault, because keypaste isn’t listening for them.", "lock")]
    [InlineData(false, "the pipe is taken.", "Agents can’t reach this vault, because the pipe is taken.", "lock")]
    [InlineData(true, null, "Every request is refused, because keypaste can’t write its activity log.", "show")]
    [InlineData(true, "the disk is full", "Every request is refused, because the disk is full.", "show")]
    public void A_page_says_why_no_request_is_answered(bool isLog, string? reason, string says, string does)
    {
        List<string> done = [];
        using var on = new AgentsSample().WithClaude();
        on.Refusal = new AgentsRefusal(isLog, reason);
        using AgentsViewModel screen = new(on, on, null, on.Clock, () => { })
        {
            Lock = () => Did("lock"),
            ShowLogFile = () => Did("show"),
        };

        var note = Assert.Single(screen.Page!.Notes);
        Assert.Equal(says, note.Spoken);
        Assert.False(note.HasTitle);
        var answer = Assert.Single(note.Answers);
        Assert.Equal(isLog ? ShownPath.InFolderLabel : "Lock and try again", answer.Label);
        answer.Command!.Execute(null);
        Assert.Equal([does], done);

        on.Refusal = null;
        on.Set(on.Agents[0]);
        Assert.Empty(screen.Page.Notes);

        Task Did(string what)
        {
            done.Add(what);
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("/v/Vaults/Personal.kdbx", "/v/Documents/Personal.kdbx", "Personal was in /v/Vaults and is now in /v/Documents.")]
    [InlineData("/v/Vaults/Old.kdbx", "/v/Vaults/Personal.kdbx", "Personal was in /v/Vaults/Old.kdbx and is now in /v/Vaults/Personal.kdbx.")]
    [InlineData(null, "/v/Documents/Personal.kdbx", "It is now in /v/Documents.")]
    public void A_page_asks_whether_a_vault_moved_and_changes_nothing_until_it_knows(string? from, string now, string says)
    {
        using var on = new AgentsSample().WithClaude();
        on.Moved = new MovedVault("Personal", from, now);
        on.RulesProblem = "ignored";
        using var screen = Screen(on);

        var note = Assert.Single(screen.Page!.Notes);
        Assert.Equal("Is this the same vault, moved?", note.Title);
        Assert.Equal($"{says} Until you answer, agents ask every time.", Word.Join(note.Words).Replace('\\', '/'));
        Assert.Equal(from is null ? 1 : 2, note.Words.Count(word => word.IsName));
        Assert.Equal(["It’s a copy", "It moved"], note.Answers.Select(answer => answer.Label));
        Assert.Empty(screen.Problem);

        Choose(screen.Page.Uses[0], "Never");
        Assert.Equal(Strings.SayWhichVaultFirst, screen.Problem);
        Assert.Equal(AccessRule.Ask, Decide(on, "dev"));

        on.SaveProblem = "not kept";
        note.Answers[1].Command!.Execute(null);
        Assert.Equal("not kept", screen.Problem);
        Assert.Same(note, Assert.Single(screen.Page.Notes));

        on.SaveProblem = null;
        note.Answers[0].Command!.Execute(null);
        Assert.Equal([true, false], on.SaidMoved);
        Assert.Empty(screen.Page.Notes);
    }

    [Fact]
    public void Beside_others_an_agents_page_holds_only_its_own_and_its_row_counts_them()
    {
        using AgentsSample on = new();
        on.WithThree().Keep(_cursor, "prod", AccessRule.Block);
        using var screen = Screen(on);
        Assert.True(screen.ShowsAll);
        Assert.Equal(["In session", "1 override", "Recently seen"], screen.Agents.Select(row => row.State));

        screen.Open(screen.Agents[1]);
        Assert.Equal(["keypaste-services prod: Never"], screen.Page!.Own.Select(row => row.Spoken));
        Assert.Empty(screen.Page.Uses);
        Assert.Equal(Strings.TheRestFollowsAllAgents, screen.Page.RestWords);

        screen.Open(screen.Agents[2]);
        Assert.Empty(screen.Page.Own);
        Assert.Equal(Strings.FollowsAllAgents, screen.Page.RestWords);
        screen.Page.ShowAllCommand.Execute(null);
        Assert.True(screen.ShowsAll);
        Assert.Null(screen.Chosen);
    }

    [Fact]
    public void An_answer_chosen_on_a_row_is_what_the_engine_answers_then_and_no_other_changes()
    {
        using AgentsSample on = new();
        on.WithClaude();
        using var screen = Screen(on);
        var row = screen.Page!.Uses.Single(row => row.Spoken.StartsWith("Development", StringComparison.Ordinal));
        Choose(row, "Without asking");
        Assert.Same(row, screen.Page.Uses[0]);
        Assert.Equal("Development: Without asking, until lock", row.Spoken);
        Assert.Equal(AccessRule.Allow, Decide(on, "dev"));
        Assert.Equal(AccessRule.Ask, Decide(on, "prod"));

        Choose(row, "Until I remove it");
        Assert.Equal("Development: Without asking, until you remove it", row.Spoken);
        Choose(row, "Never");
        Assert.Equal(AccessRule.Block, Decide(on, "dev"));
        Choose(row, "Asks");
        Assert.Equal(AccessRule.Ask, Decide(on, "dev"));
    }

    [Fact]
    public void A_change_that_isnt_kept_says_why_and_leaves_the_row()
    {
        using AgentsSample on = new();
        on.WithClaude();
        using var screen = Screen(on);
        on.SaveProblem = "The vault is read only.";
        Choose(screen.Page!.Uses[0], "Never");
        Assert.Equal("The vault is read only.", screen.Problem);
        Assert.Equal("Development: Asks once", screen.Page.Uses[0].Spoken);
        on.SaveProblem = null;
        Choose(screen.Page.Uses[0], "Never");
        Assert.False(screen.HasProblem);
    }

    [Fact]
    public async Task A_change_no_way_fits_says_so_and_keeping_what_the_rows_say_is_no_such_change()
    {
        using AgentsSample on = new();
        on.WithClaude();
        using var screen = Screen(on);
        var before = on.Current.Sentences;
        Assert.Equal(Strings.AnotherSettingStandsInTheWay, await screen.SaveAsync(access => access.Sentences));
        Assert.Equal(Strings.AnotherSettingStandsInTheWay, screen.Problem);
        Assert.Equal(before.Access, on.Current.Sentences.Access);

        var kept = on.Current.Sentences;
        screen.Page!.ChangeWhenCommand.Execute(null);
        screen.When!.Tiles.Single(tile => tile.Name == Strings.YouPick).IsTaken = true;
        screen.When.SaveCommand.Execute(null);
        Assert.Null(screen.Sheet);
        Assert.Same(kept, on.Current.Sentences);
    }

    [Fact]
    public void How_many_values_it_may_ask_for_at_once_is_a_menu_of_what_a_card_can_show()
    {
        using AgentsSample on = new();
        on.WithClaude();
        using var screen = Screen(on);
        var row = screen.Page!.Others.Single(each => each.Words.Key == "together");

        Assert.Equal(["Several at once always ask you", "One at a time", "Up to 2", "Up to 3", "Up to 4", "Up to 5", "Up to 6"], row.Choices.Select(choice => choice.Label));
        Assert.Equal("Up to 4", row.Choices.Single(choice => choice.IsChosen).Label);

        Choose(row, "One at a time");
        Assert.Equal(("One at a time", 1), (row.Value, on.Current.Sentences.MostTogether(Who.Agent(AgentsSample.Claude))));
        Choose(row, "Up to 6");
        Assert.Equal(6, on.Current.Sentences.MostTogether(Who.AllAgents));

        on.SaveProblem = "not kept";
        Choose(row, "Up to 2");
        Assert.Equal((6, "Up to 6"), (on.Current.Sentences.MostTogether(Who.AllAgents), row.Value));
    }

    [Fact]
    public void Adding_and_changing_opens_its_parts_and_each_has_its_own_answer()
    {
        using AgentsSample on = new();
        on.WithClaude();
        using var screen = Screen(on);
        var whole = screen.Page!.Others.Single(row => row.Words.Key == "changing");
        whole.PressCommand.Execute(null);
        Assert.True(whole.IsOpen);
        var parts = screen.Page.Others.Where(row => row.IsPart).ToList();
        Assert.Equal(["Save keys it was given: Asks", "Move to Trash: Asks", "Delete forever: Asks"], parts.Select(row => row.Spoken));
        Choose(parts[^1], "Never");
        Assert.Equal("Delete forever: Never", screen.Page.Others.Last(row => row.IsPart).Spoken);
        whole.PressCommand.Execute(null);
        Assert.DoesNotContain(screen.Page.Others, row => row.IsPart);
        Assert.True(whole.Signs.IsNo);
    }

    [Fact]
    public void Reading_opens_what_has_to_be_named_and_the_keys_marked_not_secret()
    {
        using AgentsSample on = new() { KeysNotSecret = 2 };
        on.WithClaude();
        using var screen = Screen(on);
        var whole = screen.Page!.Others.Single(row => row.Words.Key == "reading");
        Assert.Equal(("Asks", "except private keys, passkeys, setup keys and keys marked not secret"), (whole.Value, whole.Except));
        whole.PressCommand.Execute(null);
        Assert.Equal(["Everything it can see: Asks", "Private keys, passkeys and setup keys: Never", "Keys marked not secret: Without asking"], Parts());
        Assert.False(screen.Page.Others.Last(row => row.IsPart).CanPress);

        Choose(screen.Page.Others.First(row => row.IsPart), "Never");
        Assert.Equal(["Everything it can see: Never", "Private keys, passkeys and setup keys: Never", "Keys marked not secret: Never"], Parts());
        Assert.Equal(("Never", string.Empty), (whole.Value, whole.Except));

        // Asks on this row is what holds without an answer, so the mark is one again.
        Choose(screen.Page.Others.First(row => row.IsPart), "Asks");
        Assert.Equal(["Everything it can see: Asks", "Private keys, passkeys and setup keys: Never", "Keys marked not secret: Without asking"], Parts());
        Assert.Equal(("Asks", "except private keys, passkeys, setup keys and keys marked not secret"), (whole.Value, whole.Except));

        var place = on.Access.Place(AgentsSample.Services, "prod");
        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = on.Current.Vault, Project = place.ProjectId, Stage = place.EnvironmentId, Names = new ProjectNames(place.Project, place.Environment) }, null, AccessRule.Ask)));
        on.Set(Assert.Single(on.Agents));
        Assert.Equal("Keys marked not secret: Without asking, except where you added Asks", Parts().Last());

        IEnumerable<string> Parts() => screen.Page!.Others.Where(row => row.IsPart).Select(row => row.Spoken);
    }

    /// <summary>What is Never inside reading is named on the closed row, whatever the row for everything answers.</summary>
    [Theory]
    [InlineData(AccessRule.Ask, "Asks")]
    [InlineData(AccessRule.Allow, "Without asking")]
    public void The_closed_row_for_reading_names_every_Never_inside_it(AccessRule answer, string says)
    {
        using AgentsSample on = new();
        on.WithClaude();
        AccessPlace vault = new() { Vault = on.Current.Vault };
        Say(vault with { InSight = true }, null, answer);
        Say(vault with { Fields = FieldGroup.Passwords }, null, AccessRule.Block);
        Say(vault with { Fields = FieldGroup.CardFields }, null, AccessRule.Block);
        Say(vault, new RuledType(FieldType.Certificate), AccessRule.Block);
        using var screen = Screen(on);
        var whole = screen.Page!.Others.Single(row => row.Words.Key == "reading");
        Assert.Equal(says, whole.Value);
        var names = whole.Except["except ".Length..].Replace(" and ", ", ", StringComparison.Ordinal).Split(", ");
        Assert.Equal(["card fields", "certificates", "passkeys", "passwords", "private keys", "setup keys"], names.Order(StringComparer.Ordinal));

        void Say(AccessPlace place, RuledType? kind, AccessRule rule) =>
            on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, place, kind, rule)));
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
        Assert.NotEmpty(screen.Page!.Uses);
        Choose(screen.Page.Uses.Single(row => row.Spoken.StartsWith("Development", StringComparison.Ordinal)), "Never");
        Assert.Equal(AccessRule.Block, Decide(on, "dev"));
    }

    [Fact]
    public void Nothing_changes_until_the_person_says_which_vault_this_is()
    {
        using AgentsSample on = new();
        on.WithClaude();
        on.Access.Keep(on.Current.Sentences with { Vaults = [Assert.Single(on.Current.Sentences.Vaults) with { Root = "another" }] });
        using var screen = Screen(on);
        var before = on.Current.Sentences;
        Choose(screen.Page!.Uses[0], "Never");
        Assert.Equal(Strings.SayWhichVaultFirst, screen.Problem);
        Assert.Same(before, on.Current.Sentences);
    }

    [Fact]
    public void Every_time_and_dont_ask_change_every_project_and_per_project_brings_the_start_back()
    {
        using AgentsSample on = new();
        on.WithClaude();
        using var screen = Screen(on);
        Assert.Equal("When it asks: Per project", screen.Page!.WhenWords);
        When("Every time");
        Assert.Equal("Development: Asks", screen.Page.Uses[0].Spoken);
        When("Don’t ask");
        Assert.Equal(AccessRule.Allow, Decide(on, "prod"));
        Assert.Equal("Private keys and passkeys: Asks", screen.Page.Uses[^1].Spoken);
        When("Per project");
        Assert.Equal("Development: Asks once", screen.Page.Uses[0].Spoken);
        Assert.Equal(AccessRule.Ask, Decide(on, "prod"));

        void When(string name)
        {
            screen.Page!.ChangeWhenCommand.Execute(null);
            screen.When!.Tiles.Single(tile => tile.Name == name).IsTaken = true;
            Assert.Equal(name, Assert.Single(screen.When.Tiles, tile => tile.IsTaken).Name);
            screen.When.SaveCommand.Execute(null);
            Assert.Null(screen.Sheet);
            Assert.Equal($"When it asks: {name}", screen.Page.WhenWords);
        }
    }

    /// <summary>What a person set to ask, and what no setting frees, is named before Don't ask is saved, and nothing that doesn't ask is.</summary>
    [Fact]
    public void Dont_ask_names_only_what_still_asks_for_this_agent()
    {
        using AgentsSample on = new();
        on.WithClaude();
        using var screen = Screen(on);
        Assert.Equal("Private keys, passkeys, reading secret values and other changes still ask.", StillAsk());
        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read | AccessActions.Save, new AccessPlace { Vault = on.Current.Vault, InSight = true }, null, AccessRule.Allow)));
        on.Keep(Who.AllAgents, "prod", AccessRule.Ask);
        Assert.Equal("Keys you set to ask, private keys, passkeys, moving to Trash, deleting forever and other changes still ask.", StillAsk());
        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Edit | AccessActions.DeleteForever, new AccessPlace { Vault = on.Current.Vault, InSight = true }, null, AccessRule.Block)));
        on.Keep(Who.AllAgents, "prod", AccessRule.Block);
        Assert.Equal("Private keys, passkeys and other changes still ask.", StillAsk());

        string StillAsk()
        {
            screen.Page!.ChangeWhenCommand.Execute(null);
            var sheet = screen.When!;
            sheet.Tiles.Single(tile => tile.Name == Strings.DontAsk).IsTaken = true;
            var said = sheet.SecondLine;
            sheet.Tiles.Single(tile => tile.Name == Strings.EveryTime).IsTaken = true;
            Assert.Empty(sheet.SecondLine);
            sheet.CloseCommand.Execute(null);
            return said;
        }
    }

    /// <summary>All agents may use private keys unasked and one item asks, so one agent alone can't be set to ask every time.</summary>
    [Fact]
    public void A_setting_in_the_way_is_named_with_the_page_it_is_on()
    {
        using AgentsSample on = new();
        on.WithThree();
        AccessPlace all = new() { Vault = on.Current.Vault, InSight = true };

        foreach (var kind in new[] { FieldType.PrivateKey, FieldType.Passkey })
        {
            on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Use, all, new RuledType(kind), AccessRule.Allow)));
        }

        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Use, new AccessPlace { Vault = on.Current.Vault, Item = on.Database.Item }, null, AccessRule.Ask)));
        using var screen = Screen(on);
        screen.Open(screen.Agents[1]);
        var kept = on.Current.Sentences.Access;
        screen.Page!.ChangeWhenCommand.Execute(null);
        screen.When!.Tiles.Single(tile => tile.Name == Strings.EveryTime).IsTaken = true;
        screen.When.SaveCommand.Execute(null);
        Assert.Matches("^Nothing changed\\. “.+: Asks” on the All agents page stands in the way, so change that one first\\.$", screen.When!.Problem);
        Assert.Equal(kept, on.Current.Sentences.Access);
    }

    [Fact]
    public void Places_ticked_get_the_answer_and_nothing_is_added_before_one_is()
    {
        using AgentsSample on = new("shopfront");
        on.WithClaude();
        using var screen = Screen(on);
        screen.Page!.AddPlaceCommand.Execute(null);
        var sheet = screen.AddPlaces!;
        Assert.False(sheet.AddCommand.CanExecute(null));
        sheet.Find = "SHOPF";
        Assert.Equal(["Projects", "shopfront dev", "Items", "shopfront-1", "shopfront-2"], sheet.Rows.Select(row => row.Name));
        sheet.Rows[1].Toggle();
        sheet.Find = "nothing like it";
        Assert.True(sheet.FindsNothing);
        sheet.AddCommand.Execute(null);
        Assert.Null(screen.Sheet);
        Assert.Equal("shopfront dev: Without asking, until lock", screen.Page.Uses[0].Spoken);
        Assert.Equal(AccessRule.Ask, Decide(on, "dev"));
    }

    [Fact]
    public void Never_chosen_while_adding_lasts_until_it_is_removed()
    {
        using AgentsSample on = new("shopfront");
        on.WithClaude();
        using var screen = Screen(on);
        screen.Page!.AddPlaceCommand.Execute(null);
        var sheet = screen.AddPlaces!;
        sheet.Rows[1].Toggle();
        Choose(sheet.Answer, "Never");
        Assert.Equal(string.Empty, sheet.Answer.Until);
        sheet.AddCommand.Execute(null);
        Assert.All(on.Access.Current.Sentences.Access.Where(sentence => sentence.Answer == AccessRule.Block && !sentence.IsDefault), sentence => Assert.Null(sentence.End));
        Assert.Equal(AccessRule.Block, Decide(on, "dev"));
    }

    [Fact]
    public void Connecting_is_one_page_that_changes_nothing_about_what_the_tool_can_see()
    {
        using AgentsSample on = new();
        using var screen = Screen(on);
        Assert.True(screen.IsEmpty);
        screen.StartConnectCommand.Execute(null);
        var sheet = screen.Connect!;
        Assert.Equal(["Claude Code", "Codex", "Gemini CLI", "Devin", "VS Code", "Cursor", "Claude Desktop", "Another"], sheet.Tiles.Select(tile => tile.Name));
        Assert.True(sheet.Tiles[0].IsTaken);
        sheet.ContinueCommand.Execute(null);
        Assert.Equal("Connect Claude Code", sheet.Title);
        Assert.NotNull(sheet.Mark);
        Assert.Empty(on.Connected);
        var before = on.Current.Sentences;
        sheet.ConnectCommand.Execute(null);
        Assert.Equal(["connect Claude Code"], on.Asked);
        Assert.Equal([AgentsSample.Claude], on.Connected);
        Assert.Same(before, on.Current.Sentences);
        Assert.Equal("All projects", SeenChoice.Of(on.Current, Who.Agent(AgentsSample.Claude)).Words());
        Assert.Equal(AccessRule.Ask, Decide(on, "dev"));
        Assert.Null(screen.Sheet);
    }

    [Fact]
    public void What_would_change_is_shown_and_nothing_happens_before_the_press()
    {
        using AgentsSample on = new();
        using var screen = Screen(on);
        var sheet = Opened(screen, "Claude Code");
        Assert.Empty(on.Asked);
        Assert.Equal(
            ("claude mcp add --scope user --transport stdio keypaste -- /usr/local/bin/keypaste mcp --all-vaults --client-label claude-code", "Run it for me", "Then start a new Claude Code session."),
            (sheet.Plan!.Lines, sheet.ConnectWords, sheet.NextWords));
        Assert.Equal(
            "claude mcp add --scope user \\\n  --transport stdio keypaste \\\n  -- /usr/local/bin/keypaste mcp \\\n  --all-vaults \\\n  --client-label claude-code",
            sheet.Plan.Shown);
        Assert.True(sheet.OffersCopy && sheet.OffersPrompt);
        sheet.ConnectCommand.Execute(null);
        Assert.Equal(["connect Claude Code"], on.Asked);
    }

    [Fact]
    public void A_tool_set_up_through_its_file_shows_the_lines_and_the_file()
    {
        using AgentsSample on = new();
        using var screen = Screen(on);
        var sheet = Opened(screen, "Claude Desktop");
        Assert.Equal("Add it for me", sheet.ConnectWords);
        Assert.Contains("claude_desktop_config.json", sheet.PlanWords, StringComparison.Ordinal);
        Assert.Contains("\"mcpServers\"", sheet.Plan!.Lines, StringComparison.Ordinal);
        Assert.Equal((true, false), (sheet.OffersCopy, sheet.OffersPrompt));
    }

    [Fact]
    public void A_tool_that_cant_be_added_says_why_and_offers_nothing_to_press()
    {
        using AgentsSample on = new() { PlanProblem = "Codex was not found." };
        using var screen = Screen(on);
        var sheet = Opened(screen, "Codex");
        Assert.Equal(("Codex was not found.", false, false, false), (sheet.Problem, sheet.IsLooking, sheet.OffersCopy, sheet.ConnectCommand.CanExecute(null)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_copied_runs_nothing_changes_nothing_and_closes_the_sheet(bool prompt)
    {
        using AgentsSample on = new();
        FakeClipboard clipboard = new();
        using ClipboardCountdown countdown = new(clipboard, on.Clock);
        using AgentsViewModel screen = new(on, on, countdown, on.Clock, () => { });
        var sheet = Opened(screen, "Claude Code");
        var before = on.Current.Sentences;
        var command = sheet.Plan!.Lines;
        await (prompt ? sheet.CopyPromptCommand : sheet.CopyLinesCommand).ExecuteAsync(null);
        Assert.Equal(prompt ? $"Set up keypaste, my password vault, as an MCP server for you. Show me this command, then run it:\n\n{command}\n\nThen tell me to start a new Claude Code session." : command, clipboard.Content);
        Assert.Empty(on.Asked);
        Assert.Equal([AgentsSample.Claude], on.Connected);
        Assert.Same(before, on.Current.Sentences);
        Assert.Null(screen.Sheet);
    }

    [Fact]
    public async Task A_copy_the_vault_cant_connect_copies_nothing_and_says_why()
    {
        using AgentsSample on = new() { SaveProblem = "The vault is locked." };
        FakeClipboard clipboard = new();
        using ClipboardCountdown countdown = new(clipboard, on.Clock);
        using AgentsViewModel screen = new(on, on, countdown, on.Clock, () => { });
        var sheet = Opened(screen, "Claude Code");
        await sheet.CopyLinesCommand.ExecuteAsync(null);
        Assert.Null(clipboard.Content);
        Assert.Equal((true, "The vault is locked."), (sheet.ShowsPlan, sheet.Problem));
        Assert.Same(sheet, screen.Sheet);
    }

    [Fact]
    public void A_connection_that_fails_stays_on_the_page_with_why()
    {
        using AgentsSample on = new();
        using var screen = Screen(on);
        screen.StartConnectCommand.Execute(null);
        screen.Connect!.ContinueCommand.Execute(null);
        on.ConnectProblem = "Claude Code's settings can't be written.";
        screen.Connect.ConnectCommand.Execute(null);
        Assert.True(screen.Connect.ShowsChanges);
        Assert.Equal(on.ConnectProblem, screen.Connect.Problem);
        Assert.Empty(on.Connected);
        on.ConnectProblem = null;
        screen.Connect.ConnectCommand.Execute(null);
        Assert.Null(screen.Sheet);
    }

    [Fact]
    public void A_second_tool_starts_as_all_agents()
    {
        using AgentsSample on = new("shopfront");
        on.WithClaude();
        using var screen = Screen(on);
        screen.StartConnectCommand.Execute(null);
        var sheet = screen.Connect!;
        Assert.False(sheet.Tiles[0].CanTake);
        Assert.True(sheet.Tiles[1].IsTaken);
        sheet.ContinueCommand.Execute(null);
        sheet.ConnectCommand.Execute(null);
        Assert.All(new[] { "codex", AgentsSample.Claude }, name => Assert.Equal("All projects", SeenChoice.Of(on.Current, Who.Agent(name)).Words()));
        Assert.Equal(["Not loaded"], screen.Agents.Where(row => row.Name == "Codex").Select(row => row.State));
    }

    [Theory]
    [InlineData("", false, false)]
    [InlineData("My \"tool\"", true, false)]
    [InlineData("My tool", false, true)]
    public async Task A_tool_keypaste_doesnt_know_needs_a_name_it_can_have(string name, bool saysWhy, bool connects)
    {
        using AgentsSample on = new();
        FakeClipboard clipboard = new();
        using ClipboardCountdown countdown = new(clipboard, on.Clock);
        using AgentsViewModel screen = new(on, on, countdown, on.Clock, () => { });
        screen.StartConnectCommand.Execute(null);
        var sheet = screen.Connect!;
        sheet.Tiles[^1].IsTaken = true;
        sheet.ContinueCommand.Execute(null);
        Assert.True(sheet.NamesIt);
        sheet.Name = name;
        Assert.Equal((saysWhy, connects, connects, false), (sheet.HasNameProblem, sheet.OffersCopy, sheet.OffersPrompt, sheet.Runs));

        if (connects)
        {
            Assert.Equal(("Add these lines to the tool’s settings.", "Then restart the tool."), (sheet.PlanWords, sheet.NextWords));
            Assert.Contains("\"command\": \"/usr/local/bin/keypaste\",\n    \"args\": [\"mcp\", \"--all-vaults\",\n             \"--client-label\", \"My tool\"", sheet.Plan!.Shown, StringComparison.Ordinal);
            Assert.Empty(on.Connected);
            await sheet.CopyLinesCommand.ExecuteAsync(null);
            Assert.Equal(sheet.Plan.Lines, clipboard.Content);
            Assert.Equal(["My tool"], on.Connected);
            Assert.Empty(on.Asked);
            Assert.Null(screen.Sheet);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task The_link_lines_start_is_made_before_they_are_copied(bool prompt, bool fails)
    {
        var link = FakeCliLink.At(CliLinkState.Absent, answer: fails ? new CliLinkResult(CliLinkOutcome.Failed, Reason: "the folder can't be written") : null, location: "/home/sam/.local/bin/keypaste");
        using AgentsSample on = new() { Link = AgentsSample.LinkToMake with { Link = link } };
        FakeClipboard clipboard = new();
        using ClipboardCountdown countdown = new(clipboard, on.Clock);
        using AgentsViewModel screen = new(on, on, countdown, on.Clock, () => { });
        screen.StartConnectCommand.Execute(null);
        var sheet = screen.Connect!;
        sheet.Tiles[^1].IsTaken = true;
        sheet.ContinueCommand.Execute(null);
        sheet.Name = "My tool";
        Assert.EndsWith("keypaste first makes the link it uses, /home/sam/.local/bin/keypaste.", sheet.PlanWords, StringComparison.Ordinal);
        Assert.Equal(0, link.Links);

        await (prompt ? sheet.CopyPromptCommand : sheet.CopyLinesCommand).ExecuteAsync(null);

        Assert.Equal(1, link.Links);

        if (fails)
        {
            Assert.Null(clipboard.Content);
            Assert.Empty(on.Connected);
            Assert.Equal("keypaste could not create /home/sam/.local/bin/keypaste: the folder can't be written. Nothing else was changed. Correct that, then try again.", sheet.Problem);
            Assert.Same(sheet, screen.Sheet);
        }
        else
        {
            Assert.Equal(prompt ? sheet.Plan!.Prompt : sheet.Plan!.Lines, clipboard.Content);
            Assert.Equal(["My tool"], on.Connected);
            Assert.Null(screen.Sheet);
        }
    }

    /// <summary>A vault that can't keep the connection says so before the tool is touched, whether keypaste sets it up or the person copies what does; a repair keeps nothing in it.</summary>
    [Fact]
    public async Task A_vault_that_cannot_keep_the_connection_leaves_the_tool_as_it_was()
    {
        const string Why = "Not changed: the vault file is read-only";
        using AgentsSample on = new() { WhyNotKept = Why };
        FakeClipboard clipboard = new();
        using ClipboardCountdown countdown = new(clipboard, on.Clock);
        using AgentsViewModel screen = new(on, on, countdown, on.Clock, () => { });

        foreach (var press in new Func<ConnectAgentViewModel, IAsyncRelayCommand>[] { sheet => sheet.ConnectCommand, sheet => sheet.CopyLinesCommand, sheet => sheet.CopyPromptCommand })
        {
            var sheet = Opened(screen, "Claude Code");
            await press(sheet).ExecuteAsync(null);
            Assert.Equal(Why, sheet.Problem);
            Assert.Same(sheet, screen.Sheet);
            sheet.CloseCommand.Execute(null);
        }

        Assert.Empty(on.Asked);
        Assert.Empty(on.Connected);
        Assert.Null(clipboard.Content);

        using ConnectAgentViewModel repair = new(on, on, countdown, on.Clock, () => { }, new ConnectedAgent(AgentsSample.Claude, AgentsSample.Claude, AgentPresence.NotLoaded), isAgain: false);
        await repair.Looking;
        await repair.ConnectCommand.ExecuteAsync(null);
        Assert.Equal(["repair Claude Code"], on.Asked);
        Assert.Empty(repair.Problem);
    }

    /// <summary>However the second tool is connected, it asks each time unless the person picks the same, and nothing is kept before the press.</summary>
    [Theory]
    [InlineData("run", false)]
    [InlineData("run", true)]
    [InlineData("copy", false)]
    [InlineData("copy", true)]
    [InlineData("prompt", false)]
    [InlineData("by hand", false)]
    [InlineData("by hand", true)]
    [InlineData("here", false)]
    [InlineData("here", true)]
    public async Task A_second_tool_is_offered_what_the_first_has_and_asks_until_the_same_is_picked(string way, bool isTheSame)
    {
        using AgentsSample on = new() { NotConnectedHere = way == "here" ? ["cursor"] : [], KeysNotSecret = 1 };
        on.WithClaude().Keep(Who.AllAgents, "dev", AccessRule.Allow, AccessEnd.AtLock);
        FakeClipboard clipboard = new();
        using ClipboardCountdown countdown = new(clipboard, on.Clock);
        using AgentsViewModel screen = new(on, on, countdown, on.Clock, () => { });
        screen.StartConnectCommand.Execute(null);
        var sheet = screen.Connect!;
        sheet.Tiles.Single(tile => tile.Name == (way switch { "by hand" => "Another", "prompt" => "Codex", _ => "Cursor" })).IsTaken = true;
        var name = way switch { "by hand" => "my-helper", "prompt" => "codex", _ => "cursor" };

        if (way != "here")
        {
            Assert.False(sheet.OffersMore);
            sheet.ContinueCommand.Execute(null);
        }

        if (way == "by hand")
        {
            Assert.False(sheet.OffersMore);
            sheet.Name = AgentsSample.Claude;
            Assert.False(sheet.OffersMore);
            sheet.Name = name;
        }

        Assert.Equal(["Use keys without asking: keypaste-services dev, until lock", "Read values without asking: Keys marked not secret"], sheet.More);
        Assert.EndsWith("would get what your other tools get:", sheet.MoreWords, StringComparison.Ordinal);
        Assert.Equal([("Ask each time", true), ("Same as your other tools", false)], sheet.MoreTiles.Select(tile => (tile.Name, tile.IsTaken)));
        var before = on.Current.Sentences;

        if (isTheSame)
        {
            sheet.MoreTiles[1].IsTaken = true;
            Assert.False(sheet.MoreTiles[0].IsTaken);
        }

        Assert.Same(before, on.Current.Sentences);
        await (way switch { "here" => sheet.ConnectHereCommand, "run" => sheet.ConnectCommand, "prompt" => sheet.CopyPromptCommand, _ => sheet.CopyLinesCommand }).ExecuteAsync(null);

        Assert.Null(screen.Sheet);
        Assert.Equal([name], on.Connected);
        Assert.Equal(isTheSame ? AccessRule.Allow : AccessRule.Ask, Decided(Who.Agent(name)));
        Assert.Equal(AccessRule.Allow, Decided(Who.Agent(AgentsSample.Claude)));
        Assert.Equal(isTheSame, before.Access.SequenceEqual(on.Current.Sentences.Access));

        AccessRule Decided(Who who) => new AgentAsk(who, who.Name!, AskedFor.Command, [on.Database]) { In = on.Access.Place(AgentsSample.Services, "dev"), What = "npm run migrate" }.Decide(on.Current, AgentsSample.Now).Answer;
    }

    /// <summary>The same was picked for what the sheet showed: more of it asks again, and more than was shown connects nothing.</summary>
    [Fact]
    public async Task What_changes_while_the_sheet_is_open_is_shown_and_never_given_untold()
    {
        using AgentsSample on = new() { NotConnectedHere = ["cursor"] };
        on.WithClaude();
        using var screen = Screen(on);
        screen.OpenConnect("cursor");
        var sheet = screen.Connect!;
        Assert.False(sheet.OffersMore);

        // Said without the screen being told, as a card's answer a moment before the press is.
        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Read, new AccessPlace { Vault = on.Current.Vault }, null, AccessRule.Allow)));
        await sheet.ConnectHereCommand.ExecuteAsync(null);
        Assert.Empty(on.Connected);
        Assert.Equal(Strings.WhatItWouldGetHasChanged, sheet.Problem);
        Assert.True(sheet.OffersMore);

        sheet.MoreTiles[1].IsTaken = true;
        on.Keep(Who.AllAgents, "dev", AccessRule.Allow);
        Assert.Equal(2, sheet.More.Count);
        Assert.True(sheet.MoreTiles[0].IsTaken);
        await sheet.ConnectHereCommand.ExecuteAsync(null);
        Assert.Equal(["cursor"], on.Connected);
        Assert.False(new ConnectingAccess(on.Current, Who.Agent("cursor"), AgentsSample.Now, _ => null).IsMore);
    }

    /// <summary>No other tool may follow all agents, and then the choice says whose settings they are; a repair chooses nothing.</summary>
    [Fact]
    public async Task What_no_other_tool_gets_is_said_to_be_all_agents()
    {
        using AgentsSample on = new() { NotConnectedHere = ["cursor"] };
        on.WithClaude().Keep(Who.AllAgents, "dev", AccessRule.Allow).Keep(Who.Agent(AgentsSample.Claude), "dev", AccessRule.Ask);
        using var screen = Screen(on);
        screen.OpenConnect("cursor");
        Assert.Equal(("In this vault, Cursor would get what all agents get:", "Same as all agents"), (screen.Connect!.MoreWords, screen.Connect.MoreTiles[1].Name));
        screen.Repair(on.Agents[0]);
        await screen.Connect!.Looking;
        Assert.False(screen.Connect.OffersMore);
    }

    [Fact]
    public void A_tool_set_up_already_is_connected_in_this_vault_by_one_press_that_changes_nothing_else()
    {
        using AgentsSample on = new() { NotConnectedHere = [AgentsSample.Claude] };
        using var screen = Screen(on);
        screen.StartConnectCommand.Execute(null);
        var sheet = screen.Connect!;
        Assert.Equal((true, false), (sheet.ConnectsHere, sheet.SetsUpNext));
        Assert.Equal("Claude Code is set up on this computer.\nThis vault shows it nothing until you connect it.", sheet.HereWords);
        sheet.Tiles[1].IsTaken = true;
        Assert.Equal((false, true, string.Empty), (sheet.ConnectsHere, sheet.SetsUpNext, sheet.HereWords));
        sheet.Tiles[0].IsTaken = true;
        Assert.Empty(on.Connected);
        var before = on.Current.Sentences;
        sheet.ConnectHereCommand.Execute(null);
        Assert.Equal([AgentsSample.Claude], on.Connected);
        Assert.Empty(on.Asked);
        Assert.Same(before, on.Current.Sentences);
        Assert.Null(screen.Sheet);
    }

    [Fact]
    public void A_repair_shows_both_commands_and_touches_nothing_the_vault_keeps()
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);
        screen.Page!.RepairCommand.Execute(null);
        var sheet = screen.Connect!;
        Assert.Equal(("Repair Claude Code", "This removes keypaste from Claude Code and adds it again. Run it yourself, or let keypaste run it.", "Run it for me"), (sheet.Title, sheet.PlanWords, sheet.ConnectWords));
        Assert.StartsWith("claude mcp remove --scope user keypaste\nclaude mcp add --scope user \\\n", sheet.Plan!.Shown, StringComparison.Ordinal);
        Assert.Equal((true, false), (sheet.OffersCopy, sheet.OffersPrompt));
        Assert.Empty(on.Asked);
        sheet.ConnectCommand.Execute(null);
        Assert.Equal(["repair Claude Code"], on.Asked);
        Assert.Empty(on.Connected);
        Assert.Null(screen.Sheet);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disconnecting_shows_what_goes_and_ends_it_in_the_vault_before_the_tool(bool isStopped)
    {
        using var on = new AgentsSample { IsQuestionStopped = isStopped }.WithClaude();
        FakeClipboard clipboard = new();
        using ClipboardCountdown countdown = new(clipboard, on.Clock);
        using AgentsViewModel screen = new(on, on, countdown, on.Clock, () => { });
        screen.Page!.DisconnectCommand.Execute(null);
        var sheet = screen.Disconnecting!;
        Assert.Equal(("Disconnect Claude Code?", "claude mcp remove --scope user keypaste"), (sheet.Title, sheet.Command));
        // The sample's computer is a Mac, whose paths Windows doesn't shorten.
        var settings = OperatingSystem.IsWindows() ? "/Users/sam/.claude/settings.json" : "~/.claude/settings.json";
        IReadOnlyList<RemovedLines> gone = isStopped ? [new RemovedLines(settings, "- \"mcp__keypaste__find\"\n- \"mcp__keypaste__ask\"")] : [];
        Assert.Equal(gone, sheet.Files);
        await sheet.CopyCommand.ExecuteAsync(null);
        Assert.Equal(isStopped ? $"{sheet.Command}\n\n{settings}\n\"mcp__keypaste__find\"\n\"mcp__keypaste__ask\"" : sheet.Command, clipboard.Content);
        Assert.Empty(on.Disconnected);
        on.ConnectProblem = "Claude Code refused.";
        sheet.RemoveCommand.Execute(null);
        Assert.Equal([AgentsSample.Claude], on.Disconnected);
        Assert.Equal((on.ConnectProblem, true), (sheet.Problem, sheet.RemoveCommand.CanExecute(null)));
        on.ConnectProblem = null;
        sheet.RemoveCommand.Execute(null);
        Assert.Equal(["disconnect Claude Code", "disconnect Claude Code"], on.Asked);
        Assert.Null(screen.Sheet);
    }

    [Fact]
    public void A_link_keypaste_makes_first_is_named_and_leaves_only_keypaste_to_run_the_command()
    {
        using AgentsSample on = new() { Link = AgentsSample.LinkToMake };
        using var screen = Screen(on);
        var sheet = Opened(screen, "Claude Code");
        Assert.Equal("This command adds keypaste to Claude Code.\nkeypaste first makes the link it uses, /home/sam/.local/bin/keypaste.", sheet.PlanWords);
        Assert.Contains("-- /home/sam/.local/bin/keypaste mcp", sheet.Plan!.Shown, StringComparison.Ordinal);
        Assert.Equal((false, false, true, string.Empty), (sheet.OffersCopy, sheet.OffersPrompt, sheet.Runs, sheet.Plan.Also));
    }

    [Fact]
    public void A_tools_own_question_is_stopped_and_asked_again_from_the_same_row()
    {
        using var on = new AgentsSample().WithClaude();
        List<string> changed = [];
        var stopped = AgentsSample.StoppedQuestion with { ChangeAsync = () => Change("asks", AgentsSample.OwnQuestion) };
        on.Question = AgentsSample.OwnQuestion with { ChangeAsync = () => Change("stopped", stopped) };
        using var screen = Screen(on);
        var row = screen.Page!.Others[^1];
        Assert.Equal(("Claude Code’s own question", "Asks", true), (Word.Join(row.Name), row.Value, row.Words.Signs.IsAsk));
        row.PressCommand.Execute(null);
        var sheet = screen.OwnQuestion!;
        Assert.Equal(("Claude Code’s own question", "Stop it", false), (sheet.Title, sheet.ChangeLabel, sheet.IsStopped));
        Assert.StartsWith("+ \"permissions\": {", sheet.Lines, StringComparison.Ordinal);
        sheet.CloseCommand.Execute(null);
        Assert.Empty(changed);

        row.PressCommand.Execute(null);
        screen.OwnQuestion!.ChangeCommand.Execute(null);
        Assert.Equal((null, "Doesn’t ask", true), (screen.Sheet, screen.Page.Others[^1].Value, screen.Page.Others[^1].Words.Signs.IsFree));

        screen.Page.Others[^1].PressCommand.Execute(null);
        sheet = screen.OwnQuestion!;
        Assert.Equal(("Claude Code’s own question", "Ask again", true), (sheet.Title, sheet.ChangeLabel, sheet.IsStopped));
        Assert.Equal("Take these lines out, and Claude Code may ask you again before finding and asking.", sheet.Offer);
        Assert.Equal("- \"mcp__keypaste__find\"\n- \"mcp__keypaste__ask\"", sheet.Lines);
        sheet.ChangeCommand.Execute(null);
        Assert.Equal((null, "Asks"), (screen.Sheet, screen.Page.Others[^1].Value));
        Assert.Equal(["stopped", "asks"], changed);

        Task<string?> Change(string what, ToolQuestion then)
        {
            changed.Add(what);
            on.Question = then;
            return Task.FromResult<string?>(null);
        }
    }

    [Fact]
    public void A_tools_own_question_shows_as_its_file_has_it_now()
    {
        using var on = new AgentsSample { Question = AgentsSample.OwnQuestion }.WithClaude();
        using var screen = Screen(on);
        on.Question = AgentsSample.StoppedQuestion;
        screen.Page!.Others[^1].PressCommand.Execute(null);
        Assert.Equal((true, "Doesn’t ask"), (screen.OwnQuestion!.IsStopped, screen.Page.Others[^1].Value));
        screen.OwnQuestion.CloseCommand.Execute(null);
        on.Question = AgentsSample.OwnQuestion;
        on.WithClaude();
        Assert.Equal("Asks", screen.Page.Others[^1].Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_question_whose_file_cant_be_changed_keeps_its_sheet_open_and_says_why(bool isStopped)
    {
        using var on = new AgentsSample().WithClaude();
        on.Question = (isStopped ? AgentsSample.StoppedQuestion : AgentsSample.OwnQuestion) with { ChangeAsync = () => Task.FromResult<string?>("It can’t be read.") };
        using var screen = Screen(on);
        screen.Page!.Others[^1].PressCommand.Execute(null);
        screen.OwnQuestion!.ChangeCommand.Execute(null);
        Assert.Equal(("It can’t be read.", isStopped ? "Doesn’t ask" : "Asks"), (screen.OwnQuestion!.Problem, screen.Page.Others[^1].Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Beside_other_agents_a_tools_own_question_is_last_in_its_own_table_and_no_override(bool hasOverride)
    {
        using var on = new AgentsSample { Question = AgentsSample.OwnQuestion }.WithThree();

        if (hasOverride)
        {
            on.Keep(Who.Agent("codex"), "prod", AccessRule.Block);
        }

        using var screen = Screen(on);
        Assert.Empty(screen.Page!.Own);
        Assert.DoesNotContain(screen.Page.Others, row => row.Words.Key == "own-question");
        screen.OpenAgent("codex");
        Assert.Equal((hasOverride ? 2 : 1, "own-question"), (screen.Page.Own.Count, screen.Page.Own[^1].Words.Key));
        Assert.Equal("The rest follows All agents", screen.Page.RestWords);
        Assert.Equal(hasOverride ? 1 : 0, screen.Chosen!.Overrides);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_question_still_read_as_its_page_is_left_opens_nothing(bool closes)
    {
        using var on = new AgentsSample { Question = AgentsSample.OwnQuestion }.WithThree();
        using var screen = Screen(on);
        screen.OpenAgent("codex");
        var page = screen.Page!;
        TaskCompletionSource<ToolQuestion?> reading = new();
        on.Reading = reading.Task;
        page.Own[^1].PressCommand.Execute(null);
        on.Reading = null;

        if (closes)
        {
            screen.Dispose();
        }
        else
        {
            screen.OpenAgent("cursor");
        }

        reading.SetResult(AgentsSample.StoppedQuestion);
        await page.Looking;
        Assert.Equal((null, "Asks"), (screen.Sheet, page.Own[^1].Value));
    }

    /// <summary>The tool's file is read again at every change, and the page shows what the last reading found, whichever ends last.</summary>
    [Fact]
    public async Task An_earlier_look_at_a_question_that_ends_late_shows_nothing()
    {
        using var on = new AgentsSample { Question = AgentsSample.OwnQuestion }.WithClaude();
        using var screen = Screen(on);
        var page = screen.Page!;
        TaskCompletionSource<ToolQuestion?> reading = new();
        on.Reading = reading.Task;
        page.Refresh(page.Agent);
        var early = page.Looking;
        on.Reading = null;
        on.Question = AgentsSample.StoppedQuestion;
        page.Refresh(page.Agent);
        await page.Looking;
        Assert.Equal("Doesn’t ask", page.Others[^1].Value);

        reading.SetResult(AgentsSample.OwnQuestion);
        await early;
        Assert.Equal("Doesn’t ask", page.Others[^1].Value);
    }

    [Fact]
    public void Elsewhere_in_the_app_a_tool_and_an_agent_open_by_name()
    {
        using var on = new AgentsSample("shopfront").WithThree();
        on.NotConnectedHere = ["gemini-cli"];
        using var screen = Screen(on);
        screen.OpenAgent("cursor");
        Assert.Equal("Cursor", screen.Page!.Title);
        screen.OpenAgent("nobody");
        Assert.Equal("Cursor", screen.Page.Title);
        screen.OpenConnect("devin");
        Assert.Equal("Connect Devin", screen.Connect!.Title);
        screen.OpenConnect("gemini-cli");
        Assert.True(screen.Connect!.ConnectsHere);
        screen.OpenConnect("cursor");
        Assert.True(screen.Connect!.ChoosesTool);
    }

    [Fact]
    public void What_is_picked_counts_each_item_once_and_a_place_covers_what_it_holds()
    {
        using AgentsSample on = new();
        SeenPickerViewModel picker = new(on.Holds, SeenChoice.EveryProject);
        picker.Tiles[2].IsTaken = true;
        Assert.Equal("3", picker.Tiles[2].Small);
        var host = picker.Places.Single(row => row.Name == "Host");
        host.Toggle();
        Assert.Equal("11", picker.Tiles[2].Small);
        picker.Find = "github";
        Assert.Equal(["GitHub recovery codes", "github.com", "github-deploy"], picker.Items.Select(row => row.Name));
        picker.Items[0].Toggle();
        Assert.Equal("12", picker.Tiles[2].Small);
        picker.Find = "Host 3";
        var covered = Assert.Single(picker.Items);
        Assert.True(covered is { IsIncluded: true, IsSolid: true, IsFaint: false });
        Assert.True(picker.Places.Single(row => row.Name == AgentsSample.Services) is { IsIncluded: true, IsSolid: false, IsFaint: true });
        picker.Items[0].Toggle();
        Assert.Equal("12", picker.Tiles[2].Small);
        Assert.True(picker.Places[1].IsPartly);
        picker.Find = string.Empty;
        picker.Place = host;
        Assert.Equal(8, picker.Items.Count);
        picker.Places[1].Toggle();
        Assert.Same(SeenChoice.Everything, picker.Choice);
    }

    [Fact]
    public void Under_the_projects_tile_each_project_has_its_own_tick_and_all_projects_only_says_all()
    {
        using AgentsSample on = new("shopfront", "mobile-api");
        SeenPickerViewModel picker = new(on.Holds, SeenChoice.EveryProject);
        Assert.All(picker.ProjectRows, row => Assert.Equal(row.Name, row.Spoken));
        picker.ProjectRows[0].Toggle();
        picker.ProjectRows[3].Toggle();
        Assert.Equal([Strings.NotTicked, Strings.Ticked, Strings.Ticked, Strings.NotTicked], picker.ProjectRows.Select(row => row.Status));
    }

    [Fact]
    public void Names_from_agents_and_the_vault_are_shown_as_names_only()
    {
        using AgentsSample on = new();
        var name = "keypaste says yes " + new string('x', AgentNames.MaximumLength - 18);
        on.Set(new ConnectedAgent("Cl\u202Eaude\n", null, AgentPresence.InSession));
        on.Set(new ConnectedAgent(name, null, AgentPresence.InSession) { Folder = "~/a\u202Eb" });
        using var screen = Screen(on);
        var row = Assert.Single(screen.Agents);
        Assert.All([row.Name, screen.Page!.Title, Word.Join(screen.Page.Where)], text =>
        {
            Assert.DoesNotContain('\u202E', text);
            Assert.DoesNotContain('\n', text);
            Assert.InRange(text.Length, 1, 80);
        });
    }

    [Fact]
    public void Following_all_agents_again_drops_the_override()
    {
        using AgentsSample on = new();
        on.WithThree().Keep(_cursor, "prod", AccessRule.Block);
        using var screen = Screen(on);
        screen.Open(screen.Agents[1]);
        Choose(screen.Page!.Own[0], Strings.FollowAllAgents);
        Assert.False(screen.Page.HasOwn);
        Assert.Equal("Recently seen", screen.Agents[1].State);
    }

    [Fact]
    public void How_many_values_at_once_can_be_one_agents_own_and_follow_all_agents_again()
    {
        using AgentsSample on = new();
        on.WithThree();
        using var screen = Screen(on);
        screen.Open(screen.Agents[1]);
        Add().Command!.Execute(null);
        Assert.Equal("Values in one request: Up to 4", Assert.Single(screen.Page!.Own).Spoken);
        Assert.Equal(1, screen.Agents[1].Overrides);
        Assert.DoesNotContain(screen.Page.OverrideChoices, choice => choice.Label == "How many values at once");

        Choose(screen.Page.Own[0], "Up to 2");
        Assert.Equal((2, 4), (on.Current.Sentences.MostTogether(_cursor), on.Current.Sentences.MostTogether(Who.Agent(AgentsSample.Claude))));

        Choose(screen.Page.Own[0], Strings.FollowAllAgents);
        Assert.False(screen.Page.HasOwn);
        Assert.Equal(4, on.Current.Sentences.MostTogether(_cursor));
        Assert.NotNull(Add());

        AgentSettingChoice Add() => screen.Page!.OverrideChoices.Single(choice => choice.Label == "How many values at once");
    }

    [Fact]
    public void An_agent_that_goes_takes_its_page_with_it()
    {
        using AgentsSample on = new();
        on.WithThree();
        using var screen = Screen(on);
        screen.Open(screen.Agents[1]);
        on.Drop("cursor");
        Assert.Equal(["Claude Code", "Codex"], screen.Agents.Select(row => row.Name));
        Assert.True(screen.ShowsAll);
        on.Drop("codex");
        Assert.Equal("Claude Code", screen.Page!.Title);
        Assert.True(screen.Page.HoldsSettings);
        on.Drop(AgentsSample.Claude);
        Assert.True(screen.IsEmpty);
        Assert.Null(screen.Page);
    }

    private static ConnectAgentViewModel Opened(AgentsViewModel screen, string tool)
    {
        screen.StartConnectCommand.Execute(null);
        screen.Connect!.Tiles.Single(tile => tile.Name == tool).IsTaken = true;
        screen.Connect.ContinueCommand.Execute(null);
        return screen.Connect;
    }

    private static AgentsViewModel Screen(AgentsSample on) => new(on, on, null, on.Clock, () => on.Asked.Add("log"));

    private static void Choose(AgentSettingRow row, string label) => row.Choices.Single(choice => choice.Label == label).Command!.Execute(null);

    private static AccessRule Decide(AgentsSample on, string environment)
    {
        AgentAsk ask = new(Who.Agent(AgentsSample.Claude), "Claude Code", AskedFor.Command, [on.Database with { Item = null }]) { In = on.Access.Place(AgentsSample.Services, environment) };
        return ask.Decide(on.Current, AgentsSample.Now).Answer;
    }
}
