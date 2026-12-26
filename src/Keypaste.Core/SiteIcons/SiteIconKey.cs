using Keypaste.Core.Agents;

namespace Keypaste.Core.SiteIcons;

/// <summary>The random key a vault keeps in <see cref="ReservedGroups.Keys"/> for its file of saved website icons, and for nothing else.</summary>
/// <remarks>
/// Kept in the vault rather than made from its password, since a small file under a key made from the password would let a password be
/// tried without the vault's own slow derivation.
/// </remarks>
internal static class SiteIconKey
{
    private const int _length = 32;

    private static readonly EntryName _name = new(ReservedGroups.Keys, ReservedGroups.SiteIconsKey);

    /// <summary>The record's field that holds the key, as base64.</summary>
    internal const string KeyField = "key";

    /// <summary>The vault's key, or null while it is locked or holds none.</summary>
    internal static byte[]? Of(Vault vault)
    {
        try
        {
            return In(vault.ReadRecords(ReservedGroups.Keys, KeyField));
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Puts a random key in a vault that holds none, in the save it is writing.</summary>
    /// <param name="vault">The vault, under its lock.</param>
    internal static void WriteFirst(VaultUpkeep vault)
    {
        if (In(vault.ReadRecords(ReservedGroups.Keys, KeyField)) is null)
        {
            vault.WriteRecord(_name, AcafIds.Agent, KeyField, New());
        }
    }

    /// <summary>Puts another random key in the place of the one a vault holds, for a save the caller makes.</summary>
    /// <param name="vault">The vault, under its lock.</param>
    /// <returns>What puts the old key back under that lock, for a save that failed; null when the vault holds none.</returns>
    internal static Action? Replace(VaultUpkeep vault) =>
        In(vault.ReadRecords(ReservedGroups.Keys, KeyField)) is null ? null : vault.ReplaceRecord(_name, AcafIds.Agent, KeyField, New());

    private static string New() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(_length));

    private static byte[]? In(IEnumerable<ReservedRecord> records)
    {
        var text = records.FirstOrDefault(record => string.Equals(record.Title, _name.Title, StringComparison.Ordinal))?.Value;
        var key = new byte[_length];

        return text is not null && Convert.TryFromBase64String(text, key, out var length) && length == _length ? key : null;
    }
}
