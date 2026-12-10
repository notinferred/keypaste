using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// Agents › Every agent holds the rules every agent follows, which Settings no longer does: its entry in the list and an agent's
/// Change for every agent open it in the detail, and its run switch goes on only once the person confirms it.
/// </summary>
[Trait("Level", "UI")]
public sealed class EveryAgentPageTests
{
    [Fact]
    public Task Every_agent_opens_from_the_list_and_from_an_agents_page_and_settings_has_no_agents_section() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        var model = agents.Model;

        Shown<Button>(agents.Window, "OpenEveryAgent").Command!.Press();
        agents.Settle();

        Assert.True(model.ShowsEveryAgent);
        Assert.Single(agents.Window.GetVisualDescendants().OfType<EveryAgentView>(), view => view.IsEffectivelyVisible);
        Assert.DoesNotContain(agents.Window.GetVisualDescendants().OfType<AgentSettingsView>(), view => view.IsEffectivelyVisible);

        model.Choose(model.Rows.Single(row => row.Key == "claude-code"));
        agents.Settle();
        Assert.False(model.ShowsEveryAgent);
        Assert.DoesNotContain(agents.Window.GetVisualDescendants().OfType<EveryAgentView>(), view => view.IsEffectivelyVisible);

        Shown<Button>(agents.Window, "ChangeCanSee").Command!.Press();
        agents.Settle();
        Assert.True(model.ShowsEveryAgent);

        Assert.DoesNotContain(SettingsSectionChoice.All, section => section.AutomationId == "SectionAgents");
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
        Assert.Equal(AgentRules.RunConfirmation, Shown<TextBlock>(agents.Window, "GrantConfirmationText").Text);
        Assert.False(Rules(agents).EveryAgentRuns);

        Shown<Button>(agents.Window, "ConfirmGrant").Command!.Press();
        agents.Settle();

        Assert.True(run.IsChecked);
        Assert.True(Rules(agents).Runs("claude-code"));
    });

    /// <summary>
    /// Clicking a switch that needs a confirmation leaves it drawn off while the confirmation waits, and Cancel leaves it off, as the
    /// stored rule is, for the run, usernames and hosts switches alike.
    /// </summary>
    [Theory]
    [InlineData("RunCommands")]
    [InlineData("ShowHostsAndReferences")]
    [InlineData("ShowUsernames")]
    public Task A_switch_clicked_on_and_cancelled_is_drawn_off(string name) => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        agents.Model.OpenEveryAgentCommand.Press();
        agents.Settle();

        if (name == "ShowUsernames")
        {
            agents.Model.EveryAgent!.ShowsUsername = false;
            agents.Settle();
        }

        var before = Rules(agents);
        var toggle = Shown<ToggleSwitch>(agents.Window, name);
        Assert.False(toggle.IsChecked);
        WindowInput.Reveal(agents.Window, toggle);

        WindowInput.Tap(agents.Window, toggle);
        agents.Settle();

        Assert.True(Shown<Border>(agents.Window, "GrantConfirmation").IsEffectivelyVisible, $"{name} clicked on showed no confirmation");
        Assert.False(toggle.IsChecked, $"{name} is drawn on while its confirmation waits");

        var cancel = Shown<Button>(agents.Window, "CancelGrant");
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

    private static T Shown<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name && control.IsEffectivelyVisible);
}
