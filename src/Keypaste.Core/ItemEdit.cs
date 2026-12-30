namespace Keypaste.Core;

/// <summary>Everything one edit of an item changes, which <see cref="Vault.EditItem"/> writes as one revision.</summary>
/// <remarks>
/// A null standard field is left as the item holds it, so a person who never touched the password is not
/// asked for it and a merge since the edit began keeps what it brought. <see cref="ToString"/> names no value.
/// </remarks>
public sealed record ItemEdit
{
    /// <summary>The new title, in the item's own group, or null to keep it.</summary>
    public string? Title { get; init; }

    /// <summary>The new username, or null to keep it.</summary>
    public string? Username { get; init; }

    /// <summary>The new password, or null to keep it.</summary>
    public string? Password { get; init; }

    /// <summary>The new website, or null to keep it.</summary>
    public string? Url { get; init; }

    /// <summary>The new notes, or null to keep them.</summary>
    public string? Notes { get; init; }

    /// <summary>The custom fields added, removed or changed; a field named in none is left alone.</summary>
    public IReadOnlyList<FieldEdit> Fields { get; init; } = [];

    /// <summary>
    /// The item's custom field names in the order they take after the edit, or null to keep the stored order. A name the item
    /// does not hold after the edit is skipped, and a field it leaves out follows those it names.
    /// </summary>
    /// <remarks>
    /// In a stored order a renamed field keeps its place and a new one goes last. An item with no stored order stays in ordinal
    /// order of name until an edit gives it one.
    /// </remarks>
    public IReadOnlyList<string>? Order { get; init; }

    /// <summary>The tags to add; one the item carries already is skipped.</summary>
    public IReadOnlyList<string> AddedTags { get; init; } = [];

    /// <summary>The tags to remove; one the item does not carry is skipped.</summary>
    public IReadOnlyList<string> RemovedTags { get; init; } = [];

    /// <summary>Whether a Database item's DATABASE_URL is written from its fields from now on, or kept as its text; null to leave it as it is.</summary>
    public bool? AddressFollowsFields { get; init; }

    /// <summary>When the item expires, as KeePass's own expiry keeps it, or null to keep what it has.</summary>
    public ItemExpiry? Expires { get; init; }

    /// <summary>Names no value, so a log line or a debugger never shows one.</summary>
    /// <returns>Fixed words.</returns>
    public override string ToString() => "an item edit";
}

/// <summary>An item's expiry in an <see cref="ItemEdit"/>.</summary>
/// <param name="At">When it expires, or null for never.</param>
public sealed record ItemExpiry(DateTimeOffset? At);

/// <summary>One custom field's part in an <see cref="ItemEdit"/>.</summary>
/// <param name="From">The field's name as the item holds it, or null for a new field.</param>
/// <param name="To">The name it ends with, or null to remove it.</param>
/// <param name="Value">The new value, or null to keep the one it has; a new field without one is empty.</param>
/// <param name="Protect">Whether to protect it, or null to keep its flag; a new field given null is protected, whatever its <paramref name="Type"/>.</param>
/// <param name="Type">The type to store for it, or null to keep the one it has; a renamed field takes its type to its new name, and a removed one's goes with it.</param>
/// <param name="TypeGuessed">Whether a <paramref name="Type"/> given is keypaste's guess, kept marked until the person confirms it.</param>
/// <param name="ShowsNote">Whether a note the person hid on screen is shown again; otherwise it stays as it is.</param>
public sealed record FieldEdit(string? From, string? To, string? Value = null, bool? Protect = null, FieldType? Type = null, bool TypeGuessed = false, bool ShowsNote = false)
{
    /// <summary>Whether <see cref="Type"/> is only the one the field reads as, not one picked here, so a type this version doesn't know stays.</summary>
    internal bool KeepsUnknownType { get; init; }

    /// <summary>The names only, so a log line or a debugger never shows the value.</summary>
    /// <returns>Such as <c>A → B</c>.</returns>
    public override string ToString() => $"{From ?? "(new)"} → {To ?? "(removed)"}";
}

/// <summary>What <see cref="Vault.EditItem"/> did.</summary>
public enum ItemEditOutcome
{
    /// <summary>No live item answers to that name.</summary>
    NothingMatched = 0,

    /// <summary>The item holds the edit, as one revision.</summary>
    Edited = 1,

    /// <summary>The edit asked for what the item holds already, so nothing was written.</summary>
    Unchanged = 2,

    /// <summary>The new title is refused, as <see cref="ItemEditResult.TitleRefusal"/> says; nothing was written.</summary>
    TitleRefused = 3,
}

/// <summary>The result of <see cref="Vault.EditItem"/>.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Name">The item's name after the edit, carrying its UUID, when it was edited or unchanged.</param>
/// <param name="TitleRefusal">Why the title was refused, as a rename's refusal reads, when <paramref name="Outcome"/> is <see cref="ItemEditOutcome.TitleRefused"/>.</param>
public sealed record ItemEditResult(ItemEditOutcome Outcome, EntryName? Name = null, OrganizeOutcome? TitleRefusal = null);
