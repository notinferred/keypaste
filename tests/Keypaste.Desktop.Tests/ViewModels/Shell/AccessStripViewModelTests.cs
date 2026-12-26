using Keypaste.Core.Agents;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>
/// The access strip at the window's foot, over the rules: it shows only while an agent is allowed something until the vault locks, and End
/// ends that for the agent alone while what it is allowed for longer stays to be counted.
/// </summary>
[Trait("Level", "Unit")]
public sealed class AccessStripViewModelTests
{
    private const string _claude = "claude-code";
    private const string _cursor = "cursor";

    private readonly List<string?> _reviewed = [];
    private readonly AccessStripViewModel _strip;
    private AgentRules _rules = AgentRules.Defaults.Connecting(_claude).Connecting(_cursor);

    public AccessStripViewModelTests() => _strip = new AccessStripViewModel(
        () => AccessUntilLock.Holders(_rules),
        agent => AccessUntilLock.KeptBeyond(_rules, agent, DateTimeOffset.UtcNow),
        agent => _rules = AccessUntilLock.Ended(_rules, agent),
        _reviewed.Add);

    [Fact]
    public void Nothing_shows_while_no_agent_holds_access()
    {
        Allow(Who.Agent(_claude), end: null);
        Allow(Who.Agent(_claude), AccessEnd.AtLock, AccessRule.Block);

        Assert.False(_strip.IsShown);
        Assert.Equal(string.Empty, _strip.Sentence);
    }

    [Fact]
    public void End_ends_what_the_agent_has_until_lock_and_leaves_the_rest_counted_beside_Review()
    {
        Allow(Who.Agent(_claude), AccessEnd.AtLock);
        Allow(Who.Agent(_claude), AccessEnd.AtLock);
        Allow(Who.Agent(_claude), end: null);
        Allow(Who.Agent(_claude), AccessEnd.At(DateTimeOffset.UtcNow.AddDays(30)));
        Allow(Who.Agent(_claude), AccessEnd.At(DateTimeOffset.UtcNow.AddDays(-1)));

        Assert.Equal("Claude Code has access until lock", _strip.Sentence);
        Assert.Equal("+ 2 saved rules ·", _strip.SavedRules);
        Assert.True(_strip.OffersEnd);

        _strip.EndCommand.Execute(null);

        Assert.False(_strip.IsShown);
        Assert.Equal(2, AccessUntilLock.KeptBeyond(_rules, _claude, DateTimeOffset.UtcNow));
    }

    /// <summary>A yes for all agents is one each of them holds, and no End is offered that would end another's.</summary>
    [Fact]
    public void A_yes_for_all_agents_counts_each_one_connected()
    {
        Allow(Who.AllAgents, AccessEnd.AtLock);

        Assert.Equal("2 agents have access until lock", _strip.Sentence);
        Assert.False(_strip.OffersEnd);
        Assert.False(_strip.HasSavedRules);

        _strip.EndCommand.Execute(null);
        _strip.ReviewCommand.Execute(null);

        Assert.Equal([_claude, _cursor], AccessUntilLock.Holders(_rules));
        Assert.Equal([null], _reviewed);
    }

    [Fact]
    public void Review_opens_the_one_agent_holding_access()
    {
        Allow(Who.Agent(_claude), AccessEnd.AtLock);

        _strip.ReviewCommand.Execute(null);

        Assert.Equal([_claude], _reviewed);
    }

    private void Allow(Who who, AccessEnd? end, AccessRule answer = AccessRule.Allow)
    {
        AccessSentence sentence = new(AccessStatement.NewId(), who, AccessActions.Read, AccessPlace.Everywhere, null, answer) { End = end };
        _rules = _rules with { Sentences = _rules.Sentences with { Access = [.. _rules.Sentences.Access, sentence] } };
        _strip.Refresh();
    }
}
