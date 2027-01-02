using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>An agent's request that waits for the person, whether or not its card is up, kept so they can open it again and a repeat joins it.</summary>
/// <remarks>
/// It ends with the time it was given as it first arrived, when its window's last connection ends, when a changed setting decides it, and when the vault
/// locks or reloads, or keypaste quits. It never holds a value the agent would get: an approval only answers one identical
/// request of the agent's, which is decided, logged and released as any other. A value the person typed is held only until keypaste saves it.
/// </remarks>
public sealed class OpenQuestion
{
    private readonly CancellationTokenSource _ended;
    private readonly CancellationTokenRegistration _withdrawn;
    private readonly IReadOnlyList<CancellationToken> _owners = Withdrawals.Owners;
    private readonly ExecutionContext? _flow;
    private int _isShowing;
    private CancellationTokenSource? _card;
    private int _hasPlace = 1;

    internal OpenQuestion(ApprovalGate gate, AgentQuestion question, LateAsk late, string use, string same, Func<CancellationToken, ValueTask<CardAnswer>> ask, Deadline until)
    {
        Gate = gate;
        Question = question;
        Window = late.Window;
        Finishes = late.Finishes;
        Request = late.Request;
        Reason = late.Asked;
        Use = use;
        Same = same;
        Versions = question.Versions;
        Ask = ask;
        Until = until;
        LastAttempted = gate.Now;
        _ended = CancellationTokenSource.CreateLinkedTokenSource([.. _owners, CancellationToken.None]);

        // Run as the lock or reload cancels, so who counts what it ended has counted by the time the lock returns.
        _withdrawn = _ended.Token.Register(() =>
        {
            if (!Answered.Task.IsCompleted && _owners.Any(token => token.IsCancellationRequested))
            {
                gate.OnWithdrawn();
            }
        });

        // Opened again from the app's own flow, the card must still be withdrawn by the lock or reload that ends this request.
        _flow = ExecutionContext.Capture();
    }

    /// <summary>What the person was asked.</summary>
    public AgentQuestion Question { get; }

    /// <summary>When it first arrived.</summary>
    public DateTimeOffset Asked => Until.Wall;

    /// <summary>When it can no longer be opened.</summary>
    public DateTimeOffset Ends => Until.Wall + Until.Duration;

    /// <summary>How many times its agent has asked, the first included.</summary>
    public int Attempts { get; private set; } = 1;

    /// <summary>When its agent last asked.</summary>
    public DateTimeOffset LastAttempted { get; private set; }

    /// <summary>Who it counts for in its vault: one recognized tool across its windows, or every caller keypaste can't recognize together.</summary>
    public string Caller => AskHistory.CallerOf(Question);

    /// <summary>Whether keypaste put a card up for it. One that had none waits in the list alone, as after enough refusals.</summary>
    public bool HadCard { get; internal set; }

    internal ApprovalGate Gate { get; }

    /// <summary>When it ends, on both clocks, from when it first arrived.</summary>
    internal Deadline Until { get; }

    /// <summary>How long its card is shown, as set when it arrived.</summary>
    internal TimeSpan CardFor { get; init; }

    /// <summary>Whether its place was taken as a confirmed program's, which it is given back as, even where the person confirmed the program meanwhile.</summary>
    internal bool IsPlaceConfirmed { get; init; }

    /// <summary>The card up for it now, or null.</summary>
    internal CardOutlook? Card { get; set; }

    /// <summary>The agent window it came from, whose identical requests join it (<see cref="Agents.AskingAgent.Window"/>).</summary>
    internal string Window { get; }

    internal bool Finishes { get; }

    internal string Request { get; }

    /// <summary>The agent's reason as it sent it, which the card shows and the log records.</summary>
    internal string Reason { get; }

    /// <summary>What a refusal of it holds back.</summary>
    internal string Use { get; }

    internal string Same { get; }

    /// <summary>Its items as they were when its last card came up, which is what a yes is for.</summary>
    internal string Versions { get; set; }

    internal Func<CancellationToken, ValueTask<CardAnswer>> Ask { get; }

    internal CancellationToken Ended => _ended.Token;

    internal TaskCompletionSource<CardAnswer> Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether its card is up or in the line because its agent asked, so it isn't one that waits without a card.</summary>
    internal bool IsAskedForAgent { get; set; }

    /// <summary>The calls of its agent that its answer is for: those that wait, and those judged again meanwhile.</summary>
    internal List<LateAsk> Calls { get; } = [];

    /// <summary>Whether a call of its agent was told that it stays open, so it waits on without one.</summary>
    internal bool IsLeft { get; set; }

    /// <summary>Whether the person put its card back unanswered.</summary>
    internal bool IsPutBack { get; set; }

    /// <summary>Whether its agent took it back, asked anew in its place or is gone, and no lock or reload ended it first.</summary>
    internal bool IsWithdrawn { get; private set; }

    /// <summary>Whether a call of its agent waits for the answer now.</summary>
    internal bool HasCall => Calls.Exists(call => call.IsWaiting);

    /// <summary>Whether its allow is one call's, which hasn't come for it yet.</summary>
    internal bool IsTaken => Calls.Exists(call => call.IsAllowed);

    /// <summary>Has a call's answer come from this question and no other, and counts it where it waits for that.</summary>
    internal void Join(LateAsk call)
    {
        call.GoOnWith(this);

        if (call.AgentWaits)
        {
            call.Wait();
            Calls.Add(call);
        }
    }

    /// <summary>Has the calls of a question that is over, which are judged again, go on with this one.</summary>
    internal void TakeOver(OpenQuestion earlier)
    {
        foreach (var call in earlier.Calls.ToList())
        {
            call.GoOnWith(this);
            Calls.Add(call);
        }
    }

    /// <summary>
    /// Records its answer, and in the same step gives an allow to one call that waits and gave the reason the person read, and tells each other call
    /// how it stands. With none waiting the answer is kept for the next same request.
    /// </summary>
    /// <param name="answer">The answer.</param>
    /// <param name="isCurrent">Whether its items are still as the card found them. An allow for others is no call's.</param>
    internal void Answer(CardAnswer answer, bool isCurrent = true)
    {
        Answered.TrySetResult(answer);

        if (!HasCall)
        {
            return;
        }

        if (answer.Allows && isCurrent && Calls.Find(call => call.IsWaiting && call.Asked == Reason) is { } taker)
        {
            Calls.Remove(taker);
            TellAll(new(ApprovalAnswer.Repeated));
            Calls.Add(taker);
            taker.Tell(answer);
            return;
        }

        // An allow that none of them can use sends them on to their next card.
        TellAll(answer.Allows ? new(ApprovalAnswer.SettingsChanged) : answer);
    }

    /// <summary>Tells each of its calls the same. One judged again stays, since it goes on with what this question goes on as.</summary>
    internal void TellAll(CardAnswer answer)
    {
        Calls.ForEach(call => call.Tell(answer));

        if (answer.Answer != ApprovalAnswer.SettingsChanged)
        {
            Calls.Clear();
        }
    }

    internal void Attempted(DateTimeOffset at) => (Attempts, LastAttempted) = (Attempts + 1, at);

    /// <summary>Goes on for an earlier question of the same request whose items changed, as its next attempt.</summary>
    internal void GoOnFor(OpenQuestion earlier) => (Attempts, HadCard) = (earlier.Attempts + 1, earlier.HadCard);

    internal bool HasExpired(TimeProvider clock) => Until.HasExpired(clock);

    /// <summary>Completes when its time has run out or it has ended.</summary>
    internal async Task OverAsync(TimeProvider clock)
    {
        try
        {
            while (!HasExpired(clock))
            {
                await Task.Delay(Until.Remaining(clock), clock, Ended).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Ended early, which is handled the same way.
        }
    }

    /// <summary>Gives up its place among the requests that wait, once.</summary>
    /// <returns>Whether it still had one.</returns>
    internal bool TryLeavePlace() => Interlocked.Exchange(ref _hasPlace, 0) == 1;

    /// <summary>Has one card at a time up or in the line for it, until <see cref="Closed"/>.</summary>
    internal bool TryShow() => Interlocked.Exchange(ref _isShowing, 1) == 0;

    /// <summary>What takes down the card about to be put up for it, and nothing else of it.</summary>
    internal CancellationToken CardToken()
    {
        // Never disposed: taking a card down may race its end, and it holds no timer.
        var card = CancellationTokenSource.CreateLinkedTokenSource(_ended.Token);
        Volatile.Write(ref _card, card);
        return card.Token;
    }

    internal void TakeCardDown() => Volatile.Read(ref _card)?.Cancel();

    internal void Closed() => Volatile.Write(ref _isShowing, 0);

    /// <summary>Ends it for its agent.</summary>
    internal void Withdraw()
    {
        // A lock or a reload ends an agent's calls too, which is nobody's choice.
        IsWithdrawn = !_owners.Any(token => token.IsCancellationRequested);
        End();
    }

    internal void End()
    {
        // The lock or reload that withdraws it is ending it, and counts it as it does.
        if (_owners.Any(token => token.IsCancellationRequested))
        {
            return;
        }

        // Ended by its gate, which no owner's withdrawal after this counts again.
        _withdrawn.Unregister();
        _ended.Cancel();
    }

    /// <summary>Runs <paramref name="act"/> in the flow the question was first asked in, telling its place to the call that waits now, if any.</summary>
    internal T InItsFlow<T>(Func<T> act, Action<int>? told)
    {
        if (_flow is null)
        {
            return act();
        }

        T result = default!;

        ExecutionContext.Run(
            _flow.CreateCopy(),
            _ =>
            {
                LinePlaces.Told = told;
                LateAsk.Current = null;
                result = act();
            },
            null);

        return result;
    }
}
