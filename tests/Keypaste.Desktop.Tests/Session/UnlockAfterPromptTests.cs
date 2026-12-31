using System.Reflection;
using Keypaste.Core;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Core.Upgrades;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Messages.Ipc;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The prompt after the master password, which sets Touch ID or Windows Hello up for the next lock, is part of the unlock (THREATS.md T-44):
/// until the person answers it the vault is locked to the window, agents, terminals and browsers alike, then it opens once for them all
/// whatever they answered, and a lock that comes while it waits wins.
/// </summary>
[Trait("Level", "UI")]
public sealed class UnlockAfterPromptTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly TempVault _fixture = new();
    private readonly FakeQuickUnlockKeys _touchId = new(MachineQuickUnlock.TouchIdName);
    private readonly ManualClock _clock = new(AppClock.Start);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(nameof(KeyOutcome.Released), true)]
    [InlineData(nameof(KeyOutcome.Cancelled), false)]
    [InlineData(nameof(KeyOutcome.Failed), false)]
    public Task Requests_keep_waiting_and_nothing_is_served_until_the_answer_then_the_vault_opens_once(string answer, bool kept) => HeadlessSession.On(async () =>
    {
        using var vaults = Vaults();
        var session = vaults.InView.Session;
        var opened = 0;
        session.Opened += (_, _) => Interlocked.Increment(ref opened);
        var landed = 0;
        using var list = new WaitingList(vaults, new WaitingToUnlock(_clock), _clock, _ => { });
        using var form = Form(session, () => landed++);
        list.Watch(form);
        var agent = await AskAsync(UnlockWaitKind.Agent);
        using var prompt = new HeldPrompt(_touchId);

        var unlocking = UnlockAsync(form);
        await Until(() => prompt.IsUp && form.IsKeepingQuickUnlock);

        Assert.Equal((0, 0, false), (Volatile.Read(ref opened), landed, session.IsUnlocked));
        Assert.Empty(vaults.Unlocked);
        Assert.IsType<AuthorityStatus.Locked>(vaults.InView.Authority.Status);
        Assert.False(ApproverEndpoint.MayListen(ApproverEndpoint.Resolve(null, null, Identity.Key)!), "agents were served while the prompt waited");
        Assert.Equal(UnlockWaitState.Waiting, await LockedAppEndpoint.StateAsync(Name, agent, Token));

        // The terminal is told the vault is locked, as before the unlock, and waits like the agent.
        var terminal = await AskAsync(UnlockWaitKind.Terminal);
        Assert.Equal(UnlockWaitState.Waiting, list.StateOf(terminal));
        Assert.Equal(0, form.MaskedLength);
        Assert.False(VaultClaim.TryAcquire(_fixture.Home, _fixture.Path_, OwnerKind.DesktopApp, out _, out _, out _), "another process could take a vault being unlocked");

        prompt.Answer(Enum.Parse<KeyOutcome>(answer));
        await unlocking;

        Assert.Equal((1, 1, true), (Volatile.Read(ref opened), landed, session.IsUnlocked));
        Assert.Equal((UnlockWaitState.Unlocked, UnlockWaitState.Unlocked), (list.StateOf(agent), list.StateOf(terminal)));
        Assert.IsType<AuthorityStatus.Serving>(vaults.InView.Authority.Status);
        Assert.Equal((kept, false), (session.CanResume(_fixture.Path_), form.IsKeepingQuickUnlock));
    });

    [Fact]
    public Task A_request_still_expires_while_the_prompt_waits() => HeadlessSession.On(async () =>
    {
        using var vaults = Vaults();
        using var list = new WaitingList(vaults, new WaitingToUnlock(_clock), _clock, _ => { });
        using var form = Form(vaults.InView.Session);
        list.Watch(form);
        var token = await AskAsync(UnlockWaitKind.Agent);
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = UnlockAsync(form);
        await Until(() => prompt.IsUp);

        _clock.Advance(WaitingToUnlock.Expiry);

        Assert.Equal(UnlockWaitState.Gone, await LockedAppEndpoint.StateAsync(Name, token, Token));
        prompt.Answer();
        await unlocking;
        Assert.True(vaults.InView.Session.IsUnlocked);
        Assert.Equal(UnlockWaitState.Gone, list.StateOf(token) ?? UnlockWaitState.Gone);
    });

    /// <summary>Every way the app locks: the lock ends the unlock at once, while the prompt is still up, and the later answer opens and keeps nothing.</summary>
    [Theory]
    [InlineData(nameof(VaultLockReason.Manual))]
    [InlineData(nameof(VaultLockReason.Idle))]
    [InlineData(nameof(VaultLockReason.Slept))]
    [InlineData(nameof(VaultLockReason.ScreenLocked))]
    [InlineData(nameof(VaultLockReason.Closed))]
    [InlineData(nameof(VaultLockReason.Requested))]
    [InlineData(nameof(VaultLockReason.Shutdown))]
    public Task A_lock_while_the_prompt_waits_wins_over_the_answer(string why) => HeadlessSession.On(async () =>
    {
        var reason = Enum.Parse<VaultLockReason>(why);
        using var session = NewSession();
        var opened = 0;
        session.Opened += (_, _) => Interlocked.Increment(ref opened);
        var landed = 0;
        using var form = Form(session, () => landed++);
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = UnlockAsync(form);
        await Until(() => prompt.IsUp);
        var (vault, parts) = Asked(session);
        _ = vault.ReadUses();
        parts.ToBytes().AsSpan().Clear();

        // The idle lock is the session's own, counted while the prompt waits.
        if (reason == VaultLockReason.Idle)
        {
            _clock.Advance(session.IdleTimeout);
        }
        else if (reason == VaultLockReason.Shutdown)
        {
            session.Dispose();
        }
        else
        {
            await session.LockAsync(reason);
        }

        Assert.True(VaultClaim.TryAcquire(_fixture.Home, _fixture.Path_, OwnerKind.DesktopApp, out var claim, out _, out _), "the lock left the vault claimed");
        claim.Dispose();
        Assert.Throws<ObjectDisposedException>(() => vault.ReadUses());
        Assert.Throws<ObjectDisposedException>(parts.ToBytes);

        // The form is the locked one again while the system's prompt is still up, since an answer to it does nothing now.
        await unlocking.WaitAsync(_wait, Token);
        Assert.Equal((false, false, 0, string.Empty), (form.IsKeepingQuickUnlock, form.Busy, form.MaskedLength, form.Message));

        prompt.Answer();
        await Until(() => _touchId.Forgotten > 0);

        Assert.Equal((0, 0, false), (Volatile.Read(ref opened), landed, session.IsUnlocked));
        Assert.Equal((false, 0), (session.CanResume(_fixture.Path_), _touchId.Kept));
        Assert.Equal((0, string.Empty, false, false), (form.MaskedLength, form.Message, form.IsKeepingQuickUnlock, form.OffersQuickUnlock));

        if (reason != VaultLockReason.Shutdown)
        {
            await UnlockAsync(form);
            Assert.Equal((1, 1, true), (Volatile.Read(ref opened), landed, session.IsUnlocked));
        }
    });

    /// <summary>The copy an earlier unlock kept is left or dropped as any lock leaves or drops it; the one being made never survives.</summary>
    [Theory]
    [InlineData(nameof(VaultLockReason.Manual))]
    [InlineData(nameof(VaultLockReason.Idle))]
    [InlineData(nameof(VaultLockReason.Closed))]
    [InlineData(nameof(VaultLockReason.Slept))]
    [InlineData(nameof(VaultLockReason.ScreenLocked))]
    [InlineData(nameof(VaultLockReason.Requested))]
    [InlineData(nameof(VaultLockReason.Replaced))]
    [InlineData(nameof(VaultLockReason.AccessChanged))]
    [InlineData(nameof(VaultLockReason.ReloadRefused))]
    public Task An_earlier_copy_goes_or_stays_as_the_lock_allows(string why) => HeadlessSession.On(async () =>
    {
        var reason = Enum.Parse<VaultLockReason>(why);
        using var session = NewSession();
        using var form = Form(session);
        await UnlockAsync(form);
        await session.LockAsync(VaultLockReason.Manual);
        var earlier = session.QuickUnlock!.SealedFor(Identity);
        Assert.NotNull(earlier);
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = UnlockAsync(form);
        await Until(() => prompt.IsUp);

        await session.LockAsync(reason);
        await unlocking;
        var forgotten = _touchId.Forgotten;
        prompt.Answer();
        await Until(() => _touchId.Forgotten > forgotten);

        var stays = AppVaultSession.AllowsQuickResume(reason);
        Assert.False(session.IsUnlocked);
        Assert.Equal((stays, stays), (session.CanResume(_fixture.Path_), form.Resumable));
        Assert.Equal(stays ? earlier : null, session.QuickUnlock.SealedFor(Identity));
        Assert.Equal(stays ? 1 : 0, _touchId.Kept);
    });

    /// <summary>A person starting over on a new form, as one built after another vault's lock is, takes the place of an unlock still asking.</summary>
    [Fact]
    public Task A_second_unlock_takes_the_place_of_one_still_asking() => HeadlessSession.On(async () =>
    {
        using var session = NewSession();
        var opened = 0;
        session.Opened += (_, _) => Interlocked.Increment(ref opened);
        using var form = Form(session);
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = UnlockAsync(form);
        await Until(() => prompt.IsUp);
        var (vault, parts) = Asked(session);
        _touchId.WhileAsking = null;

        using var again = Form(session);
        await UnlockAsync(again, "not-the-password");
        Assert.True(session.CanLock, "a wrong password ended the unlock still asking");
        await UnlockAsync(again);
        Assert.Throws<ObjectDisposedException>(() => vault.ReadUses());
        Assert.Throws<ObjectDisposedException>(parts.ToBytes);
        var kept = session.QuickUnlock!.SealedFor(Identity);
        await unlocking;
        prompt.Answer();
        await Until(() => _touchId.Forgotten > 0);

        Assert.Equal((1, true, 1), (Volatile.Read(ref opened), session.IsUnlocked, _touchId.Kept));
        Assert.Equal(kept, session.QuickUnlock.SealedFor(Identity));
        Assert.False(VaultClaim.TryAcquire(_fixture.Home, _fixture.Path_, OwnerKind.DesktopApp, out _, out _, out _), "the open vault lost its claim");
    });

    /// <summary>A person who locked can unlock again though the system's earlier prompt, which keypaste can't take down, is still up.</summary>
    [Fact]
    public Task After_a_lock_the_same_form_unlocks_again_under_the_earlier_prompt() => HeadlessSession.On(async () =>
    {
        using var session = NewSession();
        var landed = 0;
        using var form = Form(session, () => landed++);
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = UnlockAsync(form);
        await Until(() => prompt.IsUp);
        await session.LockAsync(VaultLockReason.Manual);
        await unlocking.WaitAsync(_wait, Token);
        _touchId.WhileAsking = null;

        await UnlockAsync(form);
        var kept = session.QuickUnlock!.SealedFor(Identity);
        prompt.Answer();
        await Until(() => _touchId.Forgotten > 0);

        Assert.Equal((true, 1, false), (session.IsUnlocked, landed, form.Busy));
        Assert.Equal(kept, session.QuickUnlock.SealedFor(Identity));
    });

    /// <summary>A second prompt for the vault shares the first's claim, which a lock gives back: its answer opens nothing, and a vault it no longer holds is not an error.</summary>
    [Fact]
    public async Task A_quick_unlock_of_a_vault_already_asking_opens_nothing_after_a_lock()
    {
        using var session = NewSession();
        Assert.Equal(UnlockOutcome.Opened, Open(session));
        session.Lock(VaultLockReason.Manual);
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = Task.Run(() => Open(session), Token);
        await Eventually.HoldsAsync(() => _touchId.Asked == 2, _wait, "the password unlock asked nothing");
        var resuming = Task.Run(() => session.TryResume(_fixture.Path_), Token);
        await Eventually.HoldsAsync(() => _touchId.Asked == 3, _wait, "the quick unlock asked nothing");

        session.Lock(VaultLockReason.Manual);
        prompt.Answer();

        Assert.Equal(UnlockOutcome.LockedMeanwhile, await resuming);
        Assert.Equal(UnlockOutcome.LockedMeanwhile, await unlocking);
        Assert.False(session.IsUnlocked);
        Assert.Equal(UnlockOutcome.Opened, session.TryResume(_fixture.Path_));
    }

    /// <summary>A prompt that throws instead of answering, as no known one does, still leaves nothing in memory and the vault free.</summary>
    [Fact]
    public async Task A_prompt_that_throws_wipes_what_it_asked_about()
    {
        using var session = NewSession();
        (Vault Vault, VaultKeyParts Parts, bool Answered)? asked = null;
        _touchId.WhileAsking = () =>
        {
            asked = AskedNow(session);
            throw new InvalidOperationException("the prompt broke");
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() => Open(session), Token));

        Assert.Throws<ObjectDisposedException>(() => asked!.Value.Vault.ReadUses());
        Assert.Throws<ObjectDisposedException>(asked!.Value.Parts.ToBytes);
        Assert.Equal((false, false), (session.CanLock, session.IsUnlocked));
        AssertFree();
        _touchId.WhileAsking = null;
        Assert.Equal(UnlockOutcome.Opened, Open(session));
    }

    /// <summary>A prompt a lock ended can throw later, while a newer unlock asks: the newer one is not its to end.</summary>
    [Fact]
    public async Task An_old_prompt_that_throws_after_a_lock_leaves_the_newer_unlock_asking()
    {
        using var session = NewSession();
        using var old = new ManualResetEventSlim();
        _touchId.WhileAsking = () =>
        {
            old.Wait(_wait);
            throw new InvalidOperationException("the prompt broke");
        };
        var first = Task.Run(() => Open(session), Token);
        await Eventually.HoldsAsync(() => _touchId.Asked == 1, _wait, "the first unlock asked nothing");
        session.Lock(VaultLockReason.Manual);
        using var prompt = new HeldPrompt(_touchId);
        var second = Task.Run(() => Open(session), Token);
        await Eventually.HoldsAsync(() => prompt.IsUp, _wait, "the second unlock asked nothing");

        old.Set();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);

        Assert.True(session.CanLock, "the old prompt ended the newer unlock");
        prompt.Answer();
        Assert.Equal(UnlockOutcome.Opened, await second);
        Assert.True(session.CanResume(_fixture.Path_));
    }

    /// <summary>Once the person has answered, the vault is on its way to opening, which reads it and wipes it if a lock refuses it: the lock drops the copy alone.</summary>
    [Fact]
    public async Task A_lock_just_after_the_answer_leaves_the_vault_to_the_opening_and_drops_the_copy()
    {
        using var session = NewSession();
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = Task.Run(() => Open(session), Token);
        await Eventually.HoldsAsync(() => prompt.IsUp, _wait, "the unlock asked nothing");
        SetAnswered(session);
        var (vault, _, answered) = AskedNow(session);
        Assert.True(answered);

        session.Lock(VaultLockReason.Requested);

        _ = vault.ReadUses();
        prompt.Answer();
        await unlocking;
        Assert.Equal((false, false), (session.IsUnlocked, session.CanResume(_fixture.Path_)));
        vault.Dispose();
    }

    [Fact]
    public async Task A_lock_while_the_prompt_waits_wipes_the_YubiKeys_answer_too()
    {
        var device = new SoftwareYubiKey(Convert.FromHexString("5a6b7c8d9e0f112233445566778899aabbccddee"));
        var path = Path.Combine(_fixture.Home, "yubikey.kdbx");
        using (var key = new HardwareKey(device, 2))
        using (var created = ClaimedVault.CreateWith(path, TempVault.Password, null, key))
        {
            created.Save();
        }

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home, hardwareKeys: device, quickUnlock: _touchId);
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = Task.Run(() => Open(session, path, 2), Token);
        await Eventually.HoldsAsync(() => prompt.IsUp, _wait, "the unlock asked nothing");
        var asked = AskedOf<HardwareKey>(session, "HardwareKey");
        _ = asked.Respond(new byte[HardwareKey.ChallengeLength]);

        session.Lock(VaultLockReason.Manual);

        Assert.Throws<ObjectDisposedException>(() => asked.Respond(new byte[HardwareKey.ChallengeLength]));
        prompt.Answer();
        Assert.Equal(UnlockOutcome.LockedMeanwhile, await unlocking);
    }

    /// <summary>The vault left alone still finishes its own save after its idle lock, which locks the others: their unlocks end before that save does.</summary>
    [Fact]
    public async Task While_the_vault_locked_by_idleness_is_still_saving_the_unlock_of_another_has_ended()
    {
        using var vaults = Vaults();
        var saving = vaults.InView.Session;
        Assert.Equal(UnlockOutcome.Opened, Open(saving));
        var askedPath = Copy("asked.kdbx");
        var asking = vaults.Add(askedPath).Session;
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = Task.Run(() => Open(asking, askedPath), Token);
        await Eventually.HoldsAsync(() => prompt.IsUp, _wait, "the unlock asked nothing");
        using var save = new ManualResetEventSlim();
        using var begun = new ManualResetEventSlim();
        var written = saving.WriteAsync(_ => { begun.Set(); save.Wait(_wait); return false; }, changed => changed);
        Assert.True(begun.Wait(_wait, Token), "the write never began");

        var locking = saving.LockAsync(VaultLockReason.Idle);

        try
        {
            await Eventually.HoldsAsync(() => !asking.CanLock, TimeSpan.FromSeconds(3), "the unlock still waited for its answer while the idle vault saved");
            Assert.False(saving.IsUnlocked);
            Assert.False(saving.LockFinished.IsCompleted, "nothing was still saving");
            prompt.Answer();
            Assert.Equal(UnlockOutcome.LockedMeanwhile, await unlocking);
        }
        finally
        {
            save.Set();
            await written;
            await locking;
        }

        Assert.Empty(vaults.Unlocked);
    }

    /// <summary>A vault that locks alone, though it saves first, leaves another's unlock to its answer.</summary>
    [Fact]
    public async Task A_vault_closed_alone_ends_no_other_vaults_unlock()
    {
        using var vaults = Vaults();
        Assert.Equal(UnlockOutcome.Opened, Open(vaults.InView.Session));
        var askedPath = Copy("asked.kdbx");
        var asking = vaults.Add(askedPath).Session;
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = Task.Run(() => Open(asking, askedPath), Token);
        await Eventually.HoldsAsync(() => prompt.IsUp, _wait, "the unlock asked nothing");

        vaults.LockAlone(vaults.InView);
        prompt.Answer();

        Assert.Equal(UnlockOutcome.Opened, await unlocking);
    }

    /// <summary>One unlock ended by its own idle lock had no vault open, so no other vault locks with it and another's unlock goes on.</summary>
    [Fact]
    public async Task An_unlock_ended_by_its_idle_lock_ends_no_other_vaults_unlock()
    {
        using var vaults = Vaults();
        var idle = vaults.InView.Session;
        var otherPath = Copy("asked.kdbx");
        var other = vaults.Add(otherPath).Session;

        // Windows refuses to replace the settings file both unlocks share while the other reads it.
        idle.TurnedOnEarlier(_fixture.Path_);
        other.TurnedOnEarlier(otherPath);
        using var prompt = new HeldPrompt(_touchId);
        var first = Task.Run(() => idle.TryUnlock(_fixture.Path_, TempVault.Password), Token);
        var second = Task.Run(() => other.TryUnlock(otherPath, TempVault.Password), Token);
        await Eventually.HoldsAsync(
            () => _touchId.Asked == 2 || first.IsCompleted || second.IsCompleted,
            _wait,
            () => $"only {_touchId.Asked} of the two unlocks asked");
        Assert.False(first.IsCompleted || second.IsCompleted, "an unlock ended before both had asked");

        idle.Lock(VaultLockReason.Idle);
        prompt.Answer();

        Assert.Equal((UnlockOutcome.LockedMeanwhile, UnlockOutcome.Opened), (await first, await second));
    }

    /// <summary><c>keypaste lock</c> while the key is still being checked, a YubiKey's touch the longest of it: the unlock it finds under way opens nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Keypaste_lock_ends_an_unlock_whose_key_is_still_being_checked(bool waitingForTouch) => HeadlessSession.On(async () =>
    {
        var device = new SoftwareYubiKey(Convert.FromHexString("5a6b7c8d9e0f112233445566778899aabbccddee")) { RequiresTouch = true };
        var path = Path.Combine(_fixture.Home, "yubikey.kdbx");
        using (var key = new HardwareKey(device, 2))
        using (var created = ClaimedVault.CreateWith(path, TempVault.Password, null, key))
        {
            created.Save();
        }

        using var vaults = Vaults(() => new(CheapKeyDerivation.Policy, _clock, home: _fixture.Home, hardwareKeys: device, quickUnlock: _touchId));
        using var list = new WaitingList(vaults, new WaitingToUnlock(_clock), _clock, _ => { });
        var session = vaults.InView.Session;
        using var form = Form(session, path: path);
        list.Watch(form);
        var name = LockedAppEndpoint.NameFor(VaultIdentity.Of(_fixture.Home, path));
        Assert.False(await LockedAppEndpoint.LockAsync(name, Token), "there was an unlock to end before one began");
        device.NeverTouched = waitingForTouch;
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var locked = new ManualResetEventSlim();
        session.WaitingForTouch += (_, waiting) =>
        {
            // With the key touched, the unlock is held here, between the touch and the file's opening, until the lock has come.
            if (waiting == waitingForTouch && reached.TrySetResult() && !waiting)
            {
                locked.Wait(_wait);
            }
        };

        var unlocking = Task.Run(() => Open(session, path, 2), Token);
        await reached.Task.WaitAsync(_wait, Token);
        var ended = await LockedAppEndpoint.LockAsync(name, Token);
        locked.Set();
        var outcome = await unlocking.WaitAsync(_wait, Token);
        device.NeverTouched = false;

        Assert.True(ended, "keypaste lock found nothing to lock");
        Assert.NotEqual(UnlockOutcome.Opened, outcome);
        Assert.Equal((false, 0), (session.IsUnlocked, _touchId.Asked));
        Assert.False(await LockedAppEndpoint.LockAsync(name, Token), "an unlock that ended was still found");
        Assert.Equal(UnlockOutcome.Opened, await Task.Run(() => Open(session, path, 2), Token));
    });

    /// <summary>A place whose own try at the vault is about to be refused holds it too, so the command locks every one, never the first alone.</summary>
    [Fact]
    public void Keypaste_lock_locks_every_place_that_holds_the_vault()
    {
        using var vaults = Vaults();
        var trying = vaults.InView.Session;
        var open = vaults.Add().Session;
        Assert.Equal(UnlockOutcome.Opened, Open(open));
        var under = typeof(AppVaultSession).GetField("_opening", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(trying)!;
        Assert.True((bool)under.GetType().GetMethod("TryAdd")!.Invoke(under, [new object(), VaultIdentity.Of(_fixture.Home, _fixture.Path_)])!);
        Assert.True(trying.Holds(_fixture.Path_));

        Assert.True(vaults.LockRequested(_fixture.Path_), "keypaste lock found nothing to lock");

        Assert.False(open.IsUnlocked, "keypaste lock said locked and the vault stayed open");
        Assert.Empty(vaults.Unlocked);
    }

    /// <summary>The same command while Touch ID is asked in place of the password: its answer opens nothing, and it can't open the vault again.</summary>
    [Fact]
    public Task Keypaste_lock_ends_a_quick_unlock_still_asking() => HeadlessSession.On(async () =>
    {
        using var vaults = Vaults();
        using var list = new WaitingList(vaults, new WaitingToUnlock(_clock), _clock, _ => { });
        var session = vaults.InView.Session;
        using var form = Form(session);
        list.Watch(form);
        Assert.Equal(UnlockOutcome.Opened, Open(session));
        session.Lock(VaultLockReason.Manual);
        await Until(() => ApproverEndpoint.MayListen(Name));
        using var prompt = new HeldPrompt(_touchId);
        var resuming = Task.Run(() => session.TryResume(_fixture.Path_), Token);
        await Until(() => prompt.IsUp);

        Assert.True(await LockedAppEndpoint.LockAsync(Name, Token), "keypaste lock found nothing to lock");
        prompt.Answer();

        Assert.Equal(UnlockOutcome.LockedMeanwhile, await resuming);
        Assert.Equal((false, false), (session.IsUnlocked, session.CanResume(_fixture.Path_)));
    });

    /// <summary>A lock of every vault ends the unlocks under way before it waits for any vault's saves, so the answer can't open one while another is saving.</summary>
    [Theory]
    [InlineData("lock")]
    [InlineData("quit")]
    [InlineData("idle")]
    public async Task While_one_vault_is_still_saving_a_lock_of_all_has_ended_the_unlock_of_another(string how)
    {
        var vaults = Vaults();
        var first = vaults.InView.Session;
        Assert.Equal(UnlockOutcome.Opened, Open(first));
        var saving = vaults.Add(Copy("saving.kdbx")).Session;
        Assert.Equal(UnlockOutcome.Opened, Open(saving, Path.Combine(_fixture.Home, "saving.kdbx")));
        var askedPath = Copy("asked.kdbx");
        var asking = vaults.Add(askedPath).Session;
        var opened = 0;
        asking.Opened += (_, _) => Interlocked.Increment(ref opened);
        using var prompt = new HeldPrompt(_touchId);
        var unlocking = Task.Run(() => Open(asking, askedPath), Token);
        await Eventually.HoldsAsync(() => prompt.IsUp, _wait, "the unlock asked nothing");
        using var save = new ManualResetEventSlim();
        using var begun = new ManualResetEventSlim();
        var written = saving.WriteAsync(_ => { begun.Set(); save.Wait(_wait); return false; }, changed => changed);
        Assert.True(begun.Wait(_wait, Token), "the write never began");

        // The idle lock is one vault's own, which every other then follows.
        var locking = how switch
        {
            "lock" => vaults.LockAllAsync(VaultLockReason.Closed),
            "quit" => vaults.QuitAsync(),
            _ => first.LockAsync(VaultLockReason.Idle),
        };

        try
        {
            await Eventually.HoldsAsync(() => !asking.CanLock, TimeSpan.FromSeconds(3), "the unlock still waited for its answer while another vault saved");
            Assert.False(saving.LockFinished.IsCompleted, "nothing was still saving");
            prompt.Answer();
            Assert.Equal(UnlockOutcome.LockedMeanwhile, await unlocking);
            Assert.Equal((0, false), (Volatile.Read(ref opened), asking.IsUnlocked));
        }
        finally
        {
            save.Set();
            await written;
            await locking;
            vaults.Dispose();
        }
    }

    /// <summary>What the person does in the window while the prompt waits counts as use, as it does once the vault is open.</summary>
    [Fact]
    public Task Using_the_window_while_the_prompt_waits_puts_off_the_idle_lock() => HeadlessSession.On(async () =>
    {
        using var session = NewSession();
        using var form = Form(session);
        using var prompt = new HeldPrompt(_touchId);
        var warned = 0;
        session.LockingSoon += (_, _) => warned++;
        var unlocking = UnlockAsync(form);
        await Until(() => prompt.IsUp);

        _clock.Advance(session.IdleTimeout - TimeSpan.FromMinutes(1));
        session.Touch();
        _clock.Advance(TimeSpan.FromMinutes(2));
        prompt.Answer();
        await unlocking;

        Assert.Equal((true, 0), (session.IsUnlocked, warned));
    });

    [Fact]
    public Task Beside_an_open_vault_only_the_one_being_unlocked_is_locked_and_one_lock_takes_both() => HeadlessSession.On(async () =>
    {
        var other = Copy("other.kdbx");
        using var vaults = Vaults();
        var first = vaults.InView.Session;
        using var firstForm = Form(first);
        await UnlockAsync(firstForm);
        var second = vaults.Add(other);
        using var form = Form(second.Session, path: other);
        using (var prompt = new HeldPrompt(_touchId))
        {
            var unlocking = UnlockAsync(form);
            await Until(() => prompt.IsUp);

            Assert.Same(vaults.InView, Assert.Single(vaults.Unlocked));
            Assert.IsType<AuthorityStatus.Serving>(vaults.InView.Authority.Status);
            Assert.IsType<AuthorityStatus.Locked>(second.Authority.Status);

            await vaults.LockAllAsync(VaultLockReason.Manual);
            var forgotten = _touchId.Forgotten;
            prompt.Answer();
            await unlocking;
            await Until(() => _touchId.Forgotten > forgotten);
            Assert.Empty(vaults.Unlocked);
        }

        // A lock of the open vault alone leaves the other's unlock to its answer.
        await UnlockAsync(firstForm);
        using var again = new HeldPrompt(_touchId);
        var opening = UnlockAsync(form);
        await Until(() => again.IsUp);
        await vaults.LockAloneAsync(vaults.InView, VaultLockReason.Requested);
        again.Answer();
        await opening;
        Assert.Same(second, Assert.Single(vaults.Unlocked));
    });

    /// <summary>The upgrade is saved before Touch ID asks, so the ask gives way to the form, and the vault opens after the answer.</summary>
    [Fact]
    public Task After_the_first_upgrades_question_the_vault_opens_after_the_answer() => HeadlessSession.On(async () =>
    {
        var path = UpgradeFixture.Copy(_fixture.Home);
        using var session = NewSession();
        using var form = Form(session, path: path);
        await UnlockAsync(form, UpgradeFixture.Password);
        Assert.True(form.IsAskingUpgrade);
        Assert.Equal(0, _touchId.Asked);
        using var prompt = new HeldPrompt(_touchId);

        var upgrading = form.UpgradeNowAsync();
        await Until(() => prompt.IsUp && form.IsKeepingQuickUnlock);

        Assert.Equal((false, false, true, 0), (session.IsUnlocked, form.IsAskingUpgrade, form.IsOpening, form.MaskedLength));
        prompt.Answer();
        await upgrading;
        Assert.True(session.IsUnlocked);
        Assert.StartsWith("Vault upgraded.", form.Notice, StringComparison.Ordinal);
        Assert.Equal(VaultFormat.Written, UpgradeFixture.FormatIn(path));
    });

    [Fact]
    public Task A_restored_backup_opens_after_the_answer() => HeadlessSession.On(async () =>
    {
        using (var vault = ClaimedVault.Open(_fixture.Path_, TempVault.Password))
        {
            vault.AddEntry(new VaultEntry { Title = "added-since", Password = "x" });
            vault.Save();
        }

        using var session = NewSession();
        var landed = 0;
        using var form = Form(session, () => landed++);
        form.StartRestoreCommand.Press();
        var restore = Assert.IsType<RestoreBackupViewModel>(form.Restore);
        foreach (var c in TempVault.Password)
        {
            restore.Type(c);
        }

        await restore.CheckAsync();
        Assert.True(restore.IsConfirming);
        using var prompt = new HeldPrompt(_touchId);

        var restoring = restore.ConfirmAsync();
        await Until(() => prompt.IsUp && form.IsKeepingQuickUnlock);

        Assert.Equal((false, 0), (session.IsUnlocked, landed));
        Assert.Null(form.Restore);
        Assert.Equal(0, restore.MaskedLength);
        prompt.Answer();
        await restoring;
        Assert.Equal((true, 1), (session.IsUnlocked, landed));
        Assert.Contains("is kept beside it", form.Notice, StringComparison.Ordinal);
        Assert.Null(session.Unlocked!.Find("added-since"));
    });

    /// <summary>Where nothing is asked the vault opens at once: a new vault, and one opened from its copy.</summary>
    [Fact]
    public Task A_new_vault_and_a_quick_unlock_ask_for_nothing_to_keep() => HeadlessSession.On(async () =>
    {
        using var session = NewSession();
        var landed = 0;
        using var form = Form(session, () => landed++);
        form.BeginCreate(Path.Combine(_fixture.Home, "made.kdbx"));
        foreach (var c in TempVault.Password)
        {
            form.TypeNew(c);
            form.TypeConfirm(c);
        }

        await form.CreateAsync();
        Assert.Equal((true, 1, 0), (session.IsUnlocked, landed, _touchId.Asked));

        session.Lock(VaultLockReason.Manual);
        Assert.True(form.Offer(_fixture.Path_));
        await UnlockAsync(form);
        session.Lock(VaultLockReason.Manual);
        Assert.Equal(1, _touchId.Asked);
        Assert.True(form.Offer(_fixture.Path_));
        form.Wake();

        using var again = Form(session, () => landed++);
        await again.ResumeAsync();
        Assert.Equal((true, 3, 2), (session.IsUnlocked, landed, _touchId.Asked));
    });

    /// <summary>What an unlock still asking holds, which nothing else can reach.</summary>
    private static (Vault Vault, VaultKeyParts Parts) Asked(AppVaultSession session)
    {
        var (vault, parts, _) = AskedNow(session);
        return (vault, parts);
    }

    private static (Vault Vault, VaultKeyParts Parts, bool Answered) AskedNow(AppVaultSession session) =>
        (AskedOf<Vault>(session, "Vault"), AskedOf<VaultKeyParts>(session, "Parts"), AskedOf<bool>(session, "Answered"));

    private static T AskedOf<T>(AppVaultSession session, string name) => (T)AskedProperty(session, name, out var asked).GetValue(asked)!;

    /// <summary>Puts the unlock where it is between the answer and the opening, an instant no test can stop it in.</summary>
    private static void SetAnswered(AppVaultSession session) => AskedProperty(session, "Answered", out var asked).SetValue(asked, true);

    private static PropertyInfo AskedProperty(AppVaultSession session, string name, out object asked)
    {
        asked = typeof(AppVaultSession).GetField("_asked", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
        return asked.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
    }

    private UnlockOutcome Open(AppVaultSession session, string? path = null, int? slot = null)
    {
        session.TurnedOnEarlier(path ?? _fixture.Path_);
        using var master = TempVault.Secret(TempVault.Password);
        return session.TryUnlock(path ?? _fixture.Path_, master.Value, null, slot);
    }

    private void AssertFree()
    {
        Assert.True(VaultClaim.TryAcquire(_fixture.Home, _fixture.Path_, OwnerKind.DesktopApp, out var claim, out _, out _), "the vault was left claimed");
        claim.Dispose();
    }

    private VaultIdentity Identity => VaultIdentity.Of(_fixture.Home, _fixture.Path_);

    private string Name => LockedAppEndpoint.NameFor(Identity);

    private AppVaultSession NewSession() => new(CheapKeyDerivation.Policy, _clock, home: _fixture.Home, quickUnlock: _touchId);

    private OpenVaults Vaults(Func<AppVaultSession>? sessions = null)
    {
        var next = sessions ?? NewSession;

        // The open vaults own every session and authority made here.
#pragma warning disable CA2000
        return new OpenVaults(
            next(),
            next,
            (vaults, session) => new AppAuthority(session, approverOverride: null, () => new NobodyToAsk(), turns: vaults.Turns, otherKeys: () => vaults.KeysBesides(session), pairings: vaults.Pairings));
#pragma warning restore CA2000
    }

    private UnlockViewModel Form(AppVaultSession session, Action? unlocked = null, string? path = null)
    {
        session.TurnedOnEarlier(path ?? _fixture.Path_);
        var form = new UnlockViewModel(session, _fixture.Home, new FakeVaultFilePicker(), unlocked ?? (() => { }));
        Assert.True(form.Offer(path ?? _fixture.Path_));
        return form;
    }

    private string Copy(string name)
    {
        var path = Path.Combine(_fixture.Home, name);
        File.Copy(_fixture.Path_, path);
        return path;
    }

    private static Task UnlockAsync(UnlockViewModel form, string password = TempVault.Password)
    {
        foreach (var c in password)
        {
            form.Type(c);
        }

        return form.UnlockAsync();
    }

    private async Task<string> AskAsync(UnlockWaitKind kind)
    {
        var (token, refusal) = await LockedAppEndpoint.WaitAsync(Name, kind, "asker", "a value", Token);
        Assert.True(token is not null, refusal);
        return token;
    }

    private static Task Until(Func<bool> condition) =>
        Eventually.HoldsAsync(() => { WindowInput.Drain(); return condition(); }, _wait, "the unlock never reached that state");
}
