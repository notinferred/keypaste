namespace Keypaste.Core.Browser;

/// <summary>What a paired browser asked a locked keypaste to finish once it is unlocked.</summary>
/// <param name="Browser">The caller the browser started the relay with, which names the extension's build.</param>
/// <param name="Pairing">The pairing the extension holds.</param>
/// <param name="IdentificationKey">The pairing's identification key, in base64.</param>
/// <param name="Url">The tab's URL, of which only the site is shown.</param>
/// <param name="Action">The extension's action, such as <c>get-logins</c>.</param>
/// <remarks>A record prints every member, so the key is left out of its description.</remarks>
public sealed record BrowserUnlockAsk(string Browser, string Pairing, string IdentificationKey, string Url, string Action)
{
    /// <summary>A description with the key left out.</summary>
    /// <returns>The pairing, the page and the action.</returns>
    public override string ToString() => $"BrowserUnlockAsk {{ Pairing = {Pairing}, Url = {Url}, Action = {Action} }}";
}

/// <summary>Where a browser's held unlock stands, as the relay waiting on it asks.</summary>
public enum BrowserUnlockState
{
    /// <summary>keypaste's unlock is in front of the person.</summary>
    Waiting = 0,

    /// <summary>A vault was unlocked for it, so the relay finishes its request.</summary>
    Unlocked = 1,

    /// <summary>Refused, closed, expired, locked or replaced: the request is not finished.</summary>
    Gone = 2,
}

/// <summary>The one unlock a browser asked for that keypaste holds, what the unlock says it is for, and its token.</summary>
/// <param name="Token">What the relay waiting on it names it by.</param>
/// <param name="Identity">The build that asked.</param>
/// <param name="Pairing">The pairing it named.</param>
/// <param name="Site">The tab's site, such as <c>github.com</c>.</param>
/// <param name="Purpose">What it would finish, in words the unlock completes: <c>fill your login</c>.</param>
/// <param name="Expires">When it is no longer finished.</param>
/// <param name="Origin">The tab's origin, as <c>scheme://host:port</c>, which a line in the log names.</param>
public sealed record BrowserUnlockHeld(string Token, BrowserIdentity Identity, string Pairing, string Site, string Purpose, DateTimeOffset Expires, string Origin)
{
    /// <summary>What keypaste's unlock says: <c>Chrome asks keypaste to fill your login on github.com. Unlock to finish it.</c></summary>
    public string Said => $"{Identity.Browser} asks keypaste to {Purpose} on {Site}. Unlock to finish it; you're handed back to the page.";
}

/// <summary>
/// The unlock a paired browser's request puts in front of the person while every vault is locked, which finishes that request alone
/// once a vault is unlocked for it (THREATS.md T-69): one held at a time, bound to its pairing, site and action, and let go when the
/// person refuses or closes it, keypaste locks, or <see cref="Expiry"/> passes.
/// </summary>
/// <remarks>
/// <para>
/// A request is held only when the pairings file lists its pairing for its build and key; with no vault unlocked nothing can vouch
/// for it, so it is proven again, and the request decided under every rule of an unlocked vault, once one is.
/// </para>
/// <para>
/// A refusal, and a request left to expire, holds the next back for <see cref="FirstHoldBack"/>, then twice as long each time again up
/// to <see cref="LongestHoldBack"/>, starting again from a minute once that long passes without one, so whoever holds a pairing's key
/// cannot keep the unlock, and the Windows Hello or Touch ID it asks, in front of the person. Each is recorded, naming the pairing and
/// the page's origin and never its key, and <see cref="Ended"/> tells the app so it takes the request's line down.
/// </para>
/// <para>
/// The relay holds the request itself and finishes it after the unlock: nothing here releases or writes anything but the log line.
/// </para>
/// </remarks>
public sealed class BrowserUnlocks
{
    /// <summary>How long a held request waits for the person's unlock.</summary>
    /// <remarks>Long enough to find a hardware key or type a long password; short enough that a request the person walked away from is not finished later.</remarks>
    public static readonly TimeSpan Expiry = TimeSpan.FromMinutes(2);

    /// <summary>How long the first refusal, or request left to expire, holds the next browser's request back.</summary>
    public static readonly TimeSpan FirstHoldBack = TimeSpan.FromMinutes(1);

    /// <summary>The longest a refusal holds the next browser's request back.</summary>
    public static readonly TimeSpan LongestHoldBack = TimeSpan.FromHours(1);

    private readonly BrowserPairings _pairings;
    private readonly TimeProvider _clock;
    private readonly Func<Audit.AuditLog?>? _audit;
    private readonly Lock _gate = new();
    private BrowserUnlockHeld? _held;
    private ITimer? _expiry;
    private string? _unlocked;
    private int _refusals;
    private DateTimeOffset _refusedAt;

    /// <summary>Holds nothing until a browser asks.</summary>
    /// <param name="pairings">This computer's pairings file.</param>
    /// <param name="clock">What time it is.</param>
    /// <param name="audit">Opens the log a refused or expired request is recorded in, or null to record nothing.</param>
    /// <param name="everyVaultLocked">Whether every vault open in the app is locked now; null for always.</param>
    public BrowserUnlocks(BrowserPairings pairings, TimeProvider clock, Func<Audit.AuditLog?>? audit = null, Func<bool>? everyVaultLocked = null)
    {
        EveryVaultLocked = everyVaultLocked ?? (() => true);
        _pairings = pairings ?? throw new ArgumentNullException(nameof(pairings));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit;
    }

    /// <summary>Raised, on whichever thread changed it, once a request is held or let go.</summary>
    public event EventHandler? Changed;

    /// <summary>Whether every vault open in the app is locked now.</summary>
    public Func<bool> EveryVaultLocked { get; }

    /// <summary>Raised, on whichever thread let it go, once a held request is refused, closed, left to expire or ended by a lock, and so will not be finished.</summary>
    public event EventHandler<BrowserUnlockHeld>? Ended;

    /// <summary>The request held now, or null.</summary>
    public BrowserUnlockHeld? Held
    {
        get
        {
            ExpireIfDue();

            lock (_gate)
            {
                return _held;
            }
        }
    }

    /// <summary>Holds a browser's request to a locked keypaste, or says why not.</summary>
    /// <param name="ask">What the browser asked.</param>
    /// <param name="refusal">keypaste's own words for why it was not held, or empty.</param>
    /// <returns>The request held, or null.</returns>
    public BrowserUnlockHeld? TryHold(BrowserUnlockAsk ask, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(ask);

        ExpireIfDue();
        var now = _clock.GetUtcNow();
        refusal = string.Empty;

        if (BrowserIdentity.Of(ask.Browser) is not { } identity
            || Purpose(ask.Action) is not { } purpose
            || !WebOrigin.TryRead(ask.Url, out var page, out _))
        {
            refusal = "keypaste unlocks only for its own extension's requests on a web page";
            return null;
        }

        // With a vault unlocked the relay can attach to it, so nothing waits on an unlock that would never come.
        if (!EveryVaultLocked())
        {
            refusal = "a vault is unlocked in keypaste, so nothing is held for an unlock; ask again";
            return null;
        }

        if (!_pairings.Lists(ask.Pairing, identity, ask.IdentificationKey))
        {
            refusal = "this computer holds no pairing of that name for this browser and key";
            return null;
        }

        BrowserUnlockHeld held;

        lock (_gate)
        {
            if (_held is not null)
            {
                refusal = "keypaste is already unlocking for another request; finish or cancel it first";
                return null;
            }

            if (_refusals > 0 && now < _refusedAt + HoldBack(_refusals))
            {
                refusal = "an unlock for a browser was cancelled or left unanswered a moment ago; ask again later";
                return null;
            }

            held = new BrowserUnlockHeld(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), identity, ask.Pairing, page.Site ?? page.Host, purpose, now + Expiry, page.ToString());
            _held = held;
            _unlocked = null;
            _expiry?.Dispose();
            _expiry = _clock.CreateTimer(_ => ExpireIfDue(), null, Expiry, Timeout.InfiniteTimeSpan);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return held;
    }

    /// <summary>Where the request a token names stands.</summary>
    /// <param name="token">The held request's token.</param>
    /// <returns>Its state; <see cref="BrowserUnlockState.Gone"/> for a token that names nothing held.</returns>
    public BrowserUnlockState StateOf(string token)
    {
        ArgumentNullException.ThrowIfNull(token);

        ExpireIfDue();

        lock (_gate)
        {
            if (_unlocked is { } unlocked && FixedEquals(unlocked, token))
            {
                return BrowserUnlockState.Unlocked;
            }

            return _held is { } held && FixedEquals(held.Token, token) ? BrowserUnlockState.Waiting : BrowserUnlockState.Gone;
        }
    }

    /// <summary>A vault was unlocked while a request was held: the relay waiting on it finishes it, and nothing more is held.</summary>
    /// <remarks>A request already refused, closed or expired is not held, so an unlock done afterwards for any reason finishes nothing.</remarks>
    public void Unlocked()
    {
        ExpireIfDue();

        lock (_gate)
        {
            if (_held is not { } held)
            {
                return;
            }

            _unlocked = held.Token;
            _held = null;
            _refusals = 0;
            DisarmExpiry();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The person refused or closed the unlock: the request is let go at once, recorded, and the next held back.</summary>
    public void Refused() => LetGo(Audit.AuditMethod.Cancelled, "the person did not unlock keypaste for it", holdBack: true);

    /// <summary>keypaste locked or quit: the request is let go, holding nothing back.</summary>
    public void Locked() => LetGo(Audit.AuditMethod.VaultLocked, "keypaste locked before it was unlocked for it", holdBack: false);

    private void ExpireIfDue()
    {
        bool due;

        lock (_gate)
        {
            due = _held is { } held && _clock.GetUtcNow() >= held.Expires;
        }

        if (due)
        {
            LetGo(Audit.AuditMethod.TimedOut, "nobody unlocked keypaste for it in time", holdBack: true);
        }
    }

    private void LetGo(Audit.AuditMethod method, string why, bool holdBack)
    {
        BrowserUnlockHeld? ended;

        lock (_gate)
        {
            ended = _held;
            var hadUnlocked = _unlocked is not null;
            _held = null;
            _unlocked = null;
            DisarmExpiry();

            if (ended is null && !hadUnlocked)
            {
                return;
            }

            if (ended is not null && holdBack)
            {
                var now = method == Audit.AuditMethod.TimedOut ? ended.Expires : _clock.GetUtcNow();

                if (_refusals > 0 && now - (_refusedAt + HoldBack(_refusals)) >= LongestHoldBack)
                {
                    _refusals = 0;
                }

                _refusals++;
                _refusedAt = now;
            }
        }

        if (ended is not null)
        {
            Record(ended, method, why);
            Ended?.Invoke(this, ended);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Record(BrowserUnlockHeld held, Audit.AuditMethod method, string why)
    {
        try
        {
            if (_audit?.Invoke() is { } log)
            {
                log.TryAppend(Audit.RequestRecords.BrowserItem(held.Identity, held.Pairing, Audit.BrowserAct.Unlock, null, held.Origin, Audit.AuditDecision.Denied, method, $"did not {held.Purpose}: {why}", session: null, vault: null), out _);
            }
        }
        catch (ObjectDisposedException)
        {
            // The log closed as keypaste quit; the request is let go all the same.
        }
    }

    private void DisarmExpiry()
    {
        _expiry?.Dispose();
        _expiry = null;
    }

    private static TimeSpan HoldBack(int refusals) =>
        refusals > 7 ? LongestHoldBack : TimeSpan.FromTicks(Math.Min(FirstHoldBack.Ticks << (refusals - 1), LongestHoldBack.Ticks));

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));

    /// <summary>What each action the relay may hold would finish, or null for one it never holds.</summary>
    private static string? Purpose(string action) => action switch
    {
        "get-logins" or "get-login" => "fill your login",
        "get-totp" => "fill your one-time code",
        "generate-password" => "make a new password",
        "set-login" => "save your login",
        _ => null,
    };
}
