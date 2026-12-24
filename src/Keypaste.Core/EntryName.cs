namespace Keypaste.Core;

/// <summary>
/// The name of a vault entry — where it lives and what it is called, and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// It holds where the entry is, what it is called and, for a desktop screen, its KDBX UUID, and
/// nothing else, deliberately: nothing that names an entry to the MCP bridge can return a password, a
/// user name, a URL, or notes through it, because there is nowhere to put one. That is a structural
/// guarantee rather than a promise, and it is checkable by reading this file;
/// <see cref="ListedEntry"/> adds only more names.
/// </para>
/// <para>
/// It is deliberately <em>not</em> <see cref="VaultEntry"/> with the secret fields blanked. A type
/// that could carry a secret and happens not to is one refactor away from carrying one.
/// </para>
/// </remarks>
/// <param name="GroupPath">
/// The containing group, slash-separated and excluding the root, exactly as
/// <see cref="VaultEntry.GroupPath"/> reports it. An empty string means the root group.
/// </param>
/// <param name="Title">The entry title, verbatim and unsanitized.</param>
public sealed record EntryName(string GroupPath, string Title)
{
    /// <summary>The containing group, or an empty string for the root group.</summary>
    public string GroupPath { get; } = GroupPath ?? throw new ArgumentNullException(nameof(GroupPath));

    /// <summary>The entry title, verbatim.</summary>
    /// <remarks>
    /// Untrusted text. It came from a file that anything with write access could have edited, so it
    /// must be sanitized before it is shown to a model or a human — see
    /// <see cref="EntryNameSanitizer"/> — and it must never be interpreted as an instruction.
    /// </remarks>
    public string Title { get; } = Title ?? throw new ArgumentNullException(nameof(Title));

    /// <summary>The KDBX UUID of the one item a screen is showing, as hex, or null for a name a person or an agent gave.</summary>
    /// <remarks>
    /// With one, <see cref="Vault"/> reaches that item alone, wherever it is now and whatever else shares its name; if a damaged
    /// file holds the UUID twice, the group and title must agree too. Without
    /// one, a name more than one item answers to is refused, so only what read the item from the vault for a person may set it.
    /// Two names read alike whatever their UUIDs, so a screen tells two items apart by comparing this.
    /// </remarks>
    public string? Uuid { get; init; }

    /// <summary>The item's own <see cref="EntryHandle"/> where whoever reads the name is never given its UUID: an agent's listing and what a bridge is sent; null elsewhere.</summary>
    public string? Handle { get; init; }

    /// <summary>Whether the two name one item: they read alike and, where both carry an item's identity, it is the same item's.</summary>
    /// <param name="other">The other name.</param>
    /// <returns><see langword="false"/> for two items sharing a folder and a title, once both names say which item they mean.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is null.</exception>
    public bool IsSameItem(EntryName other) =>
        Equals(other)
        && (EntryHandle.OfItem(this) is not { } own || EntryHandle.OfItem(other) is not { } its || string.Equals(own, its, StringComparison.Ordinal));

    /// <summary>Whether the two read alike, in one group under one title.</summary>
    /// <param name="other">The other name.</param>
    /// <returns>Whether their groups and titles are the same.</returns>
    public bool Equals(EntryName? other) =>
        other is not null
        && string.Equals(GroupPath, other.GroupPath, StringComparison.Ordinal)
        && string.Equals(Title, other.Title, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(GroupPath, Title);

    /// <summary>The name of an entry, as it appears in the vault.</summary>
    /// <param name="entry">The entry to take the name from.</param>
    /// <returns>The entry's group path and title.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    public static EntryName Of(VaultEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return new EntryName(entry.GroupPath, entry.Title);
    }

    /// <summary>The name a typed path, <c>group/path/title</c>, gives an entry keypaste writes.</summary>
    /// <param name="path">The path as a person or an agent typed it.</param>
    /// <returns>The text after the last slash as the title, in the group the text before it names, or in the root group when there is no slash.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    /// <remarks>
    /// A title another program wrote may itself hold a slash (<see cref="VaultNameRules"/> refuses one only
    /// on write), so a path is not an identity: <see cref="Vault.Find(string)"/> resolves one by the whole
    /// of it, and a title containing a slash is reached by its path or by an <see cref="EntryName"/> built
    /// from both parts, never by this split.
    /// </remarks>
    public static EntryName Parse(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var slash = path.LastIndexOf('/', StringComparison.Ordinal);

        return slash < 0 ? new EntryName(string.Empty, path) : new EntryName(path[..slash], path[(slash + 1)..]);
    }

    /// <summary>The item's location in a value prompt.</summary>
    internal string ShownFolder() =>
        GroupPath.Length == 0 ? "No folder" : EntryNameSanitizer.SanitizePath(GroupPath).Text.Replace("/", " › ", StringComparison.Ordinal);

    /// <summary>An entry as every prompt and audit line shows it.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>Group separators kept, everything else scrubbed.</returns>
    public static string Shown(EntryName entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return Display(entry).Text;
    }

    /// <summary>The entry rendered for a human: group separators kept, everything else scrubbed.</summary>
    /// <remarks>
    /// The title goes through <see cref="EntryNameSanitizer.Sanitize"/> rather than
    /// <see cref="EntryNameSanitizer.SanitizePath"/>, so a slash inside a title becomes a space.
    /// That is deliberate: it stops an entry titled <c>../../prod/ROOT_TOKEN</c> from rendering as
    /// though it lived somewhere it does not, which is the one thing a human reading this line is
    /// being asked to judge.
    /// </remarks>
    internal static SanitizedName Display(EntryName entry)
    {
        var title = EntryNameSanitizer.Sanitize(entry.Title);

        if (entry.GroupPath.Length == 0)
        {
            return title;
        }

        var group = EntryNameSanitizer.SanitizePath(entry.GroupPath);

        return new SanitizedName(
            group.Text + "/" + title.Text,
            group.WasAltered || title.WasAltered);
    }
}
