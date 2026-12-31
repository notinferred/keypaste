using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>An agent has what a vault's rules give it only while that vault holds the ID the agent has on this computer.</summary>
[Trait("Level", "Integration")]
public sealed class AgentConnectionsTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _other = "cursor";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-connections-").FullName;
    private readonly Vault _personal;
    private readonly Vault _work;

    public AgentConnectionsTests()
    {
        _personal = Create("personal");
        _work = Create("work");
    }

    public void Dispose()
    {
        _personal.Dispose();
        _work.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private string ConnectionsPath => Path.Combine(Path.GetDirectoryName(KeypasteHome.HomeIdPath(_directory))!, "agent-connections.json");

    [Fact]
    public void Disconnecting_ends_what_an_agent_had_in_every_vault_and_keeps_every_never()
    {
        Connect(_personal);
        Connect(_work);

        Disconnect();

        foreach (var vault in new[] { _personal, _work })
        {
            var held = Read(vault);
            Assert.Equal([_other], held.Agents.Select(agent => agent.Name));
            Assert.DoesNotContain(held.Sentences.Access, said => said.Who.Name == _agent && said.Answer == AccessRule.Allow);
            Assert.Contains(held.Sentences.Access, said => said.Who.Name == _agent && said.Answer == AccessRule.Block);
            Assert.Contains(held.Sentences.Access, said => said.Who.Name == _other && said.Answer == AccessRule.Allow);
        }
    }

    /// <summary>Connected again under its name, an agent is back in that vault alone, and what it was allowed before stays ended.</summary>
    [Fact]
    public void An_agent_connected_again_is_connected_in_that_vault_alone_and_asks_about_everything()
    {
        Connect(_personal);
        Connect(_work);
        Disconnect();

        Change(_personal, rules => rules.Connecting(_agent));

        var here = Read(_personal);
        Assert.Contains(here.Agents, agent => agent.Name == _agent);
        Assert.DoesNotContain(here.Sentences.Access, said => said.Who.Name == _agent && said.Answer == AccessRule.Allow);
        Assert.DoesNotContain(Read(_work).Agents, agent => agent.Name == _agent);
    }

    /// <summary>What every agent was allowed goes with the last one, so the next one connected starts by asking.</summary>
    [Fact]
    public void What_all_agents_may_do_ends_with_the_last_one()
    {
        Change(_personal, rules => rules.Connecting(_agent).Letting(FieldType.Secret).Saying(FieldType.Note, AccessRule.Block));

        Disconnect();

        var held = Read(_personal);
        Assert.Empty(held.Agents);
        Assert.DoesNotContain(held.Sentences.Access, said => said.Answer == AccessRule.Allow);
        Assert.Contains(held.Sentences.Access, said => said is { IsDefault: false, Answer: AccessRule.Block });
    }

    /// <summary>With the IDs lost or unreadable, nothing counts as connected, and each never holds.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{\"claude-code\":null}")]
    public void With_the_ids_lost_nothing_is_connected_until_it_is_connected_again(string? left)
    {
        Connect(_personal);

        if (left is null)
        {
            File.Delete(ConnectionsPath);
        }
        else
        {
            File.WriteAllText(ConnectionsPath, left);
        }

        var lost = Read(_personal);
        Assert.Empty(lost.Agents);
        Assert.DoesNotContain(lost.Sentences.Access, said => said.Answer == AccessRule.Allow);
        Assert.Contains(lost.Sentences.Access, said => said is { IsDefault: false, Answer: AccessRule.Block });

        Change(_personal, rules => rules.Connecting(_agent));
        Assert.Equal([_agent], Read(_personal).Agents.Select(agent => agent.Name));
    }

    /// <summary>An agent whose rules are from a keypaste that kept no IDs stays connected, but not once it was disconnected, or may have been.</summary>
    [Fact]
    public void An_agent_without_an_id_is_connected_until_it_is_disconnected_once()
    {
        var earlier = TestRules.Connecting(AgentRules.Defaults, _agent, _other);
        var connections = AgentConnections.In(_directory);
        Assert.Equal(earlier, connections.Without(earlier));

        Disconnect();
        Assert.Equal([_other], connections.Without(earlier).Agents.Select(agent => agent.Name));

        File.WriteAllText(ConnectionsPath, "not json");
        Assert.Empty(connections.Without(earlier).Agents);
        Assert.True(connections.TryDisconnect("codex", out var problem), problem);
        Assert.Empty(connections.Without(earlier).Agents);
    }

    private void Connect(Vault vault) => Change(vault, rules => (rules with { Sentences = rules.Sentences with { Reading = [new ReadingSentence("one", Who.Agent(_agent), IsOn: true), new ReadingSentence("other", Who.Agent(_other), IsOn: true)] } })
        .Connecting(_agent, _other)
        .Letting(FieldType.Secret, _agent)
        .Letting(FieldType.Secret, _other)
        .Saying(FieldType.Note, AccessRule.Block, _agent));

    private void Disconnect() => Assert.True(AgentConnections.In(_directory).TryDisconnect(_agent, out var problem), problem);

    private void Change(Vault vault, Func<AgentRules, AgentRules> change) => Assert.True(Rules(vault).TryChange(change, out var problem), problem);

    private AgentRules Read(Vault vault)
    {
        var rules = Rules(vault);
        Assert.True(rules.TryRead(out var held, out var problem), problem);
        Assert.Null(rules.Ignored);
        return held;
    }

    private SealedAgentRules Rules(Vault vault) => new(AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, vault.Path)), () => vault, new RulesWrite(), edit =>
    {
        edit(vault);
        vault.Save();
        return AgentSave.Saved;
    });

    private Vault Create(string name)
    {
        var vault = ClaimedVault.Create(Path.Combine(_directory, name + ".kdbx"), EnvStoreTests.MasterPassword);
        vault.Save();
        return vault;
    }
}
