namespace Keypaste.Core;

/// <summary>What happened to one field between an item's version and the one before it.</summary>
public enum FieldChangeKind
{
    /// <summary>Its value is another.</summary>
    Changed = 0,

    /// <summary>The version before held no such field.</summary>
    Added = 1,

    /// <summary>The version before held it and this one doesn't.</summary>
    Removed = 2,

    /// <summary>It holds the value a field of another name held, which is gone.</summary>
    Renamed = 3,
}

/// <summary>One field that differs from the item's version before, by name, never by value.</summary>
/// <param name="Kind">What happened to it.</param>
/// <param name="Name">The field's own name as the vault keeps it, a standard field's KeePass name included, or an attachment's.</param>
/// <param name="From">The name it had, for a renamed one; otherwise null.</param>
public sealed record FieldChange(FieldChangeKind Kind, string Name, string? From = null)
{
    /// <summary>Whether it is an attachment, whose file name can be a field's own, such as "URL".</summary>
    public bool IsAttachment { get; init; }
}

/// <summary>
/// One version of an item and what was changed to make it, by name. It holds no value, so a list of versions can stay on a screen: the
/// comparison reads each pair of values, clears its copies and keeps only whether they are the same.
/// </summary>
/// <param name="ModifiedUtc">When the version was made, in UTC.</param>
/// <param name="Changes">What differs from the version before, in the item's order; empty when nothing this comparison names does, or when there is nothing to compare with.</param>
public sealed record ItemVersion(DateTime ModifiedUtc, IReadOnlyList<FieldChange> Changes)
{
    /// <summary>Whether the item was made as this version: it is the oldest one, less than a second from the item's own creation time.</summary>
    public bool IsCreation { get; init; }

    /// <summary>Whether no earlier version is left to compare it with.</summary>
    public bool IsOldest { get; init; }

    /// <summary>
    /// Whether a merge of two copies kept it, from either of them, so it was made from none of the versions beside it. The vault says so only until
    /// the item's next edit; from then on it is compared with the version before it in the history, which may come from the other copy.
    /// </summary>
    public bool IsFromMerge { get; init; }

    /// <summary>Whether the item's tags differ from the version before.</summary>
    public bool TagsChanged { get; init; }

    /// <summary>Whether something that is no field, attachment or tag differs from the version before, such as its icon, its expiry or a field's type.</summary>
    public bool OtherDetailsChanged { get; init; }
}
