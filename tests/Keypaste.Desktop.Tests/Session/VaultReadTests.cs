using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// What a read of the open vault is promised while a lock or a merge of another program's save closes it on another
/// thread: it finishes on the copy it started with, for at most <see cref="VaultReads.FinishWithin"/>, and nothing waits for it.
/// </summary>
[Trait("Level", "Integration")]
public sealed class VaultReadTests
{
    // Long enough for any machine to lock or merge; a session that waited for a read would never get there.
    private static readonly TimeSpan _noWaitBound = TimeSpan.FromSeconds(30);

    private static readonly EntryName _example = new(string.Empty, "example");

    [Fact]
    public void AReadUnderWay_WhenAMergeLands_FinishesOnTheCopyItStartedWith()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;

        var read = session.Read();
        var started = read.Vault!;
        SaveElsewhere(fixture, "ELSEWHERE");

        Assert.True(session.Merge()?.Merged);

        Assert.DoesNotContain(started.ReadEntries(), entry => entry.Title == "ELSEWHERE");
        using (var after = session.Read())
        {
            Assert.NotSame(started, after.Vault);
            Assert.Contains(after.Vault!.ReadEntries(), entry => entry.Title == "ELSEWHERE");
        }

        read.Dispose();
        Assert.Throws<ObjectDisposedException>(() => started.ReadEntries());
    }

    [Fact]
    public void ALock_WhileAReadHoldsOn_RefusesNewReadsAtOnceAndClosesTheCopyWithinTheGrace()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);

        using var holding = session.Read();
        var held = holding.Vault!;

        session.Lock(VaultLockReason.Manual);

        using (var refused = session.Read())
        {
            Assert.Null(refused.Vault);
        }

        Assert.NotEmpty(held.ReadEntries());

        clock.Advance(VaultReads.FinishWithin - TimeSpan.FromTicks(1));
        Assert.NotEmpty(held.ReadEntries());

        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Throws<ObjectDisposedException>(() => held.ReadEntries());
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public void ALock_WithNoReadUnderWay_DropsTheVaultBeforeSayingItLocked()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);

        Vault vault;
        using (var read = session.Read())
        {
            vault = read.Vault!;
            Assert.Equal(TempVault.ExamplePassword, vault.Find(_example)?.Password);
        }

        var droppedWhenLocked = false;
        session.Locked += (_, _) => droppedWhenLocked = Throws(() => vault.ReadEntries());

        session.Lock(VaultLockReason.Manual);

        Assert.True(droppedWhenLocked);
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task AReadOnAnotherThread_NeverHoldsALockOpen()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        Unlock(session, fixture);

        using var borrowed = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        Vault? held = null;
        var reader = Task.Factory.StartNew(
            () =>
            {
                using var read = session.Read();
                held = read.Vault;
                borrowed.Set();
                finish.Wait(TestContext.Current.CancellationToken);
            },
            TestContext.Current.CancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        Assert.True(borrowed.Wait(_noWaitBound, TestContext.Current.CancellationToken));

        await Task.Run(() => session.Lock(VaultLockReason.Idle), TestContext.Current.CancellationToken).WaitAsync(_noWaitBound, TestContext.Current.CancellationToken);
        Assert.False(session.IsUnlocked);

        clock.Advance(VaultReads.FinishWithin);
        Assert.Throws<ObjectDisposedException>(() => held!.ReadEntries());

        finish.Set();
        await reader.WaitAsync(_noWaitBound, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AReader_CallingBackIntoTheSession_WritesMergesAndLocksWithoutWaitingForItself()
    {
        using var fixture = new TempVault();
        var clock = new ManualClock(AppClock.Start);
        using var authority = Opened(fixture, clock);
        var session = authority.Session;
        SaveElsewhere(fixture, "ELSEWHERE");

        var calledBack = Task.Run(
            () =>
            {
                using var read = session.Read();
                var started = read.Vault!;
                Assert.NotEmpty(started.ReadEntries());

                // Refused because another program saved, so it merges and swaps the copy this read holds.
                var write = session.Write(vault => vault.AddTag(_example, "merged-under-a-read"), added => added);
                Assert.Equal(WriteOutcome.Saved, write.Outcome);
                Assert.NotSame(started, session.Unlocked);
                Assert.NotEmpty(started.ReadEntries());

                session.Lock(VaultLockReason.Manual);
                Assert.NotEmpty(started.ReadEntries());
                return started;
            },
            TestContext.Current.CancellationToken);

        var started = await calledBack.WaitAsync(_noWaitBound, TestContext.Current.CancellationToken);
        Assert.Throws<ObjectDisposedException>(() => started.ReadEntries());
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public void AReadOfALockedSession_HoldsNothing()
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using var read = session.Read();

        Assert.Null(read.Vault);
        Assert.Equal("locked", session.Read(_ => "open", "locked"));
    }

    private static bool Throws(Action read)
    {
        try
        {
            read();
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private static AppAuthority Opened(TempVault fixture, ManualClock clock)
    {
#pragma warning disable CA2000
        var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home), null, () => new NobodyToAsk());
#pragma warning restore CA2000
        Unlock(authority.Session, fixture);
        return authority;
    }

    private static void Unlock(AppVaultSession session, TempVault fixture)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
    }

    private static void SaveElsewhere(TempVault fixture, string title)
    {
        using var other = ClaimedVault.Open(fixture.Path_, TempVault.Password);
        other.AddEntry(new VaultEntry { GroupPath = "env/app", Title = title, Password = "y" });
        other.Save();
    }
}
