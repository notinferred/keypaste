using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Agents;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Agents;

/// <summary>
/// Agents › Every agent holds the rules every agent follows, which Settings no longer does: its entry in the list and an agent's
/// Change for every agent open it in the detail, and its run switch goes on only once the person confirms it.
/// </summary>
[Trait("Level", "UI")]
public sealed class EveryAgentPageTests
{
    [Fact]
    public Task Rule_choices_fit_the_narrow_window_and_align_with_the_facts_when_wide() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync(860 - WindowChrome.RailWidth);
        agents.Model.OpenEveryAgentCommand.Press();
        agents.Settle();

        CheckChoices(412);

        agents.Window.Width = 960 - WindowChrome.RailWidth;
        agents.Settle();
        CheckChoices(512);

        agents.Window.Width = 1280 - WindowChrome.SidebarWidth;
        agents.Settle();
        CheckChoices(644);

        void CheckChoices(double rowWidth)
        {
            var menus = agents.Window.GetVisualDescendants().OfType<ComboBox>()
                .Where(menu => menu.IsEffectivelyVisible && menu.Name is "NewRuleType" or "NewRuleAgent" or "NewRuleVault" or "NewRuleProject")
                .ToArray();
            Assert.Contains(menus, menu => menu.Name == "NewRuleType");
            foreach (var menu in menus)
            {
                var row = menu.FindAncestorOfType<FieldRow>()!;
                Assert.Equal(rowWidth, row.Bounds.Width);
                var left = menu.TranslatePoint(default, row)!.Value.X;
                Assert.True(left + menu.Bounds.Width <= rowWidth - 12);
                if (rowWidth >= 512)
                {
                    Assert.Equal(242, left);
                }
            }

            var answer = Shown<ItemsControl>(agents.Window, "NewRuleAnswer");
            var segments = answer.GetVisualDescendants().OfType<ChoiceSegment>().ToArray();
            Assert.NotEmpty(segments);
            Assert.All(segments, segment =>
                Assert.True(segment.TranslatePoint(new Point(segment.Bounds.Width, 0), answer)!.Value.X <= answer.Bounds.Width));
        }
    });

    [Fact]
    public Task Every_agent_opens_from_the_list_and_from_an_agents_page_and_settings_has_no_agents_section() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        var model = agents.Model;

        var every = Shown<Button>(agents.Window, "OpenEveryAgent");
        var label = every.GetVisualDescendants().OfType<TextBlock>().Single();
        Assert.Equal(13, label.FontSize);
        every.Command!.Press();
        agents.Settle();

        Assert.True(model.ShowsEveryAgent);
        AssertColor(every, "KpInk", label.Foreground);

        // Its own entry is the one selected row; the agent whose page was open keeps no highlight, and opens again from the keyboard.
        var rows = Shown<ListBox>(agents.Window, "AgentRows");
        Assert.Null(rows.SelectedItem);
        rows.GetVisualDescendants().OfType<ListBoxItem>().First(row => row.DataContext is AgentRow).Focus(NavigationMethod.Tab);
        agents.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        agents.Settle();
        Assert.False(model.ShowsEveryAgent);
        Assert.Same(model.Selected, rows.SelectedItem);
        every.Command!.Press();
        agents.Settle();
        Assert.Single(agents.Window.GetVisualDescendants().OfType<EveryAgentView>(), view => view.IsEffectivelyVisible);
        Assert.DoesNotContain(agents.Window.GetVisualDescendants().OfType<AgentSettingsView>(), view => view.IsEffectivelyVisible);

        model.Choose(model.Rows.Single(row => row.Key == "claude-code"));
        agents.Settle();
        Assert.False(model.ShowsEveryAgent);
        AssertColor(every, "KpText2", label.Foreground);
        Assert.DoesNotContain(agents.Window.GetVisualDescendants().OfType<EveryAgentView>(), view => view.IsEffectivelyVisible);

        var change = Shown<Button>(agents.Window, "ChangeCanSee");
        Assert.Equal(12, change.FontSize);
        Assert.Equal(11.5, Shown<Button>(agents.Window, "OpenActivity").FontSize);
        change.Command!.Press();
        agents.Settle();
        Assert.True(model.ShowsEveryAgent);

        Assert.DoesNotContain(SettingsSectionChoice.All, section => section.AutomationId == "SectionAgents");
    });

    /// <summary>An empty list offers only Connect; Every agent shows with the first agent and goes, its page too, with the last.</summary>
    [Fact]
    public Task Every_agent_shows_only_while_an_agent_is_listed() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync(listsAgents: false);
        Assert.Empty(agents.Model.Rows);
        Assert.True(IsShown("NoAgents"));
        Assert.False(IsShown("OpenEveryAgent"));
        Assert.False(agents.Model.OpenEveryAgentCommand.CanExecute(null));

        await using (await agents.AttachAsync(new AttachClient("Zed", "1.0", null)))
        {
            agents.Settle();
            Assert.False(IsShown("NoAgents"));
            Shown<Button>(agents.Window, "OpenEveryAgent").Command!.Press();
            agents.Settle();
            Assert.True(IsShown("EveryAgentPage"));
        }

        await Eventually.HoldsAsync(() => { agents.Settle(); return agents.Model.Rows.Count == 0; }, TimeSpan.FromSeconds(10), "the agent stayed listed");
        Assert.True(IsShown("NoAgents"));
        Assert.False(IsShown("OpenEveryAgent"));
        Assert.False(IsShown("EveryAgentPage"));

        bool IsShown(string name) => agents.Window.GetVisualDescendants().OfType<Control>().Any(control => control.Name == name && control.IsEffectivelyVisible);
    });

    /// <summary>With the row gone the default rules still decide the first agent's requests: a password is asked, a website is not.</summary>
    [Fact]
    public Task The_default_rules_hold_for_the_first_agent_of_an_empty_list() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync(listsAgents: false, arrange: vault =>
            vault.UpdateEntry(new VaultEntry { Title = "example", Password = TempVault.ExamplePassword, Url = "https://example.com" }));
        Assert.False(agents.Model.OffersEveryAgent);
        Assert.False(Rules(agents).EveryAgentRuns);
        agents.Person.Hold = true;

        var website = await agents.RequestAsync("url");
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (website!.Decision, website.Method));

        var password = agents.RequestAsync("password");
        await Eventually.HoldsAsync(() => agents.Authority.Activity.Waiting.Count == 1, TimeSpan.FromSeconds(10), "the password was not asked");
        agents.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(AuditDecision.Denied, (await password)!.Decision);
    });

    [Fact]
    public Task The_rule_menu_lights_under_the_pointer_and_opens_from_the_keyboard() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Model.OpenEveryAgentCommand.Press();
        agents.Settle();
        var window = agents.Window;
        var canSee = Shown<Button>(window, "CanSeeMenu");
        Assert.Equal(new Size(24, 28), canSee.Bounds.Size);
        var row = canSee.GetVisualAncestors().OfType<FieldRow>().First();
        Assert.True(new Rect(row.Bounds.Size).Contains(new Rect(canSee.TranslatePoint(default, row)!.Value, canSee.Bounds.Size)));
        var arrow = canSee.GetVisualDescendants().OfType<KpIcon>().Single();
        Assert.Equal(canSee.Bounds.Width, arrow.TranslatePoint(default, canSee)!.Value.X + arrow.Bounds.Width);
        var button = Shown<Button>(window, "EveryAgentAsks");
        WindowInput.Reveal(window, button);
        Assert.Equal("When an agent asks, Each type's default", AutomationProperties.GetName(button));
        Assert.Equal($"Can see, {Shown<TextBlock>(window, "EveryAgentCanSee").Text}", AutomationProperties.GetName(canSee));
        Assert.Equal(28, button.Bounds.Height);
        var words = Assert.IsType<StackPanel>(button.Content);
        Assert.Equal(4, words.Spacing);
        Assert.Equal(13, words.Children.OfType<TextBlock>().Single().FontSize);
        Assert.Equal(12, words.Children.OfType<KpIcon>().Single().Size);
        var face = button.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");
        WindowInput.Hover(window, button);
        AssertColor(button, "KpFillHover", face.Background);
        WindowInput.Leave(window);

        Assert.True(button.Focus(NavigationMethod.Tab));
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.True(button.Flyout!.IsOpen);
        AssertColor(button, "KpFillHover", face.Background);
        button.Flyout.Hide();
    });

    /// <summary>Turning the run switch on shows the confirmation first; once confirmed, the switch is on and an agent with no run of its own may ask to run commands.</summary>
    [Fact]
    public Task Its_run_switch_turns_on_only_once_confirmed() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Model.OpenEveryAgentCommand.Press();
        agents.Settle();
        var run = Shown<ToggleSwitch>(agents.Window, "RunCommands");
        Assert.False(run.IsChecked);

        agents.Model.EveryAgent!.RunsCommands = true;
        agents.Settle();

        Assert.True(Shown<Border>(agents.Window, "GrantConfirmation").IsEffectivelyVisible);
        var statement = Shown<TextBlock>(agents.Window, "LooseningStatement");
        Assert.Equal(AgentRules.RunConfirmation, statement.Text);
        Assert.Equal(statement.FindResource("KpFontSizeMeta"), statement.FontSize);
        Assert.Equal(TextWrapping.Wrap, statement.TextWrapping);
        Assert.False(Rules(agents).EveryAgentRuns);

        Shown<Button>(agents.Window, "ConfirmLoosening").Command!.Press();
        agents.Settle();

        Assert.True(run.IsChecked);
        Assert.True(Rules(agents).Runs("claude-code"));
    });

    /// <summary>
    /// Clicking a switch that needs a confirmation leaves it drawn off while the confirmation waits, and Cancel leaves it off, as the
    /// stored rule is, for the run and hosts switches alike.
    /// </summary>
    [Theory]
    [InlineData("RunCommands")]
    [InlineData("ShowHostsAndReferences")]
    public Task A_switch_clicked_on_and_cancelled_is_drawn_off(string name) => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Model.OpenEveryAgentCommand.Press();
        agents.Settle();

        var before = Rules(agents);
        var toggle = Shown<ToggleSwitch>(agents.Window, name);
        Assert.False(toggle.IsChecked);
        WindowInput.Reveal(agents.Window, toggle);

        WindowInput.Tap(agents.Window, toggle);
        agents.Settle();

        Assert.True(Shown<Border>(agents.Window, "GrantConfirmation").IsEffectivelyVisible, $"{name} clicked on showed no confirmation");
        Assert.False(toggle.IsChecked, $"{name} is drawn on while its confirmation waits");

        var cancel = Shown<Button>(agents.Window, "CancelLoosening");
        WindowInput.Reveal(agents.Window, cancel);
        WindowInput.Tap(agents.Window, cancel);
        agents.Settle();

        Assert.False(agents.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "GrantConfirmation").IsEffectivelyVisible);
        Assert.False(toggle.IsChecked, $"{name} is drawn on after Cancel, while its rule is off");
        Assert.Equal(before, Rules(agents));
    });

    /// <summary>An agent's page offers Every agent's run, marked as the default, beside its own Off and On, and choosing it again removes its own.</summary>
    [Fact]
    public Task An_agents_run_follows_every_agent_until_its_page_sets_its_own() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        using var page = new AgentSettingsViewModel(agents.Authority, "claude-code");

        Assert.Equal(["Off (default)", "Off", "On"], page.RunChoices.Select(choice => choice.Words));
        Assert.True(page.RunChoices[0].IsChosen);

        page.ChooseCommand.Press(page.RunChoices[2]);
        var own = Rules(agents).RunFor("claude-code");
        page.ChooseCommand.Press(page.RunChoices[0]);

        Assert.True(own);
        Assert.Null(Rules(agents).RunFor("claude-code"));
        Assert.False(Rules(agents).Runs("claude-code"));
    });

    private static AgentRules Rules(AgentsFirstLevelTests.Agents agents)
    {
        Assert.True(agents.Authority.TryRules(out var rules, out _));
        return rules;
    }

    private static void AssertColor(Control control, string key, IBrush? brush)
    {
        Assert.True(control.TryFindResource(key, control.ActualThemeVariant, out var token));
        Assert.Equal(((ISolidColorBrush)token!).Color, ((ISolidColorBrush)brush!).Color);
    }

    private static T Shown<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name && control.IsEffectivelyVisible);
}
