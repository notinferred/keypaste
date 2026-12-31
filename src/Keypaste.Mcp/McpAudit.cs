using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Local;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Polly;
using Polly.Retry;

namespace Keypaste.Mcp;

/// <summary>Who is calling, from the call itself or else from one read of the handshake.</summary>
/// <param name="Initialized">Whether the <c>initialize</c> handshake has completed; a call is never answered otherwise.</param>
/// <param name="Client">What can honestly be said about the caller, for the owner and the audit line.</param>
/// <param name="Declared">What the client called itself, as it said it, or null when it said nothing.</param>
internal readonly record struct Caller(bool Initialized, AuditClient Client, Implementation? Declared);

/// <summary>
/// Reads who is calling from the protocol, for the owner and the audit line.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the file an SDK major version changes.</b> Version 1 of the SDK carries the client's identity in
/// the <c>initialize</c> handshake, reachable as <see cref="McpServer.ClientInfo"/>. The specification of
/// 2026-07-28 removes that handshake and has each request name its client in <c>_meta</c>, where clients only
/// <em>should</em> send it, so a call's own name is read there and the handshake's stands in for one that gives none.
/// </para>
/// <para>
/// The log records when a client gives no identity (docs/security-model.md law 3).
/// A connecting client can't override the name the person supplies with <c>--client-label</c>.
/// </para>
/// </remarks>
internal static class McpAudit
{
    /// <summary>The key of a request's <c>_meta</c> that names the client sending it.</summary>
    internal const string ClientInfoKey = "io.modelcontextprotocol/clientInfo";

    private static readonly AsyncLocal<Implementation?> _calling = new();

    /// <summary>The client the call under way named, set where the call begins so every attachment made for it says that name; null outside a call.</summary>
    internal static Implementation? Calling
    {
        set => _calling.Value = value;
    }

    /// <summary>The reason this bridge records for a reply that says its owner did not record the request.</summary>
    internal const string Unrecorded = "the vault's owner did not record this request";

    /// <summary>The app's confirmation, whether it answered at unlock or later. Null means no confirmation reached the bridge.</summary>
    internal static bool? Confirmation(ApproverOutcome outcome, bool? recorded) => recorded ?? outcome switch
    {
        ApproverOutcome.StayedLocked => true,
        ApproverOutcome.Unrecorded => false,
        _ => null,
    };

    /// <summary>What this bridge tells the owner about its client when it attaches: display and counting only (THREATS.md T-3).</summary>
    /// <param name="declared">What the client said in its handshake, or null before it has; what the call under way said counts over it.</param>
    /// <param name="options">The server's configuration, for the raw label.</param>
    /// <returns>The identity, or null when there is nothing to say.</returns>
    internal static AttachClient? AttachIdentity(Implementation? declared, ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var said = AuditClient.Of(AuditActor.Agent, (_calling.Value ?? declared)?.Name, (_calling.Value ?? declared)?.Version, null);

        return said.Name is null && said.Version is null && options.ClientLabel is null
            ? null
            : new AttachClient(said.Name, said.Version, options.ClientLabel) { Folder = WorkingFolder() };
    }

    /// <summary>Writes a line no owner wrote, with this bridge as its caller and the AI tool that asks through it.</summary>
    /// <param name="audit">The log.</param>
    /// <param name="record">The line.</param>
    /// <returns>Whether it was written.</returns>
    internal static bool Append(AuditLog audit, AuditRecord record) =>
        audit.TryAppend(record with { Caller = AuditCaller.Of(Environment.ProcessId, Environment.ProcessPath, null, null) with { Asker = AuditCaller.AskerOf(InputPeer.OfThisProcess()) } }, out _);

    /// <summary>The name of the folder this bridge runs in, left out when it is too long to send whole or cannot be read.</summary>
    private static string? WorkingFolder()
    {
        try
        {
            var name = Path.GetFileName(Environment.CurrentDirectory.TrimEnd(Path.DirectorySeparatorChar));
            return name.Length is > 0 and <= AttachClient.MaximumLength ? name : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>How long a tool call waits for a handshake that is already in flight.</summary>
    /// <remarks>
    /// Enormous next to the gap it covers, which is thread scheduling, and small next to the three
    /// seconds <c>verify-mcp-stdio.sh</c> gives a client that never initializes at all. A client
    /// that sent nothing still waits this out and is still refused.
    /// </remarks>
    internal static readonly TimeSpan HandshakeGrace = TimeSpan.FromSeconds(1);

    /// <summary>How often the identity is re-read while waiting.</summary>
    internal static readonly TimeSpan HandshakePoll = TimeSpan.FromMilliseconds(10);

    /// <summary>Waits, bounded, for a condition that a message already in flight will satisfy.</summary>
    /// <param name="complete">The question, re-asked until it answers yes or the budget runs out.</param>
    /// <param name="grace">How long to wait.</param>
    /// <param name="clock">The clock to measure it on.</param>
    /// <param name="cancellationToken">The caller giving up.</param>
    /// <returns>The last answer, which is <c>false</c> if the budget ran out.</returns>
    /// <remarks>
    /// Split out from <see cref="CallerAsync"/> because the thing worth testing is the
    /// waiting, and the thing that cannot be tested in process is the SDK's dispatch order: a real
    /// <c>McpClient</c> performs the handshake and waits for its response, so no in-process test
    /// can produce the ordering this exists for. A predicate that flips can.
    /// </remarks>
    internal static async ValueTask<bool> AwaitCompletionAsync(
        Func<bool> complete,
        TimeSpan grace,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(complete);
        ArgumentNullException.ThrowIfNull(clock);

        var started = clock.GetTimestamp();

        try
        {
            // The first ask is at once, so the ordinary call pays nothing for this.
            return await new ResiliencePipelineBuilder { TimeProvider = clock }
                .AddRetry(new RetryStrategyOptions
                {
                    ShouldHandle = args => ValueTask.FromResult(
                        args.Outcome is { Exception: null, Result: false } && clock.GetElapsedTime(started) < grace),
                    MaxRetryAttempts = int.MaxValue,
                    Delay = HandshakePoll,
                })
                .Build()
                .ExecuteAsync(_ => ValueTask.FromResult(complete()), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The caller stopped waiting. Answer with what is known rather than throwing: the
            // call still needs a verdict, and an unanswered one is recorded as nothing at all.
            return complete();
        }
    }

    /// <summary>Works out who is calling, once the handshake that names them has completed or the wait for it has run out.</summary>
    /// <param name="request">The tool call in flight.</param>
    /// <param name="options">The server's configuration, for the operator-supplied label.</param>
    /// <param name="cancellationToken">The caller giving up.</param>
    /// <returns>Whether the handshake completed, and what can honestly be said about the caller.</returns>
    /// <remarks>
    /// <para>
    /// Both client-supplied strings are sanitized by <see cref="AuditClient.Of"/> before they are
    /// recorded. They are attacker-chosen text that the approval dialog and <c>keypaste log</c>'s
    /// table render — the two places an injection payload would most like to land.
    /// Absent values are recorded as absent rather than as the word "unknown": that a client said
    /// nothing is a different fact from a client calling itself nothing.
    /// </para>
    /// <para>
    /// <b>It waits, because a tool call can overtake the handshake.</b> A client that writes <c>initialize</c>,
    /// <c>notifications/initialized</c> and a tool call in one go — which is legal, and which
    /// <c>verify-log-chain.sh</c> does — was being refused as
    /// though it had never introduced itself, because nothing orders the tool call after the
    /// handler that publishes <c>ClientInfo</c>; this has been observed on macOS NativeAOT builds.
    /// </para>
    /// <para>
    /// <b>A name the call carries itself counts over the handshake's</b>, for that call alone. Either is the client's own
    /// word, so it is shown and logged and decides nothing: what an agent may do goes by the label its setup line gave the
    /// bridge, which no call can change, so another name brings no permission along and leaves none behind.
    /// </para>
    /// <para>
    /// <b>The handshake's identity is read once, after the wait, and both answers come from that read</b>: the
    /// question "do we know who this is" and the answer "here is who this is" must not be able to
    /// disagree. Read before the wait, a client that named itself while its call waited was put to
    /// the owner and logged as an unnamed client. The protocol makes <c>clientInfo</c>
    /// required in <c>initialize</c>, so a null here means either the handshake has not happened or
    /// the client broke the rule, and both are cases to refuse.
    /// </para>
    /// <para>
    /// The guarantee holds: a request is never answered for a client that cannot be named.
    /// Waiting only stops a client that <em>did</em> name itself from being told it did not. This
    /// is not authentication — a client can still call itself anything (THREATS.md T-3).
    /// </para>
    /// </remarks>
    internal static async ValueTask<Caller> CallerAsync(
        RequestContext<CallToolRequestParams> request,
        ServerOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);

        await AwaitCompletionAsync(
            () => request.Server?.ClientInfo is not null,
            HandshakeGrace,
            TimeProvider.System,
            cancellationToken).ConfigureAwait(false);

        var introduced = request.Server?.ClientInfo;
        var declared = introduced is null ? null : OwnName(request.Params?.Meta) ?? introduced;

        return new Caller(
            introduced is not null,
            AuditClient.Of(AuditActor.Agent, declared?.Name, declared?.Version, options.ClientLabel),
            declared);
    }

    /// <summary>The client a request names in its own metadata, or null when it names none, as with one that isn't the name and version the specification asks for, or whose name has nothing to show.</summary>
    private static Implementation? OwnName(JsonObject? meta) =>
        meta?[ClientInfoKey] is JsonObject client && TextOf(client["name"]) is { } name && EntryNameSanitizer.Sanitize(name, AuditClient.MaximumTextLength).Text != EntryNameSanitizer.Placeholder && TextOf(client["version"]) is { } version
            ? new Implementation { Name = name, Version = version }
            : null;

    private static string? TextOf(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
}
