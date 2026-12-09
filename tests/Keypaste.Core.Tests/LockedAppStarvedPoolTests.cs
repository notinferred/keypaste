using System.Diagnostics;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A locked app whose thread pool has no thread free still takes each request to wait that arrives meanwhile, and holds it once a thread is free.</summary>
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
        var asked = await Task.Factory.StartNew(
            () => WhileNoPoolThreadIsFree(() => Enumerable.Range(0, requesters).Select(i => Ask($"agent {i}")).ToArray()),
            CancellationToken.None,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
            TaskScheduler.Default);

        var replies = await Task.WhenAll(asked).WaitAsync(_wait, Token);

        for (var i = 0; i < requesters; i++)
        {
            Assert.True(replies[i].Token is not null, $"requester {i}, asking while the app had no pool thread free, was not held: {replies[i].Refusal}");
        }

        Assert.Equal(requesters, Volatile.Read(ref added));
        Assert.Equal(requesters, waiting.Waiting.Count);
        Assert.Null(unreachable);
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

    // Caps the pool at its floor and holds every one of its threads until act has run.
    private static T WhileNoPoolThreadIsFree<T>(Func<T> act)
    {
        ThreadPool.GetMinThreads(out var floor, out _);
        ThreadPool.GetMaxThreads(out var workers, out var completions);
        Assert.True(ThreadPool.SetMaxThreads(floor, completions), "the pool could not be capped");
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            for (var i = 0; i < floor; i++)
            {
                ThreadPool.UnsafeQueueUserWorkItem(_ => released.Task.Wait(), null);
            }

            var started = Stopwatch.GetTimestamp();
            int free;
            while (true)
            {
                ThreadPool.GetAvailableThreads(out free, out _);
                if (free == 0 || Stopwatch.GetElapsedTime(started) > _wait)
                {
                    break;
                }

                Thread.Sleep(10);
            }

            Assert.True(free == 0, $"{free} of the pool's {floor} threads stayed free");
            return act();
        }
        finally
        {
            released.SetResult();
            ThreadPool.SetMaxThreads(workers, completions);
        }
    }
}

[CollectionDefinition(nameof(PoolStarvedAlone), DisableParallelization = true)]
public sealed class PoolStarvedAlone;
