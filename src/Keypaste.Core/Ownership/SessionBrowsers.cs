using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Core.Web;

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
/// <param name="show">
/// Brings keypaste forward for what the person pressed in a page's list, on whichever thread asked: what was pressed, the vault the
/// list named, a locked one for an unlock or the site's for a new login, and what a new login starts with. It answers null once shown,
/// or why not. Null in an owner with no window, which refuses it.
/// </param>
/// <param name="showLogin">Brings keypaste forward with one item shown, by its vault's path and its name, answering as <paramref name="show"/> does.</param>
public sealed class OwnerPairings(BrowserPairings file, Func<IReadOnlyList<PairingVault>>? unlocked = null, Func<IReadOnlyList<string>>? locked = null, Func<BrowserShow, string, NewLoginPage, string, CancellationToken, Task<string?>>? show = null, Func<string, EntryName, CancellationToken, Task<string?>>? showLogin = null)
{
    private const string _noWindow = "this keypaste has no window to show";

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

    /// <summary>How many passwords one pairing may have made and held in memory within <see cref="ProposalWindow"/>; a slider drawn along its length asks for one at each stop.</summary>
    public const int HeldPerPairing = 300;

    /// <summary>How many times one pairing may be told within <see cref="ProposalWindow"/> whether a page's logins have a one-time code, as no line records it (THREATS.md T-59).</summary>
    /// <remarks>The extension asks once for a page that shows a code field and seldom again, so a person's own browsing stays far below it.</remarks>
    public const int HasCodePerPairing = 60;

    /// <summary>How many passwords this process holds in memory for browsers until used; a new one past it lets the oldest go.</summary>
    internal const int MostHeld = 16;

    /// <summary>How long after a login was shown for a browser the next one may be, in all browsers, so none keeps putting keypaste over the app in use.</summary>
    public static readonly TimeSpan ShowsLoginEvery = TimeSpan.FromSeconds(3);

    /// <summary>How long a generated password may still become a draft login, and a save or update still be undone, from the page it was made on.</summary>
    public static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(30);

    private readonly Dictionary<string, List<(string Origin, DateTimeOffset At)>> _proposals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<DateTimeOffset>> _generations = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Pairing, string Origin), List<(string Id, string Vault, DateTimeOffset At)>> _generated = [];
    private readonly Dictionary<(string Pairing, string Origin), BrowserLastWrite> _lastWrites = [];
    private readonly List<HeldPassword> _held = [];
    private ITimer? _recentExpiry;
    private readonly Dictionary<string, List<DateTimeOffset>> _holds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<DateTimeOffset>> _hasCodes = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _uses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _versions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ContinuedFill> _continued = new(StringComparer.Ordinal);
    private readonly Func<IReadOnlyList<PairingVault>> _unlocked = unlocked ?? (() => []);
    private readonly Func<IReadOnlyList<string>> _locked = locked ?? (() => []);
    private readonly Func<BrowserShow, string, NewLoginPage, string, CancellationToken, Task<string?>>? _show = show;
    private readonly Func<string, EntryName, CancellationToken, Task<string?>>? _showLogin = showLogin;
    private readonly List<SessionBrowsers> _serving = [];
    private long? _loginShown;
    private readonly Lock _gate = new();
    private bool _asking;
    private int _refusals;
    private DateTimeOffset _refusedAt;

    /// <summary>Raised, on whichever thread made it, once a pairing is made or removed, or what Settings shows of one changes.</summary>
    public event EventHandler? Changed;

    /// <summary>This computer's pairings file.</summary>
    public BrowserPairings File { get; } = file ?? throw new ArgumentNullException(nameof(file));

    /// <summary>The sites where keypaste never offers to save, one list beside the pairings for every browser paired here.</summary>
    public NeverSaveSites NeverSave { get; } = NeverSaveSites.In(Path.GetDirectoryName(file.Path)!);

    /// <summary>Takes a site off the never-save list for the person, so each paired browser may offer to save there from its next check.</summary>
    /// <param name="site">The site, as the list names it.</param>
    /// <returns>Whether it is off the list, and why not.</returns>
    public PairingRemoval AllowSaving(string site)
    {
        var removed = NeverSave.TryRemove(site, out var problem);

        if (removed)
        {
            Change();
        }

        return new PairingRemoval(removed, problem);
    }

    /// <summary>Brings keypaste forward for what the person pressed in a page's list, on whichever thread asked.</summary>
    /// <param name="what">What was pressed.</param>
    /// <param name="vault">The vault the list named, a locked one for an unlock or the site's for a new login, or empty to open the window.</param>
    /// <param name="page">What a new login starts with.</param>
    /// <param name="browser">The browser it was pressed in, which an unlock it needs is asked for by.</param>
    /// <param name="cancellationToken">Stops waiting for the answer.</param>
    /// <returns>Null once shown, or keypaste's own words for why not.</returns>
    public Task<string?> ShowAsync(BrowserShow what, string vault, NewLoginPage page, string browser, CancellationToken cancellationToken) =>
        _show is { } show ? show(what, vault, page, browser, cancellationToken) : Task.FromResult<string?>(_noWindow);

    /// <summary>Brings keypaste forward with one of its logins shown.</summary>
    internal Task<string?> ShowLoginAsync(string vaultPath, EntryName login, CancellationToken cancellationToken) =>
        _showLogin is { } show ? show(vaultPath, login, cancellationToken) : Task.FromResult<string?>(_noWindow);

    /// <summary>When the pairing was last paired or checked here, or null when it has not been since this process started.</summary>
    /// <param name="pairing">The pairing's name.</param>
    /// <returns>The time, or null.</returns>
    public DateTimeOffset? LastUse(string pairing) => _uses.TryGetValue(pairing, out var at) ? at : null;

    /// <summary>
    /// The extension version the pairing's last check here reported, empty when the extension named none, as one before
    /// <see cref="ExtensionVersions.FirstReporting"/> does, or null when no check since this process started came through a relay that forwards it.
    /// </summary>
    /// <param name="pairing">The pairing's name.</param>
    /// <returns>The version as reported, empty, or null.</returns>
    public string? ExtensionVersion(string pairing) => _versions.TryGetValue(pairing, out var version) ? version : null;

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

    /// <summary>Serves one unlock's browsers until its lifetime ends, so a page's list spans its vault; a lock continues no fill.</summary>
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
                _continued.Clear();
            }
        });
    }

    internal void Used(string pairing, DateTimeOffset at) => _uses[pairing] = at;

    /// <summary>Keeps the version a pairing's check reported, or empty for none, saying so when it changed.</summary>
    internal void Reported(string pairing, string version)
    {
        if (_versions.TryGetValue(pairing, out var known) && known == version)
        {
            return;
        }

        _versions[pairing] = version;
        Change();
    }

    internal void Forget(string pairing)
    {
        _uses.TryRemove(pairing, out _);
        _versions.TryRemove(pairing, out _);

        lock (_gate)
        {
            _continued.Remove(pairing);
        }

        LetGoOfPairing(pairing);
    }

    /// <summary>What the last fill for a pairing may still be continued by, or null.</summary>
    internal ContinuedFill? Continued(string pairing)
    {
        lock (_gate)
        {
            return _continued.GetValueOrDefault(pairing);
        }
    }

    /// <summary>Has a fill for a pairing continue as <paramref name="next"/> says, or nothing continue it when that is null, replacing what continued before.</summary>
    internal void Continue(string pairing, ContinuedFill? next)
    {
        lock (_gate)
        {
            if (next is null)
            {
                _continued.Remove(pairing);
            }
            else
            {
                _continued[pairing] = next;
            }
        }
    }

    /// <summary>Takes the continuation a fill was checked against, once, putting <paramref name="next"/> in its place; false when another fill took it first.</summary>
    internal bool TryTake(ContinuedFill taken, ContinuedFill? next)
    {
        lock (_gate)
        {
            if (!_continued.TryGetValue(taken.Pairing, out var held) || !ReferenceEquals(held, taken))
            {
                return false;
            }

            if (next is null)
            {
                _continued.Remove(taken.Pairing);
            }
            else
            {
                _continued[taken.Pairing] = next;
            }

            return true;
        }
    }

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

    /// <summary>
    /// Stops counting the pairing's last proposal on a site there, as when nobody was asked and the same login comes again to be asked
    /// about; it still counts toward <see cref="ProposalsPerPairing"/>.
    /// </summary>
    internal void Unpropose(string pairing, string origin)
    {
        lock (_gate)
        {
            if (_proposals.TryGetValue(pairing, out var made) && made.FindLastIndex(proposal => proposal.Origin == origin) is >= 0 and var last)
            {
                made[last] = (string.Empty, made[last].At);
            }
        }
    }

    /// <summary>Whether a login may be shown for a browser now, <see cref="ShowsLoginEvery"/> after the last one, and counts it when so.</summary>
    /// <remarks>By the monotonic clock, so one set back holds nothing up.</remarks>
    internal bool TryShowLogin(TimeProvider clock)
    {
        lock (_gate)
        {
            if (_loginShown is { } last && clock.GetElapsedTime(last) < ShowsLoginEvery)
            {
                return false;
            }

            _loginShown = clock.GetTimestamp();
            return true;
        }
    }

    /// <summary>Held from a new login's check to its save, so two sent at once, from any browser and to any vault, never both find it missing.</summary>
    /// <remarks>Waited for at most <see cref="SavingWait"/>, so one vault's slow save never holds up another vault's lock.</remarks>
    internal Lock Saving { get; } = new();

    /// <summary>How long a save waits for another under way before it is refused.</summary>
    internal static readonly TimeSpan SavingWait = TimeSpan.FromSeconds(2);

    /// <summary>Counts a password one pairing has generated, or says it is one too many.</summary>
    /// <param name="pairing">The pairing's name.</param>
    /// <param name="now">The time now.</param>
    /// <returns>Whether it is within <see cref="GenerationsPerPairing"/>, and was counted.</returns>
    internal bool TryGenerate(string pairing, DateTimeOffset now) => TryCount(_generations, pairing, GenerationsPerPairing, now);

    /// <summary>Counts a password one pairing has had made to hold, or says it is one too many.</summary>
    /// <param name="pairing">The pairing's name.</param>
    /// <param name="now">The time now.</param>
    /// <returns>Whether it is within <see cref="HeldPerPairing"/>, and was counted.</returns>
    internal bool TryHold(string pairing, DateTimeOffset now) => TryCount(_holds, pairing, HeldPerPairing, now);

    /// <summary>Counts an answer to whether a page's logins have a one-time code, or says it is one too many.</summary>
    /// <param name="pairing">The pairing's name.</param>
    /// <param name="now">The time now.</param>
    /// <returns>Whether it is within <see cref="HasCodePerPairing"/>, and was counted.</returns>
    internal bool TryHasCode(string pairing, DateTimeOffset now) => TryCount(_hasCodes, pairing, HasCodePerPairing, now);

    private bool TryCount(Dictionary<string, List<DateTimeOffset>> counts, string pairing, int most, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!counts.TryGetValue(pairing, out var made))
            {
                counts[pairing] = made = [];
            }

            made.RemoveAll(at => now - at >= ProposalWindow);

            if (made.Count >= most)
            {
                return false;
            }

            made.Add(now);
            return true;
        }
    }

    /// <summary>Holds a password in memory until the page it was made for reports it used, its vault locks, or <see cref="RecentWindow"/> passes.</summary>
    internal void Hold(HeldPassword held, TimeProvider clock)
    {
        lock (_gate)
        {
            while (_held.Count >= MostHeld)
            {
                _held[0].Value.Dispose();
                _held.RemoveAt(0);
            }

            _held.Add(held);
            ExpireRecent(clock);
        }
    }

    // Lets go of the held passwords and last writes that are due, and looks again when the oldest left will be.
    private void ExpireRecent(TimeProvider clock)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            LetGo(old => now - old.At >= RecentWindow);
            ForgetWrites((_, write) => now - write.At >= RecentWindow);
            _recentExpiry?.Dispose();
            _recentExpiry = _held.Count + _lastWrites.Count == 0 ? null
                : clock.CreateTimer(_ => ExpireRecent(clock), null, _held.Select(old => old.At).Concat(_lastWrites.Values.Select(write => write.At)).Min() + RecentWindow - now, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Takes a held password back for the pairing and page it was made for, or null; whoever takes it disposes it or holds it again.</summary>
    internal HeldPassword? TakeHeld(string pairing, string origin, string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            LetGo(old => now - old.At >= RecentWindow);
            var found = _held.Find(held => held.Id == id && held.Pairing == pairing && held.Origin == origin);

            if (found is not null)
            {
                _held.Remove(found);
            }

            return found;
        }
    }

    /// <summary>Clears every password held for a vault and every write an undo there could take back, as it locks.</summary>
    internal void LetGoOf(string vault)
    {
        lock (_gate)
        {
            LetGo(held => held.Vault == vault);
            ForgetWrites((_, write) => write.Vault == vault);
        }
    }

    /// <summary>Clears every password held for a pairing, as it is removed.</summary>
    internal void LetGoOfPairing(string pairing)
    {
        lock (_gate)
        {
            LetGo(held => held.Pairing == pairing);
            ForgetWrites((of, _) => of == pairing);
        }
    }

    private void ForgetWrites(Func<string, BrowserLastWrite, bool> gone)
    {
        foreach (var (key, _) in _lastWrites.Where(kept => gone(kept.Key.Pairing, kept.Value)).ToList())
        {
            _lastWrites.Remove(key);
        }
    }

    private void LetGo(Predicate<HeldPassword> gone)
    {
        foreach (var held in _held.FindAll(gone))
        {
            held.Value.Dispose();
            _held.Remove(held);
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
    internal void Wrote(string pairing, string origin, BrowserLastWrite write, TimeProvider clock)
    {
        lock (_gate)
        {
            _lastWrites[(pairing, origin)] = write;
            ExpireRecent(clock);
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

/// <summary>A password made for a page and held in this process's memory until it is used; nothing of it is written before then.</summary>
/// <param name="Id">The random id the page's extension says it by.</param>
/// <param name="Pairing">The pairing's name.</param>
/// <param name="Origin">The page's origin.</param>
/// <param name="Vault">The identity key of the vault whose history will keep it.</param>
/// <param name="Source">Where its rules came from, in a log line's words.</param>
/// <param name="Value">The password.</param>
/// <param name="At">When it was made.</param>
internal sealed record HeldPassword(string Id, string Pairing, string Origin, string Vault, string Source, SecretBuffer Value, DateTimeOffset At)
{
    public override string ToString() => $"HeldPassword {{ Pairing = {Pairing}, Origin = {Origin} }}";
}

/// <summary>The last save or update a pairing made on a page, which its undo takes back.</summary>
/// <param name="Uuid">The login written, as the vault prints its UUID.</param>
/// <param name="Vault">The identity key of the vault holding it.</param>
/// <param name="Created">Whether the write made the login, which an undo moves to Trash; otherwise an undo puts back what it replaced.</param>
/// <param name="At">When it was written.</param>
/// <param name="Modified">The login's last change as the write left it, which an undo finds again or refuses.</param>
/// <param name="Revisions">How many revisions its history held as the write left it.</param>
/// <param name="Written">The login as the browser wrote it, before a save merged another program's change into it.</param>
/// <param name="Replaced">The login the write replaced, or null when the write made it.</param>
internal sealed record BrowserLastWrite(string Uuid, string Vault, bool Created, DateTimeOffset At, DateTimeOffset? Modified, int? Revisions, ReplacedVersions Written, ReplacedVersions? Replaced);

/// <summary>A pairing as Settings lists it.</summary>
/// <param name="Pairing">What this computer records.</param>
/// <param name="LastUsed">When it was last paired or checked since this process started, or null.</param>
public sealed record PairingRow(BrowserPairing Pairing, DateTimeOffset? LastUsed)
{
    /// <summary>What <see cref="OwnerPairings.ExtensionVersion"/> says of it.</summary>
    public string? ExtensionVersion { get; init; }
}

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
/// releases that one login at once, since the person chose it in keypaste's list (THREATS.md T-59), and only the parts the page
/// shows. Each list that names a login and each release is recorded with the page's origin before the reply.
/// </para>
/// <para>
/// A fill may be continued once per part left, with no list and no pick, by the next click on keypaste's key icon or fill shortcut within
/// <see cref="ContinuedFill.Window"/> on a page of the same registrable domain and scheme: the password after the username, or the
/// one-time code. An https frame of the page's own site, the same registrable domain and scheme, is filled as the page itself is; a frame
/// of another site is offered only its own site's logins, and only once it is a known sign-in frame or
/// the person trusted it for the pairing here (THREATS.md T-80).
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
    private readonly Action? _notKept;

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
    /// <param name="notKept">Told when a pairing or a trust the person made or removed was not kept, or null.</param>
    internal SessionBrowsers(
        VaultIdentity vault,
        SessionLifetime lifetime,
        ApprovalGate gate,
        Func<SessionLifetime, Vault?> unlockedFor,
        Func<SessionLifetime, Func<Vault, bool>, AgentSave> write,
        Func<AuditLog?> audit,
        OwnerPairings pairings,
        TimeProvider clock,
        Action<string>? narrate,
        Action? notKept)
    {
        _vault = vault;
        _notKept = notKept;
        _lifetime = lifetime;
        _gate = gate;
        _unlockedFor = unlockedFor;
        _write = write;
        _recorder = new RequestRecorder(audit);
        _pairings = pairings;
        _clock = clock;
        _narrate = narrate;
        pairings.Serve(this, lifetime.Ended);
        lifetime.Ended.Register(() => pairings.LetGoOf(vault.Key));
    }

    /// <inheritdoc cref="SessionServerOptions.IsOffline"/>
    internal Func<bool> IsOffline { get; init; } = () => false;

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
                ? [.. _pairings.File.List(Vouching(vault)).Select(pairing => new PairingRow(pairing, _pairings.LastUse(pairing.Id)) { ExtensionVersion = _pairings.ExtensionVersion(pairing.Id) })]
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
            _notKept?.Invoke();
            return new PairingRemoval(false, problem);
        }

        _pairings.Forget(id);
        Record(removed.Identity, id, BrowserAct.Remove, AuditDecision.Granted, AuditMethod.Removed, "the person removed the pairing in keypaste");
        _narrate?.Invoke($"removed the pairing {id}");
        Removed?.Invoke(this, id);
        _pairings.Change();
        return new PairingRemoval(true, string.Empty);
    }

    /// <summary>The sign-in frames of other sites the person trusted, for pairings any unlocked vault vouches for.</summary>
    /// <returns>The frames, by pairing, page and frame; none while locked.</returns>
    public IReadOnlyList<FrameTrust> FrameTrusts()
    {
        try
        {
            return _unlockedFor(_lifetime) is { } vault ? _pairings.File.Frames(Vouching(vault)) : [];
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return [];
        }
    }

    /// <summary>Removes the person's trust of a sign-in frame for a pairing, for every vault, recording it, so the frame is asked about again.</summary>
    /// <param name="trust">The trust, as <see cref="FrameTrusts"/> listed it.</param>
    /// <returns>Whether it was removed, and why not.</returns>
    public PairingRemoval RemoveFrameTrust(FrameTrust trust)
    {
        ArgumentNullException.ThrowIfNull(trust);

        if (!_lifetime.IsLive || _unlockedFor(_lifetime) is not { } vault)
        {
            return new PairingRemoval(false, "the vault is locked");
        }

        if (!_pairings.File.TryDistrust(Sealing(vault), trust.Pairing, trust.Top, trust.Frame, out _, out var problem))
        {
            _notKept?.Invoke();
            return new PairingRemoval(false, problem);
        }

        var identity = _pairings.File.List(Vouching(vault)).FirstOrDefault(pairing => string.Equals(pairing.Id, trust.Pairing, StringComparison.Ordinal))?.Identity;
        var named = $"sign-in from {trust.Frame} on {trust.Top}";

        if (identity is not null)
        {
            Record(identity, trust.Pairing, BrowserAct.Trust, AuditDecision.Granted, AuditMethod.Removed, $"the person removed their trust of {named} in keypaste");
        }

        _narrate?.Invoke($"no longer trusts {named} for {trust.Pairing}");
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

    /// <inheritdoc/>
    /// <remarks>An item's own vault is the one waited for, and a page's list waits only when no open vault can answer it.</remarks>
    public Vault? Awaited(BrowserAct act, string uuid)
    {
        var open = Serving().Select(vault => vault._unlockedFor(vault._lifetime)).OfType<Vault>().ToList();

        return uuid.Length > 0 ? open.Find(vault => vault.EntryNameOf(InvariantUpper.Of(uuid)) is not null)
            : act == BrowserAct.List ? open.Find(vault => vault.AwaitsReload() == false)
            : null;
    }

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

            // The pairing is kept only once its line is written, so no pairing stands that the log does not show.
            if (!_recorder.Recorded(RequestRecords.Browser(browser, name, BrowserAct.Pair, AuditDecision.Granted, AuditMethod.Prompt, "a person allowed it, and this computer keeps the pairing", _lifetime.Id, _vault.Key)))
            {
                return new BrowserReply(BrowserOutcome.Refused, "the audit log could not be written, so nothing was paired");
            }

            if (!_pairings.File.TryAdd(Sealing(open), name, browser, request.IdentificationKey, now, out var problem))
            {
                _notKept?.Invoke();
                var why = $"a person allowed it, and then: {problem}";
                Record(browser, name, BrowserAct.Pair, AuditDecision.Denied, AuditMethod.Failed, why);
                return new BrowserReply(BrowserOutcome.Refused, why);
            }

            _pairings.Paired();
            _pairings.Used(name, now);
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

        if (proof.Pairing is not { } pairing)
        {
            return ValueTask.FromResult(new BrowserReply(proof.Outcome, proof.Reason));
        }

        Adopt(pairing);

        // A relay that forwards no version leaves what was known; only an extension that reports one can check for an update.
        if (request.ExtensionVersion is { } version)
        {
            _pairings.Reported(pairing.Id, version);
        }

        return ValueTask.FromResult(new BrowserReply(BrowserOutcome.Done, string.Empty)
        {
            Pairing = request.Pairing,
            CheckForUpdate = !IsOffline() && ExtensionVersions.TryParse(request.ExtensionVersion, out _) && ExtensionVersions.IsBehind(request.ExtensionVersion!),
            NeverSites = _pairings.NeverSave.Read()?.Fingerprint,
        });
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

        return ListOwnAsync(request, browser, cancellationToken);
    }

    private async ValueTask<BrowserListReply> ListOwnAsync(BrowserListRequest request, BrowserIdentity browser, CancellationToken cancellationToken)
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

        if (!TryFrame(lookup, request.TopUrl, out var top, out var refusal))
        {
            Record(browser, pairing.Id, BrowserAct.List, AuditDecision.Denied, AuditMethod.OutOfScope, $"{refusal}, on {lookup.Page}");
            return new BrowserListReply(BrowserOutcome.Refused, refusal);
        }

        if (top is not null && !request.AsksTrust && !IsTrusted(pairing, top, lookup.Page))
        {
            var unasked = $"sign-in from {lookup.Page.Host} on {top.Host} is not trusted, and the fill shortcut asks nobody";
            Record(browser, pairing.Id, BrowserAct.List, AuditDecision.Denied, AuditMethod.OutOfScope, $"{unasked}, on {lookup.Page}");
            return new BrowserListReply(BrowserOutcome.Refused, unasked);
        }

        var serving = Serving();
        var named = serving.Count + locked.Count > 1;
        List<BrowserLoginName> names = [.. serving.SelectMany(vault => vault.Names(lookup, named)).Take(MaximumNames)];

        if (top is not null && !IsTrusted(pairing, top, lookup.Page))
        {
            // A question about a frame none of the person's logins is for would only teach them to answer it.
            if (names.Count == 0)
            {
                Record(browser, pairing.Id, BrowserAct.List, AuditDecision.Denied, AuditMethod.OutOfScope, $"no login matches sign-in from {lookup.Page.Host} on {top.Host}, so nobody was asked, on {lookup.Page}");
                return new BrowserListReply(BrowserOutcome.Done, string.Empty) { Site = lookup.Page.Host, LockedVaults = locked };
            }

            if (await TrustAsync(browser, pairing, top, lookup.Page, cancellationToken).ConfigureAwait(false) is { } distrusted)
            {
                return new BrowserListReply(BrowserOutcome.Refused, distrusted);
            }

            // The vault may have changed while the person answered, so the list is read again.
            serving = Serving();
            names = [.. serving.SelectMany(vault => vault.Names(lookup, named)).Take(MaximumNames)];
        }

        var reply = new BrowserListReply(BrowserOutcome.Done, string.Empty)
        {
            Site = lookup.Page.Host,
            Names = names,
            LockedVaults = locked,
            Warning = lookup.Warning,
        };

        if (names.Count == 0)
        {
            return reply;
        }

        var origin = top is null ? lookup.Page.ToString() : $"{lookup.Page} in a sign-in frame on {top}";
        var line = RequestRecords.Browser(browser, pairing.Id, BrowserAct.List, AuditDecision.Granted, AuditMethod.Exposure, $"listed {names.Count} login(s) by name, no password, on {origin}; marked those that may have a one-time code", _lifetime.Id, _vault.Key);
        return _recorder.Recorded(reply, line);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The vault holding the item fills it at once, read again by its UUID through the page's matching rules, and records the
    /// fill with the page's origin before the reply (docs/security-model.md law 3).
    /// </remarks>
    public ValueTask<BrowserFillReply> ReleaseAsync(BrowserReleaseRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        return ValueTask.FromResult(Release(request, browser));
    }

    private BrowserFillReply Release(BrowserReleaseRequest request, BrowserIdentity browser)
    {
        var through = (_lifetime, _lifetime.Waiting);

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

        var origin = lookup.Page.ToString();

        if (!TryFrame(lookup, request.TopUrl, out var top, out var refusal))
        {
            return Refuse(browser, pairing.Id, AuditMethod.OutOfScope, refusal, origin);
        }

        if (top is not null && !IsTrusted(pairing, top, lookup.Page))
        {
            return Refuse(browser, pairing.Id, AuditMethod.OutOfScope, $"sign-in from {lookup.Page.Host} on {top.Host} is not trusted", origin);
        }

        var parts = ContinuedFill.PartsOf(request.Fill);
        var continuing = (ContinuedFill?)null;

        if (request.Continued && !TryContinuing(pairing, request.Uuid, lookup.Page, parts, out continuing, out var why))
        {
            return Refuse(browser, pairing.Id, AuditMethod.OutOfScope, why, origin);
        }

        foreach (var vault in Serving())
        {
            var release = new Release(vault._lifetime, vault._lifetime.Waiting) { Through = through };

            if (vault.Holds(lookup, request.Uuid, out var read))
            {
                return vault.ReleaseOwn(lookup, read, new Fill(request.Uuid, parts, continuing, top) { EmailOnly = request.EmailOnly }, pairing, browser, release);
            }
        }

        return Refuse(browser, pairing.Id, AuditMethod.OutOfScope, "no open vault holds that login for this page", origin);
    }

    /// <summary>What a release fills: the item, the parts the page shows, the fill it continues if it does, and the tab's origin when the page is a frame of another.</summary>
    private sealed record Fill(string Uuid, LoginParts Parts, ContinuedFill? Continuing, WebOrigin? Top)
    {
        /// <summary>Whether the page's name box asks only for an email.</summary>
        public bool EmailOnly { get; init; }
    }

    /// <summary>The fill a continued request continues, when one for this pairing and item is armed, unlapsed, on this page's site and has the parts it asks for left.</summary>
    private bool TryContinuing(BrowserPairing pairing, string uuid, WebOrigin page, LoginParts parts, [NotNullWhen(true)] out ContinuedFill? continuing, out string why)
    {
        continuing = _pairings.Continued(pairing.Id);
        why = continuing switch
        {
            null => "nothing filled in this browser in the last two minutes is left to continue",
            _ when !string.Equals(continuing.Uuid, uuid, StringComparison.OrdinalIgnoreCase) => "the fill it continues was of another login",
            _ when _clock.GetUtcNow() > continuing.Until => "the fill it continues was more than two minutes ago",
            _ when !string.Equals(page.Scheme, continuing.PickedOn.Scheme, StringComparison.Ordinal) || !string.Equals(page.Site, continuing.Site, StringComparison.Ordinal) => "the fill it continues was on another site",
            _ when (parts & ~continuing.Left) != LoginParts.None => $"the fill it continues has no {ContinuedFill.Described(parts & ~continuing.Left)} left to fill",
            _ => string.Empty,
        };

        return why.Length == 0;
    }

    /// <summary>
    /// The tab's origin when the page is an https frame of another site in an https page, or null when it is the tab's own page or
    /// an https frame of its site, the same registrable domain and scheme, which is filled as the page is; false, with why, when
    /// keypaste fills nothing in it, as in any frame of another origin over http or a frame of another site in an http page.
    /// </summary>
    private static bool TryFrame(LoginLookup lookup, string? topUrl, out WebOrigin? top, out string refusal)
    {
        top = null;
        refusal = string.Empty;

        if (topUrl is null)
        {
            return true;
        }

        if (!WebOrigin.TryRead(topUrl, out var tab, out _))
        {
            refusal = "keypaste fills no login in a frame of a page it cannot read";
            return false;
        }

        if (string.Equals(tab.ToString(), lookup.Page.ToString(), StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.Equals(lookup.Page.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        {
            refusal = "keypaste fills a frame of another origin only over https";
            return false;
        }

        // A frame of the page's own site is answered by the same site as the page, so it is the page's own as far as logins go.
        if (string.Equals(tab.Scheme, lookup.Page.Scheme, StringComparison.Ordinal) && tab.Site is { } site && string.Equals(site, lookup.Page.Site, StringComparison.Ordinal))
        {
            return true;
        }

        // Anyone on the network answers for an http page, so a sign-in frame of another site is trusted, asked about or known only
        // on an https page around an https frame, and a trust, which names hosts, never matches an http page.
        if (!string.Equals(tab.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        {
            refusal = "keypaste fills a sign-in frame of another site only on an https page";
            return false;
        }

        top = tab;
        return true;
    }

    /// <summary>Whether a frame may be offered its own site's logins in the tab's page: a known sign-in frame, or one the person trusted for this pairing.</summary>
    private bool IsTrusted(BrowserPairing pairing, WebOrigin top, WebOrigin frame)
    {
        if (SignInFrames.IsKnown(top.Host, frame.Host))
        {
            return true;
        }

        try
        {
            return _unlockedFor(_lifetime) is { } vault && _pairings.File.Trusts(Vouching(vault), pairing.Id, top.Host, frame.Host);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Null when a frame may be offered its own site's logins in the tab's page, asking the person first when it is neither a
    /// known sign-in frame nor one they trusted, and recording their trust; otherwise why not, recorded.
    /// </summary>
    private async ValueTask<string?> TrustAsync(BrowserIdentity browser, BrowserPairing pairing, WebOrigin top, WebOrigin frame, CancellationToken cancellationToken)
    {
        if (IsTrusted(pairing, top, frame))
        {
            return null;
        }

        var waiting = _lifetime.Waiting;
        var named = $"sign-in from {frame.Host} on {top.Host}";
        var prompt = new FrameTrustPrompt { Identity = browser, Pairing = pairing.Id, Top = top.Host, Frame = frame.Host };
        var answer = await _gate.AskAsync(prompt, cancellationToken).ConfigureAwait(false);

        if (!_lifetime.IsLive || waiting.IsCancellationRequested)
        {
            var withdrawn = _lifetime.IsLive ? $"{_lifetime.WithdrawnBecause} before {named} was trusted" : $"the vault was locked before {named} was trusted";
            Record(browser, pairing.Id, BrowserAct.Trust, AuditDecision.Denied, _lifetime.IsLive ? AuditMethod.VaultChanged : AuditMethod.VaultLocked, withdrawn);
            return withdrawn;
        }

        if (answer != ApprovalAnswer.ApprovedOnce)
        {
            var why = answer switch
            {
                ApprovalAnswer.Denied => $"a person did not trust {named}",
                ApprovalAnswer.TimedOut => "nobody answered inside the window",
                ApprovalAnswer.Busy => "another prompt is waiting for an answer; try again once it is answered",
                ApprovalAnswer.Cooldown => $"a person did not trust {named} a moment ago; try again in a minute",
                ApprovalAnswer.Cancelled => "the request was withdrawn before anybody answered",
                _ => "the question could not be shown, so nobody was asked",
            };

            Record(browser, pairing.Id, BrowserAct.Trust, AuditDecision.Denied, answer.ToAuditMethod(), why);
            _narrate?.Invoke($"did not trust {named}: {why}");
            return why;
        }

        if (!_lifetime.TryCommitAfter(waiting) || _unlockedFor(_lifetime) is not { } open)
        {
            Record(browser, pairing.Id, BrowserAct.Trust, AuditDecision.Denied, AuditMethod.VaultLocked, $"the vault was locked before {named} was trusted");
            return "the vault is locked";
        }

        // The trust is kept only once its line is written, so no trust stands that the log does not show.
        if (!_recorder.Recorded(RequestRecords.Browser(browser, pairing.Id, BrowserAct.Trust, AuditDecision.Granted, AuditMethod.Prompt, $"a person trusted {named}", _lifetime.Id, _vault.Key)))
        {
            return "the audit log could not be written, so nothing was trusted";
        }

        if (!_pairings.File.TryTrust(Sealing(open), pairing.Id, top.Host, frame.Host, _clock.GetUtcNow(), out var problem))
        {
            _notKept?.Invoke();
            var failed = $"a person trusted {named}, and then: {problem}";
            Record(browser, pairing.Id, BrowserAct.Trust, AuditDecision.Denied, AuditMethod.Failed, failed);
            return failed;
        }

        _narrate?.Invoke($"trusted {named} for {pairing.Id}");
        _pairings.Change();
        return null;
    }

    /// <inheritdoc/>
    /// <remarks>Releases nothing and is not recorded, except an unlock it needs that is refused or left to expire; an owner with no window refuses it.</remarks>
    public async ValueTask<BrowserReply> ShowAsync(BrowserShowRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.What == BrowserShow.Login)
        {
            return await ShowLoginAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var refusal = await _pairings.ShowAsync(
            request.What,
            request.What == BrowserShow.Open ? string.Empty : request.VaultName,
            request.What == BrowserShow.NewLogin ? NewLoginPage.Of(request.Url) : NewLoginPage.None,
            browser.Browser,
            cancellationToken).ConfigureAwait(false);

        return refusal is null ? new BrowserReply(BrowserOutcome.Done, string.Empty) : new BrowserReply(BrowserOutcome.Refused, refusal);
    }

    /// <summary>Shows a login only for a page it matches, so a browser can bring up none it could not fill there.</summary>
    private async Task<BrowserReply> ShowLoginAsync(BrowserShowRequest request, CancellationToken cancellationToken)
    {
        if (!LoginLookup.TryRead(request.Url, null, httpAuthentication: false, out var lookup, out _)
            || Matching(lookup).FirstOrDefault(match => IsItem(match.Item, request.Uuid ?? string.Empty)) is not { Owner: { } owner, Item: { } item })
        {
            return new BrowserReply(BrowserOutcome.Refused, "no open vault holds that login for this page");
        }

        if (!_pairings.TryShowLogin(_clock))
        {
            return new BrowserReply(BrowserOutcome.Refused, "keypaste showed a login a moment ago; try again in a few seconds");
        }

        var refusal = await _pairings.ShowLoginAsync(owner._vault.Path, item.Name, cancellationToken).ConfigureAwait(false);

        return refusal is null ? new BrowserReply(BrowserOutcome.Done, string.Empty) : new BrowserReply(BrowserOutcome.Refused, refusal);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The recipe comes from <see cref="PagePasswordRules"/>. The password is kept in this vault's generator history, and that
    /// write recorded with the page's origin, before it leaves; one whose line or save fails is not sent (THREATS.md T-71).
    /// With settings, the password is instead held in memory, and kept and recorded the same way once a second request says it is used.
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

        if (request.Settings is not null)
        {
            return Hold(request, browser, pairing.Id, lookup.Page.Host, origin);
        }

        if (!_pairings.TryGenerate(pairing.Id, _clock.GetUtcNow()))
        {
            return new BrowserGenerateReply(BrowserOutcome.Refused, $"this browser asked for too many passwords; ask again in {Minutes(OwnerPairings.ProposalWindow)}");
        }

        if (request.Used is { } used)
        {
            return Use(used, request, browser, pairing.Id, origin);
        }

        if (!PagePasswordRules.TryRecipe(lookup.Page.Host, request.PasswordRules, request.MinLength, request.MaxLength, request.Pattern, out var recipe, out var source, out var error))
        {
            _recorder.Recorded(ItemLine(browser, pairing.Id, BrowserAct.Generate, null, origin, AuditDecision.Denied, AuditMethod.InvalidRequest, $"no password meets {error}"));
            return new BrowserGenerateReply(BrowserOutcome.Refused, $"no password meets {error}");
        }

        using var value = new SecretBuffer();
        Make(SecretRecipe.For(recipe), value);
        var (kept, refusal) = Keep(value, browser, pairing.Id, origin, source);

        if (kept is null)
        {
            return refusal!;
        }

        // Its wait begins once it is kept, since keeping it can merge another program's save, which withdraws what waited before.
        var release = new Release(_lifetime, _lifetime.Waiting);
        release.Recorded(
            _recorder,
            given: static () => { },
            unsent: (stop, why) => ItemLine(browser, pairing.Id, BrowserAct.Generate, null, origin, AuditDecision.Denied, stop, why),
            endsSent: true);
        return new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Password = new string(value.Value), Generated = kept, Release = release };
    }

    /// <summary>Generates a password keypaste would also save, since chance can spell what it refuses, such as <c>%word%</c>. A page whose rules leave hardly anything else gets the last try.</summary>
    private static void Make(SecretRecipe recipe, SecretBuffer value)
    {
        for (var tries = 0; tries == 0 || (tries < 100 && KeePassPlaceholders.StandsForAnotherValue(new string(value.Value))); tries++)
        {
            value.Clear();
            PasswordGenerator.Append(recipe, value);
        }
    }

    /// <summary>Makes a password from the person's choices and the site's rules, and holds it unwritten and unrecorded until <see cref="Use"/>.</summary>
    private BrowserGenerateReply Hold(BrowserGenerateRequest request, BrowserIdentity browser, string pairing, string host, string origin)
    {
        var now = _clock.GetUtcNow();
        var release = new Release(_lifetime, _lifetime.Waiting);

        if (!_pairings.TryHold(pairing, now))
        {
            return new BrowserGenerateReply(BrowserOutcome.Refused, $"this browser asked for too many passwords; ask again in {Minutes(OwnerPairings.ProposalWindow)}");
        }

        if (!BrowserGeneratorSettings.TryParse(request.Settings!, out var settings))
        {
            return new BrowserGenerateReply(BrowserOutcome.Refused, "keypaste doesn't know these generator settings");
        }

        if (!PagePasswordRules.TryRecipe(host, request.PasswordRules, request.MinLength, request.MaxLength, request.Pattern, settings, out var recipe, out var limits, out var source, out var error))
        {
            return new BrowserGenerateReply(BrowserOutcome.Refused, $"no password meets {error}");
        }

        // The pairings own it once held, and dispose it when it is let go; CA2000 cannot see that handoff.
#pragma warning disable CA2000
        var held = new HeldPassword(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), pairing, origin, _vault.Key, source, new SecretBuffer(), now);
#pragma warning restore CA2000
        Make(recipe, held.Value);
        release.HeldUnrecorded();
        var reply = new BrowserGenerateReply(BrowserOutcome.Done, string.Empty)
        {
            Password = new string(held.Value.Value),
            Generated = held.Id,
            Bits = PasswordStrength.EstimateBits(held.Value.Value, recipe),
            Limits = limits,
            Release = release,
        };
        _pairings.Hold(held, _clock);

        return LetGoOnceOver(this, request, browser) ?? reply;
    }

    // A lock or a pairing's removal lets go of what is held then, so one that came just before the hold is answered here.
    private BrowserGenerateReply? LetGoOnceOver(SessionBrowsers owner, BrowserGenerateRequest request, BrowserIdentity browser)
    {
        if (!owner._lifetime.IsLive)
        {
            _pairings.LetGoOf(owner._vault.Key);
            return new BrowserGenerateReply(BrowserOutcome.Locked, "the vault is locked");
        }

        if (!_pairings.File.Lists(request.Pairing, browser, request.IdentificationKey))
        {
            _pairings.LetGoOfPairing(request.Pairing);
            return new BrowserGenerateReply(BrowserOutcome.NotPaired, "this browser isn't paired");
        }

        return null;
    }

    /// <summary>Keeps a held password the person applied or copied, in the vault it was made with, before the page gets it.</summary>
    private BrowserGenerateReply Use(string id, BrowserGenerateRequest request, BrowserIdentity browser, string pairing, string origin)
    {
        var held = _pairings.TakeHeld(pairing, origin, id, _clock.GetUtcNow());

        if (held is null)
        {
            const string why = "keypaste holds no such password for this page";
            _recorder.Recorded(ItemLine(browser, pairing, BrowserAct.Generate, null, origin, AuditDecision.Denied, AuditMethod.OutOfScope, why));
            return new BrowserGenerateReply(BrowserOutcome.Refused, why);
        }

        if (Serving().FirstOrDefault(vault => vault._vault.Key == held.Vault) is not { } owner || owner._unlockedFor(owner._lifetime) is null)
        {
            held.Value.Dispose();
            return new BrowserGenerateReply(BrowserOutcome.Locked, "the vault is locked");
        }

        string? kept;
        BrowserGenerateReply? refusal;

        try
        {
            (kept, refusal) = owner.Keep(held.Value, browser, pairing, origin, held.Source);
        }
        catch
        {
            held.Value.Dispose();
            throw;
        }

        if (kept is null)
        {
            // Still the password on the person's screen, so pressing again can keep it.
            _pairings.Hold(held, _clock);
            return LetGoOnceOver(owner, request, browser) ?? refusal!;
        }

        held.Value.Dispose();
        return new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Generated = kept };
    }

    /// <summary>Keeps a password in this vault's generator history and records it, and remembers it for the page's draft login.</summary>
    private (string? Kept, BrowserGenerateReply? Refusal) Keep(SecretBuffer value, BrowserIdentity browser, string pairing, string origin, string source)
    {
        string? kept = null;

        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open =>
            {
                kept = open.KeepGeneratedForBrowser(value, pairing);
                return true;
            },
            () => _recorder.Recorded(ItemLine(browser, pairing, BrowserAct.Generate, null, origin, AuditDecision.Granted, AuditMethod.Answered, $"generated a password from {source}, kept in the generator history")));

        if (!written.Made || kept is null)
        {
            return (null, new BrowserGenerateReply(BrowserOutcome.Refused, written.Unrecorded ? LoggedWrite.Unrecorded : $"the generator history was not saved: {written.SaveReason}"));
        }

        _pairings.Generated(pairing, origin, kept, _vault.Key, _clock.GetUtcNow());
        _narrate?.Invoke($"generated a password on {origin} for {pairing}");
        return (kept, null);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// The site is the tab's alone (THREATS.md T-59): a new login is titled with its registrable domain and keeps its origin as its
    /// website. Save makes a new login in the folder named, or No folder, or makes the site's draft of that username, or of none, the login; Automatic does so with
    /// no answer, for a username and an email no login of the site has as its username or in its Email field, where a new login keeps the email; Update replaces the password of the one login matching the page, and is
    /// refused when several do, which Choose puts to the person in keypaste's own window (<see cref="LoginChoicePrompt"/>); Draft keeps
    /// a password generated for this pairing on this page as a draft login; Discard removes the draft named, or the site's only one, for good; Undo takes back
    /// the last save or update, a new login to Trash and an update to the revision before it (T-68, T-71).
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

        if (request.Write is BrowserWrite.Save or BrowserWrite.Automatic or BrowserWrite.Update or BrowserWrite.Choose
            && (request.Password.Length is 0 or > _longestValue || request.Username.Length > _longestValue))
        {
            return new BrowserSaveReply(BrowserOutcome.Refused, "a login needs a password, and a username and password of at most 4096 characters");
        }

        if (request.Write is BrowserWrite.Save or BrowserWrite.Automatic or BrowserWrite.Update or BrowserWrite.Choose or BrowserWrite.Draft
            && !_pairings.TryPropose(pairing.Id, origin, _clock.GetUtcNow()))
        {
            return new BrowserSaveReply(BrowserOutcome.Refused, $"this browser proposed too many logins; try again in {Minutes(OwnerPairings.ProposalWindow)}");
        }

        var page = new BrowserPage(lookup, origin, NewLoginPage.Of(request.Url), pairing, browser);

        var act = request.Write switch
        {
            BrowserWrite.Update => BrowserAct.Update,
            BrowserWrite.Draft => BrowserAct.Draft,
            _ => BrowserAct.Save,
        };

        if (RefusedText(page, act, request.Username, request.Password) is { } refused)
        {
            return refused;
        }

        if (request.Email is { } email && !LoginEmail.IsAddress(email))
        {
            return RefuseWrite(page, BrowserAct.Save, AuditMethod.InvalidRequest, BrowserSaveReply.NotAnEmail, null);
        }

        return request.Write switch
        {
            BrowserWrite.Save => SaveAnswered(page, request, AuditMethod.Answered),
            BrowserWrite.Automatic => SaveUnasked(page, request),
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

    /// <inheritdoc/>
    /// <remarks>
    /// The logins looked at are those a list for the page offers, in every vault unlocked in this process. One that can't be looked in
    /// leaves the answer open unless another has a code. The question isn't a use of the pairing, and a refused pairing is recorded as ever.
    /// </remarks>
    public ValueTask<BrowserHasCodeReply> HasCodeAsync(BrowserHasCodeRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        return ValueTask.FromResult(HasCode(request, browser));
    }

    private BrowserHasCodeReply HasCode(BrowserHasCodeRequest request, BrowserIdentity browser)
    {
        if (!TryAdmit(request.Pairing, request.IdentificationKey, browser, out var pairing, out var outcome, out var reason, isUse: false))
        {
            return new BrowserHasCodeReply(outcome, reason);
        }

        if (!LoginLookup.TryRead(request.Url, submitUrl: null, httpAuthentication: false, out var lookup, out _))
        {
            return new BrowserHasCodeReply(BrowserOutcome.Refused, "keypaste looks for no login on this page");
        }

        return new BrowserHasCodeReply(BrowserOutcome.Done, string.Empty)
        {
            HasCode = _pairings.TryHasCode(pairing.Id, _clock.GetUtcNow()) ? AnyHasCode(lookup) : null,
        };
    }

    /// <summary>Whether a login the page's list would offer may have a one-time code, or null when none is found and a vault could not be looked in.</summary>
    private bool? AnyHasCode(LoginLookup lookup)
    {
        List<Vault> looked = [];
        var missedOne = false;

        foreach (var serving in Serving())
        {
            if (serving._unlockedFor(serving._lifetime) is not { } vault || serving.Match(lookup, out var read) is not null)
            {
                missedOne = true;
                continue;
            }

            if (read.Candidates.Any(item => item.MayHoldCode))
            {
                return true;
            }

            looked.Add(vault);
        }

        // The locked ones are read last, so a vault that locks between the two reads is in one of them.
        var everyOne = !missedOne
            && _unlockedFor(_lifetime) is { } own
            && Vouching(own).TrueForAll(vault => looked.Exists(one => ReferenceEquals(one, vault)))
            && _pairings.Locked().Count == 0;

        return everyOne ? false : null;
    }

    private BrowserCodeReply Code(BrowserCodeRequest request, BrowserIdentity browser)
    {
        var through = (_lifetime, _lifetime.Waiting);

        if (!TryAdmit(request.Pairing, request.IdentificationKey, browser, out var pairing, out var outcome, out var reason))
        {
            return new BrowserCodeReply(outcome, reason);
        }

        if (!LoginLookup.TryRead(request.Url, request.SubmitUrl, httpAuthentication: false, out var lookup, out _))
        {
            return new BrowserCodeReply(BrowserOutcome.Refused, "keypaste fills no code on this page");
        }

        var origin = lookup.Page.ToString();

        if (!TryFrame(lookup, request.TopUrl, out var top, out var refusal))
        {
            return RefuseCode(browser, pairing.Id, AuditMethod.OutOfScope, refusal, origin, null);
        }

        if (top is not null && !IsTrusted(pairing, top, lookup.Page))
        {
            return RefuseCode(browser, pairing.Id, AuditMethod.OutOfScope, $"sign-in from {lookup.Page.Host} on {top.Host} is not trusted", origin, null);
        }

        var continuing = (ContinuedFill?)null;

        if (request.Continued && !TryContinuing(pairing, request.Uuid, lookup.Page, LoginParts.Totp, out continuing, out var why))
        {
            return RefuseCode(browser, pairing.Id, AuditMethod.OutOfScope, why, origin, null);
        }

        foreach (var vault in Serving())
        {
            var release = new Release(vault._lifetime, vault._lifetime.Waiting) { Through = through };

            if (vault.Holds(lookup, request.Uuid, out var read))
            {
                return vault.CodeOwn(lookup, read, new Fill(request.Uuid, LoginParts.Totp, continuing, top), pairing, browser, release);
            }
        }

        return RefuseCode(browser, pairing.Id, AuditMethod.OutOfScope, "no open vault holds that login for this page", origin, null);
    }

    private BrowserCodeReply CodeOwn(
        LoginLookup lookup,
        (IReadOnlyList<BrowserItem> Candidates, IReadOnlyList<RefusedMatch> Refused) read,
        Fill fill,
        BrowserPairing pairing,
        BrowserIdentity browser,
        Release release)
    {
        var origin = lookup.Page.ToString();

        if (read.Candidates.FirstOrDefault(candidate => IsItem(candidate, fill.Uuid)) is not { } item)
        {
            return read.Refused.FirstOrDefault(refused => IsItem(refused.Item, fill.Uuid)) is { } kept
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

        var now = _clock.GetUtcNow();
        var next = Next(pairing, item, lookup, fill, now);

        if (fill.Continuing is { } continuing && !_pairings.TryTake(continuing, next))
        {
            return RefuseCode(browser, pairing.Id, AuditMethod.OutOfScope, "the fill it continues was continued already", origin, item.Name);
        }

        if (!release.Stands)
        {
            var (stop, why) = release.StoppedBefore("the code was filled");
            return stop == AuditMethod.VaultLocked ? new BrowserCodeReply(BrowserOutcome.Locked, why) : RefuseCode(browser, pairing.Id, stop, why, origin, item.Name);
        }

        var (method, reason) = Granted(fill, "filled the one-time code of the login the person picked in the page's list", fill.Continuing is null ? string.Empty : ", its one-time code");

        if (!_recorder.Recorded(ItemLine(browser, pairing.Id, BrowserAct.Code, item.Name, origin, AuditDecision.Granted, method, reason)))
        {
            return new BrowserCodeReply(BrowserOutcome.Refused, LoggedWrite.Unrecorded.Replace("changed", "filled", StringComparison.Ordinal));
        }

        release.Recorded(
            _recorder,
            given: () => Filled(pairing, fill, next, $"filled a one-time code on {origin} for {pairing.Id}"),
            unsent: (stop, why) => ItemLine(browser, pairing.Id, BrowserAct.Code, item.Name, origin, AuditDecision.Denied, stop, why),
            endsSent: true);
        return new BrowserCodeReply(BrowserOutcome.Done, string.Empty)
        {
            Release = release,
            Code = code,
            ContinueSite = next?.Site ?? string.Empty,
            ContinueSeconds = next is null ? 0 : (int)ContinuedFill.Window.TotalSeconds,
        };
    }

    private BrowserCodeReply RefuseCode(BrowserIdentity browser, string pairing, AuditMethod method, string reason, string origin, EntryName? item)
    {
        _recorder.Recorded(ItemLine(browser, pairing, BrowserAct.Code, item, origin, AuditDecision.Denied, method, reason));
        return new BrowserCodeReply(BrowserOutcome.Refused, reason);
    }

    /// <summary>The longest username or password a browser's write carries, so a page cannot fill the vault with one field.</summary>
    private const int _longestValue = 4096;

    /// <inheritdoc/>
    /// <remarks>No line in the activity log: the log would hold the site, and nothing of the vault is read, written or sent.</remarks>
    public ValueTask<BrowserNeverSitesReply> NeverSitesAsync(BrowserNeverSitesRequest request, BrowserIdentity browser, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(browser);

        return ValueTask.FromResult(NeverSites(request, browser));
    }

    private BrowserNeverSitesReply NeverSites(BrowserNeverSitesRequest request, BrowserIdentity browser)
    {
        if (!TryAdmit(request.Pairing, request.IdentificationKey, browser, out _, out var outcome, out var reason))
        {
            return new BrowserNeverSitesReply(outcome, reason);
        }

        if (request.Add is { } choice)
        {
            if (!_pairings.NeverSave.TryAdd(choice.Address, choice.Added, _clock.GetUtcNow(), out var problem))
            {
                return new BrowserNeverSitesReply(BrowserOutcome.Refused, problem);
            }

            _pairings.Change();
        }

        return _pairings.NeverSave.Read() is { } list
            ? new BrowserNeverSitesReply(BrowserOutcome.Done, string.Empty) { Fingerprint = list.Fingerprint, Sites = [.. list.Sites.Select(listed => listed.Site)] }
            : new BrowserNeverSitesReply(BrowserOutcome.Refused, "the list can't be read");
    }

    /// <summary>What every write of a browser's names: the page, the new login it would start as, and who asked.</summary>
    private sealed record BrowserPage(LoginLookup Lookup, string Origin, NewLoginPage NewLogin, BrowserPairing Pairing, BrowserIdentity Browser);

    /// <summary>Saves a new login the person answered for, or makes its draft here the login.</summary>
    private BrowserSaveReply SaveAnswered(BrowserPage page, BrowserSaveRequest request, AuditMethod method) =>
        OneAtATime(page, () => SaveNew(page, request, method, DraftFor(page, request.Username)));

    /// <summary>Saves a new login nobody was asked about, unless <see cref="WhyAsk"/> says the person must be.</summary>
    private BrowserSaveReply SaveUnasked(BrowserPage page, BrowserSaveRequest request)
    {
        // An unreadable list may hold this site, so it is no reason to save with nobody asked.
        if (_pairings.NeverSave.Read() is not { } never)
        {
            _pairings.Unpropose(page.Pairing.Id, page.Origin);
            return RefuseWrite(page, BrowserAct.Save, AuditMethod.OutOfScope, "the sites where keypaste never offers to save can't be read, so the person must be asked", null);
        }

        // Done with nothing written, since a refusal would make the extension ask, which is what the person turned off here.
        if (never.Covers(page.Lookup.Page.Host))
        {
            _pairings.Unpropose(page.Pairing.Id, page.Origin);
            return new BrowserSaveReply(BrowserOutcome.Done, string.Empty) { Written = BrowserWritten.None };
        }

        return OneAtATime(page, () =>
        {
            if (WhyAsk(page, request, out var draft) is not { } why)
            {
                return SaveNew(page, request, AuditMethod.SavedUnasked, draft);
            }

            _pairings.Unpropose(page.Pairing.Id, page.Origin);
            return RefuseWrite(page, BrowserAct.Save, AuditMethod.OutOfScope, why, null);
        });
    }

    /// <summary>Makes a save once no other is under way, or refuses it when one still is after <see cref="OwnerPairings.SavingWait"/>.</summary>
    private BrowserSaveReply OneAtATime(BrowserPage page, Func<BrowserSaveReply> save)
    {
        if (!_pairings.Saving.TryEnter(OwnerPairings.SavingWait))
        {
            _pairings.Unpropose(page.Pairing.Id, page.Origin);
            return RefuseWrite(page, BrowserAct.Save, AuditMethod.Busy, "keypaste was still saving another login; save it again", null);
        }

        try
        {
            return save();
        }
        finally
        {
            _pairings.Saving.Exit();
        }
    }

    /// <summary>
    /// Why a login can't be saved with no answer, or null. It compares wider than a fill does, in doubt refusing, since a refusal only
    /// means the person is asked: every login <see cref="LoginLookup.MayBeOnSite"/> finds, by <see cref="IsSameAccount"/>.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <param name="request">The login.</param>
    /// <param name="draft">The site's draft here that is this login, which the save makes the login, or null.</param>
    private string? WhyAsk(BrowserPage page, BrowserSaveRequest request, out BrowserItem? draft)
    {
        draft = null;

        if (LoginUsername.IsBlank(request.Username))
        {
            return "a login with no username is saved only at the person's answer";
        }

        if (!LoginUsername.IsText(request.Username))
        {
            return "the username holds characters that aren't text, so the person must be asked";
        }

        var drafts = DraftsOf(page);
        draft = drafts.FirstOrDefault(found => _unlockedFor(_lifetime)?.Find(found.Name) is { } entry && IsDraftOf(entry, request));

        if (draft is null && drafts.Count > 0)
        {
            return "the site has a draft login with another username or password, so the person must be asked";
        }

        foreach (var vault in Serving().Where(vault => vault._lifetime.IsLive))
        {
            if (vault.ReadItems(out var items) is { Method: not AuditMethod.VaultLocked } unread)
            {
                return $"the site's logins could not be compared: {unread.Reason}";
            }

            foreach (var item in items.Where(item => vault.MayBeOnSite(page.Lookup, item, "url", item.Url) || item.Addresses.Any(more => vault.MayBeOnSite(page.Lookup, item, more.Key, more.Value))))
            {
                if (ReferenceEquals(vault, this) && draft?.Name.Uuid is { } own && IsItem(item, own))
                {
                    continue;
                }

                if ((item.IsDraft && draft is null) || vault.IsSameAccount(item, request.Username) || (request.Email is { } email && vault.IsSameAccount(item, email)))
                {
                    return "the site may have this login already, so the person must be asked";
                }
            }
        }

        return null;
    }

    /// <summary>Whether a draft is the login sent, so making it the login replaces nothing.</summary>
    private static bool IsDraftOf(VaultEntry draft, BrowserSaveRequest request) =>
        string.Equals(draft.Password, request.Password, StringComparison.Ordinal)
        && IsDraftFor(draft.Username, request.Username);

    /// <summary>Whether a draft of that username may become, or be kept again for, a login of the other: it has none, or the same one.</summary>
    private static bool IsDraftFor(string draft, string username) => LoginUsername.IsBlank(draft) || LoginUsername.AreSame(draft, username) == true;

    /// <summary>Whether an address opens something other than a website, as <c>cmd://</c> does, whatever its placeholders hold.</summary>
    private static bool HasOtherScheme(string address)
    {
        var scheme = address.Split("://", 2) is [var before, _] ? before.Trim(' ', '"') : string.Empty;
        return scheme.Length > 0 && scheme.All(char.IsAsciiLetter) && !scheme.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether an address of an item of this vault may be on the page's site, read through its reference; one that leads nowhere may be.</summary>
    private bool MayBeOnSite(LoginLookup lookup, BrowserItem item, string field, string address)
    {
        if (!FieldReferences.IsReference(address) && (!KeePassPlaceholders.HoldsPlaceholder(address) || HasOtherScheme(address)))
        {
            return lookup.MayBeOnSite(address);
        }

        try
        {
            if (_unlockedFor(_lifetime) is not { } vault)
            {
                return true;
            }

            var read = FieldReferences.IsReference(address)
                ? vault.ReadSavedReference(item.Name, field, out var followed) == SavedRead.Current && followed is not null ? EnvResolution.Through(followed, _clock.GetUtcNow()) : null
                : vault.ReadSavedFill(item.Name, null, address, out var filled) == SavedRead.Current ? filled : null;

            return read?.Value is not { } led || lookup.MayBeOnSite(led);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return true;
        }
    }

    /// <summary>Whether a name sent, a username or an email, may be an item's username or in its Email field; an email held as a reference or placeholder may be any.</summary>
    private bool IsSameAccount(BrowserItem item, string name) =>
        IsSameUsername(item, name)
        || item.Emails.Any(held => held.Contains('{', StringComparison.Ordinal) || FieldReferences.IsReference(held) || LoginUsername.AreSame(held, name) != false);

    /// <summary>Whether an item of this vault may be of that username, read through its reference; one that can't be read may be.</summary>
    private bool IsSameUsername(BrowserItem item, string username)
    {
        var held = item.Username;

        if (held.Contains('{', StringComparison.Ordinal) || FieldReferences.IsReference(held))
        {
            if (_unlockedFor(_lifetime) is not { } vault || vault.ReadSavedLogin(item.Name.Uuid!, out var login) != SavedRead.Current || login?.Username.Value is not { } read)
            {
                return true;
            }

            held = read;
        }

        return LoginUsername.AreSame(held, username) != false;
    }

    /// <summary>Saves a new login for the tab's site in this vault, or makes <paramref name="draft"/> the login, only while it still is that login's.</summary>
    private BrowserSaveReply SaveNew(BrowserPage page, BrowserSaveRequest request, AuditMethod method, BrowserItem? draft)
    {
        if (_unlockedFor(_lifetime) is not { } vault)
        {
            return new BrowserSaveReply(BrowserOutcome.Locked, "the vault is locked");
        }

        if (vault.WriteBlock is { } block)
        {
            return RefuseWrite(page, BrowserAct.Save, AuditMethod.Failed, $"{VaultWriteBlocks.Why(block)}, so no login is saved in it", null);
        }

        var folder = request.Folder.Trim();

        if (folder.Length > 0 && (ReservedGroups.IsReserved(folder) || !vault.ReadGroupPaths().Contains(folder, StringComparer.Ordinal)))
        {
            return RefuseWrite(page, BrowserAct.Save, AuditMethod.InvalidRequest, $"the vault has no folder named {EntryNameSanitizer.Sanitize(folder).Text}", null);
        }

        if (draft is not null)
        {
            return Rewrite(
                page,
                draft.Name,
                method == AuditMethod.SavedUnasked && !LoginUsername.IsBlank(draft.Username) ? null : request.Username,
                request.Password,
                BrowserAct.Save,
                method,
                clearDraft: true,
                "made the site's draft login a saved login",
                entry => method == AuditMethod.SavedUnasked ? IsDraftOf(entry, request) : IsDraftFor(entry.Username, request.Username),
                request.Email);
        }

        EntryName? added = null;
        ReplacedVersions? wrote = null;
        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open =>
            {
                added = open.AddBrowserLogin(
                    new VaultEntry { GroupPath = folder, Title = page.NewLogin.Title, Username = request.Username, Password = request.Password, Url = page.NewLogin.Website },
                    draft: false,
                    request.Email);
                wrote = ReplacedVersions.Of(open, added);
                return true;
            },
            () => _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, BrowserAct.Save, added, page.Origin, AuditDecision.Granted, method, Answered(method, "saved a new login"))));

        return Written(page, written, added, BrowserAct.Save, BrowserWritten.Saved, created: true, wrote);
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
            ? owner.Rewrite(page, item.Name, username: null, request.Password, BrowserAct.Update, AuditMethod.Answered, clearDraft: false, "updated the login's password")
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

        // Asked only while some choice could be kept.
        if (BlockedWrite() is { } block && matching.All(match => match.Owner.BlockedWrite() is not null))
        {
            return RefuseWrite(page, BrowserAct.Update, AuditMethod.Failed, $"{VaultWriteBlocks.Why(block)}, so no login is saved in it", null);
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
                return SaveAnswered(page, request, AuditMethod.Prompt);
            case { Answer: ApprovalAnswer.ApprovedOnce, Action: LoginChoiceAction.Update, Uuid: { } uuid }
                when matching.FirstOrDefault(match => IsItem(match.Item, uuid)) is { Owner: { } owner, Item: { } item }:
                return owner.Rewrite(page, item.Name, username: null, request.Password, BrowserAct.Update, AuditMethod.Prompt, clearDraft: false, "updated the login's password the person chose in keypaste");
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

    private VaultWriteBlock? BlockedWrite() => _unlockedFor(_lifetime)?.WriteBlock;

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

        if (RefusedText(page, BrowserAct.Draft, password) is { } refused)
        {
            return refused;
        }

        if (DraftFor(page, request.Username) is { } draft)
        {
            return Rewrite(page, draft.Name, request.Username.Length > 0 ? request.Username : null, password, BrowserAct.Draft, AuditMethod.Answered, clearDraft: false, "kept the site's draft login with the password keypaste generated and the page filled", entry => IsDraftFor(entry.Username, request.Username));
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
        var drafts = Serving().SelectMany(vault => vault.DraftsOf(page).Select(draft => (Vault: vault, draft.Name)))
            .Where(draft => request.Uuid.Length == 0 || string.Equals(draft.Name.Uuid, request.Uuid, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return drafts switch
        {
            [var (vault, draft)] => vault.Remove(page, draft, BrowserAct.Discard, permanently: true, BrowserWritten.Discarded, "removed the site's draft login, which the person cancelled"),
            [] => RefuseWrite(page, BrowserAct.Discard, AuditMethod.OutOfScope, "no draft login for this site", null),
            _ => RefuseWrite(page, BrowserAct.Discard, AuditMethod.OutOfScope, "the site has several draft logins, and the browser didn't say which", null),
        };
    }

    /// <summary>Takes back this pairing's last save or update on the page, once.</summary>
    private BrowserSaveReply Undo(BrowserPage page, BrowserSaveRequest request)
    {
        if (_pairings.TakeLastWrite(page.Pairing.Id, page.Origin, request.Uuid, _clock.GetUtcNow()) is not { } last
            || Serving().FirstOrDefault(vault => vault._vault.Key == last.Vault) is not { } owner)
        {
            return RefuseWrite(page, BrowserAct.Undo, AuditMethod.OutOfScope, _nothingToUndo, null);
        }

        return owner.UndoOwn(page, last);
    }

    private const string _nothingToUndo = "nothing this browser saved on this site lately is left to undo";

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

        // Undo puts back what the browser's write replaced, so a change made since, or merged with the write, would be lost with it: the item's history keeps that instead.
        if (StateOf(name) != (last.Modified, last.Revisions) || last.Modified is null || !last.Written.AreCurrentIn(vault))
        {
            return RefuseWrite(page, BrowserAct.Undo, AuditMethod.VaultChanged, "the login changed since it was saved from the page, so Undo would lose that change" + (last.Written.AreLostFrom(vault) || last.Replaced?.AreLostFrom(vault) == true ? string.Empty : "; its history in keypaste still has each version"), name);
        }

        if (last.Created)
        {
            return Remove(page, name, BrowserAct.Undo, permanently: false, BrowserWritten.Undone, "moved the login it saved to Trash");
        }

        if (last.Replaced?.RevisionIn(vault) is null)
        {
            return RefuseWrite(page, BrowserAct.Undo, AuditMethod.OutOfScope, _nothingToUndo, name);
        }

        VaultEntry? wrote = null;
        VaultEntry? restored = null;
        ReplacedVersions? version = null;
        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open =>
            {
                if (!last.Written.AreCurrentIn(open) || last.Replaced.RevisionIn(open) is not { } index)
                {
                    return false;
                }

                wrote = open.Find(name);
                var made = open.RestoreRevision(name, index);
                restored = open.Find(name);
                version = ReplacedVersions.Of(open, name);
                return made;
            },
            () => _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, BrowserAct.Undo, name, page.Origin, AuditDecision.Granted, AuditMethod.Answered, "put back the login as it was before its update")));

        // The save may have merged another program's change, whose login then stays current over the one put back.
        if (written.Made && WhyNotBack(last.Uuid, wrote!, restored!, version!) is { } why)
        {
            return RefuseWrite(page, BrowserAct.Undo, AuditMethod.VaultChanged, why, name);
        }

        return Written(page, written, name, BrowserAct.Undo, BrowserWritten.Undone, created: null);
    }

    /// <summary>
    /// Why the saved login lacks the password an undo put back, or its username where the undo changed that too; null when it has them,
    /// whatever else another program changed beside them, and when a lock leaves nobody to ask.
    /// </summary>
    private string? WhyNotBack(string uuid, VaultEntry wrote, VaultEntry restored, ReplacedVersions version)
    {
        try
        {
            if (_unlockedFor(_lifetime) is not { } saved
                || (saved.EntryNameOf(uuid) is { } name && saved.Find(name) is { } now
                    && now.Password == restored.Password && (now.Username == restored.Username || restored.Username == wrote.Username)))
            {
                return null;
            }

            return "another program changed the login while Undo saved, and its version stayed" + (version.AreLostFrom(saved) ? string.Empty : "; its history in keypaste has the one Undo put back");
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Writes a login's password, and its username when given, keeping it as it was in its history, and clears its draft mark when asked; <paramref name="only"/> says inside the write whether it still may, and <paramref name="email"/> is kept where the login has none.</summary>
    private BrowserSaveReply Rewrite(BrowserPage page, EntryName name, string? username, string password, BrowserAct act, AuditMethod method, bool clearDraft, string done, Predicate<VaultEntry>? only = null, string? email = null)
    {
        if (_unlockedFor(_lifetime) is null)
        {
            return new BrowserSaveReply(BrowserOutcome.Locked, "the vault is locked");
        }

        ReplacedVersions? replaced = null;
        ReplacedVersions? wrote = null;
        var written = LoggedWrite.Run(
            _write,
            _lifetime,
            open =>
            {
                if (open.Find(name) is not { } entry || only?.Invoke(entry) == false)
                {
                    return false;
                }

                replaced = ReplacedVersions.Of(open, name);
                var changed = open.UpdateEntry(name, entry with { Username = username ?? entry.Username, Password = password });
                changed |= email is not null && open.AddEmailToLastEdit(name, email);
                changed |= clearDraft && open.MarkBrowserDraft(name, on: false, keepRevision: !changed);
                wrote = ReplacedVersions.Of(open, name);
                return changed;
            },
            // Written before the save, whose merge decides whether history keeps the old one, so the line says nothing of history.
            () => _recorder.Recorded(ItemLine(page.Browser, page.Pairing.Id, act, name, page.Origin, AuditDecision.Granted, method, Answered(method, done))));

        if (written.Late)
        {
            return RefuseWrite(page, act, AuditMethod.VaultChanged, "the login changed or is no longer in the vault, or already holds that password", name);
        }

        return Written(page, written, name, act, act == BrowserAct.Draft ? BrowserWritten.Drafted : act == BrowserAct.Update ? BrowserWritten.Updated : BrowserWritten.Saved, created: act == BrowserAct.Draft ? null : false, wrote, replaced);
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
    private BrowserSaveReply Written(BrowserPage page, LoggedWrite.Outcome written, EntryName? name, BrowserAct act, BrowserWritten outcome, bool? created, ReplacedVersions? wrote = null, ReplacedVersions? replaced = null)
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
                written.SaveLocked ? BrowserOutcome.Locked : BrowserOutcome.Refused,
                $"the vault was not saved, so nothing was written: {written.SaveReason}");
        }

        var uuid = name.Uuid?.ToLowerInvariant() ?? string.Empty;

        if (created is { } made && name.Uuid is { } held && wrote is not null)
        {
            var (modified, revisions) = StateOf(name);
            _pairings.Wrote(page.Pairing.Id, page.Origin, new BrowserLastWrite(held, _vault.Key, made, _clock.GetUtcNow(), modified, revisions, wrote, replaced), _clock);

            // Its lock, or its pairing's removal, may have cleared the others while this one was still being written.
            if (!_lifetime.IsLive)
            {
                _pairings.LetGoOf(_vault.Key);
            }

            if (!_pairings.File.Holds(page.Pairing))
            {
                _pairings.LetGoOfPairing(page.Pairing.Id);
            }
        }

        _pairings.Used(page.Pairing.Id, _clock.GetUtcNow());
        _narrate?.Invoke($"{outcome.ToString().ToLowerInvariant()} a login on {page.Origin} for {page.Pairing.Id}");
        return new BrowserSaveReply(BrowserOutcome.Done, string.Empty) { Written = outcome, Uuid = uuid };
    }

    /// <summary>Refuses a username or password that <see cref="KeePassPlaceholders.StandsForAnotherValue"/> refuses, in the log's words and in the sentence the browser is given for its cause; null when none is.</summary>
    private BrowserSaveReply? RefusedText(BrowserPage page, BrowserAct act, params string[] texts) =>
        !texts.All(Internal.KeePassInterop.CanHold)
            ? RefuseWrite(page, act, AuditMethod.InvalidRequest, $"the username or password {SaveRequestRules.Unstorable}", null) with { Reason = BrowserSaveReply.NotStorable }
        : texts.Any(KeePassPlaceholders.StandsForAnotherValue)
            ? RefuseWrite(page, act, AuditMethod.InvalidRequest, "the username or password could be read as a link to another value or as a command", null) with { Reason = BrowserSaveReply.NotPlainText }
        : null;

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

    /// <summary>The draft logins this vault holds for the page's site, by the website a draft is saved with.</summary>
    private IReadOnlyList<BrowserItem> DraftsOf(BrowserPage page)
    {
        try
        {
            return _lifetime.IsLive && _unlockedFor(_lifetime) is { } vault && vault.ReadSavedBrowserItems(out var items) == SavedRead.Current
                ? [.. items!.Where(item => item.IsDraft && string.Equals(item.Url, page.NewLogin.Website, StringComparison.OrdinalIgnoreCase))]
                : [];
        }
        catch (ObjectDisposedException)
        {
            return [];
        }
    }

    /// <summary>The site's draft here a login of that username takes the place of: one of the same username, else one with none. Another account's is left alone.</summary>
    private BrowserItem? DraftFor(BrowserPage page, string username)
    {
        var drafts = DraftsOf(page);
        return drafts.FirstOrDefault(draft => LoginUsername.AreSame(draft.Username, username) == true) ?? drafts.FirstOrDefault(draft => LoginUsername.IsBlank(draft.Username));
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
        out string reason,
        bool isUse = true)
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

        var proof = Prove(pairing, key, browser, isUse);
        (proven, outcome, reason) = (proof.Pairing, proof.Outcome, proof.Reason);
        return proven is not null;
    }

    private static string Answered(AuditMethod method, string done) => method switch
    {
        AuditMethod.Prompt => $"{done}; the person chose it in keypaste",
        AuditMethod.SavedUnasked => $"{done} by itself; the browser said the person sent it",
        _ => $"{done}; the person answered in keypaste's bar in the page",
    };

    private static string Minutes(TimeSpan span) => ApprovalLimits.Describe((int)span.TotalSeconds);

    private AuditRecord ItemLine(BrowserIdentity browser, string pairing, BrowserAct act, EntryName? item, string origin, AuditDecision decision, AuditMethod method, string reason) =>
        RequestRecords.BrowserItem(browser, pairing, act, item, origin, decision, method, reason, _lifetime.Id, _vault.Key);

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

        return [.. read.Candidates.Select(item => new BrowserLoginName(item.Name.Uuid!, Sanitized(item.Name.Title), Sanitized(item.Username)) { Vault = vault, HasCode = item.MayHoldCode })];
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
    /// <paramref name="release"/> began; reading the login by its UUID checks the file again before it is released.
    /// </summary>
    private BrowserFillReply ReleaseOwn(
        LoginLookup lookup,
        (IReadOnlyList<BrowserItem> Candidates, IReadOnlyList<RefusedMatch> Refused) read,
        Fill fill,
        BrowserPairing pairing,
        BrowserIdentity browser,
        Release release)
    {
        var origin = lookup.Page.ToString();

        if (read.Candidates.FirstOrDefault(candidate => IsItem(candidate, fill.Uuid)) is not { } item)
        {
            return read.Refused.FirstOrDefault(refused => IsItem(refused.Item, fill.Uuid)) is { } kept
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

        // Only the parts the page shows are read out and must fill, so a username-only page needs no password that can leave.
        var wantsUsername = fill.Parts.HasFlag(LoginParts.Username);
        var wantsPassword = fill.Parts.HasFlag(LoginParts.Password);

        if ((wantsUsername && login.Username.Value is null) || (wantsPassword && login.Password.Value is null))
        {
            var unfilled = wantsUsername && login.Username.Value is null
                ? $"its username {login.Username.Refusal}"
                : $"its password {login.Password.Refusal}";
            return Refuse(browser, pairing.Id, AuditMethod.Unfillable, unfilled, origin, item: item.Name);
        }

        var now = _clock.GetUtcNow();
        var next = Next(pairing, item, lookup, fill, now);
        var email = wantsUsername && fill.EmailOnly ? LoginEmail.InPlaceOfUsername(login) : null;
        var released = new BrowserLogin(wantsUsername ? email ?? login.Username.Value! : string.Empty, wantsPassword ? login.Password.Value! : string.Empty, login.Entry.Title, item.Name.Uuid!);
        var reply = new BrowserFillReply(BrowserOutcome.Done, string.Empty)
        {
            Logins = [released],
            ContinueSite = next?.Site ?? string.Empty,
            ContinueSeconds = next is null ? 0 : (int)ContinuedFill.Window.TotalSeconds,
        };

        if (!ApproverProtocol.Fits(reply))
        {
            return Refuse(browser, pairing.Id, AuditMethod.Undeliverable, "the login would not fit one reply", origin, item: item.Name);
        }

        if (fill.Continuing is { } continuing && !_pairings.TryTake(continuing, next))
        {
            return Refuse(browser, pairing.Id, AuditMethod.OutOfScope, "the fill it continues was continued already", origin, item: item.Name);
        }

        if (!release.Stands)
        {
            var (stop, why) = release.StoppedBefore("the login was filled");
            return Refuse(browser, pairing.Id, stop, why, origin, SessionAuthority.BrowserRefusal(stop), item.Name);
        }

        var parts = email is null && fill.Parts == (LoginParts.Username | LoginParts.Password) ? string.Empty : $", its {ContinuedFill.Described(fill.Parts, email is not null)}";
        var (method, reason) = Granted(fill, "the person picked it in the page's list", parts);
        var recorded = _recorder.Recorded(reply with { Release = release }, [FillLine(browser, pairing.Id, item.Name, origin, AuditDecision.Granted, method, reason)]);

        if (recorded.Release is not null)
        {
            release.Recorded(
                _recorder,
                given: () => Filled(pairing, fill, next, $"filled a login on {origin} for {pairing.Id}"),
                unsent: (stop, why) => FillLine(browser, pairing.Id, item.Name, origin, AuditDecision.Denied, stop, why),
                endsSent: true);
        }

        return recorded;
    }

    /// <summary>Counts a fill as its browser is sent it: a pick's rest may be continued from then, and the pairing was used.</summary>
    private void Filled(BrowserPairing pairing, Fill fill, ContinuedFill? next, string narration)
    {
        if (fill.Continuing is null)
        {
            _pairings.Continue(pairing.Id, next);
        }

        _pairings.Used(pairing.Id, _clock.GetUtcNow());
        _narrate?.Invoke(narration);
    }

    /// <summary>
    /// What the next click on keypaste's key icon or fill shortcut may still fill of the item after this fill, within
    /// <see cref="ContinuedFill.Window"/> from now: the parts left of the fill it continues, or of the whole login after a pick, less
    /// those filled now, and the one-time code only while the item may hold one, as the page's list marks it; null when nothing is left or the page has no site.
    /// </summary>
    private static ContinuedFill? Next(BrowserPairing pairing, BrowserItem item, LoginLookup lookup, Fill fill, DateTimeOffset now)
    {
        var left = (fill.Continuing?.Left ?? LoginParts.All) & ~fill.Parts;

        if (left.HasFlag(LoginParts.Totp) && !item.MayHoldCode)
        {
            left &= ~LoginParts.Totp;
        }

        return left != LoginParts.None && lookup.Page.Site is { } site
            ? new ContinuedFill(pairing.Id, item.Name.Uuid!, fill.Continuing?.PickedOn ?? lookup.Page, site, left, now + ContinuedFill.Window)
            : null;
    }

    /// <summary>How a granted fill is logged: picked, with <paramref name="picked"/>, or continuing the person's pick, naming where it was picked; with the parts filled and the page a frame is in.</summary>
    private static (AuditMethod Method, string Reason) Granted(Fill fill, string picked, string parts)
    {
        var framed = fill.Top is { } top ? $" in a sign-in frame on {top}" : string.Empty;

        return fill.Continuing is { } continued
            ? (AuditMethod.Continued, $"it continued, within two minutes, the person's pick on {continued.PickedOn}{parts}{framed}")
            : (AuditMethod.Picked, $"{picked}{parts}{framed}");
    }

    private static bool IsItem(BrowserItem item, string uuid) =>
        string.Equals(item.Name.Uuid, uuid, StringComparison.OrdinalIgnoreCase);

    private static string Sanitized(string text) => text.Length == 0 ? string.Empty : EntryNameSanitizer.Sanitize(text).Text;

    /// <summary>The page's matching items and those kept out, as the vault's file holds them, or why they cannot be read.</summary>
    private (AuditMethod Method, string Reason)? Match(LoginLookup lookup, out (IReadOnlyList<BrowserItem> Candidates, IReadOnlyList<RefusedMatch> Refused) read)
    {
        var unread = ReadItems(out var items);
        read = unread is null ? LoginCandidates.Of(lookup, items, _clock.GetUtcNow()) : ([], []);
        return unread;
    }

    /// <summary>Every item of this vault a browser's request may be compared with, as the vault's file holds them, or why they cannot be read.</summary>
    private (AuditMethod Method, string Reason)? ReadItems(out IReadOnlyList<BrowserItem> items)
    {
        items = [];

        try
        {
            if (_unlockedFor(_lifetime) is not { } vault)
            {
                return (AuditMethod.VaultLocked, "the vault is locked");
            }

            switch (vault.ReadSavedBrowserItems(out var saved))
            {
                case SavedRead.Current:
                    items = saved!;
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

    /// <summary>Proves a pairing against the vaults unlocked in this process, recording a refusal, and its last use when <paramref name="isUse"/>.</summary>
    private (BrowserPairing? Pairing, BrowserOutcome Outcome, string Reason) Prove(string id, string identificationKey, BrowserIdentity browser, bool isUse = true)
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
            if (isUse)
            {
                _pairings.Used(id, _clock.GetUtcNow());
            }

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

    /// <summary>Saves an edit to this unlock's vault.</summary>
    private AgentSave Save(Func<Vault, bool> edit) => _write(_lifetime, edit);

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
}
