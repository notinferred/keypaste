namespace Keypaste.Core;

/// <summary>
/// The versions an edit replaces, taken just before it, to say once it is saved whether the vault still has each: its history limits
/// may drop one at the edit, or when the save merges another program's change of the same item, whose version is kept first.
/// </summary>
public sealed class ReplacedVersions
{
    private readonly byte[] _key;
    private readonly IReadOnlyList<HeldVersion> _versions;

    private ReplacedVersions(byte[] key, IReadOnlyList<HeldVersion> versions)
    {
        _key = key;
        _versions = versions;
    }

    /// <summary>Takes the items as they are now, holding digests under a key of their own and no value.</summary>
    /// <param name="vault">The vault, not yet edited.</param>
    /// <param name="items">The items the edit changes; one that isn't there yet has no version to lose.</param>
    /// <returns>Their versions.</returns>
    /// <exception cref="VaultException">More than one item answers to a name.</exception>
    public static ReplacedVersions Of(Vault vault, params IEnumerable<EntryName> items)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(items);

        var key = RandomNumberGenerator.GetBytes(32);
        return new ReplacedVersions(key, [.. items.Select(item => vault.VersionOf(item, key)).OfType<HeldVersion>()]);
    }

    /// <summary>Whether one of the items is still there and has that version no more, neither as it is nor in its history.</summary>
    /// <param name="vault">The vault the edit was made in, or the merged copy its save put in that one's place.</param>
    /// <returns>True when a version is lost.</returns>
    public bool AreLostFrom(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return _versions.Any(version => vault.Lacks(version, _key));
    }

    /// <summary>Whether every item is still as it was taken.</summary>
    internal bool AreCurrentIn(Vault vault) => _versions.All(version => vault.IsCurrent(version, _key));

    /// <summary>Where the one item's history has the version taken, by <see cref="EntryRevision.Index"/>, or null when it doesn't.</summary>
    internal int? RevisionIn(Vault vault) => _versions is [var version] ? vault.RevisionOf(version, _key) : null;
}

/// <summary>One version of an item: the item's UUID as hex and a keyed digest of what it held.</summary>
/// <param name="Uuid">The item's UUID.</param>
/// <param name="Digest">The digest.</param>
internal sealed record HeldVersion(string Uuid, byte[] Digest);
