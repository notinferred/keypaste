using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
namespace Keypaste.Core.Approval;

/// <summary>
/// One prompt in front of the person at a time, and the agents' requests that arrive meanwhile waiting their turn in the
/// order they came, at most <see cref="WaitingRequests.MaximumPerAgent"/> for each agent.
/// </summary>
/// <remarks>
/// A request that does not name an agent never waits: it takes the turn now or is refused as busy. A waiting request leaves the queue the moment it is withdrawn, so a lock, which withdraws
/// them all, empties it. A looping agent can hold no more than its bound, and the refusal cooldown still answers its retries
/// of a request a person refused (THREATS.md T-11). The desktop gives every open vault's gate one queue, so the person
/// meets one prompt at a time whichever vault asks.
/// </remarks>
public sealed class PromptTurns
{
    private readonly int _perAsker;
    private readonly object _lock = new();
    private readonly LinkedList<Waiter> _waiting = new();
    private bool _taken;

    /// <summary>The one terminal's file this app's vaults hold at a time, shared as the queue is, so its memory is bounded app-wide.</summary>
    public AttachmentStaging Files { get; } = new();

    /// <summary>A queue holding at most <see cref="WaitingRequests.MaximumPerAgent"/> of each agent's requests.</summary>
    public PromptTurns()
        : this(WaitingRequests.MaximumPerAgent)
    {
    }

    /// <param name="perAsker">How many of one agent's requests may wait behind the prompt on screen.</param>
    internal PromptTurns(int perAsker) => _perAsker = perAsker;

    /// <summary>Raised, on whichever thread changed it, once a request starts or stops waiting its turn.</summary>
    public event EventHandler? Changed;

    /// <summary>How many requests are waiting now, behind the one on screen.</summary>
    public int Waiting
    {
        get
        {
            lock (_lock)
            {
                return _waiting.Count;
            }
        }
    }

    /// <summary>Takes the turn now, or waits for it behind the requests that came first.</summary>
    /// <param name="asker">The agent asking, or null for a request that never waits.</param>
    /// <param name="cancellationToken">Withdraws the request, which then leaves the queue.</param>
    /// <returns>True with the turn, which <see cref="Release"/> gives back; false when it was refused as busy.</returns>
    /// <exception cref="OperationCanceledException">The request was withdrawn while it waited.</exception>
    internal async ValueTask<bool> TakeAsync(string? asker, CancellationToken cancellationToken)
    {
        LinkedListNode<Waiter> node;

        lock (_lock)
        {
            if (!_taken)
            {
                _taken = true;
                return true;
            }

            if (asker is null || _waiting.Count(waiter => string.Equals(waiter.Asker, asker, StringComparison.Ordinal)) >= _perAsker)
            {
                return false;
            }

            node = _waiting.AddLast(new Waiter(asker, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
        }

        Changed?.Invoke(this, EventArgs.Empty);

        using (cancellationToken.Register(() => node.Value.Turn.TrySetCanceled(cancellationToken)))
        {
            try
            {
                await node.Value.Turn.Task.ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException)
            {
                lock (_lock)
                {
                    if (node.List is not null)
                    {
                        _waiting.Remove(node);
                    }
                }

                Changed?.Invoke(this, EventArgs.Empty);
                throw;
            }
        }
    }

    /// <summary>Gives the turn to the request that has waited longest and is still waiting, or frees it.</summary>
    internal void Release()
    {
        lock (_lock)
        {
            _taken = HandOn();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Whether a waiting request took the turn; one withdrawn as it was handed the turn has given it up already.
    private bool HandOn()
    {
        while (_waiting.First is { } first)
        {
            _waiting.RemoveFirst();

            if (first.Value.Turn.TrySetResult())
            {
                return true;
            }
        }

        return false;
    }

    private sealed record Waiter(string Asker, TaskCompletionSource Turn);
}
