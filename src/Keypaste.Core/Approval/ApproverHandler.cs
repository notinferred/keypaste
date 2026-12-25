using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// The approver's decision procedure: resolve, re-scope, decide by the field's type, honour a refusal,
/// release under an Allow or ask a human, release one field.
/// </summary>
/// <remarks>
/// <para>
/// It lives in the core with no I/O of its own — no terminal, no dialog, no pipe — so every
/// ordering that matters is reachable from a unit test. What it talks to are four seams: where
/// entries are resolved and read, where names come from, where a human is, and the rules on this
/// computer, which say how each type of field is answered for each agent.
/// </para>
/// <para>
/// <b>The order is the security property.</b> Resolve, then re-check what the bridge lets the agent
/// see, then refuse a Blocked type, then honour a refusal a person just gave, then release under
/// Allow unless the entry is in a protected environment, and only then ask a person; read the field last of all. Reading earlier would put a secret
/// in memory for requests that are about to be refused, and asking earlier would let an agent raise a
/// prompt for an entry it was never allowed to name.
/// </para>
/// <para>
/// A person answers Deny, Allow once or, where offered, Always allow, which lasts until the vault locks or until removed as the
/// rules say. A field's type decides what a release carries, whatever the answer: a one-time code its current code, a Private key or a
/// Passkey nothing unless a rule naming it, confirmed in the app, gives its value. The rules are
/// this computer's, never a vault's, so an agent record a vault carries releases nothing unasked.
/// </para>
/// </remarks>
public sealed partial class ApproverHandler
{
    // Enough for a login or a project's item, without letting one item fill the agent's reply.
    private const int _maximumFieldsNamed = 20;
    private const int _mostPicks = 8;

    private readonly ICredentialSource _source;
    private readonly IEntryNameLister _lister;
    private readonly ApprovalGate _gate;
    private readonly IAgentRules _rules;
    private readonly Action<string>? _narrate;

    // The type each field was asked about under, so a refusal given for one type does not hold back the field once its type changes.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FieldType> _askedAs = new(StringComparer.Ordinal);

    /// <summary>Builds the handler over its four seams.</summary>
    /// <param name="source">Where entries are resolved and one field is read.</param>
    /// <param name="lister">Where names come from. Deliberately not the same seam.</param>
    /// <param name="gate">Where a human is asked, and where the deadline lives.</param>
    /// <param name="rules">The rules every agent's request is decided by; <see cref="IAgentRules.Defaults"/> asks about every value.</param>
    /// <param name="narrate">Optional: a line of running commentary for the operator's terminal.</param>
    /// <exception cref="ArgumentNullException">Any of the four seams is null.</exception>
    public ApproverHandler(
        ICredentialSource source,
        IEntryNameLister lister,
        ApprovalGate gate,
        IAgentRules rules,
        Action<string>? narrate = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(lister);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(rules);

        _source = source;
        _lister = lister;
        _gate = gate;
        _rules = rules;
        _narrate = narrate;
    }

    /// <summary>keypaste's own sentence for a release a person approved and allowed until the vault locks, which the activity log reads.</summary>
    public const string ApprovedUntilLocked = "a person approved this request and allows this item's field to this agent until the vault locks";

    /// <summary>keypaste's own sentence for a pick a person made and gave until the vault locks, which the activity log reads.</summary>
    public const string PickedUntilLocked = "a person picked this item and gives it to this agent for that name until the vault locks";

    /// <summary>Raised, on the thread that changed them, after the rules changed, by a card's answer as by a change made elsewhere.</summary>
    public event EventHandler? RulesChanged;

    /// <summary>Raised, on the thread that answered it, when a person chose Always allow on a card and it could not be kept, with why.</summary>
    public event EventHandler<string>? AlwaysAllowNotKept;

    /// <summary>An entry's UUID as hex, which a line names it by.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>The UUID, or null when it cannot be read.</returns>
    public string? ItemId(EntryName name) => _source.ItemId(name);

    /// <summary>An item a remembered answer names, as every prompt shows it, or null when no live item has that UUID.</summary>
    /// <param name="item">The UUID as hex.</param>
    /// <returns>The item's name now.</returns>
    public string? ItemShown(string item) => _source.ItemNamed(item) is { } name ? EntryName.Shown(name) : null;

    /// <summary>An entry's own tags, as the exposure and the rules for a project read them.</summary>
    /// <param name="name">The entry.</param>
    /// <returns>Its tags, or none when they cannot be read.</returns>
    public IReadOnlyList<string> Tags(EntryName name) => _source.Tags(name);

    /// <summary>The rules on this computer now.</summary>
    /// <param name="rules">The rules, when they could be read.</param>
    /// <param name="problem">Why not, otherwise empty.</param>
    /// <returns>False only when the rules file cannot be read, which refuses every agent request.</returns>
    public bool TryRules([NotNullWhen(true)] out AgentRules? rules, out string problem) => _rules.TryRead(out rules, out problem);

    /// <summary>Why the rules on file are ignored and the defaults hold, or null.</summary>
    public string? RulesIgnored => _rules.Ignored;

    /// <inheritdoc cref="IAgentRules.MovedFrom"/>
    public string? RulesMovedFrom => _rules.MovedFrom;

    /// <summary>Changes the rules as this owner does, sealing what it writes.</summary>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether the rules now hold the change.</returns>
    /// <remarks>Each refusal a person gave for a field ends with a change to what agents may do, so the field is decided by what holds now.</remarks>
    public bool TryChangeRules(Func<AgentRules, AgentRules> change, out string problem)
    {
        ArgumentNullException.ThrowIfNull(change);

        var before = _rules.TryRead(out var held, out _) ? held : null;

        if (!_rules.TryChange(change, out problem))
        {
            return false;
        }

        if (_rules.TryRead(out var after, out _))
        {
            // An expired refusal holds nothing back and IsInCooldown drops it, so only a standing one has its entry resolved.
            _gate.ClearCooldowns(key => _gate.IsInCooldown(key) && Moved(before, after, key));
        }

        RulesChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Starts the ignored rules over as this owner does, once the person said so.</summary>
    /// <param name="said">Why the rules were ignored when the person was asked, or null when they couldn't be read; nothing changes when that is no longer so.</param>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether the rules started over.</returns>
    public bool TryStartOver(string? said, out string problem)
    {
        if (!_rules.TryStartOver(said, out problem))
        {
            return false;
        }

        RulesChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Takes along the rules the vault had at another path, once the person said it moved from there.</summary>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether they hold here now.</returns>
    public bool TryMoveRules(out string problem)
    {
        if (!_rules.TryMove(out problem))
        {
            return false;
        }

        RulesChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Whether a change to the rules moved how a refused field is decided, for any agent; never for a key naming no field, such as a run's.</summary>
    private bool Moved(AgentRules? before, AgentRules after, string cooldownKey)
    {
        var bar = cooldownKey.IndexOf('|', StringComparison.Ordinal);

        if (bar < 0 || before?.Sentences == after.Sentences || !_source.TryResolve(cooldownKey[..bar], out var name, out _))
        {
            return false;
        }

        if (before is null || !_source.TryLink(before.Sentences, out var held, out _) || !_source.TryLink(after.Sentences, out var now, out _))
        {
            return true;
        }

        var subject = RequestSubject.Parse(cooldownKey[(bar + 1)..]);

        return after.Agents.Select(agent => agent.Name).Append(null).Any(label =>
            new[] { AskedFor.Read, AskedFor.Command }.Any(asked => Decided(held, before, label, asked) != Decided(now, after, label, asked)));

        (AccessRule Rule, string? By) Decided(LinkedAccess linked, AgentRules rules, string? label, AskedFor asked)
        {
            var decided = Decide(new AgentAccess(linked, rules, label, [], _gate.Now), asked, name, subject);
            return (decided.Rule, decided.Said?.Id);
        }
    }

    /// <summary>The type that decides one field of an entry, read without reading the field's value.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="field">The field as a request names it.</param>
    /// <returns>Its type, by <see cref="FieldTypes.OfRequest"/>: never looser than its name, its protection or its item's kind says.</returns>
    public FieldType TypeOf(EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        return !CredentialFields.IsRequestWord(field) ? HeldType(name, field)
            : FieldTypes.OfRequest(field, _source.Kind(name), stored: null, isProtected: false) is var fixedType && CredentialFields.IsStandard(field) ? Filling(name, field, fixedType)
            : fixedType;
    }

    /// <summary>The type that decides what a request names within an entry: an attachment's, whatever it is called, or its field's.</summary>
    private FieldType TypeOf(EntryName name, RequestSubject subject) => subject.IsAttachment ? FieldType.File : TypeOf(name, subject.Name);

    /// <summary>The type that decides a custom field an entry holds, whatever its name, by <see cref="FieldTypes.OfCustom"/>.</summary>
    private FieldType HeldType(EntryName name, string field) =>
        Filling(name, field, FieldTypes.OfCustom(field, _source.Kind(name), _source.StoredType(name, field), _source.IsProtected(name, field)));

    /// <summary>A field's type, or a stricter one that its value fills in from another field of the entry.</summary>
    private FieldType Filling(EntryName name, string field, FieldType type) =>
        _source.FilledType(name, field) is { } filled ? FieldTypes.Stricter(type, filled) : type;

    /// <summary>What one agent sees of the open vault and may do in it, read now.</summary>
    /// <param name="label">The bridge's label, or null for an agent without a name.</param>
    /// <param name="line">The patterns its setup line gives the bridge, which limit only an agent without a name.</param>
    /// <param name="access">What decides its request, when it could be read.</param>
    /// <param name="refusal">Why not, otherwise null.</param>
    /// <returns>False when the rules or the vault can't be read, which refuses the request.</returns>
    public bool TryAccess(string? label, IReadOnlyList<string> line, [NotNullWhen(true)] out AgentAccess? access, [NotNullWhen(false)] out CredentialReply? refusal)
    {
        (access, refusal) = (null, null);

        if (!_rules.TryRead(out var rules, out var unusable))
        {
            _narrate?.Invoke($"refused a request: {Unusable(unusable)}");
            refusal = Refused(AuditMethod.Failed, Unusable(unusable));
            return false;
        }

        if (!_source.TryLink(rules.Sentences, out var linked, out var failure))
        {
            refusal = Unresolved(failure);
            return false;
        }

        var read = new AgentAccess(linked, rules, label, line, _gate.Now);

        // With its rules unused, the vault can't tell an agent it once knew from one it never did, so the agent is told what to do about it.
        if (!read.IsConnected && _rules.Ignored is { } ignored)
        {
            refusal = Refused(AuditMethod.NotConnected, $"this agent isn't connected in this vault: {ignored}");
            return false;
        }

        access = read;
        return true;
    }

    /// <summary>How an agent's request for one field or attachment of an entry is decided, and what a release of it carries.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="asked">What it asks to do with it.</param>
    /// <param name="name">The entry.</param>
    /// <param name="subject">The field as a request names it, or the attachment.</param>
    /// <param name="place">The environment it is asked for in, or null when none was named.</param>
    /// <param name="hasValue">For a save, whether the vault holds a value for the key; null, for nobody looked, counts as yes.</param>
    /// <returns>The decision.</returns>
    /// <remarks>
    /// A type this computer recorded and that is stricter than the one the vault stores now is weighed too, and the stricter answer and the
    /// stricter release form are taken apart, so neither type's looser half decides (T-77).
    /// </remarks>
    public DecidedRule Decide(AgentAccess access, AskedFor asked, EntryName name, RequestSubject subject, AskedPlace? place = null, bool? hasValue = null)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(subject);

        return Decide(access, asked, name, subject, TypeOf(name, subject), subject.IsAttachment || CredentialFields.IsRequestWord(subject.Name), place, hasValue);
    }

    /// <summary>How one text variable of a run's set is decided for one agent: its own field, even one called <c>totp</c> or <c>attachment</c>.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="name">The entry holding it.</param>
    /// <param name="field">A standard field, or a custom field by its name.</param>
    /// <param name="place">The environment it is asked for in, or null when none was named.</param>
    /// <returns>The decision.</returns>
    public DecidedRule DecideVariable(AgentAccess access, EntryName name, string field, AskedPlace? place)
    {
        ArgumentNullException.ThrowIfNull(field);

        return CredentialFields.IsStandard(field)
            ? Decide(access, AskedFor.Command, name, field, place)
            : Decide(access, AskedFor.Command, name, field, HeldType(name, field), isWord: false, place);
    }

    private DecidedRule Decide(AgentAccess access, AskedFor asked, EntryName name, RequestSubject subject, FieldType type, bool isWord, AskedPlace? place, bool? hasValue = null)
    {
        var item = _source.ItemId(name);
        var decided = As(type);
        var recorded = item is null || subject.IsAttachment || isWord ? null : access.Rules.ConfirmedFor(item, subject.Name);

        if (recorded is { } confirmed && confirmed != type)
        {
            var held = As(confirmed);
            var stricter = DecidedRule.Strictness(held.Rule) > DecidedRule.Strictness(decided.Rule) ? held : decided;
            var release = FieldTypes.Strictness(held.Release) > FieldTypes.Strictness(decided.Release) ? held.Release : decided.Release;

            if (stricter.Rule != decided.Rule || release != decided.Release)
            {
                decided = stricter with { Release = release, Unconfirmed = true, Type = type };
            }
        }

        // A type recorded as a secret holds a mark on what the vault now stores as plain back until the person confirms the change.
        if (access.Rules.AsksUnlessBlocked || (recorded is { } known && FieldTypes.Strictness(known) > FieldTypes.Strictness(type)))
        {
            decided = decided with { Unconfirmed = true };
        }

        return !decided.Unconfirmed && !isWord && !subject.IsAttachment && _source.IsNotSecret(name, subject.Name) ? As(type, isNotSecret: true) : decided;

        DecidedRule As(FieldType kind, bool isNotSecret = false) => Ruled(access, asked, name, subject, kind, place, isNotSecret, hasValue);
    }

    /// <summary>How the sentences decide one field as a type, whatever this computer recorded of it.</summary>
    private DecidedRule Ruled(AgentAccess access, AskedFor asked, EntryName name, RequestSubject subject, FieldType type, AskedPlace? place, bool isNotSecret, bool? hasValue = null)
    {
        var decided = Of(new RuledType(type));

        // A command never gets a setup key, only the code it makes now; what is done to a whole item is done to its setup key too.
        if (type == FieldType.OneTimeCode && asked is AskedFor.Read or AskedFor.Trash or AskedFor.DeleteForever)
        {
            var setupKey = Of(new RuledType(type, SetupKey: true));

            return asked == AskedFor.Read
                ? setupKey.Rule == AccessRule.Block ? decided : setupKey
                : setupKey.Rule == AccessRule.Block || decided.Rule == AccessRule.Allow ? setupKey : decided;
        }

        return decided;

        DecidedRule Of(RuledType kind) => access.Decide(
            asked,
            new AskedKey(subject.Name, name.Title, _source.ItemId(name), subject, kind) { Folder = name.GroupPath, IsNotSecret = isNotSecret },
            place,
            hasValue);
    }

    /// <summary>
    /// How a field whose value is a reference is decided: as the field asked for where it is asked for, as every reference it leads through
    /// and as its source, the strictest answer of them all, each for the kind of value and in the form the source gives.
    /// </summary>
    /// <param name="access">What decides.</param>
    /// <param name="asked">What it asks to do with it.</param>
    /// <param name="name">The entry holding the field asked for.</param>
    /// <param name="field">That field.</param>
    /// <param name="source">Where it leads.</param>
    /// <param name="place">The environment it is asked for in, or null when none was named.</param>
    /// <returns>The decision.</returns>
    public DecidedRule DecideReference(AgentAccess access, AskedFor asked, EntryName name, string field, ReferenceSource source, AskedPlace? place = null)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(source);

        var decided = Decide(access, asked, source.Item, source.Field);
        var isNotSecret = _source.IsNotSecret(source.Item, source.Field);

        foreach (var (item, held, at) in Links(source).Select(link => (link.Item, link.Field, At: (AskedPlace?)null)).Prepend((name, field, place)))
        {
            var said = Ruled(access, asked, item, RequestSubject.OfField(held), decided.Target.Type, at, !decided.Unconfirmed && (isNotSecret || _source.IsNotSecret(item, held)));

            if (DecidedRule.Strictness(said.Rule) > DecidedRule.Strictness(decided.Rule))
            {
                decided = said with { Release = decided.Release, Unconfirmed = decided.Unconfirmed, Type = decided.Type };
            }
        }

        return decided;
    }

    /// <summary>Whether an agent sees where a reference leads, and every reference on the way.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="source">Where it leads.</param>
    /// <returns>Whether it does.</returns>
    public bool Reaches(AgentAccess access, ReferenceSource source)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(source);

        var links = Links(source);
        return links.Count == source.Through.Count && links.Append((source.Item, source.Field)).All(link => access.Permits(link.Item, _source.Tags(link.Item), link.Field));
    }

    /// <summary>The references between a field asked for and its source, without one whose item is gone meanwhile.</summary>
    private List<(EntryName Item, string Field)> Links(ReferenceSource source) =>
        [.. source.Through.Select(step => (Item: _source.ItemNamed(step.Item), step.Field)).Where(link => link.Item is not null).Select(link => (link.Item!, link.Field))];

    /// <summary>How something done to a whole item is decided: the strictest answer for its password and for each field and file it holds, by the kind each is.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="asked">What is asked for.</param>
    /// <param name="name">The item, with its UUID.</param>
    /// <returns>The decision.</returns>
    internal DecidedRule DecideItem(AgentAccess access, AskedFor asked, EntryName name) =>
        access.Linked.Named(name, []).SelectMany(held => held.Subjects).Distinct()
            .Select(subject => subject.IsAttachment ? Decide(access, asked, name, subject) : Decide(access, asked, name, subject, HeldType(name, subject.Name), isWord: false, place: null))
            .Prepend(Decide(access, asked, name, SaveRequestRules.Password))
            .MaxBy(decided => DecidedRule.Strictness(decided.Rule));

    /// <summary>How a value the vault does not hold is decided: as a Secret, never looser, since it has no type yet.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="name">The item it is to be kept on, which may not be made yet.</param>
    /// <param name="field">The field it is to be kept in.</param>
    /// <param name="place">The environment it is for, or null for a field of an item.</param>
    /// <returns>The decision.</returns>
    public DecidedRule DecideMissing(AgentAccess access, EntryName name, RequestSubject field, AskedPlace? place)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        return Ruled(access, AskedFor.Add, name, field, FieldType.Secret, place, isNotSecret: false);
    }

    /// <summary>Where a field whose whole value is a reference leads, as a run's set decides it: the source, or why it leads nowhere.</summary>
    /// <param name="name">The entry holding the field.</param>
    /// <param name="field">The field as a request names it.</param>
    /// <param name="source">The source, when the field holds a reference that reached one; otherwise null.</param>
    /// <param name="refusal">Why it leads nowhere keypaste releases, or why the vault could not be read, completing a sentence about the field; otherwise null.</param>
    public void Follow(EntryName name, string field, out ReferenceSource? source, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        if (!_source.TryFollow(name, field, out source, out refusal, out var failure))
        {
            source = null;
            refusal = $"could not be read: {Explain(failure)}";
        }
    }

    /// <summary>Which entry names may be shown to an agent: those its bridge's exposure reaches.</summary>
    /// <param name="request">The exposure the bridge is configured with, and its label.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The names, or the reason there are none.</returns>
    public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Complete on all three paths: this handler hands on every name the lister gave it, and a
        // refusal that names nothing has left nothing out. What one frame can carry is decided in
        // ApproverProtocol, which is the only place that knows what a name costs to encode.
        if (!TryAccess(request.ClientLabel, request.Exposure, out var sight, out var unread))
        {
            return ValueTask.FromResult(new NamesReply(false, [], unread.Reason, true) { Refusal = unread.Method });
        }

        if (!_lister.TryList(sight, out var names, out var failure))
        {
            return ValueTask.FromResult(
                IsStale(failure)
                    ? new NamesReply(false, [], Stale(failure, "a listing"), true) { Refusal = AuditMethod.VaultChanged }
                    : new NamesReply(false, [], Explain(failure), true));
        }

        List<ListedEntry> seen =
        [
            .. names
                .Select(entry => (Entry: entry, Reach: sight.Reach(entry.Name, entry.Tags)))
                .Where(listed => listed.Reach != ExposureReach.None)
                .Select(listed => listed.Entry.Within(listed.Reach)),
        ];

        return ValueTask.FromResult(new NamesReply(true, seen, string.Empty, true));
    }

    /// <summary>Searches the items its bridge's exposure reaches, linking each only to others it reaches.</summary>
    /// <param name="request">What to search for, the exposure the bridge is configured with, and its label.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The best items after those passed over, at most <see cref="FindRequest.Limit"/>, with how many matched, or the reason there are none.</returns>
    public ValueTask<FindReply> FindAsync(FindRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryAccess(request.ClientLabel, request.Exposure, out var sight, out var unread))
        {
            return ValueTask.FromResult(new FindReply(false, [], unread.Reason, true) { Refusal = unread.Method });
        }

        var query = request.Query;

        if (query.IsEmpty)
        {
            return ValueTask.FromResult(
                new FindReply(false, [], "a search names text, a host, a kind, a related item or a project", true) { Refusal = AuditMethod.InvalidRequest });
        }

        if (!_lister.TryIndex(sight, Shown(sight), out var index, out var failure))
        {
            return ValueTask.FromResult(
                IsStale(failure)
                    ? new FindReply(false, [], Stale(failure, "a search"), true) { Refusal = AuditMethod.VaultChanged }
                    : new FindReply(false, [], Explain(failure), true));
        }

        var admitted = AccessIndex.Admitted(index, sight);

        var page = AccessIndex.Find(admitted, query, request.Limit);

        return ValueTask.FromResult(new FindReply(true, page.Found, string.Empty, page.Passed + page.Found.Count >= page.Matched)
        {
            Matched = page.Matched,
            Passed = page.Passed,
            Projects = AccessIndex.Projects(page.Found, admitted),
        });
    }

    /// <summary>Which values a search shows this agent: those it could read without asking.</summary>
    internal Func<EntryName, string, bool> Shown(AgentAccess access) => (name, field) =>
        string.Equals(field, "username", StringComparison.Ordinal)
            ? access.Decide(AskedFor.Read, new AskedKey(field, name.Title, name.Uuid, field, new RuledType(FieldType.Text)), null).Rule == AccessRule.Allow
            : Decide(access, AskedFor.Read, name, field).Rule == AccessRule.Allow;

    /// <summary>Decides one credential request, asking a human if its field's type and the rules say to.</summary>
    /// <param name="request">What the agent asked for.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The decision, and the field value on the one path that has one.</returns>
    public async ValueTask<CredentialReply> RequestAsync(
        CredentialRequest request,
        string connectionId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (CredentialRequestRules.Check(request.Entry, request.Field, request.Attachment, request.Reason) is { } problem)
        {
            return Refused(AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}");
        }

        if (!TryAccess(request.ClientLabel, request.Exposure, out var access, out var unread))
        {
            return unread;
        }

        if (!_source.TryResolve(request.Entry, out var name, out var failure))
        {
            if (failure == CredentialFailure.Ambiguous && _source.TryChoose(request.Entry, out var items, out failure))
            {
                return await PickAsync(request, access, items, connectionId, cancellationToken).ConfigureAwait(false);
            }

            return Unresolved(failure);
        }

        return await DecideAsync(request, access, name, connectionId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Releases the item's field a person chose among a value prompt's suggestions with Use this, as an approved request for it is released:
    /// the person's click is the answer, so nobody is asked again, but everything else is checked again now, after it. The item is found
    /// by its ID, never its path; the field must be one an agent may ever be given; an agent must see it and no never may cover it; and the read is of the saved file, with
    /// placeholders filled as any release fills them.
    /// </summary>
    /// <param name="request">The field as a request for it, with the asking agent's label, or none for a run or the hook.</param>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="forAgent">Whether an agent asked, whose sentences apply; a run or the hook is the person's own terminal.</param>
    /// <param name="cancellationToken">Withdraws it.</param>
    /// <returns>The release, or why not.</returns>
    public CredentialReply ReleaseChosen(CredentialRequest request, string item, bool forAgent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(item);

        if (!ExistingValues.IsOffered(request.Field))
        {
            return Refused(AuditMethod.InvalidRequest, "that field is never given to an agent or a command");
        }

        if (!TryAccess(request.ClientLabel, request.Exposure, out var access, out var unread))
        {
            return unread;
        }

        if (_source.ItemNamed(item) is not { } name)
        {
            return Refused(AuditMethod.VaultChanged, "the item the person chose is no longer in the vault, or no longer one item");
        }

        var display = EntryName.Shown(name);

        if (!forAgent && _source.RequiresLiveApproval(name))
        {
            return Refused(AuditMethod.VaultChanged, "the item the person chose is now in a protected stage, which is asked about only in its own prompt", display) with { Item = item };
        }

        if (forAgent && !access.Permits(name, _source.Tags(name), request.Field))
        {
            return Refused(AuditMethod.OutOfScope, "the item is outside what this agent can see") with { Item = item };
        }

        // A person's own run or hook has no agent's sentences, and still gets no private key or passkey.
        var decided = Decide(access, AskedFor.Read, name, Subject(request));

        if (decided.Rule == AccessRule.Block && (forAgent || decided.Target.NamedOnly))
        {
            return Refused(AuditMethod.Blocked, Blocked(decided), display) with { Item = item, Typed = decided.Named, Decided = AuditDecider.Of(decided) };
        }

        var client = ApprovalPrompt.For(request.ClientName, name, Subject(request).Shown, request.Reason, request.ClientLabel).Client;
        return Answered(
            request,
            name,
            item,
            display,
            CooldownKey(name, Subject(request)),
            client,
            ApprovalAnswer.ApprovedOnce,
            string.Empty,
            "a person chose this item's field in a value prompt's suggestions",
            decided,
            cancellationToken);
    }

    /// <summary>A request that named no single item refused, saying why.</summary>
    /// <remarks>
    /// A name that resolves to nothing and one outside what the agent sees get the same answer:
    /// telling them apart would let an agent enumerate entries in parts of the vault it was
    /// never allowed to see (THREATS.md T-4). The audit line's reason still records which.
    /// </remarks>
    private CredentialReply Unresolved(CredentialFailure failure) => failure switch
    {
        CredentialFailure.VaultLocked => Refused(AuditMethod.VaultLocked, "no vault is unlocked"),
        _ when IsStale(failure) => Refused(AuditMethod.VaultChanged, Stale(failure, "a request")),
        _ => Refused(AuditMethod.OutOfScope, Explain(failure)),
    };

    /// <summary>The cooldown key for one field of one item, the same whether it was named by a handle, by its path or by a run.</summary>
    internal string CooldownKey(EntryName name, RequestSubject subject) =>
        ApprovalGate.FieldKey(EntryHandle.OfItem(name.Uuid is null && _source.ItemId(name) is { } item ? name with { Uuid = item } : name) ?? PathKey(name), subject);

    /// <summary>What a cooldown holds back for a name whose item could not be read: its path, less the mark that ends a key's item.</summary>
    private static string PathKey(EntryName name) => TerminalEdit.PathOf(name).Replace('|', '/');

    /// <summary>Whether the bridge lets the agent name this field of this item.</summary>
    private bool Reaches(AgentAccess sight, EntryName name, string field) =>
        sight.Permits(name, _source.Tags(name), field);

    /// <summary>Why a request for a field none of these items holds is refused before a person is asked, naming the fields the agent may ask for instead; null when one holds it.</summary>
    private string? Lacking(AgentAccess sight, IReadOnlyList<EntryName> names, string field)
    {
        List<string> others = [];

        foreach (var name in names)
        {
            if (_source.Holds(name, field, out var fields))
            {
                return null;
            }

            var tags = _source.Tags(name);
            others.AddRange(fields.Where(other => sight.Permits(name, tags, other)));
        }

        List<string> named = [.. others.Distinct(StringComparer.Ordinal).Select(other => EntryNameSanitizer.Sanitize(other, CredentialFields.MaximumFieldLength).Text)];
        var more = named.Count > _maximumFieldsNamed ? string.Create(CultureInfo.InvariantCulture, $" and {named.Count - _maximumFieldsNamed} more") : string.Empty;

        return named.Count == 0
            ? "the item has no value in that field, and none this agent may ask for"
            : $"the item has no value in that field; it has {string.Join(", ", named.Take(_maximumFieldsNamed))}{more}";
    }

    /// <summary>Decides a request one item answers to, from the re-check of what the agent can see on.</summary>
    /// <remarks>
    /// A field whose whole value is a reference is decided as itself and as its source (<see cref="DecideReference"/>) and its source is read,
    /// as one credential, and the prompt and the log line name both fields. The agent must see both items. A reference that leads nowhere is
    /// refused, never released as its text (law 7).
    /// </remarks>
    private async ValueTask<CredentialReply> DecideAsync(
        CredentialRequest request,
        AgentAccess sight,
        EntryName name,
        string connectionId,
        CancellationToken cancellationToken,
        Referred? referred = null)
    {
        // The re-check that makes handles safe. The bridge can test a path against its globs
        // before forwarding, but it cannot resolve a handle or read a tag without the vault, so
        // without this a handle would be the way around what the agent may see.
        var reach = sight.Reach(name, _source.Tags(name));

        if (reach == ExposureReach.None)
        {
            return Refused(AuditMethod.OutOfScope, "the item is outside what this agent can see");
        }

        if (!sight.Permits(name, _source.Tags(name), request.Field))
        {
            return Refused(AuditMethod.OutOfScope, _onlyPart);
        }

        // The current code is no field, so a text field called totp that holds a reference never answers for it.
        if (referred is null && request.Attachment is null && request.Field != CredentialFields.Totp)
        {
            if (!_source.TryFollow(name, request.Field, out var source, out var broken, out var unread))
            {
                return Unresolved(unread);
            }

            if (broken is not null)
            {
                var shown = EntryName.Shown(name);
                var reason = $"the item's {EntryNameSanitizer.Sanitize(request.Field).Text} {broken}";
                _narrate?.Invoke($"refused {shown}: {reason}");
                return Refused(AuditMethod.Unfillable, reason, shown) with { Item = _source.ItemId(name) };
            }

            if (source is { Field: "title" })
            {
                return Refused(AuditMethod.Unfillable, $"the item's {EntryNameSanitizer.Sanitize(request.Field).Text} is a reference to an item's title, which keypaste gives an agent by listing it, not as a field", EntryName.Shown(name)) with { Item = _source.ItemId(name) };
            }

            if (source is not null)
            {
                var through = new Referred(name, request.Field, source);

                if (!Reaches(sight, source))
                {
                    return Refused(AuditMethod.OutOfScope, $"the field is a reference to {source.Shown}, which this agent can't reach", EntryName.Shown(name)) with { Item = _source.ItemId(name) };
                }

                var reply = await DecideAsync(request with { Field = source.Field }, sight, source.Item, connectionId, cancellationToken, through).ConfigureAwait(false);

                // The line names the field asked for, and in its reason the source that decided it.
                return reply with { Entry = EntryName.Shown(name), Item = _source.ItemId(name), Typed = through.Naming(reply.Typed) };
            }
        }

        var display = EntryName.Shown(name);
        var itemId = _source.ItemId(name);

        var subject = Subject(request);
        var decided = referred is null ? Decide(sight, AskedFor.Read, name, subject) : DecideReference(sight, AskedFor.Read, referred.Name, referred.Field, referred.Source);

        if (referred is not null)
        {
            display = referred.Display;
        }

        if (decided.Rule == AccessRule.Block)
        {
            var blocked = Blocked(decided);
            _narrate?.Invoke($"refused {display}: {blocked}");
            return Refused(AuditMethod.Blocked, blocked, display) with { Item = itemId, Typed = decided.Named, Decided = AuditDecider.Of(decided) };
        }

        // After a Block, whose refusal says nothing about whether the field is there.
        if (referred is null && request.Attachment is null && Lacking(sight, [name], request.Field) is { } lacking)
        {
            return Refused(AuditMethod.InvalidRequest, lacking, display) with { Item = itemId };
        }

        var cooldownKey = CooldownKey(name, subject);

        // A refusal answered a question about the field's type then; a field typed otherwise since is a new question.
        if (_askedAs.TryGetValue(cooldownKey, out var askedAs) && askedAs != decided.Type)
        {
            _gate.ClearCooldowns(key => string.Equals(key, cooldownKey, StringComparison.Ordinal));
            _askedAs.TryRemove(cooldownKey, out _);
        }

        // Before Allow, not after. A person who refused this exact request a moment ago has said something more
        // specific and more recent than the rule that held then; only changing that rule ends the refusal.
        if (_gate.IsInCooldown(cooldownKey))
        {
            _narrate?.Invoke($"refused {display}: {Explain(ApprovalAnswer.Cooldown)}");
            return Refused(AuditMethod.Cooldown, Explain(ApprovalAnswer.Cooldown), display) with { Item = itemId, Typed = decided.Named };
        }

        if (decided.Rule == AccessRule.Allow)
        {
            return Unasked(request, name, itemId, display, cooldownKey, Allowed(decided), AllowedBy(decided), AuditDecider.Of(decided), decided, cancellationToken);
        }

        var lasts = sight.Rules.AlwaysAllowLasts;
        List<(string? Item, RequestSubject Field)> asked = [(itemId, subject)];

        // A yes for the source alone would leave the field asked for, and each reference on the way, asking again.
        if (referred is not null)
        {
            asked.Add((_source.ItemId(referred.Name), RequestSubject.OfField(referred.Field)));
            asked.AddRange(Links(referred.Source).Select(link => (_source.ItemId(link.Item), RequestSubject.OfField(link.Field))));
        }

        var offersAlways = asked.TrueForAll(each => MayAlways(sight, each.Item, decided));
        var prompt = ApprovalPrompt.For(request.ClientName, referred?.Name ?? name, referred?.Asked ?? Subject(request).Shown, request.Reason, request.ClientLabel) with
        {
            Item = itemId,
            OffersAlways = offersAlways,
            AlwaysLasts = lasts,
            Typed = decided.Named,
        };
        _askedAs[cooldownKey] = decided.Type;
        var answer = await _gate.AskAsync(cooldownKey, prompt, cancellationToken, ApprovalGate.Asker(request.ClientLabel, connectionId)).ConfigureAwait(false);
        var unremembered = answer == ApprovalAnswer.AlwaysAllowed ? Keep(sight, [.. asked.Select(each => (each.Item!, each.Field))], lasts) : null;
        SayNotKept(unremembered);
        var approved = (answer, lasts, unremembered) switch
        {
            (not ApprovalAnswer.AlwaysAllowed, _, _) => "a person approved this one request",
            (_, AlwaysAllowLasts.UntilLocked, null) => ApprovedUntilLocked,
            (_, _, null) => "a person approved this request and always allows this item's field to this agent",
            _ => $"a person approved this one request; keypaste could not keep Always allow: {unremembered}",
        };

        return Answered(request, name, itemId, display, cooldownKey, prompt.Client, answer, Lasting(answer, lasts, unremembered), approved, decided, cancellationToken);
    }

    /// <summary>Whether the card may offer Always allow: for an agent with a name, in a vault the person has said which it is, and never for a kind a yes must name.</summary>
    private static bool MayAlways(AgentAccess access, string? item, DecidedRule decided) =>
        access.Who.Name is not null && item is not null && !decided.Target.NamedOnly && access.Linked.Vault is not null;

    /// <summary>Keeps a person's Always allow as a sentence for this agent and each field it was asked about, with the name it settles when the person picked the item (<see cref="AccessSentence.Picks"/>).</summary>
    /// <returns>Null once it holds, otherwise why it does not.</returns>
    private string? Keep(AgentAccess access, IReadOnlyList<(string Item, RequestSubject Field)> fields, AlwaysAllowLasts lasts, string? pick = null) => Remember(held =>
        held with { Sentences = fields.Aggregate(held.Sentences, (sentences, each) => Allowing(sentences, access.Who, each.Item, each.Field, lasts, pick)) });

    private AccessSentences Allowing(AccessSentences sentences, Who who, string item, RequestSubject field, AlwaysAllowLasts lasts, string? pick)
    {
        if (!_source.TryLink(sentences, out var linked, out var failure))
        {
            throw new InvalidOperationException(Explain(failure));
        }

        AccessPlace place = new() { Vault = linked.Vault, Item = item, Field = field };
        AccessSentence yes = new(AccessStatement.NewId(), who, AccessActions.Read, place, null, AccessRule.Allow) { End = lasts == AlwaysAllowLasts.UntilLocked ? AccessEnd.AtLock : null };
        var earlier = sentences.Access.Where(said => said.Who == yes.Who && said.Place == place && said.Kind is null && said.Answer == AccessRule.Allow && said.End == yes.End).SelectMany(said => said.Picks);

        return linked.With(yes with { Picks = [.. (pick is null ? earlier : earlier.Append(pick)).Distinct(StringComparer.Ordinal).TakeLast(_mostPicks)] });
    }

    /// <summary>How the operator's terminal says a prompted release lasts.</summary>
    private static string Lasting(ApprovalAnswer answer, AlwaysAllowLasts lasts, string? unremembered) => (answer, lasts, unremembered) switch
    {
        (ApprovalAnswer.AlwaysAllowed, AlwaysAllowLasts.UntilLocked, null) => ", and until the vault locks",
        (ApprovalAnswer.AlwaysAllowed, _, null) => ", and always from now on",
        _ => " once",
    };

    private void SayNotKept(string? unremembered)
    {
        if (unremembered is not null)
        {
            AlwaysAllowNotKept?.Invoke(this, unremembered);
        }
    }

    /// <summary>Remembers a person's Always allow as this owner changes the rules.</summary>
    /// <returns>Null once it holds, otherwise why it does not.</returns>
    private string? Remember(Func<AgentRules, AgentRules> change)
    {
        try
        {
            return TryChangeRules(change, out var problem) ? null : problem;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Asks the person to pick which of the items an agent's request names it gets, when more than one it can see does:
    /// the agent did not name one item, so nothing is released unasked, whatever the rule for the field, but for the item an Always allow was given with for that very name.
    /// </summary>
    /// <remarks>
    /// Only the items the agent can see whose field is not Blocked are offered, so one it cannot get is never shown to be
    /// there; when that leaves one, the request is decided as one naming it. Of those,
    /// the ones that hold the field are put to the person. Exactly the picked item's field is read, by its UUID, once the person allows it.
    /// </remarks>
    private async ValueTask<CredentialReply> PickAsync(
        CredentialRequest request,
        AgentAccess sight,
        IReadOnlyList<AnsweringItem> items,
        string connectionId,
        CancellationToken cancellationToken)
    {
        var subject = Subject(request);

        List<AnsweringItem> seen = [.. items.Where(item => Reaches(sight, item.Name, request.Field))];

        List<AnsweringItem> offered = [.. seen.Where(item => Decide(sight, AskedFor.Read, item.Name, subject).Rule != AccessRule.Block)];

        var name = AccessSentence.PickOf(request.Entry, items.Select(item => item.Name.Uuid!));

        // The yes the person gave with a pick settles that name, as long as it is still what decides the item.
        if (offered.Find(item => Decide(sight, AskedFor.Read, item.Name, subject) is { Rule: AccessRule.Allow, Said: AccessSentence said } && said.Picks.Contains(name, StringComparer.Ordinal)) is { } settled)
        {
            return await DecideAsync(request, sight, settled.Name, connectionId, cancellationToken).ConfigureAwait(false);
        }

        switch (offered.Count)
        {
            case 0 when seen.Count > 0:
                var never = Decide(sight, AskedFor.Read, seen[0].Name, subject);
                return Refused(AuditMethod.Blocked, $"every item answering to that name is refused; for the first, {Blocked(never)}") with { Decided = AuditDecider.Of(never) };
            case 0:
                return Refused(AuditMethod.OutOfScope, "the item is outside what this agent can see");
            case 1:
                return await DecideAsync(request, sight, offered[0].Name, connectionId, cancellationToken).ConfigureAwait(false);
        }

        if (request.Attachment is null)
        {
            if (Lacking(sight, [.. offered.Select(item => item.Name)], request.Field) is { } lacking)
            {
                return Refused(AuditMethod.InvalidRequest, lacking, EntryName.Shown(offered[0].Name));
            }

            // One left is still put to the person: the agent named several items, and only their own pick settles which.
            offered = [.. offered.Where(item => _source.Holds(item.Name, request.Field, out _))];
        }

        switch (offered.Count)
        {
            case > ApprovalPrompt.MaximumCandidates:
                return Refused(AuditMethod.OutOfScope, $"more than {ApprovalPrompt.MaximumCandidates} items this agent can see answer to that name, too many to pick from; a person can rename or move some");
        }

        var shared = offered[0].Name;
        var display = EntryName.Shown(shared);
        List<string> cooldownKeys = [.. offered.Select(item => CooldownKey(item.Name, subject)).Distinct(StringComparer.Ordinal)];

        if (cooldownKeys.Any(_gate.IsInCooldown))
        {
            _narrate?.Invoke($"refused {display}: {Explain(ApprovalAnswer.Cooldown)}");
            return Refused(AuditMethod.Cooldown, Explain(ApprovalAnswer.Cooldown), display);
        }

        var lasts = sight.Rules.AlwaysAllowLasts;
        List<ItemCandidate> candidates = [.. offered.Select(item => Candidate(item))];
        List<DecidedRule> decisions = [.. offered.Select(item => Decide(sight, AskedFor.Read, item.Name, subject))];
        var prompt = ApprovalPrompt.For(request.ClientName, shared, Subject(request).Shown, request.Reason, request.ClientLabel) with
        {
            Candidates = candidates,
            OffersAlways = offered.Zip(decisions).All(each => MayAlways(sight, each.First.Name.Uuid, each.Second)),
            AlwaysLasts = lasts,
            Typed = string.Join(", ", decisions.Select(decided => decided.Named).Distinct(StringComparer.Ordinal)),
        };
        var pick = await _gate.AskPickingAsync(cooldownKeys, prompt, cancellationToken, ApprovalGate.Asker(request.ClientLabel, connectionId)).ConfigureAwait(false);
        var picked = pick.Picked is { } index ? candidates[index] : null;
        var unremembered = (pick.Answer, picked) is (ApprovalAnswer.AlwaysAllowed, not null) ? Keep(sight, [(picked.Item, subject)], lasts, name) : null;
        SayNotKept(unremembered);
        var approved = (pick.Answer, lasts, unremembered) switch
        {
            (not ApprovalAnswer.AlwaysAllowed, _, _) => "a person picked this item and approved this one request",
            (_, AlwaysAllowLasts.UntilLocked, null) => PickedUntilLocked,
            (_, _, null) => "a person picked this item and always allows its field to this agent",
            _ => $"a person picked this item and approved this one request; keypaste could not keep Always allow: {unremembered}",
        };

        return Answered(
            request,
            picked?.Name ?? shared,
            picked?.Item,
            display,
            CooldownKey(picked?.Name ?? shared, subject),
            prompt.Client,
            pick.Answer,
            Lasting(pick.Answer, lasts, unremembered),
            approved,
            Decide(sight, AskedFor.Read, picked?.Name ?? shared, subject),
            cancellationToken);
    }

    /// <summary>One item on a picker.</summary>
    private static ItemCandidate Candidate(AnsweringItem answering) => new()
    {
        Name = answering.Name,
        Item = answering.Name.Uuid!,
        Title = EntryNameSanitizer.Sanitize(answering.Name.Title).Text,
        Group = EntryNameSanitizer.SanitizePath(answering.Name.GroupPath).Text,
        Username = DisplayTextSanitizer.Sanitize(answering.Username).Text,
        Url = DisplayTextSanitizer.Sanitize(answering.Url).Text,
    };

    /// <summary>A prompted request once the person has answered.</summary>
    private CredentialReply Answered(
        CredentialRequest request,
        EntryName name,
        string? itemId,
        string display,
        string cooldownKey,
        string client,
        ApprovalAnswer answer,
        string lasting,
        string approved,
        DecidedRule decided,
        CancellationToken cancellationToken)
    {
        if (!answer.Releases() && answer != ApprovalAnswer.AlwaysAllowed)
        {
            var refused = Explain(answer);
            _narrate?.Invoke($"refused {display} for {client}: {refused}");
            return Refused(answer.ToAuditMethod(), refused, display) with { Item = itemId, Typed = decided.Named };
        }

        if (Withdrawn(display, cancellationToken) is { } withdrawn)
        {
            return withdrawn with { Item = itemId };
        }

        if (Retyped(name, request.Field, decided, display) is { } retyped)
        {
            return retyped with { Item = itemId };
        }

        // Last of all. Nothing has decrypted a field until a person said yes to this exact request.
        using var released = Release(name, request, decided.Release, out var readFailure, out var unfilled);

        if (released is null)
        {
            return Unread(readFailure, cooldownKey, request.Field, unfilled, display, client) with { Item = itemId, Typed = decided.Named };
        }

        return Deliver(
            new CredentialReply
            {
                Decision = AuditDecision.Granted,
                Method = AuditMethod.Prompt,
                Reason = approved,
                Entry = display,
                Item = itemId,
                CodeSeconds = released.CurrentFor is { } current ? WholeSeconds(current) : 0,
                Value = released.Value.ToString(),
                ForAttachment = request.Attachment is not null,
                Typed = decided.Named,
            },
            display,
            $"released {display} to {client}{lasting}",
            cooldownKey);
    }

    /// <summary>
    /// Releases a field nobody is asked about, because an Allow decides it: a URL, a username shown, a rule the person confirmed, an answer
    /// they told keypaste to remember, or one that lasts until the vault locks.
    /// </summary>
    /// <remarks>
    /// Its line names the category, and never a person, since nobody saw this request. The read is still
    /// last of all, exactly as on the prompted path.
    /// </remarks>
    private CredentialReply Unasked(
        CredentialRequest request,
        EntryName name,
        string? itemId,
        string display,
        string cooldownKey,
        string why,
        string allowedBy,
        AuditDecider by,
        DecidedRule decided,
        CancellationToken cancellationToken,
        AuditMethod method = AuditMethod.Allowed)
    {
        var client = ApprovalPrompt.For(request.ClientName, name, request.Field, string.Empty, request.ClientLabel).Client;

        if (Withdrawn(display, cancellationToken) is { } withdrawn)
        {
            return withdrawn with { Item = itemId };
        }

        if (Retyped(name, request.Field, decided, display) is { } retyped)
        {
            return retyped with { Item = itemId };
        }

        using var released = Release(name, request, decided.Release, out var readFailure, out var unfilled);

        if (released is null)
        {
            return Unread(readFailure, cooldownKey, request.Field, unfilled, display, client) with { Item = itemId, Typed = decided.Named };
        }

        // One line on the operator's terminal either way, and the only live signal that this
        // happened at all: no prompt was drawn and nobody was asked (THREATS.md T-12).
        return Deliver(
            new CredentialReply
            {
                Decision = AuditDecision.Granted,
                Method = method,
                Decided = by,
                Reason = why,
                Entry = display,
                Item = itemId,
                CodeSeconds = released.CurrentFor is { } current ? WholeSeconds(current) : 0,
                Value = released.Value.ToString(),
                ForAttachment = request.Attachment is not null,
                Typed = decided.Named,
            },
            display,
            $"released {display} to {client} without asking ({allowedBy})");
    }

    /// <summary>Why a field an Allow decides was released, naming the answer that allowed it.</summary>
    private static string Allowed(DecidedRule decided) => decided.Level == RuleLevel.Rule
        ? $"released without asking: the person {SettingWords.Decided(decided)}"
        : "released without asking: the person marked its key not secret";

    /// <summary>The answer that allowed a release, as the operator's terminal names it.</summary>
    private static string AllowedBy(DecidedRule decided) => decided.Level == RuleLevel.Rule ? SettingWords.Decided(decided) : "marked not secret";

    /// <summary>Refuses a release whose field's type changed after it was decided, since its rule and release form were the old type's; null when it did not.</summary>
    private CredentialReply? Retyped(EntryName name, string field, DecidedRule decided, string display) =>
        TypeOf(name, field) == decided.Type
            ? null
            : Refused(AuditMethod.VaultChanged, "the field's type changed while keypaste decided; ask again", display) with { Typed = decided.Named };

    /// <summary>What a request names within its item: the attachment, or the field.</summary>
    private static RequestSubject Subject(CredentialRequest request) =>
        request.Attachment is { } attachment ? RequestSubject.OfAttachment(attachment) : RequestSubject.OfField(request.Field);

    /// <summary>Reads what a request asks for, a field or an attachment, once it is authorized; null with the reason when it cannot.</summary>
    private ReleasedField? Release(EntryName name, CredentialRequest request, ReleaseForm release, out CredentialFailure failure, out string unfilled)
    {
        unfilled = string.Empty;
        ReleasedField? released;

        return (request.Attachment is { } attachment
            ? _source.TryReadAttachment(name, attachment, out released, out failure)
            : _source.TryRead(name, request.Field, release, out released, out failure, out unfilled))
            ? released
            : null;
    }

    /// <summary>Why a request a Block decides was refused.</summary>
    /// <param name="decided">The decision.</param>
    /// <returns>The reason.</returns>
    public static string Blocked(DecidedRule decided) => decided.Level == RuleLevel.Rule
        ? $"the person {SettingWords.Decided(decided)}"
        : $"{decided.Target.Shown} are never released unless the person allows them by name in the app";

    /// <summary>Why an agent request was refused when the rules could not be read.</summary>
    private static string Unusable(string problem) => $"agent rules are not usable: {problem}";

    /// <summary>What a person is being asked about now.</summary>
    /// <returns>The waiting request, if any, carrying no value.</returns>
    public ApproverActivity Activity() =>
        new(_gate.Waiting is { } waiting ? [waiting] : [])
        {
            WaitingEdits = _gate.WaitingEdit is { } edit ? [edit] : [],
            WaitingSets = _gate.WaitingSet is { } set ? [set] : [],
            WaitingSaves = _gate.WaitingSave is { } save ? [save] : [],
            WaitingChanges = _gate.WaitingChange is { } change ? [change] : [],
            InLine = _gate.InLine,
        };

    /// <summary>Hands back a release the peer can actually be sent, or a refusal saying why not.</summary>
    /// <param name="granted">The release, already authorized and already read.</param>
    /// <param name="display">The sanitized entry, for the refusal and the terminal.</param>
    /// <param name="narration">What to tell the operator when the release does leave.</param>
    /// <param name="askedUnder">The cooldown a person was asked under, which an undeliverable release cools, or null where nobody was.</param>
    /// <returns><paramref name="granted"/>, or a denial under <see cref="AuditMethod.Undeliverable"/>.</returns>
    /// <remarks>
    /// <para>
    /// The check is <see cref="ApproverProtocol"/>'s, because only the writer knows what a value
    /// costs once escaped. Asking here as well as there is not a second answer to one question — it
    /// is the same function and the same budget — it is that <b>this method narrates</b>, and a line
    /// saying a credential was released before the reply has left the process is a claim nothing
    /// else in keypaste would ever contradict. The owner records the reply after this, and checks it
    /// again as it will be sent.
    /// </para>
    /// <para>
    /// The refusal names which authority the release had, so a release under a rule is never written up
    /// as a person's (THREATS.md T-16).
    /// </para>
    /// </remarks>
    private CredentialReply Deliver(CredentialReply granted, string display, string narration, string? askedUnder = null)
    {
        if (!ApproverProtocol.Fits(granted))
        {
            _narrate?.Invoke($"could not deliver {display}: the reply is larger than one message");

            // The size belongs to the entry, so every retry would end the same way, and asking again for each is T-11 with a lever attached.
            if (askedUnder is not null)
            {
                _gate.CoolDown(askedUnder);
            }

            return Refused(
                AuditMethod.Undeliverable, ApproverProtocol.UndeliverableReason(granted.Method), display);
        }

        _narrate?.Invoke(narration);

        return granted;
    }

    /// <summary>
    /// Refuses a release whose field could not be read, naming a stale vault as that, and a placeholder that
    /// cannot be filled in by its field under <see cref="AuditMethod.Unfillable"/>.
    /// </summary>
    /// <remarks>
    /// A placeholder refusal cools the field down as a person's refusal does: asking again ends the same way
    /// until somebody edits the item, so each retry would otherwise put the same question to a person for nothing.
    /// </remarks>
    private CredentialReply Unread(CredentialFailure failure, string cooldownKey, string field, string unfilled, string display, string client)
    {
        if (IsStale(failure))
        {
            return Refused(AuditMethod.VaultChanged, Stale(failure, display), display);
        }

        if (failure != CredentialFailure.Unfilled)
        {
            return Refused(
                AuditMethod.Failed,
                failure == CredentialFailure.NoSuchField && string.Equals(field, CredentialFields.Attachment, StringComparison.Ordinal) ? "the item holds no attachment of that name" : Explain(failure),
                display);
        }

        var reason = unfilled.Length > 0 ? $"the item's {field} {unfilled}" : Explain(failure);

        _gate.CoolDown(cooldownKey);
        _narrate?.Invoke($"refused {display} for {client}: {reason}; edit the item so keypaste can fill it in");

        return Refused(AuditMethod.Unfillable, reason, display);
    }

    private static bool IsStale(CredentialFailure failure) =>
        failure is CredentialFailure.ChangedOnDisk or CredentialFailure.Unsaved;

    /// <summary>Says why a vault that no longer matches its file answered nothing.</summary>
    /// <param name="failure">Which way it no longer matches.</param>
    /// <param name="what">What was refused, for the operator's terminal.</param>
    /// <returns>The refusal's reason.</returns>
    private string Stale(CredentialFailure failure, string what)
    {
        _narrate?.Invoke(failure == CredentialFailure.ChangedOnDisk
            ? $"refused {what}: another program changed the vault file, so nothing is served until keypaste merges that save"
            : $"refused {what}: {Explain(failure)}");

        return Explain(failure);
    }

    /// <summary>Refuses, before anything is read, a request withdrawn while it was being decided.</summary>
    /// <remarks>
    /// A lock withdraws requests through this token, so after one nothing more is decrypted
    /// for them. The owner's commit check, not this one, is what guarantees nothing is released.
    /// </remarks>
    private static CredentialReply? Withdrawn(string display, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? Refused(AuditMethod.Cancelled, "the request was withdrawn before anything was read", display)
            : null;

    /// <summary>A value's lifetime as a reply carries it, rounded up so a code with part of a second left is not told it has none.</summary>
    private static int WholeSeconds(TimeSpan lifetime) => (int)Math.Ceiling(lifetime.TotalSeconds);

    private static CredentialReply Refused(AuditMethod method, string reason, string? entry = null) => new()
    {
        Decision = AuditDecision.Denied,
        Method = method,
        Reason = reason,
        Entry = entry,
    };

    private static string Explain(ApprovalAnswer answer) => answer switch
    {
        ApprovalAnswer.Denied => "a person refused this request",
        ApprovalAnswer.TimedOut => "nobody answered inside the window",
        ApprovalAnswer.AskedOnly => Ownership.SessionAuthority.NotAnsweredYet,
        ApprovalAnswer.Cancelled => "the agent gave up before anybody answered",
        ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
        ApprovalAnswer.Cooldown => "the same request was refused a moment ago",
        ApprovalAnswer.NoChannel => "there was nowhere to ask a person",
        _ => "asking a person went wrong",
    };

    private static string Explain(CredentialFailure failure) => failure switch
    {
        CredentialFailure.VaultLocked => "no vault is unlocked",
        CredentialFailure.NotFound => "no item answers to that name",
        CredentialFailure.Ambiguous => "more than one item answers to that name",
        CredentialFailure.NoSuchField => "the field asked for is not one keypaste releases",
        CredentialFailure.Empty => "the item has nothing in that field",
        CredentialFailure.ChangedOnDisk =>
            "another program changed the vault file since keypaste read it; nothing is released until keypaste merges that save or a person reloads the vault",
        CredentialFailure.Unsaved => "the vault has a change that is not saved yet",
        CredentialFailure.Unfilled => "the item's field holds a KeePass placeholder keypaste does not fill in",
        CredentialFailure.NoCode => "the item has no one-time code keypaste can compute",
        CredentialFailure.TooLarge => $"the attachment is larger than {EntryAttachment.MaximumSize / (1024 * 1024)} MiB, the most keypaste releases",
        _ => "the vault could not be read",
    };

    /// <summary>The field an agent asked for whose reference led to the field being decided.</summary>
    /// <param name="Name">The item holding the reference.</param>
    /// <param name="Field">The field holding it, as the request named it.</param>
    /// <param name="Source">The source.</param>
    private sealed record Referred(EntryName Name, string Field, ReferenceSource Source)
    {
        /// <summary>What a prompt says is asked for: the field, then the source, such as <c>STRIPE_KEY → work/Stripe › password</c>.</summary>
        internal string Asked => $"{EntryNameSanitizer.Sanitize(Field).Text} → {Source.Shown}";

        /// <summary>How the operator's terminal names the request.</summary>
        internal string Display => $"{EntryName.Shown(Name)} › {Asked}";

        /// <summary>The type and release form a line names, after the source that decided them.</summary>
        internal string Naming(string? typed) => typed is { Length: > 0 } ? $"reference to {Source.Shown}; {typed}" : $"reference to {Source.Shown}";
    }
}
