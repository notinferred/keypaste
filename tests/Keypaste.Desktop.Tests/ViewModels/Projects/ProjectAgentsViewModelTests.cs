using Keypaste.Core.Agents;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Projects;

/// <summary>A project's Agents page says what the rules kept beside its vault answer, for all agents and for each that differs.</summary>
[Trait("Level", "Integration")]
public sealed class ProjectAgentsViewModelTests
{
    private const string _project = ProjectTableSample.Shopfront;

    [Fact]
    public void With_nothing_set_all_agents_ask_in_every_environment()
    {
        using TableFixture on = new();
        var row = Assert.Single(Rows(on));
        Assert.Equal(Strings.AllAgents, row.Name);
        Assert.Equal(on.Table.Environments.Count, row.Answers.Count);
        Assert.All(row.Answers, answer => Assert.Equal("Asks", answer));
    }

    [Fact]
    public void An_agent_is_named_only_where_it_differs_and_says_the_same_elsewhere()
    {
        using TableFixture on = new(seed: vault => TestRules.Keep(vault, rules => rules
            .SayingIn(vault, AccessActions.Use, AccessRule.Allow, TestRules.Environment(vault, _project, "dev"))
            .SayingIn(vault, AccessActions.Use, AccessRule.Block, TestRules.Environment(vault, _project, "prod"), "Cursor")
            .SayingIn(vault, AccessActions.Use, AccessRule.Allow, TestRules.Environment(vault, _project, "dev"), "codex")));

        var rows = Rows(on);
        Assert.Equal([Strings.AllAgents, "Cursor"], rows.Select(row => row.Name));
        Assert.Equal([.. on.Table.Environments.Select(environment => environment == "dev" ? "Without asking" : "Asks")], rows[0].Answers);
        Assert.Equal([.. on.Table.Environments.Select(environment => environment == "prod" ? "Never" : Strings.SameAnswer)], rows[1].Answers);
    }

    /// <summary>One key in an environment set by itself makes the environment's answer a mixed one, as its row on Agents says.</summary>
    [Fact]
    public void An_environment_with_a_key_of_its_own_answer_says_some()
    {
        using TableFixture on = new(seed: vault =>
        {
            var place = TestRules.Environment(vault, _project, "dev") with { Stage = null, Names = null };
            var item = VaultContents.Read(vault).Items.First(item => item.Projects.Contains(place.Project!, StringComparer.Ordinal));
            TestRules.Keep(vault, rules => rules.SayingIn(vault, AccessActions.Use, AccessRule.Allow, place).SayingIn(vault, AccessActions.Use, AccessRule.Ask, new AccessPlace { Item = item.Id }));
        });

        Assert.Contains("Some ask", Assert.Single(Rows(on)).Answers);
    }

    private static List<(string Name, IReadOnlyList<string> Answers)> Rows(TableFixture on)
    {
        on.Project.Agents.Read();
        return [.. on.Project.Agents.Rows.Select(row => (row.Name, (IReadOnlyList<string>)[.. row.Columns.Select(column => column.Words)]))];
    }
}
