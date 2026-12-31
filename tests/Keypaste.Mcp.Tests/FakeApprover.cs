using System.Collections.Concurrent;
using System.Security.Cryptography;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// A stand-in for the app's owner that answers however a test tells it to, over a real named pipe.
/// </summary>
/// <remarks>
/// <para>
/// A fake <em>handler</em> behind a real listener, rather than a fake connection. That keeps the
/// wire in the picture: the bridge under test encodes a real request, sends it down a real pipe,
/// and decodes a real reply. Stubbing the connection instead would have skipped the one place in
/// keypaste where a credential crosses a process boundary — which is exactly the place worth not
/// skipping.
/// </para>
/// <para>
/// <see cref="Running"/> defaults to false, so a test that says nothing about the approver is
/// testing the case where nobody has started one. That is the ordinary state of a freshly spawned
/// bridge, and it should be the default a test falls into rather than one it has to remember.
/// </para>
/// </remarks>
internal sealed class FakeApprover : IAsyncDisposable
{
    /// <summary>What this approver releases when it is told to say yes.</summary>
    internal const string Sentinel = "sk_live_APPROVED_SENTINEL_1f4c";

    private readonly CancellationTokenSource _stop = new();
    private readonly Handler _handler;
    private ApproverListener? _listener;
    private Task? _running;
    private int _attaches;
    private int _runs;
    private bool _disposed;

    internal FakeApprover()
    {
        _handler = new Handler(this);
        PipeName = "keypaste-bridge-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
    }

    /// <summary>The pipe the bridge will look for this on.</summary>
    internal string PipeName { get; }

    /// <summary>Whether an approver is listening at all. False by default.</summary>
    internal bool Running => _listener is not null;

    /// <summary>What the approver decides. Denies unless a test says otherwise.</summary>
    internal CredentialReply Answer { get; set; } = Denial(AuditMethod.Prompt, "a person refused this request");

    /// <summary>The session every attachment is given.</summary>
    internal string Session { get; set; } = "fake-session";

    /// <summary>What a save request is answered with.</summary>
    internal SaveReply SaveAnswer { get; set; } = new(AuditDecision.Denied, AuditMethod.Prompt, "a person did not save a value there");

    /// <summary>Every save request that arrived.</summary>
    internal ConcurrentQueue<SaveRequest> SavesReceived { get; } = [];

    /// <summary>What a request for a value is answered with.</summary>
    internal ValueReply ValueAnswer { get; set; } = new(AuditDecision.Denied, AuditMethod.Prompt, "a person did not give a value");

    /// <summary>Every request for a value that arrived.</summary>
    internal ConcurrentQueue<ValueRequest> ValuesReceived { get; } = [];

    /// <summary>What an item change is answered with.</summary>
    internal ItemChangeReply ChangeAnswer { get; set; } = new(AuditDecision.Denied, AuditMethod.Prompt, "a person did not allow the change");

    /// <summary>Every item change request that arrived.</summary>
    internal ConcurrentQueue<ItemChangeRequest> ChangesReceived { get; } = [];

    /// <summary>Set to refuse every attachment with this reply instead.</summary>
    internal AttachReply? AttachRefusal { get; set; }

    /// <summary>
    /// Set to end the connection without answering the next credential request, after running this
    /// action, as a reply lost after the owner answered would leave it.
    /// </summary>
    internal Action? DropOnce { get; set; }

    /// <summary>
    /// Set to end the connection without answering the next listing, after running this action. The
    /// bridge then reconnects and retries, which is what a test of that retry needs.
    /// </summary>
    internal Action? DropListingOnce { get; set; }

    /// <summary>Set to end the connection without answering every listing, as an owner listening whose exchanges fail would.</summary>
    internal bool DropsListings { get; set; }

    /// <summary>Every listing that reached the approver, in the order it arrived.</summary>
    internal ConcurrentQueue<NamesRequest> ListingsReceived { get; } = [];

    /// <summary>How many attachments reached the approver.</summary>
    internal int Attaches => Volatile.Read(ref _attaches);

    /// <summary>What the approver says the vault contains.</summary>
    internal NamesReply Names { get; set; } = new(false, [], "no vault is unlocked", true);

    /// <summary>What the approver says a search found.</summary>
    internal FindReply Found { get; set; } = new(false, [], "no vault is unlocked", true);

    /// <summary>When set, what a search is answered with instead of <see cref="Found"/>, by what it asked for.</summary>
    internal Func<FindRequest, FindReply>? FindAnswer { get; set; }

    /// <summary>Every search that reached the approver, in the order it arrived.</summary>
    internal ConcurrentQueue<FindRequest> SearchesReceived { get; } = [];

    /// <summary>What each search's answer to the agent named, as the bridge told the approver.</summary>
    internal ConcurrentQueue<ShownRequest> ShownReceived { get; } = [];

    /// <summary>Whether a search's reply names its request when asked to, as an owner's does. True by default.</summary>
    internal bool NamesRequests { get; set; } = true;

    /// <summary>Every request that reached the approver, in the order it arrived.</summary>
    internal ConcurrentBag<CredentialRequest> Received { get; } = [];

    /// <summary>What a linked set is answered with; a person's refusal unless a test says otherwise.</summary>
    internal SetReply SetAnswer { get; set; } = new() { Decision = AuditDecision.Denied, Method = AuditMethod.Prompt, Reason = "a person refused this request" };

    /// <summary>The most values one request may name before the approver drops it unanswered, as an app does with a frame it can't read; null reads them all.</summary>
    internal int? DropsSetsOver { get; set; }

    /// <summary>Every linked set that reached the approver, in the order it arrived.</summary>
    internal ConcurrentQueue<SetRequest> SetsReceived { get; } = [];

    /// <summary>Every attach that reached the approver, with the identity its bridge sent.</summary>
    internal ConcurrentQueue<AttachRequest> Attached { get; } = [];

    /// <summary>How the approver answers a run; null answers as an owner from before runs existed.</summary>
    internal Func<RunRequest, RunReply>? RunAnswer { get; set; }

    /// <summary>Set to end the connection without answering the next run, after running this action.</summary>
    internal Action? DropRunOnce { get; set; }

    /// <summary>How many runs reached the approver.</summary>
    internal int Runs => Volatile.Read(ref _runs);

    /// <summary>Whether each reply says this approver recorded the request, as an owner's does. True by default.</summary>
    internal bool Records { get; set; } = true;

    /// <summary>Set to make the approver park on a request, so a timeout or a race is reachable.</summary>
    internal TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The place in the waiting line a credential request is told before it parks, as the owner's line tells it, or null for none.</summary>
    internal int? Place { get; set; }

    /// <summary>Whether requests should park on <see cref="Held"/> before being answered; one withdrawn meanwhile is answered as cancelled, as an owner answers it.</summary>
    internal bool Hold { get; set; }


    /// <summary>Completes once a request has genuinely reached the approver.</summary>
    internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Starts listening. Until this is called, the bridge finds nobody home.</summary>
    internal FakeApprover Start()
    {
        _listener = new ApproverListener(PipeName, _handler, PipeCaller.Identify);
        _running = _listener.RunAsync(_stop.Token);
        return this;
    }

    /// <summary>Starts listening and says yes to everything, releasing <see cref="Sentinel"/>.</summary>
    internal FakeApprover StartApproving(int codeSeconds = 0)
    {
        Answer = new CredentialReply
        {
            Decision = AuditDecision.Granted,
            Method = AuditMethod.Prompt,
            Reason = "a person approved this one request",
            Entry = "env/dev/STRIPE_KEY",
            CodeSeconds = codeSeconds,
            Value = Sentinel,
        };

        return Start();
    }

    /// <summary>Starts listening and releases everything under the agent's Automatic mode, asking nobody.</summary>
    internal FakeApprover StartAutomatic()
    {
        Answer = new CredentialReply
        {
            Decision = AuditDecision.Granted,
            Method = AuditMethod.Allowed,
            Reason = "released without asking: the person allows passwords for every agent",
            Entry = "env/dev/STRIPE_KEY",
            Value = Sentinel,
        };

        return Start();
    }

    /// <summary>Starts listening and refuses everything, for the stated reason.</summary>
    internal FakeApprover StartRefusing(AuditMethod method, string reason = "a person refused this request")
    {
        Answer = Denial(method, reason);
        return Start();
    }

    /// <summary>A run reply as an owner would send it, built through the wire so no internal constructor is needed.</summary>
    internal static RunReply RunReplyOf(EnvOutcome outcome, AuditMethod method, IReadOnlyList<(string Key, string Value)> variables)
    {
        using var buffer = new MemoryStream();

        using (var writer = new System.Text.Json.Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", ApproverWire.Version);
            writer.WriteString("kind", "run");
            writer.WriteString("project", "acme-api");
            writer.WriteString("profile", "dev");
            writer.WriteNumber("outcome", (int)outcome);
            writer.WriteString("reason", "the fake approver answered");
            writer.WriteNumber("method", (int)method);
            writer.WriteStartArray("entries");
            writer.WriteEndArray();
            writer.WriteString("session", "fake-session");
            writer.WriteStartArray("problems");
            writer.WriteEndArray();

            if (outcome == EnvOutcome.Resolved)
            {
                writer.WriteStartArray("variables");
                foreach (var (key, value) in variables)
                {
                    writer.WriteStartObject();
                    writer.WriteString("key", key);
                    writer.WriteString("value", value);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return ApproverProtocol.TryDecode(buffer.ToArray(), out RunReply? reply)
            ? reply
            : throw new InvalidOperationException("the fake run reply did not decode");
    }

    internal static CredentialReply Denial(AuditMethod method, string reason) => new()
    {
        Decision = AuditDecision.Denied,
        Method = method,
        Reason = reason,
    };

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Held.TrySetResult();

        await _stop.CancelAsync();

        if (_running is not null)
        {
            try
            {
                await _running;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // Tearing the listener down is how it stops.
            }
        }

        _listener?.Dispose();
        _stop.Dispose();
    }

    /// <summary>The ID every value this app gives is asked about by.</summary>
    internal const string ReleaseId = "fedcba9876543210";

    /// <summary>Whether this app answers a bridge that asks again before its agent gets a value, as every one since that check does.</summary>
    internal bool HandsOver { get; set; } = true;

    /// <summary>Whether it answers that about a set and a run too, which 1.1.1 doesn't.</summary>
    internal bool HandsOverAll { get; set; } = true;

    /// <summary>What this app says when asked again; it throws to give no answer at all.</summary>
    internal Func<CancellationToken, ValueTask<HandOverReply>> HandingOver { get; set; } = static _ => ValueTask.FromResult(new HandOverReply(true, AuditMethod.Answered, string.Empty, true));

    /// <summary>Each time it was asked again.</summary>
    internal ConcurrentQueue<HandOverRequest> HandedOver { get; } = new();

    private sealed class Handler(FakeApprover approver) : IApproverHandler
    {
        public ValueTask<HandOverReply> HandOverAsync(HandOverRequest request, string connectionId, CancellationToken cancellationToken)
        {
            approver.HandedOver.Enqueue(request);
            return approver.HandingOver(cancellationToken);
        }

        public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref approver._attaches);
            approver.Attached.Enqueue(request);
            return ValueTask.FromResult(approver.AttachRefusal ?? AttachReply.To(approver.Session) with { HandsOver = approver.HandsOver, HandsOverAll = approver.HandsOverAll });
        }

        public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken)
        {
            approver.ListingsReceived.Enqueue(request);

            if (approver.DropListingOnce is { } drop)
            {
                approver.DropListingOnce = null;
                drop();
                throw new IOException("the fake approver dropped this listing unanswered");
            }

            if (approver.DropsListings)
            {
                throw new IOException("the fake approver drops every listing unanswered");
            }

            return ValueTask.FromResult(approver.Names with { Names = [.. approver.Names.Names.Select(Identified)], Session = approver.Session, Recorded = approver.Records });
        }

        public ValueTask<SetReply> RequestSetAsync(SetRequest request, string connectionId, CancellationToken cancellationToken)
        {
            if (request.Items.Count > approver.DropsSetsOver)
            {
                throw new InvalidOperationException("the frame is more than this app reads");
            }

            approver.SetsReceived.Enqueue(request);
            return ValueTask.FromResult(approver.SetAnswer with { Session = approver.Session, Recorded = approver.Records, Release = new OpenRelease(), HandOver = approver.SetAnswer.Decision == AuditDecision.Granted ? ReleaseId : null });
        }

        public ValueTask<FindReply> FindAsync(FindRequest request, string connectionId, CancellationToken cancellationToken)
        {
            approver.SearchesReceived.Enqueue(request);
            var reply = approver.FindAnswer?.Invoke(request) ?? approver.Found;
            return ValueTask.FromResult(reply with
            {
                Found = [.. reply.Found.Select(Identified)],
                Matched = Math.Max(reply.Matched, reply.Passed + reply.Found.Count),
                Session = approver.Session,
                Request = request.Confirms && approver.NamesRequests ? "0123456789abcdef" : null,
                Recorded = approver.Records,
            });
        }

        public ValueTask<ShownReply> ShownAsync(ShownRequest request, string connectionId, CancellationToken cancellationToken)
        {
            approver.ShownReceived.Enqueue(request);
            return ValueTask.FromResult(new ShownReply(true, string.Empty));
        }

        // An owner always sends each item's handle, so an item a test gives no identity gets one.
        private static ListedEntry Identified(ListedEntry entry) => entry with { Name = entry.Name.WithId() };

        private static FoundAccess Identified(FoundAccess found) => found with
        {
            Entry = found.Entry with { Listing = Identified(found.Entry.Listing) },
            Links = [.. found.Links.Select(link => link with { Name = link.Name.WithId() })],
        };

        public async ValueTask<CredentialReply> RequestAsync(
            CredentialRequest request,
            string connectionId,
            CancellationToken cancellationToken)
        {
            approver.Received.Add(request);

            if (approver.Place is { } place && LinePlaces.Told is { } placed)
            {
                placed(place);

                // Time for the word to cross the pipe before the test moves the clock past the bound it replaces.
                await Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None).ConfigureAwait(false);
            }

            approver.Entered.TrySetResult();

            if (approver.DropOnce is { } drop)
            {
                approver.DropOnce = null;
                drop();
                throw new IOException("the fake approver dropped this connection unanswered");
            }

            if (approver.Hold)
            {
                try
                {
                    await approver.Held.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return Denial(AuditMethod.Cancelled, "the request was withdrawn before it was answered") with
                    {
                        Session = approver.Session,
                        Recorded = approver.Records,
                    };
                }
            }

            return approver.Answer with { Session = approver.Session, Recorded = approver.Records, Release = new OpenRelease(), HandOver = approver.Answer.Decision == AuditDecision.Granted ? ReleaseId : null };
        }

        public ValueTask<SaveReply> SaveAsync(SaveRequest request, string connectionId, CancellationToken cancellationToken)
        {
            approver.SavesReceived.Enqueue(request);
            return ValueTask.FromResult(approver.SaveAnswer with { Recorded = approver.Records, Session = approver.Session });
        }

        public ValueTask<ValueReply> RequestValueAsync(ValueRequest request, string connectionId, CancellationToken cancellationToken)
        {
            approver.ValuesReceived.Enqueue(request);
            return ValueTask.FromResult(approver.ValueAnswer with { Recorded = approver.Records, Session = approver.Session, Release = new OpenRelease(), HandOver = approver.ValueAnswer.Outcome == ValueOutcome.Released ? ReleaseId : null });
        }

        public ValueTask<ItemChangeReply> ChangeItemAsync(ItemChangeRequest request, string connectionId, CancellationToken cancellationToken)
        {
            approver.ChangesReceived.Enqueue(request);
            return ValueTask.FromResult(approver.ChangeAnswer with { Recorded = approver.Records, Session = approver.Session });
        }

        public ValueTask<RunReply> ReleaseRunAsync(RunRequest request, string connectionId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref approver._runs);

            if (approver.DropRunOnce is { } drop)
            {
                approver.DropRunOnce = null;
                drop();
                throw new IOException("the fake approver dropped this run unanswered");
            }

            var reply = approver.RunAnswer?.Invoke(request) ?? RunReplyOf(EnvOutcome.NoSession, AuditMethod.NoSession, []);
            return ValueTask.FromResult(reply with { Recorded = approver.Records, Release = new OpenRelease(), HandOver = reply.Set.Outcome == EnvOutcome.Resolved ? ReleaseId : null });
        }

        public void Disconnected(string connectionId)
        {
        }
    }
}
