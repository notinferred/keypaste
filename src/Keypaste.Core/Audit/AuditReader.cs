using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Unicode;
using Keypaste.Core.AuditRecords;

namespace Keypaste.Core.Audit;

/// <summary>One audit record, reduced to what a person reads.</summary>
/// <remarks>
/// Every text field here has already been through <see cref="EntryNameSanitizer"/>. That is not
/// belt-and-braces: <c>entry</c> and <c>reason_excerpt</c> are written by the agent and the client
/// name is asserted by whatever connected, so this record is the last thing between text an attacker
/// chose and a terminal (THREATS.md T-1 and T-2). Sanitizing in the reader rather than in each
/// renderer means a second front end cannot forget.
/// </remarks>
public sealed record AuditEntry
{
    /// <summary>The 1-based physical line the record came from.</summary>
    public required int Line { get; init; }

    /// <summary>When it happened, or null when the record does not say in a form that parses.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>The timestamp as written.</summary>
    public string Timestamp { get; init; } = string.Empty;

    /// <summary>What kind of party the line records as having acted, or null when it names none, as every line before lines did, or one this keypaste does not know.</summary>
    public AuditActor? RecordedActor { get; init; }

    /// <summary>Whether the line names what kind of party acted, known to this keypaste or not.</summary>
    public bool NamesActor { get; init; }

    /// <summary>What kind of party acted: as the line records it, or on an earlier line as keypaste's own words in it show, or null when it can't tell.</summary>
    /// <remarks>Every reader asks this, and never a client's name, which an agent chooses (THREATS.md T-3).</remarks>
    public AuditActor? Actor => NamesActor || RecordedActor is not null ? RecordedActor : EarlierLines.ActorOf(this);

    /// <summary>The kind of party a filter by who acted lists the line under: the one it records, or on an earlier line the one such a line was always listed under where it can't tell.</summary>
    public AuditActor? ListedUnder => NamesActor || RecordedActor is not null ? RecordedActor : EarlierLines.ListedUnder(this);

    /// <summary>The agent whose rules or standing answers the line changed, or empty on any other line.</summary>
    public string Agent { get; init; } = string.Empty;

    /// <summary>Who acted, by name: the operator's label if there is one, otherwise the name the client asserted.</summary>
    public string Client { get; init; } = string.Empty;

    /// <summary>The label the operator configured, or empty.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>The name the client asserted, or empty. Unauthenticated.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Which tool was called.</summary>
    public string Tool { get; init; } = string.Empty;

    /// <summary>The entry the agent named, or empty for a call that names none.</summary>
    public string Entry { get; init; } = string.Empty;

    /// <summary>The UUID, as hex, of the item the line is about, or empty where the line names none, as every line before items were named.</summary>
    public string Item { get; init; } = string.Empty;

    /// <summary>The IDs of the project and stage the line is about, whose names are empty since <see cref="Entry"/> has them; null when it names none.</summary>
    public AuditPlace? Place { get; init; }

    /// <summary>The field the agent asked for, or empty.</summary>
    public string Field { get; init; } = string.Empty;

    /// <summary><c>granted</c> or <c>denied</c>.</summary>
    public string Decision { get; init; } = string.Empty;

    /// <summary>How the decision was reached.</summary>
    public string Method { get; init; } = string.Empty;

    /// <summary>keypaste's own explanation. Trusted text, unlike the agent's reason.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>The owner's session that answered, or empty when none did.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>The hash of the agent's stated reason, or empty.</summary>
    public string ReasonSha256 { get; init; } = string.Empty;

    /// <summary>How long a release stays granted, zero for "allow once", or null when the line does not say.</summary>
    public int? GrantedSeconds { get; init; }

    /// <summary>Whether this release was served under a reason no person ever read.</summary>
    /// <remarks>
    /// True when it was released without asking under a reason that differs from the one shown to
    /// the person who last approved it. This is THREATS.md T-12, and it is the whole reason the record
    /// carries a hash of the reason as well as an excerpt of it.
    /// </remarks>
    public bool ReasonUnread { get; init; }

    /// <summary>The vault the request named, as its identity key, or empty on a line written before lines named one.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The vault's ID in this home's agent rules, or null when the line holds none.</summary>
    public string? VaultId { get; init; }

    /// <summary>Whether this line belongs to one vault, going by the path key only on a line without an ID.</summary>
    /// <param name="vaultKey">The vault's current path key.</param>
    /// <param name="vaultId">Its ID in this home's rules, or null while it has none.</param>
    /// <param name="includeUnnamed">Whether to count old lines that named no vault, as an item's activity does.</param>
    /// <returns>Whether to include the line.</returns>
    public bool BelongsTo(string vaultKey, string? vaultId, bool includeUnnamed = false) =>
        VaultId is { } id ? string.Equals(id, vaultId, StringComparison.Ordinal)
            : (includeUnnamed && Vault.Length == 0) || string.Equals(Vault, vaultKey, StringComparison.Ordinal);

    /// <summary>On a released run, the vault that released it when that is not <see cref="Vault"/>, as its identity key; otherwise empty.</summary>
    public string ReleasedFrom { get; init; } = string.Empty;

    /// <summary>Where a value a line saved or used came from, such as <c>typed by the person</c>, sanitized; empty otherwise.</summary>
    public string Origin { get; init; } = string.Empty;

    /// <summary>On a request for a value, which kind of requester asked: <c>agent</c>, <c>run</c> or <c>hook</c>; empty otherwise, and on lines written before keypaste recorded it.</summary>
    public string Requester { get; init; } = string.Empty;

    /// <summary>On an agent's request for a value, its bridge's label when that names one agent; empty otherwise.</summary>
    public string RequesterLabel { get; init; } = string.Empty;

    /// <summary>The <c>--expose</c> patterns an agent's bridge was started with, as the line records them; empty where it records none.</summary>
    internal IReadOnlyList<string> Exposure { get; init; } = [];

    /// <summary>Each entry a run or token line released or asked about, sanitized; empty otherwise.</summary>
    public IReadOnlyList<string> Entries { get; init; } = [];

    /// <summary>The ID every line about one request shares, or empty on a line written before lines named their request.</summary>
    public string Request { get; init; } = string.Empty;

    /// <summary>What settled the request, or null when the line doesn't say.</summary>
    public AuditDecider? Decided { get; init; }

    /// <summary>The UUID, as hex, of each item a line about several names; empty otherwise.</summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>On an answered listing or search, the items it showed, which is not a use of them; otherwise null, as on a line written before lines said.</summary>
    /// <remarks>Its list is empty when <see cref="AuditShown.SameAs"/> names a line not read with it; <see cref="AuditReader.WithEarlierLists"/> fills it in.</remarks>
    public AuditShown? Shown { get; init; }

    /// <summary>On a listing the bridge says it asked for only to find which vault holds an item, the items it was sent, read as <see cref="Shown"/> is; otherwise null.</summary>
    public AuditShown? Located { get; init; }

    /// <summary>On the second line of a search of several vaults, which shares its <see cref="Request"/>, the items the bridge says the agent's answer names; otherwise null.</summary>
    public AuditShown? Answered { get; init; }

    /// <summary>The command a run line names, sanitized, or empty.</summary>
    public string Command { get; init; } = string.Empty;

    /// <summary>How many seconds a run line says its command could go on, or null where it says none.</summary>
    public int? TimeLimitSeconds { get; init; }

    /// <summary>For a request through keypaste's bridge, the signature of the AI tool that asked as it was found then, or null on a line written before it was recorded.</summary>
    public AuditCaller? Asker { get; init; }

    /// <summary>Whether this record was granted.</summary>
    public bool Granted => string.Equals(Decision, "granted", StringComparison.Ordinal);

    /// <summary>On a summary line, one agent's or one browser pairing's lookups of one UTC day the vault's owner folded into it; otherwise null.</summary>
    public AuditSummary? Summary { get; init; }

    /// <summary>On a removal line, the whole days the vault's owner removed; otherwise null.</summary>
    public AuditRemoval? Removal { get; init; }

    /// <summary>How many requests the line records: a summary's folded lookups, a removal's removed requests, otherwise one.</summary>
    public int Requests => Summary is { } summary ? summary.Counts.Sum(count => count.Count) : Removal?.Count ?? 1;

    /// <summary>Whether this is the owner's checkpoint rather than a request, which no listing shows.</summary>
    public bool IsCheckpoint => string.Equals(Method, AuditCheckpoint.Method, StringComparison.Ordinal);

    /// <summary>Whether this is the record sealing a compacted log rather than a request, which no listing shows.</summary>
    public bool IsCompaction => string.Equals(Method, AuditCompaction.Method, StringComparison.Ordinal);

    /// <summary>
    /// Whether the person's paired browser made this request through keypaste's extension, rather than an agent: a pairing,
    /// a pairing's check, a page's lookup, a fill, the person's answer to a sign-in frame's trust, or a day of its lookups
    /// folded into one line. A pairing or a frame's trust the person removed in keypaste itself is not the browser's.
    /// </summary>
    public bool ByBrowser => Actor == AuditActor.Browser;

    /// <summary>
    /// Whether this is the browser asking which logins match a page, which lists them by name and releases no password, or
    /// a day of those lookups folded into one line.
    /// </summary>
    public bool IsBrowserLookup => FoldsBrowserLookups
        || (ByBrowser && string.Equals(Field, AuditArgs.BrowserListField, StringComparison.Ordinal));

    /// <summary>Whether this is a summary line that folds the browser's lookups alone.</summary>
    internal bool FoldsBrowserLookups => string.Equals(Tool, AuditTools.Summary, StringComparison.Ordinal)
        && Summary is { Counts.Count: > 0 } summary
        && summary.Counts.All(count => string.Equals(count.Tool, AuditTools.Browser, StringComparison.Ordinal));
}

/// <summary>Where an incremental read of the log stopped.</summary>
/// <param name="Offset">The byte just past the last complete line read.</param>
/// <param name="Line">The number of physical lines read so far.</param>
/// <param name="Head">The file's first bytes when it was read, which a compacted file's new first line changes.</param>
public readonly record struct AuditPosition(long Offset, int Line, string Head = "")
{
    /// <summary>How many of the file's first bytes tell one file from the one that replaced it: past the first line's timestamp.</summary>
    internal const int HeadBytes = 64;

    /// <summary>The start of the file.</summary>
    public static AuditPosition Start { get; } = new(0, 0);
}

/// <summary>Turns the audit log into records a person can be shown.</summary>
/// <remarks>
/// <para>
/// This is the only place in keypaste that parses an audit line as JSON, and it is deliberately not
/// on the path that decides whether the log is intact — <see cref="AuditChainVerifier"/> works on
/// bytes. A parser difference must never be able to change a verdict; here the worst it can do is
/// drop a line from a table, which is visible and is counted.
/// </para>
/// <para>
/// It opens <see cref="FileShare.ReadWrite"/>, because a bridge may hold the log open for
/// writing and on Windows any narrower share mode fails outright against it.
/// </para>
/// </remarks>
public static class AuditReader
{
    /// <summary>The longest text kept for any one field.</summary>
    /// <remarks>
    /// <c>internal</c> rather than <c>private</c> because the naming rule in <c>.editorconfig</c>
    /// applies <c>_camelCase</c> to every private field, constants included.
    /// </remarks>
    internal const int FieldLength = 200;

    /// <summary>Reads every record in a log.</summary>
    /// <param name="path">The log.</param>
    /// <param name="entries">The records, in file order.</param>
    /// <param name="unreadable">How many lines were not records this version understands.</param>
    /// <param name="error">A message naming the problem, or empty on success.</param>
    /// <returns><see langword="false"/> when the file could not be read at all.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static bool TryRead(
        string path,
        out IReadOnlyList<AuditEntry> entries,
        out int unreadable,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(path);

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return TryRead(stream, out entries, out unreadable, out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException)
        {
            entries = [];
            unreadable = 0;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Reads a log's bytes whole, opened as <see cref="TryRead(string, out IReadOnlyList{AuditEntry}, out int, out string)"/> opens it.</summary>
    /// <param name="path">The log.</param>
    /// <param name="bytes">Its bytes, or null when it could not be read.</param>
    /// <param name="error">A message naming the problem, or empty on success.</param>
    /// <returns><see langword="false"/> when the file could not be read at all.</returns>
    /// <remarks>For a caller that reads the records and checks the chain over one copy of the file, so both see the same lines.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    public static bool TryReadBytes(string path, [NotNullWhen(true)] out byte[]? bytes, out string error)
    {
        ArgumentNullException.ThrowIfNull(path);

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            file.CopyTo(copy);
            bytes = copy.ToArray();
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException)
        {
            bytes = null;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Reads every record in a log that is already open, as <see cref="TryRead(string, out IReadOnlyList{AuditEntry}, out int, out string)"/> reads a file.</summary>
    /// <param name="stream">The bytes of the log, positioned at its start; left open.</param>
    /// <param name="entries">The records, in file order.</param>
    /// <param name="unreadable">How many lines were not records this version understands.</param>
    /// <param name="error">A message naming the problem, or empty on success.</param>
    /// <returns><see langword="false"/> when the stream could not be read at all.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public static bool TryRead(
        Stream stream,
        out IReadOnlyList<AuditEntry> entries,
        out int unreadable,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(stream);

        entries = [];
        unreadable = 0;

        var read = new List<AuditEntry>();
        var skipped = 0;
        var sanitized = new Dictionary<string, string>(StringComparer.Ordinal);

        try
        {
            using var reader = new StreamReader(stream, leaveOpen: true);

            var number = 0;
            while (reader.ReadLine() is { } line)
            {
                number++;

                if (line.Length == 0)
                {
                    continue;
                }

                if (Parse(line, number, sanitized) is { } entry)
                {
                    if (!entry.IsCheckpoint && !entry.IsCompaction)
                    {
                        read.Add(entry);
                    }
                }
                else
                {
                    skipped++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException)
        {
            error = ex.Message;
            return false;
        }

        MarkUnreadReasons(read);

        entries = WithEarlierLists(read);
        unreadable = skipped;
        error = string.Empty;
        return true;
    }

    /// <summary>Reads the complete lines appended since an earlier read.</summary>
    /// <param name="path">The log.</param>
    /// <param name="from">Where the earlier read stopped, or <see cref="AuditPosition.Start"/>.</param>
    /// <param name="entries">The records in those lines, in file order.</param>
    /// <param name="next">Where this read stopped, to pass to the next one.</param>
    /// <param name="unreadable">How many of those lines were not records this version understands.</param>
    /// <param name="error">A message naming the problem, or empty on success.</param>
    /// <returns><see langword="false"/> when the file could not be read at all; a missing file reads as empty.</returns>
    /// <remarks>
    /// A tail with no newline yet is left for the next read, because it may be a record still being
    /// written. A file shorter than <paramref name="from"/>, or one that no longer begins with the bytes it began
    /// with, was replaced, as compacting it does, so it is read again from its start, which a caller sees as
    /// <paramref name="next"/> numbering lines from one again.
    /// <see cref="AuditEntry.ReasonUnread"/> is not computed here: it needs the whole file. Nor is a list of items an earlier line
    /// holds, which <see cref="WithEarlierLists"/> fills in once the reads are joined.
    /// </remarks>
    public static bool TryReadFrom(
        string path,
        AuditPosition from,
        out IReadOnlyList<AuditEntry> entries,
        out AuditPosition next,
        out int unreadable,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(path);

        entries = [];
        next = from;
        unreadable = 0;
        error = string.Empty;

        byte[] bytes;
        var start = from;
        string head;

        try
        {
            if (!File.Exists(path))
            {
                next = AuditPosition.Start;
                return true;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var first = new byte[(int)Math.Min(stream.Length, AuditPosition.HeadBytes)];
            stream.ReadExactly(first);
            head = Convert.ToHexStringLower(first);

            if (stream.Length < start.Offset || (start.Offset > 0 && !head.StartsWith(start.Head, StringComparison.Ordinal)))
            {
                start = AuditPosition.Start;
            }

            stream.Seek(start.Offset, SeekOrigin.Begin);
            bytes = new byte[stream.Length - start.Offset];
            stream.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException)
        {
            error = ex.Message;
            return false;
        }

        var complete = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        var read = new List<AuditEntry>();
        var number = start.Line;
        var skipped = 0;
        var sanitized = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var at = 0; at < complete;)
        {
            var end = Array.IndexOf(bytes, (byte)'\n', at, complete - at);
            var line = bytes.AsMemory(at, end - at);
            at = end + 1;
            number++;

            while (line.Length > 0 && line.Span[^1] == (byte)'\r')
            {
                line = line[..^1];
            }

            if (line.Length == 0)
            {
                continue;
            }

            if (Parse(line, number, sanitized) is { } entry)
            {
                if (!entry.IsCheckpoint && !entry.IsCompaction)
                {
                    read.Add(entry);
                }
            }
            else
            {
                skipped++;
            }
        }

        entries = read;
        next = new AuditPosition(start.Offset + complete, number, head);
        unreadable = skipped;
        return true;
    }

    /// <summary>The same records, each listing or search that names an earlier request's list of items holding that list.</summary>
    /// <param name="entries">The records, in file order.</param>
    /// <returns>The records; one whose earlier line is not among them keeps its count and an empty list.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is null.</exception>
    public static IReadOnlyList<AuditEntry> WithEarlierLists(IReadOnlyList<AuditEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (!entries.Any(entry => (entry.Shown ?? entry.Located)?.SameAs is not null))
        {
            return entries;
        }

        var lists = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var resolved = new List<AuditEntry>(entries.Count);

        AuditShown? Whole(AuditShown? list) =>
            list is { SameAs: { } earlier } && lists.TryGetValue(earlier, out var items) ? list with { Items = items } : list;

        foreach (var entry in entries)
        {
            if ((entry.Shown ?? entry.Located) is { Items.Count: > 0 } whole && entry.Request.Length > 0)
            {
                lists[entry.Request] = whole.Items;
            }

            resolved.Add(entry with { Shown = Whole(entry.Shown), Located = Whole(entry.Located) });
        }

        return resolved;
    }

    /// <summary>
    /// Flags every release under an Always allow row, or an older log's cached grant, under a reason nobody was shown.
    /// </summary>
    /// <remarks>
    /// One client, entry and field identify the approval such a release follows. The comparison is between hashes rather than
    /// excerpts, because an excerpt is truncated and two reasons that differ past 200 characters
    /// differ. An automatic release has no earlier approval to compare against.
    /// </remarks>
    private static void MarkUnreadReasons(List<AuditEntry> entries)
    {
        var approved = new Dictionary<(string Client, string Entry, string Field), string>();

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];

            if (!entry.Granted)
            {
                continue;
            }

            var key = (entry.Client, entry.Entry, entry.Field);

            if (string.Equals(entry.Method, "prompt", StringComparison.Ordinal))
            {
                approved[key] = entry.ReasonSha256;
                continue;
            }

            // always-allowed and until-locked are what this writes; grant-cache stands in a log an older keypaste wrote.
            if (!string.Equals(entry.Method, "always-allowed", StringComparison.Ordinal)
                && !string.Equals(entry.Method, "until-locked", StringComparison.Ordinal)
                && !string.Equals(entry.Method, "grant-cache", StringComparison.Ordinal))
            {
                continue;
            }

            if (approved.TryGetValue(key, out var shown)
                && shown.Length > 0
                && entry.ReasonSha256.Length > 0
                && !string.Equals(shown, entry.ReasonSha256, StringComparison.Ordinal))
            {
                entries[i] = entry with { ReasonUnread = true };
            }
        }
    }

    private static AuditEntry? Parse(string line, int number, Dictionary<string, string> sanitized)
    {
        try
        {
            using var parsed = JsonDocument.Parse(line);
            return Read(parsed.RootElement, number, sanitized);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static AuditEntry? Parse(ReadOnlyMemory<byte> line, int number, Dictionary<string, string> sanitized)
    {
        try
        {
            // Invalid UTF-8 is decoded first, as it always was, which replaces the bad bytes where parsing them would refuse the line.
            using var parsed = Utf8.IsValid(line.Span) ? JsonDocument.Parse(line) : JsonDocument.Parse(Encoding.UTF8.GetString(line.Span));
            return Read(parsed.RootElement, number, sanitized);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Null for a line written before the tool was recorded; one with nothing read of it says it was not found or could not be checked.
    private static AuditCaller? AskerOf(JsonElement root)
    {
        if (!root.TryGetProperty("caller", out var caller) || caller.ValueKind != JsonValueKind.Object || !caller.TryGetProperty("asker", out var asker) || asker.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        // The signer as written, since a maker is matched whole; it is never shown.
        var signer = Raw(asker, "signer");
        return new AuditCaller(null, null, AuditLog.SignatureOf(Raw(asker, "signature")), signer.Length > 0 ? signer : null);
    }

    /// <summary>The record a parsed line holds, or null when it is not one.</summary>
    /// <param name="root">The parsed line.</param>
    /// <param name="number">Its physical line.</param>
    /// <param name="sanitized">This read's sanitized text of the few-valued fields keypaste writes, by their raw text.</param>
    private static AuditEntry? Read(JsonElement root, int number, Dictionary<string, string> sanitized)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var client = root.TryGetProperty("client", out var who) ? who : default;
        var args = root.TryGetProperty("args", out var what) ? what : default;

        var label = Repeated(client, "label", sanitized);
        var name = Repeated(client, "name", sanitized);
        var tool = Repeated(root, "tool", sanitized);
        var actor = Raw(root, "actor");
        var agent = Repeated(args, "agent", sanitized);

        // On a change to an agent's rules an earlier line held the agent as its client's label, though the client made the change.
        var about = actor.Length == 0 ? EarlierLines.AgentOf(tool, label) : string.Empty;
        var timestamp = Text(root, "ts");

        return new AuditEntry
        {
            Line = number,
            At = When(timestamp),
            Timestamp = timestamp,
            RecordedActor = AuditActors.Of(actor),
            NamesActor = actor.Length > 0,
            Agent = agent.Length > 0 ? agent : about,
            Client = label.Length > 0 && about.Length == 0 ? label : name,
            Label = label,
            Name = name,
            Tool = tool,
            Entry = EntryPath(args, "entry"),
            Item = Text(args, "item"),
            Place = PlaceOf(args, sanitized),
            Field = Text(args, "field"),
            Decision = Repeated(root, "decision", sanitized),
            Method = Repeated(root, "method", sanitized),
            Reason = Text(root, "reason"),
            Session = Repeated(root, "session", sanitized),
            ReasonSha256 = Text(args, "reason_sha256"),
            GrantedSeconds = root.TryGetProperty("granted_seconds", out var granted)
                && granted.ValueKind == JsonValueKind.Number
                && granted.TryGetInt32(out var seconds)
                    ? seconds
                    : null,
            Vault = Repeated(root, "vault", sanitized),
            VaultId = root.TryGetProperty("vault_id", out _) ? Repeated(root, "vault_id", sanitized) : null,
            ReleasedFrom = Repeated(root, "released_from", sanitized),
            Origin = Repeated(root, "origin", sanitized),
            Requester = Repeated(root, "requester", sanitized),
            RequesterLabel = Repeated(root, "requester_label", sanitized),
            Exposure = root.TryGetProperty("exposure", out var globs) && globs.ValueKind == JsonValueKind.Array
                ? [.. globs.EnumerateArray().Where(glob => glob.ValueKind == JsonValueKind.String).Select(glob => glob.GetString()!)]
                : [],
            Entries = EntryPaths(root, "entries"),
            Request = Text(root, "request"),
            Decided = DeciderOf(root, sanitized),
            Items = Items(root, sanitized),
            Shown = ShownOf(root, "shown", sanitized),
            Located = ShownOf(root, "located", sanitized),
            Answered = ShownOf(root, "answered", sanitized),
            Command = Text(root, "command"),
            TimeLimitSeconds = Number(root, "time_limit_seconds") is > 0 and var limit ? limit : null,
            Asker = AskerOf(root),
            Summary = SummaryOf(root),
            Removal = RemovalOf(root),
        };
    }

    private static AuditPlace? PlaceOf(JsonElement args, Dictionary<string, string> sanitized) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty("project", out var place) && Repeated(place, "id", sanitized) is { Length: > 0 } project
            ? new AuditPlace(string.Empty, null) { ProjectId = project, StageId = Repeated(place, "stage", sanitized) is { Length: > 0 } stage ? stage : null }
            : null;

    private static AuditDecider? DeciderOf(JsonElement root, Dictionary<string, string> sanitized)
    {
        if (!root.TryGetProperty("decided", out var decided) || AuditDecider.KindOf(Raw(decided, "by")) is not { } kind)
        {
            return null;
        }

        var rule = Repeated(decided, "rule", sanitized);
        var name = Repeated(decided, "name", sanitized);

        return new AuditDecider(kind, rule.Length > 0 ? rule : null, name.Length > 0 ? name : null);
    }

    private static AuditShown? ShownOf(JsonElement root, string name, Dictionary<string, string> sanitized)
    {
        if (!root.TryGetProperty(name, out var shown) || shown.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var earlier = Text(shown, "same_as");

        return new AuditShown(Number(shown, "count")) { Items = Items(shown, sanitized), SameAs = earlier.Length > 0 ? earlier : null };
    }

    /// <summary>The items' IDs a line lists; a text that is no item's UUID is dropped, and one that repeats across lines is kept once.</summary>
    private static string[] Items(JsonElement parent, Dictionary<string, string> sanitized)
    {
        if (!parent.TryGetProperty("items", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        List<string> items = [];

        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.String && element.GetString() is { } item && AuditShown.IsItem(item))
            {
                items.Add(sanitized.TryGetValue(item, out var kept) ? kept : sanitized[item] = item);
            }
        }

        return [.. items];
    }

    private static AuditSummary? SummaryOf(JsonElement root)
    {
        if (!root.TryGetProperty("summary", out var summary) || summary.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var counts = summary.TryGetProperty("counts", out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
                .Where(count => count.ValueKind == JsonValueKind.Object)
                .Select(count => new AuditFoldCount(
                    Text(count, "tool"),
                    string.Equals(Raw(count, "decision"), "granted", StringComparison.Ordinal) ? AuditDecision.Granted : AuditDecision.Denied,
                    Number(count, "count"),
                    count.TryGetProperty("shown", out _) ? Number(count, "shown") : null))
                .ToList()
            : [];

        return new AuditSummary(Text(summary, "day"), Text(summary, "first"), Text(summary, "last"), counts, Text(summary, "sha256"));
    }

    private static AuditRemoval? RemovalOf(JsonElement root) =>
        root.TryGetProperty("removed", out var removed) && removed.ValueKind == JsonValueKind.Object
            ? new AuditRemoval(Text(removed, "from"), Text(removed, "to"), Number(removed, "count"), Text(removed, "sha256"))
            : null;

    /// <summary>A count, or zero when the line does not hold one that fits; never negative.</summary>
    private static int Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number > 0
            ? number
            : 0;

    private static DateTimeOffset? When(string timestamp) =>
        DateTimeOffset.TryParse(
            timestamp,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var at)
            ? at
            : null;

    private static string Text(JsonElement parent, string name)
    {
        var raw = Raw(parent, name);

        // Sanitizing an absent field would spell the sanitizer's placeholder for a name into a
        // column that should simply be blank.
        return raw.Length == 0 ? raw : EntryNameSanitizer.Sanitize(raw, FieldLength).Text;
    }

    /// <summary>The same, sanitized once per read for a field that takes few values, so the lines repeating one share its text.</summary>
    /// <remarks>Never for text an agent writes freely, such as a reason, which would grow the cache by a line's worth every line.</remarks>
    private static string Repeated(JsonElement parent, string name, Dictionary<string, string> sanitized)
    {
        var raw = Raw(parent, name);

        if (raw.Length == 0)
        {
            return raw;
        }

        if (!sanitized.TryGetValue(raw, out var text))
        {
            text = EntryNameSanitizer.Sanitize(raw, FieldLength).Text;
            sanitized.Add(raw, text);
        }

        return text;
    }

    /// <summary>
    /// The same as <see cref="Text"/>, segment by segment, so an entry keeps its separators.
    /// </summary>
    /// <remarks>
    /// <see cref="EntryNameSanitizer.Sanitize(string, int)"/> treats <c>/</c> as structural and would
    /// flatten <c>env/dev/STRIPE_KEY</c> into <c>env dev STRIPE_KEY</c>, in the one column whose
    /// entire job is to say which entry was asked for.
    /// </remarks>
    private static string EntryPath(JsonElement parent, string name)
    {
        var raw = Raw(parent, name);

        return raw.Length == 0
            ? raw
            : EntryNameSanitizer.SanitizePath(raw, maximumLength: FieldLength).Text;
    }

    private static IReadOnlyList<string> EntryPaths(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return
        [
            .. array.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 })
                .Select(item => EntryNameSanitizer.SanitizePath(item.GetString()!, maximumLength: FieldLength).Text),
        ];
    }

    private static string Raw(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
