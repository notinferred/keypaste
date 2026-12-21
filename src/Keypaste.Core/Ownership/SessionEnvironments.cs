using Keypaste.Core.Approval;

namespace Keypaste.Core.Ownership;

/// <summary>What an owner releases env sets to <c>keypaste run --session</c> with.</summary>
/// <param name="Gate">Where the person is asked: the owner's own gate, so its prompts and an agent's never overlap.</param>
/// <param name="VaultFor">The vault a lifetime may read, or null once it has ended.</param>
/// <param name="Clock">What expiry is judged against.</param>
/// <param name="Narrate">Optional: a line for the operator's terminal for each run released.</param>
/// <param name="Launches">The passes the app's Run confirmation issued, or null to refuse every request carrying one.</param>
public sealed record SessionEnvironments(
    ApprovalGate Gate,
    Func<SessionLifetime, Vault?> VaultFor,
    TimeProvider Clock,
    Action<string>? Narrate = null,
    LaunchPasses? Launches = null)
{
    /// <summary>The folders this computer allowed, which a folder's <c>.env.keypaste</c> needs; null refuses every request carrying one.</summary>
    public Projects.FolderAllowances? Folders { get; init; }

    /// <summary>Saves an edit to the vault under the owner's claim, for a seal key the person's Seal makes; null when the owner cannot save.</summary>
    public Func<Func<Vault, bool>, Agents.AgentSave>? Save { get; init; }

    /// <summary>The person's home folder, which prompts write <c>~</c>, or null.</summary>
    public string? Home { get; init; }

    /// <summary>The other vaults unlocked in the same app, read now, among which a folder's project ID finds its vault; null for none.</summary>
    public Func<IReadOnlyList<UnlockedVault>>? OtherVaults { get; init; }
}

/// <summary>Another vault unlocked in the same app, where a folder's project ID may be found.</summary>
/// <param name="Name">The vault's name as the app shows it.</param>
/// <param name="Key">The vault's identity key, as an audit line names the vault a set was released from.</param>
/// <param name="Read">The vault while that unlock lasts, else null.</param>
/// <param name="Folders">The folders this computer allowed to use its projects.</param>
/// <param name="Save">Saves an edit to it under its owner's claim, or null when it cannot be saved from here.</param>
/// <param name="Session">The unlocking session, when the caller builds a fresh list for each request.</param>
public sealed record UnlockedVault(string Name, string Key, Func<Vault?> Read, Projects.FolderAllowances Folders, Func<Func<Vault, bool>, Agents.AgentSave>? Save, string? Session = null)
{
    // A standalone handle with no session identifier can share approval only with that same handle.
    internal string UnlockId { get; } = Session ?? VaultOwner.NewSession();
}
