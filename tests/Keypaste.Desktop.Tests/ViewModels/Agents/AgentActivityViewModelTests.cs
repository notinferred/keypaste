using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>
/// Agents lists what the app's session authority holds, the AI tools found on this computer with the agents
/// that asked, and what the audit file says was answered since the unlock, over the app's real endpoint, and
/// says so when any of it cannot be read. Nothing on it answers a request.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AgentActivityViewModelTests
{
    private static readonly TimeSpan _connect = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_request_in_front_of_a_person_is_listed_and_counts_down()
    {
        await using var app = await App.StartAsync();
        app.Person.Hold = true;

        var pending = app.RequestAsync();
        await app.Person.Waiting.WaitAsync(_connect, Token);

        using var model = app.Model();

        var waiting = Assert.Single(model.Waiting);
        Assert.Equal("example · password", waiting.What);
        Assert.Equal("claude-code · label ci-probe", waiting.Who);
        Assert.Equal("answered for you in 45 s", waiting.Left);
        Assert.Equal("Denies in 0:45", waiting.LeftText);
        Assert.True(model.HasWaiting);
        Assert.True(model.IsAvailable);

        app.Clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal("answered for you in 40 s", Assert.Single(model.Waiting).Left);

        app.Clock.Advance(TimeSpan.FromSeconds(40));
        await pending.WaitAsync(_connect, Token);
        model.Refresh();

        Assert.Empty(model.Waiting);
        Assert.True(model.NothingWaiting);
    }

    [Fact]
    public async Task A_waiting_linked_set_is_listed_with_each_field()
    {
        await using var app = await App.StartAsync(vault =>
            vault.UpdateEntry(new VaultEntry { Title = "example", Password = TempVault.ExamplePassword, Url = "https://example.com" }));
        app.Person.Hold = true;

        var pending = app.RequestSetAsync();
        await app.Person.Waiting.WaitAsync(_connect, Token);

        using var model = app.Model();

        var waiting = Assert.Single(model.Waiting);
        Assert.Equal("example · password, example · url", waiting.Asked);
        Assert.Equal("claude-code · label ci-probe", waiting.Who);
        Assert.Equal("Denies in 0:45", waiting.LeftText);

        app.Clock.Advance(TimeSpan.FromSeconds(45));
        await pending.WaitAsync(_connect, Token);
        model.Refresh();

        Assert.Empty(model.Waiting);
    }

    [Fact]
    public async Task A_waiting_save_is_listed_with_its_place()
    {
        await using var app = await App.StartAsync();
        app.Person.Hold = true;

        var pending = app.SaveAsync();
        await app.Person.Waiting.WaitAsync(_connect, Token);

        using var model = app.Model();

        var waiting = Assert.Single(model.Waiting);
        Assert.Equal("Save API_TOKEN in example", waiting.Asked);
        Assert.Equal("claude-code · label ci-probe", waiting.Who);
        Assert.Equal("Denies in 0:45", waiting.LeftText);

        app.Clock.Advance(TimeSpan.FromSeconds(45));
        await pending.WaitAsync(_connect, Token);
        model.Refresh();

        Assert.Empty(model.Waiting);
    }

    [Fact]
    public void Without_an_authority_nothing_is_read_and_the_screen_says_so()
    {
        using var home = new TempAuditHome();
        using var model = new AgentActivityViewModel(null, home.Home, new ManualClock(AppClock.Start));

        Assert.True(model.IsUnavailable);
        Assert.Empty(model.Waiting);
        Assert.False(model.NothingWaiting);
    }

    /// <summary>
    /// Show the prompt asks the authority to bring the prompt forward and answers nothing: the request still waits.
    /// With no window on screen, as here, the person is told the prompt is no longer open.
    /// </summary>
    [Fact]
    public async Task Show_the_prompt_asks_the_authority_and_leaves_the_request_waiting()
    {
        await using var app = await App.StartAsync();
        app.Person.Hold = true;
        var pending = app.RequestAsync();
        await app.Person.Waiting.WaitAsync(_connect, Token);
        List<string> said = [];
        using var model = new AgentActivityViewModel(app.Authority, app.Fixture.Home, app.Clock, toast: (message, _) => said.Add(message));

        Assert.True(model.ShowPromptCommand.CanExecute(null));
        model.ShowPromptCommand.Press();

        Assert.Equal(["The prompt window is no longer open."], said);
        Assert.Single(model.Waiting);
        Assert.False(pending.IsCompleted);
        Assert.Equal(1, app.Person.Asked);

        app.Clock.Advance(TimeSpan.FromSeconds(45));
        await pending.WaitAsync(_connect, Token);
        model.Refresh();

        Assert.False(model.ShowPromptCommand.CanExecute(null));
    }

    /// <summary>A row listed only while its settings are open goes on saying what is true of it: once its bridge leaves, it is no longer in use.</summary>
    [Fact]
    public async Task A_row_kept_for_its_open_settings_stays_current_after_its_bridge_leaves()
    {
        await using var app = await App.StartAsync();
        using var model = app.Model();
        await using var bridge = await app.ConnectAsync(new AttachClient("helper", "1.0", "helper"));
        app.Clock.Advance(TimeSpan.FromSeconds(1));

        var helper = model.Rows.Single(row => row.Key == "helper");
        Assert.Equal(("in use now", true), (helper.Status, helper.IsLive));
        helper.IsOpen = true;

        await bridge.DisposeAsync();
        await Eventually.HoldsAsync(() => !app.Authority.Clients.Any(client => client.Label == "helper"), _connect, "the hung-up bridge stayed connected");

        app.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Same(helper, model.Rows.Single(row => row.Key == "helper"));
        Assert.Equal(("hasn't asked in the last 30 days", false), (helper.Status, helper.IsLive));
    }

    /// <summary>Agents looks for the tools once when it opens, never on its ticks, and a look still running ends with the screen.</summary>
    [Fact]
    public async Task The_tools_are_looked_for_once_when_the_screen_opens_and_the_look_ends_with_it()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools().ClaudeCode(connected: true);
        List<Action> posted = [];
        var post = posted.Add;

        var closed = app.Model(tools.Connector(), post);
        Assert.True(closed.IsLooking);
        await closed.Looking.WaitAsync(_connect, Token);
        closed.Dispose();
        posted.ForEach(found => found());

        Assert.DoesNotContain(closed.Rows, row => row.Presence is not null);

        using var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);

        Assert.False(model.IsLooking);
        Assert.False(model.IsEmpty);
        var claude = model.Rows.Single(row => row.Key == "claude-code");
        Assert.Equal(("Claude Code", "Connected", true), (claude.Title, claude.Status, claude.IsLive));

        var looks = CountLooks(model);
        app.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(0, looks());
    }

    /// <summary>
    /// Another program starts only when the person picks it (THREATS T-40): opening Agents and the Connect sheet finds the tools and starts
    /// none, ticking a tool starts that one alone, and looking again once it is connected starts no other.
    /// </summary>
    [Fact]
    public async Task No_tool_is_started_until_the_person_ticks_it_and_then_only_that_one()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools().ClaudeCode(connected: false).Cursor(connected: false);
        tools.Plant("codex");
        using var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);

        Assert.Equal(["claude-code", "codex", "cursor"], model.Rows.Where(row => row.Presence is not null).Select(row => row.Key).Order());
        Assert.Empty(tools.Runner.Calls);

        model.StartConnectCommand.Press();
        await model.Opening.WaitAsync(_connect, Token);

        Assert.Empty(tools.Runner.Calls);
        Assert.False(model.Sheet!.IsChosen);
        Assert.Null(model.Tools);

        model.Sheet.TickCommand.Press(model.Rows.Single(row => row.Key == "claude-code"));
        await model.Opening.WaitAsync(_connect, Token);

        Assert.Equal(["claude --version"], tools.Runner.Calls);

        await model.Tools!.ConfirmCommand.PressAsync();
        await model.Looking.WaitAsync(_connect, Token);

        Assert.All(tools.Runner.Calls, call => Assert.StartsWith("claude ", call, StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_no_tool_found_the_Connect_sheet_opens_on_an_entry_without_a_name()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools();

        using var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);

        Assert.Equal(model.Rows.Count == 0, model.IsEmpty);
        Assert.DoesNotContain(AgentListHeading.Found, model.Listed);

        model.StartConnectCommand.Press();

        Assert.True(model.HasSheet);
        Assert.Empty(model.Sheet!.Found);
        Assert.True(model.Sheet.SetsUpByHand);
        Assert.Contains("\"args\": [\"mcp\"]", model.Sheet.Config, StringComparison.Ordinal);
    }

    /// <summary>
    /// The Connect sheet opens with no tool ticked, Cancel and Connect at its foot and Connect off, or Done while Set it up by hand is open;
    /// ticking a tool selects its row and shows its plan under the list, writing nothing; ticking another adds that one's plan, and taking
    /// the first tick away leaves the other's alone (216).
    /// </summary>
    [Fact]
    public async Task The_Connect_sheet_opens_with_none_ticked_and_shows_each_ticked_tools_plan_writing_nothing()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools().Cursor(connected: false).ClaudeCode(connected: false);
        using var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);

        model.StartConnectCommand.Press();
        await model.Opening.WaitAsync(_connect, Token);

        Assert.DoesNotContain(model.Sheet!.Choices, choice => choice.IsChosen);
        Assert.Equal((true, true, false), (model.AwaitsTick, model.ShowsConnect, model.ShowsDone));
        model.Sheet.SetsUpByHand = true;
        Assert.Equal((false, false, true), (model.AwaitsTick, model.ShowsConnect, model.ShowsDone));
        model.Sheet.SetsUpByHand = false;

        var first = model.Sheet.Choices.First(choice => choice.CanChoose);
        model.Sheet.TickCommand.Press(first.Row);
        await model.Opening.WaitAsync(_connect, Token);
        Assert.True(first.IsChosen);
        Assert.False(model.AwaitsTick);
        Assert.Single(model.Sheet.Choices, choice => choice.IsChosen);
        Assert.Equal(first.Row.Tool, model.Connection!.Client);
        Assert.Same(first.Row, model.Selected);
        Assert.True(model.Connection.IsReady);
        Assert.True(model.ListsFound);
        Assert.Empty(tools.Runner.Changes);

        var other = model.Sheet.Choices.First(choice => choice.CanChoose && choice != first);
        var alone = model.Connection;
        model.Sheet.TickCommand.Press(other.Row);
        await model.Opening.WaitAsync(_connect, Token);

        Assert.Equal((true, true), (first.IsChosen, other.IsChosen));
        Assert.True(model.ConnectsSeveral);
        Assert.Null(model.Connection);
        Assert.Equal([first.Row.Tool!, other.Row.Tool!], model.Tools!.Parts.Select(part => part.Client));
        Assert.Same(alone, model.Tools.Parts[0]);
        Assert.Equal("Connect 2 tools", model.Tools.ActionLabel);
        Assert.Same(other.Row, model.Selected);

        model.Sheet.TickCommand.Press(first.Row);
        Assert.Equal(other.Row.Tool, model.Connection!.Client);
        Assert.Equal("Connect " + other.Title, model.Tools!.ActionLabel);

        model.Sheet.TickCommand.Press(other.Row);
        Assert.False(model.Sheet.IsChosen);
        Assert.Null(model.Tools);
        Assert.True(model.HasSheet);
        Assert.Equal((true, true, false), (model.AwaitsTick, model.ShowsConnect, model.ShowsDone));
        Assert.Empty(tools.Runner.Changes);
    }

    /// <summary>
    /// Several tools ticked connect in one press, each as it connects alone: Claude Code by its own command, Cursor by keypaste's entry in
    /// its file with the first original kept beside it.
    /// </summary>
    [Fact]
    public async Task Several_tools_ticked_connect_together_each_as_it_does_alone()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools().Cursor(connected: false).ClaudeCode(connected: false);
        using var model = await Ticked(app, tools);
        var file = Path.Combine(tools.Home, ".cursor", "mcp.json");
        var original = await File.ReadAllTextAsync(file, Token);
        var (claude, cursor) = (Part(model, "claude-code"), Part(model, "cursor"));

        Assert.Equal([claude, cursor], model.Tools!.Waiting);
        Assert.Equal("What keypaste changes", model.Tools.WaitingHeading);
        Assert.Equal(claude.Preview.Split('\n'), claude.Changes);
        Assert.Equal(claude.Preview, claude.RowLines);
        Assert.Single(cursor.Changes);
        Assert.EndsWith("mcp.json", cursor.Changes[0], StringComparison.Ordinal);
        Assert.Equal(cursor.AddedLines, cursor.RowLines);
        Assert.False(claude.ShowsByHand);
        Assert.Contains("--client-label", cursor.AddedLines, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(file, Token));
        var looks = CountLooks(model);

        await model.Tools!.ConfirmCommand.PressAsync();
        await model.Looking.WaitAsync(_connect, Token);

        Assert.Empty(model.Tools.Waiting);
        Assert.Equal([claude, cursor], model.Tools.Results);
        Assert.StartsWith("Connected Claude Code to this vault.", claude.Message, StringComparison.Ordinal);
        Assert.StartsWith("Connected Cursor to this vault.", cursor.Message, StringComparison.Ordinal);
        Assert.Contains(tools.Runner.Changes, call => call.StartsWith("claude mcp add", StringComparison.Ordinal) && call.Contains("--client-label claude-code", StringComparison.Ordinal));
        Assert.Contains("\"cursor\"", await File.ReadAllTextAsync(file, Token), StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(McpConfigFile.BackupPath(file), Token));
        Assert.Equal((string.Empty, Resources.Strings.KeypasteKeptACopyOfTheFile), (claude.KeptCopy, cursor.KeptCopy));
        Assert.Equal(1, looks());
        Assert.True(model.ShowsDone);
    }

    /// <summary>
    /// One tool that refuses stops none of the others and says so by its own name; Connect again shows the plan anew and runs nothing until Connect.
    /// </summary>
    [Fact]
    public async Task One_tool_failing_leaves_the_others_connected_and_says_which()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools().Cursor(connected: false).ClaudeCode(connected: false);
        tools.Runner.Refuses = "claude mcp add";
        using var model = await Ticked(app, tools);
        var (claude, cursor) = (Part(model, "claude-code"), Part(model, "cursor"));

        await model.Tools!.ConfirmCommand.PressAsync();

        Assert.True(claude.HasRunFailure);
        Assert.Equal("Claude Code refused: its settings are locked", claude.Message);
        Assert.True(claude.ShowsByHand);
        Assert.StartsWith("Connected Cursor to this vault.", cursor.Message, StringComparison.Ordinal);
        Assert.True(model.Tools.HasFailure);
        Assert.False(model.Tools.DoneLeads);

        tools.Runner.Refuses = null;
        var ran = tools.Runner.Changes.Count;
        await model.Tools.ConnectAgainCommand.PressAsync();
        Assert.Equal(ran, tools.Runner.Changes.Count);
        Assert.True(claude.IsReady);

        await model.Tools.ConfirmCommand.PressAsync();
        Assert.StartsWith("Connected Claude Code to this vault.", claude.Message, StringComparison.Ordinal);
    }

    /// <summary>The vaults chosen once hold for every tool ticked, one ticked afterwards included.</summary>
    [Fact]
    public async Task Several_tools_reach_the_same_vaults()
    {
        await using var app = await App.StartAsync();
        var acme = Path.Combine(app.Fixture.Home, "Acme.kdbx");
        Assert.True(Keypaste.Core.Settings.LocalAccount.Hold(app.Fixture.Home, app.Fixture.Path_));
        Assert.True(Keypaste.Core.Settings.LocalAccount.Hold(app.Fixture.Home, acme));
        var tools = app.Tools().Cursor(connected: false).ClaudeCode(connected: false).GeminiUnreadable();
        using var model = await Ticked(app, tools, "claude-code", "cursor");

        model.Tools!.Reaching.ChooseReachCommand.Execute(model.Tools.Reaching.Vaults.Single(vault => vault.Name == "Acme"));
        model.Tools.Reaching.ChooseReachCommand.Execute(model.Tools.Reaching.Vaults.Single(vault => vault.Name != "Acme"));
        model.Sheet!.TickCommand.Press(Row(model, "gemini-cli"));
        await model.Opening.WaitAsync(_connect, Token);
        await Task.WhenAll(model.Tools.Parts.Select(part => part.Choosing)).WaitAsync(_connect, Token);

        Assert.Equal(3, model.Tools.Parts.Count);
        Assert.All(model.Tools.Parts, part => Assert.Equal("Acme", part.ReachWords));
        Assert.All(model.Tools.Parts, part => Assert.Contains(acme, Paths(part), StringComparison.Ordinal));
        Assert.All(model.Tools.Parts, part => Assert.DoesNotContain(app.Fixture.Path_, Paths(part), StringComparison.Ordinal));

        // A tool's configuration is shown as its JSON, which doubles the backslashes of a Windows path.
        static string Paths(ConnectClientViewModel part) => part.Preview.Replace(@"\\", @"\", StringComparison.Ordinal);
    }

    /// <summary>While the plans run no tick, close or other connection can start; a vault that closes the sheet meanwhile runs no further plan.</summary>
    [Fact]
    public async Task While_several_connect_nothing_else_starts_and_a_closed_screen_ends_the_rest()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools().Cursor(connected: false).ClaudeCode(connected: false);
        using var model = await Ticked(app, tools);
        var file = Path.Combine(tools.Home, ".cursor", "mcp.json");
        var original = await File.ReadAllTextAsync(file, Token);
        Assert.Equal("claude-code", model.Tools!.Parts[0].Client.Id);

        using var held = new ManualResetEventSlim();
        tools.Runner.HoldChanges = held;
        var running = model.Tools.ConfirmCommand.PressAsync();

        Assert.True(model.Tools.IsRunning);
        Assert.False(model.CloseSheetCommand.CanExecute(null));
        Assert.False(model.Sheet!.TickCommand.CanExecute(Row(model, "cursor")));
        Assert.False(model.ConnectCommand.CanExecute(Row(model, "cursor")));

        model.Dispose();
        held.Set();
        await running.WaitAsync(_connect, Token);

        Assert.Equal(original, await File.ReadAllTextAsync(file, Token));
    }

    /// <summary>A tool connected already leaves the ticks as another is ticked, so Connect names only what is left to connect.</summary>
    [Fact]
    public async Task Ticking_another_tool_after_one_connected_starts_with_that_one_alone()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools().Cursor(connected: false).ClaudeCode(connected: false);
        using var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);
        model.StartConnectCommand.Press();
        model.Sheet!.TickCommand.Press(Row(model, "claude-code"));
        await model.Opening.WaitAsync(_connect, Token);
        var first = model.Connection!.Client;
        await model.Tools!.ConfirmCommand.PressAsync();
        await model.Looking.WaitAsync(_connect, Token);

        var other = model.Sheet!.Choices.First(choice => choice.CanChoose && choice.Row.Tool != first);
        model.Sheet.TickCommand.Press(other.Row);
        await model.Opening.WaitAsync(_connect, Token);

        Assert.Equal([other.Row], model.Sheet.Chosen);
        Assert.Equal("Connect " + other.Title, model.Tools!.ActionLabel);
    }

    [Fact]
    public async Task Pressing_the_chosen_row_opens_its_detail_again_after_Back()
    {
        await using var app = await App.StartAsync();
        using var model = app.Model(app.Tools().Cursor(connected: false).Connector());
        await model.Looking.WaitAsync(_connect, Token);

        var chosen = model.Selected!;
        Assert.False(model.ShowsDetail);

        model.Open(chosen);
        Assert.True(model.ShowsDetail);

        model.CloseDetailCommand.Execute(null);
        Assert.False(model.ShowsDetail);
        Assert.Same(chosen, model.Selected);

        model.Open(chosen);
        Assert.True(model.ShowsDetail);
    }

    /// <summary>
    /// The agents connected come first under Connected, then the tools merely found under Found on this Mac or this PC; each
    /// tool says whether it holds keypaste and offers what fits.
    /// </summary>
    [Fact]
    public async Task Rows_hold_the_agents_connected_then_the_tools_found()
    {
        await using var app = await App.StartAsync();
        app.Person.Answer = ApprovalAnswer.ApprovedOnce;
        await app.RequestAsync();
        var tools = app.Tools().ClaudeCode(connected: true).Cursor(connected: false).GeminiUnreadable().VsCodeMoved();

        using var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);

        string[] ours = ["ci-probe", "claude-code", "gemini-cli", "vscode", "cursor"];
        Assert.Equal(ours, model.Rows.Select(row => row.Key).Where(ours.Contains));
        Assert.DoesNotContain(model.Rows, row => row.Key == AgentNames.Any);
        // Each section lists by name, so agents asking in turn never swap places.
        Assert.Equal(
            ["Connected", "ci-probe", "claude-code", Resources.UseText.FoundHere, "cursor", "gemini-cli", "vscode"],
            model.Listed.Select(listed => listed is AgentRow row ? row.Key : listed.ToString()!).Where(key => ours.Contains(key) || key == "Connected" || key == Resources.UseText.FoundHere));

        var claude = Row(model, "claude-code");
        Assert.Equal(("Connected", false, true), (claude.Status, claude.OffersConnect, claude.OffersDisconnect));
        Assert.Equal(model.Rows.Count(row => row.IsConnected).ToString(System.Globalization.CultureInfo.CurrentCulture), model.AgentCount);
        Assert.Equal(("Set up", false), (claude.State, claude.InSession));
        Assert.Equal("Not set up", Row(model, "cursor").State);
        Assert.Equal("Can't tell", Row(model, "gemini-cli").State);
        var gemini = Row(model, "gemini-cli");
        Assert.Equal("Can't read its settings", gemini.Status);
        Assert.False(string.IsNullOrEmpty(gemini.StatusDetail));
        Assert.Equal((true, false, true), (gemini.OffersConnect, gemini.OffersRepair, gemini.OffersDisconnect));
        var vscode = Row(model, "vscode");
        Assert.Contains("VSCODE_APPDATA is set", vscode.StatusDetail, StringComparison.Ordinal);
        Assert.Equal((false, false, false), (vscode.OffersConnect, vscode.OffersRepair, vscode.OffersDisconnect));
        var cursor = Row(model, "cursor");
        Assert.Equal(("Not connected", true, false, false), (cursor.Status, cursor.OffersConnect, cursor.OffersRepair, cursor.OffersDisconnect));
        Assert.True(model.ConnectCommand.CanExecute(cursor));
        Assert.False(model.ConnectCommand.CanExecute(vscode));
        Assert.False(model.DisconnectCommand.CanExecute(cursor));
        Assert.Null(Row(model, "ci-probe").Tool);
    }

    /// <summary>
    /// One tool's part of the sheet is open at a time; while its plan runs no other Connect or Disconnect can start and the
    /// sheet cannot be closed, and once it has run the tools are looked for again.
    /// </summary>
    [Fact]
    public async Task While_a_sheets_plan_runs_no_other_Connect_or_Disconnect_can_start()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools().ClaudeCode(connected: true).Cursor(connected: false).GeminiUnreadable();
        using var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);
        var claude = Row(model, "claude-code");
        var cursor = Row(model, "cursor");
        var gemini = Row(model, "gemini-cli");
        var looks = CountLooks(model);

        model.ConnectCommand.Press(cursor);
        await model.Opening.WaitAsync(_connect, Token);
        Assert.Equal("cursor", model.Connection!.Client.Id);

        model.ConnectCommand.Press(gemini);
        await model.Opening.WaitAsync(_connect, Token);

        Assert.Equal("gemini-cli", model.Connection!.Client.Id);
        Assert.True(model.Connection.HasPlan);

        using var held = new ManualResetEventSlim();
        tools.Runner.HoldChanges = held;
        var running = model.Connection.ConfirmCommand.PressAsync();

        Assert.True(model.Connection.IsBusy);
        Assert.False(model.ConnectCommand.CanExecute(cursor));
        Assert.False(model.DisconnectCommand.CanExecute(claude));
        Assert.False(model.CloseSheetCommand.CanExecute(null));

        held.Set();
        await running.WaitAsync(_connect, Token);
        await model.Looking.WaitAsync(_connect, Token);

        Assert.StartsWith("Connected Gemini CLI", model.Connection.Message, StringComparison.Ordinal);
        Assert.True(model.ConnectCommand.CanExecute(cursor));
        Assert.True(model.CloseSheetCommand.CanExecute(null));
        Assert.Equal(1, looks());

        model.CloseSheetCommand.Press();

        Assert.Null(model.Connection);
        Assert.False(model.HasSheet);
    }

    /// <summary>
    /// A connected tool's rules name the vaults its registration reaches, All vaults or each pinned one; Change… opens a sheet
    /// of its own, ended by its Cancel and Save rather than Done, on those vaults. A tool merely found has no Vaults row.
    /// </summary>
    [Fact]
    public async Task A_connected_tools_vaults_row_names_what_it_reaches_and_Change_opens_on_it()
    {
        await using var app = await App.StartAsync();
        var acme = Path.Combine(app.Fixture.Home, "acme.kdbx");
        var tools = app.Tools().ClaudeCode(connected: true, "mcp", "--vault", app.Fixture.Path_, "--vault", acme, "--client-label", "claude-code").Cursor(connected: false);
        using var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);
        var claude = Row(model, "claude-code");

        Assert.True(claude.ShowsReach);
        Assert.Equal($"{Path.GetFileNameWithoutExtension(app.Fixture.Path_)}, acme", claude.ReachSummary);
        Assert.False(Row(model, "cursor").ShowsReach);
        Assert.False(model.ChangeReachCommand.CanExecute(Row(model, "cursor")));

        model.ChangeReachCommand.Press(claude);
        await model.Opening.WaitAsync(_connect, Token);

        var sheet = model.Connection!;
        Assert.True(sheet.ChangesReach);
        Assert.False(model.ShowsDone);
        Assert.True(sheet.ReachesOnlyThese);
        Assert.Equal([app.Fixture.Path_, acme], sheet.Vaults.Where(vault => vault.IsChosen).Select(vault => vault.Path));

        model.CloseSheetCommand.Press();
        Assert.Null(model.Connection);
        Assert.True(model.ShowsDone);
    }

    [Fact]
    public async Task A_tool_registered_with_all_vaults_reads_as_All_vaults()
    {
        await using var app = await App.StartAsync();
        var tools = app.Tools().ClaudeCode(connected: true, "mcp", "--all-vaults", "--client-label", "claude-code");
        using var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);

        Assert.Equal("All vaults", Row(model, "claude-code").ReachSummary);
    }

    /// <summary>Counts the times <paramref name="model"/> looks for the tools from now on.</summary>
    /// <remarks>Comparing its tasks can't: two looks that each finish at once are the same completed task.</remarks>
    private static Func<int> CountLooks(AgentActivityViewModel model)
    {
        var looks = 0;
        model.PropertyChanged += (_, e) => looks += e.PropertyName == nameof(model.IsLooking) && model.IsLooking ? 1 : 0;

        return () => looks;
    }

    private static AgentRow Row(AgentActivityViewModel model, string key) => model.Rows.Single(row => row.Key == key);

    private static string Everything(AgentActivityViewModel model) =>
        string.Join(
            '\n',
            [
                model.Status, model.Unavailable,
                .. model.Waiting.Select(row => $"{row.Who} {row.What} {row.Left}"),
            ]);

    /// <summary>
    /// The person's browser is no agent: its lookups and fills in this vault, read as they are appended, make no row and move
    /// no agent's last request, while the agent's request beside them does.
    /// </summary>
    [Fact]
    public async Task The_browsers_lines_make_no_agent_row_and_no_agents_last_request()
    {
        await using var app = await App.StartAsync();
        using var model = app.Model();
        var vault = app.Authority.Session.Identity!.Key;

        app.Clock.Advance(TimeSpan.FromMinutes(5));
        app.Write(
            RequestRecords.Browser(BrowserIdentity.ChromeWebStore, "Chrome on studio", BrowserAct.List, AuditDecision.Granted, AuditMethod.Exposure, "listed 1 login(s) by name, no password, on https://github.com", app.Session, vault),
            RequestRecords.BrowserFill(BrowserIdentity.ChromeWebStore, "Chrome on studio", new EntryName(string.Empty, "example"), "https://github.com", AuditDecision.Granted, AuditMethod.Prompt, "filled", app.Session, vault));
        app.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.DoesNotContain(model.Rows, row => row.Key.Contains("Chrome", StringComparison.Ordinal) || row.Title.Contains("Chrome", StringComparison.Ordinal));

        app.Clock.Advance(TimeSpan.FromMinutes(5));
        app.Write(new AuditRecord
        {
            Tool = AuditTools.Credential,
            Client = new AuditClient(AuditActor.Agent, "claude-code", null, "ci-probe"),
            Args = AuditArgs.ForCredentialRequest("example", "password", "deploy"),
            Decision = AuditDecision.Granted,
            Method = AuditMethod.Prompt,
            Reason = "a person approved this request",
            Session = app.Session,
            Vault = vault,
        });
        app.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(app.Clock.GetUtcNow().AddSeconds(-1), Row(model, "ci-probe").LastSeen);
        Assert.DoesNotContain(model.Rows, row => row.Title.Contains("Chrome", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_lock_empties_the_list_because_the_authority_holds_nothing()
    {
        await using var app = await App.StartAsync();

        using var model = app.Model();

        app.Authority.Session.Lock(VaultLockReason.Manual);
        model.Refresh();

        Assert.Same(ApproverActivity.None, app.Authority.Activity);
        Assert.Empty(model.Waiting);
        Assert.True(model.IsUnavailable);
    }

    /// <summary>The Connect sheet open with the tools named ticked, or every tool it can connect.</summary>
    private static async Task<AgentActivityViewModel> Ticked(App app, FakeTools tools, params string[] keys)
    {
        var model = app.Model(tools.Connector());
        await model.Looking.WaitAsync(_connect, Token);
        model.StartConnectCommand.Press();

        foreach (var choice in model.Sheet!.Choices.Where(choice => choice.CanChoose && !choice.IsChosen && (keys.Length == 0 || keys.Contains(choice.Row.Key))).ToList())
        {
            model.Sheet.TickCommand.Press(choice.Row);
            await model.Opening.WaitAsync(_connect, Token);
        }

        return model;
    }

    private static ConnectClientViewModel Part(AgentActivityViewModel model, string client) => model.Tools!.Parts.Single(part => part.Client.Id == client);

    /// <summary>The app's authority on a manual clock with a scripted person, attached to over its real endpoint.</summary>
    private sealed class App : IAsyncDisposable
    {
        private readonly ApproverClient _client;

        private App(TempVault fixture, ManualClock clock, ScriptedPerson person, AppAuthority authority, ApproverClient client, string session)
        {
            Fixture = fixture;
            Clock = clock;
            Person = person;
            Authority = authority;
            _client = client;
            Session = session;
        }

        internal TempVault Fixture { get; }

        internal ManualClock Clock { get; }

        internal ScriptedPerson Person { get; }

        internal AppAuthority Authority { get; }

        internal string Session { get; }

        /// <param name="arrange">Writes into the vault before the app unlocks it, which then saves it.</param>
        internal static async Task<App> StartAsync(Action<Vault>? arrange = null)
        {
            var fixture = new TempVault();
            fixture.Sees();

            if (arrange is not null)
            {
                using var vault = ClaimedVault.Open(fixture.Path_, TempVault.Password);
                arrange(vault);
                vault.Save();
            }

            var clock = new ManualClock(AppClock.Start);
            var person = new ScriptedPerson();
#pragma warning disable CA2000
            var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), null, () => person);
#pragma warning restore CA2000

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
            }

            var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
            var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
            Assert.NotNull(client);
            var attached = await client.AttachAsync(new AttachRequest(fixture.Path_), Token);
            Assert.Equal(serving.Session, attached!.Session);

            return new App(fixture, clock, person, authority, client, serving.Session);
        }

        internal AgentActivityViewModel Model(ClientConnector? connector = null, Action<Action>? post = null) =>
            new(Authority, Fixture.Home, Clock, post, connector);

        /// <summary>A computer of the test's own to look for AI tools on.</summary>
        internal FakeTools Tools() => new(Path.Combine(Fixture.Home, "computer"));

        /// <summary>A second connection attached to the same session, as a second agent would be.</summary>
        /// <param name="identity">What it says it is, or null for nothing.</param>
        internal async Task<ApproverClient> ConnectAsync(AttachClient? identity = null)
        {
            var serving = Assert.IsType<AuthorityStatus.Serving>(Authority.Status);
            var client = await ApproverClient.TryConnectAsync(serving.Endpoint, _connect, Token);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(Fixture.Path_) { Client = identity }, Token))!.Attached);
            return client;
        }

        internal Task<CredentialReply?> RequestAsync(ApproverClient? on = null) =>
            (on ?? _client).RequestAsync(
                new CredentialRequest
                {
                    Entry = "example",
                    Field = "password",
                    Reason = "deploy",
                    Exposure = ["**"],
                    ClientName = "claude-code",
                    ClientLabel = "ci-probe",
                    Vault = Fixture.Path_,
                    Session = Session,
                },
                Token).AsTask();

        internal Task<SetReply?> RequestSetAsync() =>
            _client.RequestSetAsync(
                new SetRequest
                {
                    Items = [new("example", "password"), new("example", "url")],
                    Reason = "deploy",
                    Exposure = ["**"],
                    ClientName = "claude-code",
                    ClientLabel = "ci-probe",
                    Vault = Fixture.Path_,
                    Session = Session,
                },
                Token).AsTask();

        internal Task<SaveReply?> SaveAsync() =>
            _client.SaveAsync(
                new SaveRequest
                {
                    Item = "example",
                    Field = "API_TOKEN",
                    Reason = "keep the new token",
                    Exposure = ["**"],
                    ClientName = "claude-code",
                    ClientLabel = "ci-probe",
                    Vault = Fixture.Path_,
                    Session = Session,
                },
                Token).AsTask();

        /// <summary>Appends the records given, in order, on the app's clock.</summary>
        internal void Write(params AuditRecord[] records)
        {
            Assert.True(AuditLog.TryOpen(KeypasteHome.AuditPath(Fixture.Home), Clock, out var log, out var error), error);

            using (log)
            {
                foreach (var record in records)
                {
                    Assert.True(log.TryAppend(record, out var failure), failure);
                }
            }
        }

        /// <summary>Appends a prompted grant naming <paramref name="session"/>, as the bridge writes one.</summary>
        internal void Audit(string entry, string session)
        {
            Assert.True(AuditLog.TryOpen(KeypasteHome.AuditPath(Fixture.Home), Clock, out var log, out var error), error);

            using (log)
            {
                var record = new AuditRecord
                {
                    Tool = "request_credential",
                    Client = new AuditClient(AuditActor.Agent, "claude-code", null, "ci-probe"),
                    Args = AuditArgs.ForCredentialRequest(entry, "password", "deploy"),
                    Decision = AuditDecision.Granted,
                    Method = AuditMethod.Prompt,
                    Reason = "a person approved this request",
                    Exposure = ["**"],
                    Session = session,
                };

                Assert.True(log.TryAppend(record, out var failure), failure);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _client.DisposeAsync();
            Authority.Dispose();
            Fixture.Dispose();
        }
    }

    /// <summary>A person who answers as told, or who has not answered yet.</summary>
    private sealed class ScriptedPerson : IApprovalChannel
    {
        private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal ApprovalAnswer Answer { get; set; } = ApprovalAnswer.Denied;

        internal bool Hold { get; set; }

        internal int Asked { get; private set; }

        internal Task Waiting => _waiting.Task;

        public ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken) => HoldAsync(cancellationToken);

        public ValueTask<ApprovalAnswer> AskAsync(SetPrompt prompt, CancellationToken cancellationToken) => HoldAsync(cancellationToken);

        public async ValueTask<SaveAnswer> AskToSaveAsync(SavePrompt prompt, CancellationToken cancellationToken) => new(await HoldAsync(cancellationToken), null);


        private async ValueTask<ApprovalAnswer> HoldAsync(CancellationToken cancellationToken)
        {
            Asked++;

            if (!Hold)
            {
                return Answer;
            }

            _waiting.TrySetResult();

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Withdrawn, which is the only way a held prompt ends.
            }

            return ApprovalAnswer.Denied;
        }
    }
}
