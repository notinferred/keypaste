using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Editing;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Audit;

/// <summary>The tool name each kind of agent request is recorded under.</summary>
public static class AuditTools
{
    /// <summary>A listing of entry names.</summary>
    public const string List = "list_entry_names";

    /// <summary>A request for one field of one entry.</summary>
    public const string Credential = "request_credential";

    /// <summary>A command run with released values in its environment: an agent's, or <c>keypaste run --session</c>'s.</summary>
    public const string Run = "run";

    /// <summary>A scoped token's bundle made by 1.0.0's <c>keypaste token bundle</c>, naming the sets it holds; read in old lines, written no more.</summary>
    public const string TokenBundle = "token bundle";

    /// <summary>A change to an agent's settings, from whichever surface asked for it.</summary>
    public const string AccessChange = "access_change";

    /// <summary>A terminal's edit to the vault's items, which the vault's holder asked about and saved.</summary>
    public const string Edit = "terminal_edit";

    /// <summary>A person's change of an item's kind in the app that moved fields between categories of agents' rules.</summary>
    public const string KindChange = "kind_change";

    /// <summary>A terminal's question whether an item it named exists, which the vault's holder answered without asking anybody.</summary>
    public const string ItemExists = "item_exists";

    /// <summary>Another program's save merged with the vault's holder's copy and saved by that holder.</summary>
    public const string Merge = "vault_merge";

    /// <summary>A browser's pairing granted, denied, refused or removed, and a pairing check refused.</summary>
    public const string Browser = "browser";

    /// <summary>An agent's request that the person save a value it never receives.</summary>
    public const string Save = "request_save";

    /// <summary>A request for a value by what it is for, from an agent, a run or the shell hook, which the person may type; never the value.</summary>
    public const string Value = "request_value";

    /// <summary>The person's pick of the item that answers for a variable two items in a stage hold with different values; never a value.</summary>
    public const string Pick = "pick_variable_item";

    /// <summary>An agent's request that the person allow a change to an item, such as moving it to Trash.</summary>
    public const string ItemChange = "request_item_change";

    /// <summary>An agent's search of the items it may be shown.</summary>
    public const string Find = "find_access";

    /// <summary>An agent's linked set: one line per field released, or one for the set refused.</summary>
    public const string Set = "request_linked_set";

    /// <summary>One agent's or one browser pairing's lookups of one UTC day, folded by the vault's owner.</summary>
    public const string Summary = "log_summary";

    /// <summary>Whole days the vault's owner removed from the log.</summary>
    public const string Removed = "log_removed";

    /// <summary>The first line of a log the vault's owner compacted, sealing what it kept.</summary>
    public const string Compaction = "log_compaction";

    /// <summary>An agent's or a terminal's request to a locked vault that waited for its unlock and was refused.</summary>
    public const string WaitForUnlock = "wait_for_unlock";
}

/// <summary>What a browser's line is about, written as its field.</summary>
public enum BrowserAct
{
    /// <summary>A request to pair.</summary>
    Pair = 0,

    /// <summary>A check of a pairing the extension holds.</summary>
    Check = 1,

    /// <summary>The person's removal of a pairing.</summary>
    Remove = 2,

    /// <summary>A login filled in a page, or a matched item refused one.</summary>
    Fill = 3,

    // 4 was the person's removal of a login's "filled on this site before"; its lines still read as "unallow".

    /// <summary>A page's list of its logins by name, which releases nothing that fills.</summary>
    List = 5,

    /// <summary>A password generated at the person's click in a page, kept in the generator history.</summary>
    Generate = 6,

    /// <summary>A new login saved from a page, or a draft made one.</summary>
    Save = 7,

    /// <summary>A login's password updated from a page, the old one kept in its history.</summary>
    Update = 8,

    /// <summary>A draft login kept when a generated password was filled on a sign-up page.</summary>
    Draft = 9,

    /// <summary>A draft login removed when the person cancelled it.</summary>
    Discard = 10,

    /// <summary>The last save or update from a page taken back.</summary>
    Undo = 11,

    /// <summary>A picked login's one-time code filled in a page.</summary>
    Code = 12,

    /// <summary>A paired browser's request to a locked keypaste whose unlock was refused, closed, left to expire or ended by a lock.</summary>
    Unlock = 13,

    /// <summary>The person's trust of a sign-in frame of another site, or its removal.</summary>
    Trust = 14,
}

/// <summary>The audit line of each kind of agent request, built here for every process that writes one.</summary>
/// <remarks>
/// A grant and a denial go through the same builder and the same fields, whichever process records
/// them. Two shapes would be two chances to leave something out of one of them, and the line that
/// matters most to a person reading the log later is the one that says yes. Nothing a builder is
/// given is written as a value: a reply's released set gives the line its entries and its count.
/// </remarks>
public static class RequestRecords
{
    /// <summary>The field a browser's line names for a page's list of its logins by name.</summary>
    internal const string BrowserListField = "list";

    /// <summary>The client a <c>keypaste run --session</c> request is recorded under.</summary>
    public const string SessionRunner = "keypaste run --session";

    /// <summary>Who a change to this computer's agent rules from a terminal is recorded as made by.</summary>
    public const string RulesClient = "keypaste agents";

    /// <summary>The line for a listing of entry names.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="decision">Whether anything was listed.</param>
    /// <param name="method">How that was decided.</param>
    /// <param name="reason">keypaste's own explanation. Trusted text.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Listing(
        AuditClient client,
        AuditDecision decision,
        AuditMethod method,
        string reason,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(exposure);

        return new AuditRecord
        {
            Tool = AuditTools.List,
            Client = client,
            Decision = decision,
            Method = method,
            Reason = reason,
            Exposure = exposure,
            Session = session,
            Vault = vault,
        };
    }

    /// <summary>The line for a listing that named entries.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="count">How many entries the listing named.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Listed(
        AuditClient client,
        int count,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault) =>
        Listing(client, AuditDecision.Granted, AuditMethod.Exposure, Invariant($"listed {count} item names"), exposure, session, vault);

    /// <summary>The line for an agent's search, naming what it searched for and never what it found.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="query">What the agent searched for, as it wrote it.</param>
    /// <param name="decision">Whether anything was searched.</param>
    /// <param name="method">How that was decided.</param>
    /// <param name="reason">keypaste's own explanation. Trusted text.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <returns>The record to append, each part of the query sanitized and capped.</returns>
    public static AuditRecord Finding(
        AuditClient client,
        AccessQuery query,
        AuditDecision decision,
        AuditMethod method,
        string reason,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(exposure);

        return new AuditRecord
        {
            Tool = AuditTools.Find,
            Client = client,
            Args = AuditArgs.ForFind(query),
            Decision = decision,
            Method = method,
            Reason = reason,
            Exposure = exposure,
            Session = session,
            Vault = vault,
        };
    }

    /// <summary>The line for a search that was made, counting the items its reply names.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="query">What the agent searched for, as it wrote it.</param>
    /// <param name="found">The items as the reply carries them.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Found(
        AuditClient client,
        AccessQuery query,
        IReadOnlyList<FoundAccess> found,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(found);

        var linked = found.SelectMany(item => item.Links).Select(link => link.Name)
            .Except(found.Select(item => item.Entry.Listing.Name))
            .Distinct()
            .Count();

        return Finding(client, query, AuditDecision.Granted, AuditMethod.Exposure, Invariant($"found {Count(found.Count, "item")} and linked {linked} more"), exposure, session, vault);
    }

    /// <summary>A credential line's reason, naming the attachment a request asked for, since the line's field says only <c>attachment</c>.</summary>
    /// <param name="attachment">The attachment's name, or null for a field.</param>
    /// <param name="reason">keypaste's own reason.</param>
    /// <returns>The reason, with the attachment's scrubbed name when there is one.</returns>
    public static string Naming(string? attachment, string reason) =>
        attachment is null ? reason : $"{reason}; attachment {EntryNameSanitizer.Sanitize(attachment, _attachmentLength).Text}";

    private const int _attachmentLength = 128;

    /// <summary>The line for a request for one field of one entry.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="entry">The <c>entry</c> argument as the agent wrote it.</param>
    /// <param name="field">The <c>field</c> argument as the agent wrote it, <c>totp</c> for a TOTP code; one a request may not name is recorded as <c>invalid</c>.</param>
    /// <param name="statedReason">The agent's stated reason, verbatim.</param>
    /// <param name="decision">Whether the field was released.</param>
    /// <param name="method">How that was decided.</param>
    /// <param name="reason">keypaste's own explanation. Trusted text.</param>
    /// <param name="resolvedEntry">The entry the owner resolved the argument to, or null when it got no further.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <param name="item">The UUID, as hex, of the one item the owner decided about, which tells it from another of its name; null when it reached none.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Credential(
        AuditClient client,
        string entry,
        string field,
        string statedReason,
        AuditDecision decision,
        AuditMethod method,
        string reason,
        string? resolvedEntry,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault,
        string? item = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(exposure);

        var args = AuditArgs.ForCredentialRequest(entry, CredentialFields.IsRequestable(field) ? EntryNameSanitizer.Sanitize(field, CredentialFields.MaximumFieldLength).Text : null, statedReason);

        // The agent is told to prefer a handle, so the argument is usually an opaque k1_… that
        // answers nothing a reader of the log asks; the name it resolved to does.
        if (resolvedEntry is { Length: > 0 })
        {
            args = args with
            {
                Entry = EntryNameSanitizer.SanitizePath(resolvedEntry, maximumLength: AuditArgs.EntryLength).Text,
                EntryKind = EntryAddressKind.Path,
                Item = item,
            };
        }

        return new AuditRecord
        {
            Tool = AuditTools.Credential,
            Client = client,
            Args = args,
            Decision = decision,
            Method = method,
            Reason = reason,
            Exposure = exposure,
            Session = session,
            Vault = vault,
        };
    }

    /// <summary>The lines of a linked set released: one per field, each naming its item and its place in the set, never a value.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="set">The set's random identifier, which every line shares.</param>
    /// <param name="asked">The fields as the agent named them, the anchor's first.</param>
    /// <param name="statedReason">The agent's stated reason, verbatim.</param>
    /// <param name="released">Each field released, in the order asked.</param>
    /// <param name="reason">keypaste's own explanation. Trusted text.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>One record per field, to append together.</returns>
    public static IReadOnlyList<AuditRecord> SetReleased(
        AuditClient client,
        string set,
        IReadOnlyList<SetItem> asked,
        string statedReason,
        IReadOnlyList<SetField> released,
        string reason,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(released);

        AuditRecord Line(SetField field, int index)
        {
            var line = Credential(client, asked[index].Entry, field.Field, statedReason, AuditDecision.Granted, AuditMethod.Prompt, reason, field.Entry, exposure, session, vault, field.Item);
            return line with { Tool = AuditTools.Set, Args = line.Args with { Set = new AuditSet(set, index + 1, released.Count) } };
        }

        return [.. released.Select(Line)];
    }

    /// <summary>The one line of a linked set refused, naming its first item and every item the owner resolved.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="set">The set's random identifier, or null where the bridge refused it itself.</param>
    /// <param name="asked">The fields as the agent named them, the anchor's first.</param>
    /// <param name="statedReason">The agent's stated reason, verbatim.</param>
    /// <param name="method">How it was refused.</param>
    /// <param name="reason">keypaste's own explanation. Trusted text.</param>
    /// <param name="entries">Each item resolved, as every prompt shows it.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord SetRefused(
        AuditClient client,
        string? set,
        IReadOnlyList<SetItem> asked,
        string statedReason,
        AuditMethod method,
        string reason,
        IReadOnlyList<string> entries,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(entries);

        var first = asked.Count > 0 ? asked[0] : new SetItem(string.Empty, string.Empty);
        var line = Credential(client, first.Entry, first.Field, statedReason, AuditDecision.Denied, method, reason, entries.Count > 0 ? entries[0] : null, exposure, session, vault);

        return line with
        {
            Tool = AuditTools.Set,
            Args = line.Args with { Set = new AuditSet(set, null, asked.Count) },
            Entries = entries.Count > 0 ? [.. entries.Select(entry => EntryNameSanitizer.SanitizePath(entry, maximumLength: AuditArgs.EntryLength).Text)] : null,
        };
    }

    /// <summary>The line for an agent's request to save a value, which names the place and, for a value the agent supplied, that origin; never the value.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="request">Where the value goes and why.</param>
    /// <param name="decision">Granted once it was saved.</param>
    /// <param name="method">How it was decided.</param>
    /// <param name="reason">keypaste's own sentence.</param>
    /// <param name="session">The unlocked session that answered.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Save(AuditClient client, Ipc.SaveRequest request, AuditDecision decision, AuditMethod method, string reason, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(request);

        var record = Credential(client, request.Where, request.Named, request.Reason, decision, method, reason, request.Where, request.Exposure, session, vault);

        // A value the agent supplied is named as the agent's, never shown: a model has seen it.
        return record with { Tool = AuditTools.Save, Origin = request.Supplied ? Approval.SuppliedValuePrompt.OriginOf(SuppliedBy(client)) : null };
    }

    /// <summary>Who an agent-supplied value is recorded as coming from: the agent's label, else the name it gave, sanitized.</summary>
    /// <param name="client">The client.</param>
    /// <returns>The name.</returns>
    public static string SuppliedBy(AuditClient client)
    {
        ArgumentNullException.ThrowIfNull(client);

        return client.Label ?? client.Name ?? "an unnamed agent";
    }

    /// <summary>The line for a request for a value, which names the place and the variable, where the value came from, and never the value.</summary>
    /// <param name="client">Who asked: the agent, <c>keypaste run</c> or the shell hook.</param>
    /// <param name="where">The project and stage, or the item, as asked.</param>
    /// <param name="variable">The variable or field.</param>
    /// <param name="statedReason">The agent's words, hashed and excerpted as every reason is; empty for a run or the hook.</param>
    /// <param name="decision">Granted once something was saved, linked, held for a run or used.</param>
    /// <param name="method">How it was decided.</param>
    /// <param name="reason">keypaste's own sentence.</param>
    /// <param name="resolved">The item that holds it now, by path, or null.</param>
    /// <param name="origin">Where the value came from, such as <see cref="Approval.ValueRequestRules.TypedByThePerson"/>, or null when none was given.</param>
    /// <param name="requester">Which kind of requester asked, recorded apart from any name it gave itself.</param>
    /// <param name="exposure">The asking bridge's globs.</param>
    /// <param name="session">The unlocked session that answered.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Value(
        AuditClient client,
        string where,
        string variable,
        string statedReason,
        AuditDecision decision,
        AuditMethod method,
        string reason,
        string? resolved,
        string? origin,
        Approval.ValueRequester requester,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault)
    {
        var record = Credential(client, where, variable, statedReason, decision, method, reason, resolved ?? where, exposure, session, vault);
        return record with
        {
            Tool = AuditTools.Value,
            Origin = origin,
            Requester = RequesterKind(requester),
            RequesterLabel = requester == Approval.ValueRequester.Agent && Agents.AgentNames.IsNamed(client.Label) ? client.Label : null,
        };
    }

    /// <summary>How a value line's <c>requester</c> names a kind of requester.</summary>
    /// <param name="requester">The requester.</param>
    /// <returns><c>agent</c>, <c>run</c> or <c>hook</c>.</returns>
    public static string RequesterKind(Approval.ValueRequester requester) => requester switch
    {
        Approval.ValueRequester.Run => "run",
        Approval.ValueRequester.Hook => "hook",
        _ => "agent",
    };

    /// <summary>The line for an agent's request to change an item, which names the item and the change, and never a value.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="request">The item, the change and why.</param>
    /// <param name="decision">Granted once the vault holds the change.</param>
    /// <param name="method">How it was decided.</param>
    /// <param name="reason">keypaste's own sentence.</param>
    /// <param name="resolved">The item's path once the owner resolved it, or null.</param>
    /// <param name="item">The item's UUID as hex once resolved, or null.</param>
    /// <param name="session">The unlocked session that answered.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord ItemChange(AuditClient client, Ipc.ItemChangeRequest request, AuditDecision decision, AuditMethod method, string reason, string? resolved, string? item, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(request);

        var record = Credential(client, request.Entry, request.Change, request.Reason, decision, method, reason, resolved, request.Exposure, session, vault, item);
        return record with { Tool = AuditTools.ItemChange };
    }

    /// <summary>The line for an agent's request to run a command.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="asked">The run as the agent asked for it.</param>
    /// <param name="program">The program the command resolved to, or null before it was resolved.</param>
    /// <param name="decision">Whether the values were released.</param>
    /// <param name="method">How that was decided.</param>
    /// <param name="reason">keypaste's own explanation. Trusted text.</param>
    /// <param name="entries">Each entry the run released or asked about, as <see cref="ApprovalPrompt.Shown"/> writes it, or null.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <returns>The record to append, its command cut to <see cref="AuditRecord.CommandLength"/> and its whole argv committed to by hash.</returns>
    public static AuditRecord Run(
        AuditClient client,
        RunArguments asked,
        string? program,
        AuditDecision decision,
        AuditMethod method,
        string reason,
        IReadOnlyList<string>? entries,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(exposure);

        var group = asked.Project is { } project && asked.References is null
            ? EnvProfileNames.SetName(project, asked.Profile ?? EnvProfileNames.Default)
            : null;
        var shown = DisplayTextSanitizer.Sanitize(EnvReleasePrompt.CommandLine(asked.Command), EnvReleasePrompt.MaximumCommandLength).Text;

        return new AuditRecord
        {
            Tool = AuditTools.Run,
            Client = client,
            Args = AuditArgs.ForRun(group, asked.Reason),
            Decision = decision,
            Method = method,
            Reason = reason,
            Exposure = exposure,
            Session = session,
            Vault = vault,
            Entries = entries,
            Command = shown.Length > AuditRecord.CommandLength ? shown[..(AuditRecord.CommandLength - 1)] + "…" : shown,
            CommandSha256 = asked.Command.Count == 0 ? null : AuditRecord.HashOf([program ?? asked.Command[0], .. asked.Command.Skip(1)]),
        };
    }

    /// <summary>The line for an Always allow that lasted until the vault locks and ended.</summary>
    /// <param name="agent">The agent it was given to, its bridge's label.</param>
    /// <param name="entry">The item as every prompt shows it, or its UUID when no live item has it.</param>
    /// <param name="field">What it released within the item.</param>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="reason">Why it ended, and for a pick the name it answered. Trusted text.</param>
    /// <param name="session">The unlocked session it was given in.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord UntilLockedEnded(string agent, string entry, string field, string item, string reason, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(reason);

        return new AuditRecord
        {
            Tool = AuditTools.AccessChange,
            Client = AuditClient.Of("keypaste", CoreInfo.Version, agent),
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(entry, maximumLength: AuditArgs.EntryLength).Text,
                EntryKind = EntryAddressKind.Path,
                Field = EntryNameSanitizer.Sanitize(field, CredentialFields.MaximumFieldLength).Text,
                Item = item,
            },
            Decision = AuditDecision.Granted,
            Method = AuditMethod.UntilLockedEnded,
            Reason = reason,
            Session = session,
            Vault = vault,
        };
    }

    /// <summary>The line for a request to change an agent's settings.</summary>
    /// <param name="client">Who asked: the surface's own name, or the agent's client, with the label of the agent the change is for.</param>
    /// <param name="statedReason">The requester's own reason, verbatim, or empty when it gave none.</param>
    /// <param name="decision">Whether the change took effect.</param>
    /// <param name="method">How that was decided: a person's confirmation, a narrowing applied at once, or a refusal.</param>
    /// <param name="reason">keypaste's own explanation, naming the change. Trusted text.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord AccessChange(
        AuditClient client,
        string statedReason,
        AuditDecision decision,
        AuditMethod method,
        string reason,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(statedReason);
        ArgumentNullException.ThrowIfNull(reason);

        return new AuditRecord
        {
            Tool = AuditTools.AccessChange,
            Client = client,
            Args = statedReason.Length == 0 ? AuditArgs.None : AuditArgs.ForRun(null, statedReason),
            Decision = decision,
            Method = method,
            Reason = reason,
            Session = session,
            Vault = vault,
        };
    }

    /// <summary>The line for the person's pick of which item answers for a variable in one stage, made in a run's prompt; never a value.</summary>
    /// <param name="client">Who the run that needed it was: an agent, <c>keypaste run</c> or the shell hook.</param>
    /// <param name="where">The project and stage.</param>
    /// <param name="variable">The variable.</param>
    /// <param name="decision">Granted once the pick is kept.</param>
    /// <param name="method">How it was decided.</param>
    /// <param name="reason">keypaste's own sentence.</param>
    /// <param name="item">The item picked, by path, or null.</param>
    /// <param name="session">The unlocked session.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Pick(AuditClient client, string where, string variable, AuditDecision decision, AuditMethod method, string reason, string? item, string? session, string? vault)
    {
        var record = Credential(client, where, variable, string.Empty, decision, method, reason, item ?? where, [], session, vault);
        return record with { Tool = AuditTools.Pick };
    }

    /// <summary>The line for the person's pick of one of a clash's holders made outside a run's prompt, in a terminal or in Projects; never a value.</summary>
    /// <param name="client">Where it was made: <c>keypaste run</c> or the app.</param>
    /// <param name="clash">The clash.</param>
    /// <param name="holder">The index of the holder picked.</param>
    /// <param name="madeIn">Where, in keypaste's words, such as <c>Projects</c>.</param>
    /// <param name="session">The unlocked session, or null.</param>
    /// <param name="vault">The vault's identity key, or null.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Pick(AuditClient client, EnvClash clash, int holder, string madeIn, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(clash);

        var item = Editing.TerminalEdit.PathOf(clash.Holders[holder].Source.Entry);
        return Pick(client, $"{clash.Project}/{clash.Stage}", clash.Key, AuditDecision.Granted, AuditMethod.Prompt, $"a person picked {item} to answer for {clash.Key} in this stage, in {madeIn}", item, session, vault);
    }

    /// <summary>The line for the person's Let it ask again, which ends a denial of a name for a requester before the vault locks.</summary>
    /// <param name="requester">Who may ask again: the agent's label, or the client's name.</param>
    /// <param name="where">The project and stage, or the item.</param>
    /// <param name="variable">The variable or field.</param>
    /// <param name="session">The unlocked session.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append, naming no value.</returns>
    public static AuditRecord LetAskAgain(string requester, string where, string variable, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(variable);

        var shownWho = EntryNameSanitizer.Sanitize(requester).Text;
        var shownName = EntryNameSanitizer.Sanitize(variable, CredentialFields.MaximumFieldLength).Text;

        return AccessChange(
            AuditClient.Of("keypaste", CoreInfo.Version, Agents.AgentNames.IsNamed(requester) ? requester : null),
            string.Empty,
            AuditDecision.Granted,
            AuditMethod.RulesChanged,
            $"the person let {shownWho} ask again for {shownName}, which they had denied until the vault locked",
            session,
            vault) with
        {
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(where, maximumLength: AuditArgs.EntryLength).Text,
                EntryKind = EntryAddressKind.Path,
                Field = shownName,
            },
        };
    }

    /// <summary>The line for a person's change of an item's kind that moved fields between categories of agents' rules.</summary>
    /// <param name="client">Where it was made: the app.</param>
    /// <param name="item">The item, by its path.</param>
    /// <param name="to">The kind it was changed to.</param>
    /// <param name="moves">The fields it moved, naming no value.</param>
    /// <param name="confirmed">Whether the person confirmed a prompt naming moves that agents' rules release more freely; otherwise none did.</param>
    /// <param name="session">The unlocked session, or null.</param>
    /// <param name="vault">The vault's identity key, or null.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord KindChange(AuditClient client, EntryName item, ItemKind to, IReadOnlyList<Agents.CategoryMove> moves, bool confirmed, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(moves);

        var moved = string.Join("; ", moves.Select(move => $"{string.Join(", ", move.Fields)} from {Agents.FieldCategories.Shown(move.From)} to {Agents.FieldCategories.Shown(move.To)}"));

        return new AuditRecord
        {
            Tool = AuditTools.KindChange,
            Client = client,
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(Editing.TerminalEdit.PathOf(item), maximumLength: AuditArgs.EntryLength).Text,
                EntryKind = EntryAddressKind.Path,
            },
            Decision = AuditDecision.Granted,
            Method = confirmed ? AuditMethod.Prompt : AuditMethod.Narrowing,
            Reason = EntryNameSanitizer.SanitizeProse($"changed the item's kind to {ItemKinds.Name(to)}, moving {moved}", AuditArgs.ReasonExcerptLength).Text,
            Session = session,
            Vault = vault,
        };
    }

    /// <summary>The line for a terminal's edit.</summary>
    /// <param name="client">Who asked: the command, as <c>keypaste &lt;verb&gt;</c>.</param>
    /// <param name="edit">The edit; only the names the terminal typed are kept, never a value or a name read out of the vault.</param>
    /// <param name="decision">Whether it was made.</param>
    /// <param name="method">How that was decided.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <param name="created">Whether the edit made the item, which a set's own values cannot say.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Edit(
        AuditClient client,
        TerminalEdit edit,
        AuditDecision decision,
        AuditMethod method,
        string? session,
        string? vault,
        bool created = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(edit);

        var (target, field, summary) = edit switch
        {
            AddItem add => (TerminalEdit.PathOf(add.Name), null, "creates the item"),
            SetPassword set when created => (TerminalEdit.PathOf(set.Name), "password", "creates the item with its password"),
            SetPassword set => (TerminalEdit.PathOf(set.Name), "password", "sets the item's password"),
            SetFields fields => (TerminalEdit.PathOf(fields.Name), null, $"sets {Count(fields.Fields.Count, "field")}: {string.Join(", ", fields.Fields.Select(write => write.Name))}"),
            SetDetails details when created => (TerminalEdit.PathOf(details.Name), string.Join(", ", details.Written), $"creates the item with its {Joined(details.Written)}"),
            SetDetails details => (TerminalEdit.PathOf(details.Name), string.Join(", ", details.Written), $"sets the item's {string.Join(", ", details.Written)}"),
            RemoveItem remove => (remove.Item, null, "removes the item"),
            RotatePassword rotate => (TerminalEdit.PathOf(rotate.Name), "password", "replaces the item's password with a generated one"),
            RemoveField remove => (remove.Item, remove.Field, "removes a field"),
            EnvSetKey env => ($"{env.Project}/{env.Environment}", env.Key, "sets a variable"),
            EnvRemoveKey env => ($"{env.Project}/{env.Environment}", env.Key, "removes a variable"),
            EnvPullFile pull => ($"{pull.Project}/{pull.Environment}", null, "imports a .env file"),
            TagItem tag => (tag.Item, null, tag.Tagging ? $"tags the item into {tag.Project}/{tag.Environment}" : $"untags the item from {tag.Project}/{tag.Environment}"),
            AttachFile attach => (TerminalEdit.PathOf(attach.Name), null, $"attaches {attach.Attachment}, {new EntryAttachment(attach.Attachment, attach.Size).SizeText}"),
            RemoveAttachment remove => (remove.Item, null, $"removes the attachment {remove.Attachment}"),
            AddSharedItem add => (add.Title ?? add.Payload.Title, null, "adds an item from a share link"),
            RevokeShare revoke => (string.Empty, null, $"ends share {revoke.Id}"),
            ForgetExpiredShares => (string.Empty, null, "forgets expired share links"),
            CreateShare create => (create.Item, create.Field, $"makes a share link, {Count(create.Views, "view")}, {Sharing.ShareInfo.FormatTtl(create.Ttl)}{(create.Seal == ShareSeal.None ? string.Empty : ", passphrase")}"),
            _ => (string.Empty, null, "an edit"),
        };

        return new AuditRecord
        {
            Tool = AuditTools.Edit,
            Client = client,
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(target, maximumLength: AuditArgs.EntryLength).Text,
                EntryKind = EntryAddressKind.Path,
                Field = field is null ? null : EntryNameSanitizer.Sanitize(field).Text,
            },
            Decision = decision,
            Method = method,
            Reason = EntryNameSanitizer.SanitizeProse($"keypaste {edit.Verb} {summary}", AuditArgs.ReasonExcerptLength).Text,
            Session = session,
            Vault = vault,
        };
    }

    /// <summary>The line for a terminal's question whether an item exists.</summary>
    /// <param name="client">Who asked: <c>keypaste</c> in a terminal.</param>
    /// <param name="name">The item the terminal named, kept as it typed it.</param>
    /// <param name="reply">The answer, or why there was none.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <returns>The record to append: granted and <see cref="AuditMethod.LookedUp"/> for an answer, which releases nothing else.</returns>
    public static AuditRecord ItemLookup(AuditClient client, EntryName name, ItemExistsReply reply, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(reply);

        var said = reply.Exists switch
        {
            true => "it does",
            false => "it does not",
            null => $"not answered: {reply.Reason}",
        };

        return new AuditRecord
        {
            Tool = AuditTools.ItemExists,
            Client = client,
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(TerminalEdit.PathOf(name), maximumLength: AuditArgs.EntryLength).Text,
                EntryKind = EntryAddressKind.Path,
            },
            Decision = reply.Exists is null ? AuditDecision.Denied : AuditDecision.Granted,
            Method = reply.Method,
            Reason = EntryNameSanitizer.SanitizeProse($"a terminal asked whether the item exists: {said}", AuditArgs.ReasonExcerptLength).Text,
            Session = session,
            Vault = vault,
        };
    }

    /// <summary>The line for a merge of another program's save that the vault's holder saved.</summary>
    /// <param name="client">The owner that merged, as <c>keypaste app</c>.</param>
    /// <param name="report">What the merge did, by name and never by value.</param>
    /// <param name="session">The unlocked session the merged copy serves.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>
    /// The record to append: its entries the items changed in both copies and those kept against a deletion, as many as the line holds,
    /// and its reason how many of each.
    /// </returns>
    public static AuditRecord Merge(AuditClient client, VaultMergeReport report, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(report);

        HashSet<string> seen = new(StringComparer.Ordinal);
        List<string> named = [];
        var length = 2;

        foreach (var item in report.Conflicts.Select(conflict => conflict.Item).Concat(report.Kept.Select(kept => kept.Item)))
        {
            var shown = ApprovalPrompt.Shown(item);

            // As the line writes it: escaped, quoted and followed by a comma.
            var cost = System.Text.Json.JsonEncodedText.Encode(shown).EncodedUtf8Bytes.Length + 3;

            if (length + cost <= _mergeEntriesBytes && seen.Add(shown))
            {
                named.Add(shown);
                length += cost;
            }
        }

        List<string> said = [];

        if (report.Conflicts.Count > 0)
        {
            said.Add($"{Count(report.Conflicts.Count, "item")} changed in both copies");
        }

        if (report.Kept.Count > 0)
        {
            said.Add($"{Count(report.Kept.Count, "item")} kept against a deletion");
        }

        var reason = said.Count == 0
            ? "merged another program's save with the changes this copy held, and saved it"
            : $"merged another program's save with the changes this copy held, and saved it: {string.Join("; ", said)}";

        return new AuditRecord
        {
            Tool = AuditTools.Merge,
            Client = client,
            Decision = AuditDecision.Granted,
            Method = AuditMethod.Merged,
            Reason = EntryNameSanitizer.SanitizeProse(reason, _mergeReasonLength).Text,
            Session = session,
            Vault = vault,
            Entries = named,
        };
    }

    /// <summary>The line for a browser's pairing or its check, naming the build and the pairing and never a key.</summary>
    /// <param name="identity">The KeePassXC-Browser build the browser named, written as the client's name by its extension ID.</param>
    /// <param name="pairing">The pairing's name, written as the client's label, or null when there is none to name.</param>
    /// <param name="act">What the line is about, written as its field.</param>
    /// <param name="decision">Whether it was done.</param>
    /// <param name="method">How that was decided.</param>
    /// <param name="reason">keypaste's own words. Trusted text.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord Browser(
        BrowserIdentity identity,
        string? pairing,
        BrowserAct act,
        AuditDecision decision,
        AuditMethod method,
        string reason,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(reason);

        return new AuditRecord
        {
            Tool = AuditTools.Browser,
            Client = AuditClient.Of(identity.Id, null, pairing),
            Args = new AuditArgs
            {
                Field = act switch
                {
                    BrowserAct.Check => "check",
                    BrowserAct.Remove => "remove",
                    BrowserAct.Fill => "fill",
                    BrowserAct.List => BrowserListField,
                    BrowserAct.Generate => "generate",
                    BrowserAct.Save => "save",
                    BrowserAct.Update => "update",
                    BrowserAct.Draft => "draft",
                    BrowserAct.Discard => "discard",
                    BrowserAct.Undo => "undo",
                    BrowserAct.Code => "code",
                    BrowserAct.Unlock => "unlock",
                    BrowserAct.Trust => "trust",
                    _ => "pair",
                },
            },
            Decision = decision,
            Method = method,
            Reason = EntryNameSanitizer.SanitizeProse(reason, AuditArgs.ReasonExcerptLength).Text,
            Session = session,
            Vault = vault,
        };
    }

    /// <summary>The line for one item a browser's fill released or refused, naming the item and the page's origin and never a username or password.</summary>
    /// <param name="identity">The build the browser named.</param>
    /// <param name="pairing">The pairing's name.</param>
    /// <param name="item">The item's path, with its UUID, or null for a fill refused before any item was chosen.</param>
    /// <param name="origin">The page's origin, as <c>scheme://host:port</c>, which the reason names; never a path, query or fragment.</param>
    /// <param name="decision">Whether it was filled.</param>
    /// <param name="method">How that was decided.</param>
    /// <param name="reason">keypaste's own words, completed with the origin. Trusted text.</param>
    /// <param name="session">The unlocked session that answered.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord BrowserFill(
        BrowserIdentity identity,
        string pairing,
        EntryName? item,
        string origin,
        AuditDecision decision,
        AuditMethod method,
        string reason,
        string? session,
        string? vault) =>
        BrowserItem(identity, pairing, BrowserAct.Fill, item, origin, decision, method, reason, session, vault);

    /// <summary>The line for one item a browser's act on a page reached, or was refused, naming the item and the page's origin and never a username, password or code.</summary>
    /// <param name="identity">The build the browser named.</param>
    /// <param name="pairing">The pairing's name.</param>
    /// <param name="act">What the browser asked: a fill, a code, a save, an update, a draft, a discard, an undo or a generated password.</param>
    /// <param name="item">The item's path, with its UUID, or null when none was reached.</param>
    /// <param name="origin">The page's origin, as <c>scheme://host:port</c>, which the reason names; never a path, query or fragment.</param>
    /// <param name="decision">Whether it was done.</param>
    /// <param name="method">How that was decided.</param>
    /// <param name="reason">keypaste's own words, completed with the origin. Trusted text.</param>
    /// <param name="session">The unlocked session that answered.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord BrowserItem(
        BrowserIdentity identity,
        string pairing,
        BrowserAct act,
        EntryName? item,
        string origin,
        AuditDecision decision,
        AuditMethod method,
        string reason,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(origin);

        var line = Browser(identity, pairing, act, decision, method, $"{reason}, on {origin}", session, vault);

        return item is null ? line : line with
        {
            Args = line.Args with
            {
                Entry = EntryNameSanitizer.SanitizePath(Editing.TerminalEdit.PathOf(item), maximumLength: AuditArgs.EntryLength).Text,
                Item = item.Uuid,
            },
        };
    }

    /// <summary>The line for an agent's or a terminal's request that waited for a locked vault and was refused, naming who asked and what as it said them.</summary>
    /// <param name="request">The request, its words already sanitized.</param>
    /// <param name="method">How it ended: <see cref="AuditMethod.TimedOut"/>, <see cref="AuditMethod.Cancelled"/> or <see cref="AuditMethod.VaultLocked"/>.</param>
    /// <param name="why">keypaste's own words. Trusted text.</param>
    /// <returns>The record to append, naming no item and no value.</returns>
    public static AuditRecord Waited(Ownership.UnlockWait request, AuditMethod method, string why)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(why);

        return new AuditRecord
        {
            Tool = AuditTools.WaitForUnlock,
            Client = AuditClient.Of(request.Kind == Ownership.UnlockWaitKind.Terminal ? "terminal" : null, null, request.Requester),
            Args = new AuditArgs { Field = "unlock" },
            Decision = AuditDecision.Denied,
            Method = method,
            Reason = EntryNameSanitizer.SanitizeProse($"did not go on with {request.Asked}: {why}", AuditArgs.ReasonExcerptLength).Text,
            Vault = request.VaultKey,
        };
    }

    /// <summary>The most bytes a merge line's entries take, so the line fits whatever the merge named.</summary>
    private const int _mergeEntriesBytes = AuditLog.MaximumRecordBytes / 2;

    /// <summary>The longest reason a merge line keeps, the agents it names cut short past it.</summary>
    private const int _mergeReasonLength = 4096;

    private static string Joined(IReadOnlyList<string> parts) =>
        parts.Count < 2 ? string.Concat(parts) : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[^1]}";

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : Invariant($"{n} {noun}s");

    /// <summary>How the reason of a line written for Open terminal, pressed in the app, ends; Run's ends in <c>, pressed in the app</c>.</summary>
    public const string OpenTerminalPressed = ", Open terminal pressed in the app";

    /// <summary>The line for a <c>keypaste run --session</c> request.</summary>
    /// <param name="project">The project asked for.</param>
    /// <param name="profile">The profile asked for.</param>
    /// <param name="method">How it was decided.</param>
    /// <param name="reply">The owner's answer; a released set gives the line its entries and its count.</param>
    /// <param name="session">The session the request named.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <param name="confirmedInApp">Whether the request carried the launch pass of a Run started in the app, which a release's reason then names: pressed, or confirmed on its card.</param>
    /// <param name="opensTerminal">Whether what was pressed was Open terminal rather than Run, which a pressed release's reason ends in <see cref="OpenTerminalPressed"/> to say.</param>
    /// <param name="releasedFrom">The identity key of the vault a folder's file released the set from when it is not <paramref name="vault"/>, or null.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord EnvRun(
        string project,
        string profile,
        AuditMethod method,
        EnvReply reply,
        string? session,
        string? vault,
        bool confirmedInApp = false,
        bool opensTerminal = false,
        string? releasedFrom = null) =>
        SetRun(
            new AuditClient(SessionRunner, CoreInfo.Version, null),
            project,
            profile,
            method,
            reply,
            said => !confirmedInApp || reply.Set.Outcome != EnvOutcome.Resolved ? said
                : method == AuditMethod.Pressed ? $"{said}{(opensTerminal ? OpenTerminalPressed : ", pressed in the app")}"
                : $"{said}, confirmed in the app",
            session,
            vault,
            releasedFrom);

    /// <summary>What every shell hook's client starts with, before its shell.</summary>
    public const string ShellHookClient = "keypaste hook ";

    /// <summary>Who a shell's load is recorded as asked by: <c>keypaste hook</c> and the shell's kind.</summary>
    /// <param name="shell">The shell's kind.</param>
    /// <returns>The client name.</returns>
    public static string ShellHook(ShellKind shell) => $"{ShellHookClient}{shell.Wire()}";

    /// <summary>The line for a shell hook's load of a project's stage.</summary>
    /// <param name="shell">The shell's kind, which names the client.</param>
    /// <param name="project">The project asked for.</param>
    /// <param name="stage">The stage asked for.</param>
    /// <param name="method">How it was decided: <see cref="AuditMethod.Prompt"/> for the person's answer, <see cref="AuditMethod.ShellGrant"/> for a load under it.</param>
    /// <param name="reply">The owner's answer; a released set gives the line its entries and its count.</param>
    /// <param name="into">Which shell, as keypaste read it, and the folder, which a release's reason ends in; null when no shell was found.</param>
    /// <param name="session">The session the request named.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <param name="releasedFrom">The identity key of the vault a folder's file released the set from when it is not <paramref name="vault"/>, or null.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord ShellLoad(
        ShellKind shell,
        string project,
        string stage,
        AuditMethod method,
        EnvReply reply,
        string? into,
        string? session,
        string? vault,
        string? releasedFrom = null) =>
        SetRun(
            new AuditClient(ShellHook(shell), CoreInfo.Version, null),
            project,
            stage,
            method,
            reply,
            said => into is null ? said : $"{said}, {into}",
            session,
            vault,
            releasedFrom);

    private static AuditRecord SetRun(
        AuditClient client,
        string project,
        string profile,
        AuditMethod method,
        EnvReply reply,
        Func<string, string> reason,
        string? session,
        string? vault,
        string? releasedFrom)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(reply);

        var released = reply.Set.Outcome == EnvOutcome.Resolved;
        var said = released
            ? $"{reply.Set.Variables.Count} variable(s)"
            : reply.Reason.Length > 0 ? reply.Reason : reply.Set.Refusal;

        return new AuditRecord
        {
            Tool = AuditTools.Run,
            Client = client,
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(
                    $"{EnvConvention.RootGroup}/{project}/{profile}",
                    maximumLength: AuditArgs.EntryLength).Text,
            },
            Decision = released ? AuditDecision.Granted : AuditDecision.Denied,
            Method = method,
            Reason = reason(said),
            Session = session,
            Vault = vault,
            ReleasedFrom = released && !string.Equals(releasedFrom, vault, StringComparison.Ordinal) ? releasedFrom : null,
            Entries = released ? reply.Set.Entries.Select(ApprovalPrompt.Shown).ToList() : null,
        };
    }
}
