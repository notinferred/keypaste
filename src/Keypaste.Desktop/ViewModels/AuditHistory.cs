using Keypaste.Core.Audit;

namespace Keypaste.Desktop.ViewModels;

/// <summary>What one read of the audit log found.</summary>
internal enum AuditReadKind
{
    /// <summary>Nothing is at the path.</summary>
    Missing,

    /// <summary>The file could not be read at all; <see cref="AuditHistory.Error"/> says why.</summary>
    Unreadable,

    /// <summary>The file was read but its chain could not be checked, so nothing from it is shown.</summary>
    Unchecked,

    /// <summary>Read and checked, and the chain holds.</summary>
    Intact,

    /// <summary>Read and checked, and the chain is broken; the rows are still shown.</summary>
    Broken,
}

/// <summary>
/// The audit log read and checked the way <c>keypaste log</c> does it, for every screen that shows it.
/// </summary>
/// <remarks>
/// The reader and the verifier are two passes over the same file on purpose: the verifier works on
/// bytes and the reader on JSON, so a parser difference can drop a row from a table but can never
/// change a verdict. Each screen says what a kind means in its own words.
/// </remarks>
internal sealed record AuditHistory(AuditReadKind Kind, string Error)
{
    /// <summary>The records the table holds, in file order, as the core's reader parsed and sanitized them.</summary>
    internal IReadOnlyList<AuditEntry> Entries { get; init; } = [];

    /// <summary>How many records the whole file holds.</summary>
    internal int Total { get; init; }

    /// <summary>How many lines of the file were not records this version understands.</summary>
    internal int Unreadable { get; init; }

    /// <summary>The physical line numbers the hash chain does not vouch for.</summary>
    internal IReadOnlySet<int> Unverified { get; init; } = new HashSet<int>();

    /// <summary>The physical line numbers of the records no key given vouches for: unsigned, or 1.0.0's after its last signed checkpoint.</summary>
    internal IReadOnlySet<int> Unsigned { get; init; } = new HashSet<int>();

    /// <summary>The physical line numbers of unsigned records written after keypaste stopped without locking the vault.</summary>
    internal IReadOnlySet<int> AfterUncleanStop { get; init; } = new HashSet<int>();

    /// <summary>The physical line numbers where the chain breaks: changed, inserted or written by something else.</summary>
    internal IReadOnlySet<int> Edited { get; init; } = new HashSet<int>();

    /// <summary>What the chain check found, for a screen that states the verdict in its own layout.</summary>
    internal AuditChainReport? Report { get; init; }

    /// <summary>What the check against the line the unlocked vault last saw found.</summary>
    internal AuditAnchorCheck Anchor { get; init; }

    /// <summary>Reads the log at <paramref name="path"/>.</summary>
    /// <param name="path">The log.</param>
    /// <param name="key">The unlocked vault's audit key, to check the lines and checkpoints naming it, or null.</param>
    /// <param name="kept">The line the vault last saw, as its anchor said when it was unlocked, or null.</param>
    internal static AuditHistory Read(string path, AuditCheckpointKey? key = null, AuditAnchor? kept = null)
    {
        if (!Path.Exists(path))
        {
            return new AuditHistory(AuditReadKind.Missing, string.Empty) { Anchor = kept is null ? AuditAnchorCheck.None : AuditAnchorCheck.Missing };
        }

        if (!AuditReader.TryRead(path, out var entries, out var unreadable, out var error))
        {
            return new AuditHistory(AuditReadKind.Unreadable, error);
        }

        var report = AuditChainVerifier.Verify(path, null, key is null ? [] : [key], kept);

        // A table drawn from a file nothing checked must not be handed over as though something had.
        if (report.Verdict == AuditChainVerdict.Unreadable)
        {
            return new AuditHistory(AuditReadKind.Unchecked, report.Error);
        }

        var kind = report.Verdict == AuditChainVerdict.Broken ? AuditReadKind.Broken : AuditReadKind.Intact;

        return new AuditHistory(kind, string.Empty)
        {
            Entries = entries,
            Total = entries.Count,
            Unreadable = unreadable,
            Unverified = report.Unverified,
            Edited = report.Findings.Where(finding => finding.IsBreak).Select(finding => finding.Line).ToHashSet(),
            Unsigned = report.UnsignedLines,
            AfterUncleanStop = report.AfterUncleanStop,
            Anchor = report.AnchorCheck,
            Report = report,
        };
    }
}
