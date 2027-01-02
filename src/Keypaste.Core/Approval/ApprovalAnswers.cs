namespace Keypaste.Core.Approval;

/// <summary>Reading an <see cref="ApprovalAnswer"/> the one safe way.</summary>
public static class ApprovalAnswers
{
    /// <summary>What the line of a request says that its agent ended before the person answered, which closes its card.</summary>
    public const string StoppedWaiting = "the agent stopped waiting before anybody answered";

    /// <summary>What a call is told that waited beside the one the person's allow went to.</summary>
    internal const string UsedAlready = "the person allowed this once, and another call that waited for the same answer used it";

    /// <summary>Whether the answer releases anything. Every other value is a denial.</summary>
    public static bool Releases(this ApprovalAnswer answer) =>
        answer is ApprovalAnswer.ApprovedOnce;

    /// <summary>Whether a person said it, so it ends the question; any other answer says only why they said nothing.</summary>
    internal static bool IsAPersons(this ApprovalAnswer answer) =>
        answer is ApprovalAnswer.ApprovedOnce or ApprovalAnswer.Denied or ApprovalAnswer.KeptOff;

    /// <summary>The audit method a denial is recorded under.</summary>
    /// <param name="answer">An answer that did not release.</param>
    /// <returns>The method; a person's no is <see cref="AuditMethod.Prompt"/>.</returns>
    public static AuditMethod ToAuditMethod(this ApprovalAnswer answer) => answer switch
    {
        ApprovalAnswer.Denied or ApprovalAnswer.KeptOff => AuditMethod.Prompt,
        ApprovalAnswer.TimedOut or ApprovalAnswer.AskedOnly => AuditMethod.TimedOut,
        ApprovalAnswer.Cancelled => AuditMethod.Cancelled,
        ApprovalAnswer.Busy => AuditMethod.Busy,
        ApprovalAnswer.Cooldown => AuditMethod.Cooldown,
        ApprovalAnswer.NoChannel => AuditMethod.NoApprover,
        ApprovalAnswer.Repeated => AuditMethod.Repeated,
        _ => AuditMethod.Failed,
    };
}
