using Keypaste.Access;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Home;

namespace Keypaste.Desktop.Session;

/// <summary>What is set for agents about one item, as a screen says it: this computer's rules read once, and the vault's access read for that item alone.</summary>
/// <param name="vault">The open vault.</param>
/// <param name="identity">The vault as every keypaste process names it, or null when it can't be told.</param>
/// <param name="item">The item's UUID as hex, or null for one that has none.</param>
/// <param name="read">This computer's rules, or null when they can't be read, which refuses every agent request.</param>
/// <param name="clock">What an expiry is judged by.</param>
internal sealed class ItemAccess(Vault vault, VaultIdentity? identity, string? item, AgentRules? read, TimeProvider clock)
{
    private readonly Lazy<LinkedAccess?> _access = new(() => identity is null || item is not { Length: > 0 } ? null : LinkedAccess.ReadFor(vault, identity, (read ?? AgentRules.Defaults).Sentences, item));

    /// <summary>What agents may do with the item; null when keypaste can't say which vault it is in.</summary>
    internal LinkedAccess? Access => _access.Value;

    /// <summary>The type this computer's app recorded for one of the item's fields; null when none is.</summary>
    internal FieldType? ConfirmedFor(string field) => item is { Length: > 0 } ? read?.ConfirmedFor(item, field) : null;

    /// <summary>
    /// The project environments the item's own tags put it in, each saying whether an agent gets its variables only once a person answers,
    /// by what is set on this computer.
    /// </summary>
    /// <param name="entry">The item.</param>
    /// <returns>The environments, empty for an item in no project, or null when no item answers to the name.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    internal IReadOnlyList<EntryEnvironment>? ReadEnvironments(EntryName entry) =>
        vault.Tags(entry) is { } tags && ProjectTag.ProjectsOf(tags).Count == 0 ? []
            : EntryEnvironment.Read(vault, entry, read is null ? null : Access, read ?? AgentRules.Defaults, clock);
}
