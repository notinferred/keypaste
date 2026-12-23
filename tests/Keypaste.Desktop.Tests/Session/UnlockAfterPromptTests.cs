using System.Reflection;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Core.Upgrades;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Vaults;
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
        await Until(() => prompt.IsUp);

        Assert.True(form.IsKeepingQuickUnlock);
        Assert.Equal((0, 0, false), (Volatile.Read(ref opened), landed, session.IsUnlocked));
        Assert.Empty(vaults.Unlocked);
        Assert.IsType<AuthorityStatus.Locked>(vaults.InView.Authority.Status);
        Assert.False(ApproverEndpoint.MayListen(ApproverEndpoint.Resolve(null, null, Identity)!), "agents were served while the prompt waited");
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
        Assert.False(unlocking.IsCompleted);

        prompt.Answer();
        await unlocking;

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
        prompt.Answer();
        await unlocking;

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
        prompt.Answer();
        await unlocking;

        Assert.Equal((1, true, 1), (Volatile.Read(ref opened), session.IsUnlocked, _touchId.Kept));
        Assert.Equal(kept, session.QuickUnlock.SealedFor(Identity));
        Assert.False(VaultClaim.TryAcquire(_fixture.Home, _fixture.Path_, OwnerKind.DesktopApp, out _, out _, out _), "the open vault lost its claim");
    });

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
            prompt.Answer();
            await unlocking;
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
        var asked = typeof(AppVaultSession).GetField("_asked", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
        object Of(string name) => asked.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(asked)!;
        return ((Vault)Of("Vault"), (VaultKeyParts)Of("Parts"));
    }

    private VaultIdentity Identity => VaultIdentity.Of(_fixture.Home, _fixture.Path_);

    private string Name => LockedAppEndpoint.NameFor(Identity);

    private AppVaultSession NewSession() => new(CheapKeyDerivation.Policy, _clock, home: _fixture.Home, quickUnlock: _touchId);

    private OpenVaults Vaults()
    {
        // The open vaults own every session and authority made here.
#pragma warning disable CA2000
        return new OpenVaults(
            NewSession(),
            NewSession,
            (vaults, session) => new AppAuthority(session, approverOverride: null, () => new NobodyToAsk(), turns: vaults.Turns, otherKeys: () => vaults.KeysBesides(session), pairings: vaults.Pairings));
#pragma warning restore CA2000
    }

    private UnlockViewModel Form(AppVaultSession session, Action? unlocked = null, string? path = null)
    {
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
