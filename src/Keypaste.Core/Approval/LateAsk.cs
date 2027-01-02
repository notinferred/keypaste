namespace Keypaste.Core.Approval;

/// <summary>
/// An agent's request whose question may stay open for the person after the agent's own call has ended, passed along the flow that answers it.
/// </summary>
/// <param name="window">The agent window the request came from (<see cref="Agents.AskingAgent.Window"/>); its question ends with it.</param>
/// <param name="finishes">
/// Whether keypaste completes the request itself once the person answers, since the agent gets no value from it: a save or a change.
/// Otherwise the answer alone is kept, and the value is read, logged and released to the one request that collects it.
/// </param>
/// <param name="request">What tells an identical request, exactly as the agent sent it but for its reason.</param>
/// <param name="reason">The agent's reason.</param>
internal sealed class LateAsk(string window, bool finishes, string request, string reason)
{
    private static readonly AsyncLocal<LateAsk?> _current = new();

    private TaskCompletionSource<OpenQuestion> _left = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _told = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CardAnswer? _answer;
    private TaskCompletionSource _asking = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The calling flow's request, or null for one whose question ends with its call.</summary>
    internal static LateAsk? Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }

    internal string Window { get; } = window;

    internal bool Finishes { get; } = finishes;

    internal string Request { get; } = request;

    /// <summary>This request's own reason. An allow is for the reason the person read, so only a request that gives the same one collects it.</summary>
    internal string Asked { get; } = reason;

    /// <summary>The reason its line gives: this request's own, or that of an earlier identical one it joined, which is the one the person saw.</summary>
    internal string Reason { get; set; } = reason;

    /// <summary>Whether the agent's own call waits for the answer. One that doesn't is answered only when the agent asks again.</summary>
    internal bool AgentWaits { get; init; } = true;

    /// <summary>When the agent's call is answered at the latest, whatever it waits for.</summary>
    internal required Deadline Call { get; init; }

    /// <summary>When the request first arrived and how long it can wait, where it waited for an unlock or a changed setting ended its question; null for now.</summary>
    internal Deadline? Until { get; set; }

    /// <summary>When the time of a card that a changed setting took down is up, where no list keeps its question; null when none was.</summary>
    internal Deadline? Card { get; set; }

    /// <summary>The question whose answer is for it, or null before one is asked.</summary>
    internal OpenQuestion? Waiting { get; private set; }

    /// <summary>Completes once it is told how its question ended, or that it is judged again.</summary>
    internal Task Told => _told.Task;

    /// <summary>Whether it waits for the person now.</summary>
    internal bool IsWaiting => !_told.Task.IsCompleted;

    /// <summary>Whether it was given an allow it hasn't come for yet.</summary>
    internal bool IsAllowed => _answer?.Allows == true;

    /// <summary>Leaves the question it was on, since it is never told of two.</summary>
    internal void GoOnWith(OpenQuestion question)
    {
        Waiting?.Calls.Remove(this);
        Waiting = question;
    }

    internal void Wait() => _told = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gives it its answer, kept until it comes for it where it is being judged again.</summary>
    internal void Tell(CardAnswer answer)
    {
        _answer = answer;
        _told.TrySetResult();
    }

    /// <summary>What it was told since it last asked, once; null where it was told nothing.</summary>
    internal CardAnswer? TakeAnswer()
    {
        var answer = _answer;
        _answer = null;
        return answer;
    }

    /// <summary>Completes the next time it waits for the person.</summary>
    internal Task NextAsking => Volatile.Read(ref _asking).Task;

    /// <summary>It waits for the person from now, so a repeat that doesn't wait can be told so.</summary>
    internal void Asking() =>
        Interlocked.Exchange(ref _asking, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    /// <summary>The question a request that <see cref="Finishes"/> was last left with, or null while its call still waits. It can ask a second one.</summary>
    internal OpenQuestion? Question { get; private set; }

    /// <summary>Completes the next time the agent's call can end while a question stays open.</summary>
    internal Task<OpenQuestion> NextLeft => Volatile.Read(ref _left).Task;

    internal void Leave(OpenQuestion question)
    {
        Question = question;
        Interlocked.Exchange(ref _left, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(question);
    }
}
