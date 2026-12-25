using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Ipc;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;

namespace Keypaste.Core.AuditRecords;

/// <summary>The audit line of each kind of agent request, built here for every process that writes one.</summary>
/// <remarks>
/// A grant and a denial go through the same builder and the same fields, whichever process records
/// them. Two shapes would be two chances to leave something out of one of them, and the line that
/// matters most to a person reading the log later is the one that says yes. Nothing a builder is
/// given is written as a value: a reply's released set gives the line its entries and its count.
/// </remarks>
public static class RequestRecords
{
    /// <summary>The client a <c>keypaste run --session</c> request is recorded under.</summary>
    public const string SessionRunner = "keypaste run --session";

    /// <summary>Who a change to this computer's agent rules from a terminal is recorded as made by.</summary>
    public const string RulesClient = "keypaste agents";

    /// <summary>What a request a terminal left waiting for an unlock is recorded under.</summary>
    internal const string TerminalWaiter = "terminal";

    /// <summary>Where a pick made in the app's Projects is recorded as made.</summary>
    public const string Projects = "Projects";

    /// <summary>Where a pick made while <c>keypaste run</c> holds the vault itself is recorded as made.</summary>
    public const string RunsTerminal = "keypaste run's terminal";

    /// <summary>How the reason of a pick made outside a run's prompt ends, saying where.</summary>
    /// <param name="place">Where, in keypaste's words.</param>
    /// <returns>The ending.</returns>
    internal static string PickedIn(string place) => $", in {place}";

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
            Request = AuditRequest.CurrentOrNew,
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
        Listing(client, AuditDecision.Granted, AuditMethod.Exposure, Invariant($"listed {count} item names"), exposure, session, vault) with { Shown = new AuditShown(count) };

    /// <summary>The line for a listing that named entries, by the process that read them from the vault, which knows each one's ID.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="names">The entries as the reply carries them.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <param name="locates">Whether the bridge asked only to find which vault holds an item, so the agent is shown none of them.</param>
    /// <returns>The record to append, listing the entries by ID and never by name.</returns>
    public static AuditRecord Listed(
        AuditClient client,
        IReadOnlyList<ListedEntry> names,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault,
        bool locates = false)
    {
        ArgumentNullException.ThrowIfNull(names);

        var items = AuditShown.Of(names);
        var line = Listed(client, names.Count, exposure, session, vault);

        return locates
            ? line with { Reason = Invariant($"read {names.Count} item names to find which vault holds an item"), Shown = null, Located = items }
            : line with { Shown = items };
    }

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
            Request = AuditRequest.CurrentOrNew,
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
    /// <returns>The record to append, listing the items by ID where the names carry one, and never by name.</returns>
    public static AuditRecord Found(
        AuditClient client,
        AccessQuery query,
        IReadOnlyList<FoundAccess> found,
        IReadOnlyList<string> exposure,
        string? session,
        string? vault)
    {
        ArgumentNullException.ThrowIfNull(found);

        List<EntryName> names = [.. found.Select(item => item.Entry.Listing.Name)];
        List<EntryName> links = [.. found.SelectMany(item => item.SentLinks).Select(link => link.Name)];
        var linked = links.Except(names).Count();

        return Finding(client, query, AuditDecision.Granted, AuditMethod.Exposure, Invariant($"found {Count(found.Count, "item")} and linked {linked} more"), exposure, session, vault) with
        {
            Shown = AuditShown.Of(names, links),
        };
    }

    /// <summary>The second line of a search of several vaults, saying which of the items one vault's owner sent are in the answer the agent gets.</summary>
    /// <param name="search">The search's own line, whose request, client and query this one carries.</param>
    /// <param name="items">The UUID of each item the answer names.</param>
    /// <returns>The record to append.</returns>
    internal static AuditRecord Answered(AuditRecord search, IReadOnlyList<string> items) =>
        search with
        {
            Reason = Invariant($"the answer to the agent, the best of several vaults, names {Count(items.Count, "item")} of this search"),
            Shown = null,
            Answered = new AuditShown(items.Count) { Items = items },
        };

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
    /// <param name="typed">The field's type and what a release gives, as <see cref="Agents.DecidedRule.Named"/> says it, added to the reason; null when the request reached no field.</param>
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
        string? item = null,
        string? typed = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(exposure);

        var args = AuditArgs.ForCredentialRequest(entry, CredentialFields.IsRequestable(field) ? EntryNameSanitizer.Sanitize(field, CredentialFields.MaximumFieldLength).Text : null, statedReason);

        // The agent is told to prefer a handle, so the argument is usually an opaque k2_… that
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
            Request = AuditRequest.CurrentOrNew,
            Client = client,
            Args = args,
            Decision = decision,
            Method = method,
            Reason = typed is { Length: > 0 } ? $"{reason} [{typed}]" : reason,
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

        var request = AuditRequest.CurrentOrNew;

        AuditRecord Line(SetField field, int index)
        {
            var line = Credential(client, asked[index].Entry, field.Field, statedReason, AuditDecision.Granted, AuditMethod.Prompt, reason, field.Entry, exposure, session, vault, field.Item, field.Typed);
            return line with { Tool = AuditTools.Set, Request = request, Args = line.Args with { Set = new AuditSet(set, index + 1, released.Count) } };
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
    public static AuditRecord Save(AuditClient client, SaveRequest request, AuditDecision decision, AuditMethod method, string reason, string? session, string? vault)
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
    public static AuditRecord ItemChange(AuditClient client, ItemChangeRequest request, AuditDecision decision, AuditMethod method, string reason, string? resolved, string? item, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(request);

        var record = Credential(client, request.Entry, request.Change, request.Reason, decision, method, reason, resolved, request.Exposure, session, vault, item);

        // Allowed on an item's change is only its needs-update tag, which keypaste lets every agent set whatever the rules say.
        return record with { Tool = AuditTools.ItemChange, Decided = method == AuditMethod.Allowed ? AuditDecider.Default : null };
    }

    /// <summary>The line for an agent's request to run a command.</summary>
    /// <param name="client">Who asked.</param>
    /// <param name="asked">The run as the agent asked for it.</param>
    /// <param name="program">The program the command resolved to, or null before it was resolved.</param>
    /// <param name="decision">Whether the values were released.</param>
    /// <param name="method">How that was decided.</param>
    /// <param name="reason">keypaste's own explanation. Trusted text.</param>
    /// <param name="entries">Each entry the run released or asked about, as <see cref="EntryName.Shown"/> writes it, or null.</param>
    /// <param name="exposure">The globs the asking bridge was configured to expose.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <param name="typed">Each variable's type and what its release gives, added to the reason; null when the run reached no variable.</param>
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
        string? vault,
        string? typed = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(exposure);

        var group = asked.Project is { } project && asked.References is null
            ? EnvProfileNames.SetName(project, asked.Profile ?? EnvProfileNames.Default)
            : null;
        var shown = DisplayTextSanitizer.Sanitize(EnvRequestRules.CommandLine(asked.Command), EnvRequestRules.MaximumCommandLength).Text;

        return new AuditRecord
        {
            Tool = AuditTools.Run,
            Request = AuditRequest.CurrentOrNew,
            Client = client,
            Args = AuditArgs.ForRun(group, asked.Reason) with { Place = group is null ? null : new AuditPlace(asked.Project!, asked.Profile ?? EnvProfileNames.Default) },
            Decision = decision,
            Method = method,
            Reason = typed is { Length: > 0 } ? $"{reason} [{typed}]" : reason,
            Exposure = exposure,
            Session = session,
            Vault = vault,
            Entries = entries,
            Command = shown.Length > AuditRecord.CommandLength ? shown[..(AuditRecord.CommandLength - 1)] + "…" : shown,
            CommandSha256 = asked.Command.Count == 0 ? null : AuditRecord.HashOf([program ?? asked.Command[0], .. asked.Command.Skip(1)]),
        };
    }

    /// <summary>The line for an Always allow that lasted until the vault locks and ended.</summary>
    /// <param name="byPerson">Whether the person ended it, rather than keypaste at a lock or a change of rules.</param>
    /// <param name="agent">The agent it was given to, its bridge's label.</param>
    /// <param name="entry">The item as every prompt shows it, or its UUID when no live item has it.</param>
    /// <param name="field">What it released within the item.</param>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="reason">Why it ended, and for a pick the name it answered. Trusted text.</param>
    /// <param name="session">The unlocked session it was given in.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord UntilLockedEnded(bool byPerson, string agent, string entry, string field, string item, string reason, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(reason);

        return new AuditRecord
        {
            Tool = AuditTools.AccessChange,
            Client = AuditClient.Of(byPerson ? AuditActor.Person : AuditActor.Keypaste, "keypaste", CoreInfo.Version, null),
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(entry, maximumLength: AuditArgs.EntryLength).Text,
                EntryKind = EntryAddressKind.Path,
                Field = EntryNameSanitizer.Sanitize(field, CredentialFields.MaximumFieldLength).Text,
                Agent = Changed(agent),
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
    /// <param name="client">Who asked: the person in the app, a terminal, or keypaste itself.</param>
    /// <param name="agent">The agent the change is for, or null when it is for none.</param>
    /// <param name="statedReason">The requester's own reason, verbatim, or empty when it gave none.</param>
    /// <param name="decision">Whether the change took effect.</param>
    /// <param name="method">How that was decided: a person's confirmation, a narrowing applied at once, or a refusal.</param>
    /// <param name="reason">keypaste's own explanation, naming the change. Trusted text.</param>
    /// <param name="session">The unlocked session that answered, or null.</param>
    /// <param name="vault">The vault's identity key, or null when none was named.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord AccessChange(
        AuditClient client,
        string? agent,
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
            Args = (statedReason.Length == 0 ? AuditArgs.None : AuditArgs.ForRun(null, statedReason)) with { Agent = Changed(agent) },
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
    public static AuditRecord Pick(AuditClient client, AuditPlace where, string variable, AuditDecision decision, AuditMethod method, string reason, string? item, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(where);

        var place = $"{where.Project}/{where.Stage}";
        var record = Credential(client, place, variable, string.Empty, decision, method, reason, item ?? place, [], session, vault);
        return record with { Tool = AuditTools.Pick, Args = item is null ? record.Args with { Place = where } : record.Args };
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

        var item = TerminalEdit.PathOf(clash.Holders[holder].Source.Entry);
        return Pick(client, new AuditPlace(clash.Project, clash.Stage), clash.Key, AuditDecision.Granted, AuditMethod.Prompt, $"a person picked {item} to answer for {clash.Key} in this stage{PickedIn(madeIn)}", item, session, vault);
    }

    /// <summary>The line for the person's Let it ask again, which ends a denial of a name for a requester before the vault locks.</summary>
    /// <param name="requester">Who may ask again: the agent's label, or the client's name.</param>
    /// <param name="agent">The requester when it is an agent with a name, or null.</param>
    /// <param name="where">The project and stage, or the item.</param>
    /// <param name="variable">The variable or field.</param>
    /// <param name="session">The unlocked session.</param>
    /// <param name="vault">The vault's identity key.</param>
    /// <returns>The record to append, naming no value.</returns>
    public static AuditRecord LetAskAgain(string requester, string? agent, string where, string variable, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(variable);

        var shownWho = EntryNameSanitizer.Sanitize(requester).Text;
        var shownName = EntryNameSanitizer.Sanitize(variable, CredentialFields.MaximumFieldLength).Text;

        return AccessChange(
            AuditClient.Of(AuditActor.Person, "keypaste", CoreInfo.Version, null),
            agent,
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
                Agent = Changed(agent),
            },
        };
    }

    /// <summary>The line for a person's change of an item's kind that moved fields from one fixed type to another.</summary>
    /// <param name="client">Where it was made: the app.</param>
    /// <param name="item">The item, by its path.</param>
    /// <param name="to">The kind it was changed to.</param>
    /// <param name="moves">The fields it moved, naming no value.</param>
    /// <param name="confirmed">Whether the person confirmed a prompt naming moves that agents' rules release more freely; otherwise none did.</param>
    /// <param name="session">The unlocked session, or null.</param>
    /// <param name="vault">The vault's identity key, or null.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord KindChange(AuditClient client, EntryName item, ItemKind to, IReadOnlyList<Agents.TypeMove> moves, bool confirmed, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(moves);

        var moved = string.Join("; ", moves.Select(move => $"{string.Join(", ", move.Fields)} from {FieldTypes.Words(move.From)} to {FieldTypes.Words(move.To)}"));

        return new AuditRecord
        {
            Tool = AuditTools.KindChange,
            Client = client,
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(TerminalEdit.PathOf(item), maximumLength: AuditArgs.EntryLength).Text,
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
            CreateShare create => (create.Item, create.Field, $"makes a share link, {Count(create.Views, "view")}, {ShareInfo.FormatTtl(create.Ttl)}{(create.Seal == ShareSeal.None ? string.Empty : ", passphrase")}"),
            _ => (string.Empty, null, "an edit"),
        };

        AuditPlace? place = edit switch
        {
            EnvSetKey env => new(env.Project, env.Environment),
            EnvRemoveKey env => new(env.Project, env.Environment),
            EnvPullFile pull => new(pull.Project, pull.Environment),
            _ => null,
        };

        return new AuditRecord
        {
            Tool = AuditTools.Edit,
            Request = AuditRequest.CurrentOrNew,
            Client = client,
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(target, maximumLength: AuditArgs.EntryLength).Text,
                EntryKind = EntryAddressKind.Path,
                Field = field is null ? null : EntryNameSanitizer.Sanitize(field).Text,
                Place = place,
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
            Request = AuditRequest.CurrentOrNew,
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
            var shown = EntryName.Shown(item);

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

    /// <summary>The line for a project folder's <c>.env</c>, written before the act it tells of.</summary>
    /// <param name="client">The app, for what the person pressed, or keypaste itself for an update it made by itself.</param>
    /// <param name="act">What is done.</param>
    /// <param name="done">Whether it is done; false for the line that says the one before it failed.</param>
    /// <param name="file">The file's path.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="names">The variables it is about.</param>
    /// <param name="session">The unlocked session, or null.</param>
    /// <param name="vault">The vault's identity key, or null.</param>
    /// <returns>The record to append.</returns>
    public static AuditRecord EnvFile(AuditClient client, EnvFileAct act, bool done, string file, string project, string stage, IReadOnlyList<string> names, string? session, string? vault)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(names);

        var what = (act, done) switch
        {
            (EnvFileAct.On, true) => "keeps up to date",
            (EnvFileAct.On, false) => "could not turn on",
            (EnvFileAct.Off, true) => "no longer keeps",
            (EnvFileAct.Off, false) => "could not turn off",
            (EnvFileAct.Take, true) => "takes into the vault the changes made by hand to",
            (EnvFileAct.Take, false) => "could not take into the vault the changes made by hand to",
            (EnvFileAct.Remove, true) => "removes",
            (EnvFileAct.Remove, false) => "could not remove",
            (_, true) => "writes",
            _ => "could not write",
        };
        // The log's words hold no backslash, and Windows takes a slash.
        var shown = OperatingSystem.IsWindows() ? file.Replace('\\', '/') : file;
        var about = names.Count == 0 ? string.Empty : $": {string.Join(", ", names)}";

        return new AuditRecord
        {
            Tool = AuditTools.EnvFile,
            Client = client,
            Args = new AuditArgs { Field = act.ToString().ToLowerInvariant() },
            Decision = done ? AuditDecision.Granted : AuditDecision.Denied,
            Method = done ? AuditMethod.EnvFile : AuditMethod.Failed,
            Reason = EntryNameSanitizer.SanitizeProse($"{what} {shown} for {project}/{stage}{about}", _envFileReasonLength).Text,
            Session = session,
            Vault = vault,
        };
    }

    // Room for the path and some hundreds of names, well under a line's cap.
    private const int _envFileReasonLength = 16 * 1024;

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
            Client = AuditClient.Of(act == BrowserAct.Remove || method == AuditMethod.Removed ? AuditActor.Person : AuditActor.Browser, identity.Id, null, pairing),
            Args = new AuditArgs
            {
                Field = act switch
                {
                    BrowserAct.Check => "check",
                    BrowserAct.Remove => "remove",
                    BrowserAct.Fill => "fill",
                    BrowserAct.List => AuditArgs.BrowserListField,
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
                Entry = EntryNameSanitizer.SanitizePath(TerminalEdit.PathOf(item), maximumLength: AuditArgs.EntryLength).Text,
                Item = item.Uuid,
            },
        };
    }

    /// <summary>The line for an agent's, a terminal's or a browser's request that waited for a locked vault and was refused, naming who asked and what as it said them.</summary>
    /// <param name="actor">The kind of party that asked.</param>
    /// <param name="requester">Who asked, already sanitized.</param>
    /// <param name="asked">What it asked for, already sanitized.</param>
    /// <param name="vault">The vault's key the line is recorded under.</param>
    /// <param name="method">How it ended: <see cref="AuditMethod.TimedOut"/>, <see cref="AuditMethod.Cancelled"/> or <see cref="AuditMethod.VaultLocked"/>.</param>
    /// <param name="why">keypaste's own words. Trusted text.</param>
    /// <returns>The record to append, naming no item and no value.</returns>
    public static AuditRecord Waited(AuditActor actor, string requester, string asked, string vault, AuditMethod method, string why)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(why);

        return new AuditRecord
        {
            Tool = AuditTools.WaitForUnlock,
            Request = AuditRequest.CurrentOrNew,
            Client = AuditClient.Of(actor, actor == AuditActor.Terminal ? TerminalWaiter : null, null, requester),
            Args = new AuditArgs { Field = "unlock" },
            Decision = AuditDecision.Denied,
            Method = method,
            Reason = EntryNameSanitizer.SanitizeProse($"did not go on with {asked}: {why}", AuditArgs.ReasonExcerptLength).Text,
            Vault = vault,
        };
    }

    /// <summary>An agent a line says was changed, sanitized and capped as a client's name is, or null when it names none.</summary>
    private static string? Changed(string? agent) =>
        agent is { Length: > 0 } ? EntryNameSanitizer.Sanitize(agent, AuditClient.MaximumTextLength).Text : null;

    /// <summary>The most bytes a merge line's entries take, so the line fits whatever the merge named.</summary>
    private const int _mergeEntriesBytes = AuditLog.MaximumRecordBytes / 2;

    /// <summary>The longest reason a merge line keeps, the agents it names cut short past it.</summary>
    private const int _mergeReasonLength = 4096;

    private static string Joined(IReadOnlyList<string> parts) =>
        parts.Count < 2 ? string.Concat(parts) : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[^1]}";

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : Invariant($"{n} {noun}s");

    /// <summary>How the reason of a line written for Open terminal, pressed in the app, ends; Run's ends in <c>, pressed in the app</c>.</summary>
    public const string OpenTerminalPressed = ", Open terminal pressed in the app";

    /// <summary>How the reason of a line for a run the person confirmed on its card in the app ends.</summary>
    internal const string ConfirmedInApp = ", confirmed in the app";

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
            new AuditClient(confirmedInApp ? AuditActor.Person : AuditActor.Terminal, SessionRunner, CoreInfo.Version, null),
            project,
            profile,
            method,
            reply,
            said => !confirmedInApp || reply.Set.Outcome != EnvOutcome.Resolved ? said
                : method == AuditMethod.Pressed ? $"{said}{(opensTerminal ? OpenTerminalPressed : ", pressed in the app")}"
                : said + ConfirmedInApp,
            session,
            vault,
            releasedFrom);

    /// <summary>What every shell hook's client starts with, before its shell.</summary>
    public const string ShellHookClient = AnyShellHook + " ";

    /// <summary>Who every terminal's shell hook is, when a line names no one shell.</summary>
    internal const string AnyShellHook = "keypaste hook";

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
            new AuditClient(AuditActor.Hook, ShellHook(shell), CoreInfo.Version, null),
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
            Request = AuditRequest.CurrentOrNew,
            Client = client,
            Args = new AuditArgs
            {
                Entry = EntryNameSanitizer.SanitizePath(
                    $"{EnvConvention.RootGroup}/{project}/{profile}",
                    maximumLength: AuditArgs.EntryLength).Text,
                Place = new AuditPlace(project, profile),
            },
            Decision = released ? AuditDecision.Granted : AuditDecision.Denied,
            Method = method,
            Reason = reason(said),
            Session = session,
            Vault = vault,
            ReleasedFrom = released && !string.Equals(releasedFrom, vault, StringComparison.Ordinal) ? releasedFrom : null,
            Entries = released ? reply.Set.Entries.Select(EntryName.Shown).ToList() : null,
            Items = released ? [.. reply.Set.Sources.Select(source => source.Item).OfType<string>().Distinct(StringComparer.Ordinal)] : null,
        };
    }
}
