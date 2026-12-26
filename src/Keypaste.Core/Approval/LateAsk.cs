namespace Keypaste.Core.Approval;

/// <summary>
/// An agent's request whose question may stay open for the person after the agent's own call has ended, passed along the flow that answers it.
/// </summary>
/// <param name="connectionId">The connection the request came on, or its bridge; its question ends with it.</param>
/// <param name="finishes">
/// Whether keypaste completes the request itself once the person answers, since the agent gets no value from it: a save or a change.
/// Otherwise the answer alone is kept, and the value is read, logged and released only when the agent asks again.
/// </param>
/// <param name="request">What tells an identical request, exactly as the agent sent it but for its reason.</param>
/// <param name="reason">The agent's reason.</param>
internal sealed class LateAsk(string connectionId, bool finishes, string request, string reason)
{
    private static readonly AsyncLocal<LateAsk?> _current = new();

    private Deadline? _call;
    private TaskCompletionSource<OpenQuestion> _left = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The calling flow's request, or null for one whose question ends with its call.</summary>
    internal static LateAsk? Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }

    internal string ConnectionId { get; } = connectionId;

    internal bool Finishes { get; } = finishes;

    internal string Request { get; } = request;

    /// <summary>The reason the person saw: this request's own, or that of an earlier identical one whose card they answered.</summary>
    internal string Reason { get; set; } = reason;

    /// <summary>Whether the agent's own call waits for the answer. One that doesn't is answered only when the agent asks again.</summary>
    internal bool AgentWaits { get; init; } = true;

    /// <summary>How long the agent's call had waited for the vault to be unlocked before the request came.</summary>
    internal TimeSpan Waited { get; init; }

    /// <summary>Whether the call has already spent some of its time, on an unlock or on an earlier question.</summary>
    internal bool HasWaited => _call is not null || Waited > TimeSpan.Zero;

    /// <summary>The question a request that <see cref="Finishes"/> was last left with, or null while its call still waits. It can ask a second one.</summary>
    internal OpenQuestion? Question { get; private set; }

    /// <summary>Completes the next time the agent's call can end while a question stays open.</summary>
    internal Task<OpenQuestion> NextLeft => Volatile.Read(ref _left).Task;

    /// <summary>When the agent's call is answered at the latest: <paramref name="window"/> after it was made, whatever it waited for since.</summary>
    internal Deadline Call(TimeProvider clock, TimeSpan window) =>
        _call ??= Deadline.Starting(clock, window > Waited ? window - Waited : TimeSpan.Zero);

    internal void Leave(OpenQuestion question)
    {
        Question = question;
        Interlocked.Exchange(ref _left, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(question);
    }
}
