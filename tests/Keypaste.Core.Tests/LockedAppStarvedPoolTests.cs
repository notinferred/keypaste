using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A locked app whose thread pool has no thread free still takes each request to wait that arrives meanwhile, holds it once a thread is free, and quits in time.</summary>
/// <remarks>
/// Alone in its collection, because it caps this process's pool and holds every thread of it, which would hold up any
/// test running beside it.
/// </remarks>
[Collection(nameof(PoolStarvedAlone))]
[Trait("Level", "Integration")]
public sealed class LockedAppStarvedPoolTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-starved-pool-tests-").FullName;
    private readonly VaultIdentity _vault;
    private readonly string _name;

    public LockedAppStarvedPoolTests()
    {
        _vault = VaultIdentity.Of(_home, Path.Combine(_home, "vault.kdbx"));
        _name = LockedAppEndpoint.NameFor(_vault);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RequestsArrivingWhileNoPoolThreadIsFree_AreEachHeld_OnceOneIs()
    {
        var waiting = new WaitingToUnlock(TimeProvider.System);
        var added = 0;
        string? unreachable = null;
        using var endpoint = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => Interlocked.Increment(ref added), why => unreachable = why);

        // Windows queues no connection, so an instance made on a pool thread would leave the third requester timing out while the pool is starved.
        const int requesters = 5;
        var asked = await StarvedPool.RunAsync(() => Enumerable.Range(0, requesters).Select(i => Ask($"agent {i}")).ToArray());

        var replies = await Task.WhenAll(asked).WaitAsync(_wait, Token);

        for (var i = 0; i < requesters; i++)
        {
            Assert.True(replies[i].Token is not null, $"requester {i}, asking while the app had no pool thread free, was not held: {replies[i].Refusal}");
        }

        // The app is told of each request once its reply is written, which can be just after its requester read it.
        await Eventually.HoldsAsync(() => Volatile.Read(ref added) == requesters, _wait, "the app was not told of every request held");
        Assert.Equal(requesters, waiting.Waiting.Count);
        Assert.Null(unreachable);
    }

    /// <summary>
    /// With no other thread free the quit alone tries the lines, so on a disk that takes 300 ms for each it stops trying between two once its
    /// time is over. A bridge that cancels then must hear that the app wrote none: told of a write under way, it would leave the line to the app.
    /// </summary>
    [Fact]
    public async Task QuittingOnAStalledDiskWhileNoPoolThreadIsFree_StopsTryingInTime_AndHandsEveryAgentsLineBack()
    {
        using var log = new OwnerLog(_home);
        using var busy = AuditLog.AcquireWriteLock(log.Path);
        Assert.NotNull(busy);
        var tries = 0;
        WaitingToUnlock? waiting = null;
        waiting = new WaitingToUnlock(TimeProvider.System, () =>
        {
            if (waiting!.IsClosing)
            {
                Interlocked.Increment(ref tries);
                Thread.Sleep(300);
            }

            return log.Log;
        });

        var (tried, told, underWay) = await StarvedPool.RunAsync(() =>
        {
            List<UnlockWait> agents = [];

            // Each line is owed as the quit begins: a terminal's after a failed try, an agent's left to a thread that is not free.
            for (var i = 0; i < WaitingToUnlock.MostWaiting; i++)
            {
                var kind = i % 2 == 0 ? UnlockWaitKind.Terminal : UnlockWaitKind.Agent;
                var held = waiting.TryAdd(kind, $"asker {i / WaitingToUnlock.MostPerRequester}", _vault, "a value", out _);
                Assert.NotNull(held);

                if (kind == UnlockWaitKind.Agent)
                {
                    Assert.True(waiting.StartCancellation(held.Token, _vault.Key));
                    agents.Add(held);
                }
                else
                {
                    waiting.Refuse(held.Token);
                }
            }

            waiting.Close();

            return (Volatile.Read(ref tries),
                agents.Select(request => waiting.AgentRecord(request.Token, _vault.Key)).ToList(),
                agents.Count(request => waiting.StartCancellation(request.Token, _vault.Key)));
        });

        Assert.Equal(0, underWay);
        Assert.Equal(Enumerable.Repeat<bool?>(false, WaitingToUnlock.MostWaiting / 2), told);

        // Two agents' lines begin in the first half second and two terminals' in the second.
        Assert.InRange(tried, 1, 4);
    }

    /// <summary>A line whose first try failed early in a quit is tried again even if another's first try used up the quit's time.</summary>
    [Fact]
    public async Task QuittingWhileNoPoolThreadIsFree_TriesAnOwedLineAgain_AfterAnothersFirstTryTookTheWholeSecond()
    {
        using var log = new OwnerLog(_home);
        var tries = 0;
        var waiting = new WaitingToUnlock(TimeProvider.System, () =>
        {
            var attempt = Interlocked.Increment(ref tries);
            if (attempt == 2)
            {
                Thread.Sleep(1200);
            }

            return attempt <= 2 ? null : log.Log;
        });

        await StarvedPool.RunAsync(() =>
        {
            Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "tried early", out _));
            Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "tried late", out _));
            waiting.Close();
            return true;
        });

        Assert.Contains("tried early", Assert.Single(log.Lines()).GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>An agent's line that failed early in the quit's last pass goes back to its bridge even if a terminal's write then took the rest of the time.</summary>
    [Fact]
    public async Task QuittingWhileNoPoolThreadIsFree_HandsAnAgentsLineBack_AfterATerminalsWriteTookTheRest()
    {
        using var log = new OwnerLog(_home);
        using var busy = AuditLog.AcquireWriteLock(log.Path);
        Assert.NotNull(busy);
        var tries = 0;
        var waiting = new WaitingToUnlock(TimeProvider.System, () =>
        {
            // Each line's first try is one and two; the quit's first pass makes three, the agent's, and four, the terminal's.
            if (Interlocked.Increment(ref tries) == 4)
            {
                Thread.Sleep(1500);
            }

            return log.Log;
        });

        var (record, underWay) = await StarvedPool.RunAsync(() =>
        {
            var agent = waiting.TryAdd(UnlockWaitKind.Agent, "editor", _vault, "a value", out _);
            Assert.NotNull(agent);
            Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _));
            waiting.Close();
            return (waiting.AgentRecord(agent.Token, _vault.Key), waiting.StartCancellation(agent.Token, _vault.Key));
        });

        Assert.False(underWay);
        Assert.False(record);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_home, recursive: true);
        }
        catch (IOException)
        {
            // A test that cannot clean up its temporary directory has still made its point.
        }
    }

    // Begun on a thread of its own, so connecting needs no pool thread either.
    private Task<(string? Token, string Refusal)> Ask(string requester) =>
        Task.Factory.StartNew(
            () => LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, requester, "a value", CancellationToken.None),
            CancellationToken.None,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
            TaskScheduler.Default).Unwrap();
}

[CollectionDefinition(nameof(PoolStarvedAlone), DisableParallelization = true)]
public sealed class PoolStarvedAlone;
