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
    public void With_nothing_set_all_agents_ask_once_in_every_environment()
    {
        using TableFixture on = new();
        var row = Assert.Single(Rows(on));
        Assert.Equal(Strings.AllAgents, row.Name);
        Assert.Equal(on.Table.Environments.Count, row.Answers.Count);
        Assert.All(row.Answers, answer => Assert.Equal(Strings.AsksOnce, answer));
    }

    [Fact]
    public void An_agent_is_named_only_where_it_differs_and_says_the_same_elsewhere()
    {
        using TableFixture on = new(seed: vault => TestRules.Keep(vault, rules => rules
            .SayingIn(vault, AccessActions.Read, AccessRule.Allow, TestRules.Environment(vault, _project, "dev"))
            .SayingIn(vault, AccessActions.Read, AccessRule.Block, TestRules.Environment(vault, _project, "prod"), "Cursor")
            .SayingIn(vault, AccessActions.Read, AccessRule.Allow, TestRules.Environment(vault, _project, "dev"), "codex")));

        var rows = Rows(on);
        Assert.Equal([Strings.AllAgents, "Cursor"], rows.Select(row => row.Name));
        Assert.Equal([.. on.Table.Environments.Select(environment => environment == "dev" ? Strings.WithoutAsking : Strings.AsksOnce)], rows[0].Answers);
        Assert.Equal([.. on.Table.Environments.Select(environment => environment == "prod" ? Strings.NeverGiven : Strings.SameAnswer)], rows[1].Answers);
    }

    [Fact]
    public void An_Ask_set_for_the_whole_vault_asks_each_time()
    {
        using TableFixture on = new(seed: vault => TestRules.Keep(vault, rules => rules.SayingIn(vault, AccessActions.Read, AccessRule.Ask, new AccessPlace())));

        Assert.All(Assert.Single(Rows(on)).Answers, answer => Assert.Equal(Strings.AsksEachTime, answer));
    }

    private static List<(string Name, IReadOnlyList<string> Answers)> Rows(TableFixture on)
    {
        on.Project.Agents.Read();
        return [.. on.Project.Agents.Rows.Select(row => (row.Name, (IReadOnlyList<string>)[.. row.Columns.Select(column => column.Words)]))];
    }
}
