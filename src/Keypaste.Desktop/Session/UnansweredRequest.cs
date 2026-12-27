using Keypaste.Core.Approval;

namespace Keypaste.Desktop.Session;

/// <summary>One request whose card went unanswered.</summary>
/// <param name="Gate">The gate that asks it again.</param>
/// <param name="Question">What was asked.</param>
/// <param name="Listed">The list it is on.</param>
/// <param name="Vault">The vault it is for, or null while only one is open.</param>
internal sealed record UnansweredRequest(ApprovalGate Gate, OpenQuestion Question, UnansweredRequests Listed, string? Vault)
{
    /// <summary>Whether its card is up again, where the line of cards counts it.</summary>
    internal bool IsUp => Listed.IsUp(Question);

    /// <summary>Shows its card again.</summary>
    /// <returns>Whether the person answered it.</returns>
    internal Task<bool> OpenAsync() => Listed.OpenAsync(this);
}
