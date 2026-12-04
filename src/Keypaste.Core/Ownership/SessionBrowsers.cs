using System.Collections.Concurrent;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Ownership;

/// <summary>
/// This computer's browser pairings as one owner process serves them: the pairings file, the vaults unlocked in the process,
/// which vouch for them together and whose logins a page's list spans, and what the process remembers rather than writes: when
/// each pairing was last proven, the one pairing request it is asking about and how long a refused pairing holds the next one back.
/// </summary>
/// <remarks>
/// Only one request to pair is asked about at a time, and a refusal or no answer holds every request back for a minute, then two,
/// four and on up to an hour each time it happens again, starting from a minute once an hour passes without one, so a program
/// that keeps asking cannot keep a confirmation in front of the person (THREATS.md T-48).
/// </remarks>
/// <param name="file">This computer's pairings file.</param>
/// <param name="unlocked">The vaults unlocked in this process now, or null for an owner that holds one vault alone.</param>
/// <param name="locked">The names of the vaults open in this process and locked now, or null for an owner that holds one vault alone.</param>
public sealed class OwnerPairings(BrowserPairings file, Func<IReadOnlyList<PairingVault>>? unlocked = null, Func<IReadOnlyList<string>>? locked = null)
{
    /// <summary>How long the first refusal holds the next request to pair back.</summary>
    public static readonly TimeSpan FirstHoldBack = TimeSpan.FromMinutes(1);

    /// <summary>The longest a refusal holds the next request to pair back.</summary>
    public static readonly TimeSpan LongestHoldBack = TimeSpan.FromHours(1);

    /// <summary>How many saves, updates and drafts one pairing may propose on one site within <see cref="ProposalWindow"/> (THREATS.md T-68).</summary>
    /// <remarks>A person signing up or changing a password proposes one or two; five leaves room for a retyped form and stops a flood.</remarks>
    public const int ProposalsPerSite = 5;

    /// <summary>The window <see cref="ProposalsPerSite"/> counts in.</summary>
    public static readonly TimeSpan ProposalWindow = TimeSpan.FromMinutes(10);

    /// <summary>How many saves, updates and drafts one pairing may propose on all sites together within <see cref="PairingProposalWindow"/>.</summary>
    public const int ProposalsPerPairing = 30;

    /// <summary>The window <see cref="ProposalsPerPairing"/> counts in.</summary>
    public static readonly TimeSpan PairingProposalWindow = TimeSpan.FromHours(1);

    /// <summary>How many passwords one pairing may have generated within <see cref="ProposalWindow"/>, so a flood cannot push the person's own out of the generator history.</summary>
    public const int GenerationsPerPairing = 20;

    /// <summary>How long a generated password may still become a draft login, and a save or update still be undone, from the page it was made on.</summary>
    public static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(30);

    private readonly Dictionary<string, List<(string Origin, DateTimeOffset At)>> _proposals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<DateTimeOffset>> _generations = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Pairing, string Origin), List<(string Id, string Vault, DateTimeOffset At)>> _generated = [];
    private readonly Dictionary<(string Pairing, string Origin), BrowserLastWrite> _lastWrites = [];

    private readonly ConcurrentDictionary<string, DateTimeOffset> _uses = new(StringComparer.Ordinal);
    private readonly Func<IReadOnlyList<PairingVault>> _unlocked = unlocked ?? (() => []);
    private readonly Func<IReadOnlyList<string>> _locked = locked ?? (() => []);
    private readonly List<SessionBrowsers> _serving = [];
    private readonly Lock _gate = new();
    private bool _asking;
    private int _refusals;
    private DateTimeOffset _refusedAt;

    /// <summary>Raised, on whichever thread made it, once a pairing is made or removed.</summary>
    public event EventHandler? Changed;

    /// <summary>This computer's pairings file.</summary>
    public BrowserPairings File { get; } = file ?? throw new ArgumentNullException(nameof(file));

    /// <summary>
    /// Brings keypaste forward for what the person pressed in a page's list, on whichever thread asked: what was pressed, the
    /// vault the list named, a locked one for an unlock or the site's for a new login, and what a new login starts with;
    /// null in an owner with no window, which refuses it.
    /// </summary>
    public Action<BrowserShow, string, NewLoginPage>? Show { get; set; }

    /// <summary>When the pairing was last paired or checked here, or null when it has not been since this process started.</summary>
    /// <param name="pairing">The pairing's name.</param>
    /// <returns>The time, or null.</returns>
    public DateTimeOffset? LastUse(string pairing) => _uses.TryGetValue(pairing, out var at) ? at : null;

    /// <summary>The vaults unlocked in this process now.</summary>
    internal IReadOnlyList<PairingVault> Unlocked() => _unlocked();

    /// <summary>The names of the vaults open in this process and locked now.</summary>
    internal IReadOnlyList<string> Locked() => _locked();

    /// <summary>Each unlock's browsers serving now, in the order they started.</summary>
    internal IReadOnlyList<SessionBrowsers> Serving()
    {
        lock (_gate)
        {
            return [.. _serving];
        }
    }

    /// <summary>Serves one unlock's browsers until its lifetime ends, so a page's list spans its vault.</summary>
    internal void Serve(SessionBrowsers browsers, CancellationToken ended)
    {
        lock (_gate)
        {
            _serving.Add(browsers);
        }

        ended.Register(() =>
        {
            lock (_gate)
            {
                _serving.Remove(browsers);
            }
        });
    }

    internal void Used(string pairing, DateTimeOffset at) => _uses[pairing] = at;

    internal void Forget(string pairing) => _uses.TryRemove(pairing, out _);

    internal void Change() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Takes the one pairing request asked about at a time, or says how long a refusal still holds requests back.</summary>
    /// <param name="now">The time now.</param>
    /// <param name="holdBack">How long a refusal still holds requests back, or zero when another request holds the turn.</param>
    /// <returns>Whether this request has the turn, which <see cref="EndTurn"/> gives back.</returns>
    internal bool TryTakeTurn(DateTimeOffset now, out TimeSpan holdBack)
    {
        lock (_gate)
        {
            holdBack = _refusals == 0 ? TimeSpan.Zero : _refusedAt + HoldBack(_refusals) - now;

            if (holdBack > TimeSpan.Zero)
            {
                return false;
            }

            holdBack = TimeSpan.Zero;

            if (_asking)
            {
                return false;
            }

            _asking = true;
            return true;
        }
    }

    internal void EndTurn()
    {
        lock (_gate)
        {
            _asking = false;
        }
    }

    /// <summary>Counts a refusal or a confirmation nobody answered, which holds the next request back.</summary>
    internal void Refused(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_refusals > 0 && now - (_refusedAt + HoldBack(_refusals)) >= LongestHoldBack)
            {
                _refusals = 0;
            }

            _refusals++;
            _refusedAt = now;
        }
    }

    /// <summary>Forgets the refusals once a pairing is made.</summary>
    internal void Paired()
    {
        lock (_gate)
        {
            _refusals = 0;
        }
    }

    /// <summary>Counts a save, update or draft one pairing proposes on a site, or says it is one too many.</summary>
    /// <param name="pairing">The pairing's name.</param>
    /// <param name="origin">The page's origin.</param>
    /// <param name="now">The time now.</param>
    /// <returns>Whether it is within <see cref="ProposalsPerSite"/> and <see cref="ProposalsPerPairing"/>, and was counted.</returns>
    internal bool TryPropose(string pairing, string origin, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_proposals.TryGetValue(pairing, out var made))
            {
                _proposals[pairing] = made = [];
            }

            made.RemoveAll(proposal => now - proposal.At >= PairingProposalWindow);

            if (made.Count >= ProposalsPerPairing
                || made.Count(proposal => proposal.Origin == origin && now - proposal.At < ProposalWindow) >= ProposalsPerSite)
            {
                return false;
            }

            made.Add((origin, now));
            return true;
        }
    }

    /// <summary>Counts a password one pairing has generated, or says it is one too many.</summary>
    /// <param name="pairing">The pairing's name.</param>
    /// <param name="now">The time now.</param>
    /// <returns>Whether it is within <see cref="GenerationsPerPairing"/>, and was counted.</returns>
    internal bool TryGenerate(string pairing, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_generations.TryGetValue(pairing, out var made))
            {
                _generations[pairing] = made = [];
            }

            made.RemoveAll(at => now - at >= ProposalWindow);

            if (made.Count >= GenerationsPerPairing)
            {
                return false;
            }

            made.Add(now);
            return true;
        }
    }

    /// <summary>Remembers a password generated for a pairing on a page, kept in a vault's generator history, so a draft names it rather than sending it back.</summary>
    internal void Generated(string pairing, string origin, string id, string vault, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_generated.TryGetValue((pairing, origin), out var made))
            {
                _generated[(pairing, origin)] = made = [];
            }

            made.RemoveAll(generated => now - generated.At >= RecentWindow);
            made.Add((id, vault, now));
        }
    }

    /// <summary>The vault holding a password generated for this pairing on this page within <see cref="RecentWindow"/>, or null.</summary>
    internal string? GeneratedIn(string pairing, string origin, string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            return _generated.TryGetValue((pairing, origin), out var made)
                && made.FirstOrDefault(generated => generated.Id == id && now - generated.At < RecentWindow) is { Vault: { } vault }
                    ? vault
                    : null;
        }
    }

    /// <summary>Remembers the last save or update a pairing made on a page, which its undo takes back.</summary>
    internal void Wrote(string pairing, string origin, BrowserLastWrite write)
    {
        lock (_gate)
        {
            _lastWrites[(pairing, origin)] = write;
        }
    }

    /// <summary>Takes the last save or update a pairing made on a page within <see cref="RecentWindow"/>, when it wrote that login, so it is undone once.</summary>
    internal BrowserLastWrite? TakeLastWrite(string pairing, string origin, string uuid, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_lastWrites.TryGetValue((pairing, origin), out var write)
                || now - write.At >= RecentWindow
                || (uuid.Length > 0 && !string.Equals(write.Uuid, uuid, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            _lastWrites.Remove((pairing, origin));
            return write;
        }
    }

    private static TimeSpan HoldBack(int refusals) =>
        refusals > 7 ? LongestHoldBack : TimeSpan.FromTicks(Math.Min(FirstHoldBack.Ticks << (refusals - 1), LongestHoldBack.Ticks));
}

/// <summary>The last save or update a pairing made on a page, which its undo takes back.</summary>
/// <param name="Uuid">The login written, as the vault prints its UUID.</param>
/// <param name="Vault">The identity key of the vault holding it.</param>
/// <param name="Created">Whether the write made the login, which an undo moves to Trash; otherwise an undo puts back the revision before it.</param>
/// <param name="At">When it was written.</param>
/// <param name="Modified">The login's last change as the write left it, which an undo finds again or refuses.</param>
/// <param name="Revisions">How many revisions its history held as the write left it.</param>
internal sealed record BrowserLastWrite(string Uuid, string Vault, bool Created, DateTimeOffset At, DateTimeOffset? Modified, int? Revisions);

/// <summary>A pairing as Settings lists it.</summary>
/// <param name="Pairing">What this computer records.</param>
/// <param name="LastUsed">When it was last paired or checked since this process started, or null.</param>
public sealed record PairingRow(BrowserPairing Pairing, DateTimeOffset? LastUsed);

/// <summary>What removing a pairing came to.</summary>
/// <param name="Removed">Whether this computer no longer holds it.</param>
/// <param name="Reason">keypaste's own words when it was not removed, otherwise empty.</param>
public sealed record PairingRemoval(bool Removed, string Reason);

/// <summary>
/// Pairs a browser with this computer once the person confirms the code it shows, for every vault unlocked in this owner
/// process, and checks the pairings the extension presents (THREATS.md T-48, T-50).
/// </summary>
/// <remarks>
/// <para>
/// A request to pair puts a confirmation in front of the person straight away, naming the build the browser named and the six
/// digits <see cref="PairingCode"/> derives from the extension's key, which the extension shows too; only one is asked about at
/// a time, and a refusal holds the next back (<see cref="OwnerPairings"/>). The confirmation goes through the owner's own gate,
/// its allow disarmed for a second.
/// </para>
/// <para>
/// A pairing counts while an unlocked vault vouches for it in this computer's pairings file (<see cref="BrowserPairings"/>).
/// Each pairing granted or denied, each check refused and each removal is recorded on a browser line naming the build and the
/// pairing and never a key; a check that proves its pairing and the database hash release nothing and are not.
/// </para>
/// <para>
/// A page's list carries the names of its logins in every vault unlocked in this process and never a password; a pick then
/// releases that one login at once, since the person chose it in keypaste's list (THREATS.md T-59). Each list that names a
/// login and each release is recorded with the page's origin before the reply.
/// </para>
/// </remarks>
public sealed class SessionBrowsers : IBrowserRequests
{
    private readonly VaultIdentity _vault;
    private readonly SessionLifetime _lifetime;
    private readonly ApprovalGate _gate;
    private readonly Func<SessionLifetime, Vault?> _unlockedFor;
    private readonly Func<SessionLifetime, Func<Vault, bool>, AgentSave> _write;
    private readonly RequestRecorder _recorder;
    private readonly OwnerPairings _pairings;
    private readonly TimeProvider _clock;
    private readonly Action<string>? _narrate;

    /// <summary>Builds the pairing of one unlock.</summary>
    /// <param name="vault">The vault this owner holds.</param>
    /// <param name="lifetime">The unlock this pairs for.</param>
    /// <param name="gate">Where the person is asked, under the same slot and window as agents.</param>
    /// <param name="unlockedFor">The vault while a lifetime is live, otherwise null.</param>
    /// <param name="write">Runs an edit on the lifetime's vault and saves it under the owner's claim.</param>
    /// <param name="audit">Opens the owner's log, as the authority's does.</param>
    /// <param name="pairings">This computer's pairings, as this owner process serves them.</param>
    /// <param name="clock">What time it is.</param>
    /// <param name="narrate">Where the owner says what it decided, or null.</param>
    internal SessionBrowsers(
        VaultIdentity vault,
        SessionLifetime lifetime,
        ApprovalGate gate,
        Func<SessionLifetime, Vault?> unlockedFor,
        Func<SessionLifetime, Func<Vault, bool>, AgentSave> write,
        Func<AuditLog?> audit,
        OwnerPairings pairings,
        TimeProvider clock,
        Action<string>? narrate)
    {
        _vault = vault;
        _lifetime = lifetime;
        _gate = gate;
        _unlockedFor = unlockedFor;
        _write = write;
        _recorder = new RequestRecorder(audit);
        _pairings = pairings;
        _clock = clock;
        _narrate = narrate;
        pairings.Serve(this, lifetime.Ended);
    }

    /// <summary>The most logins one list names.</summary>
    public const int MaximumNames = 50;

    /// <summary>The vault's name as a page's list shows it while several vaults are open.</summary>
    private string VaultName => Path.GetFileNameWithoutExtension(_vault.Path);

    /// <summary>Raised, on whichever thread removed it, once a pairing is removed, naming it.</summary>
    public event EventHandler<string>? Removed;

    /// <summary>The pairings any unlocked vault vouches for, with when each was last proven here.</summary>
    /// <returns>The rows, by name; none while locked.</returns>
    public IReadOnlyList<PairingRow> List()
    {
        try
        {
            return _unlockedFor(_lifetime) is { } vault
                ? [.. _pairings.File.List(Vouching(vault)).Select(pairing => new PairingRow(pairing, _pairings.LastUse(pairing.Id)))]
                : [];
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return [];
        }
    }

    /// <summary>Removes a pairing for the person, for every vault, recording it, so the extension holding it is refused from its next check.</summary>
    /// <param name="id">The pairing's name.</param>
    /// <returns>Whether it was removed, and why not.</returns>
    public PairingRemoval Remove(string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        if (!_lifetime.IsLive || _unlockedFor(_lifetime) is not { } vault)
        {
            return new PairingRemoval(false, "the vault is locked");
        }

        if (!_pairings.File.TryRemove(Sealing(vault), id, out var removed, out var problem))
        {
            return new PairingRemoval(false, problem);
        }

        _pairings.Forget(id);
        Record(removed.Identity, id, BrowserAct.Remove, AuditDecision.Granted, AuditMethod.Removed, "the person removed the pairing in keypaste");
        _narrate?.Invoke($"removed the pairing {id}");
        Removed?.Invoke(this, id);
        _pairings.Change();
        return new PairingRemoval(true, string.Empty);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The SHA-256 of <c>keypaste</c>, a line feed and this home's identity, so the extension keeps one pairing for this
    /// computer whichever vaults are open, filed apart from KeePassXC's.
    /// </remarks>
    public string? DatabaseHash() =>
        _unlockedFor(_lifetime) is not null && _pairings.File.HomeId() is { } home ? HashOf(home) : null;

    /// <summary>The database hash keypaste answers for a home of this identity.</summary>
    /// <param name="home">The home's identity, as the pairings file keeps it.</param>
    /// <returns>The hash in lowercase hex.</returns>
    public static string HashOf(string home)
    {
        ArgumentNullException.ThrowIfNull(home);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("keypaste\n" + home)));
    }

    /// <inheritdoc/>
    public async ValueTask<BrowserReply> PairAsync(BrowserPairRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        var waiting = _lifetime.Waiting;

        if (_unlockedFor(_lifetime) is not { } vault)
        {
            return new BrowserReply(BrowserOutcome.Locked, "the vault is locked");
        }

        if (!_recorder.Opens)
        {
            return new BrowserReply(BrowserOutcome.Refused, RequestRecorder.Unopened);
        }

        if (PairingCode.Of(request.IdentificationKey) is not { } code)
        {
            Record(browser, null, BrowserAct.Pair, AuditDecision.Denied, AuditMethod.InvalidRequest, "the extension's key is not a public key");
            return new BrowserReply(BrowserOutcome.Refused, "the extension's key is not a public key");
        }

        // Neither refusal is recorded or asked about, so a program asking again and again writes no line for each request.
        if (!_pairings.TryTakeTurn(_clock.GetUtcNow(), out var holdBack))
        {
            return new BrowserReply(BrowserOutcome.Refused, holdBack > TimeSpan.Zero
                ? $"a request to pair was refused or went unanswered a moment ago; connect again in {ApprovalLimits.Describe((int)Math.Ceiling(holdBack.TotalSeconds))}"
                : "keypaste is already asking about another browser's pairing; answer it, then connect again");
        }

        try
        {
            List<string> taken;

            try
            {
                taken = [.. _pairings.File.List(Vouching(vault)).Select(pairing => pairing.Id)];
            }
            catch (ObjectDisposedException)
            {
                return new BrowserReply(BrowserOutcome.Locked, "the vault is locked");
            }

            var prompt = new PairingPrompt
            {
                Identity = browser,
                Code = code,
                SuggestedName = PairingNames.Suggested(browser, Environment.MachineName, taken),
                TakenNames = taken,
            };

            var answer = await _gate.AskAsync(prompt, cancellationToken).ConfigureAwait(false);

            if (!_lifetime.IsLive || waiting.IsCancellationRequested)
            {
                var withdrawn = _lifetime.IsLive ? $"{_lifetime.WithdrawnBecause} before the pairing was saved" : "the vault was locked before the pairing was saved";
                Record(browser, null, BrowserAct.Pair, AuditDecision.Denied, _lifetime.IsLive ? AuditMethod.VaultChanged : AuditMethod.VaultLocked, withdrawn);
                return new BrowserReply(_lifetime.IsLive ? BrowserOutcome.Refused : BrowserOutcome.Locked, withdrawn);
            }

            if (answer is not { Answer: ApprovalAnswer.ApprovedOnce, Name: { } name })
            {
                if (answer.Answer is ApprovalAnswer.Denied or ApprovalAnswer.TimedOut)
                {
                    _pairings.Refused(_clock.GetUtcNow());
                }

                var why = answer.Answer switch
                {
                    ApprovalAnswer.Denied => "a person refused to pair this browser",
                    ApprovalAnswer.TimedOut => "nobody answered inside the window",
                    ApprovalAnswer.Busy => "another prompt is waiting for an answer; connect again once it is answered",
                    ApprovalAnswer.Cancelled => "the request was withdrawn before anybody answered",
                    _ => "the confirmation could not be shown, so nobody was asked",
                };

                Record(browser, null, BrowserAct.Pair, AuditDecision.Denied, answer.Answer.ToAuditMethod(), why);
                _narrate?.Invoke($"did not pair {browser.Described}: {why}");
                return new BrowserReply(BrowserOutcome.Refused, why);
            }

            if (!_lifetime.TryCommitAfter(waiting) || _unlockedFor(_lifetime) is not { } open)
            {
                Record(browser, name, BrowserAct.Pair, AuditDecision.Denied, AuditMethod.VaultLocked, "the vault was locked before the pairing was saved");
                return new BrowserReply(BrowserOutcome.Locked, "the vault was locked before the pairing was saved");
            }

            var now = _clock.GetUtcNow();

            if (!_pairings.File.TryAdd(Sealing(open), name, browser, request.IdentificationKey, now, out var problem))
            {
                var why = $"a person allowed it, and then: {problem}";
                Record(browser, name, BrowserAct.Pair, AuditDecision.Denied, AuditMethod.Failed, why);
                return new BrowserReply(BrowserOutcome.Refused, why);
            }

            _pairings.Paired();
            _pairings.Used(name, now);
            Record(browser, name, BrowserAct.Pair, AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it, and this computer holds the pairing");
            _narrate?.Invoke($"paired {browser.Described} as {name}");
            _pairings.Change();
            return new BrowserReply(BrowserOutcome.Done, string.Empty) { Pairing = name };
        }
        finally
        {
            _pairings.EndTurn();
        }
    }

    /// <inheritdoc/>
    /// <remarks>A pairing proven is sealed under each unlocked vault that did not vouch for it yet, so it holds in each after the others lock.</remarks>
    public ValueTask<BrowserReply> CheckAsync(BrowserCheckRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        var proof = Prove(request.Pairing, request.IdentificationKey, browser);

        if (proof.Pairing is { } pairing)
        {
            Adopt(pairing);
        }

        return ValueTask.FromResult(proof.Pairing is not null
            ? new BrowserReply(BrowserOutcome.Done, string.Empty) { Pairing = request.Pairing }
            : new BrowserReply(proof.Outcome, proof.Reason));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The list spans every vault unlocked in this process and names the open vaults that are locked. A list that names a login
    /// is recorded as one line before the reply; one that matches nothing writes none.
    /// </remarks>
    public ValueTask<BrowserListReply> ListAsync(BrowserListRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        return ValueTask.FromResult(List(request, browser));
    }

    private BrowserListReply List(BrowserListRequest request, BrowserIdentity browser)
    {
        if (_unlockedFor(_lifetime) is null)
        {
            return new BrowserListReply(BrowserOutcome.Locked, "the vault is locked");
        }

        if (!_recorder.Opens)
        {
            return new BrowserListReply(BrowserOutcome.Refused, RequestRecorder.Unopened);
        }

        var proof = Prove(request.Pairing, request.IdentificationKey, browser);

        if (proof.Pairing is not { } pairing)
        {
            return new BrowserListReply(proof.Outcome, proof.Reason);
        }

        var locked = _pairings.Locked();

        if (!LoginLookup.TryRead(request.Url, request.SubmitUrl, httpAuthentication: false, out var lookup, out _))
        {
            return new BrowserListReply(BrowserOutcome.Done, string.Empty) { LockedVaults = locked };
        }

        var serving = Serving();
        var named = serving.Count + locked.Count > 1;
        List<BrowserLoginName> names = [.. serving.SelectMany(vault => vault.Names(lookup, named)).Take(MaximumNames)];
        var reply = new BrowserListReply(BrowserOutcome.Done, string.Empty)
        {
            Site = lookup.Page.Host,
            Names = names,
            LockedVaults = locked,
            Warning = Warning(lookup),
        };

        if (names.Count == 0)
        {
            return reply;
        }

        var origin = lookup.Page.ToString();
        var line = RequestRecords.Browser(browser, pairing.Id, BrowserAct.List, AuditDecision.Granted, AuditMethod.Exposure, $"listed {names.Count} login(s) by name, no password, on {origin}", _lifetime.Id, _vault.Key);
        return _recorder.Recorded(reply, line);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The vault holding the item fills it at once, read again by its UUID through the page's matching rules, and records the
    /// fill with the page's origin before the reply (SECURITY.md law 3).
    /// </remarks>
    public ValueTask<BrowserFillReply> ReleaseAsync(BrowserReleaseRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        return ValueTask.FromResult(Release(request, browser));
    }

    private BrowserFillReply Release(BrowserReleaseRequest request, BrowserIdentity browser)
    {
        if (_unlockedFor(_lifetime) is null)
        {
            return new BrowserFillReply(BrowserOutcome.Locked, "the vault is locked");
        }

        if (!_recorder.Opens)
        {
            return new BrowserFillReply(BrowserOutcome.Refused, RequestRecorder.Unopened);
        }

        var proof = Prove(request.Pairing, request.IdentificationKey, browser);

        if (proof.Pairing is not { } pairing)
        {
            return new BrowserFillReply(proof.Outcome, proof.Reason);
        }

        if (!LoginLookup.TryRead(request.Url, request.SubmitUrl, httpAuthentication: false, out var lookup, out _))
        {
            return new BrowserFillReply(BrowserOutcome.Refused, "keypaste fills no login on this page");
        }

        foreach (var vault in Serving())
        {
            var waiting = vault._lifetime.Waiting;

            if (vault.Holds(lookup, request.Uuid, out var read))
            {
                return vault.ReleaseOwn(lookup, read, request, pairing, browser, waiting);
            }
        }

        return Refuse(browser, pairing.Id, AuditMethod.OutOfScope, "no open vault holds that login for this page", lookup.Page.ToString());
    }

    /// <inheritdoc/>
    /// <remarks>Releases nothing and is not recorded; an owner with no window refuses it.</remarks>
    public ValueTask<BrowserReply> ShowAsync(BrowserShowRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_pairings.Show is not { } show)
        {
            return ValueTask.FromResult(new BrowserReply(BrowserOutcome.Refused, "this keypaste has no window to show"));
        }

        show(
            request.What,
            request.What == BrowserShow.Open ? string.Empty : request.VaultName,
            request.What == BrowserShow.NewLogin ? NewLoginPage.Of(request.Url) : NewLoginPage.None);
        return ValueTask.FromResult(new BrowserReply(BrowserOutcome.Done, string.Empty));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The recipe comes from <see cref="PagePasswordRules"/>. The password is kept in this vault's generator history, and that
    /// write recorded with the page's origin, before it leaves; one whose line or save fails is not sent (THREATS.md T-71).
    /// A pairing may have <see cref="OwnerPairings.GenerationsPerPairing"/> generated in <see cref="OwnerPairings.ProposalWindow"/>;
    /// a request past it is refused unrecorded, so a flood writes no line for each.
    /// </remarks>
    public ValueTask<BrowserGenerateReply> GenerateAsync(BrowserGenerateRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        return ValueTask.FromResult(Generate(request, browser));
    }

    private BrowserGenerateReply Generate(BrowserGenerateRequest request, BrowserIdentity browser)
    {
        if (!TryAdmit(request.Pairing, request.IdentificationKey, browser, out var pairing, out var outcome, out var reason))
        {
            return new BrowserGenerateReply(outcome, reason);
        }

        if (!LoginLookup.TryRead(request.Url, null, httpAuthentication: false, out var lookup, out _))
        {
            return new BrowserGenerateReply(BrowserOutcome.Refused, "keypaste generates no password for this page");
        }

        var origin = lookup.Page.ToString();

        if (!_pairings.TryGenerate(pairing.Id, _clock.GetUtcNow()))
        {
            return new BrowserGenerateReply(BrowserOutcome.Refused, $"this browser asked for too many passwords; ask again in {Minutes(OwnerPairings.ProposalWindow)}");
        }

        if (!PagePasswordRules.TryRecipe(lookup.Page.Host, request.PasswordRules, request.MinLength, request.MaxLength, request.Pattern, out var recipe, out var source, out var error))
        {
            _recorder.Recorded(ItemLine(browser, pairing.Id, BrowserAct.Generate, null, origin, AuditDecision.Denied, AuditMethod.InvalidRequest, $"no password meets {error}"));
            return new BrowserGenerateReply(BrowserOutcome.Refused, $"no password meets {error}");
        }

        using var value = new SecretBuffer();
        PasswordGenerator.Append(recipe, value);
        string? kept = null;

        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open =>
            {
                kept = open.KeepGeneratedForBrowser(value, pairing.Id);
                return true;
            },
            () => _recorder.Recorded(ItemLine(browser, pairing.Id, BrowserAct.Generate, null, origin, AuditDecision.Granted, AuditMethod.Answered, $"generated a password from {source}, kept in the generator history")));

        if (!written.Made || kept is null)
        {
            return new BrowserGenerateReply(BrowserOutcome.Refused, written.Unrecorded ? LoggedWrite.Unrecorded : $"the generator history was not saved: {written.Saved.Reason}");
        }

        _pairings.Generated(pairing.Id, origin, kept, _vault.Key, _clock.GetUtcNow());
        _narrate?.Invoke($"generated a password on {origin} for {pairing.Id}");
        return new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Password = new string(value.Value), Generated = kept };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// The site is the tab's alone (THREATS.md T-59): a new login is titled with its registrable domain and keeps its origin as its
    /// website. Save makes a new login in the folder named, or the vault's top, or makes the site's draft the login; Update
    /// replaces the password of the one login matching the page, and is refused when several do, which Choose puts to the person
    /// in keypaste's own window (<see cref="LoginChoicePrompt"/>); Draft keeps a password generated for this pairing on this page as
    /// a draft login; Discard removes the site's draft for good; Undo takes back the last save or update, a new login to Trash and
    /// an update to the revision before it (T-68, T-71).
    /// </para>
    /// <para>
    /// Every write is recorded with the page's origin before the vault is saved, and one whose line cannot be written is not made.
    /// A pairing proposes at most <see cref="OwnerPairings.ProposalsPerSite"/> saves, updates and drafts on one site in
    /// <see cref="OwnerPairings.ProposalWindow"/>, and <see cref="OwnerPairings.ProposalsPerPairing"/> in all in an hour.
    /// </para>
    /// </remarks>
    public async ValueTask<BrowserSaveReply> SaveAsync(BrowserSaveRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        if (!TryAdmit(request.Pairing, request.IdentificationKey, browser, out var pairing, out var outcome, out var reason))
        {
            return new BrowserSaveReply(outcome, reason);
        }

        if (!LoginLookup.TryRead(request.Url, request.SubmitUrl, httpAuthentication: false, out var lookup, out _))
        {
            return new BrowserSaveReply(BrowserOutcome.Refused, "keypaste saves no login for this page");
        }

        var origin = lookup.Page.ToString();

        if (request.Write is BrowserWrite.Save or BrowserWrite.Update or BrowserWrite.Choose
            && (request.Password.Length is 0 or > _longestValue || request.Username.Length > _longestValue))
        {
            return new BrowserSaveReply(BrowserOutcome.Refused, "a login needs a password, and a username and password of at most 4096 characters");
        }

        if (request.Write is BrowserWrite.Save or BrowserWrite.Update or BrowserWrite.Choose or BrowserWrite.Draft
            && !_pairings.TryPropose(pairing.Id, origin, _clock.GetUtcNow()))
        {
            return new BrowserSaveReply(BrowserOutcome.Refused, $"this browser proposed too many logins; try again in {Minutes(OwnerPairings.ProposalWindow)}");
        }

        var page = new BrowserPage(lookup, origin, NewLoginPage.Of(request.Url), pairing, browser);

        return request.Write switch
        {
            BrowserWrite.Save => SaveNew(page, request, AuditMethod.Answered),
            BrowserWrite.Update => UpdateTheOne(page, request),
            BrowserWrite.Choose => await ChooseAsync(page, request, cancellationToken).ConfigureAwait(false),
            BrowserWrite.Draft => Draft(page, request),
            BrowserWrite.Discard => Discard(page, request),
            _ => Undo(page, request),
        };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The vault holding the item reads its one-time code at once, the item matching the page by the same rules as a fill, and
    /// records the release with the page's origin before the reply; the reply carries the code and nothing else (THREATS.md T-60).
    /// </remarks>
    public ValueTask<BrowserCodeReply> CodeAsync(BrowserCodeRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        return ValueTask.FromResult(Code(request, browser));
    }

    private BrowserCodeReply Code(BrowserCodeRequest request, BrowserIdentity browser)
    {
        if (!TryAdmit(request.Pairing, request.IdentificationKey, browser, out var pairing, out var outcome, out var reason))
        {
            return new BrowserCodeReply(outcome, reason);
        }

        if (!LoginLookup.TryRead(request.Url, request.SubmitUrl, httpAuthentication: false, out var lookup, out _))
        {
            return new BrowserCodeReply(BrowserOutcome.Refused, "keypaste fills no code on this page");
        }

        var origin = lookup.Page.ToString();

        foreach (var vault in Serving())
        {
            var waiting = vault._lifetime.Waiting;

            if (vault.Holds(lookup, request.Uuid, out var read))
            {
                return vault.CodeOwn(read, request.Uuid, origin, pairing, browser, waiting);
            }
        }

        return RefuseCode(browser, pairing.Id, AuditMethod.OutOfScope, "no open vault holds that login for this page", origin, null);
    }

    private BrowserCodeReply CodeOwn(
        (IReadOnlyList<BrowserItem> Candidates, IReadOnlyList<RefusedMatch> Refused) read,
        string uuid,
        string origin,
        BrowserPairing pairing,
        BrowserIdentity browser,
        CancellationToken waiting)
    {
        if (read.Candidates.FirstOrDefault(candidate => IsItem(candidate, uuid)) is not { } item)
        {
            return read.Refused.FirstOrDefault(refused => IsItem(refused.Item, uuid)) is { } kept
                ? RefuseCode(browser, pairing.Id, AuditMethod.Blocked, kept.Reason, origin, kept.Item.Name)
                : RefuseCode(browser, pairing.Id, AuditMethod.OutOfScope, "the item does not match this page", origin, null);
        }

        if (_unlockedFor(_lifetime) is not { } vault)
        {
            return new BrowserCodeReply(BrowserOutcome.Locked, "the vault is locked");
        }

        string code;

        try
        {
            using var spec = vault.ReadTotp(item.Name, out var refusal);

            if (spec is null)
            {
                return RefuseCode(browser, pairing.Id, AuditMethod.Unfillable, refusal ?? "the login has no one-time code", origin, item.Name);
            }

            code = spec.Code(_clock).Value;
        }
        catch (VaultException failure)
        {
            return RefuseCode(browser, pairing.Id, AuditMethod.Failed, failure.Message, origin, item.Name);
        }

        if (!_lifetime.TryCommitAfter(waiting))
        {
            return new BrowserCodeReply(BrowserOutcome.Locked, "the vault was locked before the code was filled");
        }

        if (!_recorder.Recorded(ItemLine(browser, pairing.Id, BrowserAct.Code, item.Name, origin, AuditDecision.Granted, AuditMethod.Picked, "filled the one-time code of the login the person picked in the page's list")))
        {
            return new BrowserCodeReply(BrowserOutcome.Refused, LoggedWrite.Unrecorded.Replace("changed", "filled", StringComparison.Ordinal));
        }

        _pairings.Used(pairing.Id, _clock.GetUtcNow());
        _narrate?.Invoke($"filled a one-time code on {origin} for {pairing.Id}");
        return new BrowserCodeReply(BrowserOutcome.Done, string.Empty) { Code = code };
    }

    private BrowserCodeReply RefuseCode(BrowserIdentity browser, string pairing, AuditMethod method, string reason, string origin, EntryName? item)
    {
        _recorder.Recorded(ItemLine(browser, pairing, BrowserAct.Code, item, origin, AuditDecision.Denied, method, reason));
        return new BrowserCodeReply(BrowserOutcome.Refused, reason);
    }

    /// <summary>The longest username or password a browser's write carries, so a page cannot fill the vault with one field.</summary>
    private const int _longestValue = 4096;

    /// <summary>What every write of a browser's names: the page, the new login it would start as, and who asked.</summary>
    private sealed record BrowserPage(LoginLookup Lookup, string Origin, NewLoginPage NewLogin, BrowserPairing Pairing, BrowserIdentity Browser);

    /// <summary>Saves a new login for the tab's site in this vault, or makes the site's draft here the login.</summary>
    private BrowserSaveReply SaveNew(BrowserPage page, BrowserSaveRequest request, AuditMethod method)
    {
        if (_unlockedFor(_lifetime) is not { } vault)
        {
            return new BrowserSaveReply(BrowserOutcome.Locked, "the vault is locked");
        }

        var folder = request.Folder.Trim();

        if (folder.Length > 0 && (ReservedGroups.IsReserved(folder) || !vault.ReadGroupPaths().Contains(folder, StringComparer.Ordinal)))
        {
            return RefuseWrite(page, BrowserAct.Save, AuditMethod.InvalidRequest, $"the vault has no folder named {EntryNameSanitizer.Sanitize(folder).Text}", null);
        }

        if (DraftOf(page) is { } draft)
        {
            return Rewrite(page, draft, request.Username, request.Password, BrowserAct.Save, method, clearDraft: true, "made the site's draft login a saved login");
        }

        EntryName? added = null;
        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open =>
            {
                added = open.AddBrowserLogin(
                    new VaultEntry { GroupPath = folder, Title = page.NewLogin.Title, Username = request.Username, Password = request.Password, Url = page.NewLogin.Website },
                    draft: false);
                return true;
            },
            () => _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, BrowserAct.Save, added, page.Origin, AuditDecision.Granted, method, Answered(method, "saved a new login"))));

        return Written(page, written, added, BrowserAct.Save, BrowserWritten.Saved, created: true);
    }

    /// <summary>Updates the one login matching the page, which the bar named; refused when it is not the only one, or not that one.</summary>
    private BrowserSaveReply UpdateTheOne(BrowserPage page, BrowserSaveRequest request)
    {
        var matching = Matching(page.Lookup);

        if (matching.Count != 1)
        {
            var why = matching.Count == 0
                ? "no saved login matches this page; save it as a new login"
                : $"{matching.Count} saved logins match this page; choose which in keypaste";
            return RefuseWrite(page, BrowserAct.Update, AuditMethod.OutOfScope, why, null);
        }

        var (owner, item) = matching[0];

        return IsItem(item, request.Uuid)
            ? owner.Rewrite(page, item.Name, username: null, request.Password, BrowserAct.Update, AuditMethod.Answered, clearDraft: false, "updated the login's password, the old one kept in its history")
            : RefuseWrite(page, BrowserAct.Update, AuditMethod.OutOfScope, "the login named is not the one that matches this page", null);
    }

    /// <summary>Asks the person in keypaste's own window which matching login the page's password belongs to, or to save a new one.</summary>
    private async ValueTask<BrowserSaveReply> ChooseAsync(BrowserPage page, BrowserSaveRequest request, CancellationToken cancellationToken)
    {
        var matching = Matching(page.Lookup);

        if (matching.Count == 0)
        {
            return RefuseWrite(page, BrowserAct.Update, AuditMethod.OutOfScope, "no saved login matches this page; save it as a new login", null);
        }

        var named = Serving().Count + _pairings.Locked().Count > 1;
        var waiting = _lifetime.Waiting;
        var prompt = new LoginChoicePrompt
        {
            Identity = page.Browser,
            Site = page.NewLogin.Title,
            Username = Sanitized(request.Username),
            Logins = [.. matching.Select(match => match.Owner.Choice(match.Item, named))],
        };

        var said = await _gate.AskAsync(prompt, cancellationToken).ConfigureAwait(false);

        if (!_lifetime.IsLive || waiting.IsCancellationRequested)
        {
            return new BrowserSaveReply(_lifetime.IsLive ? BrowserOutcome.Refused : BrowserOutcome.Locked, "the vault was locked or reloaded before anything was written");
        }

        switch (said)
        {
            case { Answer: ApprovalAnswer.ApprovedOnce, Action: LoginChoiceAction.SaveNew }:
                return SaveNew(page, request, AuditMethod.Prompt);
            case { Answer: ApprovalAnswer.ApprovedOnce, Action: LoginChoiceAction.Update, Uuid: { } uuid }
                when matching.FirstOrDefault(match => IsItem(match.Item, uuid)) is { Owner: { } owner, Item: { } item }:
                return owner.Rewrite(page, item.Name, username: null, request.Password, BrowserAct.Update, AuditMethod.Prompt, clearDraft: false, "updated the login's password the person chose in keypaste, the old one kept in its history");
            default:
                var why = said.Answer switch
                {
                    ApprovalAnswer.TimedOut => "nobody answered inside the window",
                    ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
                    ApprovalAnswer.Cancelled => "the request was withdrawn before anybody answered",
                    ApprovalAnswer.NoChannel => "there was nowhere to ask which login",
                    _ => "the person cancelled in keypaste",
                };
                _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, BrowserAct.Save, null, page.Origin, AuditDecision.Denied, said.Answer.ToAuditMethod(), why));
                return new BrowserSaveReply(BrowserOutcome.Refused, why);
        }
    }

    /// <summary>Keeps a password generated for this pairing on this page as a draft login in the vault that generated it.</summary>
    private BrowserSaveReply Draft(BrowserPage page, BrowserSaveRequest request)
    {
        var at = _pairings.GeneratedIn(page.Pairing.Id, page.Origin, request.Generated, _clock.GetUtcNow());

        if (at is null || Serving().FirstOrDefault(vault => vault._vault.Key == at) is not { } owner)
        {
            return RefuseWrite(page, BrowserAct.Draft, AuditMethod.OutOfScope, "keypaste generated no such password for this site lately", null);
        }

        return owner.DraftOwn(page, request);
    }

    private BrowserSaveReply DraftOwn(BrowserPage page, BrowserSaveRequest request)
    {
        if (_unlockedFor(_lifetime) is not { } vault)
        {
            return new BrowserSaveReply(BrowserOutcome.Locked, "the vault is locked");
        }

        using var value = vault.ReadGenerated(request.Generated);

        if (value is null)
        {
            return RefuseWrite(page, BrowserAct.Draft, AuditMethod.OutOfScope, "the generator history no longer holds that password", null);
        }

        var password = new string(value.Value);

        if (DraftOf(page) is { } draft)
        {
            return Rewrite(page, draft, request.Username.Length > 0 ? request.Username : null, password, BrowserAct.Draft, AuditMethod.Answered, clearDraft: false, "kept the site's draft login with the password keypaste generated and the page filled");
        }

        EntryName? added = null;
        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open =>
            {
                added = open.AddBrowserLogin(
                    new VaultEntry { Title = page.NewLogin.Title, Username = request.Username, Password = password, Url = page.NewLogin.Website },
                    draft: true);
                return true;
            },
            () => _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, BrowserAct.Draft, added, page.Origin, AuditDecision.Granted, AuditMethod.Answered, "kept a draft login with the password keypaste generated and the page filled")));

        return Written(page, written, added, BrowserAct.Draft, BrowserWritten.Drafted, created: null);
    }

    /// <summary>Removes the site's draft login for good, from whichever open vault holds it.</summary>
    private BrowserSaveReply Discard(BrowserPage page, BrowserSaveRequest request)
    {
        foreach (var vault in Serving())
        {
            if (vault.DraftOf(page) is { } draft && (request.Uuid.Length == 0 || string.Equals(draft.Uuid, request.Uuid, StringComparison.OrdinalIgnoreCase)))
            {
                return vault.Remove(page, draft, BrowserAct.Discard, permanently: true, BrowserWritten.Discarded, "removed the site's draft login, which the person cancelled");
            }
        }

        return RefuseWrite(page, BrowserAct.Discard, AuditMethod.OutOfScope, "no draft login for this site", null);
    }

    /// <summary>Takes back this pairing's last save or update on the page, once.</summary>
    private BrowserSaveReply Undo(BrowserPage page, BrowserSaveRequest request)
    {
        if (_pairings.TakeLastWrite(page.Pairing.Id, page.Origin, request.Uuid, _clock.GetUtcNow()) is not { } last
            || Serving().FirstOrDefault(vault => vault._vault.Key == last.Vault) is not { } owner)
        {
            return RefuseWrite(page, BrowserAct.Undo, AuditMethod.OutOfScope, "nothing this browser saved on this site lately is left to undo", null);
        }

        return owner.UndoOwn(page, last);
    }

    private BrowserSaveReply UndoOwn(BrowserPage page, BrowserLastWrite last)
    {
        if (_unlockedFor(_lifetime) is not { } vault)
        {
            return new BrowserSaveReply(BrowserOutcome.Locked, "the vault is locked");
        }

        if (vault.EntryNameOf(last.Uuid) is not { } name)
        {
            return RefuseWrite(page, BrowserAct.Undo, AuditMethod.VaultChanged, "the login is no longer in the vault", null);
        }

        // Undo puts back what the browser's write replaced, so a change made since would be lost with it: the item's history keeps that instead.
        if (StateOf(name) != (last.Modified, last.Revisions) || last.Modified is null)
        {
            return RefuseWrite(page, BrowserAct.Undo, AuditMethod.VaultChanged, "the login changed since it was saved from the page, so Undo would lose that change; its history in keypaste still has each version", name);
        }

        if (last.Created)
        {
            return Remove(page, name, BrowserAct.Undo, permanently: false, BrowserWritten.Undone, "moved the login it saved to Trash");
        }

        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open => open.ReadHistory(name) is [var newest, ..] && open.RestoreRevision(name, newest.Index),
            () => _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, BrowserAct.Undo, name, page.Origin, AuditDecision.Granted, AuditMethod.Answered, "put back the login as it was before its update")));

        return Written(page, written, name, BrowserAct.Undo, BrowserWritten.Undone, created: null);
    }

    /// <summary>Writes a login's password, and its username when given, keeping it as it was in its history, and clears its draft mark when asked.</summary>
    private BrowserSaveReply Rewrite(BrowserPage page, EntryName name, string? username, string password, BrowserAct act, AuditMethod method, bool clearDraft, string done)
    {
        if (_unlockedFor(_lifetime) is null)
        {
            return new BrowserSaveReply(BrowserOutcome.Locked, "the vault is locked");
        }

        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open =>
            {
                if (open.Find(name) is not { } entry)
                {
                    return false;
                }

                var changed = open.UpdateEntry(name, entry with { Username = username ?? entry.Username, Password = password });
                return (clearDraft && open.MarkBrowserDraft(name, on: false, keepRevision: !changed)) || changed;
            },
            () => _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, act, name, page.Origin, AuditDecision.Granted, method, Answered(method, done))));

        if (written.Late)
        {
            return RefuseWrite(page, act, AuditMethod.VaultChanged, "the login is no longer in the vault, or already holds that password", name);
        }

        return Written(page, written, name, act, act == BrowserAct.Draft ? BrowserWritten.Drafted : act == BrowserAct.Update ? BrowserWritten.Updated : BrowserWritten.Saved, created: act == BrowserAct.Draft ? null : false);
    }

    /// <summary>Moves a login to Trash, or deletes it for good, recording it first.</summary>
    private BrowserSaveReply Remove(BrowserPage page, EntryName name, BrowserAct act, bool permanently, BrowserWritten outcome, string done)
    {
        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open => open.RemoveEntry(name, out var recycled) switch
            {
                DeletionOutcome.Recycled => !permanently || open.PurgeRecycled(recycled),
                DeletionOutcome.DeletedPermanently => true,
                _ => false,
            },
            () => _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, act, name, page.Origin, AuditDecision.Granted, AuditMethod.Answered, done)));

        return Written(page, written, name, act, outcome, created: null);
    }

    /// <summary>
    /// The reply to a write as far as it got, remembering a save or update an undo may take back: <paramref name="created"/> says
    /// whether the write made the login, or is null for a write no undo takes back.
    /// </summary>
    private BrowserSaveReply Written(BrowserPage page, LoggedWrite.Outcome written, EntryName? name, BrowserAct act, BrowserWritten outcome, bool? created)
    {
        if (written.Late || name is null)
        {
            return RefuseWrite(page, act, AuditMethod.VaultChanged, "the vault changed, so nothing was written", name);
        }

        if (written.Unrecorded)
        {
            return new BrowserSaveReply(BrowserOutcome.Refused, LoggedWrite.Unrecorded);
        }

        if (!written.Made)
        {
            return new BrowserSaveReply(
                written.Saved.Outcome == Agents.AgentSaveOutcome.Locked ? BrowserOutcome.Locked : BrowserOutcome.Refused,
                $"the vault was not saved, so nothing was written: {written.Saved.Reason}");
        }

        var uuid = name.Uuid?.ToLowerInvariant() ?? string.Empty;

        if (created is { } made && name.Uuid is { } held)
        {
            var (modified, revisions) = StateOf(name);
            _pairings.Wrote(page.Pairing.Id, page.Origin, new BrowserLastWrite(held, _vault.Key, made, _clock.GetUtcNow(), modified, revisions));
        }

        _pairings.Used(page.Pairing.Id, _clock.GetUtcNow());
        _narrate?.Invoke($"{outcome.ToString().ToLowerInvariant()} a login on {page.Origin} for {page.Pairing.Id}");
        return new BrowserSaveReply(BrowserOutcome.Done, string.Empty) { Written = outcome, Uuid = uuid };
    }

    private BrowserSaveReply RefuseWrite(BrowserPage page, BrowserAct act, AuditMethod method, string reason, EntryName? item)
    {
        _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, act, item, page.Origin, AuditDecision.Denied, method, reason));
        return new BrowserSaveReply(BrowserOutcome.Refused, reason);
    }

    /// <summary>A login's last change and how many revisions its history holds, as this vault holds it now, or nulls when it cannot be read.</summary>
    private (DateTimeOffset? Modified, int? Revisions) StateOf(EntryName name)
    {
        try
        {
            return _unlockedFor(_lifetime) is { } vault ? (vault.ReadTimes(name)?.Modified, vault.ReadHistory(name)?.Count) : (null, null);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return (null, null);
        }
    }

    /// <summary>The draft login this vault holds for the page's site, by the website a draft is saved with.</summary>
    private EntryName? DraftOf(BrowserPage page)
    {
        try
        {
            return _lifetime.IsLive && _unlockedFor(_lifetime) is { } vault && vault.ReadSavedBrowserItems(out var items) == SavedRead.Current
                ? items!.FirstOrDefault(item => item.IsDraft && string.Equals(item.Url, page.NewLogin.Website, StringComparison.OrdinalIgnoreCase))?.Name
                : null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>The logins every open vault offers the page, each with the vault's browsers that hold it.</summary>
    private List<(SessionBrowsers Owner, BrowserItem Item)> Matching(LoginLookup lookup) =>
        [.. Serving().SelectMany(vault => vault.Offered(lookup).Select(item => (vault, item)))];

    private IReadOnlyList<BrowserItem> Offered(LoginLookup lookup) =>
        _lifetime.IsLive && Match(lookup, out var read) is null ? read.Candidates : [];

    /// <summary>A login as keypaste's window lists it to choose from.</summary>
    private LoginChoice Choice(BrowserItem item, bool named)
    {
        DateTimeOffset? changed = null;

        try
        {
            changed = _unlockedFor(_lifetime)?.ReadTimes(item.Name)?.Modified;
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            // Listed without its date.
        }

        var folder = Sanitized(item.Name.GroupPath);
        return new LoginChoice(item.Name.Uuid!.ToLowerInvariant(), Sanitized(item.Name.Title), Sanitized(item.Username), changed, named ? $"{VaultName} · {folder}".TrimEnd(' ', '·') : folder);
    }

    /// <summary>Checks a request may be answered: an unlocked vault, a log that opens and a pairing proven; or the refusal.</summary>
    private bool TryAdmit(
        string pairing,
        string key,
        BrowserIdentity browser,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out BrowserPairing? proven,
        out BrowserOutcome outcome,
        out string reason)
    {
        proven = null;
        (outcome, reason) = (BrowserOutcome.Done, string.Empty);

        if (_unlockedFor(_lifetime) is null)
        {
            (outcome, reason) = (BrowserOutcome.Locked, "the vault is locked");
            return false;
        }

        if (!_recorder.Opens)
        {
            (outcome, reason) = (BrowserOutcome.Refused, RequestRecorder.Unopened);
            return false;
        }

        var proof = Prove(pairing, key, browser);
        (proven, outcome, reason) = (proof.Pairing, proof.Outcome, proof.Reason);
        return proven is not null;
    }

    private static string Answered(AuditMethod method, string done) =>
        method == AuditMethod.Prompt ? $"{done}; the person chose it in keypaste" : $"{done}; the person answered in keypaste's bar in the page";

    private static string Minutes(TimeSpan span) => ApprovalLimits.Describe((int)span.TotalSeconds);

    private AuditRecord ItemLine(BrowserIdentity browser, string pairing, BrowserAct act, EntryName? item, string origin, AuditDecision decision, AuditMethod method, string reason) =>
        RequestRecords.BrowserItem(browser, pairing, act, item, origin, decision, method, reason, _lifetime.Id, _vault.Key);

    /// <summary>What the page's list warns of before a pick, such as its connection not being secure, or empty.</summary>
    private static string Warning(LoginLookup lookup) =>
        lookup.OtherSiteForm is { } form ? $"This form sends what you fill to {form.Host}, another site."
        : lookup.Page.Scheme == Uri.UriSchemeHttp ? "This page's connection is not secure."
        : lookup.Page.IsSingleLabel ? $"Anyone on this network can answer to {lookup.Page.Host}."
        : string.Empty;

    /// <summary>This unlock's browsers first, then every other unlock's serving in this process.</summary>
    private List<SessionBrowsers> Serving() =>
        [this, .. _pairings.Serving().Where(other => !ReferenceEquals(other, this) && other._lifetime.IsLive)];

    /// <summary>The names of this vault's logins a page matches, with the vault's name when <paramref name="named"/>; none when it cannot be read.</summary>
    private IReadOnlyList<BrowserLoginName> Names(LoginLookup lookup, bool named)
    {
        if (!_lifetime.IsLive || Match(lookup, out var read) is not null)
        {
            return [];
        }

        var vault = named ? VaultName : string.Empty;

        return [.. read.Candidates.Select(item => new BrowserLoginName(item.Name.Uuid!, Sanitized(item.Name.Title), Sanitized(item.Username)) { Vault = vault })];
    }

    /// <summary>Whether this vault holds an item of that UUID the page matches, offered or kept out, with the page's match it read.</summary>
    private bool Holds(LoginLookup lookup, string uuid, out (IReadOnlyList<BrowserItem> Candidates, IReadOnlyList<RefusedMatch> Refused) read)
    {
        read = ([], []);

        return _lifetime.IsLive
            && Match(lookup, out read) is null
            && (read.Candidates.Any(item => IsItem(item, uuid)) || read.Refused.Any(refused => IsItem(refused.Item, uuid)));
    }

    /// <summary>
    /// Releases one of this vault's logins at the person's pick in the page's list, from the match <see cref="Holds"/> read after
    /// <paramref name="waiting"/>; reading the login by its UUID checks the file again before it is released.
    /// </summary>
    private BrowserFillReply ReleaseOwn(
        LoginLookup lookup,
        (IReadOnlyList<BrowserItem> Candidates, IReadOnlyList<RefusedMatch> Refused) read,
        BrowserReleaseRequest request,
        BrowserPairing pairing,
        BrowserIdentity browser,
        CancellationToken waiting)
    {
        var origin = lookup.Page.ToString();

        if (read.Candidates.FirstOrDefault(candidate => IsItem(candidate, request.Uuid)) is not { } item)
        {
            return read.Refused.FirstOrDefault(refused => IsItem(refused.Item, request.Uuid)) is { } kept
                ? Refuse(browser, pairing.Id, AuditMethod.Blocked, kept.Reason, origin, item: kept.Item.Name)
                : Refuse(browser, pairing.Id, AuditMethod.OutOfScope, "the item does not match this page", origin);
        }

        if (_unlockedFor(_lifetime) is not { } vault)
        {
            return new BrowserFillReply(BrowserOutcome.Locked, "the vault is locked");
        }

        if (vault.ReadSavedLogin(item.Name.Uuid!, out var login) != SavedRead.Current || login is null)
        {
            return Refuse(browser, pairing.Id, AuditMethod.VaultChanged, "the item could not be read as the vault's file holds it", origin, item: item.Name);
        }

        if (login.Username.Value is not { } username || login.Password.Value is not { } password)
        {
            var unfilled = $"its {(login.Username.Value is null ? "username" : "password")} {login.Username.Refusal ?? login.Password.Refusal}";
            return Refuse(browser, pairing.Id, AuditMethod.Unfillable, unfilled, origin, item: item.Name);
        }

        var reply = new BrowserFillReply(BrowserOutcome.Done, string.Empty) { Logins = [new BrowserLogin(username, password, login.Entry.Title, item.Name.Uuid!)] };

        if (!ApproverProtocol.Fits(reply))
        {
            return Refuse(browser, pairing.Id, AuditMethod.Undeliverable, "the login would not fit one reply", origin, item: item.Name);
        }

        if (!_lifetime.TryCommitAfter(waiting))
        {
            return Refuse(browser, pairing.Id, AuditMethod.VaultLocked, "the vault was locked before the login was filled", origin, BrowserOutcome.Locked, item.Name);
        }

        _pairings.Used(pairing.Id, _clock.GetUtcNow());
        _narrate?.Invoke($"filled a login on {origin} for {pairing.Id}");
        return _recorder.Recorded(reply, [FillLine(browser, pairing.Id, item.Name, origin, AuditDecision.Granted, AuditMethod.Picked, "the person picked it in the page's list")]);
    }

    private static bool IsItem(BrowserItem item, string uuid) =>
        string.Equals(item.Name.Uuid, uuid, StringComparison.OrdinalIgnoreCase);

    private static string Sanitized(string text) => text.Length == 0 ? string.Empty : EntryNameSanitizer.Sanitize(text).Text;

    /// <summary>The page's matching items and those kept out, as the vault's file holds them, or why they cannot be read.</summary>
    private (AuditMethod Method, string Reason)? Match(LoginLookup lookup, out (IReadOnlyList<BrowserItem> Candidates, IReadOnlyList<RefusedMatch> Refused) read)
    {
        read = ([], []);

        try
        {
            if (_unlockedFor(_lifetime) is not { } vault)
            {
                return (AuditMethod.VaultLocked, "the vault is locked");
            }

            switch (vault.ReadSavedBrowserItems(out var items))
            {
                case SavedRead.Current:
                    read = LoginCandidates.Of(lookup, items!, _clock.GetUtcNow());
                    return null;
                case SavedRead.Unreadable:
                    return (AuditMethod.Failed, "the vault's file could not be read to compare");
                default:
                    return (AuditMethod.VaultChanged, "the vault differs from its file, so no login is filled until keypaste saves, merges or reloads it");
            }
        }
        catch (ObjectDisposedException)
        {
            return (AuditMethod.VaultLocked, "the vault is locked");
        }
    }

    /// <summary>Proves a pairing against the vaults unlocked in this process, recording a refusal.</summary>
    private (BrowserPairing? Pairing, BrowserOutcome Outcome, string Reason) Prove(string id, string identificationKey, BrowserIdentity browser)
    {
        PairingCheck check;
        BrowserPairing? pairing;

        try
        {
            if (_unlockedFor(_lifetime) is not { } vault)
            {
                return (null, BrowserOutcome.Locked, "the vault is locked");
            }

            check = _pairings.File.Verify(Vouching(vault), id, browser, identificationKey, out pairing);
        }
        catch (ObjectDisposedException)
        {
            return (null, BrowserOutcome.Locked, "the vault is locked");
        }

        if (pairing is not null)
        {
            _pairings.Used(id, _clock.GetUtcNow());
            return (pairing, BrowserOutcome.Done, string.Empty);
        }

        var (method, why) = check == PairingCheck.Unreadable
            ? (AuditMethod.Failed, "this computer's pairings could not be read")
            : (AuditMethod.NotPaired, "no open vault vouches for a pairing of that name for this browser and key");

        Record(browser, id, BrowserAct.Check, AuditDecision.Denied, method, why);
        return (null, check == PairingCheck.Unreadable ? BrowserOutcome.Refused : BrowserOutcome.NotPaired, why);
    }

    /// <summary>Seals a pairing under each unlocked vault that does not vouch for it yet; a failure changes nothing the seal that proved it does not hold.</summary>
    private void Adopt(BrowserPairing pairing)
    {
        try
        {
            if (_unlockedFor(_lifetime) is { } vault && !_pairings.File.AllVouch(Vouching(vault), pairing))
            {
                _pairings.File.TryAdopt(Sealing(vault), out _);
            }
        }
        catch (ObjectDisposedException)
        {
            // Locked meanwhile: the other vault's seal still holds the pairing.
        }
    }

    /// <summary>This vault and every other vault unlocked in this process, which vouch for pairings together.</summary>
    private List<Vault> Vouching(Vault vault) =>
        [vault, .. _pairings.Unlocked().Select(other => other.Vault).Where(other => !ReferenceEquals(other, vault))];

    /// <summary>The vaults a pairing write seals under: this one first, which must save, then every other unlocked here.</summary>
    private List<PairingVault> Sealing(Vault vault) =>
        [new PairingVault(vault, Save), .. _pairings.Unlocked().Where(other => !ReferenceEquals(other.Vault, vault))];

    /// <summary>Saves an edit to this unlock's vault, taking it back out of the open vault when the save fails.</summary>
    private AgentSave Save(Func<Vault, bool> edit)
    {
        Vault? written = null;
        VaultCheckpoint? checkpoint = null;

        var saved = _write(_lifetime, open =>
        {
            written = open;
            checkpoint = open.Checkpoint();
            return edit(open);
        });

        if (!saved.Holds)
        {
            TakeBack(written, checkpoint);
        }

        return saved;
    }

    private AuditRecord FillLine(BrowserIdentity browser, string pairing, EntryName? item, string origin, AuditDecision decision, AuditMethod method, string reason) =>
        RequestRecords.BrowserFill(browser, pairing, item, origin, decision, method, reason, _lifetime.Id, _vault.Key);

    /// <summary>Refuses a release, recording one line naming the item when one was picked.</summary>
    private BrowserFillReply Refuse(BrowserIdentity browser, string pairing, AuditMethod method, string reason, string origin, BrowserOutcome outcome = BrowserOutcome.Refused, EntryName? item = null)
    {
        _recorder.Recorded(FillLine(browser, pairing, item, origin, AuditDecision.Denied, method, reason));
        return new BrowserFillReply(outcome, reason);
    }

    private void Record(BrowserIdentity browser, string? pairing, BrowserAct act, AuditDecision decision, AuditMethod method, string reason) =>
        _recorder.Recorded(RequestRecords.Browser(browser, pairing, act, decision, method, reason, _lifetime.Id, _vault.Key));

    /// <summary>Takes a write back out of the vault it was made in, unless the vault was locked meanwhile and took it with it.</summary>
    private static void TakeBack(Vault? vault, VaultCheckpoint? checkpoint)
    {
        if (vault is null || checkpoint is null)
        {
            return;
        }

        try
        {
            vault.Restore(checkpoint);
        }
        catch (ObjectDisposedException)
        {
            // Locked meanwhile: the open vault, and the write with it, is gone.
        }
    }
}
