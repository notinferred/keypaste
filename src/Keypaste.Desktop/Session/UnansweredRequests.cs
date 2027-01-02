using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;

namespace Keypaste.Desktop.Session;

/// <summary>
/// The requests of every open vault whose card went unanswered and that the person can still open, the oldest first. A vault's end with
/// its unlock: a lock withdraws them all, so none is listed while it is locked.
/// </summary>
internal sealed class UnansweredRequests
{
    // A card that is put back closes at once, so one that takes longer isn't coming.
    private static readonly TimeSpan _takesToGo = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly List<Served> _served = [];
    private readonly HashSet<OpenQuestion> _up = [];
    private readonly Dictionary<string, int> _endedAtLock = new(StringComparer.Ordinal);

    /// <summary>Raised when <see cref="All"/> may have changed, on whichever thread changed it.</summary>
    internal event EventHandler? Changed;

    /// <summary>Raised when a request ends without the person's answer, as <see cref="ApprovalGate.QuestionEnded"/>.</summary>
    internal event EventHandler<QuestionEndedEventArgs>? Ended;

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
                    .SelectMany(each => each.Gate.Open.Select(question => new UnansweredRequest(each.Gate, question, this, served.Count > 1 ? each.Vault() : null)))
                    .OrderBy(request => request.Question.Asked),
            ];
        }
    }

    /// <summary>How many wait with no card up. Beside the requests in the line of cards, these are all that wait for the person's answer.</summary>
    internal int Aside => All.Count(request => !request.IsUp);

    internal bool IsUp(OpenQuestion question)
    {
        lock (_gate)
        {
            return _up.Contains(question);
        }
    }

    /// <summary>Shows a request's card again, unless it is up.</summary>
    /// <returns>Whether the person answered it.</returns>
    internal async Task<bool> OpenAsync(UnansweredRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        lock (_gate)
        {
            if (!_up.Add(request.Question))
            {
                return false;
            }
        }

        try
        {
            return await request.Gate.ReopenAsync(request.Question, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _up.Remove(request.Question);
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Takes down the card up for a question and answers nothing, so it is listed here.</summary>
    /// <param name="question">The question the card shows.</param>
    /// <param name="clock">Tells how long the card takes to go.</param>
    /// <returns>The request as it is listed, or null where nothing more can wait or it ended first.</returns>
    internal async Task<UnansweredRequest?> PutBackAsync(AgentQuestion question, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(question);
        List<ApprovalGate> gates;

        lock (_gate)
        {
            gates = [.. _served.Select(each => each.Gate)];
        }

        TaskCompletionSource listed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Changed += OnListed;

        try
        {
            if (!gates.Exists(gate => gate.PutBack(question)))
            {
                return null;
            }

            OnListed(null, EventArgs.Empty);
            await listed.Task.WaitAsync(_takesToGo, clock).ConfigureAwait(false);
            return Find(question);
        }
        catch (TimeoutException)
        {
            return Find(question);
        }
        finally
        {
            Changed -= OnListed;
        }

        void OnListed(object? sender, EventArgs e)
        {
            if (Find(question) is { IsUp: false })
            {
                listed.TrySetResult();
            }
        }
    }

    /// <summary>The request a question is listed as, or null where it isn't.</summary>
    internal UnansweredRequest? Find(AgentQuestion question) => All.FirstOrDefault(request => ReferenceEquals(request.Question.Question, question));

    /// <summary>How many requests locks ended before the person answered, in the vaults open now and until <see cref="EndedAtLockIsTold"/>, each counted once however often its agent asked.</summary>
    internal int EndedAtLock
    {
        get
        {
            lock (_gate)
            {
                return OpenVaultKeys().Sum(vaultKey => _endedAtLock.GetValueOrDefault(vaultKey));
            }
        }
    }

    /// <summary>Forgets <see cref="EndedAtLock"/>, which the person is told once.</summary>
    internal void EndedAtLockIsTold()
    {
        lock (_gate)
        {
            OpenVaultKeys().ForEach(vaultKey => _endedAtLock.Remove(vaultKey));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lists what an unlock's gate leaves unanswered, which from now on it keeps.</summary>
    /// <param name="gate">The unlock's gate.</param>
    /// <param name="lifetime">The unlock.</param>
    /// <param name="vaultKey">The vault's <see cref="Core.Home.VaultIdentity.Key"/>.</param>
    /// <param name="vault">The vault's name.</param>
    internal void Follow(ApprovalGate gate, SessionLifetime lifetime, string vaultKey, Func<string?> vault)
    {
        lock (_gate)
        {
            _served.Add(new Served(gate, lifetime, vaultKey, vault));
        }

        gate.Withdrawn += OnWithdrawn;

        gate.OpenChanged += OnOpenChanged;
        gate.QuestionEnded += OnQuestionEnded;
        gate.KeepsUnanswered = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lists nothing of an unlock that has ended.</summary>
    /// <param name="gate">Its gate.</param>
    internal void Leave(ApprovalGate gate)
    {
        gate.KeepsUnanswered = false;
        gate.Withdrawn -= OnWithdrawn;
        gate.OpenChanged -= OnOpenChanged;
        gate.QuestionEnded -= OnQuestionEnded;

        lock (_gate)
        {
            _served.RemoveAll(each => ReferenceEquals(each.Gate, gate));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Called under the lock.
    private List<string> OpenVaultKeys() => [.. _served.Where(each => each.Lifetime.IsLive).Select(each => each.VaultKey).Distinct(StringComparer.Ordinal)];

    private void OnOpenChanged(object? sender, EventArgs e) => Changed?.Invoke(this, e);

    private void OnQuestionEnded(object? sender, QuestionEndedEventArgs e) => Ended?.Invoke(this, e);

    // A reload withdraws a request too, and its agent is told why at once.
    private void OnWithdrawn(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_served.Find(each => ReferenceEquals(each.Gate, sender)) is { Lifetime.IsLive: false } served)
            {
                _endedAtLock[served.VaultKey] = _endedAtLock.GetValueOrDefault(served.VaultKey) + 1;
            }
        }
    }

    private sealed record Served(ApprovalGate Gate, SessionLifetime Lifetime, string VaultKey, Func<string?> Vault);
}
