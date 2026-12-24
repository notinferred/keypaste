namespace Keypaste.Core.Ownership;

/// <summary>
/// What a stage's values were when a shell loaded them, as a keyed digest, so the owner can say at a later prompt that they changed
/// without keeping them or sending anything about them.
/// </summary>
/// <remarks>
/// The key is random and lives in this process alone. The set is read again as of the moment of the load, so a one-time code that only
/// moved on, or an item that only expired, is not a change.
/// </remarks>
internal sealed class LoadedValues
{
    private static readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    private readonly Moment _at;
    private readonly string _digest;

    private LoadedValues(Moment at, string digest)
    {
        _at = at;
        _digest = digest;
    }

    /// <summary>Reads a set's values as of now, or null when it cannot be released.</summary>
    /// <param name="read">Resolves the set against a clock.</param>
    /// <param name="clock">What the time is.</param>
    /// <returns>The values' digest.</returns>
    internal static LoadedValues? Of(Func<TimeProvider, EnvResolved?> read, TimeProvider clock)
    {
        var at = new Moment(clock.GetUtcNow());
        return DigestOf(read(at)) is { } digest ? new LoadedValues(at, digest) : null;
    }

    /// <summary>Whether the set now gives other names or values; false while it cannot be released, which its next load says.</summary>
    /// <param name="read">Resolves the set against a clock.</param>
    /// <returns><see langword="true"/> when loading it again would change the shell.</returns>
    internal bool ChangedFrom(Func<TimeProvider, EnvResolved?> read) =>
        DigestOf(read(_at)) is { } digest && !string.Equals(digest, _digest, StringComparison.Ordinal);

    private static string? DigestOf(EnvResolved? set)
    {
        if (set is not { Outcome: EnvOutcome.Resolved })
        {
            return null;
        }

        using var hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _key);

        foreach (var variable in set.Variables)
        {
            // Lengths first, so no two sets run together into the same bytes.
            hash.AppendData(BitConverter.GetBytes(variable.Key.Length));
            hash.AppendData(Encoding.UTF8.GetBytes(variable.Key));

            // The hook never loads a file, so only its name is part of what a shell holds.
            var value = variable.IsFile ? [] : Encoding.UTF8.GetBytes(variable.Value);
            hash.AppendData(BitConverter.GetBytes(value.Length));
            hash.AppendData(value);
            CryptographicOperations.ZeroMemory(value);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private sealed class Moment(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at;
    }
}
