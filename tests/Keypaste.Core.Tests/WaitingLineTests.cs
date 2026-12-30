using Keypaste.Core.Approval;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The one waiting line on its own: a browser's request goes to the front of those that have not had their turn, a
/// request that never waits is refused while any card is up, and each request is told its place as it changes.
/// </summary>
[Trait("Level", "Unit")]
public sealed class WaitingLineTests
{
    [Fact]
    public void A_browser_request_goes_ahead_of_those_that_have_not_had_their_turn_behind_the_browsers_already_there()
    {
        var turns = new PromptTurns();
        var shown = turns.Join("agent\0claude-code")!;
        var agent = turns.Join("agent\0cursor")!;
        var browser = turns.Join(ApprovalGate.Browsers, front: true)!;
        var later = turns.Join(ApprovalGate.Browsers, front: true)!;

        Assert.Same(shown, turns.Current);
        Assert.Equal([1, 2, 3, 4], new[] { shown, browser, later, agent }.Select(entry => turns.PlaceOf(entry).Place));

        turns.Finish(shown);

        Assert.Same(browser, turns.Current);
        Assert.True(browser.HasHadTurn);
        Assert.False(agent.HasHadTurn);
    }

    /// <summary>The line counts its requests, the one shown and those behind it, and not a card held after its request ended.</summary>
    [Fact]
    public void The_line_counts_its_requests_and_not_a_held_card()
    {
        var turns = new PromptTurns();
        var shown = turns.Join("agent\0claude-code")!;
        turns.Join("agent\0cursor");
        turns.Join("agent\0codex");
        Assert.Equal(3, turns.Requests);

        turns.Hold(shown);
        turns.Finish(shown);
        Assert.Equal(2, turns.Requests);
    }

    /// <summary>A lock leaves nothing on the line, whether a request's time ran out just before it or just after.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_lock_empties_the_line_in_either_order(bool lockFirst)
    {
        using var owner = new CancellationTokenSource();
        Withdrawals.AddOwner(owner.Token);
        var turns = new PromptTurns();
        var shown = turns.Join("agent\0claude-code")!;

        if (lockFirst)
        {
            Lock();
            turns.Hold(shown);
        }
        else
        {
            turns.Hold(shown);
            Lock();
        }

        turns.Finish(shown);
        Assert.Null(turns.Current);
        Assert.Equal((0, 0), turns.PlaceOf(shown));

        void Lock()
        {
            owner.Cancel();
            turns.DismissHeld();
        }
    }

    [Fact]
    public void A_request_that_never_waits_takes_an_empty_line_and_is_busy_while_any_card_is_up()
    {
        var turns = new PromptTurns();
        var hook = turns.Join(null);

        Assert.NotNull(hook);
        Assert.Null(turns.Join(null));

        turns.Finish(hook!);
        var agent = turns.Join("agent\0claude-code")!;

        Assert.Null(turns.Join(null));
        turns.Hold(agent);
        turns.Finish(agent);
        Assert.Null(turns.Join(null));

        turns.Dismiss(agent);
        Assert.NotNull(turns.Join(null));
    }

    [Fact]
    public void Terminal_edits_wait_in_the_line_under_their_own_bound()
    {
        var turns = new PromptTurns();
        turns.Join("agent\0claude-code");

        var edits = Enumerable.Range(0, WaitingRequests.MaximumPerAsker).Select(_ => turns.Join(ApprovalGate.TerminalEdits)).ToList();

        Assert.All(edits, Assert.NotNull);
        Assert.Null(turns.Join(ApprovalGate.TerminalEdits));
        Assert.Equal(WaitingRequests.MaximumPerAsker, turns.Waiting);
    }

    [Fact]
    public void A_held_card_counts_in_the_line_but_not_against_its_bounds()
    {
        var turns = new PromptTurns(inLine: 2, perAsker: 1);
        var expired = turns.Join("agent\0a")!;
        turns.Hold(expired);
        turns.Finish(expired);

        Assert.NotNull(turns.Join("agent\0a"));
        Assert.NotNull(turns.Join("agent\0b"));
        Assert.Null(turns.Join("agent\0c"));
        Assert.Equal(3, turns.PlaceOf(expired).Count);
    }

    /// <summary>A request is told how many cards are ahead of it as that changes, and 0 once its turn starts, so whoever waits on it can wait for them.</summary>
    [Fact]
    public void Each_request_is_told_its_place_as_it_changes()
    {
        var turns = new PromptTurns();
        List<int> told = [];

        turns.Join("agent\0claude-code");
        var second = turns.Join("agent\0cursor")!;
        LinePlaces.Told = told.Add;
        var third = turns.Join("agent\0codex")!;
        LinePlaces.Told = null;

        turns.Join(ApprovalGate.Browsers, front: true);
        turns.Finish(turns.Current!);
        turns.Finish(turns.Current!);
        turns.Finish(second);

        Assert.True(third.HasHadTurn);
        Assert.Equal([2, 3, 2, 1, 0], told);
    }

    [Fact]
    public void Stepping_stops_at_the_ends_and_starts_the_turn_of_the_card_it_reaches()
    {
        var turns = new PromptTurns();
        var first = turns.Join("agent\0a")!;
        var second = turns.Join("agent\0b")!;

        Assert.False(turns.Step(-1));
        Assert.True(turns.Step(1));
        Assert.True(second.HasHadTurn);
        Assert.False(turns.Step(1));
        Assert.True(turns.Step(-1));
        Assert.Same(first, turns.Current);
    }
}

/// <summary>How long a peer waits for a request in the line grows with the cards ahead of it, so one far back is not cut off.</summary>
[Trait("Level", "Unit")]
public sealed class LineWaitsTests
{
    [Fact]
    public void The_wait_is_each_window_ahead_and_its_own_and_the_margin()
    {
        var window = TimeSpan.FromSeconds(ApprovalLimits.MaximumWindowSeconds);

        Assert.Equal(window + LineWaits.Margin, LineWaits.For(0));
        Assert.Equal((window * WaitingRequests.MaximumInLine) + LineWaits.Margin, LineWaits.For(WaitingRequests.MaximumInLine - 1));
        Assert.True(Enumerable.Range(0, WaitingRequests.MaximumInLine).Select(LineWaits.For).SequenceEqual(Enumerable.Range(0, WaitingRequests.MaximumInLine).Select(LineWaits.For).Order()));
    }

    [Fact]
    public void A_waiting_frame_reads_back_as_the_place_it_said_and_no_reply_reads_as_one()
    {
        Assert.True(ApproverProtocol.TryDecodeWaiting(ApproverProtocol.EncodeWaiting(7), out var place));
        Assert.Equal(7, place);
        Assert.False(ApproverProtocol.TryDecodeWaiting(ApproverProtocol.EncodeWithdrawal(), out _));
        Assert.Equal(ApproverMessageKind.Waiting, ApproverProtocol.KindOf(ApproverProtocol.EncodeWaiting(0)));
    }

    /// <summary>Only a peer whose attachment says it reads places is told them, so an older bridge never meets a frame it cannot read.</summary>
    [Fact]
    public void A_peer_hears_places_only_when_its_attachment_says_it_reads_them()
    {
        Assert.True(ApproverProtocol.HearsPlaces(ApproverProtocol.Encode(new AttachRequest("vault.kdbx"))));
        Assert.False(ApproverProtocol.HearsPlaces("{\"v\":3,\"kind\":\"attach\",\"vault\":\"vault.kdbx\"}"u8));
    }
}
