using System.Diagnostics;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>Who waits for a locked vault, as its requester names itself.</summary>
public enum UnlockWaitKind
{
    /// <summary>An agent, through its bridge, or a browser whose pairing nothing proved, which wakes nothing either.</summary>
    Agent = 0,

    /// <summary>A command a person typed in a terminal.</summary>
    Terminal = 1,

    /// <summary>A paired browser, at the person's own click in it (THREATS.md T-69).</summary>
    Browser = 2,
}

/// <summary>Where a waiting request stands, as its requester asks.</summary>
public enum UnlockWaitState
{
    /// <summary>It waits for the vault's unlock.</summary>
    Waiting = 0,

    /// <summary>The vault was unlocked while it waited, so the requester goes on under the rules of an unlocked vault.</summary>
    Unlocked = 1,

    /// <summary>Expired, refused, ended by a lock, withdrawn, or never held: the requester is refused.</summary>
    Gone = 2,
}

/// <summary>How a waiting request ended.</summary>
public enum UnlockWaitEnd
{
    /// <summary>Its vault was unlocked.</summary>
    Unlocked = 0,

    /// <summary>Nobody unlocked its vault within <see cref="WaitingToUnlock.Expiry"/>.</summary>
    Expired = 1,

    /// <summary>The person refused it.</summary>
    Refused = 2,

    /// <summary>keypaste locked, closed or quit while it waited.</summary>
    Locked = 3,

    /// <summary>keypaste's reply holding it could not be written to its requester, which was then told no app answered: the requester hung up, the reply outran its bound, or the endpoint stopped.</summary>
    Withdrawn = 4,

    /// <summary>The agent cancelled its request while the vault was locked.</summary>
    Cancelled = 5,

    /// <summary>The app stopped listening for the vault. The bridge took the request back before it was recorded.</summary>
    Released = 6,

    /// <summary>The vault it waited for was reloaded, or merged, with another program's save.</summary>
    Reloaded = 7,
}

/// <summary>A request to a locked vault waiting for its unlock, every word of it sanitized for display.</summary>
/// <param name="Token">What its requester names it by when it asks where it stands.</param>
/// <param name="Kind">Who asked.</param>
/// <param name="Requester">The requester as it names itself: an agent's label, <c>terminal</c>, or a browser pairing's name.</param>
/// <param name="Vault">The vault's path, from the endpoint it arrived on, never from the requester.</param>
/// <param name="VaultKey">The vault's identity key, for its audit line.</param>
/// <param name="Asked">A short plain description of what it asked, such as <c>a value</c> or <c>run npm test</c>.</param>
/// <param name="Expires">When it is refused if the vault is still locked.</param>
public sealed record UnlockWait(string Token, UnlockWaitKind Kind, string Requester, string Vault, string VaultKey, string Asked, DateTimeOffset Expires)
{
    /// <summary>A browser's request, which carries what its unlock finishes; null for an agent's or a terminal's.</summary>
    public BrowserUnlockHeld? ForBrowser { get; init; }

    /// <summary>Whether the person confirmed the program that asks, which decides what places it may take (<see cref="Approval.PromptTurns"/>).</summary>
    internal bool IsConfirmed { get; init; }

    /// <summary>A mixed lookup already has an answer. This row is informational unless the lookup is cancelled.</summary>
    internal bool IsNotice { get; init; }

    /// <summary>The ID of the request that began the wait, which its line carries whichever request is answered when it ends.</summary>
    internal string Request { get; init; } = AuditRequest.CurrentOrNew;

    /// <summary>How the wait of a request to an unlocked vault that another program saved ends; null for a request to a locked vault.</summary>
    internal TaskCompletionSource<UnlockWaitEnd>? Reload { get; init; }

    /// <summary>Whether another request reads the same to the person, so both are one line and take one place. Nothing proves that one program sent them, and neither is given anything for the other.</summary>
    internal bool IsRepeatOf(UnlockWait other) =>
        Kind != UnlockWaitKind.Browser && Reload is null && other.Reload is null && (Kind, Requester, VaultKey, Asked) == (other.Kind, other.Requester, other.VaultKey, other.Asked);

    /// <summary>Whether its row wakes the unlock at once: only a browser's, which the person's own click made (THREATS.md T-7, T-69).</summary>
    public bool WakesTheUnlock => Kind == UnlockWaitKind.Browser;
}

/// <summary>A waiting request that ended, and how.</summary>
/// <param name="Request">The request.</param>
/// <param name="End">How it ended.</param>
public sealed record UnlockWaitEnded(UnlockWait Request, UnlockWaitEnd End);

/// <summary>
/// Track unlock waits until the vault opens or <see cref="Expiry"/> passes. Report pending writes so the bridge knows who should record a refusal.
/// </summary>
/// <remarks>
/// <para>
/// Until its line is written the row stays, on no screen, so the app alone owes that line. An agent's reads as waiting until then. A
/// terminal's or a browser's is let go at once, since a refusal starts a browser's hold-back and nobody else writes its line. A log
/// that fails while no other writer holds it, or a quit, leaves the line to an agent's bridge, which is told the app wrote none.
/// </para>
/// <para>
/// No check waits for the log: one that finds a wait to end has it written elsewhere and reads waiting, since the checks of one vault
/// come one after another and a bridge whose checks go unanswered records its own refusal.
/// </para>
/// <para>
/// A request to an unlocked vault that another program saved waits here too, for the reload, under the same limits and expiry. It is
/// on no unlock screen, no unlock ends it, and the vault's owner, which holds it, records what became of it.
/// </para>
/// <para>
/// What a requester says of itself and of what it asked is untrusted text that goes on the unlock screen, so it is sanitized as an
/// item's title is (THREATS.md T-1) and capped at <see cref="LongestRequester"/> and <see cref="LongestAsked"/>. A row asks nothing:
/// it only says who waits, so a same-user program can at most put rows of its own words there. Each takes one of the places every request
/// waits in (<see cref="Approval.PromptTurns"/>), shared by an agent's or a terminal's repeats of the same words, past which it is refused as the prompt gate's busy refuses.
/// </para>
/// <para>
/// An unlock ends the requests waiting for that vault, and one a browser's relay holds whichever vault opens, since the relay attaches to
/// the vault that does; each then reads <see cref="UnlockWaitState.Unlocked"/> for <see cref="UnlockedHeld"/>, long enough for a requester that
/// asks every quarter second, and goes on under the rules of an unlocked vault.
/// </para>
/// </remarks>
public sealed class WaitingToUnlock
{
    /// <summary>How long a request waits for its vault's unlock.</summary>
    public static readonly TimeSpan Expiry = TimeSpan.FromSeconds(45);

    /// <summary>How long a request its vault's unlock ended still reads as unlocked.</summary>
    public static readonly TimeSpan UnlockedHeld = TimeSpan.FromSeconds(10);

    /// <summary>The longest requester's name shown.</summary>
    public const int LongestRequester = 64;

    /// <summary>The longest description of what was asked shown.</summary>
    public const int LongestAsked = 128;

    /// <summary>How many requests of the same words share one place, so repeats fill neither the line nor the log.</summary>
    internal const int MostRepeats = WaitingRequests.MaximumInLine;

    // Each try holds the log only for its write, so an owed line delays no other.
    internal static readonly TimeSpan WriteAgain = TimeSpan.FromMilliseconds(100);

    // Half of what a bridge waits for a write: a failure found later may reach a bridge that stopped asking.
    private static readonly TimeSpan _handedBack = TimeSpan.FromSeconds(1);

    // Half of a quit's grace, so a bridge can still collect the line handed back to it.
    private static readonly TimeSpan _handedBackAtClose = AgentWaitReceipts.CloseGrace / 2;

    private readonly TimeProvider _clock;
    private readonly Func<AuditLog?>? _audit;
    private readonly PromptTurns _places;
    private readonly Lock _gate = new();
    private readonly List<UnlockWait> _waiting = [];
    private readonly Dictionary<string, ITimer> _expiries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string VaultKey, DateTimeOffset Until)> _unlocked = new(StringComparer.Ordinal);
    // A batch reserves its outcomes together. Only one thread can claim each write.
    private readonly Dictionary<string, Ending> _ending = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource _written = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long? _closingAt;

    /// <summary>Whether keypaste is closing, which let every request go.</summary>
    internal bool IsClosing
    {
        get
        {
            lock (_gate)
            {
                return _closingAt is not null;
            }
        }
    }

    private sealed class Ending(UnlockWaitEnd outcome)
    {
        internal UnlockWaitEnd Outcome { get; } = outcome;
        internal bool Claimed { get; set; }

        /// <summary>When its writer claimed it, which a bridge's wait for the result never starts long before.</summary>
        internal long ClaimedAt { get; set; }

        /// <summary>A thread is trying its line now, so no other writes the same one.</summary>
        internal bool Trying { get; set; }

        /// <summary>Its first try failed, so it is tried again.</summary>
        internal bool Owed { get; set; }

        /// <summary>Its requester was told it is gone, and only its line is still owed.</summary>
        internal bool LetGo { get; set; }
    }

    /// <summary>Holds nothing until a requester asks.</summary>
    /// <param name="clock">What time it is, which each request's expiry runs on.</param>
    /// <param name="audit">Opens the log a request that is refused, expires, is ended by a lock or is withdrawn is recorded in, or null to record nothing.</param>
    /// <param name="places">The line whose places its requests take with those the person is asked about, or null for places of their own.</param>
    public WaitingToUnlock(TimeProvider clock, Func<AuditLog?>? audit = null, PromptTurns? places = null)
    {
        _places = places ?? new PromptTurns();
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit;
        AgentReceipts = new AgentWaitReceipts(this, clock);
    }

    /// <summary>How a bridge learns the result even if the app stopped accepting waits for that vault.</summary>
    internal AgentWaitReceipts AgentReceipts { get; }

    /// <summary>Raised, on whichever thread changed it, once a request is added or ends.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised, on whichever thread ended it, once a request ends, after any line about it is recorded.</summary>
    public event EventHandler<UnlockWaitEnded>? Ended;

    /// <summary>The requests waiting for an unlock now, oldest first.</summary>
    public IReadOnlyList<UnlockWait> Waiting => Held(forReload: false);

    /// <summary>The requests waiting for a reload now, oldest first.</summary>
    internal IReadOnlyList<UnlockWait> WaitingForReload => Held(forReload: true);

    private IReadOnlyList<UnlockWait> Held(bool forReload)
    {
        EndDueElsewhere();

        lock (_gate)
        {
            return [.. _waiting.Where(request => !_ending.ContainsKey(request.Token) && request.Reload is not null == forReload)];
        }
    }

    /// <summary>Holds a request to a locked vault, or says why not.</summary>
    /// <param name="kind">Who asked.</param>
    /// <param name="requester">The requester as it names itself; untrusted.</param>
    /// <param name="vault">The vault, as its endpoint names it.</param>
    /// <param name="asked">What it asked, in its own words; untrusted.</param>
    /// <param name="refusal">keypaste's own words for why it was not held, or empty.</param>
    /// <returns>The request held, its words sanitized, or null.</returns>
    public UnlockWait? TryAdd(UnlockWaitKind kind, string requester, VaultIdentity vault, string asked, out string refusal) =>
        TryAdd(kind, requester, vault, asked, null, out refusal);

    /// <summary>Holds a request to an unlocked vault that another program saved until the vault is reloaded, or says why not.</summary>
    /// <param name="kind">Who asked.</param>
    /// <param name="requester">The requester as it names itself; untrusted.</param>
    /// <param name="vault">The vault that waits to be reloaded.</param>
    /// <param name="until">When it is let go, no later than <see cref="Expiry"/> from now.</param>
    /// <param name="refusal">keypaste's own words for why it was not held, or empty.</param>
    /// <param name="isConfirmed">Whether the person confirmed the program that asks.</param>
    /// <returns>The request held, whose <see cref="UnlockWait.Reload"/> says how its wait ends, or null.</returns>
    internal UnlockWait? TryAddForReload(UnlockWaitKind kind, string requester, VaultIdentity vault, DateTimeOffset until, out string refusal, bool isConfirmed = false) =>
        TryAdd(kind, requester, vault, string.Empty, null, out refusal, reloadBy: until, isConfirmed: isConfirmed);

    /// <summary>Ends a request's wait for a reload; one that ended already keeps its outcome.</summary>
    /// <param name="request">The request <see cref="TryAddForReload"/> held.</param>
    /// <param name="end">How it ended.</param>
    internal void EndForReload(UnlockWait request, UnlockWaitEnd end) => End(held => ReferenceEquals(held, request), end);

    /// <summary>Holds a browser's details or reserves a receipt for a bridge before admitting its request.</summary>
    internal UnlockWait? TryAdd(UnlockWaitKind kind, string requester, VaultIdentity vault, string asked, BrowserUnlockHeld? forBrowser, out string refusal, Func<UnlockWait, bool>? reserve = null, bool notice = false, DateTimeOffset? reloadBy = null, bool isConfirmed = false)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(asked);

        EndDueElsewhere();
        var name = EntryNameSanitizer.Sanitize(requester, LongestRequester).Text;
        var what = EntryNameSanitizer.SanitizeAskedForPerson(asked, LongestAsked).Text;
        UnlockWait held;

        lock (_gate)
        {
            if (_closingAt is not null)
            {
                refusal = "keypaste is closing";
                return null;
            }

            // At a locked vault nothing proves who a tool is, but a browser's request is the person's own click.
            isConfirmed |= kind == UnlockWaitKind.Browser;

            var token = forBrowser?.Token ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var now = _clock.GetUtcNow();
            var expires = reloadBy is { } by && by < now + Expiry ? by : now + Expiry;
            held = new UnlockWait(token, kind, name, vault.Path, vault.Key, what, expires)
            {
                IsConfirmed = isConfirmed,
                ForBrowser = forBrowser,
                IsNotice = notice,
                Reload = reloadBy is null ? null : new(TaskCreationOptions.RunContinuationsAsynchronously),
            };
            var repeats = _waiting.Count(held.IsRepeatOf);

            if (repeats >= MostRepeats || (repeats == 0 && !_places.TryTakePlace(isConfirmed, kind == UnlockWaitKind.Terminal)))
            {
                refusal = $"too many requests are waiting for {(reloadBy is null ? "keypaste to be unlocked" : "the vault to be reloaded")}; ask again once it is";
                return null;
            }

            // Never display or acknowledge a wait whose bridge would lose the result on a change of vault.
            if (reserve is not null && !reserve(held))
            {
                LeavePlaceOf(held);
                refusal = "keypaste cannot confirm this request right now";
                return null;
            }

            _waiting.Add(held);
            _expiries[token] = _clock.CreateTimer(_ => ExpireDue(), null, expires > now ? expires - now : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }

        refusal = string.Empty;
        if (!notice && held.Reload is null)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return held;
    }

    /// <summary>Show a notice only once its bridge has the token it needs to withdraw the lookup.</summary>
    internal void NoticeDelivered() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Where the request a token names stands.</summary>
    /// <param name="token">The request's token.</param>
    /// <returns>Its state; <see cref="UnlockWaitState.Gone"/> for a token that names nothing held.</returns>
    public UnlockWaitState StateOf(string token) => StateOf(token, null);

    /// <summary>A vault listener may answer only for its own waits, even when the app shares the list.</summary>
    internal UnlockWaitState StateOf(string token, string? vaultKey)
    {
        ArgumentNullException.ThrowIfNull(token);

        bool Matches(UnlockWait row) => (vaultKey is null || row.VaultKey == vaultKey) && FixedEquals(row.Token, token);
        EndDueElsewhere(Matches);
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            foreach (var (unlocked, _) in _unlocked.Where(held => held.Value.Until <= now).ToList())
            {
                _unlocked.Remove(unlocked);
            }

            if (_unlocked.Any(held => (vaultKey is null || held.Value.VaultKey == vaultKey) && FixedEquals(held.Key, token)))
            {
                return UnlockWaitState.Unlocked;
            }

            return _waiting.Any(row => Matches(row) && !(_ending.TryGetValue(row.Token, out var end) && end.LetGo)) ? UnlockWaitState.Waiting : UnlockWaitState.Gone;
        }
    }

    /// <summary>A vault was unlocked: the requests waiting for it, and one a browser's relay holds for any vault, go on under its rules.</summary>
    /// <param name="vault">The vault's path.</param>
    public void Unlocked(string vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        ExpireDue();
        End(request => request.Reload is null && (request.ForBrowser is not null || PathIdentity.SameFile(request.Vault, vault)), UnlockWaitEnd.Unlocked);
    }

    /// <summary>The person refused the request a token names: it is recorded and let go at once.</summary>
    /// <param name="token">The request's token.</param>
    public void Refuse(string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        End(request => FixedEquals(request.Token, token), UnlockWaitEnd.Refused);
    }

    /// <summary>keypaste's reply holding the request a token names could not be written to its requester: it is recorded and let go at once.</summary>
    /// <param name="token">The request's token.</param>
    internal void Withdraw(string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        End(request => FixedEquals(request.Token, token), UnlockWaitEnd.Withdrawn);
    }

    /// <summary>Claim one write before confirming progress. An earlier end keeps its outcome.</summary>
    internal bool StartCancellation(string token, string vaultKey)
    {
        lock (_gate)
        {
            var request = _waiting.FirstOrDefault(row => row.Kind == UnlockWaitKind.Agent && row.VaultKey == vaultKey && FixedEquals(row.Token, token));
            if (request is null)
            {
                return false;
            }

            if (!_ending.TryGetValue(request.Token, out var ending))
            {
                ending = new Ending(_clock.GetUtcNow() >= request.Expires ? UnlockWaitEnd.Expired : UnlockWaitEnd.Cancelled);
                _ending.Add(request.Token, ending);
            }

            if (!NeedsRecord(request, ending.Outcome))
            {
                return false;
            }

            WriteElsewhere([request]);
            return true;
        }
    }

    /// <summary>Ends only the agent's wait for this vault. A competing end keeps the row until it finishes writing.</summary>
    internal UnlockWaitState CancelAgent(string token, string vaultKey, bool released)
    {
        bool Matches(UnlockWait request) =>
            request.Kind == UnlockWaitKind.Agent && request.VaultKey == vaultKey && FixedEquals(request.Token, token);

        EndDueElsewhere(Matches);
        EndElsewhere(Matches, released ? UnlockWaitEnd.Released : UnlockWaitEnd.Cancelled, Matches);

        lock (_gate)
        {
            return _waiting.Any(row => Matches(row) && _ending.TryGetValue(row.Token, out var end) && NeedsRecord(row, end.Outcome))
                ? UnlockWaitState.Waiting
                : UnlockWaitState.Gone;
        }
    }

    /// <summary>Whether the app recorded the agent's refusal. Null means there was no write to report.</summary>
    internal bool? AgentRecord(string token, string vaultKey)
    {
        lock (_gate)
        {
            return AgentReceipts.Recorded(token, vaultKey);
        }
    }

    /// <summary>At shutdown stop admission, record the remaining waits and give their lines, and the bridges collecting the results, one second.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closingAt ??= Stopwatch.GetTimestamp();
        }

        Lock();
        lock (_gate)
        {
            SayWritten();
        }

        AgentReceipts.Drain(_written.Task, WriteUnwritten);
    }

    /// <summary>Tries the lines still unwritten on the quit's own thread, since on a busy computer no other may come free within its second.</summary>
    /// <remarks>
    /// A pass has a tenth of a second whenever it begins. On a disk that stalls it stops between two lines once their time is over: an agent's
    /// goes back to its bridge, which would otherwise be told of a write under way and leave the line to the app, so agents' lines come first.
    /// </remarks>
    private void WriteUnwritten()
    {
        var began = Stopwatch.GetTimestamp();
        List<UnlockWait> unwritten;
        lock (_gate)
        {
            unwritten = [.. _waiting.Where(request => _ending.ContainsKey(request.Token))];
            unwritten.ForEach(request => Claim(request));
        }

        var agents = unwritten.Where(request => request.Kind == UnlockWaitKind.Agent).ToList();

        // An agent's time can end while a later line is tried, and this pass may be the last, so each is looked at once more at its end.
        Notify([
            .. agents.Select(request => Publish(request, tries: !IsOver(_handedBackAtClose))).OfType<UnlockWaitEnded>(),
            .. unwritten.Except(agents).Select(request => Publish(request, tries: !IsOver(AgentWaitReceipts.CloseGrace))).OfType<UnlockWaitEnded>(),
            .. agents.Where(_ => IsOver(_handedBackAtClose)).Select(request => Publish(request, tries: false)).OfType<UnlockWaitEnded>(),
        ]);

        bool IsOver(TimeSpan limit)
        {
            lock (_gate)
            {
                return Stopwatch.GetElapsedTime(began) >= WriteAgain && _closingAt is { } at && Stopwatch.GetElapsedTime(at) >= limit;
            }
        }
    }

    // Under the gate.
    private void SayWritten()
    {
        if (_closingAt is not null && _ending.Count == 0)
        {
            _written.TrySetResult();
        }
    }

    /// <summary>End outstanding waits when the app locks or quits, even if a refusal cannot be recorded.</summary>
    public void Lock() => End(_ => true, UnlockWaitEnd.Locked);

    private void ExpireDue()
    {
        var now = _clock.GetUtcNow();
        End(request => now >= request.Expires, UnlockWaitEnd.Expired);
    }

    /// <summary>Ends what expired without waiting for the log, for a caller that must not be held up.</summary>
    /// <param name="only">The one request a check is about, which can finish its reserved row ahead of a slow batch; null for every one.</param>
    private void EndDueElsewhere(Func<UnlockWait, bool>? only = null)
    {
        var now = _clock.GetUtcNow();
        EndElsewhere(request => now >= request.Expires, UnlockWaitEnd.Expired, only);
    }

    private void EndElsewhere(Func<UnlockWait, bool> which, UnlockWaitEnd end, Func<UnlockWait, bool>? only)
    {
        List<UnlockWait> unrecorded = [];
        lock (_gate)
        {
            List<UnlockWait> owed = [];
            foreach (var request in _waiting.Where(request => only is null || only(request)))
            {
                if (_ending.TryGetValue(request.Token, out var reserved) ? only is not null && !reserved.Claimed : which(request) && _ending.TryAdd(request.Token, new Ending(end)))
                {
                    (NeedsRecord(request, _ending[request.Token].Outcome) ? owed : unrecorded).Add(request);
                }
            }

            WriteElsewhere(owed);
        }

        Publish(unrecorded);
    }

    /// <summary>Claims reserved requests' writes and makes them on another thread; under the gate.</summary>
    private void WriteElsewhere(IReadOnlyList<UnlockWait> requests)
    {
        // The rows still hold their places until their results are published.
        var claimed = requests.Where(Claim).ToList();
        if (claimed.Count > 0)
        {
            _ = Task.Run(() => Notify([.. claimed.Select(request => Publish(request)).OfType<UnlockWaitEnded>()]));
        }
    }

    // Under the gate.
    private bool Claim(UnlockWait request)
    {
        if (!_ending.TryGetValue(request.Token, out var reserved) || reserved.Claimed)
        {
            return false;
        }

        reserved.Claimed = true;
        reserved.ClaimedAt = Stopwatch.GetTimestamp();
        return true;
    }

    private void End(Func<UnlockWait, bool> which, UnlockWaitEnd end)
    {
        List<UnlockWait> ending;
        lock (_gate)
        {
            ending = [.. _waiting.Where(request => !_ending.ContainsKey(request.Token) && which(request))];
            ending.ForEach(request => _ending.Add(request.Token, new Ending(end)));
        }

        Publish(ending);
    }

    // Each is claimed only when its turn comes, so a check can finish its own ahead of a slow one.
    private void Publish(List<UnlockWait> ending)
    {
        List<UnlockWaitEnded> finished = [];
        foreach (var request in ending)
        {
            lock (_gate)
            {
                if (!Claim(request))
                {
                    continue;
                }
            }

            if (Publish(request) is { } ended)
            {
                finished.Add(ended);
            }
        }

        Notify(finished);
    }

    /// <summary>Records a claimed request's end and lets it go, trying the log once.</summary>
    /// <param name="request">The request.</param>
    /// <param name="tries">False once a quit's time for the line is over, which gives it up without trying the log.</param>
    /// <returns>What to tell of it, or null when it was told already, another thread has it, or an agent's line is still owed, which tells it once written.</returns>
    private UnlockWaitEnded? Publish(UnlockWait request, bool tries = true)
    {
        Ending? ending;
        lock (_gate)
        {
            if (!_ending.TryGetValue(request.Token, out ending) || ending.Trying)
            {
                return null;
            }

            ending.Trying = true;
        }

        var busy = false;
        bool? recorded = NeedsRecord(request, ending.Outcome) ? tries && Record(request, ending.Outcome, ending.Owed, out busy) : null;
        lock (_gate)
        {
            ending.Trying = false;
            if (recorded is not false || GivesUp(request, ending, busy))
            {
                var ended = Finish(request, ending.Outcome, recorded);
                return ending.LetGo ? null : ended;
            }

            if (ending.Owed)
            {
                return null;
            }

            ending.Owed = true;
            ending.LetGo = request.Kind != UnlockWaitKind.Agent;
            _ = Task.Run(() => KeepWritingAsync(request));
            if (ending.LetGo)
            {
                return new UnlockWaitEnded(request, ending.Outcome);
            }

            AgentReceipts.Owes(request);
        }

        // Its row leaves the screen now, though its bridge hears the end only once the line is written.
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    /// <summary>Tries an owed line again until it is written or is given up.</summary>
    private async Task KeepWritingAsync(UnlockWait request)
    {
        bool owed;

        do
        {
            await Task.Delay(WriteAgain).ConfigureAwait(false);
            if (Publish(request) is { } ended)
            {
                Notify([ended]);
            }

            lock (_gate)
            {
                owed = _ending.ContainsKey(request.Token);
            }
        }
        while (owed);
    }

    /// <summary>Whether a line that could not be written now is left: to an agent's bridge while it still asks, or to nobody once a quit's grace is over.</summary>
    private bool GivesUp(UnlockWait request, Ending ending, bool busy)
    {
        lock (_gate)
        {
            var closing = _closingAt is { } at ? Stopwatch.GetElapsedTime(at) : TimeSpan.Zero;
            return _audit is null || (request.Kind == UnlockWaitKind.Agent
                ? closing >= _handedBackAtClose || (!busy && Stopwatch.GetElapsedTime(ending.ClaimedAt) <= _handedBack)
                : closing >= AgentWaitReceipts.CloseGrace);
        }
    }

    // Under the gate, once it isn't among those that wait.
    private void LeavePlaceOf(UnlockWait request)
    {
        if (!_waiting.Exists(request.IsRepeatOf))
        {
            _places.LeavePlace(request.IsConfirmed, request.Kind == UnlockWaitKind.Terminal);
        }
    }

    private UnlockWaitEnded Finish(UnlockWait request, UnlockWaitEnd outcome, bool? recorded)
    {
        // A reader must see the write result as soon as the row is gone.
        lock (_gate)
        {
            if (request.Kind == UnlockWaitKind.Agent && request.Reload is null)
            {
                AgentReceipts.Finished(request, recorded);
            }

            if (_waiting.Remove(request))
            {
                LeavePlaceOf(request);
            }

            _ending.Remove(request.Token);
            SayWritten();
            if (_expiries.Remove(request.Token, out var expiry))
            {
                expiry.Dispose();
            }

            if (outcome == UnlockWaitEnd.Unlocked)
            {
                _unlocked[request.Token] = (request.VaultKey, _clock.GetUtcNow() + UnlockedHeld);
            }
        }

        request.Reload?.TrySetResult(outcome);
        return new UnlockWaitEnded(request, outcome);
    }

    private void Notify(List<UnlockWaitEnded> finished)
    {
        finished.RemoveAll(result => result.Request.Reload is not null);

        foreach (var result in finished)
        {
            Ended?.Invoke(this, result);
        }

        if (finished.Count > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // For a completed mixed lookup the bridge already records the locked vault's refusal, and a vault's owner the request it held for a reload.
    private static bool NeedsRecord(UnlockWait request, UnlockWaitEnd end) =>
        request.Reload is null && (request.IsNotice ? end == UnlockWaitEnd.Cancelled : end is not (UnlockWaitEnd.Unlocked or UnlockWaitEnd.Released));

    private bool Record(UnlockWait request, UnlockWaitEnd end, bool again, out bool busy)
    {
        busy = false;
        var (method, why) = end switch
        {
            UnlockWaitEnd.Refused => (AuditMethod.Cancelled, "the person did not unlock keypaste for it"),
            UnlockWaitEnd.Locked => (AuditMethod.VaultLocked, "keypaste locked before it was unlocked for it"),
            UnlockWaitEnd.Withdrawn => (AuditMethod.Cancelled, "keypaste's reply holding it did not reach its requester"),
            UnlockWaitEnd.Cancelled => (AuditMethod.Cancelled, "the agent withdrew the request"),
            _ => (AuditMethod.TimedOut, "nobody unlocked keypaste for it in time"),
        };

        try
        {
            if (_audit?.Invoke() is not { } log)
            {
                return false;
            }

            var line = request.ForBrowser is { } browser
                ? RequestRecords.BrowserItem(browser.Identity, browser.Pairing, BrowserAct.Unlock, null, browser.Origin, AuditDecision.Denied, method, $"did not {browser.Purpose}: {why}", session: null, vault: null)
                : RequestRecords.Waited(request.Kind switch { UnlockWaitKind.Terminal => AuditActor.Terminal, UnlockWaitKind.Browser => AuditActor.Browser, _ => AuditActor.Agent }, request.Requester, request.Asked, request.VaultKey, method, why);

            return log.TryAppendNow(line with { Request = request.Request }, again, out busy);
        }
        catch (Exception)
        {
            // Whatever failed, such as a log closed as keypaste quit, the line is still owed.
            return false;
        }
    }

    internal static bool FixedEquals(string a, string b) =>
        a.Length == b.Length && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
