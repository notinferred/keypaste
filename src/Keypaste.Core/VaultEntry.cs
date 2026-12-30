namespace Keypaste.Core;

/// <summary>
/// A single credential stored in a vault.
/// </summary>
/// <remarks>
/// This is a plain value carrying secret material in managed strings. It is deliberately
/// simple: the protection that matters is the encrypted container on disk (docs/security-model.md law 4),
/// not an in-memory ceremony that .NET cannot honour. Callers should not persist instances
/// beyond the operation that needed them.
/// </remarks>
public sealed record VaultEntry
{
    /// <summary>
    /// The entry title. Together with <see cref="GroupPath"/> this forms the entry's path,
    /// which is how KeePassXC and the keypaste CLI address an entry.
    /// </summary>
    public required string Title { get; init; }

    /// <summary>The user name, or an empty string when the entry has none.</summary>
    public string Username { get; init; } = string.Empty;

    /// <summary>The secret. Stored protected in the KDBX file.</summary>
    public string Password { get; init; } = string.Empty;

    /// <summary>The associated URL, or an empty string when the entry has none.</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>Free-form notes. May contain line breaks.</summary>
    public string Notes { get; init; } = string.Empty;

    /// <summary>
    /// Slash-separated path of the containing group, relative to the root group and excluding
    /// it — for example <c>servers/production</c>. An empty string places the entry in the
    /// root group. Intermediate groups are created on demand.
    /// </summary>
    public string GroupPath { get; init; } = string.Empty;

    /// <summary>When the entry expires, as its file records it, or null when it never does.</summary>
    /// <remarks>
    /// Read only. KeePassXC sets expiry; <see cref="Vault.AddEntry"/> and <see cref="Vault.UpdateEntry(VaultEntry)"/>
    /// leave the file's value as it was.
    /// </remarks>
    public DateTimeOffset? Expires { get; init; }

    /// <summary>The KDBX UUID as hex, on an entry read from a vault; null on one being written, whose UUID the vault mints.</summary>
    public string? Uuid { get; init; }

    /// <summary>
    /// On a read, its kind by <see cref="ItemKinds"/>' rule; on a create, the kind kept in its custom data and drawn as its icon, or
    /// <see cref="ItemKind.None"/> to keep none. An update leaves the kind as it was.
    /// </summary>
    public ItemKind Kind { get; init; }

    /// <summary>
    /// The entry's full path, as accepted by <see cref="Vault.Find(string)"/> and by
    /// <c>keepassxc-cli show</c>.
    /// </summary>
    public string Path => GroupPath.Length == 0 ? Title : GroupPath + "/" + Title;

    /// <summary>Where it is.</summary>
    /// <returns>Never a value.</returns>
    public override string ToString() => Path;
}

/// <summary>The name taken from an open vault's entry, without any of its values.</summary>
public static class VaultEntryNames
{
    extension(EntryName)
    {
        /// <summary>The name of an entry, as it appears in the vault.</summary>
        /// <param name="entry">The entry to take the name from.</param>
        /// <returns>The entry's group path and title.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
        public static EntryName Of(VaultEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);

            return new EntryName(entry.GroupPath, entry.Title);
        }
    }
}
