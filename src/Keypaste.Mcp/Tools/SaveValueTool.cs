using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Requests;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// The tool an agent uses to ask the person to save a value at a place it names: one the person enters where the vault is
/// unlocked, or one the agent supplies, which the person sees masked and saves or not. The agent learns only whether it was saved.
/// </summary>
/// <remarks>
/// A value the agent supplies crosses toward the owner only; no reply carries a value back. Every call is recorded, by the owner when
/// it answered and here otherwise, as the credential tool's are (T-6), and a supplied value's line names its origin, never the value.
/// </remarks>
/// <param name="options">What this bridge was started with.</param>
/// <param name="vaults">The vaults this bridge serves, each through its own owner.</param>
/// <param name="audit">The bridge's audit log.</param>
internal sealed class SaveValueTool(ServerOptions options, BridgeVaults vaults, AuditLog audit) : McpServerTool
{
    /// <inheritdoc/>
    public override IReadOnlyList<object> Metadata => [];

    /// <inheritdoc/>
    public override Tool ProtocolTool { get; } = new()
    {
        Name = ToolText.SaveToolName,
        Title = "Ask the user to save a value",
        Description = ToolText.SaveDescription,
        InputSchema = ToolSchemas.SaveInput,
        Annotations = new ToolAnnotations
        {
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
        var asked = new SaveRequest
        {
            Item = ReadString(arguments, "item"),
            Field = ReadString(arguments, "field"),
            Project = ReadString(arguments, "project"),
            Environment = ReadString(arguments, "environment"),
            Key = ReadString(arguments, "key"),
            Reason = ReadString(arguments, "reason"),
            Value = arguments is not null && arguments.TryGetValue("value", out var supplied) ? supplied.ValueKind == JsonValueKind.String ? supplied.GetString() ?? string.Empty : string.Empty : null,
            Exposure = options.Exposure.Globs,
            ClientName = client.Name,
            ClientVersion = client.Version,
            ClientLabel = options.ClientLabel,
        };

        Verdict verdict;

        if (!initialized)
        {
            verdict = new Verdict(AuditDecision.Denied, AuditMethod.NotInitialized, "the agent called a tool before the initialize handshake completed", ToolText.NotInitialized);
        }
        else
        {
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

        var record = RequestRecords.Save(client, asked, verdict.Decision, verdict.Method, verdict.Reason, verdict.Session, verdict.Route is { } route ? route.Key : vaults.SoleKey);

        if (!verdict.AppOwnsLine && !audit.TryAppend(record, out _))
        {
            return ToolResults.Refuse(ToolText.AuditUnavailable);
        }

        var shownWhere = verdict.Where is { } at && vaults.Several && verdict.Route?.Vault is { } savedIn ? ToolText.InVaultPlace(at, savedIn.Name) : verdict.Where;

        return shownWhere is { } where
            ? asked.Supplied ? ToolResults.SavedSupplied(where, verdict.Reference) : ToolResults.Saved(where)
            : ToolResults.Refuse(InVault(verdict.Route, verdict.Refusal ?? (verdict.Method == AuditMethod.Prompt ? ToolText.NotSaved : ToolText.Refusal(verdict.Method))));
    }

    /// <summary>Checks the arguments' shape and what this bridge may see, then asks the owner, which checks both again.</summary>
    private async ValueTask<Verdict> DecideAsync(SaveRequest asked, string vault, CancellationToken cancellationToken)
    {
        if (SaveRequestRules.Check(asked) is { } problem)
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
    private static async ValueTask<Verdict> AskAsync(VaultRoute route, SaveRequest asked, CancellationToken cancellationToken)
    {
        var (reply, outcome, refusal) = await route.Connection.SaveAsync(asked, cancellationToken).ConfigureAwait(false);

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

        return new Verdict(reply.Decision, reply.Method, reply.Reason, Session: reply.Session)
        {
            AppOwnsLine = true,
            Where = reply.Decision == AuditDecision.Granted ? reply.Where : null,
            Reference = reply.Decision == AuditDecision.Granted ? reply.Reference : null,
        };
    }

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

        /// <summary>Where the value was saved, on the one path that saved it.</summary>
        public string? Where { get; init; }

        /// <summary>For a project's variable saved from a supplied value, its reference.</summary>
        public string? Reference { get; init; }
    }
}
