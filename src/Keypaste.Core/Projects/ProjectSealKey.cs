namespace Keypaste.Core.Projects;

/// <summary>A project's seal key and its ID.</summary>
/// <param name="Id">The ID a seal line names.</param>
/// <param name="Key">The key's 32 bytes.</param>
public sealed record SealKey(string Id, byte[] Key)
{
    /// <summary>The key's ID only, so a log line or a debugger never shows the key.</summary>
    /// <returns>The ID.</returns>
    public override string ToString() => $"SealKey {{ Id = {Id} }}";
}

/// <summary>What making or rotating a project's seal key did.</summary>
/// <param name="Record">The project's primary record, or null for a project no item is tagged into.</param>
/// <param name="Key">The project's key now, or null with no record.</param>
/// <param name="Changed">Whether the vault changed, a change for the caller to save.</param>
public sealed record SealKeyUpdate(ProjectRecord? Record, SealKey? Key, bool Changed);

/// <summary>
/// Each project's seal key: random bytes in a protected field of its primary record (<see cref="ProjectRecords"/>), with an ID beside
/// it, made the first time something seals one of the project's files.
/// </summary>
/// <remarks>
/// <para>
/// A protected field of the record item, never the database's custom data, which KeePass keeps in the clear in memory and KeePassXC's
/// merge replaces whole. Whoever holds the vault holds the key, so whoever could open the vault, a former teammate included, can seal
/// a file for its projects until the key is rotated (THREATS.md T-75).
/// </para>
/// <para>
/// Rotating writes a new key and ID; every file sealed under the old one then asks to be sealed again. The old key stays in the
/// record's history, which only whoever can open the vault reads.
/// </para>
/// </remarks>
public static class ProjectSealKey
{
    /// <summary>The record's field holding the key, protected, as base64.</summary>
    internal const string KeyField = "keypaste.seal-key";

    /// <summary>The record's field holding the key's ID.</summary>
    internal const string KeyIdField = "keypaste.seal-key-id";

    /// <summary>The key of the project a record names: its primary record's.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="record">The project's primary record.</param>
    /// <returns>The key, or null while the project has none.</returns>
    public static SealKey? Current(Vault vault, ProjectRecord record)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(record);

        return record.Entry is { } entry && vault.ReadProjectSealKey(entry) is { } held ? new SealKey(held.KeyId, held.Key) : null;
    }

    /// <summary>The project's key, making its record and its key when it has none. The caller saves.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <returns>The record and key, and whether the vault changed.</returns>
    public static SealKeyUpdate Ensure(Vault vault, string project)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        var update = ProjectRecords.Ensure(vault, project);

        if (update.Record is null || ProjectRecords.Find(vault, project) is not { } record)
        {
            return new SealKeyUpdate(null, null, update.Changed);
        }

        return Current(vault, record) is { } key
            ? new SealKeyUpdate(record, key, update.Changed)
            : Written(vault, record, previous: null, update.Changed);
    }

    /// <summary>Gives the project a new key and ID in place of its current one, making its record when it has none. The caller saves.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="project">The project.</param>
    /// <returns>The record and new key, and whether the vault changed.</returns>
    public static SealKeyUpdate Rotate(Vault vault, string project)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(project);

        var update = ProjectRecords.Ensure(vault, project);

        return update.Record is null || ProjectRecords.Find(vault, project) is not { } record
            ? new SealKeyUpdate(null, null, update.Changed)
            : Written(vault, record, Current(vault, record), update.Changed);
    }

    private static SealKeyUpdate Written(Vault vault, ProjectRecord record, SealKey? previous, bool changed)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);

        if (previous is not null)
        {
            taken.Add(previous.Id);
        }

        var key = new SealKey(ProjectIds.New(taken), RandomNumberGenerator.GetBytes(EnvSeal.KeyBytes));
        return vault.WriteProjectSealKey(record.Entry!.Value, key.Id, key.Key)
            ? new SealKeyUpdate(record, key, true)
            : new SealKeyUpdate(record, null, changed);
    }
}
