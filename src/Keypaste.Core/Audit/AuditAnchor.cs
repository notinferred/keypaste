using System.Globalization;

namespace Keypaste.Core.Audit;

/// <summary>What the check of a log against the line its vault last saw found.</summary>
public enum AuditAnchorCheck
{
    /// <summary>No anchor was given: the vault keeps none for this log yet.</summary>
    None = 0,

    /// <summary>The line the vault last saw is in the log and verifies, or a compaction this vault's key checked sealed it.</summary>
    Holds = 1,

    /// <summary>The log holds no line at all.</summary>
    Emptied = 2,

    /// <summary>The log ends before the line the vault last saw: its tail is missing.</summary>
    Shortened = 3,

    /// <summary>The line the vault last saw is not in the log, which goes on past it: a line was edited or the log replaced.</summary>
    Gone = 4,

    /// <summary>There is no log file.</summary>
    Missing = 5,

    /// <summary>The line the vault last saw was compacted under another vault's seal, which no key given can check.</summary>
    SealedElsewhere = 6,
}

/// <summary>The log's latest line when the vault was last saved, kept in the vault so a log cut below it is caught.</summary>
/// <param name="Sequence">That line's <c>seq</c>.</param>
/// <param name="Hash">That line's <c>hash</c>.</param>
public sealed record AuditAnchor(long Sequence, string Hash)
{
    /// <summary>The record's group: keypaste's records about the audit log.</summary>
    internal const string Group = ReservedGroups.Audit;

    internal const string Field = ReservedGroups.AuditAnchorField;

    private const string _titlePrefix = "audit-anchor ";

    /// <summary>The anchor the vault keeps for the log in <paramref name="home"/>, or null when it keeps none or cannot be read.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="home">The keypaste home whose log it anchors.</param>
    public static AuditAnchor? Read(Vault? vault, string home)
    {
        ArgumentNullException.ThrowIfNull(home);

        if (vault is null || TitleFor(home, create: false) is not { } title)
        {
            return null;
        }

        try
        {
            return Parse(vault.ReadRecords(Group, Field).FirstOrDefault(record => string.Equals(record.Title, title, StringComparison.Ordinal))?.Value);
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Moves the vault's anchor to the log's latest line, for the vault's next save, only while the log still reaches the
    /// anchor it replaces with its chain intact; after a failed check, only once the person has acknowledged it, and never
    /// over a broken chain. The app's Keep this log and <c>keypaste log verify --accept</c> both acknowledge.
    /// </summary>
    /// <param name="vault">The vault being saved.</param>
    /// <param name="home">The keypaste home whose log it anchors.</param>
    /// <param name="log">The log's path.</param>
    /// <param name="acknowledged">Whether the person kept this log after a failed check.</param>
    /// <param name="wrote">Whether the vault changed.</param>
    /// <returns>Why the anchor was not moved, or <see cref="AuditAnchorCheck.None"/> when nothing is wrong.</returns>
    public static AuditAnchorCheck Write(Vault vault, string home, string log, bool acknowledged, out bool wrote)
    {
        ArgumentNullException.ThrowIfNull(vault);
        wrote = false;
        var previous = Read(vault, home);

        if (!AuditLog.TryReadLatest(log, out var latest))
        {
            return previous is null || acknowledged ? AuditAnchorCheck.None : File.Exists(log) ? AuditAnchorCheck.Emptied : AuditAnchorCheck.Missing;
        }

        if (latest == previous)
        {
            return AuditAnchorCheck.None;
        }

        var report = AuditChainVerifier.Verify(log, null, [], previous);

        if (report.Verdict == AuditChainVerdict.Broken)
        {
            return AuditAnchorCheck.Gone;
        }

        if (AuditText.Fails(report.AnchorCheck) && !acknowledged)
        {
            return report.AnchorCheck;
        }

        if (TitleFor(home, create: true) is not { } title)
        {
            return AuditAnchorCheck.None;
        }

        wrote = vault.WriteRecord(new EntryName(Group, title), IdOf, Field, string.Create(CultureInfo.InvariantCulture, $"{latest.Sequence} {latest.Hash}"));
        return AuditAnchorCheck.None;
    }

    /// <summary>Checks a log against this anchor, from a report made with it.</summary>
    internal static AuditAnchorCheck Check(AuditAnchor? kept, bool found, long sealedThrough, bool sealVerified, int records, long latestSequence) =>
        kept switch
        {
            null => AuditAnchorCheck.None,
            _ when found || (sealVerified && kept.Sequence <= sealedThrough) => AuditAnchorCheck.Holds,
            _ when kept.Sequence <= sealedThrough => AuditAnchorCheck.SealedElsewhere,
            _ when records == 0 => AuditAnchorCheck.Emptied,
            _ when latestSequence < kept.Sequence => AuditAnchorCheck.Shortened,
            _ => AuditAnchorCheck.Gone,
        };

    /// <summary>The record's title for this home's log, named by the home's random identity so two computers sharing one vault keep one anchor each.</summary>
    private static string? TitleFor(string home, bool create)
    {
        var rules = Agents.AgentRulesFile.Shared(home);
        string? id;

        if (create)
        {
            rules.TryEnsureHomeId(out id, out _);
        }
        else
        {
            id = rules.HomeId();
        }

        return id is null
            ? null
            : _titlePrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"keypaste audit anchor 1\n{id}")))[..16];
    }

    /// <summary>The anchor record's UUID: the version 5 UUID of its title in the anchors' own namespace, so copies of the vault merge one record per home.</summary>
    internal static Guid IdOf(string title) => Agents.AcafIds.NameBased(_namespace, title);

    /// <summary>The anchors' namespace: the version 5 UUID of <c>https://keypaste.com/audit-anchor/v1/</c> in RFC 9562's URL namespace.</summary>
    private static readonly Guid _namespace = new("c7f04d34-948a-5441-b1aa-f961cc81cb4f");

    private static AuditAnchor? Parse(string? text)
    {
        var parts = text?.Split(' ');

        return parts is [var sequence, var hash]
            && long.TryParse(sequence, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
            && AuditChain.IsChainValue(hash)
                ? new AuditAnchor(at, hash)
                : null;
    }
}
