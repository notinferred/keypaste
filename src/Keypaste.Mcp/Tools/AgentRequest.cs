using Keypaste.Core.Audit;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Mcp.Tools;

/// <summary>
/// One thing an agent asks the person for, in the shape the vault's owner takes it. It holds no vault and decides nothing: it says what
/// is wrong with it, what it names, how it is sent and how it is recorded.
/// </summary>
internal abstract class AgentRequest
{
    /// <summary>What the arguments get wrong, in the tool's own argument names, or null.</summary>
    internal abstract CredentialRequestProblem? Problem { get; }

    /// <summary>The handles and paths it names, which choose the vault it goes to.</summary>
    internal virtual IReadOnlyList<string> Items => [];

    /// <summary>The projects it names, which choose the vault it goes to.</summary>
    internal virtual IReadOnlyList<string> Projects => [];

    /// <summary>Whether what it names may be new, so that no vault holds it yet.</summary>
    internal virtual bool IsForNew => false;

    /// <summary>Asks the owner of the vault it went to.</summary>
    internal abstract ValueTask<Verdict> SendAsync(VaultRoute route, CancellationToken cancellationToken);

    /// <summary>The line for a call no owner recorded.</summary>
    internal abstract AuditRecord Line(Verdict verdict, string? vaultKey);

    /// <summary>What the agent reads for a denial that brought no words of its own.</summary>
    internal virtual string Refusal(Verdict verdict) => ToolText.Refusal(verdict.Method, verdict.Reason);

    /// <summary>The verdict on an exchange that brought no answer to give, or null when the owner answered and recorded it.</summary>
    /// <param name="route">The vault asked.</param>
    /// <param name="outcome">How the exchange ended.</param>
    /// <param name="refusal">Why the owner refused the connection, when it did.</param>
    /// <param name="reply">What the reply says of its recording and session, or null when there was none.</param>
    /// <param name="keepsLate">Whether an answer that came after the agent withdrew still stands, as a change already made does.</param>
    /// <param name="cancellationToken">The agent's withdrawal.</param>
    protected static Verdict? Unanswered(
        VaultRoute route,
        ApproverOutcome outcome,
        AttachReply? refusal,
        (bool Recorded, string? Session)? reply,
        bool keepsLate,
        CancellationToken cancellationToken)
    {
        if (outcome == ApproverOutcome.Recording)
        {
            return new Verdict(AuditMethod.Failed, ToolText.AuditPending, ToolText.AuditPending) { AppOwnsLine = true };
        }

        // Nothing that could not be recorded is ever handed over (T-6).
        var recorded = McpAudit.Confirmation(outcome, reply?.Recorded);
        if (recorded is false)
        {
            return new Verdict(AuditMethod.Failed, McpAudit.Unrecorded, ToolText.AuditUnavailable, reply?.Session);
        }

        // Checked after the exchange as well: a person can say yes between the agent giving up and the reply arriving.
        if ((reply is null || !keepsLate) && (cancellationToken.IsCancellationRequested || route.Connection.HasInputEnded))
        {
            return Verdict.Withdrawn with { AppOwnsLine = recorded is true };
        }

        if (outcome == ApproverOutcome.Busy)
        {
            return new Verdict(AuditMethod.Busy, "another exchange was already in flight on this connection");
        }

        return reply is not null ? null : outcome switch
        {
            ApproverOutcome.Refused or ApproverOutcome.Failed when refusal is { Refusal: { } method, Older: { } older } => new Verdict(method, refusal.Reason, ToolText.Older(older)),
            ApproverOutcome.Refused when refusal?.Refusal is { } method => new Verdict(method, refusal.Reason),
            ApproverOutcome.NoVault => new Verdict(AuditMethod.NoSession, "this server was started without a vault to ask about", ToolText.NoVault),
            ApproverOutcome.Failed => new Verdict(AuditMethod.Failed, "the approver could not be asked"),

            // A confirmed wait belongs to the app so the bridge does not add a second record.
            ApproverOutcome.StayedLocked => new Verdict(AuditMethod.TimedOut, ToolText.WaitedReason, ToolText.AppLocked) { AppOwnsLine = true },
            _ => new Verdict(AuditMethod.NoApprover, ToolText.UnansweredReason(outcome), ToolText.Unanswered(outcome)),
        };
    }
}

/// <summary>Who asks, as every request to an owner carries it.</summary>
/// <param name="Client">The client as the log shows it.</param>
/// <param name="Options">How this bridge was started; its label is sent as the operator wrote it, since the agent's settings are kept under that.</param>
internal sealed record Asker(AuditClient Client, ServerOptions Options)
{
    internal IReadOnlyList<string> Exposure => Options.Exposure.Globs;

    /// <summary>Whether this call waits for the person, unless the agent said not to.</summary>
    internal bool Waits { get; init; } = true;
}
