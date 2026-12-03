using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.App.Session;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.Tests.Session;
using Keypaste.App.Tests.ViewModels;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Keypaste.Core.Audit;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.Views;

/// <summary>
/// Agents in a real visual tree: a found tool's row offers Connect by the tool's name, its sheet leads with Add it for me,
/// says what it runs and keeps the entry to copy under Set it up by hand, and the chosen row's detail hosts the agent's settings panel.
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
        using var model = new AgentActivityViewModel(authority, fixture.Home, new ManualClock(AppClock.Start), action => Dispatcher.UIThread.Post(action), tools.Connector());
        var window = new Window { Content = new AgentActivityView { DataContext = model } };
        window.Show();
        await model.Looking;
        WindowInput.Drain();

        var row = model.Rows.Single(row => row.Label == "claude-code");
        model.Choose(row);
        WindowInput.Drain();
        var connect = window.GetVisualDescendants().OfType<Button>().Single(button => button is { Name: "ConnectTool", IsEffectivelyVisible: true } && button.DataContext == row);
        Assert.Equal("Connect Claude Code…", AutomationProperties.GetName(connect));

        connect.Command!.Press(connect.CommandParameter);
        await model.Opening;
        WindowInput.Drain();

        Assert.True(window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ConnectSheet").IsEffectivelyVisible);
        window.GetVisualDescendants().OfType<Expander>().Single(expander => expander is { Name: "ToolManualSetup", IsEffectivelyVisible: true }).IsExpanded = true;
        WindowInput.Drain();
        var shown = window.GetVisualDescendants().OfType<SelectableTextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text).ToList();
        Assert.Contains(model.Connection!.ConfigText, shown);
        Assert.Contains("claude mcp add --scope user --transport stdio keypaste --", model.Connection.Preview, StringComparison.Ordinal);
        var note = window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "ConnectNote");
        Assert.True(note.IsEffectivelyVisible);
        Assert.StartsWith(model.Connection.Preview, AutomationProperties.GetHelpText(note), StringComparison.Ordinal);

        Assert.True(row.IsOpen);
        var panel = Assert.Single(window.GetVisualDescendants().OfType<AgentSettingsView>(), panel => panel.IsEffectivelyVisible);
        Assert.Same(row.Settings, panel.DataContext);
        Assert.Equal("claude-code", row.Settings!.Agent);
        window.Close();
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
        using var model = new AgentActivityViewModel(authority, fixture.Home, clock, action => Dispatcher.UIThread.Post(action), tools.Connector());
        var window = new Window { Content = new AgentActivityView { DataContext = model } };
        window.Show();
        await model.Looking;
        WindowInput.Drain();
        var message = window.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "AuditRefusalText");
        Assert.False(message.IsEffectivelyVisible);

        Directory.CreateDirectory(log);
        await SessionOwnershipTests.RefusedRequestAsync(authority, fixture.Path_);
        model.Refresh();
        WindowInput.Drain();

        Assert.True(message.IsEffectivelyVisible);
        Assert.Equal(AgentActivityViewModel.Unrecorded(authority.LastAuditFailure!), message.Text);

        Directory.Delete(log);
        await SessionOwnershipTests.ListedRequestAsync(authority, fixture.Path_);
        model.Refresh();
        WindowInput.Drain();

        Assert.False(message.IsEffectivelyVisible);
        window.Close();
    });
    /// <summary>
    /// A tool's part of the sheet leads with Add it for me as its primary button, even while a request waits, and keeps the
    /// entry to paste under a closed Set it up by hand, which opens to show it.
    /// </summary>
    [Fact]
    public Task A_tools_sheet_leads_with_Add_it_for_me_and_keeps_the_entry_closed() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Person.Hold = true;
        var waiting = agents.RequestAsync("notes");
        while (agents.Authority.Activity.Waiting.Count == 0)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        agents.Model.ConnectCommand.Execute(agents.Model.Rows.Single(row => row.Key == "cursor"));
        await agents.Model.Opening;
        agents.Settle();
        Assert.True(agents.Model.HasWaiting);

        var sheet = agents.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ConnectSheet");
        var first = sheet.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && button.TemplatedParent is null);
        Assert.Equal("RunConnection", first.Name);
        Assert.Equal("Add it for me", AutomationProperties.GetName(first));
        Assert.Contains("primary", first.Classes);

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
    /// The sheet the + opens lists the tools found first and keeps the name and entry for a tool set up by hand under a
    /// closed Set it up by hand; giving an agent a name opens it, since the name is what that asks for.
    /// </summary>
    [Fact]
    public Task The_Connect_sheet_keeps_the_name_and_entry_under_Set_it_up_by_hand() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Model.StartConnectCommand.Execute(null);
        agents.Settle();

        var sheet = agents.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ConnectSheet");
        var byHand = sheet.GetVisualDescendants().OfType<Expander>().Single(expander => expander is { Name: "ManualSetup", IsEffectivelyVisible: true });
        Assert.False(byHand.IsExpanded);
        Assert.False(Shown(sheet, "ManualConfig"));
        Assert.DoesNotContain(sheet.GetVisualDescendants().OfType<TextBox>(), box => box is { Name: "ConnectName", IsEffectivelyVisible: true });
        var found = sheet.GetVisualDescendants().OfType<ItemsControl>().Single(list => list.Name == "FoundTools");
        Assert.True(found.IsEffectivelyVisible);
        Assert.True(found.TranslatePoint(default, sheet)!.Value.Y < byHand.TranslatePoint(default, sheet)!.Value.Y);
        agents.Model.CloseSheetCommand.Execute(null);

        await using var zed = await agents.AttachAsync(new Core.Ipc.AttachClient("Zed", "1.0", null));
        agents.Settle();
        var unnamed = agents.Model.Rows.Single(row => row.OffersNaming);
        agents.Model.GiveNameCommand.Execute(unnamed);
        agents.Settle();

        Assert.True(byHand.IsExpanded);
        var name = sheet.GetVisualDescendants().OfType<TextBox>().Single(box => box is { Name: "ConnectName", IsEffectivelyVisible: true });
        Assert.Equal("zed", name.Text);
    });

    /// <summary>Whether the named text is on screen; a closed disclosure may not have made it at all.</summary>
    private static bool Shown(Visual within, string name) =>
        within.GetVisualDescendants().OfType<SelectableTextBlock>().Any(block => block.Name == name && block.IsEffectivelyVisible);
}
