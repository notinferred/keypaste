using Keypaste.Core.Approval;

namespace Keypaste.Desktop.Session;

/// <summary>One request whose card went unanswered.</summary>
/// <param name="Gate">The gate that asks it again.</param>
/// <param name="Question">What was asked.</param>
/// <param name="Vault">The vault it is for, or null while only one is open.</param>
internal sealed record UnansweredRequest(ApprovalGate Gate, OpenQuestion Question, string? Vault)
{
    /// <summary>Shows its card again.</summary>
    /// <returns>Whether the person answered it.</returns>
    internal Task<bool> OpenAsync() => Gate.ReopenAsync(Question, CancellationToken.None).AsTask();
}
