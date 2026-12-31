using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What an agent will see of an item once it is somewhere else, which the app says before a move or a rename.</summary>
[Trait("Level", "Unit")]
public sealed class AgentAccessTests : IDisposable
{
    private const string _agent = "claude-code";

    private readonly AccessVault _vault = new();
    private readonly EntryName _github = new("Personal", "github");

    public AgentAccessTests()
    {
        _vault.Login("Personal", "github");
        _vault.Login("Work", "jira");
    }

    public void Dispose() => _vault.Dispose();

    [Fact]
    public void An_item_moved_to_a_folder_an_agent_sees_is_seen_there()
    {
        var access = Seeing(new AccessPlace { Vault = _vault.Current.Vault, Folder = _vault.Current.FoldersNamed("Work")[0] }, Sight.Shown);

        Assert.Equal(ExposureReach.None, access.Reach(_github, []));
        Assert.Equal(ExposureReach.Entry, access.ReachOnce(_github, [], new NewPlace(new EntryName("Work", "github"), IsMove: true)));
        Assert.Equal(ExposureReach.None, access.ReachOnce(new EntryName("Work", "jira"), [], new NewPlace(new EntryName("Personal", "jira"), IsMove: true)));
    }

    [Fact]
    public void What_is_set_for_an_item_or_its_folder_stays_with_it_under_another_name()
    {
        var folder = Seeing(new AccessPlace { Vault = _vault.Current.Vault, Folder = _vault.Current.FoldersNamed("Work")[0] }, Sight.Shown);
        var item = Seeing(new AccessPlace { Vault = _vault.Current.Vault, Item = _vault.Vault.EntryUuid(_github) }, Sight.Shown);

        Assert.Equal(ExposureReach.Entry, folder.ReachOnce(new EntryName("Work", "jira"), [], new NewPlace(new EntryName("Office", "jira"), IsMove: false)));
        Assert.Equal(ExposureReach.Entry, item.ReachOnce(_github, [], new NewPlace(new EntryName("Work", "github"), IsMove: true)));
        Assert.Equal(ExposureReach.Entry, item.ReachOnce(_github, [], new NewPlace(new EntryName("Personal", "gitlab"), IsMove: false)));
    }

    [Fact]
    public void A_pattern_kept_from_an_earlier_keypaste_follows_the_name()
    {
        var access = Seeing(new AccessPlace { Vault = _vault.Current.Vault, Pattern = "Personal/git*" }, Sight.Shown);

        Assert.Equal(ExposureReach.Entry, access.Reach(_github, []));
        Assert.Equal(ExposureReach.Entry, access.ReachOnce(_github, [], new NewPlace(new EntryName("Personal", "gitlab"), IsMove: false)));
        Assert.Equal(ExposureReach.None, access.ReachOnce(_github, [], new NewPlace(new EntryName("Personal", "code host"), IsMove: false)));
        Assert.Equal(ExposureReach.None, access.ReachOnce(_github, [], new NewPlace(new EntryName("Private", "github"), IsMove: false)));
    }

    [Fact]
    public void An_agent_nobody_connected_sees_nothing_wherever_an_item_goes()
    {
        var access = new AgentAccess(_vault.Current, AgentRules.Defaults, new AskingAgent(_agent, "conn-1"), ["**"], default);

        Assert.Equal(ExposureReach.None, access.Reach(_github, []));
        Assert.Equal(ExposureReach.None, access.ReachOnce(_github, [], new NewPlace(new EntryName("Work", "github"), IsMove: true)));
    }

    private AgentAccess Seeing(AccessPlace place, Sight sight)
    {
        _vault.Keep(_vault.Current.Sentences with
        {
            Seen =
            [
                new SightSentence(AccessStatement.NewId(), Who.Agent(_agent), AccessPlace.Everywhere, Sight.Unlisted),
                new SightSentence(AccessStatement.NewId(), Who.Agent(_agent), place, sight),
            ],
        });
        return new AgentAccess(_vault.Current, TestRules.Connecting(AgentRules.Defaults, _agent), new AskingAgent(_agent, "conn-1"), [], default);
    }
}
