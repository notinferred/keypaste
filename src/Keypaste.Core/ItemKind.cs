using System.Text.Json;

namespace Keypaste.Core;

/// <summary>
/// What an item is for, kept in the entry's custom data as <see cref="ItemKinds.CustomDataKey"/> and drawn as the standard KeePass icon each kind sets, so KeePassXC shows the same icon.
/// </summary>
public enum ItemKind
{
    /// <summary>No kind: nothing is kept and none is read, such as a password on its own or a blank item.</summary>
    None = 0,

    /// <summary>A website sign-in, drawn as KeePass's world icon.</summary>
    Login,

    /// <summary>An API key or token, drawn as KeePass's multiple keys icon.</summary>
    ApiKey,

    /// <summary>A database's credentials, drawn as KeePass's disk icon.</summary>
    Database,

    /// <summary>A server's credentials, drawn as KeePass's network server icon.</summary>
    Server,

    /// <summary>A note with no password of its own, drawn as KeePass's notepad icon.</summary>
    SecureNote,

    /// <summary>A payment card, drawn as KeePass's money icon.</summary>
    Card,

    /// <summary>A person's identity details, drawn as KeePass's identity icon.</summary>
    Identity,

    /// <summary>An SSH key pair, drawn as KeePass's encrypted terminal icon.</summary>
    SshKey,

    /// <summary>A Wi-Fi network's name and password, drawn as KeePass's wireless icon.</summary>
    Wifi,

    /// <summary>A project's variables, drawn as KeePass's console icon: an item tagged into a project with no kind of its own reads as one; New item never offers it.</summary>
    Project,
}

/// <summary>
/// The one rule that gives an item its kind, which the app's places, search, smart groups, agents' searches and the fixed types of its fields all read:
/// the kind the entry keeps, or, where it keeps none, the one its tags, icon and fields give.
/// </summary>
public static class ItemKinds
{
    /// <summary>The entry's custom-data key holding its kind, by <see cref="Name"/>.</summary>
    public const string CustomDataKey = "keypaste.kind";

    /// <summary>What keypaste 1.0.0 kept and agents received for <see cref="ItemKind.Project"/>, still read as it.</summary>
    public const string FormerProjectName = "environment";

    /// <summary>The tag that makes an item without a kept kind a card, as 1Password's import and keypaste's Bitwarden import write it; matched in any case.</summary>
    public const string CardTag = "Credit Card";

    /// <summary>The tag that makes an item without a kept kind an identity, as 1Password's import and keypaste's Bitwarden import write it; matched in any case.</summary>
    public const string IdentityTag = "Identity";

    /// <summary>A kind as the file keeps it and agents read it: <c>login</c>, <c>api_key</c>, <c>secure_note</c> and so on, and <c>none</c>.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>Its name in snake case.</returns>
    public static string Name(ItemKind kind) => JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString());

    /// <summary>The kind a name gives, exactly as <see cref="Name"/> spells it, or <see cref="FormerProjectName"/> for a project.</summary>
    /// <param name="name">The name.</param>
    /// <param name="kind">The kind, or <see cref="ItemKind.None"/> when the name gives none.</param>
    /// <returns>Whether the name is one <see cref="Name"/> spells, <c>none</c> included, or the former name.</returns>
    public static bool TryParse(string? name, out ItemKind kind)
    {
        if (string.Equals(name, FormerProjectName, StringComparison.Ordinal))
        {
            kind = ItemKind.Project;
            return true;
        }

        kind = Enum.GetValues<ItemKind>().FirstOrDefault(each => string.Equals(Name(each), name, StringComparison.Ordinal));
        return name is not null && string.Equals(Name(kind), name, StringComparison.Ordinal);
    }

    /// <summary>An item's kind.</summary>
    /// <param name="kept">The entry's <see cref="CustomDataKey"/>, or null when it keeps none.</param>
    /// <param name="tags">The entry's own tags.</param>
    /// <param name="drawn">The kind its standard icon draws, or <see cref="ItemKind.None"/> for a custom icon or one no kind draws.</param>
    /// <param name="hasUsernameOrUrl">Whether its username or URL holds something.</param>
    /// <param name="hasPassword">Whether its password holds something.</param>
    /// <param name="hasNotes">Whether its notes hold something.</param>
    /// <returns>
    /// A kept kind <see cref="TryParse"/> reads, other than <c>none</c>, which is no kind to keep. Without one: a <see cref="ItemKinds.CardTag"/> tag makes a card and an
    /// <see cref="ItemKinds.IdentityTag"/> tag an identity, in any case; then the icon's kind; then a username or URL makes a login, notes with no
    /// password a note, and anything else tagged into a project a project item; otherwise none. A kept <c>none</c>, or a name this rule does not know, is read as if absent.
    /// </returns>
    internal static ItemKind Of(string? kept, IEnumerable<string> tags, ItemKind drawn, bool hasUsernameOrUrl, bool hasPassword, bool hasNotes)
    {
        ArgumentNullException.ThrowIfNull(tags);

        if (TryParse(kept, out var keptKind) && keptKind != ItemKind.None)
        {
            return keptKind;
        }

        List<string> held = [.. tags];

        return held.Contains(ItemKinds.CardTag, StringComparer.OrdinalIgnoreCase) ? ItemKind.Card
            : held.Contains(ItemKinds.IdentityTag, StringComparer.OrdinalIgnoreCase) ? ItemKind.Identity
            : drawn != ItemKind.None ? drawn
            : hasUsernameOrUrl ? ItemKind.Login
            : hasNotes && !hasPassword ? ItemKind.SecureNote
            : held.Any(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.Member) ? ItemKind.Project
            : ItemKind.None;
    }

    /// <summary>The <see cref="CustomDataKey"/> a merge keeps for two copies of one entry that differ in nothing else, the same whichever copy merges into which.</summary>
    /// <param name="one">One copy's kept kind, or null when it keeps none.</param>
    /// <param name="other">The other copy's, or null.</param>
    /// <param name="inferred">The kind <see cref="Of"/> infers for the entry without a kept kind.</param>
    /// <returns>
    /// The kept kind when both agree or one alone keeps one; of two different ones, the one naming <paramref name="inferred"/>, and when neither does, the ordinally first.
    /// </returns>
    public static string? Merged(string? one, string? other, ItemKind inferred)
    {
        if (one is null || string.Equals(one, other, StringComparison.Ordinal))
        {
            return other;
        }

        if (other is null)
        {
            return one;
        }

        string name = Name(inferred);

        return string.Equals(one, name, StringComparison.Ordinal) || string.Equals(other, name, StringComparison.Ordinal) ? name
            : string.CompareOrdinal(one, other) < 0 ? one
            : other;
    }
}
