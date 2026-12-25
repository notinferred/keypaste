using System.Globalization;
using Keypaste.Core.Audit;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>
/// The hash chain's verdict as the Activity screen states it: a verdict line and at most one sentence, the latest hash, and
/// behind Learn more the breaks, what the signatures and the vault's anchor say, and what the check does and does not prove.
/// </summary>
/// <remarks>
/// It reads the same <see cref="AuditChainReport"/> that <see cref="AuditText.Verdict"/> renders for
/// <c>keypaste log verify --checkpoints</c>, checked under the unlocked vault's audit key, so a forged line or checkpoint is
/// one of its breaks, and against the line the vault saw at its last save, so a missing tail is its warning. That rendering is hard-wrapped for a terminal and points at the command's flags, so the window states
/// the report in its own sentences; the one sentence per fault and the checkpoints' sentences are still the core's.
/// </remarks>
internal sealed class ChainVerdict
{
    private ChainVerdict(AuditChainReport report) => Path = report.Path;

    /// <summary>How the status line is marked: ok when the chain holds, danger when it breaks, muted when it is empty.</summary>
    internal LogTone Tone { get; private init; }

    internal bool IsOk => Tone == LogTone.Ok;

    internal bool IsDanger => Tone == LogTone.Danger;

    internal string Headline { get; private init; } = string.Empty;

    /// <summary>Where the first edit is and what still holds, or empty when the log holds no edit.</summary>
    internal string Sentence { get; private init; } = string.Empty;

    internal bool HasSentence => Sentence.Length > 0;

    /// <summary>The local time of day the first edited record states, for the screen's status line, or null.</summary>
    internal string? EditedAt { get; private init; }

    /// <summary>The latest record's hash, or empty when there is none worth keeping.</summary>
    internal string Hash { get; private init; } = string.Empty;

    internal bool HasHash => Hash.Length > 0;

    /// <summary>One line per break, in file order.</summary>
    internal IReadOnlyList<string> Breaks { get; private init; } = [];

    internal bool HasBreaks => Breaks.Count > 0;

    /// <summary>What the verdict means and what the check can't prove, one unwrapped paragraph each, behind Learn more.</summary>
    internal IReadOnlyList<string> Paragraphs { get; private init; } = [];

    /// <summary>The file that was checked.</summary>
    internal string Path { get; }

    /// <param name="report">What the verifier found.</param>
    /// <param name="zone">The zone the table's TIME column is in, so a break names the time the row shows.</param>
    /// <param name="today">Today in that zone, so a break in an earlier year names its year, as the log's rows do.</param>
    internal static ChainVerdict From(AuditChainReport report, TimeZoneInfo zone, DateTime today)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(zone);

        return report.Verdict switch
        {
            AuditChainVerdict.Broken => Broken(report, zone, today),
            _ when AuditText.Fails(report.AnchorCheck) => Cut(report),
            _ when report.Records == 0 => new ChainVerdict(report)
            {
                Tone = LogTone.Muted,
                Headline = Strings.ActivityCheckedNoRecordsYet,
                Paragraphs = [.. Forgiven(report)],
            },
            _ => new ChainVerdict(report)
            {
                Tone = LogTone.Ok,
                Headline = $"Activity checked: no edits found in {UseText.Records(report.Records)}",
                Hash = report.LatestHash,
                Paragraphs =
                [
                    .. Forgiven(report),
                    "This catches careless edits: a record changed, removed, inserted, or written by something else. A row it cannot check at all is marked rather than vouched for.",
                    Signatures(report),
                    .. Compacted(report),
                    .. KeptSentence(report),
                    report.SignedRecords is null
                        ? "It cannot catch a rewrite that recomputed the chain, because no signature was checked, or records deleted from the end, because nothing follows them. Unlock the vault to check both."
                        : "Everything up to the vault's last save is protected: an edit, removal, reordering, signature taken off or cut before it is caught. Records written since can be rewritten or cut by anyone who can write the file, and whoever holds the unlocked vault can sign anything.",
                ],
            },
        };
    }

    private static ChainVerdict Broken(AuditChainReport report, TimeZoneInfo zone, DateTime today)
    {
        var breaks = report.Findings.Where(finding => finding.IsBreak).ToList();
        var first = breaks.FirstOrDefault();
        var at = first is null ? null : Local(first.Timestamp, zone);

        return new ChainVerdict(report)
        {
            Tone = LogTone.Danger,
            // A chain found broken with no record marked as the break still had one edited.
            Headline = UseText.RecordsWereEdited(Math.Max(1, breaks.Count)),
            Sentence = at is { } when
                ? $"The record at {Day(when, today)} {Globalization.PersonTime.ClockWithSeconds(when)} doesn't match what keypaste wrote. The records before it are intact."
                : Strings.ARecordDoesntMatch,
            // As the activity log's rows say it: the day and the minute, "15 Dec 09:02", with the year when it isn't this one.
            EditedAt = at is { } edited
                ? $"{Day(edited, today)} {Globalization.PersonTime.Clock(edited)}"
                : null,
            Breaks = [.. breaks.Select(finding => Break(finding, zone))],
            Paragraphs =
            [
                "Every record before the first break is still intact and verified. This file is not the file keypaste wrote.",
                Signatures(report),
                .. Compacted(report),
                .. KeptSentence(report),
                "Treat the rows from the first break on as unproven. If you kept a hash from an earlier check, run keypaste log verify --expect with it on the command line to see whether that record is still in the file.",
                .. Forgiven(report),
            ],
        };
    }

    /// <summary>A log whose records verify but that no longer reaches the line the vault saw at its last save.</summary>
    private static ChainVerdict Cut(AuditChainReport report) =>
        new(report)
        {
            Tone = LogTone.Danger,
            Headline = "Activity checked: records are missing",
            Sentence = AuditText.Kept(report),
            Hash = report.LatestHash,
            Paragraphs =
            [
                "The records still in the file verify, but the log no longer reaches the record this vault saw when it was last saved. Treat what happened since then as unknown.",
                "If you archived the log or started a new one yourself, this is expected; the vault's next save keeps this log's latest record instead.",
                Signatures(report),
                .. Compacted(report),
                .. Forgiven(report),
            ],
        };

    /// <summary>A record's day as the log's rows say it, with the year when it isn't this one.</summary>
    private static string Day(DateTimeOffset at, DateTime today) =>
        at.Year == today.Year ? Globalization.PersonTime.DayMonth(at.DateTime) : Globalization.PersonTime.DayMonthYear(at);

    private static string Break(AuditChainFinding finding, TimeZoneInfo zone)
    {
        var fault = AuditText.Describe(finding.Fault);

        if (finding.Timestamp.Length == 0)
        {
            return Invariant($"Line {finding.Line}: {fault}");
        }

        var when = Local(finding.Timestamp, zone)?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? finding.Timestamp;

        return Invariant($"Line {finding.Line} · seq {finding.Sequence} · {when} · {fault}");
    }

    private static DateTimeOffset? Local(string timestamp, TimeZoneInfo zone) =>
        DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? TimeZoneInfo.ConvertTime(at, zone) : null;

    /// <summary>What the signatures say under this vault's key, or that none was checked because the vault holds no key yet.</summary>
    private static string Signatures(AuditChainReport report) =>
        report.SignedRecords is null
            ? "This vault holds no audit key yet, so no signature was checked, its records stay unsigned and the log is not compacted until a save gives it one."
            : string.Join(' ', AuditText.CheckedSignatures(report));

    private static IEnumerable<string> KeptSentence(AuditChainReport report)
    {
        if (AuditText.Kept(report) is { Length: > 0 } sentence)
        {
            yield return sentence;
        }
    }

    private static IEnumerable<string> Compacted(AuditChainReport report)
    {
        if (AuditText.Compacted(report) is { Length: > 0 } sentence)
        {
            yield return sentence;
        }
    }

    private static IEnumerable<string> Forgiven(AuditChainReport report)
    {
        if (report.Newer > 0)
        {
            yield return UseText.NewerRecordWarning(report.Newer);
        }

        if (report.Unfinished)
        {
            yield return "The file's last line was never finished. That is what an interrupted write looks like, a crash or a server appending during the check, not tampering.";
        }

        if (report.Rewritten)
        {
            yield return "The file's bytes are not the bytes keypaste wrote: its line endings or its opening bytes have changed. Something copied or re-saved this file.";
        }

        foreach (var finding in report.Findings)
        {
            switch (finding.Fault)
            {
                case AuditChainFault.SequenceGap:
                    yield return Invariant($"Line {finding.Line}: its position number does not follow the record before it.");
                    break;

                case AuditChainFault.Torn:
                    yield return Invariant($"Line {finding.Line}: a record that stops partway. An interrupted write, not an edit.");
                    break;

                default:
                    break;
            }
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
