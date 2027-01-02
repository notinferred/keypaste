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
        var shown = turns.Join()!;
        var agent = turns.Join()!;
        var browser = turns.Join(front: true)!;
        var later = turns.Join(front: true)!;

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
        var shown = turns.Join()!;
        turns.Join();
        turns.Join();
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
        var shown = turns.Join()!;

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
        var hook = turns.Join(waits: false);

        Assert.NotNull(hook);
        Assert.Null(turns.Join(waits: false));

        turns.Finish(hook!);
        var agent = turns.Join()!;

        Assert.Null(turns.Join(waits: false));
        turns.Hold(agent);
        turns.Finish(agent);
        Assert.Null(turns.Join(waits: false));

        turns.Dismiss(agent);
        Assert.NotNull(turns.Join(waits: false));
    }

    /// <summary>Twelve wait in all. Callers keypaste can't recognize share nine of those places, so none of them, however many names they take, keeps a recognized tool or a browser out.</summary>
    [Theory]
    [InlineData(12, 9)]
    [InlineData(6, 4)]
    [InlineData(3, 2)]
    public void Callers_it_cannot_recognize_leave_places_for_the_ones_it_can(int most, int unrecognized)
    {
        var turns = new PromptTurns { Limits = ApprovalLimits.Default with { MostWaiting = most } };

        Assert.All(Enumerable.Range(0, unrecognized), _ => Assert.NotNull(turns.Join()));
        Assert.Null(turns.Join());
        Assert.False(turns.TryTakePlace(isRecognized: false));

        for (var i = unrecognized; i < most - 1; i++)
        {
            Assert.True(turns.TryTakePlace(isRecognized: true));
        }

        Assert.NotNull(turns.Join(front: true, isRecognized: true));
        Assert.Null(turns.Join(isRecognized: true));
        Assert.Null(turns.Join(front: true, isRecognized: true));
        Assert.False(turns.TryTakePlace(isRecognized: true));
    }

    /// <summary>A place is given back as it was taken, and a card for a request that already has one takes no second.</summary>
    [Fact]
    public void A_request_has_one_place_with_its_card_or_without()
    {
        var turns = new PromptTurns { Limits = ApprovalLimits.Default with { MostWaiting = 3 } };
        Assert.True(turns.TryTakePlace(isRecognized: false));
        Assert.True(turns.TryTakePlace(isRecognized: true));
        Assert.NotNull(turns.Join(hasPlace: true));
        Assert.True(turns.TryTakePlace(isRecognized: true));
        Assert.NotNull(turns.Join(hasPlace: true));
        Assert.False(turns.TryTakePlace(isRecognized: true));

        turns.LeavePlace(isRecognized: false);
        Assert.True(turns.TryTakePlace(isRecognized: false));
    }

    [Fact]
    public void A_held_card_counts_in_the_line_but_not_against_its_bounds()
    {
        var turns = new PromptTurns { Limits = ApprovalLimits.Default with { MostWaiting = 3 } };
        var expired = turns.Join()!;
        turns.Hold(expired);
        turns.Finish(expired);

        Assert.All(Enumerable.Range(0, 3), _ => Assert.NotNull(turns.Join(isRecognized: true)));
        Assert.Null(turns.Join(isRecognized: true));
        Assert.Equal(4, turns.PlaceOf(expired).Count);
    }

    /// <summary>A request is told how many cards are ahead of it as that changes, and 0 once its turn starts, so whoever waits on it can wait for them.</summary>
    [Fact]
    public void Each_request_is_told_its_place_as_it_changes()
    {
        var turns = new PromptTurns();
        List<int> told = [];

        turns.Join();
        var second = turns.Join()!;
        LinePlaces.Told = told.Add;
        var third = turns.Join()!;
        LinePlaces.Told = null;

        turns.Join(front: true);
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
        var first = turns.Join()!;
        var second = turns.Join()!;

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
