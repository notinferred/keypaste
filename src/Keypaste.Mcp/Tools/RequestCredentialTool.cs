using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Requests;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// The tool an agent uses to ask for one field of one entry, or, as <c>request_attachment</c>, one of its attachments
/// by name. Its field's type and the person's rules decide, and a person when the rule is Ask.
/// </summary>
/// <remarks>
/// <para>
/// SECURITY.md law 2: an agent gets one credential, one scope, one TTL, after one explicit human
/// approval, and the default is deny. This file validates the request, checks it against what the
/// server was configured to expose, forwards it to whoever can ask a person, and answers the agent.
/// </para>
/// <para>
/// <b>There is no vault code path in this file, and no decision either.</b> Not "there is
/// one and it is guarded": there is none, and that is checkable by reading it (THREATS.md T-8). The
/// credential arrives over a pipe from a process that already asked a human, and leaves in the
/// result. Nothing here can release anything on its own.
/// </para>
/// <para>
/// <b>Log first, answer second, always, and once.</b> The process holding the vault records every
/// request it answers before replying, and says so in the reply. This file records the rest before
/// the result is returned: a call refused before it was understood, one nothing answered, one the
/// client abandoned before it was sent, and one whose reply says it was not recorded, which is
/// refused whatever it carried. An unlogged denial is still an access that happened without a record
/// (law 3, THREATS.md T-6). If the log refuses, so does the call.
/// </para>
/// </remarks>
/// <param name="options">What this bridge was started with.</param>
/// <param name="vaults">The vaults this bridge serves, each through its own owner.</param>
/// <param name="audit">The bridge's audit log.</param>
/// <param name="attachments">Whether this is <c>request_attachment</c>, which takes an attachment's <c>name</c> where the other takes a <c>field</c>.</param>
internal sealed class RequestCredentialTool(
    ServerOptions options,
    BridgeVaults vaults,
    AuditLog audit,
    bool attachments = false) : McpServerTool
{
    /// <inheritdoc/>
    public override IReadOnlyList<object> Metadata => [];

    /// <inheritdoc/>
    public override Tool ProtocolTool { get; } = new()
    {
        Name = attachments ? ToolText.AttachmentToolName : ToolText.CredentialToolName,
        Title = attachments ? "Request one attachment" : "Request one credential",
        Description = attachments ? ToolText.AttachmentDescription : ToolText.CredentialDescription,
        InputSchema = attachments ? ToolSchemas.AttachmentInput : ToolSchemas.CredentialInput,
        Annotations = new ToolAnnotations
        {
            // ReadOnlyHint is false although the tool only reads: clients treat it as "safe to run
            // without asking the user", which is the auto-approval law 2 exists to prevent. Idempotent
            // is false for the same reason — each call is a separate approval event.
            ReadOnlyHint = false,
            DestructiveHint = false,
            IdempotentHint = false,
            OpenWorldHint = false,
        },
    };

    /// <inheritdoc/>
    public override async ValueTask<CallToolResult> InvokeAsync(
        RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var arguments = request.Params?.Arguments;

        var entry = ReadString(arguments, "entry");
        var field = attachments ? CredentialFields.Attachment : ReadString(arguments, "field");
        var attachment = attachments ? ReadString(arguments, "name") : null;
        var reason = ReadString(arguments, "reason");
        var vault = ReadString(arguments, "vault");

        // Checked before anything is decided, but after the arguments have been read, so the line
        // still records what was asked for. A refusal that does not say what was wanted is a worse
        // audit record than the request deserves (law 3).
        var (initialized, client) = await McpAudit.CallerAsync(request, options, cancellationToken).ConfigureAwait(false);

        Verdict verdict;

        if (!initialized)
        {
            verdict = new Verdict(
                AuditDecision.Denied,
                AuditMethod.NotInitialized,
                "the agent called a tool before the initialize handshake completed",
                Refusal: ToolText.NotInitialized);
        }
        else
        {
            try
            {
                verdict = await DecideAsync(client, entry, field, attachment, reason, vault, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The client stopped waiting. It will never read this result, and that is exactly why
                // the line below still gets written: a request that reached a person, or nearly did,
                // is an access whether or not anybody collected the answer.
                verdict = new Verdict(AuditDecision.Denied, AuditMethod.Cancelled, "the agent withdrew the request");
            }
            catch (Exception)
            {
                // Everything else, for the same reason and one stronger. An exception is the shape
                // most likely to skip the append below, and skipping it is how an access happens
                // with no record of it (law 3). Denying is already the answer; being seen to deny
                // is the part that has to survive a failure nobody predicted (law 7).
                verdict = new Verdict(AuditDecision.Denied, AuditMethod.Failed, "the request could not be completed");
            }
        }

        // This line is written only when no owner recorded the call: a refusal before the vault was reached, so no field's type was read.
        // An owner's own line names the type and what it gives.
        var record = RequestRecords.Credential(
            client,
            entry,
            field,
            reason,
            verdict.Decision,
            verdict.Method,
            RequestRecords.Naming(attachment, verdict.Reason),
            verdict.ResolvedEntry,
            options.Exposure.Globs,
            verdict.Session,
            verdict.Route is { } route ? route.Key : vaults.SoleKey);

        // No cancellation token reaches this, and there is none to forward: appending is synchronous
        // and takes none. That is what makes "every call is logged" true even for the calls nobody
        // is waiting for any more.
        if (!verdict.Recorded && !audit.TryAppend(record, out _))
        {
            return ToolResults.Refuse(ToolText.AuditUnavailable);
        }

        return verdict.Released is not { } released
            ? ToolResults.Refuse(InVault(verdict.Route, verdict.Refusal ?? ToolText.Refusal(verdict.Method)))
            : attachment is not null
                ? ToolResults.ReleaseAttachment(attachment, released.Value, verdict.Method)
                : ToolResults.Release(released.Field, released.Value, released.CodeSeconds, verdict.Method);
    }

    /// <summary>
    /// Works out the answer. Validation first, then scope, then a person.
    /// </summary>
    /// <remarks>
    /// The order matters twice over: a malformed request never reaches the approver, and an entry
    /// this server was not configured to expose never reaches a human at all — putting an arbitrary
    /// entry name in front of somebody is most of what an attempt to mislead them would need.
    /// </remarks>
    private async ValueTask<Verdict> DecideAsync(
        AuditClient client,
        string entry,
        string field,
        string? attachment,
        string reason,
        string vault,
        CancellationToken cancellationToken)
    {
        if (CredentialRequestRules.Check(entry, field, attachment, reason) is { } problem)
        {
            return Invalid(problem.Argument, problem.Rule);
        }

        // A path can be checked here without opening anything. A handle or a tag cannot — reading
        // either needs the vault — so it is checked again by the approver after it resolves, which
        // is the only place that check can happen and the reason a handle is not a way around the exposure.
        if (EntryHandle.Classify(entry) == EntryAddressKind.Path && !InScope(entry, field))
        {
            return new Verdict(
                AuditDecision.Denied,
                AuditMethod.OutOfScope,
                "the item is outside what this agent can see through this bridge");
        }

        var routing = await vaults.RouteAsync(vault, [entry], [], cancellationToken).ConfigureAwait(false);

        if (routing.Route is not { } route)
        {
            return new Verdict(AuditDecision.Denied, routing.Method, routing.Reason, Refusal: routing.Refusal);
        }

        var approver = route.Connection;
        var (reply, outcome, refusal) = await approver.RequestAsync(
            new CredentialRequest
            {
                Entry = entry,
                Field = field,
                Attachment = attachment,
                Reason = reason,
                Exposure = options.Exposure.Globs,
                ClientName = client.Name,
                ClientVersion = client.Version,

                // options.ClientLabel, not client.Label: the audit line's copy has been through the
                // sanitizer, and the agent's settings are kept under what the operator actually
                // wrote in the client's configuration. Two labels collapsing to one display string
                // would be a widening.
                ClientLabel = options.ClientLabel,
            },
            cancellationToken).ConfigureAwait(false);

        // A reply its owner did not record is refused whatever it carried: a value keypaste cannot
        // record is one it does not hand over (T-6).
        if (reply is { Recorded: false })
        {
            return new Verdict(
                AuditDecision.Denied,
                AuditMethod.Failed,
                McpAudit.Unrecorded,
                Refusal: ToolText.AuditUnavailable,
                ResolvedEntry: reply.Entry,
                Session: reply.Session)
            {
                Route = route,
            };
        }

        // Checked after the exchange as well as before, and this is the important one: a person can
        // say yes between the client giving up, or closing the bridge's input, and the reply arriving,
        // and without this the bridge returns a credential for a request nobody was waiting for. A reply
        // here is one the owner recorded, the withdrawn request's included; with none, the bridge
        // records the call.
        if (cancellationToken.IsCancellationRequested || approver.HasInputEnded)
        {
            return new Verdict(AuditDecision.Denied, AuditMethod.Cancelled, "the agent withdrew the request")
            {
                Recorded = reply is not null,
                Route = route,
            };
        }

        // Returned from here rather than short-circuited out of InvokeAsync, so it goes through the
        // one audit append every other answer does. The refusal an agent reads for this says the
        // call was recorded; that sentence is only true while this verdict travels the normal path.
        if (outcome == ApproverOutcome.Busy)
        {
            return new Verdict(
                AuditDecision.Denied,
                AuditMethod.Busy,
                "another exchange was already in flight on this connection")
            {
                Route = route,
            };
        }

        if (reply is null)
        {
            return (outcome switch
            {
                ApproverOutcome.Refused when refusal?.Refusal is { } method =>
                    new Verdict(AuditDecision.Denied, method, refusal.Reason),
                ApproverOutcome.NoVault =>
                    new Verdict(
                        AuditDecision.Denied,
                        AuditMethod.NoSession,
                        "this server was started without a vault to ask about",
                        Refusal: ToolText.NoVault),
                ApproverOutcome.Failed =>
                    new Verdict(AuditDecision.Denied, AuditMethod.Failed, "the approver could not be asked"),

                // The app's line for the wait is this call's one record (law 3).
                ApproverOutcome.StayedLocked =>
                    new Verdict(AuditDecision.Denied, AuditMethod.TimedOut, ToolText.WaitedReason, Refusal: ToolText.AppLocked) { Recorded = true },
                _ => new Verdict(
                    AuditDecision.Denied,
                    AuditMethod.NoApprover,
                    "the keypaste app does not have the vault unlocked",
                    Refusal: ToolText.Unanswered(outcome)),
            }) with
            {
                Route = route,
            };
        }

        if (reply.Decision != AuditDecision.Granted || reply.Value is not { Length: > 0 })
        {
            return new Verdict(AuditDecision.Denied, reply.Method, reply.Reason, ResolvedEntry: reply.Entry, Session: reply.Session)
            {
                Recorded = true,
                Route = route,
            };
        }

        return new Verdict(
            AuditDecision.Granted,
            reply.Method,
            reply.Reason,
            new Released(field, reply.Value, reply.CodeSeconds),
            ResolvedEntry: reply.Entry,
            Session: reply.Session)
        {
            Recorded = true,
            Route = route,
        };
    }

    /// <summary>A refusal from one of several vaults, named with its vault; the one vault's, as it is.</summary>
    private string InVault(VaultRoute? route, string refusal) =>
        vaults.Several && route?.Vault is { } named ? ToolText.InVault(named.Name, refusal) : refusal;

    /// <summary>Whether a path-shaped argument names something this server may ask about; the owner decides by the entry's tags.</summary>
    private bool InScope(string entry, string field) =>
        options.Exposure.MayPermit(EntryName.Parse(entry), field);

    private static Verdict Invalid(string field, string rule) =>
        new(
            AuditDecision.Denied,
            AuditMethod.InvalidRequest,
            "the request did not satisfy the tool's schema",
            Refusal: ToolText.Invalid(field, rule));

    private static string ReadString(IDictionary<string, JsonElement>? arguments, string name) =>
        arguments is not null
        && arguments.TryGetValue(name, out var element)
        && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>One field, released. The only shape in this file that can hold a credential.</summary>
    private readonly record struct Released(string Field, string Value, int CodeSeconds);

    /// <summary>
    /// What was decided, in the two forms it is needed: the words for the log and the answer for
    /// the agent.
    /// </summary>
    /// <param name="Decision">Whether anything was released.</param>
    /// <param name="Method">How it was decided. Also selects the refusal an agent reads.</param>
    /// <param name="Reason">keypaste's own sentence for the log. Never shown to the agent.</param>
    /// <param name="Released">The field, on the one path that has one.</param>
    /// <param name="Refusal">
    /// An override for the agent-facing text, used only where the method alone is not specific
    /// enough — a malformed argument has to name which argument.
    /// </param>
    /// <param name="ResolvedEntry">
    /// What the approver resolved the request to, when it got far enough to resolve anything. The
    /// audit line prefers this over the argument the agent sent, because that argument is usually
    /// an opaque handle and a log that repeats it answers nothing.
    /// </param>
    /// <param name="Session">The unlocked session that answered, for the audit line.</param>
    private readonly record struct Verdict(
        AuditDecision Decision,
        AuditMethod Method,
        string Reason,
        Released? Released = null,
        string? Refusal = null,
        string? ResolvedEntry = null,
        string? Session = null)
    {
        /// <summary>Whether the owner recorded this call, so the bridge writes no line of its own.</summary>
        public bool Recorded { get; init; }

        /// <summary>The vault the request went to, or null when it went to none.</summary>
        public VaultRoute? Route { get; init; }
    }
}
