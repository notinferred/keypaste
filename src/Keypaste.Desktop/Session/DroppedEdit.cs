using Keypaste.Core.Home;

namespace Keypaste.Desktop.Session;

/// <summary>
/// A change a lock lost, or that was not saved and nobody was told of yet, for the notice after the unlock: the item, or the few words, it was about as people read it, and where to open that
/// item again; never a value. A new item has neither, since nothing typed for it outlives the lock.
/// </summary>
internal sealed record DroppedEdit(string? Item, string? ItemUuid, string VaultKey)
{
    /// <summary>What a write that changes nothing in the vault, such as an export, passes, so that losing it is not said.</summary>
    internal static DroppedEdit Nothing { get; } = new(null, null, string.Empty);

    /// <summary>The file an import was read from, when that import is what was lost.</summary>
    internal string? ImportedFrom { get; private init; }

    /// <summary>The conflicted copy a merge took from, when that merge is what was lost.</summary>
    internal string? MergedFrom { get; private init; }

    /// <summary>The whole notice, where the change was lost for a reason of its own; null for one the lock lost.</summary>
    internal string? Said { get; init; }

    /// <summary>A change about what <paramref name="shown"/> names in <paramref name="vault"/>, or null while no vault is open.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(vault))]
    internal static DroppedEdit? Of(VaultIdentity? vault, string shown) => vault is null ? null : new(EntryNameSanitizer.Sanitize(shown).Text, null, vault.Key);

    /// <summary>A change to one item of <paramref name="vault"/>, which the notice can open again.</summary>
    internal static DroppedEdit? Of(VaultIdentity? vault, EntryName item) => Of(vault, item.Title) is { } named ? named with { ItemUuid = item.Uuid } : null;

    /// <summary>An import into <paramref name="vault"/> of the file named <paramref name="file"/>.</summary>
    internal static DroppedEdit? Import(VaultIdentity? vault, string file) => vault is null ? null : new(null, null, vault.Key) { ImportedFrom = file };

    /// <summary>A merge into <paramref name="vault"/> of the conflicted copy named <paramref name="file"/>.</summary>
    internal static DroppedEdit? Merge(VaultIdentity? vault, string file) => vault is null ? null : new(null, null, vault.Key) { MergedFrom = file };

    // A session can reopen another file, and a file can be replaced at the same path.
    internal EntryName? FindIn(AppVaultSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return ItemUuid is { } uuid && session.Identity?.Key == VaultKey ? session.Read(vault => vault.EntryNameOf(uuid), null) : null;
    }
}
