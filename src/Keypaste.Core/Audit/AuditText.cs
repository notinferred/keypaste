using System.Globalization;
using Keypaste.Core.AuditRecords;

namespace Keypaste.Core.Audit;

/// <summary>
/// Says what the audit log holds, and what the chain says about it, in words a person can act on.
/// </summary>
/// <remarks>
/// <para>
/// It lives in the core because <c>keypaste log</c> and the GUI's activity feed must say the same
/// thing about the same file, and the one-core rule in docs/ARCHITECTURE.md does not allow that sentence to be written twice.
/// </para>
/// <para>
/// <b>ASCII only, and no colour.</b> The output survives every terminal, code page and CI log, and
/// the text arriving here has already been sanitized by <see cref="AuditReader"/> — which matters,
/// because a column of this table is filled in by whoever wrote the entry name.
/// </para>
/// <para>
/// <b>A filtered view never looks like the whole log.</b> Every rendering states which filters were
/// applied and how many records they hid. A table that silently shows twelve of four hundred records
/// is a table that can be made to prove anything.
/// </para>
/// </remarks>
public static class AuditText
{
    /// <summary>
    /// The column headings, and what an absent value is shown as.
    /// </summary>
    /// <remarks>
    /// <c>internal</c> rather than <c>private</c> because the naming rule in <c>.editorconfig</c>
    /// applies <c>_camelCase</c> to every private field, constants included, and this repository has
    /// no <c>private const</c> anywhere.
    /// </remarks>
    internal const string TimeHeader = "time (UTC)";

    /// <inheritdoc cref="TimeHeader"/>
    internal const string ClientHeader = "who";

    /// <inheritdoc cref="TimeHeader"/>
    internal const string EntryHeader = "item";

    /// <inheritdoc cref="TimeHeader"/>
    internal const string DecisionHeader = "decision";

    /// <inheritdoc cref="TimeHeader"/>
    internal const string MethodHeader = "method";

    /// <inheritdoc cref="TimeHeader"/>
    internal const string Blank = "-";

    /// <summary>The mark put beside a release served under a reason nobody read.</summary>
    public const string UnreadMark = "(!)";

    /// <summary>The mark put in front of a row the hash chain does not vouch for.</summary>
    /// <remarks>
    /// A gutter rather than a suffix, because it is a statement about the row rather than about any
    /// column of it — and because a reader scanning for it should not have to reach the end of a
    /// line to find out whether the line can be believed.
    /// </remarks>
    public const string UnverifiedMark = "?";

    /// <summary>Renders records as a table.</summary>
    /// <param name="entries">The records to show, in file order.</param>
    /// <param name="unverified">
    /// The physical line numbers the chain does not vouch for — <see cref="AuditChainReport.Unverified"/>.
    /// </param>
    /// <returns>The lines, without trailing newlines.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is null.</exception>
    /// <remarks>
    /// <b>Marking the unverified rows is not decoration.</b> A line the chain cannot check — one
    /// from a newer schema, one somebody inserted — parses as a record and renders
    /// as a record, so an unmarked table is a place where something that never happened can be made
    /// to look exactly like something that did. The chain's answer is per record, and so is this.
    /// </remarks>
    public static IReadOnlyList<string> Table(
        IReadOnlyList<AuditEntry> entries,
        IReadOnlySet<int>? unverified = null)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
        {
            return [];
        }

        var doubted = unverified is { Count: > 0 };
        var rows = new List<string[]>(entries.Count + 1);
        rows.Add([" ", TimeHeader, ClientHeader, EntryHeader, DecisionHeader, MethodHeader]);

        foreach (var entry in entries)
        {
            rows.Add(
            [
                doubted && unverified!.Contains(entry.Line) ? UnverifiedMark : " ",
                When(entry),
                Who(entry),
                Or(What(entry)),
                Or(entry.Decision),
                entry.ReasonUnread ? $"{Or(entry.Method)} {UnreadMark}" : Or(entry.Method),
            ]);
        }

        // Widths come from the data. Nothing is truncated: an audit table whose entry column has
        // been cut short is a table that cannot answer the question it exists to answer, and the
        // writer already caps every field it records.
        var widths = new int[rows[0].Length];
        foreach (var row in rows)
        {
            for (var i = 0; i < row.Length; i++)
            {
                widths[i] = Math.Max(widths[i], row[i].Length);
            }
        }

        var lines = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            var built = new StringBuilder();

            for (var i = 0; i < row.Length; i++)
            {
                // The gutter is one character wide and takes a single space, so the table does not
                // shift when nothing is marked.
                var gap = i == 0 ? 1 : 2;
                built.Append(i == row.Length - 1 ? row[i] : row[i].PadRight(widths[i] + gap));
            }

            lines.Add(built.ToString().TrimEnd());
        }

        return lines;
    }

    // An agent is marked whatever it calls itself, so none reads as the person or as one of keypaste's own programs.
    private static string Who(AuditEntry entry) => entry.Actor switch
    {
        AuditActor.Agent => $"{Or(entry.Client)} (agent)",
        AuditActor.Person => "you",
        AuditActor.Keypaste => entry.Client.Length > 0 ? entry.Client : "keypaste",
        _ => Or(entry.Client),
    };

    // A rule's change names its agent as that agent is recorded, so the row matches the agent's own rows and what --agent finds.
    private static string What(AuditEntry entry) =>
        Folded(entry) is { Length: > 0 } folded ? folded
        : RulesChange(entry, entry.Agent) is { Length: > 0 } change ? (entry.Entry.Length > 0 ? $"{change}, {entry.Entry}" : change)
        : Place(entry);

    /// <summary>What a line did to an agent's rules or standing answers, in words, for the CLI and the app alike.</summary>
    /// <param name="entry">A line of the log.</param>
    /// <param name="agent">The agent the line changed, as the reader names it, or empty when it names none.</param>
    /// <returns><c>Changed settings for claude-code</c> and the like, or empty for a line that changed none.</returns>
    public static string RulesChange(AuditEntry entry, string agent)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(agent);

        if (!string.Equals(entry.Tool, AuditTools.AccessChange, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        if (agent.Length > 0 && entry.Actor == AuditActor.Person && WhichProgram(entry.Reason, agent) is { } said)
        {
            return said;
        }

        var change = string.Equals(entry.Method, AuditLog.Wire(AuditMethod.UntilLockedEnded), StringComparison.Ordinal) ? "Always allow ended"
            : entry.Granted ? "Changed settings"
            : "Asked to change settings";
        return agent.Length > 0 ? $"{change} for {agent}" : change;
    }

    // What the person said of which program an agent's settings are for, or null for a line about anything else.
    private static string? WhichProgram(string reason, string agent) =>
        reason.StartsWith(RequestRecords.IsStillTheirs, StringComparison.Ordinal) ? $"Said {agent} is still your tool"
        : reason.StartsWith(RequestRecords.IsNotTheirs, StringComparison.Ordinal) ? $"Said {agent} isn't your tool"
        : reason == RequestRecords.IsAnyProgram ? $"Let any program using the name {agent} get what you set"
        : reason == RequestRecords.IsNotAnyProgram ? $"Stopped any program using the name {agent} getting what you set"
        : null;

    /// <summary>What a summary or removal line stands for, in words, for the CLI and the app alike.</summary>
    /// <param name="entry">A line of the log.</param>
    /// <returns>The lookups a summary folds or the days a removal removed, or empty for any other line.</returns>
    public static string Folded(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.Summary is { } summary)
        {
            int Of(string tool) => summary.Counts.Where(count => string.Equals(count.Tool, tool, StringComparison.Ordinal)).Sum(count => count.Count);
            var refused = summary.Counts.Where(count => count.Decision == AuditDecision.Denied).Sum(count => count.Count);
            var parts = new List<string>();

            if (Of(AuditTools.List) is > 0 and var listings)
            {
                parts.Add(Count(listings, "listing"));
            }

            if (Of(AuditTools.Find) is > 0 and var searches)
            {
                parts.Add(Count(searches, "search"));
            }

            if (refused > 0)
            {
                parts.Add(Invariant($"{refused} refused"));
            }

            // A browser's day has one kind of lookup, a page's logins listed, so only its refusals need naming.
            var day = $"{Count(entry.Requests, "lookup")} on {summary.Day}";
            return parts.Count == 0 ? day : $"{day}: {string.Join(", ", parts)}";
        }

        return entry.Removal is { } removal
            ? $"{Count(removal.Count, "request")} from {removal.From} to {removal.To} removed"
            : string.Empty;
    }

    /// <summary>States what a table is and is not showing.</summary>
    /// <param name="path">The log the records came from.</param>
    /// <param name="shown">How many records the table holds.</param>
    /// <param name="total">How many records the file holds.</param>
    /// <param name="filters">The filters that were applied, already in words.</param>
    /// <returns>The lines, without trailing newlines.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> or <paramref name="filters"/> is null.</exception>
    public static string Heading(string path, int shown, int total, IReadOnlyList<string> filters)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(filters);

        return filters.Count == 0
            ? $"{Count(total, "record")} in {path}"
            : Invariant($"{Count(shown, "record")} of {total} in {path}, {string.Join(", ", filters)}");
    }

    /// <summary>Explains anything in a table that is not self-evident.</summary>
    /// <param name="entries">The records the table holds.</param>
    /// <param name="unreadable">How many lines of the file were not records this version understands.</param>
    /// <param name="unverified">The physical line numbers the chain does not vouch for.</param>
    /// <returns>The lines, without trailing newlines. Empty when there is nothing to explain.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is null.</exception>
    public static IReadOnlyList<string> Notes(
        IReadOnlyList<AuditEntry> entries,
        int unreadable,
        IReadOnlySet<int>? unverified = null)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var lines = new List<string>();

        if (unverified is { Count: > 0 } && entries.Any(e => unverified.Contains(e.Line)))
        {
            lines.Add($"{UnverifiedMark}  the hash chain does not vouch for this row. Run 'keypaste log verify'.");
        }

        // THREATS.md T-12. A person approved one request and a later one was released without asking
        // under different words; the second reason was never in front of anybody. It is worth
        // a mark precisely because nothing else about such a line looks unusual.
        if (entries.Any(e => e.ReasonUnread))
        {
            lines.Add($"{UnreadMark} served from an earlier approval, under a reason you never saw.");
        }

        if (unreadable > 0)
        {
            lines.Add($"{Count(unreadable, "line")} could not be read as a record. Run 'keypaste log verify'.");
        }

        return lines;
    }

    /// <summary>Says what the chain says about a whole file.</summary>
    /// <param name="report">What the verifier found.</param>
    /// <returns>The lines, without trailing newlines.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="report"/> is null.</exception>
    public static IReadOnlyList<string> Verdict(AuditChainReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var lines = new List<string>();

        switch (report.Verdict)
        {
            case AuditChainVerdict.Unreadable:
                lines.Add($"{report.Path} could not be read: {report.Error}");
                return lines;

            case AuditChainVerdict.Empty:
                lines.Add($"{report.Path} holds no records. There is nothing to verify.");
                return lines;

            case AuditChainVerdict.Broken:
                lines.Add($"THE CHAIN IS BROKEN in {report.Path}.");
                lines.Add(string.Empty);
                lines.AddRange(Breaks(report));
                lines.Add(string.Empty);
                lines.Add("Every record before the first break is still intact and still verified.");
                lines.Add("What this means is that the file is not the file keypaste wrote.");
                AddSignatures(lines, report);
                AddCompaction(lines, report);

                // Said on a broken file too. The observations below are precisely the ones that
                // explain which rows of `keypaste log` cannot be believed, and withholding them
                // from the one person who is already looking for a problem would be backwards.
                AddForgiven(lines, report);
                AddAnchor(lines, report);
                AddKept(lines, report);
                return lines;

            default:
                lines.Add($"{Count(report.Records, "record")} verified in {report.Path}.");

                if (report.Records > 0)
                {
                    lines.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Latest: seq {report.LatestSequence}, hash {report.LatestHash}"));
                }

                AddSignatures(lines, report);
                AddCompaction(lines, report);
                AddForgiven(lines, report);
                AddAnchor(lines, report);
                AddKept(lines, report);
                lines.Add(string.Empty);
                lines.AddRange(Limits);
                return lines;
        }
    }

    private static void AddForgiven(List<string> lines, AuditChainReport report)
    {
        var forgiven = Forgiven(report).ToList();
        if (forgiven.Count == 0)
        {
            return;
        }

        lines.Add(string.Empty);
        lines.AddRange(forgiven);
    }

    private static void AddSignatures(List<string> lines, AuditChainReport report)
    {
        if (report.SignedRecords is null)
        {
            lines.Add("Signatures not checked: --checkpoints opens the vault to check its lines, checkpoints and anchor.");
            return;
        }

        lines.AddRange(CheckedSignatures(report));
    }

    /// <summary>What a check under the vault's audit key found, one unwrapped sentence each, for the CLI and the app alike.</summary>
    /// <param name="report">A report made with the vault's key; a forged line or checkpoint is among its breaks.</param>
    /// <returns>The records signed, those naming another vault, 1.0.0's checkpoints, and the unsigned records; nothing without a key.</returns>
    public static IReadOnlyList<string> CheckedSignatures(AuditChainReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.SignedRecords is not { } signed)
        {
            return [];
        }

        List<string> lines = [Invariant($"Signed: {Count(signed, "record")} by this vault's key.")];

        if (report.OtherVaultRecords > 0)
        {
            lines.Add($"Not checked: {Count(report.OtherVaultRecords, "record")} signed by another vault.");
        }

        if (report.Checkpoints > 0)
        {
            lines.Add(Invariant($"{Count(report.Checkpoints, "checkpoint")} from keypaste 1.0.0 found, {report.SignedCheckpoints} signed by this vault's key."));
        }

        if (report.UnsignedRecords > 0)
        {
            lines.Add($"Unsigned: {Count(report.UnsignedRecords, "record")} no vault's key signs, written while their vault was locked, before it held a key, by the bridge when the app did not answer, or by keypaste 1.0.0.");
        }

        if (report.AfterUncleanStop.Count > 0)
        {
            lines.Add($"After an unclean stop: {Count(report.AfterUncleanStop.Count, "record")} written after keypaste stopped without locking the vault.");
        }

        return lines;
    }

    /// <summary>What the check against the line the vault last saw found, in one unwrapped sentence for the CLI and the app alike.</summary>
    /// <param name="report">What the verifier found.</param>
    /// <returns>The sentence, or empty when the vault keeps no anchor.</returns>
    public static string Kept(AuditChainReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return Kept(report.AnchorCheck);
    }

    /// <inheritdoc cref="Kept(AuditChainReport)"/>
    public static string Kept(AuditAnchorCheck check) => check switch
    {
        AuditAnchorCheck.Holds => "The record this vault saw at its last save is here, and it verifies.",
        AuditAnchorCheck.Emptied => "The log holds no records, but this vault saw records in it at its last save: they were removed.",
        AuditAnchorCheck.Shortened => "The log ends before the record this vault saw at its last save: its last records are missing.",
        AuditAnchorCheck.Gone => "The record this vault saw at its last save is not in the log: a record was edited or the log was replaced.",
        AuditAnchorCheck.Missing => "There is no log, but this vault saw records in it at its last save: the file was deleted or moved.",
        AuditAnchorCheck.SealedElsewhere => "The record this vault saw at its last save was compacted under another vault's seal, which this vault's key can't check; unlock that vault to check it.",
        _ => string.Empty,
    };

    /// <summary>Whether the check against the line the vault last saw failed.</summary>
    public static bool Fails(AuditAnchorCheck check) => check is AuditAnchorCheck.Emptied or AuditAnchorCheck.Shortened or AuditAnchorCheck.Gone or AuditAnchorCheck.Missing;

    private static void AddKept(List<string> lines, AuditChainReport report)
    {
        if (Kept(report) is { Length: > 0 } sentence)
        {
            lines.Add(string.Empty);
            lines.Add(sentence);
        }
    }

    private static void AddCompaction(List<string> lines, AuditChainReport report)
    {
        if (Compacted(report) is { Length: > 0 } sentence)
        {
            lines.Add(sentence);
        }
    }

    /// <summary>What the log's compaction record says, in one unwrapped sentence for the CLI and the app alike.</summary>
    /// <param name="report">What the verifier found.</param>
    /// <returns>The sentence, or empty when the log was never compacted or its record is among the breaks.</returns>
    public static string Compacted(AuditChainReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sealedLines = Invariant($"Compacted: the first line seals {Count(report.SealedRecords, "record")} kept from a log of {Count((int)Math.Min(report.CompactedFrom, int.MaxValue), "line")}");

        return report.Compaction switch
        {
            AuditCompactionCheck.Verified => $"{sealedLines}, signed by this vault's key.",
            AuditCompactionCheck.OtherVault => $"{sealedLines}, signed under another vault's key, not checked.",
            AuditCompactionCheck.NotChecked => $"{sealedLines}; its signature is not checked without the vault's key (--checkpoints).",
            _ => string.Empty,
        };
    }

    private static void AddAnchor(List<string> lines, AuditChainReport report)
    {
        if (report.Anchored is not { } found)
        {
            return;
        }

        lines.Add(string.Empty);
        lines.Add(found
            ? "The record you anchored to is here, and it verifies."
            : "THE RECORD YOU ANCHORED TO IS NOT IN THIS FILE. Records have been removed from it,");

        if (!found)
        {
            lines.Add("or it is not the same log. A hash that merely appears in the text does not");
            lines.Add("count: only a record whose own bytes still hash to it can answer for it.");
        }
    }

    /// <summary>What a passing check does not prove, said on every pass rather than never.</summary>
    /// <remarks>
    /// Explain the limits even on success because a valid chain alone cannot prove that the log is complete.
    /// </remarks>
    public static IReadOnlyList<string> Limits { get; } =
    [
        "This detects careless edits: a record changed, removed, inserted, or written by something",
        $"else. A record it cannot check at all is marked {UnverifiedMark} rather than vouched for.",
        "Everything up to the vault's last save is protected, checked with --checkpoints: an",
        "edit, removal, reordering, signature taken off or cut before it is caught. Records",
        "written since can be rewritten or cut by anyone who can write the file, and whoever",
        "holds the unlocked vault can sign anything.",
    ];

    private static IEnumerable<string> Breaks(AuditChainReport report)
    {
        foreach (var finding in report.Findings)
        {
            if (finding.IsBreak)
            {
                yield return Invariant($"  line {finding.Line}{Named(finding)}: {Describe(finding.Fault)}");
            }
        }
    }

    private static IEnumerable<string> Forgiven(AuditChainReport report)
    {
        if (report.Newer > 0)
        {
            yield return $"{Count(report.Newer, "record")} were written by a newer keypaste, so nothing here";
            yield return $"can vouch for them. `keypaste log` marks them {UnverifiedMark}, because an";
            yield return "unverifiable record reads exactly like a verified one.";
        }

        if (report.Unfinished)
        {
            yield return "The file's last line was never finished. That is what an interrupted write";
            yield return "looks like - a crash, or a server appending while this ran. Not tampering.";
        }

        if (report.Rewritten)
        {
            yield return "The file's bytes are not the bytes keypaste wrote: its line endings or its";
            yield return "opening bytes have been changed. Something copied or re-saved this file.";
        }

        foreach (var finding in report.Findings)
        {
            switch (finding.Fault)
            {
                case AuditChainFault.SequenceGap:
                    yield return Invariant($"  line {finding.Line}: its position number does not follow the record before it.");
                    break;

                case AuditChainFault.Torn:
                    yield return Invariant($"  line {finding.Line}: a record that stops partway. An interrupted write, not an edit.");
                    break;

                default:
                    break;
            }
        }
    }

    private static string Named(AuditChainFinding finding) =>
        finding.Timestamp.Length == 0
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $" (seq {finding.Sequence}, {finding.Timestamp})");

    /// <summary>What a break in the chain means, in one sentence.</summary>
    /// <param name="fault">The break.</param>
    /// <returns>The sentence.</returns>
    public static string Describe(AuditChainFault fault) => fault switch
    {
        AuditChainFault.Altered => "its own bytes have changed since it was written.",
        AuditChainFault.Unlinked => "it does not follow the record before it. One was removed or inserted.",
        AuditChainFault.Restarted => "the chain starts again here. The records before it were cut off.",
        AuditChainFault.Forged => "a record, checkpoint or compaction record this vault's key did not sign. The log was rewritten without the vault.",
        AuditChainFault.Downgraded => "a record that should carry its vault's signature does not. Its signature was taken off.",
        AuditChainFault.Unsealed => "a compaction record whose sealed lines are not the lines it sealed. One was changed, removed or inserted.",
        _ => "it is not a record keypaste wrote. Something else wrote into the log.",
    };

    private static string When(AuditEntry entry) =>
        entry.At is { } at
            ? at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : Or(entry.Timestamp);

    /// <summary>What a line names: a run's or a bundle's sets by project and stage, anything else as it is.</summary>
    private static string Place(AuditEntry entry) =>
        entry.Tool is AuditTools.Run or AuditTools.TokenBundle
            ? string.Join(", ", entry.Entry.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(EnvProfileNames.LabelOf)) + ReleasedFrom(entry)
            : entry.Entry;

    /// <summary>A run released from another vault than the one asked, as a table's entry column ends: <c> (from vault 0123456789abcdef)</c>; otherwise empty.</summary>
    /// <param name="entry">A line of the log.</param>
    /// <returns>The words, with their leading space, or empty.</returns>
    public static string ReleasedFrom(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.ReleasedFrom.Length > 0 ? $" (from vault {entry.ReleasedFrom})" : string.Empty;
    }

    private static string Or(string text) => text.Length == 0 ? Blank : text;

    private static string Count(int n, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{n} {noun}{(n == 1 ? string.Empty : noun.EndsWith('h', StringComparison.Ordinal) ? "es" : "s")}");
}
