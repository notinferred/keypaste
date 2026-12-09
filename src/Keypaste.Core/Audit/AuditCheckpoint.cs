using System.Globalization;
using Keypaste.Core.Ownership;

namespace Keypaste.Core.Audit;

/// <summary>The key a vault signs the audit lines that concern it with, and the vault it belongs to.</summary>
/// <remarks>1.0.0 signed checkpoints with the same key, kept under its old title so those logs still verify.</remarks>
/// <param name="Key">The 32 random bytes kept in the vault's <see cref="ReservedGroups.Keys"/>.</param>
/// <param name="Vault">The vault, as <see cref="VaultIdentity.Key"/>.</param>
public sealed record AuditCheckpointKey(byte[] Key, string Vault)
{
    /// <summary>The audit key an open vault holds.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="identity">The vault as this home names it.</param>
    /// <returns>The key, or null when the vault holds none or cannot be read.</returns>
    public static AuditCheckpointKey? Read(Vault? vault, VaultIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        return AuditCheckpoint.KeyOf(vault) is { } key ? new AuditCheckpointKey(key, identity.Key) : null;
    }
}

/// <summary>
/// The line 1.0.0's owner wrote every 64 lines and at lock, carrying an HMAC-SHA256 over its own position and <c>prev</c>,
/// so a chain recomputed without the vault's key no longer verifies under it; read so those logs still verify, and the
/// vault's audit key, which each line is now signed with instead (<see cref="AuditLineSignature"/>).
/// </summary>
/// <remarks>
/// The vault and the HMAC sit at a fixed width just before the chain footer, so the verifier reads them from the
/// line's bytes as it reads the chain, without a JSON parser.
/// </remarks>
internal static class AuditCheckpoint
{
    internal const string Method = "checkpoint";

    internal const string KeyTitle = ReservedGroups.AuditCheckpointsKey;

    internal const string KeyField = "key";

    private const int _keyBytes = 32;

    private static ReadOnlySpan<byte> VaultPrefix => ",\"vault\":\""u8;

    private static ReadOnlySpan<byte> MacPrefix => "\",\"checkpoint\":\""u8;

    private static int Width => VaultPrefix.Length + VaultIdentity.KeyLength + MacPrefix.Length + AuditChain.HashHexLength + 1;

    internal static bool Verifies(AuditCheckpointKey key, long sequence, string previous, string mac) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Mac(key, sequence, previous)), Encoding.ASCII.GetBytes(mac));

    internal static bool TryRead(ReadOnlySpan<byte> line, out string vault, out string mac)
    {
        vault = string.Empty;
        mac = string.Empty;

        if (line.Length < Width + AuditChain.ChainFooterBytes)
        {
            return false;
        }

        var field = line[^(Width + AuditChain.ChainFooterBytes)..^AuditChain.ChainFooterBytes];

        if (!field.StartsWith(VaultPrefix) || !field[(VaultPrefix.Length + VaultIdentity.KeyLength)..].StartsWith(MacPrefix) || field[^1] != (byte)'"')
        {
            return false;
        }

        var named = Encoding.ASCII.GetString(field.Slice(VaultPrefix.Length, VaultIdentity.KeyLength));
        var signed = Encoding.ASCII.GetString(field.Slice(VaultPrefix.Length + VaultIdentity.KeyLength + MacPrefix.Length, AuditChain.HashHexLength));

        if (!IsHex(named) || !AuditChain.IsChainValue(signed))
        {
            return false;
        }

        vault = named;
        mac = signed;
        return true;
    }

    internal static byte[]? KeyOf(Vault? vault)
    {
        try
        {
            return KeyIn(vault?.ReadRecords(ReservedGroups.Keys, KeyField));
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>The key the vault's file holds, read only while the open vault holds exactly what its file does.</summary>
    internal static byte[]? SavedKeyOf(Vault vault) =>
        vault.ReadSavedRecords(ReservedGroups.Keys, KeyField, out var records) == SavedRead.Current ? KeyIn(records) : null;

    /// <summary>Writes a new random key into the vault, unless it already holds one; set as <see cref="Vault.BeforeEachSave"/>, a save already being made writes it.</summary>
    internal static bool WriteNewKey(Vault vault) =>
        KeyOf(vault) is null
        && vault.WriteRecord(new EntryName(ReservedGroups.Keys, KeyTitle), Agents.AcafIds.Agent, KeyField, Convert.ToBase64String(RandomNumberGenerator.GetBytes(_keyBytes)));

    private static byte[]? KeyIn(IEnumerable<ReservedRecord>? records)
    {
        var text = records?.FirstOrDefault(record => string.Equals(record.Title, KeyTitle, StringComparison.Ordinal))?.Value;
        var key = new byte[_keyBytes];

        return text is not null && Convert.TryFromBase64String(text, key, out var length) && length == _keyBytes ? key : null;
    }

    private static string Mac(AuditCheckpointKey key, long sequence, string previous) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(
            key.Key,
            Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"keypaste audit checkpoint 1\n{key.Vault}\n{sequence}\n{previous}"))));

    private static bool IsHex(string text) => text.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}
