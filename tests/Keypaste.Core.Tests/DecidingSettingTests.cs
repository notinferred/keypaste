using Keypaste.Core.Approval;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A question carries the settings that decide it, so a screen can open the very one.</summary>
[Trait("Level", "Integration")]
public sealed class DecidingSettingTests : IDisposable
{
    private readonly DecidingOwner _owner = new() { Person = { Says = ApprovalAnswer.Denied } };

    public void Dispose() => _owner.Dispose();

    /// <summary>What the person set for that item and that agent is named, and not the wider setting it stands over.</summary>
    [Fact]
    public async Task An_ask_set_for_one_item_and_agent_is_the_setting_that_decides()
    {
        _owner.Say(AgentAccessTree.Every, AccessRule.Allow);
        _owner.Say(AgentAccessTree.Every, AccessRule.Ask, _owner.ItemAt("Northwind"), DecidingOwner.Claude);

        await _owner.ReadAsync("Work/Northwind");

        var decides = Assert.Single(_owner.Person.LastQuestion!.DecidedBy);
        Assert.Equal((Who.Agent(DecidingOwner.Claude), _owner.ItemAt("Northwind").Item, false), (decides.Who, decides.Place.Item, decides.IsDefault));
        Assert.Contains(_owner.Rules.Rules.Sentences.Access, each => each.Id == decides.Id);
    }

    /// <summary>A command with keys decided apart names each setting once.</summary>
    [Fact]
    public async Task A_command_names_each_setting_that_decides_a_key_of_it()
    {
        _owner.Say(AgentAccessTree.Every, AccessRule.Ask, _owner.ItemAt("STRIPE_KEY"));
        _owner.Say(AgentAccessTree.Every, AccessRule.Ask, _owner.ItemAt("MAIL_KEY"));

        await _owner.RunAsync("shop", ["STRIPE_KEY", "MAIL_KEY"]);

        Assert.Equal(
            new[] { _owner.ItemAt("STRIPE_KEY").Item, _owner.ItemAt("MAIL_KEY").Item }.Order(),
            _owner.Person.LastQuestion!.DecidedBy.Select(each => each.Place.Item).Order());
    }

    /// <summary>Where nothing was set, what decides is keypaste's own, and is marked so.</summary>
    [Fact]
    public async Task A_default_that_decides_is_marked_as_one()
    {
        await _owner.ReadAsync("Work/Northwind");

        Assert.True(Assert.Single(_owner.Person.LastQuestion!.DecidedBy).IsDefault);
    }

    /// <summary>A key the agent can't see is decided by what hides it.</summary>
    [Fact]
    public async Task A_hidden_key_names_the_scope_that_hides_it()
    {
        _owner.Hide(_owner.ItemAt("HIDDEN_KEY"));

        await _owner.SaveAsync("shop", "HIDDEN_KEY");

        var hides = Assert.IsType<SightSentence>(Assert.Single(_owner.Person.LastQuestion!.DecidedBy));
        Assert.Equal(_owner.ItemAt("HIDDEN_KEY").Item, hides.Place.Item);
    }
}
