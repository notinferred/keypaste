namespace Keypaste.Core;

/// <summary>
/// One opened entry of the recycle bin: what it is and which fields it holds, named and never valued.
/// </summary>
/// <remarks>
/// Each value is read by <see cref="Vault.ReadRecycledField"/> when it is shown or copied, so an open Trash holds
/// no secret at rest. Only the desktop's Trash reads either: a deleted entry stays unreachable by name, so no agent,
/// command or browser gets one.
/// </remarks>
/// <param name="Id">The identity its fields are read by.</param>
/// <param name="Kind">The item's kind, by the one rule <see cref="ItemKinds"/> keeps.</param>
/// <param name="Created">When it was created.</param>
/// <param name="StandardFields">KeePass's own fields it holds something in, by KeePass's names: <c>UserName</c>, <c>Password</c>, <c>URL</c>, <c>Notes</c>.</param>
/// <param name="Fields">Its custom fields, in the order the item pane lists them.</param>
public sealed record RecycledItem(
    RecycledEntryId Id,
    ItemKind Kind,
    DateTimeOffset Created,
    IReadOnlyList<string> StandardFields,
    IReadOnlyList<EntryField> Fields)
{
    /// <summary>Its own notes as a field, which says whether they start hidden and never holds them.</summary>
    public required EntryField Notes { get; init; }
}
