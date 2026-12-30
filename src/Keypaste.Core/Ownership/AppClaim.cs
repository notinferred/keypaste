using System.Diagnostics.CodeAnalysis;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Principal;
using Keypaste.Core.Home;
using Keypaste.Infrastructure;
using Keypaste.Messages.Ipc;
using Polly;
using Polly.Retry;

namespace Keypaste.Core.Ownership;

/// <summary>
/// The desktop app's hold on keypaste's home for its user, so one app process runs per user and home,
/// and the endpoint a second start asks that process on to show its window.
/// </summary>
/// <remarks>
/// <para>
/// The open <c>sessions/app.lock</c> handle is the claim, as with <see cref="VaultClaim"/>: the
/// operating system closes it when its holder dies, so a crash leaves nothing holding the home.
/// </para>
/// <para>
/// The endpoint is a pipe restricted to the current user, as the approver's is, named from the
/// user's profile and the home. A connection asks for the window, and may name one file for the unlock
/// screen to select, so a process that reaches it can at most make the window show and offer that file
/// there; nothing it sends unlocks, imports or writes anything (THREATS.md T-29).
/// </para>
/// </remarks>
public sealed class AppClaim : IDisposable
{
    /// <summary>The claim's file in <see cref="VaultClaim.DirectoryName"/> under keypaste's home.</summary>
    public const string FileName = "app.lock";

    /// <summary>What every endpoint name starts with.</summary>
    public const string Prefix = "keypaste-app-";

    private static readonly TimeSpan _attempt = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _deliveryBound = TimeSpan.FromSeconds(1);
    private static readonly byte[] _shown = [1];

    private readonly ClaimHold? _held;
    private readonly Lock _late = new();
    private Task? _lateShow;
    private int _requests;

    private AppClaim(ClaimHold? held, string endpoint)
    {
        _held = held;
        Endpoint = endpoint;
    }

    /// <summary>The pipe a second start reaches this process on.</summary>
    public string Endpoint { get; }

    /// <summary>Whether this process holds the home; false where the claim could not be written, so another app may be running there.</summary>
    public bool HoldsHome => _held is not null;

    /// <summary>How many requests to show have arrived. A status, not a decision input.</summary>
    internal int Requests => Volatile.Read(ref _requests);

    /// <summary>Takes the one app process this user may run in <paramref name="home"/>.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <param name="claim">The claim, when no other process holds the home.</param>
    /// <returns><see langword="false"/> when another process holds the home.</returns>
    /// <remarks>
    /// A home the claim cannot be written in at all gives a claim that holds nothing, so the app still
    /// starts there, and its unlock reports the vault's claim failing for the same reason.
    /// </remarks>
    public static bool TryAcquire(string home, [NotNullWhen(true)] out AppClaim? claim)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        claim = null;
        var endpoint = EndpointFor(home);
        var directory = Path.Combine(home, VaultClaim.DirectoryName);
        var path = Path.Combine(directory, FileName);
        ClaimHold? held = null;

        try
        {
            HomeFiles.CreateOwnerOnlyFolder(directory);
            held = ClaimHold.Take(path);
            claim = new AppClaim(held, endpoint);
            held = null;
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            claim = new AppClaim(null, endpoint);
            return true;
        }
        finally
        {
            held?.Dispose();
        }
    }

    /// <summary>The endpoint of the app holding <paramref name="home"/> for this user.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <returns>A pipe name carrying a non-secret discriminator over the user and the home.</returns>
    public static string EndpointFor(string home)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var material = string.Join('\n', profile, VaultIdentity.Folded(PathIdentity.Canonical(home)));

        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(material), digest);

        return Prefix + Convert.ToHexStringLower(digest[..(VaultIdentity.KeyLength / 2)]);
    }

    /// <summary>Answers each start that asks this process to show its window.</summary>
    /// <param name="show">Shows the window, completing once it is shown; called on a pool thread.</param>
    /// <param name="unreachable">Told why, when the endpoint cannot be bound and no start can reach this process.</param>
    /// <param name="clock">The clock a start's second to send its request and read the answer runs on; null for the system's.</param>
    /// <returns>What stops listening.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <remarks>
    /// The endpoint is bound before this returns. A start is answered with one byte once
    /// <paramref name="show"/> completes, so a start reaching an app too busy to show its window is
    /// not told that it was shown.
    /// </remarks>
    public IDisposable Listen(Func<Task> show, Action<string> unreachable, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(show);

        return Listen(_ => show(), unreachable, clock);
    }

    /// <summary>Answers each start that asks this process to show its window, and is told the file it names, if any.</summary>
    /// <param name="show">Shows the window, given the file the start names or null, completing once it is shown; called on a pool thread.</param>
    /// <param name="unreachable">Told why, when the endpoint cannot be bound and no start can reach this process.</param>
    /// <param name="clock">The clock a start's second to send its request and read the answer runs on; null for the system's.</param>
    /// <returns>What stops listening.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <remarks>
    /// A connection that sends nothing well formed within a second, as a start from an earlier version sends nothing,
    /// is still a request to show the window, and so is a start that gave up before a busy app reached it, with the file it named.
    /// </remarks>
    public IDisposable Listen(Func<string?, Task> show, Action<string> unreachable, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(unreachable);

        var bounds = clock ?? TimeProvider.System;
        return new KnockListener(Endpoint, (pipe, stop) => ShowThenSayAsync(pipe, show, bounds, stop), unreachable, left => ShowUnanswered(RequestIn(left), show));
    }

    /// <summary>
    /// Asks the app holding <paramref name="home"/> for this user to show its window, and takes the home
    /// instead if that app quits while this waits.
    /// </summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <param name="wait">How long to wait for an answer, since the app may still be starting.</param>
    /// <param name="claim">The home's claim, when the app holding it quit meanwhile.</param>
    /// <param name="path">The file to offer on the unlock screen, or null to only show the window.</param>
    /// <param name="clock">The clock <paramref name="wait"/> runs on; null for the system's. Each attempt to connect is timed by the system.</param>
    /// <returns>Whether the running app showed its window.</returns>
    /// <remarks>
    /// An endpoint the runtime refuses, which another user's pipe or socket file is, ends the wait at
    /// once. The pipe is opened at the identification level, so whoever made it cannot act as this user.
    /// </remarks>
    public static bool AskToShow(string home, TimeSpan wait, out AppClaim? claim, string? path = null, TimeProvider? clock = null) =>
        AskToShow(home, wait, out claim, out _, path, clock);

    /// <summary>Asks the app holding <paramref name="home"/> to show its window, and says whether it heard the request though it did not answer in time.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <param name="wait">How long to wait for an answer.</param>
    /// <param name="claim">The home's claim, when the app holding it quit meanwhile.</param>
    /// <param name="heard">Whether the app took the request and was still busy when the wait ended, so it shows its window once it is free.</param>
    /// <param name="path">The file to offer on the unlock screen, or null to only show the window.</param>
    /// <param name="clock">The clock <paramref name="wait"/> runs on; null for the system's. Each attempt to connect is timed by the system.</param>
    /// <returns>Whether the running app showed its window.</returns>
    public static bool AskToShow(string home, TimeSpan wait, out AppClaim? claim, out bool heard, string? path = null, TimeProvider? clock = null)
    {
        var endpoint = EndpointFor(home);
        var request = HandedFile.Request(path);
        clock ??= TimeProvider.System;
        var asked = clock.GetTimestamp();

        (var reply, claim) = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = args => ValueTask.FromResult(
                    args.Outcome is { Exception: null, Result: (Reply.NotYet, null) } && clock.GetElapsedTime(asked) < wait),
                MaxRetryAttempts = int.MaxValue,
                Delay = TimeSpan.Zero,
            })
            .Build()
            .Execute(AskThenTake);

        heard = reply == Reply.Unanswered;
        return reply == Reply.Shown;

        (Reply, AppClaim?) AskThenTake()
        {
            var reply = Ask(endpoint, request, wait - clock.GetElapsedTime(asked), clock);
            return reply != Reply.Shown && TryAcquire(home, out var taken) ? (reply, taken) : (reply, null);
        }
    }

    /// <summary>Whether an app process holds <paramref name="home"/> now, which a request that finds keypaste closed asks before starting one.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <returns>False where nothing listens, and where only a socket file a crashed app left is there.</returns>
    /// <remarks>
    /// <para>
    /// No endpoint means no app. A Windows pipe ends with its app, so there the endpoint decides, asked without taking an instance.
    /// A socket file outlives its app, so on macOS and Linux the claim's lock decides, which the system lets go of when its holder dies.
    /// </para>
    /// <para>
    /// Nothing here takes a lock or connects: a look that held the claim for an instant could make an app starting in that instant exit,
    /// and any connection to the endpoint is a start asking for the window (<see cref="ClaimLook"/>).
    /// </para>
    /// </remarks>
    public static bool IsHeld(string home)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        if (!ApproverEndpoint.MayListen(EndpointFor(home)))
        {
            return false;
        }

        // Beside an endpoint, a look that can't tell reads as held, so a request starts no second app, as before the look.
        return OperatingSystem.IsWindows() || ClaimLook.Look(ClaimPath(home)) != ClaimState.Free;
    }

    /// <summary>
    /// Whether a process holds <paramref name="home"/>'s claim, listening or not: an app still starting, or <c>keypaste uninstall</c>,
    /// which holds it to keep the app closed and never listens.
    /// </summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <returns>On macOS and Linux, true only where the claim's lock, looked at as <see cref="IsHeld"/> looks, has a holder; false where the look can't tell, so the app is started as with no claim, and on Windows, whose claim can't be looked at without taking it.</returns>
    public static bool IsTaken(string home) => IsTaken(home, ClaimLook.ReadLockList);

    /// <summary>Whether a process holds <paramref name="home"/>'s claim, as <see cref="IsTaken(string)"/>, Linux's lock list read by <paramref name="readLocks"/>.</summary>
    /// <param name="home">keypaste's home directory.</param>
    /// <param name="readLocks">Reads <c>/proc/locks</c>' lines once; used on Linux alone.</param>
    /// <returns>As <see cref="IsTaken(string)"/>.</returns>
    internal static bool IsTaken(string home, Func<IEnumerable<string>> readLocks)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        return !OperatingSystem.IsWindows() && ClaimLook.Look(ClaimPath(home), readLocks) == ClaimState.Held;
    }

    private static string ClaimPath(string home) => Path.Combine(home, VaultClaim.DirectoryName, FileName);

    /// <summary>Releases the home for another process.</summary>
    public void Dispose() => _held?.Dispose();

    /// <summary>
    /// Shows the window for a start that gave up before its knock was reached, offering the file it named; a start that named
    /// none is folded into a show still under way.
    /// </summary>
    /// <remarks>Windows reports such a start apart from one it answers; macOS and Linux still accept it, and the window is shown either way.</remarks>
    internal void ShowUnanswered(string? path, Func<string?, Task> show)
    {
        Interlocked.Increment(ref _requests);

        lock (_late)
        {
            if (path is null && _lateShow is { IsCompleted: false })
            {
                return;
            }

            _lateShow = show(path);
        }
    }

    /// <summary>The file a start gone before it was accepted left in the pipe: its request only up to the delimiter a whole one ends with.</summary>
    internal static string? RequestIn(byte[] left) =>
        Array.IndexOf(left, (byte)'\n') is var end and >= 0 ? HandedFile.FromRequest(left.AsSpan(0, end)) : null;

    private async Task ShowThenSayAsync(NamedPipeServerStream pipe, Func<string?, Task> show, TimeProvider clock, CancellationToken stop)
    {
        Interlocked.Increment(ref _requests);
        var path = await ReadRequestAsync(pipe, clock, stop).ConfigureAwait(false);
        await show(path).WaitAsync(stop).ConfigureAwait(false);

        // A Windows pipe write waits for its reader, so a peer that never reads is given a second, not the listener.
        using var bound = new CancellationTokenSource(_deliveryBound, clock);
        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(stop, bound.Token);

        try
        {
            await pipe.WriteAsync(_shown, delivery.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException || (ex is OperationCanceledException && !stop.IsCancellationRequested))
        {
            // The start stopped waiting, or never read.
        }
    }

    private static async Task<string?> ReadRequestAsync(NamedPipeServerStream pipe, TimeProvider clock, CancellationToken stop)
    {
        using var bound = new CancellationTokenSource(_deliveryBound, clock);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(stop, bound.Token);
        using var framer = new MessageFramer(pipe, ownsStream: false);

        try
        {
            return await framer.ReadAsync(HandedFile.MaximumRequestBytes, read.Token).ConfigureAwait(false) is { } request
                ? HandedFile.FromRequest(request)
                : null;
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException || (ex is OperationCanceledException && !stop.IsCancellationRequested))
        {
            // Silence, or more than a path: still a knock, naming nothing.
            return null;
        }
    }

    // A Windows pipe write waits for its reader, and an app of an earlier version never reads, so the reply is awaited rather than the write.
    private static async Task SendAsync(NamedPipeClientStream pipe, byte[] request, CancellationToken stop)
    {
        try
        {
            await pipe.WriteAsync(request, stop).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // The app hung up having answered, or stopped answering, which the read says.
        }
    }

    private static Reply Ask(string endpoint, byte[] request, TimeSpan budget, TimeProvider clock)
    {
        if (budget < TimeSpan.Zero)
        {
            budget = TimeSpan.Zero;
        }

        using var pipe = new NamedPipeClientStream(
            ".",
            endpoint,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            TokenImpersonationLevel.Identification);

        try
        {
            pipe.Connect(budget < _attempt ? budget : _attempt);
        }
        catch (TimeoutException)
        {
            return Reply.NotYet;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException)
        {
            return Reply.Refused;
        }

        using var answered = new CancellationTokenSource(budget, clock);
        var shown = new byte[1];
        _ = SendAsync(pipe, request, answered.Token);

        try
        {
            return pipe.ReadAsync(shown, answered.Token).AsTask().GetAwaiter().GetResult() == 1 ? Reply.Shown : Reply.NotYet;
        }
        catch (OperationCanceledException)
        {
            // The app took the request and is still busy, so it shows its window once it is free.
            return Reply.Unanswered;
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            return Reply.NotYet;
        }
    }

    private enum Reply
    {
        Shown,
        NotYet,
        Unanswered,
        Refused,
    }
}
