using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>A question nobody answered while its card was up, kept so the person can open it again.</summary>
/// <remarks>
/// It ends when the agent collects the answer, an hour after it was first asked, when the agent's connection ends, and when the vault
/// locks or reloads, or keypaste quits. It never holds a value the agent would get: an approval only answers the agent's next identical
/// request, which is decided, logged and released as any other. A value the agent sent to be saved is held until the person answers or
/// the question ends, and no longer.
/// </remarks>
public sealed class OpenQuestion
{
    /// <summary>How long a question stays open from when it was first asked.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromHours(1);

    private readonly CancellationTokenSource _ended;
    private readonly ExecutionContext? _flow;
    private TaskCompletionSource? _showing;
    private object _shown;
    private Func<CancellationToken, ValueTask<ApprovalAnswer>> _ask;

    internal OpenQuestion(ApprovalGate gate, object prompt, LateAsk late, string asker, string? same, IReadOnlyList<string> cooldownKeys, Func<CancellationToken, ValueTask<ApprovalAnswer>> ask, bool always, OpenQuestion? earlier, TimeProvider clock)
    {
        Gate = gate;
        _shown = prompt;
        ConnectionId = late.ConnectionId;
        Finishes = late.Finishes;
        Request = late.Request;
        Asker = asker;
        Same = same;
        CooldownKeys = cooldownKeys;
        _ask = ask;
        Always = always;
        Asked = earlier?.Asked ?? clock.GetUtcNow();
        Window = earlier?.Window ?? Deadline.Starting(clock, KeptFor);
        _ended = CancellationTokenSource.CreateLinkedTokenSource([.. Withdrawals.Owners, CancellationToken.None]);

        // Opened again from the app's own flow, the card must still be withdrawn by the lock or reload that ends this request.
        _flow = ExecutionContext.Capture();
    }

    /// <summary>What the person was shown, such as a <see cref="RunPrompt"/>.</summary>
    public object Prompt => Volatile.Read(ref _shown);

    /// <summary>When it was first asked.</summary>
    public DateTimeOffset Asked { get; }

    /// <summary>When it can no longer be opened.</summary>
    public DateTimeOffset Ends => Asked + KeptFor;

    internal ApprovalGate Gate { get; }

    internal Deadline Window { get; }

    internal string ConnectionId { get; }

    internal bool Finishes { get; }

    internal string Request { get; }

    internal string Asker { get; }

    internal string? Same { get; }

    internal IReadOnlyList<string> CooldownKeys { get; }

    internal Func<CancellationToken, ValueTask<ApprovalAnswer>> Ask => Volatile.Read(ref _ask);

    internal bool Always { get; }

    internal CancellationToken Ended => _ended.Token;

    internal TaskCompletionSource<ApprovalAnswer> Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether its first card is still up or in the line, asked for an agent that didn't wait, so it isn't one nobody answered.</summary>
    internal bool IsFirstAsked { get; set; }

    /// <summary>Completes when the card that is up or in the line for it now has gone; null when there is none.</summary>
    internal Task? Showing => Volatile.Read(ref _showing)?.Task;

    internal bool TryShow() =>
        Interlocked.CompareExchange(ref _showing, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), null) is null;

    internal void Closed() => Interlocked.Exchange(ref _showing, null)?.TrySetResult();

    internal void End() => _ended.Cancel();

    /// <summary>Lets go of a value the agent sent to be saved, since a question can outlast its answer until the agent is told.</summary>
    internal void Forget()
    {
        Volatile.Write(ref _ask, static _ => ValueTask.FromResult(ApprovalAnswer.Cancelled));

        if (Prompt is SuppliedValuePrompt supplied)
        {
            Volatile.Write(ref _shown, supplied with { Value = new RevealableValue(string.Empty) });
        }
    }

    /// <summary>Runs <paramref name="act"/> in the flow the question was first asked in, telling nobody its place, since the call that listened is over.</summary>
    internal T InItsFlow<T>(Func<T> act)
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
                LinePlaces.Told = null;
                LateAsk.Current = null;
                result = act();
            },
            null);

        return result;
    }
}
