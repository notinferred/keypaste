using Keypaste.Core.Approval;

namespace Keypaste.Core.Ownership;

/// <summary>What an owner asks a person about a project's values with.</summary>
/// <param name="Gate">Where the person is asked: the owner's own gate, so its prompts and an agent's never overlap.</param>
/// <param name="VaultFor">The vault a lifetime may read, or null once it has ended.</param>
/// <param name="Clock">What expiry is judged against.</param>
/// <param name="Narrate">Optional: a line for the operator's terminal for each run released.</param>
public sealed record SessionEnvironments(
    ApprovalGate Gate,
    Func<SessionLifetime, Vault?> VaultFor,
    TimeProvider Clock,
    Action<string>? Narrate = null);
