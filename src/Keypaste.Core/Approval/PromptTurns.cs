using Keypaste.Core.Ownership;
using Keypaste.Messages.Requests;
namespace Keypaste.Core.Approval;

/// <summary>
/// The one waiting line every request that asks the person joins: one card on screen at a time, the others waiting in
/// order, at most <see cref="ApprovalLimits.MostWaiting"/> in all, those that wait without a card or for an unlock included.
/// </summary>
/// <remarks>
/// <para>
/// A request's turn starts the first time its card is the one shown: when it reaches the front, or when the person steps
/// to it. Its window to answer runs from then and does not pause, so stepping away from a card never holds a request open
/// longer than one window. After an answer the line shows its front again.
/// </para>
/// <para>
/// A request that never waits takes the turn when the line is empty and is refused as busy otherwise. A browser's request goes to the front of the requests that have
/// not had their turn, behind the browser requests already there, since a page is waiting on it.
/// </para>
/// <para>
/// A card whose request ended unanswered can be held on the line, so the person sees it expired rather than a card
/// vanishing under their pointer; a held card holds no request, counts in the line's "n of N" and not against its bounds,
/// and leaves when dismissed. A waiting request leaves the moment it is withdrawn, so a lock, which withdraws them all,
/// empties the line of requests (THREATS.md T-11).
/// </para>
/// <para>
/// Each request is told its place as it changes, so whoever waits for its answer can wait for the windows ahead of it.
/// The desktop gives every open vault's gate one line, so the person meets one card at a time whichever vault asks.
/// </para>
/// <para>
/// Any program can start as often as it likes and name itself anything, so the callers the person hasn't confirmed share all places but the
/// last quarter, rounded up: no number of them keeps a confirmed tool or a browser out, even under a connected tool's name. A command in a terminal is one of them, since any
/// program can run one, and one such command may take a kept place, so agents don't keep the person's own command out.
/// </para>
/// </remarks>
public sealed class PromptTurns
{
    private static readonly AsyncLocal<Entry?> _asking = new();

    private readonly object _lock = new();
    private readonly List<Entry> _line = [];
    private Entry? _current;
    private (int All, int Unconfirmed, int Terminals) _aside;

    /// <summary>The limits every request that asks through this line goes by; one that waits keeps those it started with.</summary>
    public ApprovalLimits Limits { get; set; } = ApprovalLimits.Default;

    /// <summary>The one terminal's file this app's vaults hold at a time, shared as the line is, so its memory is bounded app-wide.</summary>
    public AttachmentStaging Files { get; } = new();

    /// <summary>Raised, on whichever thread changed it, once the line or the card shown changes.</summary>
    public event EventHandler? Changed;

    /// <summary>The request whose card the calling flow is asking about, set by the gate around its channel's call.</summary>
    public static Entry? Asking => _asking.Value;

    /// <summary>How many requests wait without their turn, behind the cards that have had one.</summary>
    public int Waiting
    {
        get
        {
            lock (_lock)
            {
                return _line.Count(entry => !entry.HasHadTurn);
            }
        }
    }

    /// <summary>How many requests the line holds, the one asked now and those behind it, leaving out cards held after their request ended or whose owner withdrew it, as a lock does.</summary>
    public int Requests
    {
        get
        {
            lock (_lock)
            {
                return _line.Count(entry => !entry.IsHeld && !entry.IsWithdrawnByOwner);
            }
        }
    }

    /// <summary>Takes one of the places requests wait in, for one that waits whether or not its card is in the line.</summary>
    /// <param name="isConfirmed">Whether the person confirmed the program that asks.</param>
    /// <param name="isTerminal">Whether it is a command in a terminal.</param>
    /// <returns>Whether there was one; <see cref="LeavePlace"/> gives it back.</returns>
    internal bool TryTakePlace(bool isConfirmed, bool isTerminal = false)
    {
        lock (_lock)
        {
            if (!HasRoom(isConfirmed, isTerminal))
            {
                return false;
            }

            CountAside(1, isConfirmed, isTerminal);
            return true;
        }
    }

    /// <summary>Gives back what <see cref="TryTakePlace"/> took.</summary>
    /// <param name="isConfirmed">What it was taken with.</param>
    /// <param name="isTerminal">What it was taken with.</param>
    internal void LeavePlace(bool isConfirmed, bool isTerminal = false)
    {
        lock (_lock)
        {
            CountAside(-1, isConfirmed, isTerminal);
        }
    }

    private void CountAside(int by, bool isConfirmed, bool isTerminal) =>
        _aside = (_aside.All + by, _aside.Unconfirmed + (isConfirmed ? 0 : by), _aside.Terminals + (isTerminal ? by : 0));

    /// <summary>Completes once <paramref name="card"/> may step aside: the person hasn't begun to answer it, and it counts time or another request waits.</summary>
    internal async Task MayStepAsideAsync(Entry entry, CardOutlook card, CancellationToken cancellationToken)
    {
        while (card.IsBegun || (card.CountsNoTime && IsAlone(entry)))
        {
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Changed += OnChanged;

            try
            {
                if (card.IsBegun || IsAlone(entry))
                {
                    await changed.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                Changed -= OnChanged;
            }

            void OnChanged(object? sender, EventArgs e) => changed.TrySetResult();
        }
    }

    private bool IsAlone(Entry entry)
    {
        lock (_lock)
        {
            return _line.TrueForAll(other => other == entry || other.IsHeld);
        }
    }

    /// <summary>The card shown now, or null while the line is empty.</summary>
    public Entry? Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    /// <summary>Which card <paramref name="entry"/> is, from 1, and how many the line holds; (0, count) once it has left.</summary>
    /// <param name="entry">A request in the line.</param>
    /// <returns>Its place and the line's length.</returns>
    public (int Place, int Count) PlaceOf(Entry entry)
    {
        lock (_lock)
        {
            return (_line.IndexOf(entry) + 1, _line.Count);
        }
    }

    /// <summary>Joins the line, or is refused as busy when every place is taken, or when it never waits and the line is not empty.</summary>
    /// <param name="waits">Whether it waits its turn.</param>
    /// <param name="front">Whether it goes ahead of the requests that have not had their turn, as a browser's does.</param>
    /// <param name="isConfirmed">Whether the person confirmed the program that asks.</param>
    /// <param name="hasPlace">Whether its request already took a place, which this card then doesn't.</param>
    /// <param name="isTerminal">Whether it is a command in a terminal.</param>
    /// <returns>Its place in the line, or null when refused as busy.</returns>
    internal Entry? Join(bool waits = true, bool front = false, bool isConfirmed = false, bool hasPlace = false, bool isTerminal = false)
    {
        var entry = new Entry(front, isConfirmed, hasPlace, isTerminal, LinePlaces.Told, Withdrawals.Owners);

        lock (_lock)
        {
            if (waits ? !hasPlace && !HasRoom(isConfirmed, isTerminal) : _line.Count > 0)
            {
                return null;
            }

            if (front)
            {
                var at = _line.FindIndex(waiting => !waiting.HasHadTurn && !waiting.Front);
                _line.Insert(at < 0 ? _line.Count : at, entry);
            }
            else
            {
                _line.Add(entry);
            }

            _current ??= ShowFront();
        }

        Tell();
        return entry;
    }

    private bool HasRoom(bool isConfirmed, bool isTerminal)
    {
        var most = Limits.MostWaiting;
        var kept = (most + 3) / 4;
        var counted = _line.Where(entry => !entry.IsHeld && !entry.HasPlace).ToList();

        return _aside.All + counted.Count < most
            && (isConfirmed
                || _aside.Unconfirmed + counted.Count(entry => !entry.IsConfirmed) < most - kept
                || (isTerminal && _aside.Terminals + counted.Count(entry => entry.IsTerminal) == 0));
    }

    /// <summary>Waits for <paramref name="entry"/>'s turn: the first time its card is the one shown.</summary>
    /// <param name="entry">A request in the line.</param>
    /// <param name="cancellationToken">Withdraws the request, which then leaves the line.</param>
    /// <exception cref="OperationCanceledException">The request was withdrawn before its turn.</exception>
    internal async Task TurnAsync(Entry entry, CancellationToken cancellationToken)
    {
        try
        {
            await entry.Turn.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Leave(entry);
            throw;
        }
    }

    /// <summary>Runs <paramref name="ask"/> as the flow asking about <paramref name="entry"/>, so its channel can find its card.</summary>
    internal static T AskingAbout<T>(Entry entry, Func<T> ask)
    {
        var before = _asking.Value;
        _asking.Value = entry;

        try
        {
            return ask();
        }
        finally
        {
            _asking.Value = before;
        }
    }

    /// <summary>The request is decided: it leaves the line, unless its card is held to say it expired.</summary>
    /// <param name="entry">A request in the line.</param>
    internal void Finish(Entry entry)
    {
        lock (_lock)
        {
            if (entry.IsHeld && _line.Contains(entry))
            {
                return;
            }
        }

        Leave(entry);
    }

    /// <summary>Keeps <paramref name="entry"/>'s card on the line once its request has ended unanswered, until it is dismissed.</summary>
    /// <param name="entry">A request in the line.</param>
    /// <returns>Whether it is kept; not once its owner withdrew it, since the lock that did may have emptied the line already.</returns>
    public bool Hold(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_lock)
        {
            if (!_line.Contains(entry) || entry.IsWithdrawnByOwner)
            {
                return false;
            }

            entry.IsHeld = true;
        }

        Tell();
        return true;
    }

    /// <summary>Takes a held card off the line.</summary>
    /// <param name="entry">A request in the line.</param>
    public void Dismiss(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Leave(entry);
    }

    /// <summary>Takes every held card off the line, as a lock does, one whose request is still ending included.</summary>
    public void DismissHeld()
    {
        lock (_lock)
        {
            foreach (var held in _line.Where(entry => entry.IsHeld).ToList())
            {
                _line.Remove(held);
            }

            if (_current is { } current && !_line.Contains(current))
            {
                _current = ShowFront();
            }
        }

        Tell();
    }

    /// <summary>Shows the card before or after the one shown, starting its turn if it has not had one.</summary>
    /// <param name="by">-1 for the one before, 1 for the one after.</param>
    /// <returns>Whether another card is shown.</returns>
    public bool Step(int by)
    {
        lock (_lock)
        {
            if (_current is null || _line.Count < 2)
            {
                return false;
            }

            var at = _line.IndexOf(_current) + Math.Sign(by);

            if (at < 0 || at >= _line.Count)
            {
                return false;
            }

            _current = Show(_line[at]);
        }

        Tell();
        return true;
    }

    /// <summary>Shows <paramref name="entry"/>'s card now, starting its turn, as the person asked for that one; the card shown before keeps its place.</summary>
    /// <param name="entry">A request in the line.</param>
    internal void ShowNow(Entry entry)
    {
        lock (_lock)
        {
            if (!_line.Contains(entry))
            {
                return;
            }

            _current = Show(entry);
        }

        Tell();
    }

    private void Leave(Entry entry)
    {
        lock (_lock)
        {
            if (!_line.Remove(entry))
            {
                return;
            }

            if (ReferenceEquals(_current, entry))
            {
                _current = ShowFront();
            }
        }

        Tell();
    }

    // The front card that still asks, else the front held one, its turn started; called under the lock.
    private Entry? ShowFront() =>
        _line.FirstOrDefault(entry => !entry.IsHeld) is { } asking ? Show(asking) : _line.FirstOrDefault();

    private static Entry Show(Entry entry)
    {
        entry.Turn.TrySetResult();
        return entry;
    }

    // Tells every request its place and anyone watching the line, outside the lock.
    private void Tell()
    {
        List<(Entry Entry, int Place)> places;

        lock (_lock)
        {
            places = [.. _line.Select((entry, at) => (entry, entry.HasHadTurn ? 0 : at))];
        }

        foreach (var (entry, place) in places)
        {
            entry.Tell(place);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>One request's place in the line.</summary>
    public sealed class Entry
    {
        private readonly Action<int>? _placed;
        private readonly IReadOnlyList<CancellationToken> _owners;
        private int _told = -1;

        internal Entry(bool front, bool isConfirmed, bool hasPlace, bool isTerminal, Action<int>? placed, IReadOnlyList<CancellationToken> owners)
        {
            Front = front;
            IsConfirmed = isConfirmed;
            HasPlace = hasPlace;
            IsTerminal = isTerminal;
            _placed = placed;
            _owners = owners;
        }

        internal bool Front { get; }

        internal bool IsConfirmed { get; }

        internal bool HasPlace { get; }

        internal bool IsTerminal { get; }

        internal TaskCompletionSource Turn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Whether its card has been shown, which started its window.</summary>
        public bool HasHadTurn => Turn.Task.IsCompleted;

        /// <summary>Whether its card stays on the line after its request ended unanswered.</summary>
        public bool IsHeld { get; internal set; }

        internal bool IsWithdrawnByOwner => _owners.Any(token => token.IsCancellationRequested);

        internal void Tell(int place)
        {
            if (_placed is null || Interlocked.Exchange(ref _told, place) == place)
            {
                return;
            }

            try
            {
                _placed(place);
            }
            catch (Exception)
            {
                // Whoever listens is told its place as a courtesy; a failure there never touches the line.
            }
        }
    }
}
