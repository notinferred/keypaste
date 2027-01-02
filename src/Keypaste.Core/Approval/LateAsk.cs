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

    /// <summary>The reason the person saw: this request's own, or that of an earlier identical one it joined.</summary>
    internal string Reason { get; set; } = reason;

    /// <summary>Whether the agent's own call waits for the answer. One that doesn't is answered only when the agent asks again.</summary>
    internal bool AgentWaits { get; init; } = true;

    /// <summary>When the agent's call is answered at the latest, whatever it waits for.</summary>
    internal required Deadline Call { get; init; }

    /// <summary>When the request first arrived and how long it can wait, where it waited for an unlock or a changed setting ended its question; null for now.</summary>
    internal Deadline? Until { get; set; }

    /// <summary>When the time of a card that a changed setting took down is up, where no list keeps its question; null when none was.</summary>
    internal Deadline? Card { get; set; }

    /// <summary>Whether the person allowed it, so it is never made or given again for a repeat.</summary>
    internal bool IsAllowed { get; set; }

    /// <summary>The question whose allow it collected, or null.</summary>
    internal OpenQuestion? Taken { get; set; }

    /// <summary>The question it waits on or was last left with, or null before one is asked.</summary>
    internal OpenQuestion? Waiting { get; private set; }

    /// <summary>Completes the next time it waits for the person.</summary>
    internal Task NextAsking => Volatile.Read(ref _asking).Task;

    /// <summary>It waits for the person from now, so a repeat that doesn't wait can be told so.</summary>
    /// <param name="question">The question of its own, or null where another request's answers it.</param>
    internal void Asking(OpenQuestion? question = null)
    {
        Waiting = question ?? Waiting;
        Interlocked.Exchange(ref _asking, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    /// <summary>The question a request that <see cref="Finishes"/> was last left with, or null while its call still waits. It can ask a second one.</summary>
    internal OpenQuestion? Question { get; private set; }

    /// <summary>Completes the next time the agent's call can end while a question stays open.</summary>
    internal Task<OpenQuestion> NextLeft => Volatile.Read(ref _left).Task;

    internal void Leave(OpenQuestion question)
    {
        Question = question;
        Interlocked.Exchange(ref _left, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(question);
    }

    /// <summary>Forgets the allow it collected, since nothing was given, so a repeat is asked about rather than told it was given.</summary>
    internal void GiveBack()
    {
        if (Taken is { } taken)
        {
            Taken = null;
            taken.Gate.Forget(taken);
        }
    }
}
