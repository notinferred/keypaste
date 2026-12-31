using System.Globalization;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Clients;
using Keypaste.Core.Online;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>
/// One audit record as the activity log shows it: when, who, and one sentence of what they did, to which values, where, and what came of it.
/// </summary>
/// <remarks>
/// Every string is built from an <see cref="AuditEntry"/>, which the core's reader has already sanitized, so nothing an
/// agent wrote reaches the screen on other terms than it reaches <c>keypaste log</c>. No record holds a value.
/// </remarks>
internal sealed record LogRow
{
    internal const string You = "You";

    /// <summary>What a row the hash chain does not vouch for is told, on its tooltip and in the detail.</summary>
    internal static string UnverifiedWords => Strings.KeypasteCantVouchForThisRecord;

    /// <summary>What a record no unlocked vault signed is told, in the detail and to a screen reader.</summary>
    internal const string UnsignedWords = "Unsigned: no unlocked vault signed this record, so only the hash chain vouches for it.";

    /// <summary>What an unsigned record written after keypaste stopped without locking the vault is told.</summary>
    internal const string UncleanStopWords = "Unsigned, after an unclean stop: written after keypaste stopped without locking the vault, so only the hash chain vouches for it.";

    private const string _namesOnly = "names only";

    private const string _none = "—";

    /// <summary>What came of a request the person allowed until the vault locks, or that such an answer released.</summary>
    internal const string AllowedUntilLock = "Allowed until lock";

    /// <summary>What came of a request the person allowed until the run that asked ends.</summary>
    internal const string AllowedUntilItQuits = "Allowed until it quits";

    /// <summary>A cell's text, or null where it says it holds nothing, which sorts as blank.</summary>
    internal static string? UnlessNone(string text) => text == _none ? null : text;

    private LogRow(AuditEntry source) => Source = source;

    /// <summary>The record this row was drawn from.</summary>
    internal AuditEntry Source { get; }

    /// <summary>Whether the record has a timestamp.</summary>
    internal bool IsDated => Source.At is not null;

    /// <summary>Where the record falls: its time, or 0 when it has none, then its line in the file.</summary>
    internal (long Ticks, int Line) Order => (Source.At?.UtcTicks ?? 0, Source.Line);

    /// <summary>The day and the local time to the minute, <c>Today 09:38</c> or <c>10 Dec 18:30</c>; the second is in <see cref="When"/>.</summary>
    internal string Time { get; private init; } = string.Empty;

    /// <summary>The local date the record was written on, or null when it has no timestamp.</summary>
    internal DateTime? Date { get; private init; }

    /// <summary>The items the record names, by name, for All items' menu.</summary>
    internal IReadOnlyList<string> Items { get; private init; } = [];

    /// <summary>Whether an agent acted, which the actor's agent mark says; never the person, their browser, keypaste's own programs or a token.</summary>
    internal bool ByAgent => Source.Actor == AuditActor.Agent;

    /// <summary>Whether the Agents filter lists the row.</summary>
    internal bool UnderAgents => Source.ListedUnder == AuditActor.Agent;

    /// <summary>The sentence's verb, as the record's action says it, or as the log words a value used or asked for: <c>Used</c>, <c>Asked for</c>.</summary>
    internal string Verb { get; private init; } = string.Empty;

    /// <summary>The values the sentence names, after its verb, in mono, or empty.</summary>
    internal string SubjectWords { get; private init; } = string.Empty;

    /// <summary>The note in place of value names, such as names only, after its verb in the interface face, or empty.</summary>
    internal string NoteWords => NamesOnly ? " " + Secrets : string.Empty;

    /// <summary>The words before the place, in the interface face: <c> from </c> the item a value is in, <c> in </c> a group or set, <c> as a link</c> for a share, or empty.</summary>
    internal string PlaceJoin { get; private init; } = string.Empty;

    /// <summary>Where the sentence says the values live, in mono: the item a value is in, <c>env/prod</c>, or empty.</summary>
    internal string PlaceWords { get; private init; } = string.Empty;

    /// <summary>What came of it, after the sentence, in its tone: one is set, the others empty.</summary>
    internal string OkWords => Tone == LogTone.Ok ? " · " + Result : string.Empty;

    /// <inheritdoc cref="OkWords"/>
    internal string DangerWords => Tone == LogTone.Danger ? " · " + Result : string.Empty;

    /// <inheritdoc cref="OkWords"/>
    internal string InfoWords => Tone == LogTone.Info ? " · " + Result : string.Empty;

    /// <inheritdoc cref="OkWords"/>
    internal string MutedWords => Tone == LogTone.Muted ? " · " + Result : string.Empty;

    /// <summary>The row's sentence in one string, for its tooltip and for a test to read.</summary>
    internal string Sentence => Verb + NoteWords + SubjectWords + PlaceJoin + PlaceWords + " · " + Result;

    /// <summary>What a screen reader says for the row: its columns, none of which holds a value.</summary>
    internal string RowName => $"{When}, {Actor}{(ByAgent && Source.Client.Length > 0 ? ", an agent" : string.Empty)}, {Sentence}{(Edited ? $", {Strings.Edited}: {EditedWords}" : Unverified ? $", {UnverifiedWords}" : Unsigned ? $", {(AfterUncleanStop ? UncleanStopWords : UnsignedWords)}" : string.Empty)}{(ReasonUnread ? $", {Strings.ServedFromAnEarlierApprovalUnderAXde6ddd}" : string.Empty)}";

    /// <summary>The full local timestamp, for the tooltip.</summary>
    internal string When { get; private init; } = string.Empty;

    internal string Actor { get; private init; } = string.Empty;

    internal string Action { get; private init; } = string.Empty;

    internal string Secrets { get; private init; } = string.Empty;

    /// <summary>Where the values live: a group, a set, a recipient.</summary>
    internal string WhereInFull { get; private init; } = string.Empty;

    /// <summary>Whether the record names a note about the values, drawn in the interface face, rather than their names.</summary>
    internal bool NamesOnly => Secrets == _namesOnly;

    /// <summary>What the line was about: the values and where they live, or empty when it names neither.</summary>
    internal string Subject => string.Join(" · ", new[] { UnlessNone(Secrets), UnlessNone(WhereInFull) }.OfType<string>());

    internal bool HasSubject => Subject.Length > 0;

    internal string Result { get; private init; } = string.Empty;

    internal LogTone Tone { get; private init; }

    internal bool IsOk => Tone == LogTone.Ok;

    internal bool IsDanger => Tone == LogTone.Danger;

    internal bool IsInfo => Tone == LogTone.Info;

    internal bool IsMuted => Tone == LogTone.Muted;

    /// <summary>keypaste's own account of the record, with the command and client it names.</summary>
    internal string? Detail { get; private init; }

    /// <summary>Whether the hash chain vouches for this record.</summary>
    internal bool Verified { get; private init; }

    internal bool Unverified => !Verified;

    /// <summary>Whether the record says it is unsigned, or 1.0.0 wrote it and no checkpoint the vault's key signed follows it.</summary>
    internal bool Unsigned { get; private init; }

    /// <summary>Whether the unsigned record was written after keypaste stopped without locking the vault.</summary>
    internal bool AfterUncleanStop { get; private init; }

    /// <summary>Whether the chain breaks at this record: changed, inserted or written by something else since keypaste wrote it.</summary>
    internal bool Edited { get; private init; }

    /// <summary>A record the chain cannot check without its breaking there, such as one a newer keypaste wrote.</summary>
    internal bool Unchecked => Unverified && !Edited;

    /// <summary>What the Edited mark says, with the result the record states.</summary>
    internal string EditedWords => $"This record was changed or added after keypaste wrote it. It says: {Result}.";

    /// <summary>Whether this release was served under a reason no person read (THREATS.md T-12).</summary>
    internal bool ReasonUnread => Source.ReasonUnread;

    /// <summary>Whether the You filter lists the row: what the person did, in keypaste or in their browser.</summary>
    internal bool UnderYou => Source.ListedUnder is AuditActor.Person or AuditActor.Browser;

    /// <summary>Whether the person's paired browser made the request, through keypaste's extension.</summary>
    internal bool ByBrowser => Source.ByBrowser;

    /// <summary>Whether this is the browser asking which logins match a page, which releases no password.</summary>
    internal bool IsLookup => Source.IsBrowserLookup;

    internal bool Denied => !Source.Granted;

    /// <summary>What a screen reader says for the row in the list.</summary>
    public override string ToString() => RowName;

    internal static LogRow From(AuditEntry entry, bool verified, TimeProvider clock, bool edited = false, bool unsigned = false, bool afterUncleanStop = false, AuditNames? names = null, bool stopped = false)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(clock);

        var source = entry;
        entry = names?.Now(entry) ?? entry;

        var (secrets, where) = Place(entry);
        var (result, tone) = Outcome(entry);
        var local = entry.At is { } at ? TimeZoneInfo.ConvertTime(at, clock.LocalTimeZone) : (DateTimeOffset?)null;
        var today = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone).Date;

        // A command that failed to give a value may have given none of it, so it isn't worded as a use.
        stopped |= entry.Granted && Is(entry.Method, "failed");

        var action = ActionOf(entry, stopped);
        var (verb, subject, join, place) = Words(entry, action, secrets, where, stopped);

        // A share's line says it went as a link and for how long; whom it went to is in the record's detail.
        if (Is(entry.Method, "share-created") && ShareAuditReason.TryRead(entry.Reason, out var recipient, out var expires))
        {
            where = recipient;
            result = entry.At is { } created && Lifetime(expires - created) is { } lifetime ? lifetime : Strings.Shared;
        }

        return new LogRow(source)
        {
            Time = local is { } shown ? $"{DayWords(shown.Date, today)} {PersonTime.Clock(shown)}" : Strings.LogDayUndated,
            Date = local?.Date,
            Items = ItemsOf(entry),
            When = local?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? entry.Timestamp,
            Actor = ActorOf(entry),
            Action = action,
            Verb = verb,
            SubjectWords = subject,
            PlaceJoin = join,
            PlaceWords = place,
            Secrets = secrets,
            WhereInFull = where,
            Result = result,
            Tone = tone,
            Detail = DetailOf(entry, verified, unsigned ? afterUncleanStop ? UncleanStopWords : UnsignedWords : null, clock.LocalTimeZone),
            Verified = verified,
            Edited = edited,
            Unsigned = unsigned,
            AfterUncleanStop = afterUncleanStop,
        };
    }

    /// <summary>
    /// The sentence's words, as the activity log draws them (A40): a value an agent used or asked for by its field and the item it is in,
    /// <c>Used DATABASE_URL from .env.newsletter</c> or <c>Asked for SENTRY_DSN</c>; a login the browser filled by its item,
    /// <c>Filled the login for fabrikam.com</c>; a share by the item it shared, <c>Shared .env.newsletter as a link</c>; any other record
    /// by its action, the values it names and where they live.
    /// </summary>
    private static (string Verb, string Subject, string Join, string Place) Words(AuditEntry entry, string action, string secrets, string where, bool stopped)
    {
        var (verb, subject, join, place) = Parts(entry, action, secrets, where, stopped);

        // The space after the verb is the interface face's, so a value in mono starts where a word would.
        return (subject.Length > 0 ? verb + " " : verb, subject, join, place);
    }

    private static (string Verb, string Subject, string Join, string Place) Parts(AuditEntry entry, string action, string secrets, string where, bool stopped)
    {
        var single = entry.Entry.Length > 0 && entry.Entries.Count == 0 && AuditText.Folded(entry) is not { Length: > 0 };

        if (single && entry.Tool.EndsWith("_credential", StringComparison.Ordinal))
        {
            var verb = entry.Granted && !stopped ? "Used" : "Asked for";
            return entry.Field.Length == 0 || Is(entry.Field, "password")
                ? (verb, Title(entry.Entry), string.Empty, string.Empty)
                : (verb, entry.Field, " from ", Title(entry.Entry));
        }

        // A value an agent had the person save, by the field it changed and the item it is in, as a use names both.
        if (single && Is(entry.Tool, AuditTools.Save) && entry.Granted && entry.Field.Length > 0)
        {
            return (entry.Reason.EndsWith(RequestRecords.InPlaceOfAnother, StringComparison.Ordinal) ? "Replaced" : "Changed", entry.Field, " in ", Title(entry.Entry));
        }

        if (single && Is(entry.Tool, AuditTools.Browser) && Is(entry.Field, "fill") && entry.Granted && !stopped)
        {
            return ($"Filled the login for {Title(entry.Entry)}", string.Empty, string.Empty, string.Empty);
        }

        if (Is(entry.Method, "share-created"))
        {
            return (action, UnlessNone(secrets) ?? string.Empty, " as a link", string.Empty);
        }

        return (
            action == _none ? string.Empty : action,
            UnlessNone(secrets) is { } named && named != _namesOnly ? named : string.Empty,
            UnlessNone(where) is null ? string.Empty : " in ",
            UnlessNone(where) ?? string.Empty);
    }

    /// <summary>The person's browser, named by the pairing a browser's line carries as its label: <c>Chrome on studio</c>.</summary>
    private static string InBrowser(AuditEntry entry) => entry.Label.Length > 0 ? entry.Label : Strings.YourBrowser;

    private static string DayWords(DateTime day, DateTime today) =>
        day == today ? Strings.LogDayToday
        : day == today.AddDays(-1) ? Strings.LogDayYesterday
        : day.Year == today.Year ? PersonTime.DayMonth(day)
        : PersonTime.DayMonthYear(day);

    /// <summary>The items a record names, by name: each of a set's, or its one.</summary>
    private static IReadOnlyList<string> ItemsOf(AuditEntry entry) =>
        entry.Entries.Count > 0 ? [.. entry.Entries.Select(Title).Distinct(StringComparer.Ordinal)]
        : entry.Entry.Length > 0 && !Is(entry.Tool, AuditTools.Run) && !Is(entry.Tool, AuditTools.TokenBundle) ? [Title(entry.Entry)]
        : [];

    private static string ActorOf(AuditEntry entry)
    {
        if (IsTokenRun(entry))
        {
            return TokenAuditReason.TryName(entry.Reason, out var name) ? name : "token";
        }

        return entry.Actor switch
        {
            AuditActor.Browser => InBrowser(entry),
            AuditActor.Person => You,
            AuditActor.Agent => entry.Client.Length == 0 ? "unknown agent" : McpClientCatalog.Find(entry.Label)?.DisplayName ?? AgentName(entry.Client),
            AuditActor.Keypaste when entry.Client.Length == 0 => "keypaste",
            _ => entry.Client.Length > 0 ? entry.Client : _none,
        };
    }

    private static bool IsTokenRun(AuditEntry entry) => Is(entry.Method, "token") && Is(entry.Tool, AuditTools.Run);

    /// <summary>An agent by its tool's display name, or by its own.</summary>
    private static string AgentName(string agent) => McpClientCatalog.Find(agent)?.DisplayName ?? agent;

    private static string ActionOf(AuditEntry entry, bool stopped)
    {
        if (Is(entry.Method, "share-created"))
        {
            return "Shared";
        }

        if (Is(entry.Method, "share-revoked"))
        {
            return "Revoked link";
        }

        return entry.Tool switch
        {
            "list_entry_names" => "Listed names",
            AuditTools.Summary => "Looked up, in one line for the day",
            AuditTools.Removed => "Removed older days",
            "run" => entry.Granted && !stopped ? "Ran with" : "Requested",
            AuditTools.AccessChange => AuditText.RulesChange(entry, AgentName(entry.Agent)),
            "terminal_edit" => entry.Granted ? "Changed from a terminal" : "Asked to change from a terminal",
            AuditTools.ItemExists => "Asked from a terminal whether it exists",
            AuditTools.WaitForUnlock => "Waited for the unlock",
            AuditTools.KindChange => "Changed an item's kind",
            AuditTools.EnvFile => entry.Field switch
            {
                "write" => entry.Granted ? "Updated a folder's .env" : "Couldn't update a folder's .env",
                "remove" => entry.Granted ? "Removed a folder's .env" : "Couldn't remove a folder's .env",
                "take" => "Took changes from a folder's .env",
                "on" => "Turned on a folder's .env",
                _ => "Turned off a folder's .env",
            },
            "browser" => entry.Field switch
            {
                "check" => "Checked its pairing",
                "remove" => "Removed a pairing",
                "fill" => entry.Granted && !stopped ? "Filled a login" : "Asked to fill a login",
                // Written by a keypaste that remembered the logins filled on each site.
                "unallow" => "Asks again before filling",
                "list" => "Listed logins by name",
                "code" => entry.Granted && !stopped ? "Filled a one-time code" : "Asked to fill a one-time code",
                "generate" => entry.Granted ? "Generated a password" : "Asked to generate a password",
                "save" => entry.Granted ? "Saved a login" : "Asked to save a login",
                "update" => entry.Granted ? "Updated a password" : "Asked to update a password",
                "draft" => entry.Granted ? "Kept a draft login" : "Asked to keep a draft login",
                "discard" => entry.Granted ? "Removed a draft login" : "Asked to remove a draft login",
                "undo" => entry.Granted ? "Undid a save or update" : "Asked to undo a save or update",
                "trust" => Is(entry.Method, "removed") ? "Stopped allowing a sign-in frame" : entry.Granted ? "Allowed a sign-in frame" : "Asked to allow a sign-in frame",
                _ => entry.Granted ? "Paired a browser" : "Asked to pair",
            },
            AuditTools.Value => entry.Reason.Contains("for one command", StringComparison.Ordinal) ? "Typed a value for one command"
                : entry.Granted ? entry.Origin switch
                {
                    Keypaste.Core.Approval.ValueRequestRules.TypedByThePerson => "Saved a value you typed",
                    Keypaste.Core.Approval.ValueRequestRules.FromAnotherStage => "Used another stage's value",
                    _ => "Linked a field",
                }
                : "Asked for a value",
            AuditTools.Save => entry.Origin.Length > 0
                ? entry.Granted ? "Saved a value it supplied" : "Offered a value it supplied"
                : entry.Granted ? "Saved a value you entered" : "Asked you to save a value",
            AuditTools.Pick => entry.Granted ? "Picked the item a variable uses" : "Asked which item a variable uses",
            "vault_merge" => "Merged another program's save",
            AuditTools.TokenBundle => "Made a bundle",
            "" => _none,
            var tool when tool.EndsWith("_credential", StringComparison.Ordinal) => "Requested",
            var tool => tool,
        };
    }

    private static (string Secrets, string Where) Place(AuditEntry entry)
    {
        // A run or a token names the sets it asked about, which are labels rather than groups.
        string[] sets = Is(entry.Tool, AuditTools.Run) || Is(entry.Tool, AuditTools.TokenBundle)
            ? entry.Entry.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
        var set = sets.Length switch
        {
            0 => null,
            1 => EnvProfileNames.LabelOf(sets[0]),
            _ => UseText.Sets(sets.Length),
        };

        if (AuditText.Folded(entry) is { Length: > 0 } folded)
        {
            return (folded, _none);
        }

        if (entry.Entries.Count > 0)
        {
            var titles = entry.Entries.Select(Title).ToList();
            var groups = entry.Entries.Select(Group).Distinct(StringComparer.Ordinal).ToList();
            var secrets = titles.Count <= 3 ? string.Join(", ", titles) : UseText.Secrets(titles.Count);
            var where = set ?? (groups.Count == 1 ? Readable(groups[0]) : UseText.Groups(groups.Count));

            return (secrets, where);
        }

        if (Is(entry.Tool, "list_entry_names"))
        {
            return (_namesOnly, _none);
        }

        if (set is not null)
        {
            return (_none, set);
        }

        if (entry.Entry.Length == 0)
        {
            return (_none, _none);
        }

        var title = Title(entry.Entry);
        var field = entry.Field.Length == 0 || Is(entry.Field, "password") ? string.Empty : $" · {entry.Field}";

        return (title + field, Readable(Group(entry.Entry)));
    }

    private static (string Result, LogTone Tone) Outcome(AuditEntry entry)
    {
        if (entry.Summary is not null || entry.Removal is not null)
        {
            return (entry.Summary is not null ? "Summary" : "Removed", LogTone.Muted);
        }

        if (Is(entry.Tool, AuditTools.AccessChange) && entry.Reason.StartsWith(RequestRecords.IsStillTheirs, StringComparison.Ordinal))
        {
            return entry.Granted ? ("Yes", LogTone.Ok) : ("Not kept", LogTone.Danger);
        }

        if (Is(entry.Tool, AuditTools.AccessChange) && entry.Reason.StartsWith(RequestRecords.IsNotTheirs, StringComparison.Ordinal))
        {
            return entry.Granted ? ("No", LogTone.Muted) : ("Not kept", LogTone.Danger);
        }

        if (!entry.Granted)
        {
            // Nobody answered, so nobody refused: still a refusal, but not one a person gave. A terminal's
            // edit that asked for what the vault already held was refused by nobody either.
            return entry.Method switch
            {
                "timed-out" => ("No answer", LogTone.Muted),
                "cancelled" when Is(entry.Reason, ApprovalAnswers.StoppedWaiting) => ("Agent stopped waiting", LogTone.Muted),
                "unchanged" => ("Unchanged", LogTone.Muted),
                // Refused without a prompt: the person denied the same name earlier in this unlock (DESIGN screen 8A).
                "name-denied" => ("Refused unasked · until the vault locks", LogTone.Muted),
                _ => ("Denied", LogTone.Danger),
            };
        }

        // The prompt's words: a person allowed it once or for a while, an Always allow row allowed it, or a rule did.
        return entry.Method switch
        {
            "prompt" when entry.Actor == AuditActor.Hook => ("Allowed in this terminal", LogTone.Ok),
            "shell-grant" => ("Loaded again in that terminal", LogTone.Ok),
            "prompt" when Is(entry.Tool, AuditTools.Save) => ("Approved by you", LogTone.Ok),
            "prompt" when entry.Reason.StartsWith(ApproverHandler.KeptForLater, StringComparison.Ordinal) => (Strings.AlwaysAllowed, LogTone.Ok),
            "prompt" when entry.Reason.StartsWith(ApproverHandler.KeptUntilItQuits, StringComparison.Ordinal) => (AllowedUntilItQuits, LogTone.Ok),
            "prompt" when entry.Reason is ApproverHandler.ApprovedUntilLocked or ApproverHandler.PickedUntilLocked || entry.Reason.StartsWith(ApproverHandler.KeptUntilLocked, StringComparison.Ordinal) => (AllowedUntilLock, LogTone.Ok),
            "prompt" => (entry.GrantedSeconds is > 0 and var seconds ? $"Allowed for {Lifetime(TimeSpan.FromSeconds(seconds))}" : Strings.AllowedOnce, LogTone.Ok),
            "always-allowed" => (Strings.AlwaysAllowed, LogTone.Ok),
            "until-locked" => (AllowedUntilLock, LogTone.Ok),
            "until-locked-ended" => ("Ended", LogTone.Muted),
            // policy: released by a policy.toml rule, in a line written before agents had modes.
            "automatic" or "automatic-commands" or "policy" or "exposure" or "allowed" => (Strings.AllowedByRule, LogTone.Ok),
            "narrowing" => ("Narrowed", LogTone.Muted),
            "picked" => ("You picked it in the page", LogTone.Ok),
            "answered" => ("You answered in the page", LogTone.Ok),
            "saved-unasked" => ("Saved by itself", LogTone.Ok),
            "pressed" => (entry.Reason.EndsWith(RequestRecords.OpenTerminalPressed, StringComparison.Ordinal) ? "You pressed Open terminal" : "You pressed Run", LogTone.Ok),
            "continued" => ("Continued your pick", LogTone.Ok),
            "merged" => ("Merged", LogTone.Muted),
            "env-file" => ("Turned on by you", LogTone.Ok),
            "token" => (Strings.TokenResult, LogTone.Info),
            "share-created" => (Strings.Shared, LogTone.Muted),
            "share-revoked" => ("Revoked", LogTone.Muted),
            "removed" => ("Removed", LogTone.Muted),
            "failed" => ("Failed, may have been given", LogTone.Muted),
            "looked-up" => ("Answered", LogTone.Muted),
            _ => (Strings.Allowed, LogTone.Ok),
        };
    }

    private static string? DetailOf(AuditEntry entry, bool verified, string? unsigned, TimeZoneInfo zone)
    {
        var lines = new List<string>();

        if (!verified)
        {
            lines.Add(UnverifiedWords);
        }
        else if (unsigned is not null)
        {
            lines.Add(unsigned);
        }

        if (entry.Asker is { } asker)
        {
            lines.Add(AgentMaker.Of(entry.Label, asker.Signature, asker.Signer).Words);
        }

        if (entry.Reason.Length > 0)
        {
            lines.Add(entry.Reason);
        }

        if (entry.Command.Length > 0)
        {
            lines.Add($"command: {entry.Command}");
        }

        if (entry.ReleasedFrom.Length > 0)
        {
            lines.Add($"released from vault {entry.ReleasedFrom}, not vault {entry.Vault}, which the request named");
        }

        if (entry.Entries.Count > 3)
        {
            lines.Add(string.Join(", ", entry.Entries));
        }

        // A browser's line names the extension's build as its client and the pairing as its label.
        if (entry.Name.Length > 0 && entry.Label.Length > 0 && (entry.ByBrowser || Is(entry.Tool, AuditTools.Browser)))
        {
            lines.Add($"extension {entry.Name}, pairing {entry.Label}");
        }
        else if (entry.Name.Length > 0 && entry.Label.Length > 0 && entry.Actor == AuditActor.Agent)
        {
            lines.Add($"agent {entry.Name}, label {entry.Label}");
        }

        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    /// <summary>A lifetime to the minute, in words: <c>24 hours</c>, <c>7 days</c>, <c>45 minutes</c>.</summary>
    private static string? Lifetime(TimeSpan span)
    {
        var minutes = (int)Math.Round(span.TotalMinutes);

        return minutes switch
        {
            <= 0 => span.TotalSeconds >= 1 ? UseText.Seconds((long)Math.Round(span.TotalSeconds)) : null,
            < 60 => UseText.Minutes(minutes),
            _ when minutes % 1_440 == 0 && minutes >= 2_880 => UseText.Days(minutes / 1_440),
            _ => UseText.Hours((long)Math.Round(minutes / 60.0)),
        };
    }

    private static string Title(string path)
    {
        var slash = path.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private static string Group(string path)
    {
        var slash = path.LastIndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? string.Empty : path[..slash];
    }

    /// <summary>A group as a place: itself, or a dash at the root.</summary>
    private static string Readable(string group) => group.Length == 0 ? _none : group;

    private static bool Is(string text, string wanted) => string.Equals(text, wanted, StringComparison.Ordinal);
}
