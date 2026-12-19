using Keypaste.Core.Agents;
using Keypaste.Desktop.Tests.Views.Agents;
using Keypaste.Desktop.ViewModels.Agents;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Agents;

/// <summary>An agent's rule saved for a project shows as a row of its own, whose menu changes or forgets it, an Allow only once confirmed (A50).</summary>
[Trait("Level", "UI")]
public sealed class AgentSettingsViewModelTests
{
    [Fact]
    public Task A_rule_saved_in_a_project_is_its_own_row_and_its_menu_changes_or_forgets_it() => HeadlessSession.On(async () =>
    {
        await using var agents = await AgentsFirstLevelTests.Agents.StartAsync();
        var scope = new TypeRule(null, "claude-code", ThisVault: false, "keypaste-services", AccessRule.Allow);
        Assert.True(agents.Authority.ChangeRules("claude-code", rules => rules.Setting(scope, AccessRule.Allow, confirmed: true)).Changed);
        using var page = new AgentSettingsViewModel(agents.Authority, "claude-code");

        var row = Assert.Single(page.SavedRules);
        Assert.Equal(("In", "keypaste-services", "Always allow"), (row.Before, row.Project, row.Held));
        Assert.Equal(["Always allow", "Ask every time", "Block", "Forget this rule"], row.Choices.Select(choice => choice.Words));
        Assert.True(row.Choices[0].IsChosen);

        page.ChooseRuleCommand.Press(row.Choices[2]);
        Assert.Equal(AccessRule.Block, Saved(agents)?.Rule);
        Assert.Equal("Block", Assert.Single(page.SavedRules).Held);

        // Allow gives more than Block, so it waits on the person's confirmation.
        page.ChooseRuleCommand.Press(Assert.Single(page.SavedRules).Choices[0]);
        Assert.True(page.IsConfirming);
        Assert.Equal(AccessRule.Block, Saved(agents)?.Rule);
        page.ConfirmAllowCommand.Press();
        Assert.Equal(AccessRule.Allow, Saved(agents)?.Rule);

        page.ChooseRuleCommand.Press(Assert.Single(page.SavedRules).Choices[3]);
        Assert.Null(Saved(agents));
        Assert.Empty(page.SavedRules);
    });

    // The rule saved for Claude Code in keypaste-services, or null.
    private static TypeRule? Saved(AgentsFirstLevelTests.Agents agents)
    {
        Assert.True(agents.Authority.TryRules(out var rules, out _));
        return rules.Rules.SingleOrDefault(rule => rule.Project == "keypaste-services" && rule.Agent == "claude-code");
    }
}
