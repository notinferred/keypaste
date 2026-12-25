using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Web;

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
    /// <summary>The request waits on the vault's unlock screen.</summary>
    Waiting = 0,

    /// <summary>A vault was unlocked for it, so the relay finishes its request.</summary>
    Unlocked = 1,

    /// <summary>Refused, closed, expired, locked or replaced: the request is not finished.</summary>
    Gone = 2,
}

/// <summary>The one unlock a browser asked for that keypaste holds, what its row says it is for, and its token.</summary>
/// <param name="Token">What the relay waiting on it names it by.</param>
/// <param name="Identity">The build that asked.</param>
/// <param name="Pairing">The pairing it named.</param>
/// <param name="Site">The tab's site, such as <c>github.com</c>.</param>
/// <param name="Purpose">What it would finish, in words a log line completes: <c>fill your login</c>.</param>
/// <param name="Expires">When it is no longer finished.</param>
/// <param name="Origin">The tab's origin, as <c>scheme://host:port</c>, which a line in the log names.</param>
public sealed record BrowserUnlockHeld(string Token, BrowserIdentity Identity, string Pairing, string Site, string Purpose, DateTimeOffset Expires, string Origin)
{
    /// <summary>What its row on the unlock screen says it asked: <c>fill github.com</c>.</summary>
    public string Asked { get; init; } = string.Empty;
}

/// <summary>
/// The requests a paired browser makes of a locked keypaste, which wait in <see cref="WaitingToUnlock"/> beside agents' and terminals'
/// and finish that request alone once a vault is unlocked for it (THREATS.md T-69): one held at a time, bound to its pairing, site and
/// action, and let go when the person refuses it, keypaste locks, or <see cref="WaitingToUnlock.Expiry"/> passes.
/// </summary>
/// <remarks>
/// <para>
/// A request is held only when the pairings file lists its pairing for its build and key; with no vault unlocked nothing can vouch
/// for it, so it is proven again, and the request decided under every rule of an unlocked vault, once one is.
/// </para>
/// <para>
/// A refusal, and a request left to expire, holds the next back for <see cref="FirstHoldBack"/>, then twice as long each time again up
/// to <see cref="LongestHoldBack"/>, starting again from a minute once that long passes without one, so whoever holds a pairing's key
/// cannot keep the unlock, and the Windows Hello or Touch ID its row asks at once, in front of the person. Each is recorded by the
/// waiting list, naming the pairing and the page's origin and never its key, whose <see cref="WaitingToUnlock.Ended"/> tells the app so
/// it stops handing back to the browser.
/// </para>
/// <para>
/// The relay holds the request itself and finishes it after the unlock: nothing here releases or writes anything but the log line.
/// </para>
/// </remarks>
public sealed class BrowserUnlocks
{
    /// <summary>How long the first refusal, or request left to expire, holds the next browser's request back.</summary>
    public static readonly TimeSpan FirstHoldBack = TimeSpan.FromMinutes(1);

    /// <summary>The longest a refusal holds the next browser's request back.</summary>
    public static readonly TimeSpan LongestHoldBack = TimeSpan.FromHours(1);

    private const string _heldBack = "an unlock for a browser was cancelled or left unanswered a moment ago; ask again later";

    private readonly BrowserPairings _pairings;
    private readonly TimeProvider _clock;
    private readonly Func<bool> _everyVaultLocked;
    private readonly Lock _gate = new();
    private int _refusals;
    private DateTimeOffset _refusedAt;

    /// <summary>Holds nothing until a browser asks.</summary>
    /// <param name="pairings">This computer's pairings file.</param>
    /// <param name="waiting">The list a held request waits in, beside agents' and terminals'.</param>
    /// <param name="clock">What time it is.</param>
    /// <param name="everyVaultLocked">Whether every vault open in the app is locked now; null for always.</param>
    public BrowserUnlocks(BrowserPairings pairings, WaitingToUnlock waiting, TimeProvider clock, Func<bool>? everyVaultLocked = null)
    {
        _everyVaultLocked = everyVaultLocked ?? (() => true);
        _pairings = pairings ?? throw new ArgumentNullException(nameof(pairings));
        Waiting = waiting ?? throw new ArgumentNullException(nameof(waiting));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        Waiting.Ended += OnEnded;
    }

    /// <summary>The list a held request waits in.</summary>
    public WaitingToUnlock Waiting { get; }

    /// <summary>Whether every vault open in the app is locked now.</summary>
    public bool EveryVaultLocked => _everyVaultLocked();

    /// <summary>The request held now, or null.</summary>
    public BrowserUnlockHeld? Held => Waiting.Waiting.Select(request => request.ForBrowser).FirstOrDefault(held => held is not null);

    /// <summary>Holds a browser's request to a locked keypaste on <paramref name="vault"/>'s unlock, or says why not.</summary>
    /// <param name="ask">What the browser asked.</param>
    /// <param name="vault">The vault whose endpoint it arrived on.</param>
    /// <param name="refusal">keypaste's own words for why it was not held, or empty.</param>
    /// <returns>The request held, or null.</returns>
    public BrowserUnlockHeld? TryHold(BrowserUnlockAsk ask, VaultIdentity vault, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(vault);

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
        if (!EveryVaultLocked)
        {
            refusal = "a vault is unlocked in keypaste, so nothing is held for an unlock; ask again";
            return null;
        }

        if (!_pairings.Lists(ask.Pairing, identity, ask.IdentificationKey))
        {
            refusal = "this computer holds no pairing of that name for this browser and key";
            return null;
        }

        lock (_gate)
        {
            if (Held is not null)
            {
                refusal = "keypaste is already unlocking for another request; finish or cancel it first";
                return null;
            }

            if (IsHeldBack(now))
            {
                refusal = _heldBack;
                return null;
            }

            var site = page.Site ?? page.Host;
            var held = new BrowserUnlockHeld(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), identity, ask.Pairing, site, purpose.Finishes, now + WaitingToUnlock.Expiry, page.ToString())
            {
                Asked = $"{purpose.Asks} {site}",
            };

            return Waiting.TryAdd(UnlockWaitKind.Browser, ask.Pairing, vault, held.Asked, held, out refusal) is { } added ? held with { Expires = added.Expires } : null;
        }
    }

    /// <summary>
    /// Holds what the person pressed in keypaste's list on a page, which a relay attached to an open vault passed on, until
    /// <paramref name="vault"/> is unlocked. Pressed again while it waits, it is the same request.
    /// </summary>
    /// <param name="browser">The browser.</param>
    /// <param name="vault">The locked vault.</param>
    /// <param name="asked">What was pressed, starting with its verb.</param>
    /// <param name="refusal">keypaste's own words for why it was not held, or empty.</param>
    /// <returns>The request's token, or null while a refusal or an expiry holds a browser's requests back, or the list is full.</returns>
    public string? TryAsk(string browser, VaultIdentity vault, string asked, out string refusal)
    {
        ArgumentNullException.ThrowIfNull(vault);
        refusal = string.Empty;

        lock (_gate)
        {
            if (Waiting.Waiting.FirstOrDefault(request => request is { Kind: UnlockWaitKind.Browser, ForBrowser: null } && request.VaultKey == vault.Key && request.Requester == browser && request.Asked == asked) is { } same)
            {
                return same.Token;
            }

            if (IsHeldBack(_clock.GetUtcNow()))
            {
                refusal = _heldBack;
                return null;
            }

            return Waiting.TryAdd(UnlockWaitKind.Browser, browser, vault, asked, out refusal)?.Token;
        }
    }

    /// <summary>Where the request a token names stands.</summary>
    /// <param name="token">The held request's token.</param>
    /// <returns>Its state; <see cref="BrowserUnlockState.Gone"/> for a token that names nothing held.</returns>
    public BrowserUnlockState StateOf(string token) => Waiting.StateOf(token) switch
    {
        UnlockWaitState.Waiting => BrowserUnlockState.Waiting,
        UnlockWaitState.Unlocked => BrowserUnlockState.Unlocked,
        _ => BrowserUnlockState.Gone,
    };

    /// <summary>The person refused or closed the unlock: a browser's requests are let go at once, recorded, and the next held back.</summary>
    public void Refused()
    {
        foreach (var request in Waiting.Waiting.Where(request => request.WakesTheUnlock))
        {
            Waiting.Refuse(request.Token);
        }
    }

    private void OnEnded(object? sender, UnlockWaitEnded ended)
    {
        if (ended.Request.Kind != UnlockWaitKind.Browser)
        {
            return;
        }

        lock (_gate)
        {
            if (ended.End == UnlockWaitEnd.Unlocked)
            {
                _refusals = 0;
            }
            else if (ended.End is UnlockWaitEnd.Refused or UnlockWaitEnd.Expired)
            {
                var now = ended.End == UnlockWaitEnd.Expired ? ended.Request.Expires : _clock.GetUtcNow();

                if (_refusals > 0 && now - (_refusedAt + HoldBack(_refusals)) >= LongestHoldBack)
                {
                    _refusals = 0;
                }

                _refusals++;
                _refusedAt = now;
            }
        }
    }

    private bool IsHeldBack(DateTimeOffset now) => _refusals > 0 && now < _refusedAt + HoldBack(_refusals);

    private static TimeSpan HoldBack(int refusals) =>
        refusals > 7 ? LongestHoldBack : TimeSpan.FromTicks(Math.Min(FirstHoldBack.Ticks << (refusals - 1), LongestHoldBack.Ticks));

    /// <summary>What each action the relay may hold would finish, and how its row says it, or null for one it never holds.</summary>
    private static (string Finishes, string Asks)? Purpose(string action) => action switch
    {
        "get-logins" or "get-login" => ("fill your login", "fill"),
        "get-totp" => ("fill your one-time code", "fill a code on"),
        "generate-password" => ("make a new password", "make a password on"),
        "set-login" => ("save your login", "save a login on"),
        _ => null,
    };
}
