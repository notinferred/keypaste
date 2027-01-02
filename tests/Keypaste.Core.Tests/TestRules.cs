using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Agent rules as a test sets them: its agents connected, seeing every item and reading values, so a test says only what differs.</summary>
internal static class TestRules
{
    private static readonly string[] _agents = ["claude-code", "billing-bot", "ci-probe", "cc", "codex", "cursor", "other", "terminal-1", "test-label", "no-bridge", "n5", "f21"];

    /// <summary>The defaults, with every agent a test asks as connected in the vault and every item in view.</summary>
    internal static AgentRules Open { get; } = Connected(AgentRules.Defaults);

    /// <summary>An agent the person said is theirs whatever program uses its name, so that who asks changes nothing.</summary>
    internal static KnownAgent Theirs(string agent) => new(agent) { Confirmed = AgentConfirmation.Yes, IsAnyProgram = true };

    /// <summary>Rules with a test's agents connected in the vault and every item in view.</summary>
    internal static AgentRules Connected(AgentRules rules) =>
        (rules with { Agents = [.. _agents.Select(Theirs)], Sentences = rules.Sentences with { Reading = [new ReadingSentence("reading", Who.AllAgents, IsOn: true)] } }).Seeing(new SightSentence("view", Who.AllAgents, AccessPlace.Everywhere, Sight.Shown));

    /// <summary>The rules with more agents connected.</summary>
    internal static AgentRules Connecting(this AgentRules rules, params string[] agents) =>
        rules with { Agents = [.. rules.Agents, .. agents.Select(Theirs)] };

    /// <summary>Whether an agent is connected in the vault.</summary>
    internal static bool Knows(this AgentRules rules, string agent) => rules.Agents.Any(known => known.Name == agent);

    /// <summary>The rules without the ID each agent is given when they are first written, to compare what they say.</summary>
    internal static AgentRules WithoutConnections(AgentRules rules) =>
        rules with { Agents = [.. rules.Agents.Select(agent => agent with { Connection = null })] };

    /// <summary>The rules with an agent seeing what patterns reach and nothing else, as its AI tool's settings said.</summary>
    internal static AgentRules Viewing(this AgentRules rules, params string[] patterns) => rules with
    {
        Sentences = rules.Sentences with
        {
            Seen =
            [
                .. rules.Sentences.Seen.Where(seen => seen.IsDefault),
                new SightSentence("hidden", Who.AllAgents, AccessPlace.Everywhere, Sight.Unlisted),
                .. patterns.Select((pattern, index) => new SightSentence($"view-{index}", Who.AllAgents, new AccessPlace { Pattern = pattern }, Sight.Shown)),
            ],
        },
    };

    private static Who For(string? agent) => agent is null ? Who.AllAgents : Who.Agent(agent);

    /// <summary>The rules with one more sentence about what is seen.</summary>
    internal static AgentRules Seeing(this AgentRules rules, SightSentence sentence) =>
        rules with { Sentences = rules.Sentences with { Seen = [.. rules.Sentences.Seen, sentence] } };

    /// <summary>The rules with one more sentence, and values read where it is about reading them and nothing is said of that.</summary>
    internal static AgentRules Saying(this AgentRules rules, AccessActions actions, AccessRule answer, RuledType? kind, AccessPlace? place = null, string? agent = null) =>
        rules with { Sentences = rules.Sentences with { Reading = rules.Sentences.Reading.Count > 0 || !actions.HasFlag(AccessActions.Read) ? rules.Sentences.Reading : [new ReadingSentence("reading", Who.AllAgents, IsOn: true)], Access = [.. rules.Sentences.Access, new AccessSentence(AccessStatement.NewId(), For(agent), actions, place ?? AccessPlace.Everywhere, kind, answer) { Kept = answer == AccessRule.Allow && place is null or { Project: null, Names: null, Folder: null, Item: null, Pattern: null } ? Everything : null }] } };

    /// <summary>What a wide yes is for where everything was found when it was given.</summary>
    internal static ScopeKept Everything { get; } = new([new AccessPlace { Stages = StageKind.Any }], Enum.GetValues<ItemKind>(), HasPrivateKeys: true);

    /// <summary>The rules with one more sentence for every type its actions reach unnamed, or one.</summary>
    internal static AgentRules Saying(this AgentRules rules, AccessActions actions, AccessRule answer, AccessPlace? place = null, FieldType? type = null, string? agent = null) =>
        rules.Saying(actions, answer, type is { } kind ? new RuledType(kind) : null, place, agent);

    /// <summary>The rules with one more sentence about a place in one open vault, by the ID that vault has in them.</summary>
    internal static AgentRules SayingIn(this AgentRules rules, Vault vault, AccessActions actions, AccessRule answer, AccessPlace place, string? agent = null, FieldType? type = null, string? pick = null)
    {
        var linked = LinkedAccess.Read(vault, VaultIdentity.Of(Path.GetDirectoryName(vault.Path)!, vault.Path), rules.Sentences);
        return rules with { Sentences = linked.With(new AccessSentence(AccessStatement.NewId(), For(agent), actions, place with { Vault = linked.Vault }, type is { } kind ? new RuledType(kind) : null, answer) { Picks = pick is null ? [] : [pick] }) };
    }

    /// <summary>Keeps a change to a vault's rules in the home the vault is in, sealed as the app seals them.</summary>
    internal static void Keep(Vault vault, Func<AgentRules, AgentRules> change)
    {
        var home = Path.GetDirectoryName(vault.Path)!;
        SealedAgentRules rules = new(AgentRulesFile.For(home, VaultIdentity.Of(home, vault.Path)), () => vault, new RulesWrite(), edit =>
        {
            edit(vault);
            vault.Save();
            return AgentSave.Saved;
        });
        Assert.True(rules.TryChange(change, out var problem), problem);
    }

    /// <summary>A project's environment in a vault, given its IDs, as a sentence there names it.</summary>
    internal static AccessPlace Environment(Vault vault, string project, string environment)
    {
        ProjectRecords.EnsurePlace(vault, project, environment);
        var memberships = ProjectMemberships.Read(vault);
        var id = memberships.IdsOf(project).Single();
        return new AccessPlace { Project = id, Stage = memberships.StageIdsOf(id, environment).Single() };
    }

    /// <summary>The rules with reading one type's values answered so, everywhere; a never refuses using them too, and null takes the answer back.</summary>
    internal static AgentRules Saying(this AgentRules rules, FieldType type, AccessRule? answer, string? agent = null)
    {
        var without = rules with { Sentences = rules.Sentences with { Access = [.. rules.Sentences.Access.Where(said => said.IsDefault || said.Kind != new RuledType(type) || said.Who != For(agent))] } };
        return answer is { } said ? without.Saying(said == AccessRule.Block ? AccessActions.Read | AccessActions.Use | AccessActions.Make : AccessActions.Read, said, null, type, agent) : without;
    }

    /// <summary>The rules with one type's values read without asking.</summary>
    internal static AgentRules Letting(this AgentRules rules, FieldType type, string? agent = null) => rules.Saying(type, AccessRule.Allow, agent);
}

/// <summary>An owner's rules with values read whatever they say of that, for a test about what else holds while they aren't used.</summary>
internal sealed class ReadingRules(IAgentRules rules) : IAgentRules
{
    public string? Ignored => rules.Ignored;

    public bool TryRead([NotNullWhen(true)] out AgentRules? read, out string problem)
    {
        read = rules.TryRead(out var held, out problem) ? held with { Sentences = held.Sentences with { Reading = [new ReadingSentence("reading", Who.AllAgents, IsOn: true)] } } : null;
        return read is not null;
    }

    public bool TryChange(Func<AgentRules, AgentRules> change, out string problem) => rules.TryChange(change, out problem);
}
