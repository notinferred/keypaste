using Keypaste.Core;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// An item whose open edit a lock dropped: its name as people read it, and where to open it again after the unlock; never a value. A new item
/// has neither, since nothing typed for it outlives the lock.
/// </summary>
internal sealed record DroppedEdit(string? Item, string? ItemUuid, string VaultKey)
{
    // A lock can close the pane before a queued save answers. Only the outcome crosses that boundary.
    internal bool? Saved { get; set; } = false;

    // A session can reopen another file, and a file can be replaced at the same path.
    internal EntryName? FindIn(AppVaultSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return ItemUuid is { } uuid && session.Identity?.Key == VaultKey ? session.Read(vault => vault.EntryNameOf(uuid), null) : null;
    }
}
