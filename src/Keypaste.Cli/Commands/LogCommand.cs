using System.CommandLine;
using System.Text.Json;
using Keypaste.Cli.Output;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary><c>keypaste log</c> — what agents asked for, and what happened.</summary>
/// <remarks>
/// <para>
/// <b>The bare verb shows the log</b>, rather than printing usage. It has the thing the operator came
/// for, and making them type a second word to see it would be a toll on the command they reach for
/// when something looks wrong.
/// </para>
/// <para>
/// <b>It needs no vault, and <c>--vault</c> is not one of its options.</b> The audit log is
/// plaintext by design — it is the record that survives the vault being locked — so asking for a
/// master password to read it would be theatre.
/// </para>
/// <para>
/// <b>It checks the chain on every run.</b> Not as a separate concern the user has to remember:
/// somebody reading this table is reading it to find out what happened, and a table drawn from a
/// file that has been edited must not look like a table drawn from one that has not. A break is an
/// alarm on stderr and a non-zero exit, and the records are still printed, because refusing to show
/// a tampered log would hand an attacker a way to make it unreadable.
/// </para>
/// </remarks>
internal static class LogCommand
{
    private static readonly Option<bool> _denied = Syntax.Flag("--denied", "only the calls that were refused");
    private static readonly RenamedFlag _agent = new(Syntax.Value("--agent", "text", "only agents whose name contains this"), "--client");
    private static readonly Option<string> _since = Syntax.Value("--since", "when", AuditSince.Expected);

    internal static CliVerb Command { get; } = new(
        "log",
        "show the audit log\n\n"
            + "shows every call an AI agent made through the bridge: when, which agent, which item, whether it was "
            + "allowed, and how that was decided. each line carries a fingerprint of the one before it, so a line "
            + "edited or taken out shows; log checks that as it reads, and log verify reports it in full.\n\n"
            + $"a broken chain exits {ExitCode.TamperDetected}.",
        List)
    {
        LogVerifyCommand.Command, _denied, _agent.Now, _agent.Old, _since, CliOptions.Json, CliOptions.AuditLog,
    };

    /// <summary>Which log to read: the option if given, otherwise the one keypaste writes.</summary>
    internal static string Resolve(string? option, CliContext context) =>
        option ?? KeypasteHome.AuditPath(context.Environment.Get(KeypasteHome.EnvironmentVariable));

    private static int List(ParseResult line, CliContext context)
    {
        // Before looking at the file, so that a mistyped filter is a usage error whether or not a
        // log happens to exist yet.
        if (!TryFilters(line, context, out var filters, out var wanted))
        {
            return ExitCode.UsageError;
        }

        var path = Resolve(line.GetValue(CliOptions.AuditLog), context);
        var json = line.GetValue(CliOptions.Json);

        // An absent log is not a failure: it is what a machine looks like before any agent has
        // asked for anything. `verify` treats the same absence as an error, because there it is the
        // difference between "checked and fine" and "nothing was checked".
        if (!File.Exists(path))
        {
            if (json)
            {
                context.Stdout.WriteLine("[]");
                return ExitCode.Success;
            }

            context.Stdout.WriteLine($"No audit log at {path} yet.");
            context.Stdout.WriteLine("Nothing has asked keypaste for a credential on this machine.");
            return ExitCode.Success;
        }

        // One read serves the rows and the chain check, so a compaction between two reads cannot put a mark on the wrong row.
        if (!AuditReader.TryReadBytes(path, out var bytes, out var readError))
        {
            return CouldNotRead(readError);
        }

        using var log = new MemoryStream(bytes, writable: false);

        if (!AuditReader.TryRead(log, out var entries, out var unreadable, out readError))
        {
            return CouldNotRead(readError);
        }

        var shown = new List<AuditEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (wanted(entry))
            {
                shown.Add(entry);
            }
        }

        log.Position = 0;
        var report = AuditChainVerifier.Verify(log, path);

        // A table drawn from a file nothing checked must not be handed over as though something
        // had. This is the same reasoning as `verify` refusing to call a missing file intact.
        if (report.Verdict == AuditChainVerdict.Unreadable)
        {
            context.Refuse($"keypaste log: {path} could not be checked: {report.Error}");
            context.Stderr.WriteLine("keypaste log: nothing below has been verified against the chain.");
            return ExitCode.InternalError;
        }

        Alarm(report, context);

        if (json)
        {
            var unverified = report.Unverified;
            CliJson.WriteArray(context.Stdout, shown, (writer, entry) => WriteJson(writer, entry, !unverified.Contains(entry.Line)));
        }
        else
        {
            Render(path, shown, entries.Count, unreadable, filters, report, context);
        }

        return report.Verdict == AuditChainVerdict.Broken
            ? ExitCode.TamperDetected
            : ExitCode.Success;

        int CouldNotRead(string error)
        {
            context.Refuse($"keypaste log: {path} could not be read: {error}");
            return ExitCode.InternalError;
        }
    }

    private static void Render(
        string path,
        List<AuditEntry> shown,
        int total,
        int unreadable,
        IReadOnlyList<string> filters,
        AuditChainReport report,
        CliContext context)
    {
        context.Stdout.WriteLine(AuditText.Heading(path, shown.Count, total, filters));
        context.Stdout.WriteLine();

        if (shown.Count == 0)
        {
            // Said rather than left to an empty screen: silence after a filter reads as "nothing
            // happened", which is the one conclusion an audit tool must never invite by accident.
            context.Stdout.WriteLine(
                total == 0 ? "No records yet." : "No records matched.");

            return;
        }

        var unverified = report.Unverified;

        foreach (var written in AuditText.Table(shown, unverified))
        {
            context.Stdout.WriteLine(written);
        }

        var notes = AuditText.Notes(shown, unreadable, unverified);
        if (notes.Count == 0)
        {
            return;
        }

        context.Stdout.WriteLine();
        foreach (var written in notes)
        {
            context.Stdout.WriteLine(written);
        }
    }

    /// <summary>One record as <c>--json</c> writes it: what the record says, and whether the chain vouches for it.</summary>
    private static void WriteJson(Utf8JsonWriter json, AuditEntry entry, bool verified)
    {
        json.WriteNumber("line", entry.Line);
        json.WriteString("time", entry.Timestamp);
        json.WriteString("tool", entry.Tool);
        json.WriteString("actor", entry.Actor is { } actor ? AuditActors.Wire(actor) : null);
        json.WriteBoolean("actor_recorded", entry.RecordedActor is not null);
        json.WriteString("agent", entry.Agent);
        json.WriteString("client", entry.Client);
        json.WriteString("label", entry.Label);
        json.WriteString("name", entry.Name);
        json.WriteString("entry", entry.Entry);
        json.WriteString("field", entry.Field);
        json.WriteString("decision", entry.Decision);
        json.WriteString("method", entry.Method);
        json.WriteString("reason", entry.Reason);
        json.WriteString("session", entry.Session);

        json.WriteString("vault", entry.Vault);
        json.WriteString("released_from", entry.ReleasedFrom);
        json.WriteStartArray("entries");
        foreach (var named in entry.Entries)
        {
            json.WriteStringValue(named);
        }

        json.WriteEndArray();
        json.WriteString("command", entry.Command);
        json.WriteBoolean("verified", verified);
    }

    private static void Alarm(AuditChainReport report, CliContext context)
    {
        if (report.Verdict != AuditChainVerdict.Broken)
        {
            return;
        }

        context.ConsoleStyle.Alarm(
            context.Stderr,
            "This log has been tampered with. What follows may not be what keypaste recorded.");

        context.Stderr.WriteLine("Run 'keypaste log verify' for where, and read THREATS.md T-5.");
        context.Stderr.WriteLine();
    }

    /// <summary>Turns the filter options into a predicate, and into words for the heading.</summary>
    private static bool TryFilters(
        ParseResult line,
        CliContext context,
        out IReadOnlyList<string> filters,
        out Func<AuditEntry, bool> wanted)
    {
        var described = new List<string>();
        var denied = line.GetValue(_denied);
        var client = _agent.Value(line, "keypaste log", context.Stderr);
        DateTimeOffset? since = null;

        if (denied)
        {
            described.Add("refused calls only");
        }

        if (client is not null)
        {
            // Sanitized on the way back out even though the user typed it: the heading sits directly
            // above a table whose whole purpose is to be trustworthy, and text echoed into it should
            // arrive on the same terms as the text read out of the file.
            described.Add($"agent containing '{EntryNameSanitizer.Sanitize(client, 40).Text}'");
        }

        if (line.GetValue(_since) is { } text)
        {
            if (!AuditSince.TryParse(text, context.Clock.GetUtcNow(), out var from, out var error))
            {
                context.Stderr.WriteLine($"keypaste log: --since {error}");
                filters = described;
                wanted = _ => true;
                return false;
            }

            since = from;
            described.Add($"since {from.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z");
        }

        filters = described;
        wanted = entry =>
            (!denied || !entry.Granted)
            && (client is null || Matches(entry, client))
            && (since is null || (entry.At is { } at && at >= since));

        return true;
    }

    /// <summary>
    /// Whether a record's client, or the agent it changed, is the one asked for.
    /// </summary>
    /// <remarks>
    /// A case-insensitive substring, over both the label the operator set and the name the client
    /// asserted. Exact matching would let somebody type <c>claude</c>, see an empty table, and
    /// conclude nothing happened while <c>claude-code</c> was reading credentials all morning. In a
    /// tool for finding out what happened, matching too much costs noise and matching too little
    /// costs the answer.
    /// </remarks>
    private static bool Matches(AuditEntry entry, string text) =>
        entry.Label.Contains(text, StringComparison.OrdinalIgnoreCase)
        || entry.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || entry.Agent.Contains(text, StringComparison.OrdinalIgnoreCase);
}
