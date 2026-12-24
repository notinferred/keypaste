using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Shell;

/// <summary>
/// The access strip at the window's foot, over the core's own store of answers held until the vault locks: it shows only while an agent
/// holds one, follows each answer and the lock, and End ends that agent's answers alone while its saved rules stay to be counted.
/// </summary>
[Trait("Level", "Unit")]
public sealed class AccessStripViewModelTests : IDisposable
{
    private const string _claude = "claude-code";
    private const string _cursor = "cursor";

    private readonly UntilLockedAnswers _answers = new();
    private readonly SessionLifetime _lifetime = new("session-strip");
    private readonly Dictionary<string, int> _saved = new(StringComparer.Ordinal);
    private readonly List<string?> _reviewed = [];
    private readonly AccessStripViewModel _strip;

    public AccessStripViewModelTests()
    {
        _answers.Serve(_lifetime);
        _strip = new AccessStripViewModel(_answers.All, agent => _saved.GetValueOrDefault(agent), _answers.EndByPerson, _reviewed.Add);

        // As the shell does: each change the store tells refreshes the strip.
        _answers.Changed += (_, _) => _strip.Refresh();
    }

    public void Dispose() => _lifetime.Dispose();

    [Fact]
    public void Nothing_shows_while_no_agent_holds_access()
    {
        Assert.False(_strip.IsShown);
        Assert.Equal(string.Empty, _strip.Sentence);
    }

    [Fact]
    public void An_answer_shows_the_agent_and_the_lock_hides_it_again()
    {
        Keep(_claude, 1);

        Assert.True(_strip.IsShown);
        Assert.Equal("Claude Code has access until lock", _strip.Sentence);
        Assert.True(_strip.OffersEnd);

        _lifetime.End();

        Assert.False(_strip.IsShown);
    }

    [Fact]
    public void End_ends_the_agents_answers_until_locked_and_leaves_its_saved_rules_counted_beside_Review()
    {
        _saved[_claude] = 2;
        Keep(_claude, 1);
        Keep(_claude, 2);

        Assert.Equal("+ 2 saved rules ·", _strip.SavedRules);

        _strip.EndCommand.Execute(null);

        Assert.Empty(_answers.All());
        Assert.False(_strip.IsShown);
        Assert.Equal(2, _saved[_claude]);
    }

    [Fact]
    public void The_items_agents_hold_access_to_are_named_until_it_ends()
    {
        Keep(_claude, 1);
        Keep(_cursor, 2);

        Assert.Equal([$"{1:x32}", $"{2:x32}"], _strip.Items.Order(StringComparer.Ordinal));

        _answers.EndByPerson(_claude);

        Assert.Equal([$"{2:x32}"], _strip.Items);
    }

    [Fact]
    public void Several_agents_are_counted_with_Review_alone_which_opens_the_list()
    {
        Keep(_claude, 1);
        Keep(_cursor, 1);

        Assert.Equal("2 agents have access until lock", _strip.Sentence);
        Assert.False(_strip.OffersEnd);
        Assert.False(_strip.HasSavedRules);

        _strip.EndCommand.Execute(null);
        _strip.ReviewCommand.Execute(null);

        Assert.Equal(2, _answers.All().Count);
        Assert.Equal([null], _reviewed);
    }

    [Fact]
    public void Review_opens_the_one_agent_holding_access()
    {
        Keep(_claude, 1);

        _strip.ReviewCommand.Execute(null);

        Assert.Equal([_claude], _reviewed);
    }

    private void Keep(string agent, int item) =>
        Assert.True(_answers.Keep(new UntilLockedAnswer(agent, $"{item:x32}", "password"), "rules", "work/github"));
}
