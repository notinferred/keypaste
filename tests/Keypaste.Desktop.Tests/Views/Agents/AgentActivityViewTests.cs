using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.Views.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Agents;

/// <summary>
/// Agents in a real visual tree: a found tool's row offers Connect by the tool's name, its sheet leads with Connect and the tool's name,
/// shows what it runs and keeps the entry to copy under Set it up by hand, and the chosen row's detail hosts the agent's settings panel.
/// </summary>
[Trait("Level", "UI")]
public sealed class AgentActivityViewTests
{
    [Fact]
    public Task A_tools_sheet_says_what_it_will_run_and_its_detail_hosts_the_settings_panel() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: fixture.Home), null, () => new NobodyToAsk());
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
        }

        var tools = new FakeTools(Path.Combine(fixture.Home, "computer")).ClaudeCode(connected: false);
        using var model = new AgentActivityViewModel(authority, fixture.Home, new ManualClock(AppClock.Start), UiThread.Post, tools.Connector());
        var window = new Window { Content = new AgentActivityView { DataContext = model } };
        window.Show();
        await model.Looking;
        WindowInput.Drain();

        var rows = window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "AgentRows");
        var group = Assert.IsType<ListBoxItem>(rows.ContainerFromItem(AgentListHeading.Found));
        Assert.False(group.IsEffectivelyEnabled);
        Assert.False(group.Focusable);
        Assert.Equal(11.5, group.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible).FontSize);
        var row = model.Rows.Single(row => row.Label == "claude-code");
        Assert.True(Assert.IsType<ListBoxItem>(rows.ContainerFromItem(row)).Focusable);
        model.Choose(row);
        WindowInput.Drain();
        var connect = window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "ConnectTool", IsEffectivelyVisible: true } && button.DataContext == row);
        Assert.Equal("Connect Claude Code…", AutomationProperties.GetName(connect));

        connect.Command!.Press(connect.CommandParameter);
        await model.Opening;
        WindowInput.Drain();

        Assert.True(window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ConnectSheet").IsEffectivelyVisible);
        // What it runs is on show, the tool's own command, with the whole plan as its box's description.
        Assert.Contains("claude mcp add --scope user --transport stdio keypaste " + (OperatingSystem.IsWindows() ? "\"--\" " : "-- "), model.Connection!.Preview, StringComparison.Ordinal);
        var lines = window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(block => block.Name == "ConnectLines");
        Assert.True(lines.IsEffectivelyVisible);
        Assert.Equal(model.Connection.Preview, lines.Text);
        var plan = lines.FindAncestorOfType<BoxedTable>()!;
        Assert.Same(lines, plan.Content);
        Assert.StartsWith(model.Connection.Preview, AutomationProperties.GetHelpText(plan), StringComparison.Ordinal);
        Assert.Equal(model.Connection.ActionTip, AutomationProperties.GetHelpText(plan));
        Assert.Equal(model.Connection.ActionTip, ToolTip.GetTip(plan));
        // The lines say it all, so no sentence follows them (A51).
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), block => block is { Name: "ConnectNote", IsEffectivelyVisible: true });

        window.GetVisualDescendants().OfType<Expander>().Single(expander => expander is { Name: "ToolManualSetup", IsEffectivelyVisible: true }).IsExpanded = true;
        WindowInput.Drain();
        var shown = window.GetVisualDescendants().OfType<SelectableTextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text).ToList();
        Assert.Contains(model.Connection.ByHandLines, shown);
        Assert.False(lines.IsEffectivelyVisible);

        Assert.True(row.IsOpen);
        var panel = Assert.Single(window.GetVisualDescendants().OfType<AgentSettingsView>(), panel => panel.IsEffectivelyVisible);
        Assert.Same(row.Settings, panel.DataContext);
        Assert.Equal("claude-code", row.Settings!.Agent);
        window.Close();
    });

    /// <summary>
    /// A tool whose row was chosen before the look found it connected can be repaired and disconnected: its buttons act as soon as its row
    /// offers them, not only once another row is chosen.
    /// </summary>
    [Fact]
    public Task A_row_found_connected_after_it_was_chosen_offers_Repair_and_Disconnect() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), null, () => new NobodyToAsk());
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
        }

        // Claude Code asked a minute ago, so its row is listed and chosen before the look reads its configuration.
        Assert.True(Core.Audit.AuditLog.TryOpen(KeypasteHome.AuditPath(fixture.Home), new ManualClock(AppClock.Start.AddMinutes(-1)), out var log, out var error), error);
        using (log)
        {
            Assert.True(log.TryAppend(
                new Core.Audit.AuditRecord
                {
                    Tool = "list_entry_names",
                    Client = new Core.Audit.AuditClient(Core.Audit.AuditActor.Agent, "claude-code", null, "claude-code"),
                    Decision = Core.Audit.AuditDecision.Granted,
                    Method = Core.Audit.AuditMethod.Automatic,
                    Reason = "names only",
                    Exposure = ["**"],
                    Vault = authority.Session.Identity!.Key,
                },
                out var failure),
                failure);
        }

        var tools = new FakeTools(Path.Combine(fixture.Home, "computer")).ClaudeCode(connected: true, "mcp", "--client-label", "claude-code");
        List<Action> found = [];
        using var model = new AgentActivityViewModel(authority, fixture.Home, clock, found.Add, tools.Connector());
        var window = new Window { Content = new AgentActivityView { DataContext = model } };
        window.Show();
        WindowInput.Drain();
        var row = Assert.Single(model.Rows);
        Assert.Same(row, model.Selected);
        Assert.False(row.OffersDisconnect);

        await model.Looking;
        found.ForEach(each => each());
        WindowInput.Drain();

        Assert.True(row.OffersDisconnect);
        Assert.Same(row, model.Selected);
        var disconnect = window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "DisconnectTool", IsEffectivelyVisible: true });
        Assert.True(disconnect.IsEffectivelyEnabled);
        window.Close();
    });

    /// <summary>
    /// End on an agent's page ends what it may use until the vault locks, as the access strip's End does, and nothing more: its saved
    /// Always allow stays, and the next request for what it held asks the person again.
    /// </summary>
    [Fact]
    public Task End_on_an_agents_page_ends_only_its_answers_kept_until_lock() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        string item;

        using (var read = agents.Authority.Session.Read())
        {
            item = read.Vault!.ReadEntries().First(entry => entry.Title == "example").Uuid!;
        }

        // A saved Always allow for the item's username, and an Always allow until lock for its password.
        agents.Authority.ChangeRules(TempVault.Agent, rules => rules.Remembering(new Core.Agents.RememberedAnswer(TempVault.Agent, item, "username", Core.Agents.AccessRule.Allow), confirmed: true));
        agents.Person.AlwaysAllows = true;
        Assert.NotNull((await agents.RequestAsync("password"))?.Value);
        agents.Person.AlwaysAllows = false;
        Assert.Single(agents.Authority.UntilLockedOf(TempVault.Agent));
        agents.Settle();

        var row = agents.Model.Rows.Single(row => row.Key == TempVault.Agent);
        agents.Model.Open(row);
        agents.Settle();
        Assert.True(row.HasAccessNow);
        var end = agents.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "EndAccess", IsEffectivelyVisible: true });
        Assert.True(end.IsEffectivelyEnabled);
        var access = Assert.IsType<Note>(end.FindAncestorOfType<Note>());
        Assert.Contains("agent", access.Classes);
        Assert.Contains(access.GetVisualDescendants().OfType<Border>(), mark => mark.IsEffectivelyVisible && mark.Classes.Contains("agent-mark"));
        end.Command!.Execute(end.CommandParameter);
        agents.Settle();

        Assert.Empty(agents.Authority.UntilLockedOf(TempVault.Agent));
        Assert.False(row.HasAccessNow);
        Assert.True(agents.Authority.TryRules(out var rules, out _));
        Assert.Single(rules.AnswersOf(TempVault.Agent));

        // What it held is asked about again: a person who holds the prompt leaves the request waiting rather than released unasked.
        agents.Person.Hold = true;
        var asked = agents.RequestAsync("password");
        await Assert.ThrowsAnyAsync<Exception>(() => asked.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    });

    /// <summary>The message is drawn while the app is serving agents, not only in the card shown when it is not, and goes when the log opens.</summary>
    [Fact]
    public Task A_log_that_will_not_open_stays_on_Agents_until_it_opens() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.Sees();
        var log = KeypasteHome.AuditPath(fixture.Home);
        var clock = new ManualClock(AppClock.Start);
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), null, () => new NobodyToAsk());
        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(fixture.Path_, master.Value));
        }

        var tools = new FakeTools(Path.Combine(fixture.Home, "computer"));
        using var model = new AgentActivityViewModel(authority, fixture.Home, clock, UiThread.Post, tools.Connector());
        var live = new TextBlock { Classes = { "live" } };
        var view = new AgentActivityView { DataContext = model };
        var window = new Window { Content = new Panel { Children = { view, live } } };
        window.Show();
        await model.Looking;
        WindowInput.Drain();
        var message = Assert.IsType<TextBlock>(view.FindControl<TextBlock>("AuditRefusalText"));
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == message.Name && block.IsEffectivelyVisible);

        Directory.CreateDirectory(log);
        await SessionOwnershipTests.RefusedRequestAsync(authority, fixture.Path_);
        model.Refresh();
        WindowInput.Drain();

        Assert.Same(message, Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == message.Name && block.IsEffectivelyVisible));
        Assert.Contains("danger", Assert.IsType<Note>(message.FindAncestorOfType<Note>()).Classes);
        Assert.Equal(AgentActivityViewModel.Unrecorded(authority.LastAuditFailure!), message.Text);
        Assert.Equal(message.Text, live.Text);

        Directory.Delete(log);
        await SessionOwnershipTests.ListedRequestAsync(authority, fixture.Path_);
        model.Refresh();
        WindowInput.Drain();

        Assert.False(message.IsEffectivelyVisible);
        window.Close();
    });
    /// <summary>
    /// A tool's part of the sheet has Connect and the tool's name as its one primary button, even while a request waits, and keeps the
    /// entry to paste under a closed Set it up by hand, which opens to show it (A51).
    /// </summary>
    [Fact]
    public Task A_tools_sheet_leads_with_Connect_and_keeps_the_entry_closed() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Person.Hold = true;
        var waiting = agents.RequestAsync("password");
        await Eventually.HoldsAsync(() => agents.Authority.Activity.Waiting.Count > 0, TimeSpan.FromSeconds(10), "the request never waited");

        agents.Model.ConnectCommand.Execute(agents.Model.Rows.Single(row => row.Key == "cursor"));
        await agents.Model.Opening;
        agents.Settle();
        Assert.True(agents.Model.HasWaiting);

        var sheet = agents.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ConnectSheet");
        var primary = Assert.Single(sheet.GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && button.Classes.Contains("primary"));
        Assert.Equal("RunConnection", primary.Name);
        Assert.Equal("Connect Cursor", AutomationProperties.GetName(primary));

        var byHand = sheet.GetVisualDescendants().OfType<Expander>().Single(expander => expander is { Name: "ToolManualSetup", IsEffectivelyVisible: true });
        Assert.False(byHand.IsExpanded);
        Assert.False(Shown(sheet, "ToolConfig"));

        byHand.IsExpanded = true;
        agents.Settle();
        Assert.True(Shown(sheet, "ToolConfig"));

        agents.Clock.Advance(TimeSpan.FromMinutes(1));
        await waiting;
    });

    /// <summary>
    /// The sheet the + opens lists the tools found with none ticked, Cancel and Connect at its foot with Connect off, and the keyboard on the
    /// first tool to tick, back on the + once Escape closes it. A tool ticked shows its part under the list with its own Set it up by hand
    /// closed (216). Giving an agent a name opens the name and entry for a tool set up by hand, since the name is what that asks for.
    /// </summary>
    [Fact]
    public Task The_Connect_sheet_keeps_the_name_and_entry_under_Set_it_up_by_hand() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        var add = agents.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "AddAnAgent", IsEffectivelyVisible: true });
        add.Focus(Avalonia.Input.NavigationMethod.Tab);
        WindowInput.Enter(agents.Window);
        agents.Settle();

        var sheet = Sheet(agents);
        var tools = On<CheckBox>(sheet, "ConnectFoundTool");
        Assert.DoesNotContain(tools, box => box.IsChecked != false);
        var first = tools.First(box => box.IsEffectivelyEnabled);
        Assert.Same(first, agents.Window.FocusManager!.GetFocusedElement());
        Assert.Contains(":focus-visible", first.Classes);
        var connect = Assert.Single(On<Button>(sheet, "RunConnection"));
        Assert.Equal(("Connect", false), (AutomationProperties.GetName(connect), connect.IsEffectivelyEnabled));
        Assert.Single(On<Button>(sheet, "CancelConnect"));
        Assert.Empty(On<Button>(sheet, "CloseSheet"));
        Assert.False(Assert.Single(On<Expander>(sheet, "ManualSetup")).IsExpanded);

        agents.Window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape, Avalonia.Input.RawInputModifiers.None);
        agents.Settle();
        Assert.False(agents.Model.HasSheet);
        Assert.True(add.IsFocused);

        WindowInput.Enter(agents.Window);
        agents.Settle();
        agents.Window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
        agents.Window.KeyReleaseQwerty(Avalonia.Input.PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
        await agents.Model.Opening;
        agents.Settle();
        Assert.True(connect.IsEffectivelyEnabled);

        var found = sheet.GetVisualDescendants().OfType<ItemsControl>().Single(list => list.Name == "FoundTools");
        Assert.True(found.IsEffectivelyVisible);
        var ticked = Assert.Single(sheet.GetVisualDescendants().OfType<CheckBox>(), box => box is { Name: "ConnectFoundTool", IsChecked: true });
        Assert.Equal(agents.Model.Connection!.Client.DisplayName, ticked.Content);
        var toolByHand = sheet.GetVisualDescendants().OfType<Expander>().Single(expander => expander is { Name: "ToolManualSetup", IsEffectivelyVisible: true });
        Assert.False(toolByHand.IsExpanded);
        Assert.True(found.TranslatePoint(default, sheet)!.Value.Y < toolByHand.TranslatePoint(default, sheet)!.Value.Y);
        var byHand = sheet.GetVisualDescendants().OfType<Expander>().Single(expander => expander.Name == "ManualSetup");
        Assert.False(byHand.IsEffectivelyVisible);
        Assert.DoesNotContain(sheet.GetVisualDescendants().OfType<TextBox>(), box => box is { Name: "ConnectName", IsEffectivelyVisible: true });
        agents.Model.CloseSheetCommand.Execute(null);

        await using var zed = await agents.AttachAsync(new Core.Ipc.AttachClient("Zed", "1.0", null));
        agents.Settle();
        var unnamed = agents.Model.Rows.Single(row => row.OffersNaming);
        agents.Model.GiveNameCommand.Execute(unnamed);
        agents.Settle();

        Assert.True(byHand.IsExpanded);
        Assert.True(byHand.IsEffectivelyVisible);
        var name = sheet.GetVisualDescendants().OfType<TextBox>().Single(box => box is { Name: "ConnectName", IsEffectivelyVisible: true });
        Assert.Equal("zed", name.Text);
        Assert.True(name.IsFocused, $"the keyboard is on {agents.Window.FocusManager?.GetFocusedElement()}");
        Assert.Equal(34, name.Bounds.Height);
        name.Text = "bad/name";
        agents.Settle();
        Assert.Contains(":error", name.Classes);
        name.Text = "zed";
        agents.Settle();
        Assert.DoesNotContain(":error", name.Classes);
    });

    /// <summary>
    /// The keyboard is inside a tool's own sheet as it opens and stays there once its plan is composed, so Escape closes it and gives the
    /// keyboard back; Disconnect's never starts on the action that removes.
    /// </summary>
    [Theory]
    [InlineData("claude-code", "DisconnectTool")]
    [InlineData("cursor", "ConnectTool")]
    public Task A_tools_own_sheet_takes_the_keyboard_and_gives_it_back(string key, string button) => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Model.Choose(agents.Model.Rows.Single(row => row.Key == key));
        agents.Settle();
        var opener = agents.Window.GetVisualDescendants().OfType<Button>().Single(each => each.Name == button && each.IsEffectivelyVisible);
        opener.Focus(Avalonia.Input.NavigationMethod.Tab);
        WindowInput.Enter(agents.Window);
        agents.Settle();
        await agents.Model.Opening;
        agents.Settle();

        var focused = agents.Window.FocusManager!.GetFocusedElement() as Control;
        Assert.True(focused is not null && Sheet(agents).IsVisualAncestorOf(focused), $"the keyboard is on {focused?.GetType().Name} {focused?.Name}, outside the sheet");
        Assert.NotEqual("ConfirmDisconnect", focused?.Name);
        Assert.Equal(
            button == "DisconnectTool",
            agents.Window.GetVisualDescendants().OfType<TextBlock>().Any(text => text is { Text: "A command it already started can still finish.", IsEffectivelyVisible: true }));

        agents.Window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape, Avalonia.Input.RawInputModifiers.None);
        agents.Settle();
        Assert.False(agents.Model.HasSheet);
        Assert.True(opener.IsFocused);
    });

    /// <summary>Tab goes round the sheet, both ways, and never reaches a control hidden behind it.</summary>
    [Fact]
    public Task Tab_stays_in_the_Connect_sheet() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Model.StartConnectCommand.Execute(null);
        agents.Settle();
        var sheet = Sheet(agents);

        foreach (var modifiers in new[] { Avalonia.Input.RawInputModifiers.None, Avalonia.Input.RawInputModifiers.Shift })
        {
            HashSet<Control> reached = [];

            for (var press = 0; press < 12; press++)
            {
                agents.Window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Tab, modifiers);
                agents.Window.KeyReleaseQwerty(Avalonia.Input.PhysicalKey.Tab, modifiers);
                agents.Settle();
                Assert.True(sheet.IsKeyboardFocusWithin, $"Tab {press + 1} ({modifiers}) left the sheet for {agents.Window.FocusManager?.GetFocusedElement()}");
                reached.Add((Control)agents.Window.FocusManager!.GetFocusedElement()!);
            }

            Assert.Contains(On<Button>(sheet, "CancelConnect").Single(), reached);
        }
    });

    /// <summary>
    /// The button pressed goes as its work ends, so the keyboard goes to Done, or to Cancel where a plan waits again, its ring drawn, and Escape
    /// still closes the sheet; a person who moved it meanwhile keeps it where they put it.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task Once_connecting_ends_the_keyboard_is_on_Done(bool refused, bool moved) => HeadlessSession.On(async () =>
    {
        FakeTools? tools = null;
        using var hold = new ManualResetEventSlim();
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync(finds: found => tools = found.ClaudeCode(connected: false).Cursor(connected: false));
        tools!.Runner.HoldChanges = hold;
        tools.Runner.Refuses = refused ? "claude mcp add" : null;
        agents.Model.StartConnectCommand.Execute(null);
        agents.Settle();
        var sheet = Sheet(agents);
        var tick = On<CheckBox>(sheet, "ConnectFoundTool").Single(box => box.Content is "Claude Code");
        tick.Command!.Execute(tick.CommandParameter);
        await agents.Model.Opening;
        agents.Settle();

        On<Button>(sheet, "RunConnection").Single().Focus(Avalonia.Input.NavigationMethod.Tab);
        WindowInput.Enter(agents.Window);
        agents.Settle();
        Assert.True(agents.Model.Tools!.IsRunning);
        var kept = On<Expander>(sheet, string.Empty).SelectMany(each => each.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()).First(each => each.IsEffectivelyVisible && each.Focusable);

        if (moved)
        {
            Assert.True(kept.Focus(Avalonia.Input.NavigationMethod.Tab));
        }

        hold.Set();
        await Eventually.HoldsAsync(() => { agents.Settle(); return agents.Model.Tools is { IsBusy: false }; }, TimeSpan.FromSeconds(10), "connecting never ended");
        agents.Settle();

        var done = On<Button>(sheet, "CloseSheet").Single();
        var focused = agents.Window.FocusManager!.GetFocusedElement() as Control;

        if (moved)
        {
            Assert.Same(kept, focused);
            return;
        }

        Assert.Same(done, focused);
        Assert.Contains(":focus-visible", done.Classes);

        if (refused)
        {
            tools.Runner.Refuses = null;
            On<Button>(sheet, "ConnectAgain").Single().Focus(Avalonia.Input.NavigationMethod.Tab);
            WindowInput.Enter(agents.Window);
            await Eventually.HoldsAsync(() => { agents.Settle(); return agents.Model.Tools is { HasWaiting: true }; }, TimeSpan.FromSeconds(10), "no plan came back");
            Assert.Same(On<Button>(sheet, "CancelConnect").Single(), agents.Window.FocusManager!.GetFocusedElement());
        }

        WindowInput.Escape(agents.Window);
        agents.Settle();
        Assert.False(agents.Model.HasSheet);
    });

    /// <summary>
    /// A ticked tool whose command doesn't start leaves nothing to connect: Cancel and a Connect that is off, until another tool is ticked beside
    /// it, or it is ticked again and starts. Nothing was connected, so nothing says Done or Connect again.
    /// </summary>
    [Fact]
    public Task A_tool_that_does_not_start_leaves_Connect_off() => HeadlessSession.On(async () =>
    {
        FakeTools? tools = null;
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync(finds: found => tools = found.ClaudeCode(connected: false).Cursor(connected: false));
        tools!.Runner.DoesNotStart = "claude";
        agents.Model.StartConnectCommand.Execute(null);
        agents.Settle();
        var sheet = Sheet(agents);

        await TickAsync("Claude Code");
        Assert.Contains("doesn't start", On<TextBlock>(sheet, "ConnectFailure").Single().Text, StringComparison.Ordinal);
        AssertFoot("Connect Claude Code", enabled: false);

        await TickAsync("Cursor");
        AssertFoot("Connect Cursor", enabled: true);

        await TickAsync("Cursor");
        AssertFoot("Connect Claude Code", enabled: false);

        tools.Runner.DoesNotStart = null;
        await TickAsync("Claude Code");
        await TickAsync("Claude Code");
        AssertFoot("Connect Claude Code", enabled: true);

        async Task TickAsync(string tool)
        {
            var box = On<CheckBox>(sheet, "ConnectFoundTool").Single(box => box.Content as string == tool);
            box.Command!.Execute(box.CommandParameter);
            await agents.Model.Opening;
            agents.Settle();
        }

        void AssertFoot(string connect, bool enabled)
        {
            Assert.Single(On<Button>(sheet, "CancelConnect"));
            var run = Assert.Single(On<Button>(sheet, "RunConnection"));
            Assert.Equal((connect, enabled), (AutomationProperties.GetName(run), run.IsEffectivelyEnabled));
            Assert.Empty(On<Button>(sheet, "CloseSheet"));
            Assert.Empty(On<Button>(sheet, "ConnectAgain"));
        }
    });

    /// <summary>
    /// Ticking more tools gives each a row naming what it changes, its exact lines closed behind Show lines, over one Reaches row, and Connect
    /// says how many; in the smallest window Reaches and the buttons stay in view. Taking the ticks away leaves the last tool's part as it is
    /// drawn alone, with its lines shown (216).
    /// </summary>
    [Fact]
    public Task Several_tools_ticked_are_a_row_each_over_one_Reaches_row() => HeadlessSession.On(async () =>
    {
        await using var agents = await ThreeTicked();
        var sheet = Sheet(agents);

        var parts = agents.Model.Tools!.Parts;
        Assert.Equal(3, parts.Count);
        Assert.Equal(parts.Select(part => part.Client.DisplayName), On<FieldRow>(sheet, string.Empty).Where(row => row.DataContext is ConnectClientViewModel && row.Label != Resources.Strings.Reaches).Select(row => row.Label));
        Assert.Equal(parts.SelectMany(part => part.Changes), On<ItemsControl>(sheet, "ConnectChanges").SelectMany(list => list.GetVisualDescendants().OfType<TextBlock>()).Select(change => change.Text));
        Assert.Empty(On<SelectableTextBlock>(sheet, "ConnectLines"));
        Assert.Empty(On<SelectableTextBlock>(sheet, "ConnectToolLines"));
        Assert.Empty(On<Expander>(sheet, "ToolManualSetup"));
        Assert.Empty(On<Expander>(sheet, "ManualSetup"));
        Assert.Empty(On<Button>(sheet, "OpenInstallLink"));
        Assert.Single(On<TextBlock>(sheet, "ConnectReach"));
        var connect = Assert.Single(On<Button>(sheet, "RunConnection"));
        Assert.True(connect.IsEffectivelyEnabled);
        Assert.Equal("Connect 3 tools", AutomationProperties.GetName(connect));
        Assert.Empty(On<Button>(sheet, "CloseSheet"));

        // Narrowing puts the open agent in the list's place behind the sheet, which keeps the keyboard.
        agents.Model.Open(agents.Model.Selected!);
        agents.Settle();
        connect.Focus(Avalonia.Input.NavigationMethod.Tab);
        agents.Window.Width = 720;
        agents.Window.Height = 520;
        agents.Settle();
        Assert.True(agents.Window.GetVisualDescendants().OfType<ListDetail>().Single(split => split.IsEffectivelyVisible).ShowsBack);
        Assert.True(connect.IsFocused, "the keyboard left the sheet for the page behind it");

        // Ticking a tool other than the one the list has chosen leaves the list in place, so the keyboard stays on the tick.
        var other = On<CheckBox>(sheet, "ConnectFoundTool").First(box => box.IsChecked == true && box.CommandParameter != agents.Model.Selected);
        agents.Model.CloseDetailCommand.Execute(null);
        agents.Settle();
        other.Focus(Avalonia.Input.NavigationMethod.Tab);

        foreach (var _ in Enumerable.Range(0, 2))
        {
            other.Command!.Execute(other.CommandParameter);
            agents.Settle();
        }

        Assert.Same(other.CommandParameter, agents.Model.Selected);
        Assert.False(agents.Model.ShowsDetail);
        Assert.True(other.IsFocused);

        foreach (var kept in new Control[] { On<TextBlock>(sheet, "ConnectReach").Single(), connect, On<Button>(sheet, "CancelConnect").Single() })
        {
            Assert.DoesNotContain(kept.GetVisualAncestors(), ancestor => ancestor is ScrollViewer);
            Assert.InRange(kept.TranslatePoint(new Point(0, kept.Bounds.Height), agents.Window)!.Value.Y, 0, agents.Window.Height);
        }

        foreach (var box in On<CheckBox>(sheet, "ConnectFoundTool").Where(box => box.IsChecked == true).Take(2).ToList())
        {
            box.Command!.Execute(box.CommandParameter);
        }

        agents.Settle();
        Assert.Single(On<SelectableTextBlock>(sheet, "ConnectLines"));
        Assert.Empty(On<Button>(sheet, "ToggleLines"));
        Assert.Single(On<Expander>(sheet, "ToolManualSetup"));
        Assert.Equal(agents.Model.Connection!.ActionLabel, AutomationProperties.GetName(connect));
    });

    /// <summary>
    /// The keyboard opens and closes one tool's lines in place, keeping its place on the button, which names the tool; the other rows and
    /// their open lines stay as they were when a choice of tools changes elsewhere.
    /// </summary>
    [Fact]
    public Task Show_lines_opens_one_tools_exact_lines_from_the_keyboard() => HeadlessSession.On(async () =>
    {
        await using var agents = await ThreeTicked();
        var sheet = Sheet(agents);
        var part = agents.Model.Tools!.Parts[1];
        var toggle = On<Button>(sheet, "ToggleLines")[1];
        Assert.Equal(("Show lines", "Show lines for " + part.Client.DisplayName), (toggle.Content, AutomationProperties.GetName(toggle)));

        toggle.Focus(Avalonia.Input.NavigationMethod.Tab);
        WindowInput.Enter(agents.Window);
        agents.Settle();

        var lines = Assert.Single(On<SelectableTextBlock>(sheet, "ConnectToolLines"));
        Assert.Equal(part.RowLines, lines.Text);
        Assert.Equal(part.Client.DisplayName, AutomationProperties.GetHelpText(lines));
        Assert.True(toggle.IsFocused);
        Assert.Equal(("Hide lines", "Hide lines for " + part.Client.DisplayName), (toggle.Content, AutomationProperties.GetName(toggle)));

        var last = On<CheckBox>(sheet, "ConnectFoundTool").Last(box => box.IsChecked == true);
        last.Command!.Execute(last.CommandParameter);
        agents.Settle();
        Assert.Equal(part.RowLines, Assert.Single(On<SelectableTextBlock>(sheet, "ConnectToolLines")).Text);

        On<Button>(sheet, "ToggleLines")[1].Focus(Avalonia.Input.NavigationMethod.Tab);
        WindowInput.Enter(agents.Window);
        agents.Settle();
        Assert.Empty(On<SelectableTextBlock>(sheet, "ConnectToolLines"));
    });

    /// <summary>
    /// Each row says what a tool connected alone says of its plan, to the pointer over any of it and to a screen reader by the tool's name:
    /// where the first original of its file is kept, and that Gemini CLI starts keypaste only in a folder it trusts.
    /// </summary>
    [Fact]
    public Task Each_of_several_tools_rows_says_where_its_original_is_kept_and_what_else_it_needs() => HeadlessSession.On(async () =>
    {
        await using var agents = await ThreeTicked();
        var sheet = Sheet(agents);

        foreach (var part in agents.Model.Tools!.Parts)
        {
            var row = Assert.Single(On<StackPanel>(sheet, "ConnectToolRow"), row => row.DataContext == part);
            var said = Assert.Single(row.Children.OfType<FieldRow>());
            Assert.Equal((part.Client.DisplayName, part.ActionTip, part.ActionTip), (said.Label, AutomationProperties.GetHelpText(said), ToolTip.GetTip(row)));
            Assert.DoesNotContain(row.GetVisualDescendants().OfType<TextBlock>(), text => ToolTip.GetTip(text) is not null);
        }

        string Tip(string id) => agents.Model.Tools!.Parts.Single(part => part.Client.Id == id).ActionTip;
        Assert.Contains("keeps the first original as " + Keypaste.Core.Clients.McpConfigFile.BackupPath(Path.Combine(agents.Fixture.Home, "computer", "user", ".cursor", "mcp.json")), Tip("cursor"), StringComparison.Ordinal);
        Assert.Contains("trust", Tip("gemini-cli"), StringComparison.Ordinal);
    });

    private static async Task<AgentsFirstLevelTests.Agents> ThreeTicked()
    {
        var agents = await AgentsFirstLevelTests.Agents.StartAsync(finds: tools => tools.ClaudeCode(connected: false).Cursor(connected: false).GeminiUnreadable());
        agents.Model.StartConnectCommand.Execute(null);
        await agents.Model.Opening;
        agents.Settle();

        foreach (var box in On<CheckBox>(Sheet(agents), "ConnectFoundTool").Where(box => box is { IsChecked: false, IsEffectivelyEnabled: true }))
        {
            WindowInput.Tap(agents.Window, box);
            await agents.Model.Opening;
            agents.Settle();
        }

        return agents;
    }

    private static Border Sheet(AgentsFirstLevelTests.Agents agents) => agents.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ConnectSheet");

    // Every control of a kind shown in the sheet, by its name, or any name where none is given.
    private static T[] On<T>(Border sheet, string name)
        where T : Control =>
        [.. sheet.GetVisualDescendants().OfType<T>().Where(control => (name.Length == 0 || control.Name == name) && control.IsEffectivelyVisible)];

    /// <summary>Whether the named text is on screen; a closed disclosure may not have made it at all.</summary>
    private static bool Shown(Visual within, string name) =>
        within.GetVisualDescendants().OfType<SelectableTextBlock>().Any(block => block.Name == name && block.IsEffectivelyVisible);
}
