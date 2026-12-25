using Keypaste.Core;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// With two vaults open, a lock finishes a change of one that had begun while the other vault's save is still writing, within the lock's
/// ten seconds: the vault closes at once, and past them the change writes nothing and is named.
/// </summary>
/// <remarks>Alone, because the save gate is the whole process's and these tests hold it.</remarks>
[Collection(nameof(SaveGateHeld))]
[Trait("Level", "Integration")]
public sealed class LockWhileASaveWaitsTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(20);
    private static readonly EntryName _example = new(string.Empty, "example");

    private readonly TempVault _fixture = new();
    private readonly TempVault _elsewhere = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly AppVaultSession _session;
    private readonly AppVaultSession _other;
    private readonly List<DroppedEdit> _lost = [];
    private readonly ManualResetEventSlim _waits = new();

    public LockWhileASaveWaitsTests()
    {
        _session = Opened(_fixture, _clock);
        _other = Opened(_elsewhere, new ManualClock(AppClock.Start));
        _session.NotSavedAtLock += (_, edit) => _lost.Add(edit);
        SaveClock.WaitingForGate += OnWaitingForGate;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SaveClock.WaitingForGate -= OnWaitingForGate;
        _session.Dispose();
        _other.Dispose();
        _waits.Dispose();
        _elsewhere.Dispose();
        _fixture.Dispose();
    }

    /// <summary>The change waits for its first turn, or for another after a write that failed, and reaches the file once the other vault's save ends.</summary>
    [Theory]
    [InlineData(false, nameof(VaultLockReason.Idle))]
    [InlineData(true, nameof(VaultLockReason.Idle))]
    [InlineData(false, nameof(VaultLockReason.Shutdown))]
    public async Task A_change_waiting_behind_another_vaults_save_reaches_the_file(bool retried, string reason)
    {
        var copy = _session.Unlocked!;
        var (saving, locking, writing, otherSaving) = await WaitsAfterTheLockAsync(retried, Enum.Parse<VaultLockReason>(reason));
        using var held = writing;

        Assert.Null(_session.Read().Vault);
        Assert.False(saving.IsCompleted);
        Assert.False(copy.IsClosed);
        writing.Release();

        Assert.Equal(WriteOutcome.Saved, (await saving.WaitAsync(_wait, Token)).Outcome);
        Assert.Equal(WriteOutcome.Saved, (await otherSaving.WaitAsync(_wait, Token)).Outcome);
        await locking.WaitAsync(_wait, Token);
        await _session.KeyDropped.WaitAsync(_wait, Token);
        Assert.True(copy.IsClosed);
        Assert.Empty(_lost);
        Assert.Equal(["changed"], TagsOnDisk());
    }

    /// <summary>An unlock of the same vault meanwhile waits for the change and opens the file that holds it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_unlock_meanwhile_opens_the_file_with_the_change(bool retried)
    {
        var (saving, locking, writing, otherSaving) = await WaitsAfterTheLockAsync(retried, VaultLockReason.Manual);
        using var held = writing;
        await locking.WaitAsync(_wait, Token);

        var unlocking = Task.Run(() => Unlock(_session, _fixture), Token);
        await Task.Delay(300, Token);
        Assert.False(unlocking.IsCompleted, "the unlock did not wait for the change");
        writing.Release();

        Assert.Equal(UnlockOutcome.Opened, await unlocking.WaitAsync(_wait, Token));
        Assert.Equal(WriteOutcome.Saved, (await saving.WaitAsync(_wait, Token)).Outcome);
        await otherSaving.WaitAsync(_wait, Token);
        Assert.Equal(["changed"], _session.Unlocked!.Tags(_example));
    }

    /// <summary>Past ten seconds the key goes while the other save still writes, the change is named, and what a new unlock saves is never overwritten.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_ten_seconds_it_is_given_up_and_never_overwrites_what_a_new_unlock_saves(bool retried)
    {
        var (saving, locking, writing, otherSaving) = await WaitsAfterTheLockAsync(retried, VaultLockReason.Manual);
        using var held = writing;
        await locking.WaitAsync(_wait, Token);

        _clock.Advance(_session.LockSaveWait);
        await _session.KeyDropped.WaitAsync(_wait, Token);
        Assert.Equal(WriteOutcome.Locked, (await saving.WaitAsync(_wait, Token)).Outcome);
        await _session.LockFinished.WaitAsync(_wait, Token);
        Assert.False(otherSaving.IsCompleted, "the other vault's save had already ended");
        Assert.Single(_lost);

        Assert.Equal(UnlockOutcome.Opened, Unlock(_session, _fixture));
        var next = _session.WriteAsync(vault => vault.AddTag(_example, "next"), added => added);
        writing.Release();

        Assert.Equal(WriteOutcome.Saved, (await next.WaitAsync(_wait, Token)).Outcome);
        await otherSaving.WaitAsync(_wait, Token);
        _session.Lock(VaultLockReason.Manual);
        await _session.LockFinished.WaitAsync(_wait, Token);
        Assert.Equal(["next"], TagsOnDisk());
    }

    /// <summary>Begins a change, has the other vault's save take the turn it needs, and locks, returning once the change waits for that turn.</summary>
    private async Task<(Task<WriteResult<bool>> Saving, Task Locking, LockDuringASaveTests.Held Writing, Task<WriteResult<bool>> OtherSaving)> WaitsAfterTheLockAsync(bool retried, VaultLockReason reason)
    {
        var copy = _session.Unlocked!;
        using var ready = LockDuringASaveTests.Held.At(copy, "making");

        if (retried)
        {
            // Fails once, as a scanner holding the file does; the next attempt comes only when the clock moves.
            copy.WhileWriting = _ =>
            {
                copy.WhileWriting = null;
                throw new IOException("the file is in use");
            };
        }

        var timers = _clock.PendingTimers;
        var saving = _session.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        ready.WaitUntilReached();

        if (retried)
        {
            ready.Release();
            await Eventually.HoldsAsync(() => _clock.PendingTimers > timers, _wait, "the failed write was not retried");
        }

        var writing = LockDuringASaveTests.Held.At(_other.Unlocked!, "writing");
        var otherSaving = _other.WriteAsync(vault => vault.AddTag(_example, "changed"), added => added);
        writing.WaitUntilReached();
        _waits.Reset();

        var locking = _session.LockAsync(reason);
        await Eventually.HoldsAsync(() => !_session.IsUnlocked, _wait, "the vault stayed open while the change waited");
        ready.Release();
        _clock.Advance(TimeSpan.FromMilliseconds(KeePassInterop.SaveRetryDelayMilliseconds));
        Assert.True(_waits.Wait(_wait, Token), "the change never waited for its turn");
        return (saving, locking, writing, otherSaving);
    }

    private void OnWaitingForGate(long holder)
    {
        if (holder != 0)
        {
            _waits.Set();
        }
    }

    private IReadOnlyList<string>? TagsOnDisk()
    {
        using var file = ClaimedVault.Open(_fixture.Path_, TempVault.Password);
        return file.Tags(_example);
    }

    private static AppVaultSession Opened(TempVault fixture, ManualClock clock)
    {
        var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Assert.Equal(UnlockOutcome.Opened, Unlock(session, fixture));
        return session;
    }

    private static UnlockOutcome Unlock(AppVaultSession session, TempVault fixture)
    {
        using var master = TempVault.Secret(TempVault.Password);
        return session.TryUnlock(fixture.Path_, master.Value);
    }
}

[CollectionDefinition(nameof(SaveGateHeld), DisableParallelization = true)]
public sealed class SaveGateHeld;
