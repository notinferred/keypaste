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

    /// <summary>What is added for good is chosen by its folder too where two items have one title.</summary>
    [Fact]
    public void Two_items_of_one_title_are_added_by_their_folders()
    {
        using AgentsSample on = new();
        on.Northwind();
        on.Northwind("Personal");

        AddPlacesViewModel sheet = new("Add", AddPlacesViewModel.FoldersAndItems(on), 0, (DateTimeOffset.UnixEpoch, AllowTerms.OfAllAgents), (_, _, _) => Task.FromResult<string?>(null), () => { });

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

        Choose(screen.Page.Access.Everything[0], "Never");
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
        on.WithClaude().Keep(Who.AllAgents, "dev", AccessRule.Allow, AccessEnd.AtLock).Scope(Who.AllAgents, page => page.Turn(ScopeKind.ReadValues, isOn: true));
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

        Assert.Equal(["Use keys without asking: keypaste-services dev, until lock", "Read values without asking: Keys marked not secret", "Read values into the conversation"], sheet.More);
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
        using AgentsSample on = new("shopfront") { NotConnectedHere = ["cursor"] };
        on.WithClaude();
        using var screen = Screen(on);
        screen.OpenConnect("cursor");
        var sheet = screen.Connect!;
        Assert.False(sheet.OffersMore);

        // Said without the screen being told, as a card's answer a moment before the press is.
        var place = on.Access.Place("shopfront", "dev");
        on.Access.Keep(on.Current.With(new AccessSentence(AccessStatement.NewId(), Who.AllAgents, AccessActions.Use, new AccessPlace { Vault = on.Current.Vault, Project = place.ProjectId, Stage = place.EnvironmentId }, null, AccessRule.Allow)));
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
        Assert.False(new ConnectingAccess(on.Current, Who.Agent("cursor"), on.Contents, AgentsSample.Now).IsMore);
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
        var row = screen.Page!.Access.Also[^1];
        Assert.Equal(("Claude Code’s own question", "Asks", true), (Word.Join(row.Name), row.Value, row.Words.Signs.IsAsk));
        row.PressCommand.Execute(null);
        var sheet = screen.OwnQuestion!;
        Assert.Equal(("Claude Code’s own question", "Stop it", false), (sheet.Title, sheet.ChangeLabel, sheet.IsStopped));
        Assert.StartsWith("+ \"permissions\": {", sheet.Lines, StringComparison.Ordinal);
        sheet.CloseCommand.Execute(null);
        Assert.Empty(changed);

        row.PressCommand.Execute(null);
        screen.OwnQuestion!.ChangeCommand.Execute(null);
        Assert.Equal((null, "Doesn’t ask", true), (screen.Sheet, screen.Page.Access.Also[^1].Value, screen.Page.Access.Also[^1].Words.Signs.IsFree));

        screen.Page.Access.Also[^1].PressCommand.Execute(null);
        sheet = screen.OwnQuestion!;
        Assert.Equal(("Claude Code’s own question", "Ask again", true), (sheet.Title, sheet.ChangeLabel, sheet.IsStopped));
        Assert.Equal("Take these lines out, and Claude Code may ask you again before finding and asking.", sheet.Offer);
        Assert.Equal("- \"mcp__keypaste__find\"\n- \"mcp__keypaste__ask\"", sheet.Lines);
        sheet.ChangeCommand.Execute(null);
        Assert.Equal((null, "Asks"), (screen.Sheet, screen.Page.Access.Also[^1].Value));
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
        screen.Page!.Access.Also[^1].PressCommand.Execute(null);
        Assert.Equal((true, "Doesn’t ask"), (screen.OwnQuestion!.IsStopped, screen.Page.Access.Also[^1].Value));
        screen.OwnQuestion.CloseCommand.Execute(null);
        on.Question = AgentsSample.OwnQuestion;
        on.WithClaude();
        Assert.Equal("Asks", screen.Page.Access.Also[^1].Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_question_whose_file_cant_be_changed_keeps_its_sheet_open_and_says_why(bool isStopped)
    {
        using var on = new AgentsSample().WithClaude();
        on.Question = (isStopped ? AgentsSample.StoppedQuestion : AgentsSample.OwnQuestion) with { ChangeAsync = () => Task.FromResult<string?>("It can’t be read.") };
        using var screen = Screen(on);
        screen.Page!.Access.Also[^1].PressCommand.Execute(null);
        screen.OwnQuestion!.ChangeCommand.Execute(null);
        Assert.Equal(("It can’t be read.", isStopped ? "Doesn’t ask" : "Asks"), (screen.OwnQuestion!.Problem, screen.Page.Access.Also[^1].Value));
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
        Assert.Empty(screen.Page!.Access.Own);
        Assert.DoesNotContain(screen.Page.Access.Also, row => row.Words.Key == "own-question");
        screen.OpenAgent("codex");
        Assert.Equal((hasOverride ? 2 : 1, "own-question"), (screen.Page.Access.Own.Count, screen.Page.Access.Own[^1].Words.Key));
        Assert.Equal("The rest follows All agents", screen.Page.Access.RestWords);
        Assert.Equal(hasOverride ? 1 : 0, Assert.IsType<AgentListRow>(screen.Chosen).Overrides);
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
        page.Access.Own[^1].PressCommand.Execute(null);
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
        Assert.Equal((null, "Asks"), (screen.Sheet, page.Access.Own[^1].Value));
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
        Assert.Equal("Doesn’t ask", page.Access.Also[^1].Value);

        reading.SetResult(AgentsSample.OwnQuestion);
        await early;
        Assert.Equal("Doesn’t ask", page.Access.Also[^1].Value);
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

    [Theory]
    [InlineData("dev", "keypaste-services dev")]
    [InlineData("gone", null)]
    public void The_row_that_decides_a_request_is_opened_and_marked(string environment, string? marked)
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var screen = Screen(on);
        screen.Tabs.Chosen = AgentTab.Scope;
        var place = Use(on, "dev");
        screen.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Access = [environment == "dev" ? place : place with { Place = place.Place with { Project = "gone", Stage = "gone" } }] });
        Assert.Equal(AgentTab.Access, screen.Tabs.Chosen);
        Assert.Equal(marked is null ? [] : [marked], Marked(screen));
        Assert.Equal(Marked(screen), screen.Page!.Access.TakeReached().Select(row => row.FullName));
        Assert.Empty(screen.Page.Access.Reached);
    }

    /// <summary>An item nothing is said of goes by its environment, and a vault-wide row never stands in for one place.</summary>
    [Fact]
    public void What_has_no_row_of_its_own_marks_the_nearest_row_over_it()
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        var northwind = on.Northwind();
        on.Scope(Who.Agent(AgentsSample.Claude), page => page.Turn(ScopeKind.Everything, isOn: true));
        using var screen = Screen(on);
        var dev = Use(on, "dev");
        screen.OpenSettings(new DecidingSettings(AgentsSample.Claude)
        {
            Access = [dev with { Place = dev.Place with { Item = on.Database.Item } }, new AccessSetting(AccessActions.Use, new AccessPlace { Vault = on.Current.Vault, Item = northwind.Item })],
        });
        Assert.Equal(2, Marked(screen).Count);
        Assert.Equal("keypaste-services dev", Marked(screen)[0]);
        Assert.DoesNotContain(screen.Page!.Access.Everything, row => row.IsMarked);
    }

    [Fact]
    public void Two_projects_rows_are_both_marked_until_the_page_marks_nothing()
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var screen = Screen(on);
        screen.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Access = [Use(on, "dev", "shopfront"), Use(on, "dev")] });
        Assert.Equal(["keypaste-services dev", "shopfront dev"], Marked(screen));
        Assert.All(screen.Page!.Access.Projects.Where(row => row.IsMarked), row => Assert.Equal(Strings.DecidesTheRequest, row.Help));
        Choose(screen.Page.Access.Projects.First(row => row.IsMarked), "Never");
        Assert.Equal(2, Marked(screen).Count);
        screen.Page.Access.Unmark();
        Assert.Empty(Marked(screen));
    }

    /// <summary>A private key is given only by naming it, so its own row decides and never that of the items it is among.</summary>
    [Theory]
    [InlineData(AccessActions.Use, "Private keys and passkeys")]
    [InlineData(AccessActions.Save, "Save keys it was given")]
    public void Each_kind_of_request_marks_its_own_row(AccessActions actions, string name)
    {
        using var on = new AgentsSample().WithClaude();
        on.Holding(ItemKind.SshKey, string.Empty, "Deploy key").Scope(Who.Agent(AgentsSample.Claude), page => page.Turn(ScopeKind.Everything, isOn: true));
        using var screen = Screen(on);
        screen.OpenSettings(new DecidingSettings(AgentsSample.Claude)
        {
            Access = [new AccessSetting(actions, new AccessPlace { Vault = on.Current.Vault, Item = on.Contents.Items[^1].Id }) { Kind = new RuledType(FieldType.PrivateKey) }],
        });
        var marked = Assert.Single(screen.Page!.Access.Also, row => row.IsMarked);
        Assert.Equal(name, marked.FullName);
        Assert.Single(screen.Page.Access.Reached);
    }

    /// <summary>The tool's own page opens even where its answer comes from all agents, whose settings no request's page changes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void With_several_agents_the_row_is_on_the_tools_own_page(bool hasOwn)
    {
        using var on = new AgentsSample().WithThree();

        if (hasOwn)
        {
            on.Keep(Who.Agent("codex"), "dev", AccessRule.Block);
        }

        using var screen = Screen(on);
        screen.OpenSettings(new DecidingSettings("codex") { Access = [Use(on, "dev")] });
        Assert.Equal(("codex", false), (screen.Page?.Agent?.Name, screen.ShowsAll));
        var row = Assert.Single(screen.Page!.Access.Own);
        Assert.Equal(("keypaste-services dev", true), (row.FullName, row.IsMarked));
        Assert.Equal(hasOwn ? "Never" : "Asks", row.Value);
        Assert.Equal(hasOwn ? string.Empty : Strings.FollowsAllAgents, row.Except);
        Assert.Same(row, Assert.Single(screen.Page.Access.TakeReached()));

        screen.Page.DismissRequestCommand.Execute(null);
        Assert.Equal(hasOwn, screen.Page.Access.HasOwn);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_is_picked_for_a_request_is_set_for_its_tool_alone(bool isAmongSeveral)
    {
        using var on = isAmongSeveral ? new AgentsSample().WithThree() : new AgentsSample().WithClaude();
        using var screen = Screen(on);
        screen.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Access = [Use(on, "dev")] });
        var all = on.Current.Sentences.Access.Where(said => said.Who == Who.AllAgents).ToList();
        var rows = screen.Page!.Access;
        Choose(rows.Own.Concat(rows.Projects).Single(row => row.IsMarked), "Never");
        Assert.Equal(all, on.Current.Sentences.Access.Where(said => said.Who == Who.AllAgents));
        Assert.Equal(AccessRule.Block, Assert.Single(on.Current.Sentences.Access, said => said.Who == Who.Agent(AgentsSample.Claude)).Answer);
        Assert.Single(rows.Own.Concat(rows.Projects), row => row.IsMarked);
    }

    /// <summary>Where the page has no row, it opens with nothing marked; an agent that isn't there changes nothing.</summary>
    [Fact]
    public void A_row_that_is_nowhere_opens_the_agents_page_unmarked()
    {
        using var on = new AgentsSample().WithThree();
        using var screen = Screen(on);
        AccessSetting gone = new(AccessActions.Use, new AccessPlace { Vault = on.Current.Vault, Project = "gone" });
        screen.OpenSettings(new DecidingSettings("codex") { Access = [gone] });
        Assert.Equal(("codex", false), (screen.Page?.Agent?.Name, screen.ShowsAll));
        Assert.Empty(screen.Page!.Access.Reached);

        var page = screen.Page;
        screen.OpenSettings(new DecidingSettings("nobody") { Access = [Use(on, "dev")] });
        Assert.Same(page, screen.Page);
        Assert.Empty(Marked(screen));
    }

    [Fact]
    public void A_sheet_closes_for_the_settings_and_leaving_the_page_forgets_the_mark()
    {
        using var on = new AgentsSample().WithThree();
        using var screen = Screen(on);
        screen.StartConnectCommand.Execute(null);
        screen.OpenSettings(new DecidingSettings("codex") { Access = [Use(on, "dev")] });
        Assert.Null(screen.Sheet);
        Assert.Single(screen.Page!.Access.Own);
        screen.OpenAgent("cursor");
        screen.OpenAgent("codex");
        Assert.Empty(screen.Page.Access.Own);
    }

    [Fact]
    public void What_hides_a_project_is_marked_in_its_list()
    {
        using var on = new AgentsSample("shopfront").WithClaude();
        using var screen = Screen(on);
        var project = on.Access.Place(AgentsSample.Services, "dev").ProjectId;
        screen.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Scope = [new ScopeSetting(ScopeKind.Projects, project)] });
        Assert.Equal(AgentTab.Scope, screen.Tabs.Chosen);
        var row = Assert.IsType<SeenRow>(Assert.Single(screen.Page!.Scope.TakeReached()));
        Assert.Equal((true, project), (row.IsMarked, row.Id));
        Assert.EndsWith(Strings.DecidesTheRequest, row.Status, StringComparison.Ordinal);
        Assert.True(screen.Page.Scope.Kinds[0].IsOpen);
        Assert.False(screen.Page.Scope.Kinds[0].IsMarked);

        screen.OpenSettings(new DecidingSettings(AgentsSample.Claude) { Scope = [new ScopeSetting(ScopeKind.Projects, "gone")] });
        Assert.Same(screen.Page.Scope.Kinds[0], Assert.Single(screen.Page.Scope.TakeReached()));
        Assert.True(screen.Page.Scope.Kinds[0].IsMarked);
        Assert.False(row.IsMarked);
    }

    /// <summary>The switches an agent shares with all show on its own page for a request, and turning one is for it alone.</summary>
    [Theory]
    [InlineData(ScopeKind.Notes)]
    [InlineData(ScopeKind.ReadValues)]
    public void Scope_an_agent_shares_with_all_is_switched_for_it_alone(ScopeKind kind)
    {
        using var on = new AgentsSample().WithThree();
        using var screen = Screen(on);
        var before = new AgentScopePage(on, Who.AllAgents, on.Contents).Switches;
        screen.OpenSettings(new DecidingSettings("codex") { Scope = [new ScopeSetting(kind)] });
        Assert.Equal(("codex", false), (screen.Page?.Agent?.Name, screen.ShowsAll));
        var scope = screen.Page!.Scope;
        Assert.Equal((kind != ScopeKind.ReadValues, kind == ScopeKind.ReadValues), (scope.ShowsRows, scope.ShowsReading));
        var row = Assert.IsType<ScopeRow>(Assert.Single(scope.TakeReached()));
        Assert.True(row.IsMarked);
        var wasOn = row.IsOn;
        row.Turn!();
        Assert.NotEqual(wasOn, row.IsOn);
        Assert.Equal(before, new AgentScopePage(on, Who.AllAgents, on.Contents).Switches);

        scope.FollowAllCommand.Execute(null);
        scope.FollowAllReadingCommand.Execute(null);
        screen.Page.DismissRequestCommand.Execute(null);
        Assert.False(scope.ShowsRows || scope.ShowsReading);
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
        Assert.False(screen.Page.Access.IsBesideAll);
        on.Drop(AgentsSample.Claude);
        Assert.True(screen.IsEmpty);
        Assert.Null(screen.Page);
    }

    /// <summary>A Never set on a card for what has no page is under the agents, with the way back, and one for a connected tool is on its page alone.</summary>
    [Fact]
    public void What_is_refused_and_has_no_page_is_listed_under_the_agents()
    {
        using var on = new AgentsSample().WithClaude();
        using var screen = Screen(on);
        Assert.Equal(["Claude Code, In session"], Listed(screen));

        on.Refusing(Who.Agent(AgentsSample.Claude), Who.Agent("gemini-cli"), Who.Unnamed, Who.Agent("a-new-tool"));
        Assert.Equal(["Claude Code, In session", "Set to Never", "a-new-tool, Never", "Gemini CLI, Never", "Tools with no name, Never"], Listed(screen));
        Assert.Equal("1", screen.Count);
        Assert.Equal("Claude Code", screen.Page!.Title);

        on.Set(new ConnectedAgent("gemini-cli", "gemini-cli", AgentPresence.Seen));
        Assert.Equal(["a-new-tool, Never", "Tools with no name, Never"], Listed(screen)[^2..]);
        on.Drop("gemini-cli");
        on.Drop(AgentsSample.Claude);
        Assert.Equal(["Set to Never", "a-new-tool, Never", "Claude Code, Never", "Gemini CLI, Never", "Tools with no name, Never"], Listed(screen));
        Assert.True(screen.IsEmpty);
    }

    [Fact]
    public void A_refused_tools_page_says_what_it_is_and_connects_it()
    {
        var name = "customer-notifications-gateway-" + new string('x', AgentNames.MaximumLength - 31);
        using var on = new AgentsSample().WithClaude().Refusing(Who.Agent("gemini-cli"), Who.Agent(name), Who.Unnamed);
        using var screen = Screen(on);
        Open(screen, "Gemini CLI");
        Assert.Null(screen.Page);
        Assert.Equal("gemini", screen.Refused!.Mark);
        Assert.Equal("Not connected. Any program can use this name", screen.Refused.About);
        Assert.Equal("When it asks: Never, Refuses everything using this name", Assert.Single(screen.Refused.WhenItAsks).Spoken);
        Assert.Equal(["Asks", "Never"], screen.Refused.WhenItAsks[0].Choices.Select(choice => choice.Label));
        screen.Refused.ConnectCommand.Execute(null);
        Assert.Contains("Gemini CLI", screen.Connect!.Title, StringComparison.Ordinal);
        screen.Show(null);

        Open(screen, name);
        screen.Refused.ConnectCommand.Execute(null);
        Assert.Equal(name, screen.Connect!.Name);
        screen.Show(null);

        Open(screen, "Tools with no name");
        Assert.Equal("Not connected. Any program can ask without a name", screen.Refused.About);
        Assert.Equal("When it asks: Never, Refuses every tool that gives no name", screen.Refused.WhenItAsks[0].Spoken);
        screen.Refused.ConnectCommand.Execute(null);
        Assert.NotEmpty(screen.Connect!.Tiles);

        screen.OpenAgent(AgentsSample.Claude);
        Assert.Null(screen.Refused);
        Assert.Equal("Claude Code", screen.Page!.Title);
    }

    /// <summary>The row below takes its place, or else the one above, and an agent's own Never stays.</summary>
    [Fact]
    public void Asks_takes_a_refused_tool_off_the_list_and_chooses_its_neighbor()
    {
        using var on = new AgentsSample().WithClaude().Refusing(Who.Agent(AgentsSample.Claude), Who.Agent("gemini-cli"), Who.Agent("a-new-tool"), Who.Unnamed);
        using var screen = Screen(on);
        Open(screen, "Gemini CLI");
        Asks(screen);
        Assert.Equal("Tools with no name", screen.Refused!.Name);
        Assert.Equal("Gemini CLI: Asks", screen.Said);
        Assert.False(screen.ShowsDetail);
        Asks(screen);
        Assert.Equal("a-new-tool", screen.Refused.Name);
        Asks(screen);
        Assert.Equal(["Claude Code, In session"], Listed(screen));
        Assert.Same(screen.Agents[0], screen.Chosen);
        Assert.Equal("Claude Code", screen.Page!.Title);
        Assert.Equal(AgentsSample.Claude, Assert.Single(on.Current.Sentences.Access, said => said is { IsDefault: false, Answer: AccessRule.Block }).Who.Name);

        static void Asks(AgentsViewModel screen) => Choose(screen.Refused!.WhenItAsks[0], "Asks");
    }

    /// <summary>Asks holds where all agents get Never for everything, and says so where a narrower Never of theirs still refuses.</summary>
    [Theory]
    [InlineData("gemini-cli", "Gemini CLI", false)]
    [InlineData("gemini-cli", "Gemini CLI", true)]
    [InlineData(null, "Tools with no name", false)]
    [InlineData(null, "Tools with no name", true)]
    public void Asks_tells_what_all_agents_Never_leaves_of_it(string? tool, string name, bool isNarrowerToo)
    {
        const string Stays = "It asks each time. What you set to Never stays.";
        var who = tool is null ? Who.Unnamed : Who.Agent(tool);
        using var on = new AgentsSample().WithClaude().Refusing(who);
        using var screen = Screen(on);
        Open(screen, name);
        Assert.Equal("It asks you each time", Under());

        on.Answer(Who.AllAgents, AccessNodeKind.Everything, AccessRule.Block);

        if (isNarrowerToo)
        {
            on.Answer(Who.AllAgents, AccessNodeKind.Projects, AccessRule.Block);
        }

        Assert.Equal(isNarrowerToo ? Stays : "It asks you each time", Under());
        Choose(screen.Refused!.WhenItAsks[0], "Asks");
        Assert.Equal($"{name}: Asks{(isNarrowerToo ? $". {Stays}" : string.Empty)}", screen.Said);
        Assert.False(screen.HasRefused);
        Assert.Equal(isNarrowerToo ? AccessRule.Block : AccessRule.Ask, Decided(who));
        Assert.Equal(AccessRule.Block, Decided(Who.Agent("another-tool")));

        string Under() => screen.Refused!.WhenItAsks[0].Choices[0].Under;

        AccessRule Decided(Who asks) =>
            new AgentAsk(asks, name, AskedFor.Command, [on.Database]) { In = on.Access.Place(AgentsSample.Services, "dev"), What = "npm run migrate" }.Decide(on.Current, AgentsSample.Now).Answer;
    }

    [Fact]
    public void A_refused_tool_that_is_connected_keeps_its_page_in_view()
    {
        using var on = new AgentsSample().WithClaude().Refusing(Who.Agent("gemini-cli"), Who.Unnamed);
        using var screen = Screen(on);
        Open(screen, "Gemini CLI");
        on.Set(new ConnectedAgent("gemini-cli", "gemini-cli", AgentPresence.Seen));
        Assert.Equal("gemini-cli", screen.Page?.Agent?.Name);
        Assert.True(screen.ShowsDetail);
        Assert.Null(screen.Refused);
    }

    private static List<string> Listed(AgentsViewModel screen) => [.. screen.Rows.Select(row => (row as IAgentsRow)?.Spoken ?? (string)row)];

    private static void Open(AgentsViewModel screen, string refused) => screen.Open(screen.Rows.OfType<RefusedTool>().Single(row => row.Name == refused));

    private static ConnectAgentViewModel Opened(AgentsViewModel screen, string tool)
    {
        screen.StartConnectCommand.Execute(null);
        screen.Connect!.Tiles.Single(tile => tile.Name == tool).IsTaken = true;
        screen.Connect.ContinueCommand.Execute(null);
        return screen.Connect;
    }

    private static AgentsViewModel Screen(AgentsSample on)
    {
        AgentsViewModel screen = new(on, on, null, on.Clock, () => on.Asked.Add("log"));
        screen.Tabs.Chosen = AgentTab.Access;
        return screen;
    }

    private static AccessSetting Use(AgentsSample on, string environment, string project = AgentsSample.Services)
    {
        var place = on.Access.Place(project, environment);
        return new(AccessActions.Use, new AccessPlace { Vault = on.Current.Vault, Project = place.ProjectId, Stage = place.EnvironmentId });
    }

    private static List<string> Marked(AgentsViewModel screen)
    {
        var access = screen.Page!.Access;
        return [.. access.Everything.Concat(access.Projects).Concat(access.Outside).Concat(access.Also).Concat(access.Rest).Concat(access.Own).Where(row => row.IsMarked).Select(row => row.FullName)];
    }

    private static void Choose(AgentSettingRow row, string label) => row.Choices.Single(choice => choice.Label == label).Command!.Execute(null);

    private static AccessRule Decide(AgentsSample on, string environment)
    {
        AgentAsk ask = new(Who.Agent(AgentsSample.Claude), "Claude Code", AskedFor.Command, [on.Database with { Item = null }]) { In = on.Access.Place(AgentsSample.Services, environment) };
        return ask.Decide(on.Current, AgentsSample.Now).Answer;
    }
}
