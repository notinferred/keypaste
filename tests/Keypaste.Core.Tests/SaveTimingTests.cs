using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;
using Keypaste.Core.Internal;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The save instrument tells a save held at the gate from a save whose own work is slow; a save that cannot transact
/// never waits at that gate; and a save sleeping between attempts does not hold that gate, and a save that waited for it
/// re-reads.
/// </summary>
/// <remarks>
/// Serialised against every other collection, because any other save in this process would take
/// the gate these cases need to control. The gate is held by a save blocked inside its attempt, which
/// any save over an existing file does on every platform. Only the retry-wait case needs a refused
/// attempt, which <see cref="HeldTransactedName"/> arranges on Windows alone.
/// </remarks>
[Collection(nameof(SavesTimedAlone))]
[Trait("Level", "Integration")]
[Trait("Needs", "Alone")]
[Trait("Needs", "CultureFree")]
public sealed class SaveTimingTests : IDisposable
{
    private const string _notWindows =
        "Transactional NTFS is a Windows file system feature; no save can be refused into its retry wait here.";

    private const string _noTransactions =
        "this volume does not support transactions, so no save can be refused into its retry wait.";

    private const string _noRefusal =
        "this Windows version allows a plain move onto a held name, so the holder's attempt is not refused.";

    private static readonly TimeSpan _hold = TimeSpan.FromMilliseconds(1000);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-f10-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void ASaveHeldAtTheGate_IsReportedAsGateWait_AndNamesTheHolder()
    {
        using var holder = SavedVault("holder").Vault;
        using var waiter = SavedVault("waiter").Vault;

        var (holding, waited) = WhileInsideAnAttempt(holder, () => waiter.SaveWaiting(null, attempts: 1));

        var gated = Assert.Single(waited.Attempts);
        Assert.Equal(holding.Operation, gated.HeldBy);
        Assert.True(
            gated.Gate >= _hold / 2,
            $"a save held for {_hold.TotalMilliseconds} ms reported {SaveTimings.Describe(waited)}");
        AssertComponentsFitTheTotal(waited);
    }

    /// <remarks>
    /// A restore takes the same gate and has no save clock to name, so without a holder of its own a
    /// save queued behind one would report that nobody held it, which is what 0 means everywhere else.
    /// </remarks>
    [Fact]
    public void ASaveQueuedBehindARestore_NamesItsHolder()
    {
        var (restored, path) = SavedVault("restored");
        restored.AddEntry(new VaultEntry { Title = "second", Password = "p" });
        restored.Save();
        restored.Dispose();

        using var waiter = SavedVault("waiter").Vault;
        var validated = VaultBackups.Inspect(path, VaultBackups.List(path)[0], VaultSaveTests.MasterPassword);

        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();

        var restoring = new Thread(() => ClaimedVault.Restore(
            validated,
            beforeReplacing: _ =>
            {
                inside.Set();
                release.Wait();
            },
            waitBetweenAttempts: null))
        { IsBackground = true };

        restoring.Start();
        Assert.True(inside.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        using var listening = new ManualResetEventSlim();
        var releasing = new Thread(() =>
        {
            HoldOnceItWaits(listening.Set);
            release.Set();
        })
        { IsBackground = true };

        releasing.Start();
        Assert.True(listening.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        var waited = SaveTimings.Of(() => waiter.SaveWaiting(null, attempts: 1));

        Assert.True(restoring.Join(TimeSpan.FromSeconds(30)) && releasing.Join(TimeSpan.FromSeconds(30)));

        var gated = Assert.Single(waited.Attempts);
        Assert.Equal(KeePassInterop.HeldByAFileOperation, gated.HeldBy);
        Assert.True(gated.Gate >= _hold / 2, $"a save did not wait out a restore: {SaveTimings.Describe(waited)}");
    }

    [Fact]
    public void ADoomedSave_DoesNotQueueBehindATransactedSave()
    {
        using var holder = SavedVault("holder").Vault;
        using var doomed = DoomedVault("doomed");

        // The holder keeps the gate until this save has ended, so a save that waited for it in any way would never end.
        var (_, waited) = WhileInsideAnAttempt(
            holder, () => Assert.Throws<VaultNotSavedException>(() => doomed.SaveWaiting(null, attempts: 1)), waits: false);

        Assert.True(
            waited.Attempts.All(attempt => attempt.Gate is null),
            $"a save that cannot transact waited at the gate: {SaveTimings.Describe(waited)}");
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void ATransactedSave_DoesNotQueueBehindAnotherSavesRetryWait()
    {
        var (holder, held) = HoldAVault("holder");
        using (holder)
        using (held)
        {
            using var waiter = SavedVault("waiter").Vault;

            var (holding, waited, finishedDuringTheWait) = WhileTheHolderSleeps(holder, held, () => waiter.SaveWaiting(null, attempts: 1));

            var gated = Assert.Single(waited.Attempts);
            Assert.True(
                gated.Gate is not null && gated.HeldBy == 0,
                $"a save queued behind another save's retry wait: {SaveTimings.Describe(waited)}");
            Assert.True(
                finishedDuringTheWait,
                $"the holder kept the gate through its retry wait: {SaveTimings.Describe(holding)} and the other save {SaveTimings.Describe(waited)}");
        }
    }

    [Fact]
    public void AnInProcessCommitDuringTheGateWait_IsRefusedRatherThanReverted()
    {
        var (holder, path) = SavedVault("shared");
        using (holder)
        {
            using var waiter = ClaimedVault.Open(path, VaultSaveTests.MasterPassword);
            holder.AddEntry(new VaultEntry { Title = "committed-while-queued", Password = "kept" });
            waiter.AddEntry(new VaultEntry { Title = "must-not-land", Password = "no" });

            WhileInsideAnAttempt(
                holder, () => Assert.Throws<VaultChangedOnDiskException>(() => waiter.SaveWaiting(null, attempts: 1)));

            using var reopened = ClaimedVault.Open(path, VaultSaveTests.MasterPassword);
            Assert.NotNull(reopened.Find("committed-while-queued"));
            Assert.Null(reopened.Find("must-not-land"));
        }
    }

    [Fact]
    public void ASaveDoingRealWorkAlone_IsReportedAsProducing_OutsideTheGate()
    {
        // The work this weighs against the gate is mostly the save's key derivation, so the vault keeps the production cost.
        using var vault = SavedVault("work", KeyDerivationPolicy.Production).Vault;
        vault.AddEntry(new VaultEntry { Title = "T", Password = "p" });

        var timing = SaveTimings.Of(vault.Save);

        Assert.True(timing.Succeeded);
        var gated = Assert.Single(timing.Attempts);
        Assert.Equal(0, gated.HeldBy);
        Assert.NotNull(gated.Gate);
        Assert.True(
            timing.Produce > 10 * gated.Gate,
            $"key derivation and encryption did not dominate an uncontended gate: {SaveTimings.Describe(timing)}");
        Assert.True(gated.Held >= gated.Work, $"the hold did not cover the attempt: {SaveTimings.Describe(timing)}");
        AssertComponentsFitTheTotal(timing);
    }

    /// <remarks>
    /// The holder stays inside its attempt, with the gate taken, until the other save has produced its bytes, so derivation inside
    /// the gate would leave both waiting until the timeout.
    /// </remarks>
    [Fact]
    public void A_save_derives_its_key_while_another_save_holds_the_gate()
    {
        using var holder = SavedVault("holder", KeyDerivationPolicy.Production).Vault;
        using var waiter = SavedVault("waiter", KeyDerivationPolicy.Production).Vault;
        waiter.AddEntry(new VaultEntry { Title = "T", Password = "p" });

        using var inside = new ManualResetEventSlim();
        using var produced = new ManualResetEventSlim();
        using var nothingWaits = new ManualResetEventSlim();
        var producedWhileHeld = false;

        waiter.AfterSerializing = bytes =>
        {
            produced.Set();
            return bytes;
        };

        var (_, waited) = Concurrently(
            () => holder.SaveWaiting(null, attempts: 1, duringAttempt: _ =>
            {
                inside.Set();
                producedWhileHeld = produced.Wait(TimeSpan.FromSeconds(30));
            }),
            inside,
            nothingWaits,
            waiter.Save,
            "the holder never entered its attempt");

        Assert.True(producedWhileHeld, $"a save did not produce its bytes while another held the gate: {SaveTimings.Describe(waited)}");
        Assert.True(waited.Succeeded, SaveTimings.Describe(waited));
    }

    /// <summary>Runs <paramref name="waiter"/> while <paramref name="holder"/> is blocked inside its only attempt.</summary>
    /// <param name="holder">The vault whose save holds the gate.</param>
    /// <param name="waiter">The other save.</param>
    /// <param name="waits">Whether the other save must wait at the gate, or end while it is held.</param>
    private static (SaveTiming Holding, SaveTiming Waited) WhileInsideAnAttempt(Vault holder, Action waiter, bool waits = true)
    {
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();

        return Concurrently(
            () => holder.SaveWaiting(null, attempts: 1, duringAttempt: _ =>
            {
                inside.Set();
                release.Wait();
            }),
            inside,
            release,
            waiter,
            "the holder never entered its attempt",
            waits);
    }

    /// <summary>
    /// Runs <paramref name="waiter"/> while <paramref name="holder"/> blocks in its retry wait, after a
    /// refused attempt that outlasts that wait, as one did on a stalled Windows runner, and says whether
    /// the waiter finished before that wait ended.
    /// </summary>
    /// <remarks>The retry wait lasts until the waiter finishes, so whether it finished there is a matter of order, not of how long anything took.</remarks>
    [SupportedOSPlatform("windows")]
    private static (SaveTiming Holding, SaveTiming Waited, bool FinishedDuringTheWait) WhileTheHolderSleeps(
        Vault holder, HeldTransactedName held, Action waiter)
    {
        using var sleeping = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var finishedDuringTheWait = false;

        var (holding, waited) = Concurrently(
            () => holder.SaveWaiting(
                _ =>
                {
                    sleeping.Set();
                    finishedDuringTheWait = finished.Wait(TimeSpan.FromSeconds(20));
                    release.Wait();
                    held.RollBack();
                },
                attempts: 2,
                duringAttempt: attempt =>
                {
                    if (attempt == 1)
                    {
                        Thread.Sleep(2 * _hold);
                    }
                }),
            sleeping,
            release,
            () =>
            {
                try
                {
                    waiter();
                }
                finally
                {
                    finished.Set();
                }
            },
            "the holder's first attempt was never refused, so it never reached its retry wait");

        return (holding, waited, finishedDuringTheWait);
    }

    private static (SaveTiming Holding, SaveTiming Waited) Concurrently(
        Action holder, ManualResetEventSlim holding, ManualResetEventSlim release, Action waiter, string neverHeld, bool waits = false)
    {
        SaveTiming holderTiming = default;
        SaveTiming waiterTiming = default;
        ExceptionDispatchInfo? failure = null;

        Thread Saving(Action save, Action<SaveTiming> record) =>
            new(() =>
            {
                try
                {
                    record(SaveTimings.Of(save));
                }
                catch (Exception ex)
                {
                    failure ??= ExceptionDispatchInfo.Capture(ex);
                    holding.Set();
                }
            })
            { IsBackground = true };

        var holderThread = Saving(holder, timing => holderTiming = timing);
        holderThread.Start();
        Assert.True(holding.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), neverHeld);
        failure?.Throw();

        var waiterThread = Saving(waiter, timing => waiterTiming = timing);
        var ended = true;

        if (waits)
        {
            HoldOnceItWaits(waiterThread.Start);
        }
        else
        {
            waiterThread.Start();
            ended = waiterThread.Join(TimeSpan.FromSeconds(30));
        }

        release.Set();

        Assert.True(holderThread.Join(TimeSpan.FromSeconds(30)) && waiterThread.Join(TimeSpan.FromSeconds(30)));
        failure?.Throw();
        Assert.True(ended, $"the other save ended only once the holder let go: {SaveTimings.Describe(waiterTiming)}");
        return (holderTiming, waiterTiming);
    }

    /// <summary>Calls <paramref name="begin"/>, which lets the save start, and returns <see cref="_hold"/> after that save began to wait at the gate, however long it took to get there.</summary>
    private static void HoldOnceItWaits(Action begin)
    {
        using var waiting = new ManualResetEventSlim();
        void OnWaiting(long holder) => waiting.Set();

        SaveClock.WaitingForGate += OnWaiting;
        try
        {
            begin();
            waiting.Wait(TimeSpan.FromSeconds(30));
            Thread.Sleep(_hold);
        }
        finally
        {
            SaveClock.WaitingForGate -= OnWaiting;
        }
    }

    /// <summary>A saved vault whose name is held by a transaction; skips where that cannot be arranged.</summary>
    [SupportedOSPlatform("windows")]
    private (Vault Vault, HeldTransactedName Held) HoldAVault(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip(_notWindows);
        }

        var (vault, path) = SavedVault(name);

        var held = HeldTransactedName.TryHold(path);
        if (held is null)
        {
            vault.Dispose();
            Assert.Skip(_noTransactions);
        }

        if (!HeldTransactedName.ReproducesTheRefusal(path))
        {
            held.Dispose();
            vault.Dispose();
            Assert.Skip(_noRefusal);
        }

        return (vault, held);
    }

    private static void AssertComponentsFitTheTotal(SaveTiming timing)
    {
        var parts = (timing.Check ?? TimeSpan.Zero) + timing.Redirect + (timing.Produce ?? TimeSpan.Zero) + (timing.Stamp ?? TimeSpan.Zero)
            + SaveTimings.Sum(timing, a => a.Gate)
            + SaveTimings.Sum(timing, a => a.Reread)
            + SaveTimings.Sum(timing, a => a.Work)
            + SaveTimings.Sum(timing, a => a.Wait);

        Assert.True(parts <= timing.Total, $"the components exceed the whole: {SaveTimings.Describe(timing)}");
    }

    /// <summary>A vault saved once, so its file exists and a save of it gates; at the token key-derivation cost unless one is given.</summary>
    private (Vault Vault, string Path) SavedVault(string name, KeyDerivationPolicy? keyDerivation = null)
    {
        var home = Directory.CreateDirectory(Path.Combine(_directory, name)).FullName;
        var path = Path.Combine(home, "vault.kdbx");
        var vault = ClaimedVault.Create(path, VaultSaveTests.MasterPassword, keyDerivation ?? CheapKeyDerivation.Policy);
        vault.AddEntry(new VaultEntry { Title = "seeded", Password = "seed" });
        vault.Save();
        return (vault, path);
    }

    /// <summary>A vault whose directory is gone, so every attempt fails before it could transact.</summary>
    private Vault DoomedVault(string name)
    {
        var (vault, path) = SavedVault(name);
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        return vault;
    }
}

[CollectionDefinition(nameof(SavesTimedAlone), DisableParallelization = true)]
public sealed class SavesTimedAlone;
