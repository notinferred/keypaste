using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>A question nobody answered while its card was up, kept so the person can open it again.</summary>
/// <remarks>
/// It ends when the agent collects the answer, an hour after it was first asked unless the person is answering it, when the agent's connection ends, when a changed setting decides it, and when the vault
/// locks or reloads, or keypaste quits. It never holds a value the agent would get: an approval only answers the agent's next identical
/// request, which is decided, logged and released as any other. A value the person typed is held only until keypaste saves it.
/// </remarks>
public sealed class OpenQuestion
{
    /// <summary>How long a question stays open from when it was first asked.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromHours(1);

    private readonly CancellationTokenSource _ended;
    private readonly ExecutionContext? _flow;
    private TaskCompletionSource? _showing;
    private object _window;
    private CancellationTokenSource? _card;

    internal OpenQuestion(ApprovalGate gate, AgentQuestion question, LateAsk late, string asker, string? same, IReadOnlyList<string> cooldownKeys, Func<CancellationToken, ValueTask<CardAnswer>> ask, FirstAsked? first, TimeProvider clock)
    {
        Gate = gate;
        Question = question;
        ConnectionId = late.ConnectionId;
        Finishes = late.Finishes;
        Request = late.Request;
        Reason = late.Reason;
        Asker = asker;
        Same = same;
        CooldownKeys = cooldownKeys;
        Ask = ask;
        Asked = first?.Asked ?? clock.GetUtcNow();
        _window = first?.Window ?? Deadline.Starting(clock, KeptFor);
        _ended = CancellationTokenSource.CreateLinkedTokenSource([.. Withdrawals.Owners, CancellationToken.None]);

        // Opened again from the app's own flow, the card must still be withdrawn by the lock or reload that ends this request.
        _flow = ExecutionContext.Capture();
    }

    /// <summary>What the person was asked.</summary>
    public AgentQuestion Question { get; }

    /// <summary>When it was first asked.</summary>
    public DateTimeOffset Asked { get; }

    /// <summary>When it can no longer be opened.</summary>
    public DateTimeOffset Ends => Asked + KeptFor;

    internal ApprovalGate Gate { get; }

    internal Deadline Window => (Deadline)Volatile.Read(ref _window);

    /// <summary>What a question asked again in its place keeps of its time.</summary>
    internal FirstAsked First => new(Asked, Window);

    /// <summary>The card up for it now, or null.</summary>
    internal CardOutlook? Card { get; set; }

    /// <summary>Whether its time has run out, which it doesn't while the person is answering its card.</summary>
    internal bool HasExpired(TimeProvider clock) => Window.HasExpired(clock) && !(Card?.IsBegun == true && Showing is not null);

    /// <summary>Keeps an answer given once the hour was over for as long as the agent has to collect any other.</summary>
    internal void KeepAnswer(TimeProvider clock)
    {
        if (Window.HasExpired(clock))
        {
            Volatile.Write(ref _window, Deadline.Starting(clock, KeptFor));
        }
    }

    /// <summary>Completes when its time has run out or it has ended.</summary>
    internal async Task OverAsync(TimeProvider clock)
    {
        try
        {
            while (!HasExpired(clock))
            {
                await (Window.HasExpired(clock) && Showing is { } showing ? showing.WaitAsync(Ended) : Task.Delay(Window.Remaining(clock), clock, Ended)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Ended early, which is handled the same way.
        }
    }

    internal string ConnectionId { get; }

    internal bool Finishes { get; }

    internal string Request { get; }

    /// <summary>The agent's reason as it sent it, which the card shows and the log records.</summary>
    internal string Reason { get; }

    internal string Asker { get; }

    internal string? Same { get; }

    internal IReadOnlyList<string> CooldownKeys { get; }

    internal Func<CancellationToken, ValueTask<CardAnswer>> Ask { get; }

    internal CancellationToken Ended => _ended.Token;

    internal TaskCompletionSource<CardAnswer> Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether a card its agent asked for is up or in the line, so it isn't one nobody answered.</summary>
    internal bool IsAskedForAgent { get; set; }

    /// <summary>Whether the agent's own call still waits for the answer, so an allow is used at once.</summary>
    internal bool IsCallWaiting { get; set; }

    /// <summary>How many later calls of the agent wait on the card that is up for it.</summary>
    internal int CallsJoined { get; set; }

    /// <summary>Whether a changed setting ended it, so a call that waited on it is decided again.</summary>
    internal bool IsSettled { get; set; }

    /// <summary>Completes when the card that is up or in the line for it now has gone; null when there is none.</summary>
    internal Task? Showing => Volatile.Read(ref _showing)?.Task;

    internal bool TryShow() =>
        Interlocked.CompareExchange(ref _showing, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), null) is null;

    /// <summary>What takes down the card about to be put up for it, and nothing else of it.</summary>
    internal CancellationToken CardToken()
    {
        // Never disposed: taking a card down may race its end, and it holds no timer.
        var card = CancellationTokenSource.CreateLinkedTokenSource(_ended.Token);
        Volatile.Write(ref _card, card);
        return card.Token;
    }

    internal void TakeCardDown() => Volatile.Read(ref _card)?.Cancel();

    internal void Closed() => Interlocked.Exchange(ref _showing, null)?.TrySetResult();

    internal void End() => _ended.Cancel();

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
