using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// An agent's rules on its page, as a person meets them: one menu for what it gets when it asks, each kind's own menu
/// under Per category…, the rules kept exactly as they were stored, and no choice releasing a kind unasked without the
/// person's confirmation.
/// </summary>
/// <remarks>Rules are security behaviour, so each change is read back from the sealed file the authority keeps.</remarks>
[Trait("Level", "UI")]
public sealed class AgentRulesMenuTests
{
    private const string _agent = "claude-code";

    [Fact]
    public Task One_menu_says_what_an_agent_gets_and_sets_every_kind_with_per_kind_closed() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        Open(agents);

        var asks = Single(agents, "AgentAsks");
        Assert.Equal("When Claude Code asks", Avalonia.Automation.AutomationProperties.GetName(asks));
        Assert.Contains(agents.Window.GetVisualDescendants().OfType<FieldRow>(), row => row is { Label: "When Claude Code asks", IsEffectivelyVisible: true });
        Assert.DoesNotContain(agents.Window.GetVisualDescendants().OfType<FieldRow>(), row => row is { Label: "When it asks", IsEffectivelyVisible: true });
        Assert.Equal(["Each category's default", "Ask every time", "Block"], Words(agents, asks));
        Assert.Equal("Each category's default", Chosen(asks));
        Assert.False(PerKind(agents).IsExpanded);
        Assert.Empty(Visible(agents, "KindAsks"));

        Choose(agents, asks, "Block");

        Assert.False(Confirmation(agents).IsEffectivelyVisible);
        Assert.Equal("Block", Chosen(Single(agents, "AgentAsks")));
        Assert.Equal(["Block"], Checked(agents, Single(agents, "AgentAsks")));
        var rules = Sealed(agents);
        Assert.All(RuledType.All, category => Assert.Equal(AccessRule.Block, rules.RuleFor(category, _agent)));

        Choose(agents, Single(agents, "AgentAsks"), "Ask every time");

        rules = Sealed(agents);
        Assert.Equal(AccessRule.Ask, rules.RuleFor(new RuledType(FieldType.Secret), _agent));
        Assert.Equal(AccessRule.Block, rules.RuleFor(new RuledType(FieldType.PrivateKey), _agent));

        // Text values are Allow by default, so following the defaults again is confirmed first.
        Choose(agents, Single(agents, "AgentAsks"), "Each category's default");
        Assert.StartsWith("Claude Code will receive every text, URL, email", ConfirmationText(agents), StringComparison.Ordinal);
        Press(agents, "AgentConfirmAllow");

        rules = Sealed(agents);
        Assert.All(RuledType.All, category => Assert.Null(rules.RuleFor(category, _agent)));
    });

    /// <summary>
    /// An agent whose kinds differ shows each kind's stored rule under Per category…, opened, an own Ask that matches the default
    /// included; reading, and reading again, writes nothing.
    /// </summary>
    [Fact]
    public Task Stored_differences_show_under_per_kind_opened_and_reading_writes_nothing() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        Change(agents, _agent, rules => rules
            .Ruling(FieldType.Secret, AccessRule.Block, _agent)
            .Ruling(FieldType.Note, AccessRule.Ask, _agent)
            .Allowing(FieldType.File, _agent));
        var file = RulesPath(agents);
        var written = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);

        Open(agents);

        Assert.Equal("Varies by kind", Chosen(Single(agents, "AgentAsks")));
        Assert.True(PerKind(agents).IsExpanded);
        var kinds = Visible(agents, "KindAsks").ToDictionary(menu => Avalonia.Automation.AutomationProperties.GetName(menu)!, Chosen);
        Assert.Equal(RuledType.All.Count, kinds.Count);
        Assert.Equal("Block", kinds["Secrets"]);
        Assert.Equal("Ask every time", kinds["Notes"]);
        Assert.Equal("Allow without asking", kinds["Files"]);
        Assert.Equal("Ask every time (default)", kinds["One-time codes"]);

        agents.Model.Refresh();
        agents.Settle();
        Assert.Equal(written, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
    });

    /// <summary>
    /// Every choice in every menu, from rules where a default is Allow and the agent's own rules differ, releases nothing
    /// unasked that was not released before unless the person confirms it; Cancel leaves the rules as they were.
    /// </summary>
    [Fact]
    public Task No_choice_releases_a_kind_unasked_without_the_persons_confirmation() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        Change(agents, "every agent", rules => rules.Allowing(FieldType.Note));
        Open(agents);

        foreach (var menu in Visible(agents, "AgentAsks").Concat(Menus(agents)).Select(Avalonia.Automation.AutomationProperties.GetName).ToList())
        {
            foreach (var words in Words(agents, Menu(agents, menu!)))
            {
                Reset(agents);
                var before = Released(Sealed(agents));

                Choose(agents, Menu(agents, menu!), words);

                var after = Released(Sealed(agents));
                if (Confirmation(agents).IsEffectivelyVisible)
                {
                    Assert.Equal(before, after);
                    Press(agents, "AgentCancelAllow");
                    Assert.Equal(before, Released(Sealed(agents)));
                }
                else
                {
                    Assert.True(after.IsSubsetOf(before), $"{menu}: {words} released {string.Join(", ", after.Except(before))} unasked");
                }
            }
        }

        Reset(agents);
        Choose(agents, Menu(agents, "Notes"), "Allow without asking (default)");
        Assert.Contains("every note value without asking", ConfirmationText(agents), StringComparison.Ordinal);
        Press(agents, "AgentConfirmAllow");
        Assert.Null(Sealed(agents).RuleFor(new RuledType(FieldType.Note), _agent));
        Assert.Contains(new RuledType(FieldType.Note), Released(Sealed(agents)));
    });

    /// <summary>A default that becomes Allow while the person is asked to follow the defaults is asked about again, not released on the first answer.</summary>
    [Fact]
    public Task Following_the_defaults_asks_again_when_a_default_changed_meanwhile() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        Change(agents, "every agent", rules => rules.Allowing(FieldType.Note));
        Open(agents);
        Reset(agents);
        Change(agents, _agent, rules => rules.Ruling(FieldType.Secret, AccessRule.Ask, _agent));
        agents.Model.Selected!.Settings!.Refresh();
        agents.Settle();

        Choose(agents, Single(agents, "AgentAsks"), "Each category's default");
        Assert.Equal("Claude Code will receive every note value without asking, as the defaults give every agent.", ConfirmationText(agents));

        Change(agents, "every agent", rules => rules.Allowing(FieldType.Secret));
        Press(agents, "AgentConfirmAllow");

        Assert.Equal(AccessRule.Ask, Sealed(agents).RuleFor(new RuledType(FieldType.Secret), _agent));
        Assert.Equal("Claude Code will receive every secret and note value without asking, as the defaults give every agent.", ConfirmationText(agents));

        Press(agents, "AgentConfirmAllow");
        Assert.All(RuledType.All, category => Assert.Null(Sealed(agents).RuleFor(category, _agent)));
    });

    /// <summary>Notes held Block for the agent while every agent's default for them is Allow; passwords follow the default.</summary>
    private static void Reset(AgentsFirstLevelTests.Agents agents)
    {
        Change(agents, _agent, rules => RuledType.All.Aggregate(rules, (each, category) => each.Setting(new TypeRule(category, _agent, ThisVault: false, Project: null, AccessRule.Ask), null, confirmed: true)).Ruling(FieldType.Note, AccessRule.Block, _agent));
        agents.Model.Selected!.Settings!.Refresh();
        agents.Settle();
    }

    private static void Open(AgentsFirstLevelTests.Agents agents)
    {
        var claude = agents.Model.Rows.Single(row => row.Key == _agent);
        agents.Model.Choose(claude);
        agents.Settle();
        claude.Settings!.Refresh();
        agents.Settle();
    }

    private static void Change(AgentsFirstLevelTests.Agents agents, string who, Func<AgentRules, AgentRules> change) =>
        Assert.True(agents.Authority.ChangeRules(who, change).Changed);

    /// <summary>The rules as the authority reads them back from the sealed file, which must still hold its seal.</summary>
    private static AgentRules Sealed(AgentsFirstLevelTests.Agents agents)
    {
        Assert.True(agents.Authority.TryRules(out var rules, out var ignored));
        Assert.Null(ignored);
        return rules;
    }

    /// <summary>The kinds the agent receives without being asked.</summary>
    private static HashSet<RuledType> Released(AgentRules rules) =>
        [.. RuledType.All.Where(type => rules.ForTarget(type, _agent).Rule == AccessRule.Allow)];

    private static string RulesPath(AgentsFirstLevelTests.Agents agents) =>
        AgentRulesFile.For(agents.Fixture.Home, VaultIdentity.Of(agents.Fixture.Home, agents.Fixture.Path_)).Path;

    private static IEnumerable<Button> Visible(AgentsFirstLevelTests.Agents agents, string name) =>
        agents.Window.GetVisualDescendants().OfType<Button>().Where(menu => menu.Name == name && menu.IsEffectivelyVisible);

    private static Button Single(AgentsFirstLevelTests.Agents agents, string name) => Assert.Single(Visible(agents, name));

    private static IEnumerable<Button> Menus(AgentsFirstLevelTests.Agents agents) => Visible(agents, "KindAsks");

    private static Button Menu(AgentsFirstLevelTests.Agents agents, string name) =>
        Visible(agents, "AgentAsks").Concat(Menus(agents)).Single(menu => Avalonia.Automation.AutomationProperties.GetName(menu) == name);

    private static Expander PerKind(AgentsFirstLevelTests.Agents agents) =>
        agents.Window.GetVisualDescendants().OfType<Expander>().Single(expander => expander is { Name: "PerKind", IsEffectivelyVisible: true });

    private static Border Confirmation(AgentsFirstLevelTests.Agents agents) =>
        agents.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "AgentAllowConfirmation");

    /// <summary>What the menu's button says it holds.</summary>
    private static string Chosen(Button menu) => menu.GetVisualDescendants().OfType<TextBlock>().First().Text!;

    /// <summary>Opens the menu as a press opens it, hands its entries to <paramref name="use"/>, then closes it.</summary>
    private static T WithEntries<T>(AgentsFirstLevelTests.Agents agents, Button menu, Func<List<MenuItem>, T> use)
    {
        var flyout = Assert.IsType<ButtonMenu>(menu.Flyout);
        flyout.ShowAt(menu);
        WindowInput.Drain();
        var popup = (Avalonia.Controls.Primitives.Popup)typeof(Avalonia.Controls.Primitives.PopupFlyoutBase)
            .GetProperty("Popup", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(flyout)!;
        var result = use([.. popup.Child!.GetVisualDescendants().OfType<MenuItem>()]);
        flyout.Hide();
        agents.Settle();
        return result;
    }

    private static List<string> Words(AgentsFirstLevelTests.Agents agents, Button menu) =>
        WithEntries(agents, menu, entries => entries.Select(entry => (string)entry.Header!).ToList());

    private static string ConfirmationText(AgentsFirstLevelTests.Agents agents)
    {
        Assert.True(Confirmation(agents).IsEffectivelyVisible);
        return Confirmation(agents).GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "AgentAllowConfirmationText").Text!;
    }

    /// <summary>The entries the open menu draws a check beside.</summary>
    private static List<string> Checked(AgentsFirstLevelTests.Agents agents, Button menu) =>
        WithEntries(agents, menu, entries => entries
            .Where(entry => entry.GetVisualDescendants().OfType<KpIcon>().Any(icon => icon.IsEffectivelyVisible))
            .Select(entry => (string)entry.Header!)
            .ToList());

    /// <summary>Chooses an entry as a person does, by the command its menu item carries.</summary>
    private static void Choose(AgentsFirstLevelTests.Agents agents, Button menu, string words) =>
        WithEntries(agents, menu, entries =>
        {
            var entry = entries.Single(entry => (string?)entry.Header == words);
            Assert.NotNull(entry.Command);
            entry.Command.Execute(entry.CommandParameter);
            return true;
        });

    private static void Press(AgentsFirstLevelTests.Agents agents, string name)
    {
        var button = agents.Window.GetVisualDescendants().OfType<Button>().Single(button => button is { IsEffectivelyVisible: true } && button.Name == name);
        button.Command!.Execute(button.CommandParameter);
        agents.Settle();
    }
}
