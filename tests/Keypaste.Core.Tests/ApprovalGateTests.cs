using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A request that needs approval must fail without a valid answer (docs/security-model.md laws 2 and 7).
/// </summary>
/// <remarks>
/// No processes, no terminals, no vault: a fake channel and a clock the test moves by hand. That is
/// the whole reason the rules live in the core rather than inside a dialog implementation — a
/// forty-five second window is tested in microseconds, and every hostile ordering is reachable.
/// </remarks>
[Trait("Level", "Unit")]
public sealed class ApprovalGateTests
{
    private static AgentQuestion Asked(string title = "STRIPE_KEY") => CardAnswers.Question(new EntryName("env/dev", title));

    private static async Task<ApprovalAnswer> AskAsync(ApprovalGate gate, string cooldownKey, CancellationToken token, AgentQuestion? question = null) =>
        (await gate.AskAsync([cooldownKey], question ?? Asked(), token)).Answer;

    /// <summary>Tools give a call 60 seconds unless told otherwise, so one is always answered before that.</summary>
    [Fact]
    public void TheWindow_EndsBeforeAToolGivesUpByItself()
    {
        Assert.True(ApprovalLimits.DefaultWindowSeconds < 60);
        Assert.True(ApprovalLimits.MaximumWindowSeconds < 60);
        Assert.True(ApprovalLimits.MinimumWindowSeconds <= ApprovalLimits.DefaultWindowSeconds);
    }

    private static (ApprovalGate Gate, ManualClock Clock) Build(IApprovalChannel channel, ApprovalLimits? limits = null)
    {
        var clock = new ManualClock();
        return (new ApprovalGate(channel, clock, limits ?? ApprovalLimits.Default), clock);
    }

    [Fact]
    public async Task AYesInsideTheWindow_IsTheOnlyThingThatApproves()
    {
        var (gate, _) = Build(new ScriptedChannel(ApprovalAnswer.ApprovedOnce));
        using var owned = gate;

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync(owned, "k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ANo_IsADenial()
    {
        var (gate, _) = Build(new ScriptedChannel(ApprovalAnswer.Denied));
        using var owned = gate;

        Assert.Equal(ApprovalAnswer.Denied, await AskAsync(owned, "k", TestContext.Current.CancellationToken));
    }

    /// <summary>A question about switches that are off can only be answered with keeping them off: nothing a card says to it allows anything, and no other question takes that answer.</summary>
    [Theory]
    [InlineData(true, ApprovalAnswer.KeptOff, ApprovalAnswer.KeptOff)]
    [InlineData(true, ApprovalAnswer.ApprovedOnce, ApprovalAnswer.Denied)]
    [InlineData(false, ApprovalAnswer.KeptOff, ApprovalAnswer.Denied)]
    public async Task ASwitchKeptOff_AllowsNothing_AndAnswersOnlyItsOwnQuestion(bool isAboutSwitches, ApprovalAnswer said, ApprovalAnswer expected)
    {
        var (gate, _) = Build(new ScriptedChannel(said));
        using var owned = gate;
        AgentQuestion switches = new(new AgentAsk(Who.Agent("claude-code"), "claude-code", AskedFor.SwitchOn, []) { SwitchesOff = [ScopeKind.Logins, ScopeKind.Notes] });

        Assert.Equal(expected, await AskAsync(owned, "k", TestContext.Current.CancellationToken, isAboutSwitches ? switches : Asked()));
    }

    /// <summary>
    /// Silence is a denial. The channel here never answers at all, which is exactly what a human
    /// who has walked away from the keyboard looks like.
    /// </summary>
    [Fact]
    public async Task NoAnswerBeforeTheWindowCloses_IsADenial()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true };
        var (gate, clock) = Build(channel);
        using var owned = gate;

        var asking = AskAsync(owned, "k", TestContext.Current.CancellationToken);

        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));

        Assert.Equal(ApprovalAnswer.TimedOut, await asking);

        // The prompt has to have been withdrawn, not merely abandoned. A dialog left on screen for
        // a request nobody is waiting for is how somebody approves something into the void.
        Assert.True(channel.WasWithdrawn);
    }

    /// <summary>
    /// The window is open before the person is asked, so a whole window spent putting the prompt up
    /// closes it. Opened afterwards, it would begin again once the prompt was showing, and a test
    /// that moved its clock as soon as the person was asked could never see it close.
    /// </summary>
    [Fact]
    public async Task TheWindowIsOpenBeforeThePersonIsAsked()
    {
        var clock = new ManualClock();
        var channel = new SlowToShowChannel(clock, TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
        using var gate = new ApprovalGate(channel, clock, ApprovalLimits.Default);

        var answer = await AskAsync(gate, "k", TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(ApprovalAnswer.TimedOut, answer);
    }

    /// <summary>
    /// The single most important test in this file, and the one a "simplification" would break: a
    /// channel that answers yes after the deadline must not release anything. The human's window is
    /// the human's window, whatever the channel decided to do about the token it was handed.
    /// </summary>
    [Fact]
    public async Task ADeadlinePassed_IsADenialEvenIfTheChannelSaysYes()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true, IgnoreWithdrawal = true };
        var (gate, clock) = Build(channel);
        using var owned = gate;

        var asking = AskAsync(owned, "k", TestContext.Current.CancellationToken);

        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));

        // Only now does the channel get around to saying yes.
        channel.Release();

        var answer = await asking;

        Assert.Equal(ApprovalAnswer.TimedOut, answer);
        Assert.NotEqual(ApprovalAnswer.ApprovedOnce, answer);
    }

    /// <summary>
    /// A channel spawns processes and reads terminals, so it can throw for reasons that have
    /// nothing to do with what the human wanted. docs/security-model.md law 7 makes every one of them a denial,
    /// and none of them an exception out of a tool call.
    /// </summary>
    [Fact]
    public async Task AChannelThatThrows_IsADenialRatherThanAnException()
    {
        var (gate, _) = Build(new ThrowingChannel());
        using var owned = gate;

        Assert.Equal(ApprovalAnswer.Failed, await AskAsync(owned, "k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ACallerThatGivesUp_IsCancelledRatherThanDenied()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true };
        var (gate, _) = Build(channel);
        using var owned = gate;

        using var caller = new CancellationTokenSource();

        var asking = AskAsync(owned, "k", caller.Token);

        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        await caller.CancelAsync();

        Assert.Equal(ApprovalAnswer.Cancelled, await asking);
        Assert.True(channel.WasWithdrawn);
    }

    [Fact]
    public async Task ARequestArrivingCancelled_IsNeverShownToAnybody()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce);
        var (gate, _) = Build(channel);
        using var owned = gate;

        using var caller = new CancellationTokenSource();
        await caller.CancelAsync();

        Assert.Equal(ApprovalAnswer.Cancelled, await AskAsync(owned, "k", caller.Token));
        Assert.Equal(0, channel.Asked);
    }

    /// <summary>
    /// The SDK dispatches tool calls concurrently, so two requests really can arrive while a human
    /// is looking at a third. Refused rather than queued: a queue is a pipeline that eventually
    /// shows every prompt, which is the storm it was meant to prevent (THREATS.md T-11).
    /// </summary>
    [Fact]
    public async Task TwoGatesSharingTurns_PutOnePromptInFrontOfThePersonAtATime()
    {
        var turns = new PromptTurns();
        var personal = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true };
        var acme = new ScriptedChannel(ApprovalAnswer.ApprovedOnce);
        var clock = new ManualClock();
        using var personalGate = new ApprovalGate(personal, clock, ApprovalLimits.Default, turns);
        using var acmeGate = new ApprovalGate(acme, clock, ApprovalLimits.Default, turns);

        var first = AskAsync(personalGate, "a", TestContext.Current.CancellationToken);
        await personal.Entered.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApprovalAnswer.Busy, await AskAsync(acmeGate, "b", TestContext.Current.CancellationToken));
        Assert.Equal(0, acme.Asked);

        personal.Release();
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await first);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync(acmeGate, "b", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ASecondRequestWhileSomebodyIsDeciding_IsRefusedNotQueued()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true };
        var (gate, _) = Build(channel);
        using var owned = gate;

        var first = AskAsync(owned, "a", TestContext.Current.CancellationToken);

        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApprovalAnswer.Busy, await AskAsync(owned, "b", TestContext.Current.CancellationToken));

        // Exactly one prompt reached a human, which is the claim. Asserting the second answer alone
        // would pass for a gate that showed both and discarded one.
        Assert.Equal(1, channel.Asked);

        channel.Release();
        await first;
    }

    [Fact]
    public async Task OnceTheFirstIsAnswered_TheNextRequestIsAskedNormally()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce);
        var (gate, _) = Build(channel);
        using var owned = gate;

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync(owned, "a", TestContext.Current.CancellationToken));
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync(owned, "b", TestContext.Current.CancellationToken));
        Assert.Equal(2, channel.Asked);
    }

    /// <summary>
    /// "The human said no, ask again immediately" is the other half of the storm, and the half a
    /// busy check does not catch because the first prompt is long gone by then.
    /// </summary>
    [Fact]
    public async Task TheSameRequestRightAfterARefusal_IsDeniedWithoutAskingAgain()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.Denied);
        var (gate, _) = Build(channel);
        using var owned = gate;

        Assert.Equal(ApprovalAnswer.Denied, await AskAsync(owned, "same", TestContext.Current.CancellationToken));
        Assert.Equal(ApprovalAnswer.Cooldown, await AskAsync(owned, "same", TestContext.Current.CancellationToken));
        Assert.Equal(1, channel.Asked);
    }

    [Fact]
    public async Task ADifferentRequest_IsNotHeldBackBySomebodyElsesCooldown()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.Denied);
        var (gate, _) = Build(channel);
        using var owned = gate;

        await AskAsync(owned, "one", TestContext.Current.CancellationToken);

        Assert.Equal(ApprovalAnswer.Denied, await AskAsync(owned, "two", TestContext.Current.CancellationToken));
        Assert.Equal(2, channel.Asked);
    }

    [Fact]
    public async Task ACooldownExpires()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.Denied);
        var (gate, clock) = Build(channel);
        using var owned = gate;

        await AskAsync(owned, "same", TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));

        Assert.Equal(ApprovalAnswer.Denied, await AskAsync(owned, "same", TestContext.Current.CancellationToken));
        Assert.Equal(2, channel.Asked);
    }

    /// <summary>
    /// A refusal is bounded by the clock too, and its safe direction is the opposite one. For a
    /// grant, either clock saying more time has passed must expire it; for a cooldown that same
    /// rule would let a wall clock moved forward end a person's "no" early, so the shorter elapsed
    /// decides and a refusal survives both a clock correction and a suspend.
    /// </summary>
    [Fact]
    public async Task ACooldown_IsNotEndedByTheWallClockMovingForward()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.Denied);
        var (gate, clock) = Build(channel);
        using var owned = gate;

        await AskAsync(owned, "same", TestContext.Current.CancellationToken);

        clock.AdvanceWallOnly(TimeSpan.FromHours(1));

        Assert.Equal(ApprovalAnswer.Cooldown, await AskAsync(owned, "same", TestContext.Current.CancellationToken));
        Assert.Equal(1, channel.Asked);
    }

    /// <summary>
    /// An approval does not start a cooldown: a human who says yes should be able to say yes again
    /// to the next request rather than having their own answer held against them.
    /// </summary>
    [Fact]
    public async Task AnApprovalStartsNoCooldown()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce);
        var (gate, _) = Build(channel);
        using var owned = gate;

        await AskAsync(owned, "same", TestContext.Current.CancellationToken);

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync(owned, "same", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AChannelWithNowhereToAsk_Denies()
    {
        var (gate, _) = Build(new ScriptedChannel(ApprovalAnswer.NoChannel));
        using var owned = gate;

        Assert.Equal(ApprovalAnswer.NoChannel, await AskAsync(owned, "k", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheRequestBeingAsked_IsWaiting_WithItsWindowCountingDown_UntilItIsAnswered()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true };
        var (gate, clock) = Build(channel);
        using var owned = gate;

        Assert.Null(owned.Waiting);

        var asking = AskAsync(owned, "k", TestContext.Current.CancellationToken);
        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        var waiting = Assert.IsType<WaitingRequest>(owned.Waiting);
        Assert.Equal("STRIPE_KEY", Assert.Single(waiting.Ask.Keys).Title);
        Assert.Equal(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds), waiting.Remaining);

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds - 10), owned.Waiting!.Remaining);

        channel.Release();

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await asking);
        Assert.Null(owned.Waiting);
    }

    [Fact]
    public async Task ARequestTheWindowClosedOn_IsNoLongerWaiting()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true };
        var (gate, clock) = Build(channel);
        using var owned = gate;

        var asking = AskAsync(owned, "k", TestContext.Current.CancellationToken);
        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));

        Assert.Equal(ApprovalAnswer.TimedOut, await asking);
        Assert.Null(owned.Waiting);
    }

    [Fact]
    public async Task AWithdrawnRequest_IsNoLongerWaiting_AndOneRefusedAsBusyWasNeverListed()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true };
        var (gate, _) = Build(channel);
        using var owned = gate;
        using var withdraw = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var asking = AskAsync(owned, "k", withdraw.Token);
        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApprovalAnswer.Busy, await AskAsync(owned, "k2", TestContext.Current.CancellationToken, Asked("OTHER")));
        Assert.Equal("STRIPE_KEY", Assert.Single(owned.Waiting!.Ask.Keys).Title);

        await withdraw.CancelAsync();

        Assert.Equal(ApprovalAnswer.Cancelled, await asking);
        Assert.Null(owned.Waiting);
    }

    [Fact]
    public async Task ApprovedOnce_IsReturnedAsGiven()
    {
        var (gate, _) = Build(new ScriptedChannel(ApprovalAnswer.ApprovedOnce));
        using var owned = gate;

        var answer = await AskAsync(owned, "k", TestContext.Current.CancellationToken);

        Assert.Equal(ApprovalAnswer.ApprovedOnce, answer);
        Assert.True(answer.Releases());
    }

    /// <summary>"Allow once" after the window closed is as late as any other yes.</summary>
    [Fact]
    public async Task ApprovedOnce_AfterTheWindow_IsTimedOut()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true, IgnoreWithdrawal = true };
        var (gate, clock) = Build(channel);
        using var owned = gate;

        var asking = AskAsync(owned, "k", TestContext.Current.CancellationToken);
        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultWindowSeconds));
        channel.Release();

        Assert.Equal(ApprovalAnswer.TimedOut, await asking);
    }

    /// <summary>
    /// A machine that sleeps stops the window's timer on a platform whose monotonic clock stops too, so the prompt is still
    /// up on waking; a yes then is as late as one after the timer fired.
    /// </summary>
    [Fact]
    public async Task ApprovedOnce_AfterASleepLongerThanTheWindow_IsTimedOut()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true };
        var (gate, clock) = Build(channel);
        using var owned = gate;

        var asking = AskAsync(owned, "k", TestContext.Current.CancellationToken);
        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        clock.AdvanceWallOnly(TimeSpan.FromMinutes(20));
        channel.Release();

        Assert.Equal(ApprovalAnswer.TimedOut, await asking);
    }

    /// <summary>A no given on waking is still the person's no, so it keeps its cooldown rather than becoming a timeout.</summary>
    [Fact]
    public async Task ADenial_AfterASleepLongerThanTheWindow_StaysADenialAndHoldsTheSameRequestBack()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.Denied) { Park = true };
        var (gate, clock) = Build(channel);
        using var owned = gate;

        var asking = AskAsync(owned, "same", TestContext.Current.CancellationToken);
        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);

        clock.AdvanceWallOnly(TimeSpan.FromMinutes(20));
        channel.Release();

        Assert.Equal(ApprovalAnswer.Denied, await asking);
        Assert.Equal(ApprovalAnswer.Cooldown, await AskAsync(owned, "same", TestContext.Current.CancellationToken));
        Assert.Equal(1, channel.Asked);
    }

    [Fact]
    public async Task ApprovedOnce_ForAWithdrawnRequest_IsCancelled()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true };
        var (gate, _) = Build(channel);
        using var owned = gate;
        using var caller = new CancellationTokenSource();

        var asking = AskAsync(owned, "k", caller.Token);
        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);
        await caller.CancelAsync();

        Assert.Equal(ApprovalAnswer.Cancelled, await asking);
        Assert.True(channel.WasWithdrawn);
    }

    [Fact]
    public async Task ApprovedOnce_StartsNoCooldown()
    {
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce);
        var (gate, _) = Build(channel);
        using var owned = gate;

        await AskAsync(owned, "same", TestContext.Current.CancellationToken);

        Assert.False(owned.IsInCooldown("same"));
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync(owned, "same", TestContext.Current.CancellationToken));
        Assert.Equal(2, channel.Asked);
    }

    [Theory]
    [InlineData(ApprovalAnswer.NoChannel)]
    [InlineData(ApprovalAnswer.Denied)]
    [InlineData(ApprovalAnswer.TimedOut)]
    [InlineData(ApprovalAnswer.Cancelled)]
    [InlineData(ApprovalAnswer.Busy)]
    [InlineData(ApprovalAnswer.Cooldown)]
    [InlineData(ApprovalAnswer.Failed)]
    public void OnlyAllowOnce_Releases(ApprovalAnswer answer)
    {
        Assert.False(answer.Releases());
        Assert.True(ApprovalAnswer.ApprovedOnce.Releases());
    }

    /// <summary>
    /// A terminal's edit whose asker withdrew it holds the next request for more back, as one nobody
    /// answered does; one the owner withdrew, by a lock or a reload, holds nothing back (T-11).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWithdrawnEdit_HoldsTheNextBack_OnlyWhenItsAskerWithdrewIt(bool byOwner)
    {
        using var withdrawing = new CancellationTokenSource();
        var channel = new FakeChannel { EditAnswer = ApprovalAnswer.ApprovedOnce, WhileEditing = withdrawing.Cancel };
        var (gate, _) = Build(channel);
        using var owned = gate;
        var edit = new TerminalEditPrompt { Command = "keypaste set", Item = "work/github", Changes = ["The password changes."] };

        if (byOwner)
        {
            Withdrawals.AddOwner(withdrawing.Token);
        }

        Assert.Equal(ApprovalAnswer.Cancelled, await owned.AskAsync([ApprovalGate.AskedForMore], () => edit, withdrawing.Token));
        Assert.Equal(!byOwner, owned.IsInCooldown(ApprovalGate.AskedForMore));
    }

    /// <summary>A request its owner withdrew, as a lock does, waits for nobody, however long its card takes to come down.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARequestALockWithdrew_IsNotCounted_BeforeItsCardIsDown(bool byOwner)
    {
        var turns = new PromptTurns();
        var channel = new ScriptedChannel(ApprovalAnswer.ApprovedOnce) { Park = true, IgnoreWithdrawal = true };
        using var gate = new ApprovalGate(channel, new ManualClock(), ApprovalLimits.Default, turns);
        using var withdrawing = new CancellationTokenSource();

        if (byOwner)
        {
            Withdrawals.AddOwner(withdrawing.Token);
        }

        var asking = AskAsync(gate, "k", withdrawing.Token);
        await channel.Entered.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, turns.Requests);

        await withdrawing.CancelAsync();
        Assert.True(channel.WasWithdrawn);
        Assert.False(asking.IsCompleted);
        Assert.Equal(byOwner ? 0 : 1, turns.Requests);

        channel.Release();
        Assert.Equal(ApprovalAnswer.Cancelled, await asking);
        Assert.Equal(0, turns.Requests);
    }

    /// <summary>A channel that answers what it was told to, when it is told to.</summary>
    /// <remarks>
    /// Both completion sources are built with
    /// <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>, and that is not decoration:
    /// <see cref="ManualClock.Advance"/> runs timer callbacks on the calling thread, so an inline
    /// continuation would drag the rest of the gate onto the test thread mid-assertion.
    /// </remarks>
    private sealed class ScriptedChannel(ApprovalAnswer answer) : IApprovalChannel
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal int Asked { get; private set; }

        internal bool WasWithdrawn { get; private set; }

        /// <summary>Whether to wait for <see cref="Release"/> before answering.</summary>
        internal bool Park { get; init; }

        /// <summary>Whether to keep the human waiting even after being told to withdraw.</summary>
        internal bool IgnoreWithdrawal { get; init; }

        /// <summary>Completes once a request has genuinely reached the channel.</summary>
        internal Task Entered => _entered.Task;

        internal void Release() => _released.TrySetResult();

        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            Asked++;
            _entered.TrySetResult();

            if (!Park)
            {
                return new CardAnswer(answer);
            }

            using var registration = cancellationToken.Register(() =>
            {
                WasWithdrawn = true;

                if (!IgnoreWithdrawal)
                {
                    _released.TrySetResult();
                }
            });

            await _released.Task.ConfigureAwait(false);

            return new CardAnswer(answer);
        }
    }

    /// <summary>A channel whose prompt takes <paramref name="showing"/> to appear and is then never answered.</summary>
    private sealed class SlowToShowChannel(ManualClock clock, TimeSpan showing) : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken)
        {
            clock.Advance(showing);

            var answer = new TaskCompletionSource<CardAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => answer.TrySetResult(new CardAnswer(ApprovalAnswer.Denied)));
            return new ValueTask<CardAnswer>(answer.Task);
        }
    }

    private sealed class ThrowingChannel : IApprovalChannel
    {
        public ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the dialog tool is not installed");
    }
}
