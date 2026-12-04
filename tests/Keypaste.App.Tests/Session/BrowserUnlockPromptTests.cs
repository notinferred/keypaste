using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Keypaste.App.Session;
using Keypaste.App.ViewModels;
using Keypaste.Core.Browser;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.App.Tests.Session;

/// <summary>
/// The unlock a paired browser's request puts up while every vault is locked (THREATS.md T-69), as the app wires it: the screen says
/// what the request would do; Not now, a cancelled Windows Hello or Touch ID, closing the window and the request expiring each let it
/// go at once, take the line down and stop keypaste handing back to the browser, and a later unlock finishes nothing.
/// </summary>
[Trait("Level", "Integration")]
public sealed class BrowserUnlockPromptTests : IDisposable
{
    private readonly TempVault _fixture = new();
    private readonly FakeQuickUnlockKeys _hello = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;
    private readonly BrowserUnlocks _unlocks;
    private readonly string _key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public BrowserUnlockPromptTests()
    {
        _fixture.RememberSelf();
        _session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: _fixture.Home, quickUnlock: _hello);
        var pairings = BrowserPairings.In(Directory.CreateTempSubdirectory("keypaste-browser-unlock-prompt-").FullName);
        var pairing = new JsonObject
        {
            ["name"] = "laptop",
            ["identity"] = BrowserIdentity.ChromeWebStore.Caller,
            ["created"] = "2026-12-03T10:00:00Z",
            ["key"] = BrowserPairings.KeyHash(_key),
            ["seals"] = new JsonObject(),
        };
        File.WriteAllText(pairings.Path, new JsonObject { ["v"] = 1, ["home"] = new string('a', 32), ["pairings"] = new JsonArray(pairing) }.ToJsonString());
        _unlocks = new BrowserUnlocks(pairings, _clock);
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public async Task Not_now_lets_the_request_go_at_once_takes_its_line_down_and_keypaste_no_longer_hands_back()
    {
        using var screen = await LockedScreenAsync();
        using var prompt = new BrowserUnlockPrompt(_unlocks, action => action());
        var held = Hold();

        prompt.Ask(screen, _fixture.Path_, held);

        Assert.Equal(held.Said, screen.BrowserAsk);
        Assert.Equal(_fixture.Path_, prompt.HandsBackTo);

        screen.NotNowCommand.Execute(null);

        Assert.Equal(BrowserUnlockState.Gone, _unlocks.StateOf(held.Token));
        Assert.False(screen.HasBrowserAsk);
        Assert.Null(prompt.HandsBackTo);
        _unlocks.Unlocked();
        Assert.Equal(BrowserUnlockState.Gone, _unlocks.StateOf(held.Token));
    }

    [Fact]
    public async Task A_cancelled_Windows_Hello_lets_the_request_go()
    {
        using var screen = await LockedScreenAsync();
        using var prompt = new BrowserUnlockPrompt(_unlocks, action => action());
        var held = Hold();
        prompt.Ask(screen, _fixture.Path_, held);
        _hello.Response = KeyOutcome.Cancelled;

        await screen.ResumeAsync();

        Assert.Equal(BrowserUnlockState.Gone, _unlocks.StateOf(held.Token));
        Assert.False(screen.HasBrowserAsk);
        Assert.Null(prompt.HandsBackTo);
    }

    [Fact]
    public async Task Closing_the_window_lets_the_request_go()
    {
        using var screen = await LockedScreenAsync();
        using var prompt = new BrowserUnlockPrompt(_unlocks, action => action());
        var held = Hold();
        prompt.Ask(screen, _fixture.Path_, held);

        prompt.WindowClosed();

        Assert.Equal(BrowserUnlockState.Gone, _unlocks.StateOf(held.Token));
        Assert.False(screen.HasBrowserAsk);
        Assert.Null(prompt.HandsBackTo);
    }

    [Fact]
    public async Task An_expired_request_takes_its_line_down_and_keypaste_no_longer_hands_back()
    {
        using var screen = await LockedScreenAsync();
        using var prompt = new BrowserUnlockPrompt(_unlocks, action => action());
        var held = Hold();
        prompt.Ask(screen, _fixture.Path_, held);

        _clock.Advance(BrowserUnlocks.Expiry);

        Assert.Equal(BrowserUnlockState.Gone, _unlocks.StateOf(held.Token));
        Assert.False(screen.HasBrowserAsk);
        Assert.Null(prompt.HandsBackTo);
    }

    [Fact]
    public async Task The_unlock_done_for_it_finishes_the_request_and_hands_back()
    {
        using var screen = await LockedScreenAsync();
        using var prompt = new BrowserUnlockPrompt(_unlocks, action => action());
        var held = Hold();
        prompt.Ask(screen, _fixture.Path_, held);

        await screen.ResumeAsync();
        _unlocks.Unlocked();

        Assert.True(_session.IsUnlocked);
        Assert.Equal(BrowserUnlockState.Unlocked, _unlocks.StateOf(held.Token));
        Assert.Equal(_fixture.Path_, prompt.HandsBackTo);
    }

    private BrowserUnlockHeld Hold() =>
        _unlocks.TryHold(new BrowserUnlockAsk(BrowserIdentity.ChromeWebStore.Caller, "laptop", _key, "https://github.com/login", "get-logins"), out var refusal)
            ?? throw new InvalidOperationException(refusal);

    private async Task<UnlockViewModel> LockedScreenAsync()
    {
        using (var model = new UnlockViewModel(_session, _fixture.Home, new FakeVaultFilePicker(), () => { }))
        {
            model.ClearPassword();

            foreach (var c in TempVault.Password)
            {
                model.Type(c);
            }

            await model.UnlockAsync();
        }

        _session.Lock(VaultLockReason.Manual);
        return new UnlockViewModel(_session, _fixture.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
    }
}
