using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
        Assert.Contains("claude mcp add --scope user --transport stdio keypaste --", model.Connection!.Preview, StringComparison.Ordinal);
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
        using var looking = new ManualResetEventSlim();
        tools.Runner.Hold = looking;
        using var model = new AgentActivityViewModel(authority, fixture.Home, clock, UiThread.Post, tools.Connector());
        var window = new Window { Content = new AgentActivityView { DataContext = model } };
        window.Show();
        WindowInput.Drain();
        var row = Assert.Single(model.Rows);
        Assert.Same(row, model.Selected);
        Assert.False(row.OffersDisconnect);

        looking.Set();
        await model.Looking;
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
        var waiting = agents.RequestAsync("notes");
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
    /// The sheet the + opens lists the tools found and ticks the first, whose part shows under the list with its own Set it up by hand
    /// closed (216); giving an agent a name ticks none and opens the name and entry for a tool set up by hand, since the name is what that asks for.
    /// </summary>
    [Fact]
    public Task The_Connect_sheet_keeps_the_name_and_entry_under_Set_it_up_by_hand() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Model.StartConnectCommand.Execute(null);
        agents.Settle();

        await agents.Model.Opening;
        agents.Settle();

        var sheet = agents.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ConnectSheet");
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
        Assert.Equal(34, name.Bounds.Height);
        name.Text = "bad/name";
        agents.Settle();
        Assert.Contains(":error", name.Classes);
        name.Text = "zed";
        agents.Settle();
        Assert.DoesNotContain(":error", name.Classes);
    });

    /// <summary>
    /// Ticking a second tool shows each one's lines under a heading that names it, over one Reaches row for both, and Connect says how many;
    /// taking a tick away leaves the other tool's part as it is drawn alone (216).
    /// </summary>
    [Fact]
    public Task Several_tools_ticked_show_each_ones_lines_over_one_Reaches_row() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Model.StartConnectCommand.Execute(null);
        await agents.Model.Opening;
        agents.Settle();
        var sheet = agents.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ConnectSheet");
        T[] On<T>(string name) where T : Control => [.. sheet.GetVisualDescendants().OfType<T>().Where(control => control.Name == name && control.IsEffectivelyVisible)];
        var second = On<CheckBox>("ConnectFoundTool").First(box => box is { IsChecked: false, IsEffectivelyEnabled: true });

        WindowInput.Tap(agents.Window, second);
        await agents.Model.Opening;
        agents.Settle();

        var parts = agents.Model.Tools!.Parts;
        Assert.Equal(2, parts.Count);
        Assert.Equal(2, On<CheckBox>("ConnectFoundTool").Count(box => box.IsChecked == true));
        Assert.Equal(parts.Select(part => part.AddedLines), On<SelectableTextBlock>("ConnectLines").Select(lines => lines.Text));
        Assert.All(parts, part => Assert.Contains(part.Client.DisplayName, part.AddsHeading, StringComparison.Ordinal));
        Assert.Single(On<TextBlock>("ConnectReach"));
        Assert.Empty(On<Expander>("ToolManualSetup"));
        Assert.Empty(On<Expander>("ManualSetup"));
        Assert.Empty(On<Button>("OpenInstallLink"));
        var connect = Assert.Single(On<Button>("RunConnection"));
        Assert.True(connect.IsEffectivelyEnabled);
        Assert.Equal("Connect 2 tools", Avalonia.Automation.AutomationProperties.GetName(connect));
        Assert.Single(On<Button>("CancelConnect"));
        Assert.Empty(On<Button>("CloseSheet"));

        WindowInput.Tap(agents.Window, On<CheckBox>("ConnectFoundTool").First(box => box.IsChecked == true));
        agents.Settle();

        Assert.Single(On<SelectableTextBlock>("ConnectLines"));
        Assert.Single(On<Expander>("ToolManualSetup"));
        Assert.Equal(agents.Model.Connection!.ActionLabel, Avalonia.Automation.AutomationProperties.GetName(connect));
    });

    /// <summary>Whether the named text is on screen; a closed disclosure may not have made it at all.</summary>
    private static bool Shown(Visual within, string name) =>
        within.GetVisualDescendants().OfType<SelectableTextBlock>().Any(block => block.Name == name && block.IsEffectivelyVisible);
}
