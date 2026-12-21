using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Requests;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// The tool an agent uses to ask for a value by what it is for: a project's variable in one stage, or an item's field. A value the
/// vault holds is asked for as <c>request_credential</c> asks; one it does not hold is typed by the person in keypaste's prompt.
/// </summary>
/// <remarks>
/// A value the person types never crosses this file: the owner's reply carries a value only for a stored one released as a field's
/// request is, and otherwise says what became of it, saved, linked, held for one run or denied, with a reference when saved
/// (SECURITY.md law 2). Every call is recorded, by the owner when it answered and here otherwise (T-6).
/// </remarks>
/// <param name="options">What this bridge was started with.</param>
/// <param name="vaults">The vaults this bridge serves, each through its own owner.</param>
/// <param name="audit">The bridge's audit log.</param>
internal sealed class RequestValueTool(ServerOptions options, BridgeVaults vaults, AuditLog audit) : McpServerTool
{
    /// <inheritdoc/>
    public override IReadOnlyList<object> Metadata => [];

    /// <inheritdoc/>
    public override Tool ProtocolTool { get; } = new()
    {
        Name = ToolText.ValueToolName,
        Title = "Ask for a value by what it is for",
        Description = ToolText.ValueDescription,
        InputSchema = ToolSchemas.ValueInput,
        Annotations = new ToolAnnotations
        {
            // A save or a link writes the vault, at the person's word.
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
        var vault = ReadString(arguments, "vault");
        var (initialized, client) = await McpAudit.CallerAsync(request, options, cancellationToken).ConfigureAwait(false);
        var asked = new ValueRequest
        {
            Project = ReadString(arguments, "project"),
            Stage = ReadString(arguments, "stage"),
            Variable = ReadString(arguments, "variable"),
            VariableId = ReadString(arguments, "id"),
            Item = ReadString(arguments, "item"),
            Field = ReadString(arguments, "field"),
            Reason = ReadString(arguments, "reason"),
            Exposure = options.Exposure.Globs,
            ClientName = client.Name,
            ClientVersion = client.Version,
            ClientLabel = options.ClientLabel,
            AllowRun = options.AllowRun,
        };

        Verdict verdict;

        if (!initialized)
        {
            verdict = new Verdict(AuditDecision.Denied, AuditMethod.NotInitialized, "the agent called a tool before the initialize handshake completed", ToolText.NotInitialized);
        }
        else
        {
            using var heartbeat = Heartbeat.Start(request, cancellationToken);

            try
            {
                verdict = await DecideAsync(asked, vault, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                verdict = new Verdict(AuditDecision.Denied, AuditMethod.Cancelled, "the agent withdrew the request");
            }
            catch (Exception)
            {
                verdict = new Verdict(AuditDecision.Denied, AuditMethod.Failed, "the request could not be completed");
            }
        }

        var record = RequestRecords.Value(client, asked.Where, asked.Named, asked.Reason, verdict.Decision, verdict.Method, verdict.Reason, null, null, ValueRequester.Agent, asked.Exposure, verdict.Session, verdict.Route is { } route ? route.Key : vaults.SoleKey);

        if (!verdict.AppOwnsLine && !audit.TryAppend(record, out _))
        {
            return ToolResults.Refuse(ToolText.AuditUnavailable);
        }

        if (verdict.Reply is not { Decision: AuditDecision.Granted } reply)
        {
            var refusal = verdict.Refusal ?? verdict.Method switch
            {
                AuditMethod.Prompt => ToolText.NoValue,
                AuditMethod.NameDenied => ToolText.DeniedEarlier(verdict.Reason),
                _ => ToolText.Refusal(verdict.Method),
            };

            return ToolResults.Refuse(InVault(verdict.Route, refusal));
        }

        return reply.Outcome switch
        {
            ValueOutcome.Released when reply.Value is { } value => ToolResults.Release(asked.Named, value, 0, reply.Method),
            ValueOutcome.UseOnce => ToolResults.ValueAnswered(ToolText.UsedOnce(asked.Named, asked.Project, asked.Stage), "use_once", null),
            ValueOutcome.Saved or ValueOutcome.Linked or ValueOutcome.Reused =>
                ToolResults.ValueAnswered(ToolText.ValueKept(reply.Outcome, asked.Named, reply.Reference), Wire(reply.Outcome), reply.Reference),
            _ => ToolResults.Refuse(ToolText.Refusal(AuditMethod.Failed)),
        };
    }

    /// <summary>Checks the arguments' shape and what this bridge may see, then asks the owner, which checks both again.</summary>
    private async ValueTask<Verdict> DecideAsync(ValueRequest asked, string vault, CancellationToken cancellationToken)
    {
        if (ValueRequestRules.Check(asked) is { } problem)
        {
            return new Verdict(AuditDecision.Denied, AuditMethod.InvalidRequest, "the request did not satisfy the tool's schema", ToolText.Invalid(problem.Argument, problem.Rule));
        }

        if (!asked.ForProject && !options.Exposure.MayPermit(EntryName.Parse(asked.Item), asked.Field))
        {
            return new Verdict(AuditDecision.Denied, AuditMethod.OutOfScope, "the place is outside what this agent can see through this bridge");
        }

        var routing = await vaults.RouteAsync(vault, asked.ForProject ? [] : [asked.Item], asked.ForProject ? [asked.Project] : [], cancellationToken).ConfigureAwait(false);

        return routing.Route is { } route
            ? await AskAsync(route, asked, cancellationToken).ConfigureAwait(false) with { Route = route }
            : new Verdict(AuditDecision.Denied, routing.Method, routing.Reason, routing.Refusal);
    }

    /// <summary>Asks the owner of the vault the request went to.</summary>
    private static async ValueTask<Verdict> AskAsync(VaultRoute route, ValueRequest asked, CancellationToken cancellationToken)
    {
        var (reply, outcome, refusal) = await route.Connection.RequestValueAsync(asked, cancellationToken).ConfigureAwait(false);

        if (outcome == ApproverOutcome.Recording)
        {
            return new Verdict(AuditDecision.Denied, AuditMethod.Failed, ToolText.AuditPending, Refusal: ToolText.AuditPending) { AppOwnsLine = true };
        }

        var recorded = McpAudit.Confirmation(outcome, reply?.Recorded);
        if (recorded is false)
        {
            return new Verdict(AuditDecision.Denied, AuditMethod.Failed, McpAudit.Unrecorded, ToolText.AuditUnavailable, Session: reply?.Session);
        }

        if (reply is null)
        {
            if (cancellationToken.IsCancellationRequested || route.Connection.HasInputEnded)
            {
                return new Verdict(AuditDecision.Denied, AuditMethod.Cancelled, "the agent withdrew the request") { AppOwnsLine = recorded is true };
            }

            return outcome switch
            {
                ApproverOutcome.Busy => new Verdict(AuditDecision.Denied, AuditMethod.Busy, "another exchange was already in flight on this connection"),
                ApproverOutcome.Refused when refusal?.Refusal is { } method => new Verdict(AuditDecision.Denied, method, refusal.Reason),
                ApproverOutcome.NoVault => new Verdict(AuditDecision.Denied, AuditMethod.NoSession, "this server was started without a vault to ask about", ToolText.NoVault),
                ApproverOutcome.Failed => new Verdict(AuditDecision.Denied, AuditMethod.Failed, "the approver could not be asked"),

                // The app's line for the wait is this call's one record (law 3).
                ApproverOutcome.StayedLocked => new Verdict(AuditDecision.Denied, AuditMethod.TimedOut, ToolText.WaitedReason, ToolText.AppLocked) { AppOwnsLine = true },
                _ => new Verdict(
                    AuditDecision.Denied,
                    AuditMethod.NoApprover,
                    "the keypaste app does not have the vault unlocked",
                    ToolText.Unanswered(outcome)),
            };
        }

        return new Verdict(reply.Decision, reply.Method, reply.Reason, Session: reply.Session) { AppOwnsLine = true, Reply = reply };
    }

    private static string Wire(ValueOutcome outcome) => outcome switch
    {
        ValueOutcome.Linked => "linked",
        ValueOutcome.Reused => "reused",
        _ => "saved",
    };

    /// <summary>A refusal from one of several vaults, named with its vault; the one vault's, as it is.</summary>
    private string InVault(VaultRoute? route, string refusal) =>
        vaults.Several && route?.Vault is { } named ? ToolText.InVault(named.Name, refusal) : refusal;

    private static string ReadString(IDictionary<string, JsonElement>? arguments, string name) =>
        arguments is not null && arguments.TryGetValue(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>What was decided: the words for the log, and the answer for the agent.</summary>
    private readonly record struct Verdict(AuditDecision Decision, AuditMethod Method, string Reason, string? Refusal = null, string? Session = null)
    {
        /// <summary>Whether the app recorded this call or is still writing its line.</summary>
        public bool AppOwnsLine { get; init; }

        /// <summary>The vault the request went to, or null when it went to none.</summary>
        public VaultRoute? Route { get; init; }

        /// <summary>The owner's reply, when it answered.</summary>
        public ValueReply? Reply { get; init; }
    }
}
