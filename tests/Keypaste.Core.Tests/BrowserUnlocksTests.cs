using System.Security.Cryptography;
using Keypaste.Core.Agents;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An unlock a browser asked for (THREATS.md T-69): held only for a pairing this computer lists, one at a time, bound to its
/// site and action, waiting in the one list beside agents' for 45 seconds (S-0008a), gone when refused, locked or expired, a refusal holding
/// the next back, and reached over the locked app's pipe.
/// </summary>
[Trait("Level", "Integration")]
public sealed class BrowserUnlocksTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-browser-unlocks-").FullName;
    private readonly ManualClock _clock = new();
    private readonly BrowserPairings _pairings;
    private readonly string _key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public BrowserUnlocksTests()
    {
        _pairings = BrowserPairings.In(_directory);
        using var vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), "correct horse battery staple");
        vault.Save();
        Assert.True(_pairings.TryAdd([new PairingVault(vault, edit => { edit(vault); vault.Save(); return AgentSave.Saved; })], "laptop", BrowserIdentity.ChromeWebStore, _key, _clock.GetUtcNow(), out var problem), problem);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_request_is_held_for_a_pairing_this_computer_lists_naming_the_browser_the_site_and_what_it_finishes()
    {
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock), _clock);

        var held = unlocks.TryHold(Ask(), Vault, out var refusal);

        Assert.NotNull(held);
        Assert.Empty(refusal);
        Assert.Equal(("fill github.com", "fill your login", "laptop"), (held.Asked, held.Purpose, held.Pairing));
        var row = Assert.Single(unlocks.Waiting.Waiting);
        Assert.Equal((held.Token, UnlockWaitKind.Browser, "laptop", "fill github.com", Vault.Path), (row.Token, row.Kind, row.Requester, row.Asked, row.Vault));
        Assert.True(row.WakesTheUnlock);
        Assert.Equal(TimeSpan.FromSeconds(45), held.Expires - _clock.GetUtcNow());
        Assert.Equal(BrowserUnlockState.Waiting, unlocks.StateOf(held.Token));
        Assert.DoesNotContain(_key, Ask().ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("chrome-extension://kabnajpeogcbndlfgibmhiichfkgpdla/", "someone", "https://github.com/", "get-logins")]
    [InlineData("chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/", "laptop", "https://github.com/", "get-logins")]
    [InlineData("chrome-extension://kabnajpeogcbndlfgibmhiichfkgpdla/", "laptop", "file:///etc/passwd", "get-logins")]
    [InlineData("chrome-extension://kabnajpeogcbndlfgibmhiichfkgpdla/", "laptop", "https://github.com/", "delete-entry")]
    public void Nothing_else_is_held(string browser, string pairing, string url, string action)
    {
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock), _clock);

        Assert.Null(unlocks.TryHold(new BrowserUnlockAsk(browser, pairing, _key, url, action), Vault, out var refusal));
        Assert.NotEmpty(refusal);
        Assert.Null(unlocks.TryHold(Ask() with { IdentificationKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }, Vault, out _));
    }

    [Fact]
    public void One_is_held_at_a_time_until_it_expires()
    {
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock), _clock);
        var first = unlocks.TryHold(Ask(), Vault, out _)!;

        var second = unlocks.TryHold(Ask() with { Url = "https://gitlab.com/" }, Vault, out var refusal);
        _clock.Advance(WaitingToUnlock.Expiry + BrowserUnlocks.FirstHoldBack);
        var afterExpiry = unlocks.TryHold(Ask() with { Url = "https://gitlab.com/" }, Vault, out _);

        Assert.Null(second);
        Assert.Contains("already unlocking", refusal, StringComparison.Ordinal);
        Assert.Equal(BrowserUnlockState.Gone, unlocks.StateOf(first.Token));
        Assert.Equal("gitlab.com", afterExpiry?.Site);
    }

    [Fact]
    public void An_unlock_finishes_only_the_held_request_and_a_refusal_holds_the_next_back_while_a_lock_does_not()
    {
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock), _clock);
        var held = unlocks.TryHold(Ask(), Vault, out _)!;

        unlocks.Waiting.Unlocked(Vault.Path);

        Assert.Equal(BrowserUnlockState.Unlocked, unlocks.StateOf(held.Token));
        Assert.Equal(BrowserUnlockState.Gone, unlocks.StateOf(new string('0', 32)));
        Assert.Null(unlocks.Held);

        var refused = unlocks.TryHold(Ask(), Vault, out _)!;
        unlocks.Refused();
        var heldBack = unlocks.TryHold(Ask(), Vault, out var why);
        _clock.Advance(BrowserUnlocks.FirstHoldBack);
        var locked = unlocks.TryHold(Ask(), Vault, out _)!;
        unlocks.Waiting.Lock();
        var afterLock = unlocks.TryHold(Ask(), Vault, out _);

        Assert.Equal(BrowserUnlockState.Gone, unlocks.StateOf(refused.Token));
        Assert.Null(heldBack);
        Assert.Contains("a moment ago", why, StringComparison.Ordinal);
        Assert.Equal(BrowserUnlockState.Gone, unlocks.StateOf(locked.Token));
        Assert.NotNull(afterLock);
    }

    /// <summary>What the person pressed in the page's list waits, ends and holds the next one back as the browser's own requests do, but only its own vault's unlock ends it.</summary>
    [Fact]
    public void A_press_in_the_pages_list_is_held_once_and_its_refusal_or_expiry_holds_every_browsers_request_back()
    {
        using var log = new OwnerLog(_directory);
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock, () => log.Log), _clock);
        var pressed = unlocks.TryAsk("Chrome", Vault, "add a login", out _);

        Assert.NotNull(pressed);
        Assert.Equal(pressed, unlocks.TryAsk("Chrome", Vault, "add a login", out _));
        Assert.NotEqual(pressed, unlocks.TryAsk("Chrome", Vault, "unlock vault", out _));
        unlocks.Waiting.Unlocked(Path.Combine(_directory, "other.kdbx"));
        Assert.Equal(UnlockWaitState.Waiting, unlocks.Waiting.StateOf(pressed));

        unlocks.Refused();

        Assert.Equal(UnlockWaitState.Gone, unlocks.Waiting.StateOf(pressed));
        Assert.All(log.Lines(), line => Assert.Equal("browser", line.GetProperty("actor").GetString()));
        Assert.Null(unlocks.TryAsk("Chrome", Vault, "add a login", out var pressedAgain));
        Assert.Null(unlocks.TryHold(Ask(), Vault, out var askedAgain));
        Assert.NotEmpty(pressedAgain);
        Assert.Equal(askedAgain, pressedAgain);
        _clock.Advance(BrowserUnlocks.LongestHoldBack);
        Assert.NotNull(unlocks.TryAsk("Chrome", Vault, "add a login", out _));
        _clock.Advance(WaitingToUnlock.Expiry);
        Assert.Null(unlocks.TryAsk("Chrome", Vault, "add a login", out _));
    }

    [Fact]
    public void An_unlock_left_to_expire_counts_as_a_refusal_and_each_refusal_holds_the_next_back_twice_as_long_up_to_an_hour()
    {
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock), _clock);
        var expired = unlocks.TryHold(Ask(), Vault, out _)!;

        _clock.Advance(WaitingToUnlock.Expiry);
        var heldBack = unlocks.TryHold(Ask(), Vault, out var why);
        _clock.Advance(BrowserUnlocks.FirstHoldBack);
        unlocks.TryHold(Ask(), Vault, out _);
        unlocks.Refused();
        _clock.Advance(BrowserUnlocks.FirstHoldBack);
        var stillHeldBack = unlocks.TryHold(Ask(), Vault, out _);
        _clock.Advance(BrowserUnlocks.FirstHoldBack);
        var afterTwo = unlocks.TryHold(Ask(), Vault, out _);

        Assert.Equal(BrowserUnlockState.Gone, unlocks.StateOf(expired.Token));
        Assert.Null(heldBack);
        Assert.Contains("a moment ago", why, StringComparison.Ordinal);
        Assert.Null(stillHeldBack);
        Assert.NotNull(afterTwo);

        for (var i = 0; i < 10; i++)
        {
            unlocks.Refused();
            _clock.Advance(BrowserUnlocks.LongestHoldBack);
            Assert.NotNull(unlocks.TryHold(Ask(), Vault, out _));
        }

        unlocks.Refused();
        _clock.Advance(BrowserUnlocks.LongestHoldBack - TimeSpan.FromSeconds(1));
        Assert.Null(unlocks.TryHold(Ask(), Vault, out _));
    }

    [Fact]
    public void A_refused_or_expired_unlock_is_told_to_the_app_and_recorded_without_its_key_and_a_later_unlock_finishes_neither()
    {
        using var log = new OwnerLog(_directory);
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock, () => log.Log), _clock);
        List<BrowserUnlockHeld> ended = [];
        unlocks.Waiting.Ended += (_, end) => ended.Add(end.Request.ForBrowser!);

        var refused = unlocks.TryHold(Ask(), Vault, out _)!;
        unlocks.Refused();
        _clock.Advance(BrowserUnlocks.LongestHoldBack);
        var expired = unlocks.TryHold(Ask() with { Url = "https://gitlab.com/" }, Vault, out _)!;
        _clock.Advance(WaitingToUnlock.Expiry);
        unlocks.Waiting.Unlocked(Vault.Path);

        Assert.Equal([refused, expired], ended);
        Assert.Equal(BrowserUnlockState.Gone, unlocks.StateOf(refused.Token));
        Assert.Equal(BrowserUnlockState.Gone, unlocks.StateOf(expired.Token));
        var lines = log.Lines();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line =>
        {
            Assert.Equal(("unlock", "denied", "laptop"), (line.GetProperty("args").GetProperty("field").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("client").GetProperty("label").GetString()));
        });
        Assert.Equal("cancelled", lines[0].GetProperty("method").GetString());
        Assert.EndsWith("on https://github.com:443", lines[0].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal("timed-out", lines[1].GetProperty("method").GetString());
        Assert.EndsWith("on https://gitlab.com:443", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_key, log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unlock_left_to_expire_is_let_go_when_its_time_runs_out_with_nobody_asking()
    {
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock), _clock);
        var ended = 0;
        unlocks.Waiting.Ended += (_, _) => ended++;
        unlocks.TryHold(Ask(), Vault, out _);

        _clock.Advance(WaitingToUnlock.Expiry);

        Assert.Equal(1, ended);
    }

    [Fact]
    public void Nothing_is_held_while_a_vault_is_unlocked()
    {
        var changed = 0;
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock), _clock, () => false);
        unlocks.Waiting.Changed += (_, _) => changed++;

        var held = unlocks.TryHold(Ask(), Vault, out var refusal);

        Assert.Null(held);
        Assert.Contains("unlocked", refusal, StringComparison.Ordinal);
        Assert.Null(unlocks.Held);
        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task An_app_with_a_vault_unlocked_answers_only_where_requests_stand_and_says_it_is_not_locked()
    {
        var name = BrowserUnlockEndpoint.NameFor(VaultIdentity.Of(_directory, Path.Combine(_directory, "vault.kdbx")));
        var locked = true;
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock), _clock, () => locked);
        var shown = 0;
        using var endpoint = BrowserUnlockEndpoint.Listen(name, Vault, unlocks, _ => shown++, _ => { });

        var whileLocked = await BrowserUnlockEndpoint.LockedAsync(name, Token);
        locked = false;
        var (token, refusal) = await BrowserUnlockEndpoint.AskAsync(name, Ask(), Token);
        var whileUnlocked = await BrowserUnlockEndpoint.LockedAsync(name, Token);

        Assert.True(whileLocked);
        Assert.False(whileUnlocked);
        Assert.Null(token);
        Assert.Contains("unlocked", refusal, StringComparison.Ordinal);
        Assert.Equal(0, shown);
        Assert.Null(await BrowserUnlockEndpoint.LockedAsync(BrowserUnlockEndpoint.NameFor(VaultIdentity.Of(_directory, Path.Combine(_directory, "other.kdbx"))), Token));
    }

    [Fact]
    public async Task The_relay_asks_and_follows_the_unlock_over_the_locked_app_s_pipe()
    {
        var unlocks = new BrowserUnlocks(_pairings, new WaitingToUnlock(_clock), _clock);
        var name = BrowserUnlockEndpoint.NameFor(VaultIdentity.Of(_directory, Path.Combine(_directory, "vault.kdbx")));
        BrowserUnlockHeld? shown = null;
        using (var endpoint = BrowserUnlockEndpoint.Listen(name, Vault, unlocks, held => shown = held, _ => { }))
        {
            var (token, refusal) = await BrowserUnlockEndpoint.AskAsync(name, Ask(), Token);
            var (second, busy) = await BrowserUnlockEndpoint.AskAsync(name, Ask(), Token);
            var waiting = await BrowserUnlockEndpoint.StateAsync(name, token!, Token);
            unlocks.Waiting.Unlocked(Vault.Path);
            var unlocked = await BrowserUnlockEndpoint.StateAsync(name, token!, Token);

            Assert.NotNull(token);
            Assert.Empty(refusal);
            Assert.Equal(token, shown?.Token);
            Assert.Null(second);
            Assert.Contains("already unlocking", busy, StringComparison.Ordinal);
            Assert.Equal(BrowserUnlockState.Waiting, waiting);
            Assert.Equal(BrowserUnlockState.Unlocked, unlocked);
            Assert.Equal(LockedAppEndpoint.NameFor(VaultIdentity.Of(_directory, Path.Combine(_directory, "vault.kdbx"))).Length, name.Length);
        }

        Assert.Equal((null, string.Empty), await BrowserUnlockEndpoint.AskAsync(name, Ask(), Token));
        Assert.Null(await BrowserUnlockEndpoint.StateAsync(name, "token", Token));
    }

    private VaultIdentity Vault => VaultIdentity.Of(_directory, Path.Combine(_directory, "vault.kdbx"));

    private BrowserUnlockAsk Ask() => new(BrowserIdentity.ChromeWebStore.Caller, "laptop", _key, "https://github.com/login", "get-logins");
}
