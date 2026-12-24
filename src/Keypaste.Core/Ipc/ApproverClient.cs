using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Principal;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;
using Polly;
using Polly.Retry;

namespace Keypaste.Core.Ipc;

/// <summary>
/// The bridge's end of the pipe. Every failure is a null answer, with one deliberate exception.
/// </summary>
/// <remarks>
/// <para>
/// No approver running, a pipe that closed mid-request, a reply that will not parse — all of them
/// come back as <see langword="null"/>, which the bridge turns into a denial with a reason an agent
/// can act on. That is SECURITY.md law 7 expressed as a return type: there is no path through this
/// class that produces a credential by accident, and no exception that could skip the audit line
/// the bridge writes for a call nothing answered.
/// </para>
/// <para>
/// A listing, find, set, credential, save, item change, edit or run request the caller gives up on once
/// it was written is withdrawn, not abandoned: the owner still answers it, and that reply, which says
/// whether the owner recorded the request, is returned, so the bridge records one the owner could not
/// (THREATS.md T-6). The connection is spent after a withdrawal.
/// </para>
/// <para>
/// Requests are serialised, one at a time per connection, because the protocol is a plain
/// request-and-reply over one duplex stream with nothing to correlate two replies by. The MCP SDK
/// dispatches tool calls concurrently, so this genuinely happens rather than being theoretical.
/// </para>
/// <para>
/// <b>The one thing that throws is a second exchange arriving while the first is still running.</b>
/// The caller that owns this connection refuses that before it reaches here, so contention
/// means the guarantee above has already been broken and two exchanges are about to interleave
/// frames on a stream that cannot tell their replies apart. Returning null would hand that to the
/// bridge as an ordinary failed exchange — one more refusal an agent is invited to retry — and a
/// broken invariant must not be answerable. It is thrown so it is audited as a failure and read as
/// a bug.
/// </para>
/// </remarks>
public sealed class ApproverClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly MessageFramer _framer;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly TimeProvider _clock;
    private static readonly TimeSpan _cancellationSlice = TimeSpan.FromMilliseconds(50);

    /// <summary>How long a withdrawn request's reply is waited for.</summary>
    /// <remarks>The owner withdraws it at once and records it, waiting at most a second for its log's lock.</remarks>
    private static readonly TimeSpan _withdrawalWait = TimeSpan.FromSeconds(5);

    private bool _disposed;
    private bool _withdrawn;

    private ApproverClient(NamedPipeClientStream pipe, TimeProvider clock)
    {
        _pipe = pipe;
        _clock = clock;
        _framer = new MessageFramer(pipe, ownsStream: false);
    }

    /// <summary>Connects to an approver, or reports that there is not one.</summary>
    /// <param name="pipeName">From <see cref="ApproverEndpoint.Resolve"/>.</param>
    /// <param name="timeout">How long to wait for the approver to answer the door.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <param name="clock">The clock a withdrawn request's reply is waited for on; null for the system's. The connect itself is timed by the system.</param>
    /// <returns>A connected client, or null when nothing is listening.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pipeName"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// <b>The connect runs on a thread of its own, and must not be moved back onto the pool.</b> A null
    /// here becomes a refusal telling a person to open the keypaste app, so it may only mean that
    /// nothing answered. <c>NamedPipeClientStream.ConnectAsync</c> queues its whole connect loop as a pool
    /// work item and a <c>CancelAfter</c> budget is a pool timer; with no worker free, the expired timer
    /// is taken before the queued connect, which then never tries the pipe at all (runtime
    /// v10.0.10). That turned a running approver into a missing one, and a longer budget would not have
    /// helped, because nothing was measuring it. The synchronous <c>Connect</c> times itself and needs
    /// no worker, so <paramref name="timeout"/> is enforced where it is spent.
    /// </para>
    /// <para>
    /// The budget runs from this call, and at least one attempt is always made, so a connect thread that
    /// starts late still asks the pipe once before giving up. It waits in slices so a caller that gives
    /// up is heard within one of them.
    /// </para>
    /// </remarks>
    public static async ValueTask<ApproverClient?> TryConnectAsync(
        string pipeName,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        TimeProvider? clock = null)
    {
        var (client, _) = await ConnectAsync(pipeName, timeout, cancellationToken, clock).ConfigureAwait(false);
        return client;
    }

    /// <summary>Connects as <see cref="TryConnectAsync"/> does, and tells an approver this process could not reach from no approver at all.</summary>
    /// <param name="pipeName">From <see cref="ApproverEndpoint.Resolve"/>.</param>
    /// <param name="timeout">How long to wait for the approver to answer the door.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <param name="clock">As for <see cref="TryConnectAsync"/>.</param>
    /// <returns>A connected client; or null, with whether something is there that refused this process or did not take its connection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pipeName"/> is null.</exception>
    public static async ValueTask<(ApproverClient? Client, bool OutOfReach)> ConnectAsync(
        string pipeName,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(pipeName);

        var (pipe, outOfReach) = await ConnectPipeAsync(pipeName, timeout, cancellationToken).ConfigureAwait(false);
        return (pipe is null ? null : new ApproverClient(pipe, clock ?? TimeProvider.System), outOfReach);
    }

    /// <summary>Connects to an owner's pipe as <see cref="ConnectAsync"/> does.</summary>
    /// <param name="pipeName">The pipe.</param>
    /// <param name="timeout">How long to wait for it to answer the door.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <param name="orPersonsOwn">Whether, on Windows, a pipe refused as another's is taken when the person's own account owns it (<see cref="PersonsPipe"/>); only for a request to lock.</param>
    /// <returns>The connected pipe; or null, with whether something is there that this process could not reach.</returns>
    internal static async ValueTask<(NamedPipeClientStream? Pipe, bool OutOfReach)> ConnectPipeAsync(
        string pipeName,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        bool orPersonsOwn = false)
    {
        var reached = await OpenAsync(pipeName, PipeOptions.CurrentUserOnly, timeout, cancellationToken).ConfigureAwait(false);

        return orPersonsOwn && OperatingSystem.IsWindows() && reached is { Pipe: null, OutOfReach: true }
            ? await OpenAsync(pipeName, PipeOptions.None, timeout, cancellationToken).ConfigureAwait(false)
            : reached;
    }

    /// <summary>
    /// Asks the app to lock a vault over a pipe the person's own account owns, which every other request is refused: from an administrator
    /// terminal, the pipe of an app opened normally. It attaches, asks for the lock and hangs up, so nothing else can be asked over it.
    /// </summary>
    /// <param name="pipeName">From <see cref="ApproverEndpoint.Resolve"/>.</param>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="timeout">How long to wait for the app to answer the door.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>Whether the app was reached; then its answer to attaching and, when it attached, to the lock, each null when it gave none.</returns>
    public static async ValueTask<(bool Reached, AttachReply? Attached, LockReply? Reply)> LockOnPersonsPipeAsync(
        string pipeName,
        string vaultPath,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pipeName);

        var (pipe, _) = await ConnectPipeAsync(pipeName, timeout, cancellationToken, orPersonsOwn: true).ConfigureAwait(false);

        if (pipe is null)
        {
            return (false, null, null);
        }

        await using var client = new ApproverClient(pipe, TimeProvider.System);
        var attached = await client.AttachAsync(new AttachRequest(vaultPath), cancellationToken).ConfigureAwait(false);
        var reply = attached is { Attached: true, Session: { } session }
            ? await client.LockAsync(new LockRequest { Vault = vaultPath, Session = session }, cancellationToken).ConfigureAwait(false)
            : null;
        return (true, attached, reply);
    }

    private static async ValueTask<(NamedPipeClientStream? Pipe, bool OutOfReach)> OpenAsync(
        string pipeName,
        PipeOptions whose,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        // Identification only, so on Windows whoever made the pipe can tell who connected but cannot act as them.
        var pipe = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | whose,
            TokenImpersonationLevel.Identification);

        var asked = Stopwatch.GetTimestamp();

        try
        {
            await Task.Factory.StartNew(
                () =>
                {
                    ConnectWithin(pipe, asked, timeout, cancellationToken);

                    if (whose == PipeOptions.None && OperatingSystem.IsWindows())
                    {
                        PersonsPipe.Check(pipe);
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
                TaskScheduler.Default).ConfigureAwait(false);

            return (pipe, false);
        }
        // SocketException: a socket that refuses this process on macOS or Linux; none there, or one a crash left, runs out of time instead.
        // InvalidOperationException: an app that quit as its pipe's owner was read, by this check or CurrentUserOnly's; it was there, and what it holds is unknown.
        // ArgumentOutOfRangeException: a socket path too long for this system (ApproverEndpoint.SocketPathProblem), which nothing can listen on.
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException or SocketException or ArgumentOutOfRangeException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return (null, ex is UnauthorizedAccessException or InvalidOperationException or SocketException || (ex is TimeoutException && EveryInstanceIsTaken(pipeName)));
        }
    }

    /// <summary>Whether a connect that ran out of time found the pipe there with no connection free, which only Windows can tell from nothing there.</summary>
    private static bool EveryInstanceIsTaken(string pipeName) => OperatingSystem.IsWindows() && ApproverEndpoint.MayListen(pipeName);

    private static void ConnectWithin(
        NamedPipeClientStream pipe,
        long asked,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = args => ValueTask.FromResult(args.Outcome.Exception is TimeoutException && Stopwatch.GetElapsedTime(asked) < timeout),
                MaxRetryAttempts = int.MaxValue,
                Delay = TimeSpan.Zero,
            })
            .Build()
            .Execute(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                pipe.Connect((int)Math.Clamp((timeout - Stopwatch.GetElapsedTime(asked)).TotalMilliseconds, 0, _cancellationSlice.TotalMilliseconds));
            });

    /// <summary>Whether the pipe is still up and carries no withdrawn request. False does not mean the approver is gone for good.</summary>
    public bool IsConnected => !_disposed && !_withdrawn && _pipe.IsConnected;

    /// <summary>Attaches this connection to the session holding a vault.</summary>
    /// <param name="request">The vault to attach to.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<AttachReply?> AttachAsync(AttachRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<AttachReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks for the entry names an agent may be shown.</summary>
    /// <param name="request">The exposure to apply.</param>
    /// <param name="cancellationToken">Withdraws the request once it was sent; its reply is still returned.</param>
    /// <returns>The reply, or null when the approver could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<NamesReply?> ListAsync(NamesRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken, withdrawable: true).ConfigureAwait(false);

        return ApproverProtocol.Decoded<NamesReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Searches the items an agent may be shown.</summary>
    /// <param name="request">What to search for, and the exposure to apply.</param>
    /// <param name="cancellationToken">Withdraws the request once it was sent; its reply is still returned.</param>
    /// <returns>The reply, or null when the approver could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<FindReply?> FindAsync(FindRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken, withdrawable: true).ConfigureAwait(false);

        return ApproverProtocol.Decoded<FindReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Tells the owner which of the items a search sent are in the answer the agent gets, before it gets it.</summary>
    /// <param name="request">The search and the items' handles.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>Whether it was recorded, or null when the owner could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<ShownReply?> ShownAsync(ShownRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<ShownReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks for a linked set, released whole or not at all.</summary>
    /// <param name="request">What the agent asked for.</param>
    /// <param name="cancellationToken">Withdraws the request once it was sent; its reply is still returned.</param>
    /// <returns>The reply, or null when the approver could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<SetReply?> RequestSetAsync(SetRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken, withdrawable: true).ConfigureAwait(false);

        return ApproverProtocol.Decoded<SetReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks for one field of one entry.</summary>
    /// <param name="request">What the agent asked for.</param>
    /// <param name="cancellationToken">Withdraws the request once it was sent; its reply is still returned.</param>
    /// <returns>The reply, or null when the approver could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<CredentialReply?> RequestAsync(CredentialRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(
            ApproverProtocol.Encode(request),
            cancellationToken,
            withdrawable: true,
            replyFrameBytes: request.Attachment is null ? MessageFramer.MaximumFrameBytes : ApproverWire.MaximumAttachmentReplyFrameBytes).ConfigureAwait(false);

        return ApproverProtocol.Decoded<CredentialReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks for a project's env set.</summary>
    /// <param name="request">The project, command and directory.</param>
    /// <param name="cancellationToken">Cancels the exchange, which withdraws the question.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<EnvReply?> ReleaseEnvAsync(EnvRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(
            ApproverProtocol.Encode(request), cancellationToken, replyFrameBytes: ApproverWire.MaximumEnvReplyFrameBytes).ConfigureAwait(false);

        return ApproverProtocol.Decoded<EnvReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner to load a project's stage into the interactive shell that started this process, the person asked first unless that shell holds a grant.</summary>
    /// <param name="request">The stage, the shell and the attachment it is made under.</param>
    /// <param name="cancellationToken">Cancels the exchange, which withdraws the question.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<EnvReply?> LoadShellAsync(ShellLoadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(
            ApproverProtocol.Encode(request), cancellationToken, replyFrameBytes: ApproverWire.MaximumEnvReplyFrameBytes).ConfigureAwait(false);

        return ApproverProtocol.Decoded<EnvReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner whether the shell that started this process still holds its grant for a stage; it releases nothing and records nothing.</summary>
    /// <param name="request">The stage, the shell and the attachment it is made under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood, which a hook reads as no grant.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<ShellAliveReply?> IsShellGrantAliveAsync(ShellLoadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.EncodeAlive(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<ShellAliveReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner to lock now.</summary>
    /// <param name="request">The attachment it is made under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<LockReply?> LockAsync(LockRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<LockReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner to change one agent in this computer's rules, which it seals.</summary>
    /// <param name="request">The change, and the attachment it is made under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    public async ValueTask<RulesChangeReply?> ChangeRulesAsync(RulesChangeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<RulesChangeReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner to put an agent's request to save a value to the person.</summary>
    /// <param name="request">Where the value goes and why, and the attachment it is made under.</param>
    /// <param name="cancellationToken">Withdraws the request once it was sent, and the question with it; its reply is still returned.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    public async ValueTask<SaveReply?> SaveAsync(SaveRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken, withdrawable: true).ConfigureAwait(false);

        return ApproverProtocol.Decoded<SaveReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner for a value by what it is for, which the person may type when the vault holds none.</summary>
    /// <param name="request">What it asks for and why, and the attachment it is made under.</param>
    /// <param name="cancellationToken">Withdraws the request once it was sent, and the question with it; its reply is still returned.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    public async ValueTask<ValueReply?> RequestValueAsync(ValueRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken, withdrawable: true).ConfigureAwait(false);

        return ApproverProtocol.Decoded<ValueReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner to put an agent's request to change an item to the person.</summary>
    /// <param name="request">The item, the change and why, and the attachment it is made under.</param>
    /// <param name="cancellationToken">Withdraws the request once it was sent, and the question with it; its reply is still returned.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    public async ValueTask<ItemChangeReply?> ChangeItemAsync(ItemChangeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken, withdrawable: true).ConfigureAwait(false);

        return frame is not null && ApproverProtocol.TryDecode(frame, out ItemChangeReply? reply) ? reply : null;
    }

    /// <summary>Asks the owner to make a terminal's edit, which waits for the person to allow it.</summary>
    /// <param name="request">The edit, and the attachment it is made under.</param>
    /// <param name="cancellationToken">Withdraws the request once it was sent, and the question with it; its reply is still returned.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<EditReply?> EditAsync(EditRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken, withdrawable: true).ConfigureAwait(false);

        return ApproverProtocol.Decoded<EditReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Tells the owner this terminal received the share link a reply on this connection handed it.</summary>
    /// <param name="request">The receipt.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    public async ValueTask<ShareReceivedReply?> ShareReceivedAsync(ShareReceivedRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<ShareReceivedReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Sends the owner one part of the file a terminal's <c>set --attach</c> sends ahead of its edit on this connection.</summary>
    /// <param name="request">The part, and the attachment it is sent under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood, as one that predates parts closes it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<AttachmentPartReply?> AddAttachmentPartAsync(AttachmentPartRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<AttachmentPartReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner whether an item exists, which it answers without asking anybody.</summary>
    /// <param name="request">The item, and the attachment it is asked under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood, as one that predates the question closes it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<ItemExistsReply?> ItemExistsAsync(ItemExistsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<ItemExistsReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner for the names in the vault's projects, which it answers without asking anybody.</summary>
    /// <param name="request">What is asked, and the attachment it is asked under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood, as one that predates the question closes it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<ProjectNamesReply?> ReadProjectsAsync(ProjectNamesRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<ProjectNamesReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks the owner to link a folder to a project, which the person answers.</summary>
    /// <param name="request">The folder, its file and the project.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood, as one that predates the request closes it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<LinkFolderReply?> LinkFolderAsync(LinkFolderRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken).ConfigureAwait(false);

        return ApproverProtocol.Decoded<LinkFolderReply>(frame, ApproverProtocol.TryDecode);
    }

    /// <summary>Asks for the secrets an agent's run would inject.</summary>
    /// <param name="request">The program, command, directory, variables and reason.</param>
    /// <param name="cancellationToken">Withdraws the request once it was sent; its reply is still returned.</param>
    /// <returns>The reply, or null when the owner could not be reached or understood.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public async ValueTask<RunReply?> ReleaseRunAsync(RunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var frame = await ExchangeAsync(ApproverProtocol.Encode(request), cancellationToken, withdrawable: true).ConfigureAwait(false);

        return ApproverProtocol.Decoded<RunReply>(frame, ApproverProtocol.TryDecode);
    }

    private async ValueTask<byte[]?> ExchangeAsync(
        byte[] request,
        CancellationToken cancellationToken,
        bool withdrawable = false,
        int replyFrameBytes = MessageFramer.MaximumFrameBytes)
    {
        try
        {
            return await ExchangeOnceAsync(request, withdrawable, replyFrameBytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // A request may carry a value to save.
            CryptographicOperations.ZeroMemory(request);
        }
    }

    private async ValueTask<byte[]?> ExchangeOnceAsync(byte[] request, bool withdrawable, int replyFrameBytes, CancellationToken cancellationToken)
    {
        if (_disposed || _withdrawn)
        {
            return null;
        }

        bool taken;

        try
        {
            taken = _oneAtATime.Wait(0, CancellationToken.None);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }

        // Outside the try below on purpose, twice over. Its finally would release a slot this
        // never took, and its catch turns InvalidOperationException into a null answer - which is
        // exactly the laundering a broken invariant must not go through.
        if (!taken)
        {
            throw new InvalidOperationException(
                "two exchanges were started on one approver connection; the caller must serialise them");
        }

        try
        {
            // Here rather than left to the stream, so a request given up on before it is written is never sent.
            cancellationToken.ThrowIfCancellationRequested();
            await _framer.WriteAsync(request, cancellationToken).ConfigureAwait(false);

            var heard = LinePlaces.Heard;

            if (!withdrawable)
            {
                return await ReplyAsync(replyFrameBytes, heard, cancellationToken).ConfigureAwait(false);
            }

            // Not read under the caller's token: a withdrawn request's reply is still read, below.
            var reading = ReplyAsync(replyFrameBytes, heard, CancellationToken.None);

            try
            {
                return await reading.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return await WithdrawnAsync(reading).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            // Not the cancellation token's business: a released slot has to be released even when
            // the caller gave up, or one abandoned request wedges the connection permanently.
            _oneAtATime.Release();
        }
    }

    /// <summary>Reads the reply, telling <paramref name="heard"/> each place in the waiting line the owner reports before it.</summary>
    private async Task<byte[]?> ReplyAsync(int replyFrameBytes, Action<int>? heard, CancellationToken cancellationToken)
    {
        while (await _framer.ReadAsync(replyFrameBytes, cancellationToken).ConfigureAwait(false) is { } frame)
        {
            if (!ApproverProtocol.TryDecodeWaiting(frame, out var place))
            {
                return frame;
            }

            heard?.Invoke(place);
        }

        return null;
    }

    /// <summary>Withdraws the request the caller gave up on, and reads the owner's reply to it, or nothing once the wait is over.</summary>
    private async Task<byte[]?> WithdrawnAsync(Task<byte[]?> reading)
    {
        // A read may still be pending on the stream, so nothing else is exchanged on it.
        _withdrawn = true;
        _ = reading.ContinueWith(static read => read.Exception, TaskScheduler.Default);

        using var wait = new CancellationTokenSource(_withdrawalWait, _clock);
        await _framer.WriteAsync(ApproverProtocol.EncodeWithdrawal(), wait.Token).ConfigureAwait(false);

        return await reading.WaitAsync(wait.Token).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _framer.Dispose();
        _oneAtATime.Dispose();

        await _pipe.DisposeAsync().ConfigureAwait(false);
    }
}
