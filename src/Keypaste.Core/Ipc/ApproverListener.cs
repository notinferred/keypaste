using System.Globalization;
using System.IO.Pipes;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Ipc;

/// <summary>
/// Accepts bridge connections on a named pipe and hands each request to a handler.
/// </summary>
/// <remarks>
/// <para>
/// A fresh <see cref="NamedPipeServerStream"/> per connection, which is what Windows requires — an
/// instance is consumed the moment a client connects — and what .NET's Unix implementation supports
/// by sharing one listening socket between instances on the same path. The same accept loops cover both.
/// </para>
/// <para>
/// <b><see cref="PendingInstances"/> accept loops run at once</b>, each with an instance waiting, so a bridge
/// opening all its lanes together is connected by the operating system alone. On Windows a connect finds no
/// instance until a loop has run again to create one, and a busy thread pool can delay that past the
/// bridge's connect timeout, which reports no approver running; a Unix socket queues the connect instead.
/// </para>
/// <para>
/// <b>Two clients at once is the case that matters</b>, not an edge case: Claude Desktop and Claude
/// Code each spawn their own bridge, and both may be connected to one approver. That is why
/// connections are handled concurrently rather than one at a time, and why each gets its own
/// connection id.
/// </para>
/// <para>
/// A connection that misbehaves — a frame that will not parse, a frame over the size limit, a peer
/// that vanishes — costs that connection and nothing else. The approver holds the unlocked vault,
/// so it is the last process in keypaste that may be brought down by something a peer sent.
/// </para>
/// <para>
/// Every request is read, and every reply written, under <see cref="MessageFramer.MaximumFrameBytes"/>,
/// except a reply carrying an attachment, which is written under
/// <see cref="ApproverWire.MaximumAttachmentReplyFrameBytes"/>.
/// </para>
/// <para>
/// <b>At most <see cref="MaxConnections"/> are served at once</b>, and one more is closed as soon as
/// it connects, so a process opening connections it never uses cannot exhaust the approver. Nothing
/// closes an idle connection: a bridge waits between an agent's requests.
/// </para>
/// <para>
/// Each connection's program is named once, as it is accepted, and every line written while answering it names
/// that program (<see cref="PipeCaller"/>); its prompts name the app it runs in when it is keypaste's own program
/// (Approval's <c>RequesterIdentity</c>). Nothing is refused for either.
/// </para>
/// <para>
/// A listener may answer only some kinds of request, as the app's launch endpoint does, and then ends a
/// connection sending any other kind unanswered, as it ends one sending a kind this version does not know.
/// </para>
/// </remarks>
public sealed class ApproverListener : IDisposable
{
    /// <summary>How many connections are served at once.</summary>
    public const int MaxConnections = 64;

    /// <summary>How many instances wait for a connection at once: one for each lane a bridge may open together.</summary>
    internal const int PendingInstances = WaitingRequests.MaximumPerAsker + 1;

    private const string _connectionPrefixDefault = "conn-";

    private static readonly TimeSpan _deliveryBound = TimeSpan.FromSeconds(1);

    private readonly string _pipeName;
    private readonly IApproverHandler _handler;
    private readonly int _maxConnections;
    private readonly IReadOnlySet<ApproverMessageKind>? _serves;
    private readonly string _connectionPrefix;
    private readonly NamedPipeServerStream?[] _waiting = new NamedPipeServerStream?[PendingInstances];
    private int _connections;
    private int _serving;
    private bool _disposed;

    /// <summary>Builds a listener, binding the pipe immediately.</summary>
    /// <param name="pipeName">The pipe to listen on, from <see cref="ApproverEndpoint.Resolve"/>.</param>
    /// <param name="handler">What answers the requests.</param>
    /// <exception cref="ArgumentNullException">Any argument is null.</exception>
    /// <exception cref="IOException">The name is already taken.</exception>
    /// <remarks>
    /// Binding in the constructor rather than in <see cref="RunAsync"/> is deliberate twice over:
    /// An owner fails at startup on a name somebody else holds, rather than appearing
    /// to work and never accepting anything; and a bridge started in the same breath cannot lose a
    /// race against a pipe that does not exist yet.
    /// </remarks>
    public ApproverListener(string pipeName, IApproverHandler handler)
        : this(pipeName, handler, MaxConnections, serves: null, _connectionPrefixDefault)
    {
    }

    /// <summary>Builds a listener that serves at most <paramref name="maxConnections"/> at once; a test seam.</summary>
    internal ApproverListener(string pipeName, IApproverHandler handler, int maxConnections)
        : this(pipeName, handler, maxConnections, serves: null, _connectionPrefixDefault)
    {
    }

    /// <summary>Builds a listener that answers only the kinds of request in <paramref name="serves"/>.</summary>
    /// <param name="pipeName">The pipe to listen on.</param>
    /// <param name="handler">What answers the requests.</param>
    /// <param name="serves">The kinds answered; a connection sending any other ends unanswered.</param>
    /// <param name="connectionPrefix">What each connection id starts with, so no id is one another listener gives the same handler.</param>
    internal ApproverListener(string pipeName, IApproverHandler handler, IReadOnlySet<ApproverMessageKind> serves, string connectionPrefix)
        : this(pipeName, handler, MaxConnections, serves, connectionPrefix)
    {
    }

    private ApproverListener(
        string pipeName,
        IApproverHandler handler,
        int maxConnections,
        IReadOnlySet<ApproverMessageKind>? serves,
        string connectionPrefix)
    {
        ArgumentNullException.ThrowIfNull(pipeName);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(connectionPrefix);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConnections, 1);

        _pipeName = pipeName;
        _handler = handler;
        _maxConnections = maxConnections;
        _serves = serves;
        _connectionPrefix = connectionPrefix;
        _waiting[0] = Create();
    }

    /// <summary>The clock a stopping listener's one second more for each delivery runs on.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>How many connections have been accepted. A status line, not a decision input.</summary>
    public int Accepted => Volatile.Read(ref _connections);

    /// <summary>Accepts connections until cancelled.</summary>
    /// <param name="cancellationToken">Cancelled to stop listening.</param>
    /// <returns>A task that completes once the listener has stopped accepting.</returns>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await Task.WhenAll(Enumerable.Range(0, PendingInstances).Select(slot => AcceptAsync(slot, cancellationToken))).ConfigureAwait(false);
    }

    private async Task AcceptAsync(int slot, CancellationToken cancellationToken)
    {
        var live = new List<Task>();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var pipe = Interlocked.Exchange(ref _waiting[slot], null) ?? Create();

                try
                {
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
                catch (Exception)
                {
                    // One refused connection, not one dead approver. Rethrowing here ends the accept
                    // loop and with it the only process holding the unlocked vault - which is what
                    // this type's own summary says must not be reachable from something a peer sent.
                    // Cancellation still propagates above, because that is how this is asked to stop.
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    continue;
                }

                // The next instance goes up before this one is served, so there is no window in
                // which a second bridge finds nothing listening.
                _waiting[slot] = Create();

                // Counted rather than read off the tasks, so a connection is free again by the time its
                // handler hears it ended, not at some later turn of this loop.
                if (Interlocked.Increment(ref _serving) > _maxConnections)
                {
                    Interlocked.Decrement(ref _serving);
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    continue;
                }

                var id = string.Create(CultureInfo.InvariantCulture, $"{_connectionPrefix}{Interlocked.Increment(ref _connections)}");

                live.RemoveAll(task => task.IsCompleted);
                live.Add(ServeAsync(pipe, id, cancellationToken));
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation is how this stops.
        }

        await Task.WhenAll(live).ConfigureAwait(false);
    }

    private NamedPipeServerStream Create() =>
        new(
            _pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ServeAsync(NamedPipeServerStream pipe, string connectionId, CancellationToken cancellationToken)
    {
        var counted = new WriteCountingStream(pipe);
        var framer = new MessageFramer(counted);
        Task<byte[]?>? next = null;
        var hearsPlaces = false;

        try
        {
            // Off the accept loop, since a signature check and the comparison with keypaste's own program read the caller's file.
            (PipeCaller.Current, PipeCaller.Lineage) = await Task.Run(() => PipeCaller.Identify(pipe), cancellationToken).ConfigureAwait(false);
            next = framer.ReadAsync(cancellationToken).AsTask();

            while (await next.ConfigureAwait(false) is { } frame)
            {
                // Read ahead while the request is decided. A peer sends nothing until it has its
                // reply, so this read ending first means it hung up, withdrew it or spoke out of turn.
                next = framer.ReadAsync(cancellationToken).AsTask();

                var kind = ApproverProtocol.KindOf(frame);
                Outgoing? outgoing = null;
                byte[]? reply = null;

                // A peer that says it reads places is told them for every request after its attachment; an older one never is.
                if (kind == ApproverMessageKind.Attach)
                {
                    hearsPlaces = ApproverProtocol.HearsPlaces(frame);
                }

                try
                {
                    var places = hearsPlaces ? new PlaceWriter(framer) : null;
                    var told = Task.CompletedTask;

                    try
                    {
                        outgoing = await AnswerWhileWaitedForAsync(frame, kind, connectionId, next, places, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        // No word on a place follows the reply.
                        told = places?.CloseAsync() ?? told;
                    }

                    reply = outgoing?.Frame;

                    if (outgoing is null || reply is null)
                    {
                        // Unparseable, a kind this version does not serve, or a peer no longer waiting.
                        // Ending the connection is the whole response: replying to a message we could
                        // not read would mean guessing what it asked for.
                        return;
                    }

                    // A reply, and the places told before it, are delivered for as long as the peer takes to read them, and a stop
                    // gives them one second more: a request a lock or a shutdown withdrew still has its denial to deliver, which the
                    // owner has recorded, rather than a reply that never came, and a peer that reads nothing holds no stop longer.
                    using var delivery = new CancellationTokenSource(Timeout.InfiniteTimeSpan, Clock);
                    using var stopping = cancellationToken.Register(
                        static state => ((CancellationTokenSource)state!).CancelAfter(_deliveryBound), delivery);

                    // No word on a place crosses the reply either, so one still being written is waited for under the same bound.
                    if (!await Told(told, delivery.Token).ConfigureAwait(false))
                    {
                        Undelivered(connectionId, frame, reply);
                        return;
                    }

                    // The last check before the bytes go, with nothing waited for between it and the write.
                    if (outgoing.Release?.Start() is { } stop)
                    {
                        CryptographicOperations.ZeroMemory(reply);
                        reply = outgoing.Refuse(stop);
                    }

                    if (await DeliverAsync(framer, counted, reply, MaximumReplyFrameBytes(kind), delivery.Token).ConfigureAwait(false) is { } failed)
                    {
                        // A peer can go between the decision and the write without its read ending first, as on a Windows pipe.
                        if (!failed.Delivered)
                        {
                            Undelivered(connectionId, frame, reply);
                        }

                        throw failed.Error;
                    }
                }
                finally
                {
                    // A request may carry a value to save and a reply a released one.
                    CryptographicOperations.ZeroMemory(frame);
                    CryptographicOperations.ZeroMemory(reply);
                    CryptographicOperations.ZeroMemory(outgoing?.Frame);
                }
            }
        }
        catch (Exception)
        {
            // A peer that went away, a frame over the limit, a pipe torn down under us, and anything
            // else the handler throws: a narrower filter misses something reachable from a peer's
            // bytes, and ServeAsync is fire-and-forget, so it surfaces at shutdown instead of here.
            // One connection's problem and never the approver's — this is the outermost boundary
            // between a peer and the process holding the unlocked vault (law 7).
        }
        finally
        {
            framer.Dispose();

            // The framer's stream owns the pipe; disposed here as well, so no path leaves it open.
            await pipe.DisposeAsync().ConfigureAwait(false);

            // Closing the pipe ends a read still pending; its outcome is nobody's to act on.
            _ = next?.ContinueWith(static read => read.Exception, TaskScheduler.Default);
            Interlocked.Decrement(ref _serving);
            _handler.Disconnected(connectionId);
        }
    }

    /// <summary>Whether the places told ahead of a reply were written before <paramref name="delivery"/> ran out; the connection then ends with them unwritten.</summary>
    internal static async Task<bool> Told(Task told, CancellationToken delivery)
    {
        try
        {
            await told.WaitAsync(delivery).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The bound a reply to this kind of request is written under: an attachment's, or one frame.</summary>
    private static int MaximumReplyFrameBytes(ApproverMessageKind request) => request switch
    {
        // The encoder holds every reply but an attachment's to one frame.
        ApproverMessageKind.Credential => ApproverWire.MaximumAttachmentReplyFrameBytes,
        _ => MessageFramer.MaximumFrameBytes,
    };

    /// <summary>Answers one request, withdrawing it if its peer stops waiting first.</summary>
    /// <param name="frame">The request.</param>
    /// <param name="kind">The request's kind.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="peer">The read of the peer's next frame, which ends early only if it hung up, withdrew the request or spoke out of turn.</param>
    /// <param name="places">Tells the peer its request's place in the waiting line, or null for a peer that reads none.</param>
    /// <param name="cancellationToken">Cancelled when the listener stops.</param>
    /// <returns>The reply, or null when the request was unreadable or nobody is waiting for it.</returns>
    /// <remarks>
    /// <para>
    /// A prompt raised for a peer that has gone comes down rather than waiting out its window for an
    /// answer nobody will receive. A stopping listener is not a peer that went: its withdrawn requests
    /// still have their denials to deliver.
    /// </para>
    /// <para>
    /// A withdrawal ends the connection after the owner reports whether it recorded the request. The bridge needs that confirmation to avoid duplicate records.
    /// </para>
    /// </remarks>
    private async Task<Outgoing?> AnswerWhileWaitedForAsync(
        byte[] frame,
        ApproverMessageKind kind,
        string connectionId,
        Task<byte[]?> peer,
        PlaceWriter? places,
        CancellationToken cancellationToken)
    {
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Withdrawals.Add(exchange.Token);
        LinePlaces.Told = places is null ? null : places.Tell;
        var answering = AnswerAsync(frame, kind, connectionId, exchange.Token).AsTask();

        if (await Task.WhenAny(answering, peer).ConfigureAwait(false) == peer
            && !cancellationToken.IsCancellationRequested)
        {
            await exchange.CancelAsync().ConfigureAwait(false);
            var settled = await Settled(answering).ConfigureAwait(false);
            var withdrew = peer.IsCompletedSuccessfully
                && await peer.ConfigureAwait(false) is { } next
                && ApproverProtocol.KindOf(next) == ApproverMessageKind.Withdraw;

            if (!withdrew && settled is not null)
            {
                Undelivered(connectionId, frame, settled.Frame);
                CryptographicOperations.ZeroMemory(settled.Frame);
            }

            return withdrew ? settled : null;
        }

        return await answering.ConfigureAwait(false);
    }

    /// <summary>
    /// Tells the peer its request's place in the waiting line as it changes, ahead of the reply and never after it, so it
    /// waits for the cards ahead of it (<see cref="LinePlaces"/>). A write that fails is the reply's problem, not this one's.
    /// </summary>
    internal sealed class PlaceWriter(MessageFramer framer)
    {
        private readonly Lock _lock = new();
        private Task _writing = Task.CompletedTask;
        private bool _closed;

        /// <summary>Writes the place after any written before it, unless the reply has started. Safe from any thread.</summary>
        internal void Tell(int place)
        {
            lock (_lock)
            {
                if (!_closed)
                {
                    _writing = WriteAfterAsync(_writing, place);
                }
            }
        }

        /// <summary>Lets no other place through, and waits for those already on their way.</summary>
        internal Task CloseAsync()
        {
            lock (_lock)
            {
                _closed = true;
                return _writing;
            }
        }

        private async Task WriteAfterAsync(Task before, int place)
        {
            await before.ConfigureAwait(false);

            try
            {
                await framer.WriteAsync(ApproverProtocol.EncodeWaiting(place), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A peer gone is found by the reply's write.
            }
        }
    }

    /// <summary>
    /// Writes a reply, saying when that failed whether its bytes still reached the peer: a write the pipe accepted did, though
    /// the flush after it failed, as a Windows pipe's can once a pending read saw the peer close.
    /// </summary>
    /// <returns>Null once written and flushed; otherwise the failure, and whether the reply reached the peer before it.</returns>
    internal static async Task<(Exception Error, bool Delivered)?> DeliverAsync(
        MessageFramer framer, WriteCountingStream counted, byte[] reply, int maximumFrameBytes, CancellationToken cancellationToken)
    {
        var before = counted.Writes;

        try
        {
            await framer.WriteAsync(reply, maximumFrameBytes, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception failed)
        {
            return (failed, counted.Writes > before);
        }
    }

    /// <summary>Tells the handler a reply never reached its peer; what it does then is never the connection's problem.</summary>
    private void Undelivered(string connectionId, byte[] request, byte[] reply)
    {
        try
        {
            _handler.Undelivered(connectionId, request, reply);
        }
        catch (Exception)
        {
            // As every handler failure at this boundary: one connection's problem, never the approver's (law 7).
        }
    }

    /// <summary>A reply ready to write, and for one that gives a value what it leaves through.</summary>
    /// <param name="Frame">The encoded reply.</param>
    /// <param name="Release">What the value leaves through, or null for a reply that gives none.</param>
    private sealed record Outgoing(byte[] Frame, IRelease? Release = null)
    {
        private const string _unreleased = "the value had no release to leave through";

        /// <summary>Encodes what is sent in place of a value that was stopped.</summary>
        internal Func<ReleaseStop, byte[]> Refuse { get; private init; } = static _ => throw new InvalidOperationException(_unreleased);

        /// <exception cref="InvalidOperationException">It gives a value and has no release, so the connection ends with nothing sent.</exception>
        internal static Outgoing Of(CredentialReply reply) => reply.Decision != AuditDecision.Granted
            ? new Outgoing(ApproverProtocol.Encode(reply))
            : Through(reply.Release, () => ApproverProtocol.Encode(reply), stop => ApproverProtocol.Encode(new CredentialReply
            {
                Decision = AuditDecision.Denied,
                Method = stop.Method,
                Reason = stop.Reason,
                Entry = reply.Entry,
                Session = reply.Session,
                Recorded = stop.Recorded,
            }));

        /// <exception cref="InvalidOperationException">It gives values and has no release, so the connection ends with nothing sent.</exception>
        internal static Outgoing Of(SetReply reply) => reply.Decision != AuditDecision.Granted
            ? new Outgoing(ApproverProtocol.Encode(reply))
            : Through(reply.Release, () => ApproverProtocol.Encode(reply), stop => ApproverProtocol.Encode(new SetReply
            {
                Decision = AuditDecision.Denied,
                Method = stop.Method,
                Reason = stop.Reason,
                Session = reply.Session,
                Recorded = stop.Recorded,
            }));

        /// <exception cref="InvalidOperationException">It gives a value and has no release, so the connection ends with nothing sent.</exception>
        internal static Outgoing Of(ValueReply reply) => reply is not { Decision: AuditDecision.Granted, Outcome: ValueOutcome.Released }
            ? new Outgoing(ApproverProtocol.Encode(reply))
            : Through(reply.Release, () => ApproverProtocol.Encode(reply), stop => ApproverProtocol.Encode(new ValueReply(AuditDecision.Denied, stop.Method, stop.Reason) { Recorded = stop.Recorded, Session = reply.Session }));

        /// <exception cref="InvalidOperationException">It gives values and has no release, so the connection ends with nothing sent.</exception>
        internal static Outgoing Of(RunReply reply) => reply.Set.Outcome != EnvOutcome.Resolved
            ? new Outgoing(ApproverProtocol.Encode(reply))
            : Through(reply.Release, () => ApproverProtocol.Encode(reply), stop => ApproverProtocol.Encode(reply.Stopped(stop.Method, stop.Reason) with { Recorded = stop.Recorded }));

        /// <exception cref="InvalidOperationException">It gives a login and has no release, so the connection ends with nothing sent.</exception>
        internal static Outgoing Of(BrowserFillReply reply) => reply is not { Outcome: BrowserOutcome.Done, Logins.Count: > 0 }
            ? new Outgoing(ApproverProtocol.Encode(reply))
            : Through(reply.Release, () => ApproverProtocol.Encode(reply), stop => ApproverProtocol.Encode(new BrowserFillReply(OutcomeOf(stop), stop.Reason)));

        /// <exception cref="InvalidOperationException">It gives a code and has no release, so the connection ends with nothing sent.</exception>
        internal static Outgoing Of(BrowserCodeReply reply) => reply.Outcome != BrowserOutcome.Done
            ? new Outgoing(ApproverProtocol.Encode(reply))
            : Through(reply.Release, () => ApproverProtocol.Encode(reply), stop => ApproverProtocol.Encode(new BrowserCodeReply(OutcomeOf(stop), stop.Reason)));

        // One held in memory until used is on no line, so it has no release.
        internal static Outgoing Of(BrowserGenerateReply reply) => reply is not { Outcome: BrowserOutcome.Done, Release: { } release }
            ? new Outgoing(ApproverProtocol.Encode(reply))
            : Through(release, () => ApproverProtocol.Encode(reply), stop => ApproverProtocol.Encode(new BrowserGenerateReply(OutcomeOf(stop), stop.Reason)));

        private static BrowserOutcome OutcomeOf(ReleaseStop stop) => stop.Method == AuditMethod.VaultLocked ? BrowserOutcome.Locked : BrowserOutcome.Refused;

        private static Outgoing Through(IRelease? release, Func<byte[]> encode, Func<ReleaseStop, byte[]> refuse) =>
            release is null ? throw new InvalidOperationException(_unreleased) : new Outgoing(encode(), release) { Refuse = refuse };
    }

    private static async Task<Outgoing?> Settled(Task<Outgoing?> answering)
    {
        try
        {
            return await answering.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // What matters is that deciding it has finished; a failure has no reply to give.
            return null;
        }
    }

    private async ValueTask<Outgoing?> AnswerAsync(byte[] frame, ApproverMessageKind kind, string connectionId, CancellationToken cancellationToken)
    {
        if (_serves?.Contains(kind) == false)
        {
            return null;
        }

        // One message is one request: every line written while answering it carries the ID begun here.
        AuditRequest.Begin();

        return kind switch
        {
            ApproverMessageKind.Credential when ApproverProtocol.TryDecode(frame, out CredentialRequest? credential) =>
                Outgoing.Of(await _handler.RequestAsync(credential, connectionId, cancellationToken).ConfigureAwait(false)),
            ApproverMessageKind.Value when ApproverProtocol.TryDecode(frame, out ValueRequest? value) =>
                Outgoing.Of(await _handler.RequestValueAsync(value, connectionId, cancellationToken).ConfigureAwait(false)),
            ApproverMessageKind.Set when ApproverProtocol.TryDecode(frame, out SetRequest? set) =>
                Outgoing.Of(await _handler.RequestSetAsync(set, connectionId, cancellationToken).ConfigureAwait(false)),
            ApproverMessageKind.Run when ApproverProtocol.TryDecode(frame, out RunRequest? run) =>
                Outgoing.Of(await _handler.ReleaseRunAsync(run, connectionId, cancellationToken).ConfigureAwait(false)),
            ApproverMessageKind.BrowserRelease when ApproverProtocol.TryDecode(frame, out BrowserReleaseRequest? fill) =>
                Outgoing.Of(await _handler.ReleaseBrowserAsync(fill, connectionId, cancellationToken).ConfigureAwait(false)),
            ApproverMessageKind.BrowserCode when ApproverProtocol.TryDecode(frame, out BrowserCodeRequest? code) =>
                Outgoing.Of(await _handler.CodeBrowserAsync(code, connectionId, cancellationToken).ConfigureAwait(false)),
            ApproverMessageKind.BrowserGenerate when ApproverProtocol.TryDecode(frame, out BrowserGenerateRequest? generate) =>
                Outgoing.Of(await _handler.GenerateBrowserAsync(generate, connectionId, cancellationToken).ConfigureAwait(false)),
            _ => await EncodedAsync(frame, kind, connectionId, cancellationToken).ConfigureAwait(false) is { } encoded ? new Outgoing(encoded) : null,
        };
    }

    /// <summary>The replies that leave as they were encoded.</summary>
    private async ValueTask<byte[]?> EncodedAsync(byte[] frame, ApproverMessageKind kind, string connectionId, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case ApproverMessageKind.Attach when ApproverProtocol.TryDecode(frame, out AttachRequest? attach):
                return ApproverProtocol.Encode(
                    await _handler.AttachAsync(attach, connectionId, cancellationToken).ConfigureAwait(false));

            // Another version's, which is refused in words its own version reads.
            case ApproverMessageKind.Attach:
                return ApproverProtocol.RefuseOtherVersion(frame, _handler.NameOf);

            case ApproverMessageKind.Names when ApproverProtocol.TryDecode(frame, out NamesRequest? names):
                return ApproverProtocol.Encode(
                    await _handler.ListAsync(names, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.Find when ApproverProtocol.TryDecode(frame, out FindRequest? find):
                return ApproverProtocol.Encode(
                    await _handler.FindAsync(find, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.Shown when ApproverProtocol.TryDecode(frame, out ShownRequest? shown):
                return ApproverProtocol.Encode(
                    await _handler.ShownAsync(shown, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.HandOver when ApproverProtocol.TryDecode(frame, out HandOverRequest? handOver):
                return ApproverProtocol.Encode(
                    await _handler.HandOverAsync(handOver, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.Lock when ApproverProtocol.TryDecode(frame, out LockRequest? lockNow):
                return ApproverProtocol.Encode(
                    await _handler.LockAsync(lockNow, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.RulesChange when ApproverProtocol.TryDecode(frame, out StartOverRequest? startOver):
                return ApproverProtocol.Encode(
                    await _handler.StartOverAsync(startOver, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.Save when ApproverProtocol.TryDecode(frame, out SaveRequest? save):
                return ApproverProtocol.Encode(
                    await _handler.SaveAsync(save, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.ItemChange when ApproverProtocol.TryDecode(frame, out ItemChangeRequest? change):
                return ApproverProtocol.Encode(
                    await _handler.ChangeItemAsync(change, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.Edit when ApproverProtocol.TryDecode(frame, out EditRequest? editRequest):
                return ApproverProtocol.Encode(
                    await _handler.EditAsync(editRequest, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.ShareReceived when ApproverProtocol.TryDecode(frame, out ShareReceivedRequest? received):
                return ApproverProtocol.Encode(
                    await _handler.ShareReceivedAsync(received, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.AttachmentPart when ApproverProtocol.TryDecode(frame, out AttachmentPartRequest? part):
                try
                {
                    return ApproverProtocol.Encode(
                        await _handler.AddAttachmentPartAsync(part, connectionId, cancellationToken).ConfigureAwait(false));
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(part.Data);
                }

            case ApproverMessageKind.ItemExists:
                return ApproverProtocol.EncodeNoLookup();

            case ApproverMessageKind.BrowserPair when ApproverProtocol.TryDecode(frame, out BrowserPairRequest? pair):
                return ApproverProtocol.Encode(
                    await _handler.PairBrowserAsync(pair, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.BrowserCheck when ApproverProtocol.TryDecode(frame, out BrowserCheckRequest? check):
                return ApproverProtocol.Encode(
                    await _handler.CheckBrowserAsync(check, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.BrowserList when ApproverProtocol.TryDecode(frame, out BrowserListRequest? list):
                return ApproverProtocol.Encode(
                    await _handler.ListBrowserAsync(list, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.BrowserShow when ApproverProtocol.TryDecode(frame, out BrowserShowRequest? show):
                return ApproverProtocol.Encode(
                    await _handler.ShowBrowserAsync(show, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.BrowserSave when ApproverProtocol.TryDecode(frame, out BrowserSaveRequest? write):
                return ApproverProtocol.Encode(
                    await _handler.SaveBrowserAsync(write, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.BrowserHasCode when ApproverProtocol.TryDecode(frame, out BrowserHasCodeRequest? hasCode):
                return ApproverProtocol.Encode(
                    await _handler.HasCodeBrowserAsync(hasCode, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.BrowserNeverSites when ApproverProtocol.TryDecode(frame, out BrowserNeverSitesRequest? neverSites):
                return ApproverProtocol.Encode(
                    await _handler.NeverSitesBrowserAsync(neverSites, connectionId, cancellationToken).ConfigureAwait(false));

            case ApproverMessageKind.BrowserLock when ApproverProtocol.TryDecode(frame, out BrowserLockRequest? browserLock):
                return ApproverProtocol.Encode(
                    await _handler.LockBrowserAsync(browserLock, connectionId, cancellationToken).ConfigureAwait(false));

            default:
                return null;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        for (var slot = 0; slot < _waiting.Length; slot++)
        {
            Interlocked.Exchange(ref _waiting[slot], null)?.Dispose();
        }
    }
}
