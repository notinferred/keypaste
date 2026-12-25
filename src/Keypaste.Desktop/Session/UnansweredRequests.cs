using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;

namespace Keypaste.Desktop.Session;

/// <summary>
/// The requests of every open vault whose card went unanswered and that the person can still open, the oldest first. A vault's end with
/// its unlock: a lock withdraws them all, so none is listed while it is locked.
/// </summary>
internal sealed class UnansweredRequests
{
    private readonly Lock _gate = new();
    private readonly List<Served> _served = [];

    /// <summary>Raised when <see cref="All"/> may have changed, on whichever thread changed it.</summary>
    internal event EventHandler? Changed;

    /// <summary>Brings the card on screen forward, or null for none.</summary>
    internal Action? BringForward { get; init; }

    /// <summary>The requests, the oldest first.</summary>
    internal IReadOnlyList<UnansweredRequest> All
    {
        get
        {
            List<Served> served;

            lock (_gate)
            {
                served = [.. _served];
            }

            // A vault is named only beside another's, as its cards' own line does.
            return
            [
                .. served.Where(each => each.Lifetime.IsLive)
                    .SelectMany(each => each.Gate.Open.Select(question => new UnansweredRequest(each.Gate, question, served.Count > 1 ? each.Vault() : null)))
                    .OrderBy(request => request.Question.Asked),
            ];
        }
    }

    /// <summary>Lists what an unlock's gate leaves unanswered, which from now on it keeps.</summary>
    /// <param name="gate">The unlock's gate.</param>
    /// <param name="lifetime">The unlock.</param>
    /// <param name="vault">The vault's name.</param>
    internal void Follow(ApprovalGate gate, SessionLifetime lifetime, Func<string?> vault)
    {
        lock (_gate)
        {
            _served.Add(new Served(gate, lifetime, vault));
        }

        gate.OpenChanged += OnOpenChanged;
        gate.KeepsUnanswered = true;
    }

    /// <summary>Lists nothing of an unlock that has ended.</summary>
    /// <param name="gate">Its gate.</param>
    internal void Leave(ApprovalGate gate)
    {
        gate.KeepsUnanswered = false;
        gate.OpenChanged -= OnOpenChanged;

        lock (_gate)
        {
            _served.RemoveAll(each => ReferenceEquals(each.Gate, gate));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnOpenChanged(object? sender, EventArgs e) => Changed?.Invoke(this, e);

    private sealed record Served(ApprovalGate Gate, SessionLifetime Lifetime, Func<string?> Vault);
}
