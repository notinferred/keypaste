using Keypaste.Core.Ownership;

namespace Keypaste.Core.Audit;

/// <summary>What a line says about its own signature.</summary>
internal enum AuditLineSigning
{
    /// <summary>The line carries no signature field: 1.0.0 wrote it, and only its checkpoints sign it.</summary>
    Legacy = 0,

    /// <summary>The line says it is unsigned: no unlocked vault it concerns wrote it.</summary>
    Unsigned = 1,

    /// <summary>The line carries an HMAC from the audit key of the vault it names.</summary>
    Signed = 2,
}

/// <summary>
/// The signature each line written while its vault is unlocked carries: an HMAC-SHA256, under the vault's audit key, over
/// the line's own bytes and its <c>prev</c>, so a line edited, inserted, removed or reordered fails at its place even when
/// the chain was recomputed.
/// </summary>
/// <remarks>
/// The field sits at a fixed width just before the chain footer, <c>,"sig":"&lt;vault&gt;.&lt;mac&gt;"</c> or
/// <c>,"sig":"unsigned"</c>, so the verifier reads it from the line's bytes without a JSON parser. The MAC covers every
/// byte before the field and the line's <c>prev</c>, so changing the link breaks the line whose link it is.
/// </remarks>
internal static class AuditLineSignature
{
    internal const string UnsignedValue = "unsigned";

    /// <summary>The tool of the signed line an owner writes when it starts signing for its unlocked vault.</summary>
    internal const string UnlockedTool = "audit_unlocked";

    /// <summary>The tool of the signed line an owner writes when its vault locks and it stops signing.</summary>
    internal const string LockedTool = "audit_locked";

    private static ReadOnlySpan<byte> Prefix => ",\"sig\":\""u8;

    private static int SignedWidth => Prefix.Length + VaultIdentity.KeyLength + 1 + AuditChain.HashHexLength + 1;

    private static int UnsignedWidth => Prefix.Length + UnsignedValue.Length + 1;

    /// <summary>The field's value for a line whose bytes before the field are <paramref name="body"/>.</summary>
    /// <param name="key">The audit key of the vault the line concerns, or null for a line no unlocked vault signs.</param>
    /// <param name="body">The line's bytes before the field.</param>
    /// <param name="previous">The <c>prev</c> the line will carry.</param>
    internal static string Value(AuditCheckpointKey? key, ReadOnlySpan<byte> body, string previous) =>
        key is null ? UnsignedValue : $"{key.Vault}.{Mac(key, body, previous)}";

    /// <summary>Reads the field from a chained line.</summary>
    /// <param name="line">A line <see cref="AuditChain.Inspect"/> called chained.</param>
    /// <param name="vault">The vault a signed line names, otherwise empty.</param>
    /// <param name="mac">The MAC a signed line carries, otherwise empty.</param>
    /// <param name="width">The field's width in bytes, or 0 for a line without one.</param>
    internal static AuditLineSigning Read(ReadOnlySpan<byte> line, out string vault, out string mac, out int width)
    {
        vault = string.Empty;
        mac = string.Empty;
        width = 0;

        if (line.Length <= AuditChain.ChainFooterBytes)
        {
            return AuditLineSigning.Legacy;
        }

        var before = line[..^AuditChain.ChainFooterBytes];

        if (before.Length >= UnsignedWidth && before[^UnsignedWidth..].StartsWith(Prefix)
            && before[^(UnsignedWidth - Prefix.Length)..].SequenceEqual(Encoding.ASCII.GetBytes(UnsignedValue + "\"")))
        {
            width = UnsignedWidth;
            return AuditLineSigning.Unsigned;
        }

        if (before.Length < SignedWidth || !before[^SignedWidth..].StartsWith(Prefix) || before[^1] != (byte)'"')
        {
            return AuditLineSigning.Legacy;
        }

        var value = before[^(SignedWidth - Prefix.Length)..^1];

        if (value[VaultIdentity.KeyLength] != (byte)'.')
        {
            return AuditLineSigning.Legacy;
        }

        var named = Encoding.ASCII.GetString(value[..VaultIdentity.KeyLength]);
        var signed = Encoding.ASCII.GetString(value[(VaultIdentity.KeyLength + 1)..]);

        if (!named.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f') || !AuditChain.IsChainValue(signed))
        {
            return AuditLineSigning.Legacy;
        }

        vault = named;
        mac = signed;
        width = SignedWidth;
        return AuditLineSigning.Signed;
    }

    /// <summary>The marker an owner writes, signed, when it starts or stops signing for its vault.</summary>
    internal static AuditRecord Marker(string tool, string vault, string session) => new()
    {
        Tool = tool,
        Client = AuditClient.Unknown,
        Decision = AuditDecision.Granted,
        Method = AuditMethod.Checkpoint,
        Reason = string.Equals(tool, UnlockedTool, StringComparison.Ordinal)
            ? "the vault was unlocked: its owner signs each line about it until it locks"
            : "the vault was locked: a line about it written from here on is unsigned",
        Session = session,
        Vault = vault,
    };

    /// <summary>The line's top-level <c>tool</c> and <c>vault</c>, read from a line whose hash verified, or nulls when it holds none.</summary>
    /// <remarks>A line keypaste wrote is valid JSON; only its top level is read, so no nested object can stand in for either.</remarks>
    internal static (string? Tool, string? Vault) Named(ReadOnlySpan<byte> line)
    {
        string? tool = null;
        string? vault = null;

        try
        {
            var reader = new System.Text.Json.Utf8JsonReader(line);

            while (reader.Read())
            {
                if (reader.TokenType != System.Text.Json.JsonTokenType.PropertyName || reader.CurrentDepth != 1)
                {
                    continue;
                }

                var name = reader.GetString();
                reader.Read();

                if (reader.TokenType == System.Text.Json.JsonTokenType.String && name is "tool" or "vault")
                {
                    if (name == "tool")
                    {
                        tool = reader.GetString();
                    }
                    else
                    {
                        vault = reader.GetString();
                    }
                }
                else
                {
                    reader.Skip();
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
            return (null, null);
        }

        return (tool, vault);
    }

    /// <summary>Whether the vault's key signed a line, given the width <see cref="Read"/> found and the line's <c>prev</c>.</summary>
    internal static bool Verifies(AuditCheckpointKey key, ReadOnlySpan<byte> line, int width, string previous, string mac) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Mac(key, line[..^(AuditChain.ChainFooterBytes + width)], previous)),
            Encoding.ASCII.GetBytes(mac));

    private static string Mac(AuditCheckpointKey key, ReadOnlySpan<byte> body, string previous)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key.Key);
        hmac.AppendData(Encoding.UTF8.GetBytes($"keypaste audit line 1\n{key.Vault}\n{previous}\n"));
        hmac.AppendData(body);
        return Convert.ToHexStringLower(hmac.GetHashAndReset());
    }
}
