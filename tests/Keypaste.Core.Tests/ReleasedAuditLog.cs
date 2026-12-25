using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Audit;

namespace Keypaste.Core.Tests;

/// <summary>Writes audit lines as keypaste 1.0.0 wrote them: no actor and no signature field, and a checkpoint signed with the vault's key.</summary>
/// <remarks>The checkpoint's MAC is computed here from 1.0.0's format rather than by keypaste, so the fixture pins what 1.0.0 wrote.</remarks>
internal static class ReleasedAuditLog
{
    private static string Timestamp => "2026-11-20T10:00:00.000Z";

    /// <summary>Appends the records to the log at <paramref name="path"/>, chained onto what it holds.</summary>
    internal static void Append(string path, params AuditRecord[] records)
    {
        foreach (var record in records)
        {
            Write(path, (_, _) => record);
        }
    }

    /// <summary>Appends a 1.0.0 checkpoint signed with <paramref name="key"/>, which signs every 1.0.0 line before it.</summary>
    internal static void Checkpoint(string path, AuditCheckpointKey key) =>
        Write(path, (sequence, previous) => new AuditRecord
        {
            Tool = "checkpoint",
            Client = AuditClient.UnnamedAgent,
            Decision = AuditDecision.Denied,
            Method = AuditMethod.Checkpoint,
            Reason = "the vault's owner signed the log up to here",
            Session = "session-one",
            Vault = key.Vault,
            Checkpoint = Convert.ToHexStringLower(HMACSHA256.HashData(
                key.Key,
                Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"keypaste audit checkpoint 1\n{key.Vault}\n{sequence}\n{previous}")))),
        });

    private static void Write(string path, Func<long, string, AuditRecord> recordAt)
    {
        var (sequence, previous) = AuditLog.TryReadLatest(path, out var latest) ? (latest.Sequence + 1, latest.Hash) : (1L, AuditChain.Genesis);
        var composed = Encoding.UTF8.GetString(AuditLog.Compose(recordAt(sequence, previous), null, Timestamp, sequence, previous, withReasonExcerpt: true, out _));
        var actor = composed.IndexOf(",\"actor\":", StringComparison.Ordinal);
        var body = composed[..actor] + composed[composed.IndexOf(",\"client\":", StringComparison.Ordinal)..composed.IndexOf(",\"sig\":", StringComparison.Ordinal)];
        var committed = $"{body},\"prev\":\"{previous}\"";
        File.AppendAllText(path, $"{committed},\"hash\":\"{AuditChain.HashOf(Encoding.UTF8.GetBytes(committed))}\"}}\n");
    }
}
