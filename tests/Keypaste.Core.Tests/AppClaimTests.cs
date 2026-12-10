using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>One app process per user and home, which a second start reaches only to ask it to show its window and offer a file on its unlock screen.</summary>
[Trait("Level", "Integration")]
public sealed class AppClaimTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _nobody = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan _atOnce = TimeSpan.FromSeconds(5);

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-app-claim-tests-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ASecondClaimOnOneHome_IsRefusedUntilTheFirstIsReleased()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var first));

        using (first)
        {
            Assert.False(AppClaim.TryAcquire(_home, out var second));
            Assert.Null(second);
            second?.Dispose();
        }

        Assert.True(AppClaim.TryAcquire(_home, out var again));
        again.Dispose();
    }

    [Fact]
    public void TwoHomes_DoNotContendAndHaveTheirOwnEndpoints()
    {
        var other = Directory.CreateTempSubdirectory("keypaste-app-claim-tests-").FullName;

        try
        {
            Assert.True(AppClaim.TryAcquire(_home, out var first));
            using (first)
            {
                Assert.True(AppClaim.TryAcquire(other, out var second));
                using (second)
                {
                    Assert.NotEqual(first.Endpoint, second.Endpoint);
                    Assert.Equal(AppClaim.EndpointFor(_home), first.Endpoint);
                    Assert.StartsWith(AppClaim.Prefix, first.Endpoint, StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            Directory.Delete(other, recursive: true);
        }
    }

    [Fact]
    public void AHolderThatIsNotListening_AnswersNoStart()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            Assert.False(Ask(_nobody));
        }
    }

    [Fact]
    public async Task ASecondStart_IsAnsweredOnceTheHolderHasShownItsWindow()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            using var shown = new SemaphoreSlim(0);
            using var listening = claim.Listen(() => Shown(shown), _ => { });

            Assert.True(Ask(_wait));
            Assert.True(await shown.WaitAsync(TimeSpan.Zero, Token), "the start was answered before the window was shown");

            Assert.True(Ask(_wait));
            Assert.True(await shown.WaitAsync(TimeSpan.Zero, Token), "a second start was not answered");
            Assert.Equal(2, claim.Requests);
        }
    }

    [Fact]
    public async Task AHolderTooBusyToShowItsWindow_IsNotTakenForAnAnswer()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            var never = new TaskCompletionSource();
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var listening = claim.Listen(
                () =>
                {
                    reached.TrySetResult();
                    return never.Task;
                },
                _ => { });

            // The start waits until the holder has its request, so the answer it is denied is the busy holder's.
            var heard = false;
            var asking = Task.Factory.StartNew(
                () =>
                {
                    var shown = AppClaim.AskToShow(_home, TimeSpan.FromSeconds(3), out var taken, out heard);
                    Assert.Null(taken);
                    return shown;
                },
                Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            await reached.Task.WaitAsync(_wait, Token);
            Assert.False(await asking);
            Assert.True(heard, "the start was not told the busy holder took its request");
        }
    }

    /// <summary>
    /// A start that gave up before a busy holder reached its knock still has the window shown, on every system: Windows once
    /// dropped it, where macOS and Linux showed it.
    /// </summary>
    [Fact]
    public async Task AStartThatGaveUpBeforeABusyHolderReachedIt_StillHasTheWindowShown()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            var busy = new TaskCompletionSource();
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var shown = new SemaphoreSlim(0);
            var calls = 0;
            using var listening = claim.Listen(
                path =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        reached.TrySetResult();
                        return busy.Task;
                    }

                    Assert.Null(path);
                    return Shown(shown);
                },
                _ => { });

            await using var first = new NamedPipeClientStream(
                ".", claim.Endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await first.ConnectAsync(_wait, Token);
            await reached.Task.WaitAsync(_wait, Token);

            await using (var gaveUp = new NamedPipeClientStream(
                ".", claim.Endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                await gaveUp.ConnectAsync(_wait, Token);
            }

            busy.SetResult();

            Assert.True(await shown.WaitAsync(_wait, Token), "the start that gave up before the holder reached it was not shown the window");
            Assert.Equal(2, claim.Requests);
        }
    }

    /// <summary>
    /// A start naming a file that gave up before a busy holder reached it still has that file offered, on every system:
    /// Windows once showed the window without it, since the request waited in the start's write for a reader that came too late.
    /// </summary>
    [Fact]
    public async Task AStartNamingAFileThatGaveUpBeforeABusyHolderReachedIt_HasThatFileOffered()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            var path = Path.Combine(_home, "a vault.kdbx");
            var busy = new TaskCompletionSource();
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var offered = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            using var listening = claim.Listen(
                named =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        reached.TrySetResult();
                        return busy.Task;
                    }

                    offered.TrySetResult(named);
                    return Task.CompletedTask;
                },
                _ => { });

            await using var first = new NamedPipeClientStream(
                ".", claim.Endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await first.ConnectAsync(_wait, Token);
            await reached.Task.WaitAsync(_wait, Token);

            var shown = AppClaim.AskToShow(_home, _nobody, out var taken, out var heard, path);
            taken?.Dispose();
            Assert.False(shown);
            Assert.Null(taken);
            Assert.True(heard, "the start was not told the busy holder took its request");

            busy.SetResult();

            Assert.Equal(path, await offered.Task.WaitAsync(_wait, Token));
        }
    }

    /// <summary>What a gone start left names a file only when it is a whole request: cut short before its newline, or not UTF-8, it names nothing.</summary>
    [Fact]
    public void What_a_gone_start_left_names_a_file_only_as_a_whole_request()
    {
        var path = Path.Combine(_home, "a vault.kdbx");
        var whole = HandedFile.Request(path);

        Assert.Equal(path, AppClaim.RequestIn(whole));
        Assert.Null(AppClaim.RequestIn(whole[..^1]));
        Assert.Null(AppClaim.RequestIn([.. "/a/"u8, 0xC3, 0x28, (byte)'\n']));
        Assert.Null(AppClaim.RequestIn([]));
    }

    /// <summary>Starts naming nothing that gave up while a show is still under way are folded into it; one naming a file is offered it.</summary>
    [Fact]
    public void StartsThatGaveUp_WhileAShowIsUnderWay_AreFoldedIntoIt_UnlessTheyNameAFile()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            var path = Path.Combine(_home, "a vault.kdbx");
            var showing = new TaskCompletionSource();
            var shows = new List<string?>();
            Task Show(string? named)
            {
                shows.Add(named);
                return showing.Task;
            }

            claim.ShowUnanswered(null, Show);
            claim.ShowUnanswered(null, Show);
            Assert.Equal([null], shows);

            claim.ShowUnanswered(path, Show);
            claim.ShowUnanswered(null, Show);
            Assert.Equal([null, path], shows);

            showing.SetResult();
            claim.ShowUnanswered(null, Show);
            Assert.Equal([null, path, null], shows);
            Assert.Equal(5, claim.Requests);
        }
    }

    [Fact]
    public async Task AHolderThatQuitsWhileAStartWaits_LeavesThatStartTheHome()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            AppClaim? taken = null;
            var clock = new ReadCountingClock();
            var asking = Task.Run(() => AppClaim.AskToShow(_home, _wait, out taken, clock: clock), Token);

            // Three reads: the start's own, then one attempt's budget and the look at it after, so the start found the home held and asks again.
            await Eventually.HoldsAsync(() => asking.IsCompleted || clock.Reads >= 3, _wait, "the start never asked");
            Assert.False(asking.IsCompleted, "the start ended while the home was held");
            claim.Dispose();

            // Its clock never moves, so only taking the freed home ends the start.
            Assert.False(await asking.WaitAsync(_wait, Token));
            Assert.NotNull(taken);
            taken.Dispose();
        }
    }

    [Fact]
    public async Task MoreThanAPathFromAPeer_NamesNothing_AndTheNextStartIsStillAnswered()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            using var shown = new SemaphoreSlim(0);
            string? named = "unset";
            using var listening = claim.Listen(
                path =>
                {
                    named = path;
                    return Shown(shown);
                },
                _ => { });

            await using (var peer = new NamedPipeClientStream(
                ".", claim.Endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                peer.Connect(_wait);

                try
                {
                    await peer.WriteAsync(new byte[64 * 1024], Token);
                }
                catch (IOException)
                {
                    // The holder hangs up without reading, which can end the write.
                }
            }

            Assert.True(await shown.WaitAsync(_wait, Token), "a connection that sent bytes was not a request to show");
            Assert.Null(named);

            Assert.True(Ask(_wait));
            Assert.True(await shown.WaitAsync(_wait, Token), "the start after it was not answered");
        }
    }

    [Fact]
    public void ASecondStartNamingAFile_IsAnsweredWithThatFile()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            var path = Path.Combine(_home, "a vault.kdbx");
            var told = new List<string?>();
            using var listening = claim.Listen(
                named =>
                {
                    told.Add(named);
                    return Task.CompletedTask;
                },
                _ => { });

            Assert.True(Ask(_wait, path));
            Assert.True(Ask(_wait));

            Assert.Equal([path, null], told);
        }
    }

    [Fact]
    public async Task AHolderOfAnEarlierVersion_ThatAnswersWithoutReading_StillAnswersAStartNamingAFile()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            await using var earlier = new NamedPipeServerStream(
                claim.Endpoint, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var answering = AnswerUnread(earlier);

            // Longer than a pipe's buffer, so the write cannot finish before that holder hangs up.
            Assert.True(Ask(_wait, Path.Combine(_home, new string('a', 200), new string('b', 200), new string('c', 200), "a.kdbx")));
            await answering.WaitAsync(_wait, Token);
        }
    }

    private static async Task AnswerUnread(NamedPipeServerStream pipe)
    {
        await pipe.WaitForConnectionAsync(Token);
        await pipe.WriteAsync(new byte[] { 1 }, Token);
        await pipe.FlushAsync(Token);
        pipe.Disconnect();
    }

    [Fact]
    public async Task APeerThatSendsNothing_AsAnEarlierStartDoes_IsStillAnsweredWithin()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            using var shown = new SemaphoreSlim(0);
            var clock = new ManualClock();
            using var listening = claim.Listen(() => Shown(shown), _ => { }, clock);

            await using var peer = new NamedPipeClientStream(
                ".", claim.Endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            peer.Connect(_wait);

            var reply = new byte[1];
            var reading = peer.ReadAsync(reply, Token).AsTask();
            await Eventually.HoldsAsync(() => clock.PendingTimers > 0, _wait, "the listener set no second for the peer's request");
            Assert.False(reading.IsCompleted, "the peer was answered before its second to send a request was up");

            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(1, await reading.WaitAsync(_wait, Token));
            Assert.True(await shown.WaitAsync(_atOnce, Token));
        }
    }

    [Fact]
    public void AStoppedListener_LeavesNothingAnswering()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            claim.Listen(() => Task.CompletedTask, _ => { }).Dispose();

            Assert.False(Ask(_nobody));
        }
    }

    [Fact]
    public void AnEndpointSomebodyElseTookFirst_IsReportedRatherThanListenedOn()
    {
        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            using var taken = TakeName(claim.Endpoint);
            string? reason = null;

            using var listening = claim.Listen(() => Task.CompletedTask, why => reason = why);

            Assert.False(string.IsNullOrEmpty(reason), "a name somebody else holds was not reported");
            Assert.Equal(0, claim.Requests);
        }
    }

    [Fact]
    public void ASocketFileTheRuntimeRefuses_EndsAStartAtOnce()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("Windows has no socket file, and root may connect to any");
            return;
        }

        Assert.True(AppClaim.TryAcquire(_home, out var claim));
        using (claim)
        {
            var path = SocketPath(claim.Endpoint);
            using var squatter = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

            try
            {
                squatter.Bind(new UnixDomainSocketEndPoint(path));
                squatter.Listen(1);
                File.SetUnixFileMode(path, UnixFileMode.None);

                var started = Stopwatch.GetTimestamp();
                Assert.False(Ask(_wait));
                Assert.True(Stopwatch.GetElapsedTime(started) < _atOnce, "a refused start waited out its time");
            }
            finally
            {
                File.Delete(path);
            }
        }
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

    private bool Ask(TimeSpan wait, string? path = null)
    {
        var shown = AppClaim.AskToShow(_home, wait, out var taken, path);
        Assert.Null(taken);
        taken?.Dispose();
        return shown;
    }

    private static Task Shown(SemaphoreSlim shown)
    {
        shown.Release();
        return Task.CompletedTask;
    }

    // Where .NET puts a named pipe on Unix.
    private static string SocketPath(string endpoint) => Path.Combine(Path.GetTempPath(), "CoreFxPipe_") + endpoint;

    // A name held as another user's would be: a directory at the socket path on Unix, which binding cannot replace, and on Windows a pipe this process made first.
    private static IDisposable TakeName(string endpoint)
    {
        if (OperatingSystem.IsWindows())
        {
            return new NamedPipeServerStream(endpoint, PipeDirection.InOut, 2, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }

        var path = SocketPath(endpoint);
        Directory.CreateDirectory(path);
        return new Removed(path);
    }

    private sealed class Removed(string directory) : IDisposable
    {
        public void Dispose() => Directory.Delete(directory);
    }

    /// <summary>A clock that never moves and counts how often its time is read, so a test can tell a wait on it has begun.</summary>
    private sealed class ReadCountingClock : TimeProvider
    {
        private readonly ManualClock _still = new();
        private int _reads;

        internal int Reads => Volatile.Read(ref _reads);

        public override long TimestampFrequency => _still.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => _still.GetUtcNow();

        public override long GetTimestamp()
        {
            Interlocked.Increment(ref _reads);
            return _still.GetTimestamp();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            _still.CreateTimer(callback, state, dueTime, period);
    }
}
