using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Who a change to an item lets do more with it: another type for a field, or an environment it leaves.</summary>
[Trait("Level", "Integration")]
public sealed class AgentGainTests : IDisposable
{
    private static readonly Who _cursor = Who.Agent("cursor");
    private static readonly DateTimeOffset _now = new(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly AccessVault _on = new();

    public void Dispose() => _on.Dispose();

    [Theory]
    [InlineData(FieldType.PrivateKey, FieldType.Text, true)]
    [InlineData(FieldType.OneTimeCode, FieldType.Secret, true)]
    [InlineData(FieldType.Secret, FieldType.Text, false)]
    [InlineData(FieldType.Text, FieldType.PrivateKey, false)]
    [InlineData(FieldType.Secret, FieldType.OneTimeCode, false)]
    public void A_type_agents_may_read_gives_more_than_one_they_never_do(FieldType from, FieldType to, bool gives)
    {
        var gains = ByType(from, to);

        Assert.Equal(gives ? [new AgentGain(Who.AllAgents, AccessRule.Block, AccessRule.Ask)] : [], gains);
    }

    [Fact]
    public void A_type_let_out_without_asking_names_who_gets_it()
    {
        var key = _on.Login("work", "github");
        _on.Keep(_on.Current.Sentences.Shown());
        Say(_cursor, AccessActions.Read, new AccessPlace(), new RuledType(FieldType.Text), AccessRule.Allow);

        Assert.Equal([new AgentGain(_cursor, AccessRule.Ask, AccessRule.Allow)], AgentGain.ByType(_on.Current, key.Item!, "password", FieldType.Secret, FieldType.Text, _now));
    }

    /// <summary>A never for one environment's private keys ends with the type there, though another environment refuses the item whatever it holds.</summary>
    [Fact]
    public void An_environment_the_type_opens_counts_although_another_refuses_it()
    {
        var key = _on.Key("billing", "dev", "DEPLOY_KEY");
        _on.Key("billing", "prod", "OTHER");
        Assert.True(_on.Vault.AddTag(_on.Vault.ReadEntries().Select(EntryName.Of).Single(entry => entry.Title == "DEPLOY_KEY"), "env:billing:prod"));
        Say(Who.AllAgents, AgentAccessTree.Every, At("billing", "prod"), null, AccessRule.Block);

        Assert.NotEmpty(AgentGain.ByType(_on.Current, key.Item!, "DEPLOY_KEY", FieldType.PrivateKey, FieldType.Text, _now));
    }

    [Theory]
    [InlineData("dev")]
    [InlineData("prod")]
    public void Leaving_an_environment_agents_never_get_gives_more_whichever_it_is(string stage)
    {
        _on.Key("billing", stage, "API_KEY");
        var item = _on.Vault.ReadEntries().Select(EntryName.Of).Single();
        Assert.False(Leaving(item, stage));

        Say(Who.AllAgents, AccessActions.Read, At("billing", stage), null, AccessRule.Block);

        Assert.True(Leaving(item, stage));
    }

    [Fact]
    public void Leaving_gives_nothing_more_while_what_is_left_refuses_it_too()
    {
        _on.Key("billing", "prod", "API_KEY");
        var item = _on.Vault.ReadEntries().Select(EntryName.Of).Single();
        Say(Who.AllAgents, AccessActions.Read, At("billing", "prod"), null, AccessRule.Block);
        Say(Who.AllAgents, AccessActions.Read, new AccessPlace(), null, AccessRule.Block);

        Assert.False(Leaving(item, "prod"));
    }

    [Fact]
    public void The_one_who_reads_a_private_key_the_most_freely_is_named()
    {
        var key = _on.Login("work", "github");
        _on.Keep(_on.Current.Sentences.Shown());
        RuledType kind = new(FieldType.PrivateKey);
        Assert.Null(AgentGain.Reader(_on.Current, key.Item!, "password", kind, _now));

        Say(Who.AllAgents, AccessActions.Read, new AccessPlace(), kind, AccessRule.Ask);
        Assert.Equal(Who.AllAgents, AgentGain.Reader(_on.Current, key.Item!, "password", kind, _now));

        Say(_cursor, AccessActions.Read, new AccessPlace(), kind, AccessRule.Allow);
        Assert.Equal(_cursor, AgentGain.Reader(_on.Current, key.Item!, "password", kind, _now));
    }

    private IReadOnlyList<AgentGain> ByType(FieldType from, FieldType to)
    {
        var key = _on.Login("work", "github");
        _on.Keep(_on.Current.Sentences.Shown());
        return AgentGain.ByType(_on.Current, key.Item!, "password", from, to, _now);
    }

    private bool Leaving(EntryName item, string stage) =>
        AgentGain.IsByLeaving(_on.Current, _on.Vault, new ProjectTagged(item, [$"env:billing:{stage}"]), _now);

    private AccessPlace At(string project, string stage) => new() { Vault = _on.Current.Vault, Project = _on.Place(project, stage).ProjectId, Stage = _on.Place(project, stage).EnvironmentId };

    private void Say(Who who, AccessActions actions, AccessPlace place, RuledType? kind, AccessRule answer) =>
        _on.Keep(_on.Current.With(new AccessSentence(AccessStatement.NewId(), who, actions, place, kind, answer)));
}
