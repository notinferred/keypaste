using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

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
/// A person answers Deny or Allow once, and no answer changes the rules. A field's type decides what a release carries, whatever the answer: a one-time code its current code, a Private key or a
/// Passkey nothing unless a rule naming it, confirmed in the app, gives its value. The rules are
/// this computer's, never a vault's, so an agent record a vault carries releases nothing unasked.
/// </para>
/// </remarks>
public sealed partial class ApproverHandler
{
    // Enough for a login or a project's item, without letting one item fill the agent's reply.
    private const int _maximumFieldsNamed = 20;

    /// <summary>The most items a person picks from; a name more of them answer to is refused.</summary>
    public const int MaximumCandidates = 9;

    private readonly ICredentialSource _source;
    private readonly IEntryNameLister _lister;
    private readonly ApprovalGate _gate;
    private readonly IAgentRules _rules;
    private readonly Action<string>? _narrate;

    // What a use says it does; a changed setting for one of its fields ends a refusal of it.
    private const string _reads = "read";
    private const string _readsSet = "read a set";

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

    private const string _noAttachment = "the item holds no attachment of that name";

    // No item has a field of this name, so what is said of it is what is said of a field that isn't there.
    private const string _noField = "\u0001";

    /// <summary>keypaste's own sentence for a release an earlier version made and allowed until the vault locked, which the activity log reads.</summary>
    public const string ApprovedUntilLocked = "a person approved this request and allows this item's field to this agent until the vault locks";

    /// <summary>keypaste's own sentence for a pick a person made in an earlier version and gave until the vault locked, which the activity log reads.</summary>
    public const string PickedUntilLocked = "a person picked this item and gives it to this agent for that name until the vault locks";

    /// <summary>Raised, on the thread that changed them, after the rules changed.</summary>
    public event EventHandler? RulesChanged;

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
    /// <exception cref="ArgumentException">The change gives back the very rules it was given, as one that no longer fits them does, so nothing is kept or counted.</exception>
    /// <remarks>Each refusal a person gave for a field ends with a change to what agents may do, so the field is decided by what holds now.</remarks>
    public bool TryChangeRules(Func<AgentRules, AgentRules> change, out string problem)
    {
        ArgumentNullException.ThrowIfNull(change);

        var before = _rules.TryRead(out var held, out _) ? held : null;

        if (!_rules.TryChange(rules => change(rules) is var changed && !ReferenceEquals(changed, rules) ? Tied(rules, changed) : throw new ArgumentException("it no longer fits what is set"), out problem))
        {
            return false;
        }

        if (_rules.TryRead(out var after, out _))
        {
            // An expired refusal holds nothing back and IsInCooldown drops it, so only a standing one has its entry resolved.
            _gate.ClearCooldowns(use => _gate.IsInCooldown(use) && Moved(before, after, use));
        }

        SettingsChanged();
        return true;
    }

    /// <summary>Sets everything in this vault to Never for a name a program gives, connected or not, or for every tool with no name, as an ordinary sentence for it.</summary>
    /// <param name="who">The one agent, or <see cref="Who.Unnamed"/>.</param>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether it holds now.</returns>
    internal bool TryNeverLet(Who who, out string problem)
    {
        problem = Remember(rules => !_source.TryLink(rules.Sentences, out var linked, out var failure)
            ? throw new InvalidOperationException(Explain(failure))
            : rules with { Sentences = linked.With(new AccessSentence(AccessStatement.NewId(), who, AgentAccessTree.Every, new AccessPlace { Vault = linked.Vault }, null, AccessRule.Block)) }) ?? string.Empty;
        return problem.Length == 0;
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

        SettingsChanged();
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

        SettingsChanged();
        return true;
    }

    /// <summary>Whether a change to the rules moved how a field of a refused read is decided, for any agent; never for a run, which more than its fields decide.</summary>
    private bool Moved(AgentRules? before, AgentRules after, string use) =>
        use.Split('\n') is [_, _reads or _readsSet, .. var fields] && fields.Any(field => MovedField(before, after, field));

    private bool MovedField(AgentRules? before, AgentRules after, string field)
    {
        var bar = field.IndexOf('|', StringComparison.Ordinal);

        if (bar < 0 || before?.Sentences == after.Sentences || !_source.TryResolve(field[..bar], out var name, out _))
        {
            return false;
        }

        if (before is null || !_source.TryLink(before.Sentences, out var held, out _) || !_source.TryLink(after.Sentences, out var now, out _))
        {
            return true;
        }

        var subject = RequestSubject.Parse(field[(bar + 1)..]);

        return after.Agents.Select(agent => agent.Name).Append(null).Any(label =>
            new[] { AskedFor.Read, AskedFor.Command }.Any(asked => Decided(held, before, label, asked) != Decided(now, after, label, asked)));

        (AccessRule Rule, string? By) Decided(LinkedAccess linked, AgentRules rules, string? label, AskedFor asked)
        {
            var decided = Decide(AgentAccess.AsItIsSet(linked, rules, label, _gate.Now), asked, name, subject);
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
    /// <param name="asker">Who asks.</param>
    /// <param name="line">The patterns its setup line gives the bridge, which limit only an agent without a name.</param>
    /// <param name="access">What decides its request, when it could be read.</param>
    /// <param name="refusal">Why not, otherwise null.</param>
    /// <returns>False when the rules or the vault can't be read, which refuses the request.</returns>
    public bool TryAccess(AskingAgent asker, IReadOnlyList<string> line, [NotNullWhen(true)] out AgentAccess? access, [NotNullWhen(false)] out CredentialReply? refusal)
    {
        (access, refusal) = (null, null);

        // Read first, so a change meanwhile makes this older than it is rather than newer.
        var asOf = Volatile.Read(ref _changes);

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

        access = new AgentAccess(linked, rules, asker, line, _gate.Now, asOf);
        return true;
    }

    /// <summary>What an agent may be told the names of, which takes being connected in this vault; any other is told that it isn't.</summary>
    private bool TryNames(AskingAgent asker, IReadOnlyList<string> line, [NotNullWhen(true)] out AgentAccess? access, [NotNullWhen(false)] out CredentialReply? refusal)
    {
        if (TryAccess(asker, line, out access, out refusal) && !access.IsConnected)
        {
            refusal = Refused(AuditMethod.NotConnected, _rules.Ignored is { } ignored ? $"this agent isn't connected in this vault: {ignored}" : "this agent isn't connected in this vault");
            return false;
        }

        return access is not null;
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
    /// Compare release form and permission separately so a new field type cannot silently weaken either protection.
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
    /// <param name="asked">What is done with it: a command that gets it, or one that can show it.</param>
    /// <param name="name">The entry holding it.</param>
    /// <param name="field">A standard field, or a custom field by its name.</param>
    /// <param name="place">The environment it is asked for in, or null when none was named.</param>
    /// <returns>The decision.</returns>
    public DecidedRule DecideVariable(AgentAccess access, AskedFor asked, EntryName name, string field, AskedPlace? place)
    {
        ArgumentNullException.ThrowIfNull(field);

        return CredentialFields.IsStandard(field)
            ? Decide(access, asked, name, field, place)
            : Decide(access, asked, name, field, HeldType(name, field), isWord: false, place);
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

        var isMarked = !isWord && !subject.IsAttachment && _source.IsNotSecret(name, subject.Name);
        var waits = isMarked && _source.MarkWaits(access.Rules, name, subject.Name);

        if (waits && As(FieldType.Secret) is var asSecret && DecidedRule.Strictness(asSecret.Rule) > DecidedRule.Strictness(decided.Rule))
        {
            decided = asSecret with { Type = type };
        }

        // A type recorded as a stricter one holds back what the vault now stores as a looser one, and a mark on it, until the person confirms the change.
        if (waits || access.Rules.AsksUnlessBlocked || (recorded is not null && access.Rules.WaitsFor(item!, subject.Name, type)))
        {
            decided = decided with { Unconfirmed = true };
        }

        return isMarked && !decided.Unconfirmed ? As(type, isNotSecret: true) : decided;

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

        DecidedRule Of(RuledType kind) => Answered(access, asked, name, subject, kind, place, isNotSecret, hasValue);
    }

    /// <summary>What the sentences say of one field, as one kind of value: for a name several items share, the strictest answer for any of them.</summary>
    private DecidedRule Answered(AgentAccess access, AskedFor asked, EntryName name, RequestSubject subject, RuledType kind, AskedPlace? place = null, bool isNotSecret = false, bool? hasValue = null)
    {
        IEnumerable<string?> items = _source.ItemId(name) is { } only ? [only] : access.Linked.Named(name, []).Select(held => held.Id.Length == 0 ? null : held.Id);

        return items
            .Select(item => access.Decide(asked, new AskedKey(subject.Name, name.Title, item, subject, kind) { Folder = name.GroupPath, IsNotSecret = isNotSecret }, place, hasValue))
            .MaxBy(decided => DecidedRule.Strictness(decided.Rule))!;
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
            var said = Ruled(access, asked, item, RequestSubject.OfField(held), decided.Target.Type, at, !decided.Unconfirmed && (isNotSecret || (_source.IsNotSecret(item, held) && !_source.MarkWaits(access.Rules, item, held))));

            if (DecidedRule.Strictness(said.Rule) > DecidedRule.Strictness(decided.Rule))
            {
                decided = said with { Release = decided.Release, Unconfirmed = decided.Unconfirmed, Type = decided.Type };
            }
        }

        return decided;
    }

    /// <summary>
    /// What holds for one variable of a command: how commands that use it are decided, and how reading it is too where the command can show, copy or
    /// send it or nobody can tell, whichever is stricter. Reading that is off asks, since the person may still want the command.
    /// </summary>
    /// <param name="access">What decides.</param>
    /// <param name="exposure">What the command appears to do with what it is given.</param>
    /// <param name="name">The entry holding it.</param>
    /// <param name="field">The field or file, as the run's set names it.</param>
    /// <param name="source">Where the field leads, or null for one that is no reference.</param>
    /// <param name="place">The environment it is asked for in, or null when none was named.</param>
    /// <returns>The decision, or both where they are as strict as each other, the one for commands first.</returns>
    internal IReadOnlyList<DecidedRule> DecideInCommand(AgentAccess access, CommandExposure exposure, EntryName name, string field, ReferenceSource? source, AskedPlace? place)
    {
        var use = As(AskedFor.Command);

        if (exposure.Strictest == CommandEffect.Uses)
        {
            return [use];
        }

        var read = As(AskedFor.Read);
        var reveal = use with { Rule = read.IsReadingOff ? AccessRule.Ask : read.Rule, Level = read.Level, Said = read.Said, FilledIn = read.FilledIn, IsReadingOff = read.IsReadingOff };

        return (DecidedRule.Strictness(use.Rule) - DecidedRule.Strictness(reveal.Rule)) switch
        {
            > 0 => [use],
            < 0 => [reveal],
            _ => [use, reveal],
        };

        DecidedRule As(AskedFor asked) =>
            source is not null ? DecideReference(access, asked, name, field, source, place)
            : RequestSubject.Parse(field) is { IsAttachment: true } file ? Decide(access, asked, name, file, place)
            : DecideVariable(access, asked, name, field, place);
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

    /// <summary>Why an agent doesn't reach a reference's source, for the person's log alone.</summary>
    /// <param name="access">What decides.</param>
    /// <param name="name">The item holding the reference.</param>
    /// <param name="field">The field holding it.</param>
    /// <param name="source">The source.</param>
    internal LoggedAs WhyUnreached(AgentAccess access, EntryName name, string field, ReferenceSource source)
    {
        var hidden = Links(source).Append((source.Item, source.Field)).FirstOrDefault(link => !access.Permits(link.Item, _source.Tags(link.Item), link.Field));
        var why = hidden.Item is null ? Unfound.Missing("an item on the way is gone") : access.WhyUnseen(hidden.Item, _source.Tags(hidden.Item), hidden.Field);
        return About(why with { Reason = $"the item's {EntryNameSanitizer.Sanitize(field).Text} is a reference to {source.Shown}, which this agent can't reach: {why.Reason}" }, name);
    }

    /// <summary>What the person's log says of a reference that leads nowhere.</summary>
    /// <param name="name">The item holding it.</param>
    /// <param name="field">The field holding it.</param>
    /// <param name="broken">Why it leads nowhere.</param>
    internal LoggedAs WhyBroken(EntryName name, string field, string broken) =>
        About(new LoggedAs(AuditMethod.Unfillable, $"the item's {EntryNameSanitizer.Sanitize(field).Text} {broken}"), name);

    private LoggedAs About(LoggedAs log, EntryName name) => log with { Entries = [EntryName.Shown(name)], Items = _source.ItemId(name) is { } item ? [item] : [] };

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

    /// <summary>How long the person has to answer a request.</summary>
    internal TimeSpan Window => _gate.Limits.Window;

    /// <summary>Which entry names may be shown to an agent: those its bridge's exposure reaches.</summary>
    /// <param name="request">The exposure the bridge is configured with.</param>
    /// <param name="asker">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The names, or the reason there are none.</returns>
    public ValueTask<NamesReply> ListAsync(NamesRequest request, AskingAgent asker, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Complete on all three paths: this handler hands on every name the lister gave it, and a
        // refusal that names nothing has left nothing out. What one frame can carry is decided in
        // ApproverProtocol, which is the only place that knows what a name costs to encode.
        if (!TryNames(asker, request.Exposure, out var sight, out var unread))
        {
            return ValueTask.FromResult(new NamesReply(false, [], unread.Reason, true) { Refusal = unread.Method });
        }

        if (!_lister.TryList(sight.Names, out var names, out var failure))
        {
            return ValueTask.FromResult(
                IsStale(failure)
                    ? new NamesReply(false, [], Stale(failure, "a listing"), true) { Refusal = AuditMethod.VaultChanged }
                    : new NamesReply(false, [], Explain(failure), true));
        }

        // What is outside projects is only ever found by a word or a website, so an older bridge's overview has none of it either.
        List<ListedEntry> seen = [.. names.Where(AccessIndex.IsInProject).Select(entry => AccessIndex.Shown(entry, sight.Names)).OfType<ListedEntry>()];

        // A bridge that serves several vaults asks one whose names aren't all told, rather than say no vault holds what the agent named.
        return ValueTask.FromResult(new NamesReply(true, seen, sight.WhyNotRecognized, Complete: sight.IsToldNames && !sight.MayFindOutside));
    }

    /// <summary>Searches the items its bridge's exposure reaches, linking each only to others it reaches.</summary>
    /// <param name="request">What to search for, the exposure the bridge is configured with.</param>
    /// <param name="asker">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The best items after those passed over, at most <see cref="FindRequest.Limit"/>, with how many matched, or the reason there are none.</returns>
    public ValueTask<FindReply> FindAsync(FindRequest request, AskingAgent asker, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryNames(asker, request.Exposure, out var sight, out var unread))
        {
            return ValueTask.FromResult(new FindReply(false, [], unread.Reason, true) { Refusal = unread.Method });
        }

        var query = request.Query;

        // One of a project finds nothing outside projects, whatever is on.
        if (!query.IsEmpty && query.Project is null)
        {
            RaiseSwitches(sight, query.Kind is { } sought ? [OutsideKinds.SwitchOf(OutsideKinds.Of(sought))] : OutsideSwitches, new Requester(null, request.ClientLabel, string.Empty));
        }

        if (query.IsEmpty)
        {
            return ValueTask.FromResult(
                new FindReply(false, [], "a search names text, a host, a kind, a related item or a project", true) { Refusal = AuditMethod.InvalidRequest });
        }

        if (!_lister.TryIndex(sight.Names, Shown(sight), out var index, out var failure))
        {
            return ValueTask.FromResult(
                IsStale(failure)
                    ? new FindReply(false, [], Stale(failure, "a search"), true) { Refusal = AuditMethod.VaultChanged }
                    : new FindReply(false, [], Explain(failure), true));
        }

        var admitted = AccessIndex.Admitted(index, sight.Names);

        var page = AccessIndex.Find(admitted, query, request.Limit);

        return ValueTask.FromResult(new FindReply(true, page.Found, sight.WhyNotRecognized, page.Passed + page.Found.Count >= page.Matched)
        {
            Matched = page.Matched,
            Passed = page.Passed,
            Projects = AccessIndex.Projects(page.Found, admitted),
        });
    }

    /// <summary>Which values a search shows this agent: those it could read without asking.</summary>
    internal Func<EntryName, string, bool> Shown(AgentAccess access) => (name, field) =>
        string.Equals(field, "username", StringComparison.Ordinal)
            ? Answered(access, AskedFor.Read, name, field, new RuledType(FieldType.Text)).Rule == AccessRule.Allow
            : Decide(access, AskedFor.Read, name, field).Rule == AccessRule.Allow;

    /// <summary>Decides one credential request, asking a human if its field's type and the rules say to.</summary>
    /// <param name="request">What the agent asked for.</param>
    /// <param name="asker">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The decision, and the field value on the one path that has one.</returns>
    public ValueTask<CredentialReply> RequestAsync(
        CredentialRequest request,
        AskingAgent asker,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(asker);

        return SettleAsync(request, asker, cancellationToken);
    }

    // From the start again once the person answered, by the rules and the vault as they are then.
    private async ValueTask<CredentialReply> SettleAsync(CredentialRequest request, AskingAgent asker, CancellationToken cancellationToken)
    {
        PersonsYes? allowed = null;

        while (true)
        {
            var judged = await JudgeAsync(request, asker, allowed, cancellationToken).ConfigureAwait(false);

            if (judged.Reply is { } reply)
            {
                return reply;
            }

            allowed = judged.Yes;
        }
    }

    private async ValueTask<Judged> JudgeAsync(CredentialRequest request, AskingAgent asker, PersonsYes? allowed, CancellationToken cancellationToken)
    {
        if (allowed is not null && Withdrawn(request.Entry, cancellationToken) is { } withdrawn)
        {
            return withdrawn with { Entry = null };
        }

        if (CredentialRequestRules.Check(request.Entry, request.Field, request.Attachment, request.Reason) is { } problem)
        {
            return Refused(AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}");
        }

        var refused = await AccessAsync(asker, request.Exposure, cancellationToken).ConfigureAwait(false);

        if (refused.Access is not { } access)
        {
            return refused.Refusal!;
        }

        if (!_source.TryResolve(request.Entry, out var name, out var failure))
        {
            if (failure == CredentialFailure.Ambiguous && _source.TryChoose(request.Entry, out var items, out failure))
            {
                return await PickAsync(request, access, items, allowed, cancellationToken).ConfigureAwait(false);
            }

            return Unresolved(failure);
        }

        return await DecideAsync(request, access, name, allowed, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A reply, or the person's yes, which the request is judged again with.</summary>
    private readonly record struct Judged(CredentialReply? Reply, PersonsYes? Yes = null)
    {
        public static implicit operator Judged(CredentialReply reply) => new(reply);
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
        CredentialFailure.NotFound or CredentialFailure.Ambiguous => Unfound.Credential(Unfound.Missing(Explain(failure))),
        _ => Refused(AuditMethod.OutOfScope, Explain(failure)),
    };

    /// <summary>One field of one item as a use names it (<see cref="ApprovalGate.UseOf"/>), the same whether it was named by a handle, by its path or by a run.</summary>
    internal string FieldOf(EntryName name, RequestSubject subject) =>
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
            others.AddRange(fields.Where(other => sight.Names.Permits(name, tags, other)));
        }

        List<string> named = [.. others.Distinct(StringComparer.Ordinal).Select(other => EntryNameSanitizer.Sanitize(other, CredentialFields.MaximumFieldLength).Text)];
        var more = named.Count > _maximumFieldsNamed ? string.Create(CultureInfo.InvariantCulture, $" and {named.Count - _maximumFieldsNamed} more") : string.Empty;

        return named.Count == 0
            ? "the item has no value in that field, and none this agent may ask for"
            : $"the item has no value in that field; it has {string.Join(", ", named.Take(_maximumFieldsNamed))}{more}";
    }

    /// <summary>Refuses a field of an item the agent sees that it doesn't see, as one the item doesn't have is refused.</summary>
    private CredentialReply NoSuchField(AgentAccess sight, EntryName name, string field)
    {
        var display = EntryName.Shown(name);
        var decided = Decide(sight, AskedFor.Read, name, _noField);
        var why = sight.WhyUnseen(name, _source.Tags(name), field);
        return decided.Rule == AccessRule.Block && !decided.IsOutOfSight ? Refused(AuditMethod.Blocked, Blocked(decided), display) with { Logged = why }
            : Lacking(sight, [name], _noField) is { } lacking ? Refused(AuditMethod.InvalidRequest, lacking, display) with { Logged = why, LacksField = IsOutsideProjects(name) }
            : Unfound.Credential(why);
    }

    private bool IsOutsideProjects(EntryName name) => !_source.Tags(name).Any(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.Member);

    /// <summary>Whether an item the agent sees has a file it may ask for; one it hasn't is refused as one it doesn't see.</summary>
    private bool IsHeld(AgentAccess sight, EntryName name, string file) =>
        !Decide(sight, AskedFor.Read, name, RequestSubject.OfAttachment(file)).IsOutOfSight
        && (_source.ItemId(name) is not { } item || sight.Linked.AttachmentsOf(item).Contains(RequestSubject.OfAttachment(file)));

    /// <summary>Decides a request one item answers to, from the re-check of what the agent can see on.</summary>
    /// <remarks>
    /// A field whose whole value is a reference is decided as itself and as its source (<see cref="DecideReference"/>) and its source is read,
    /// as one credential, and the prompt and the log line name both fields. The agent must see both items. A reference that leads nowhere is
    /// refused, never released as its text (law 7).
    /// </remarks>
    private async ValueTask<Judged> DecideAsync(
        CredentialRequest request,
        AgentAccess sight,
        EntryName name,
        PersonsYes? allowed,
        CancellationToken cancellationToken,
        Referred? referred = null)
    {
        // The re-check that makes handles safe. The bridge can test a path against its globs
        // before forwarding, but it cannot resolve a handle or read a tag without the vault, so
        // without this a handle would be the way around what the agent may see.
        var reach = sight.Reach(name, _source.Tags(name));

        if (reach == ExposureReach.None)
        {
            return Unfound.Credential(sight.WhyUnseen(name, _source.Tags(name), Subject(request)));
        }

        if (request.Attachment is { } file && !IsHeld(sight, name, file))
        {
            var isOutOfSight = Decide(sight, AskedFor.Read, name, Subject(request)).IsOutOfSight;
            return Unfound.Credential(isOutOfSight ? sight.WhyUnseen(name, _source.Tags(name), Subject(request)) : About(Unfound.Missing(_noAttachment), name));
        }

        if (request.Attachment is null && !sight.Permits(name, _source.Tags(name), request.Field))
        {
            return NoSuchField(sight, name, request.Field);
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
                // Any other words to the agent than for a source it can't see would say that that one is there.
                var why = WhyBroken(name, request.Field, broken);
                _narrate?.Invoke($"refused {EntryName.Shown(name)}: {why.Reason}");
                return Unfound.Credential(why);
            }

            if (source is not null && !Reaches(sight, source))
            {
                return Unfound.Credential(WhyUnreached(sight, name, request.Field, source));
            }

            if (source is { Field: "title" })
            {
                return Refused(AuditMethod.Unfillable, $"the item's {EntryNameSanitizer.Sanitize(request.Field).Text} is a reference to an item's title, which keypaste gives an agent by listing it, not as a field", EntryName.Shown(name)) with { Item = _source.ItemId(name) };
            }

            if (source is not null)
            {
                var through = new Referred(name, request.Field, source);
                var judged = await DecideAsync(request with { Field = source.Field }, sight, source.Item, allowed, cancellationToken, through).ConfigureAwait(false);

                // The line names the field asked for, and in its reason the source that decided it.
                return judged.Reply is { Logged: null } reply ? reply with { Entry = EntryName.Shown(name), Item = _source.ItemId(name), Typed = through.Naming(reply.Typed) } : judged;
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

        if (decided.IsOutOfSight)
        {
            return Unfound.Credential(sight.WhyUnseen(name, _source.Tags(name), subject));
        }

        if (decided.Rule == AccessRule.Block)
        {
            var blocked = Blocked(decided);
            _narrate?.Invoke($"refused {display}: {blocked}");
            return Refused(AuditMethod.Blocked, blocked, display) with { Item = itemId, Typed = decided.Named, Decided = AuditDeciders.Of(decided) };
        }

        // After a Block, whose refusal says nothing about whether the field is there.
        if (referred is null && request.Attachment is null && Lacking(sight, [name], request.Field) is { } lacking)
        {
            return Refused(AuditMethod.InvalidRequest, lacking, display) with { Item = itemId, LacksField = IsOutsideProjects(name) };
        }

        var use = ApprovalGate.UseOf(sight.Asker.Window, _reads, FieldOf(name, subject));

        // A refusal answered a question about the field's type then; a field typed otherwise since is a new question.
        if (_askedAs.TryGetValue(use, out var askedAs) && askedAs != decided.Type)
        {
            _gate.ClearCooldowns(key => string.Equals(key, use, StringComparison.Ordinal));
            _askedAs.TryRemove(use, out _);
        }

        var asked = referred is null
            ? KeysOf(sight, name, subject, decided)
            : (IReadOnlyList<AskedKey>)
            [
                .. KeysOf(sight, referred.Name, referred.Field, decided),
                .. Links(referred.Source).SelectMany(link => KeysOf(sight, link.Item, link.Field, decided)),
                .. KeysOf(sight, name, subject, decided),
            ];
        var question = Question(sight, AskedFor.Read, asked, new Requester(request.ClientName, request.ClientLabel, request.Reason)) with { Standing = StandingOf(sight, now => StandingOf(now, name, request, referred)), DecidedBy = AgentQuestion.SettingsOf([decided]) };

        if (allowed is not null && allowed.Question.IsSame(question))
        {
            return Answered(request, name, itemId, display, use, question.Ask.Agent, ApprovalAnswer.ApprovedOnce, allowed.Approved, decided, cancellationToken) with { Stops = () => question.Standing().Stops };
        }

        // Before Allow, not after. A person who refused this exact request a moment ago has said something more
        // specific and more recent than the rule that held then; only changing that rule ends the refusal.
        if (_gate.IsInCooldown(use))
        {
            var why = _gate.RefusedLately(use);
            _narrate?.Invoke($"refused {display}: {why}");
            return Refused(AuditMethod.Cooldown, why, display) with { Item = itemId, Typed = decided.Named };
        }

        if (decided.Rule == AccessRule.Allow)
        {
            return Unasked(request, name, itemId, display, use, Allowed(decided), AllowedBy(decided), AuditDeciders.Of(decided), decided, cancellationToken) with { Stops = () => question.Standing().Stops };
        }

        _askedAs[use] = decided.Type;
        var answer = await _gate.AskAsync(use, question, cancellationToken).ConfigureAwait(false);

        return answer.Allows || answer.Answer == ApprovalAnswer.SettingsChanged
            ? new Judged(null, answer.Allows ? new PersonsYes(question, answer) : null)
            : Answered(request, name, itemId, display, use, question.Ask.Agent, answer.Answer, string.Empty, decided, cancellationToken);
    }

    /// <summary>Keeps what the person said on a card as this owner changes the rules.</summary>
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
    /// Asks the person which of the items an agent's request names it may see, when more than one it can see does: the agent did not name one,
    /// so nobody picks for them but an allow an earlier version kept with a pick for that very name. Their answer is for the item they picked alone,
    /// which is then decided as if the agent had named it: should that ask for more than their card said, they are asked again.
    /// </summary>
    /// <remarks>
    /// Only the items the agent can see whose field is not Blocked are offered, so one it cannot get is never shown to be
    /// there; when that leaves one, the request is decided as one naming it. Of those, the ones that hold the field are put to the person.
    /// </remarks>
    private async ValueTask<Judged> PickAsync(
        CredentialRequest request,
        AgentAccess sight,
        IReadOnlyList<EntryName> items,
        PersonsYes? allowed,
        CancellationToken cancellationToken)
    {
        var subject = Subject(request);

        List<EntryName> seen = [.. items.Where(item => Reaches(sight, item, request.Field))];

        List<EntryName> offered = [.. seen.Where(item => Decide(sight, AskedFor.Read, item, subject).Rule != AccessRule.Block)];

        string PickOf(EntryName item) => AccessSentence.PickOf(request.Entry, items.Select(each => each.Uuid!), item.Uuid!);

        // The yes the person gave with a pick settles that name, as long as it is still what decides the item.
        if (offered.Where(item => Decide(sight, AskedFor.Read, item, subject) is { Rule: AccessRule.Allow, Said: AccessSentence said } && said.Picks.Contains(PickOf(item), StringComparer.Ordinal)).ToList() is [var settled])
        {
            return await DecideAsync(request, sight, settled, allowed, cancellationToken).ConfigureAwait(false);
        }

        switch (offered.Count)
        {
            case 0 when seen.Count > 0:
                var never = Decide(sight, AskedFor.Read, seen[0], subject);
                return Refused(AuditMethod.Blocked, $"every item answering to that name is refused; for the first, {Blocked(never)}") with { Decided = AuditDeciders.Of(never) };
            case 0:
                return Unfound.Credential(items.Count > 0 ? sight.WhyUnseen(items[0], _source.Tags(items[0]), request.Field) : Unfound.Missing(Explain(CredentialFailure.NotFound)));
            case 1:
                return await DecideAsync(request, sight, offered[0], allowed, cancellationToken).ConfigureAwait(false);
        }

        if (request.Attachment is null)
        {
            if (Lacking(sight, offered, request.Field) is { } lacking)
            {
                return Refused(AuditMethod.InvalidRequest, lacking, EntryName.Shown(offered[0]));
            }

            // One left is still put to the person: the agent named several items, and only their own pick settles which.
            offered = [.. offered.Where(item => _source.Holds(item, request.Field, out _))];
        }

        if (offered.Count > MaximumCandidates)
        {
            return Refused(AuditMethod.InvalidRequest, $"more than {MaximumCandidates} items this agent can see answer to that name, too many to pick from; a person can rename or move some");
        }

        var display = EntryName.Shown(offered[0]);
        var use = ApprovalGate.UseOf(sight.Asker.Window, _reads, offered.Select(item => FieldOf(item, subject)).Order(StringComparer.Ordinal));
        var requester = new Requester(request.ClientName, request.ClientLabel, request.Reason);
        var question = Question(sight, AskedFor.PickToRead, [.. offered.Select(item => KeysOf(sight, item, subject, Decide(sight, AskedFor.Read, item, subject))[0])], requester) with { Standing = StandingOf(sight, Among), CanGoThrough = false, DecidedBy = AgentQuestion.SettingsOf(offered.Select(item => Decide(sight, AskedFor.Read, item, subject))) };

        if (allowed is { Answer.Picked.Item: { } picked } && allowed.Question.IsSame(question) && offered.Find(item => string.Equals(_source.ItemId(item), picked, StringComparison.Ordinal)) is { } chosen)
        {
            var key = question.Ask.Keys.First(each => string.Equals(each.Item, picked, StringComparison.Ordinal));
            return await DecideAsync(request, sight, chosen, new PersonsYes(Question(sight, AskedFor.Read, [key], requester), allowed.Answer, IsPicked: true), cancellationToken).ConfigureAwait(false);
        }

        if (_gate.IsInCooldown(use))
        {
            var why = _gate.RefusedLately(use);
            _narrate?.Invoke($"refused {display}: {why}");
            return Refused(AuditMethod.Cooldown, why, display);
        }

        var answer = await _gate.AskAsync(use, question, cancellationToken).ConfigureAwait(false);

        if (answer.Answer == ApprovalAnswer.SettingsChanged)
        {
            return new Judged(null);
        }

        if (!answer.Allows)
        {
            var why = Explain(answer.Answer, use);
            _narrate?.Invoke($"refused {display} for {question.Ask.Agent}: {why}");
            return Refused(answer.Answer.ToAuditMethod(), why, display);
        }

        return new Judged(null, new PersonsYes(question, answer));

        // One fewer to pick from is another question, and none left is a refusal.
        Standing Among(AgentAccess now)
        {
            List<DecidedRule> decisions = [.. offered.Where(item => Reaches(now, item, request.Field)).Select(item => Decide(now, AskedFor.Read, item, subject))];

            return decisions.Count == 0 ? Standing.Refused(now.WhyUnseen(offered[0], _source.Tags(offered[0]), request.Field))
                : decisions.TrueForAll(each => each.Rule == AccessRule.Block) ? Standing.Of(decisions)
                : decisions.Count < offered.Count || decisions.Exists(each => each.Rule == AccessRule.Block) ? new(StandsAs.AskedOtherwise)
                : Standing.Asked;
        }
    }

    /// <summary>A prompted request once the person has answered.</summary>
    private CredentialReply Answered(
        CredentialRequest request,
        EntryName name,
        string? itemId,
        string display,
        string use,
        string client,
        ApprovalAnswer answer,
        string approved,
        DecidedRule decided,
        CancellationToken cancellationToken)
    {
        if (!answer.Releases())
        {
            var refused = Explain(answer, use);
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
            return Unread(readFailure, use, request.Field, unfilled, display, client) with { Item = itemId, Typed = decided.Named };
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
            $"released {display} to {client} once",
            use);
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
        string use,
        string why,
        string allowedBy,
        AuditDecider by,
        DecidedRule decided,
        CancellationToken cancellationToken,
        AuditMethod method = AuditMethod.Allowed)
    {
        var client = Clients.ConnectedClient.Named(request.ClientLabel, request.ClientName);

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
            return Unread(readFailure, use, request.Field, unfilled, display, client) with { Item = itemId, Typed = decided.Named };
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
    public static string Blocked(DecidedRule decided) => decided.IsOutOfSight ? "nothing this agent can find answers to that"
        : decided.IsReadingOff ? "values can't be read into the conversation, unless the person turns on Read values for this agent in keypaste, under Agents"
        : decided.Level == RuleLevel.Rule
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
            InLine = _gate.InLine,
        };

    /// <summary>Hands back a release the peer can actually be sent, or a refusal saying why not.</summary>
    /// <param name="granted">The release, already authorized and already read.</param>
    /// <param name="display">The sanitized entry, for the refusal and the terminal.</param>
    /// <param name="narration">What to tell the operator when the release does leave.</param>
    /// <param name="askedUnder">The use a person was asked about, which an undeliverable release cools, or null where nobody was.</param>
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
    private CredentialReply Unread(CredentialFailure failure, string use, string field, string unfilled, string display, string client)
    {
        if (IsStale(failure))
        {
            return Refused(AuditMethod.VaultChanged, Stale(failure, display), display);
        }

        if (failure != CredentialFailure.Unfilled)
        {
            return Refused(
                AuditMethod.Failed,
                failure == CredentialFailure.NoSuchField && string.Equals(field, CredentialFields.Attachment, StringComparison.Ordinal) ? _noAttachment : Explain(failure),
                display);
        }

        var reason = unfilled.Length > 0 ? $"the item's {field} {unfilled}" : Explain(failure);

        _gate.CoolDown(use);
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

    private string Explain(ApprovalAnswer answer, string use) => answer switch
    {
        ApprovalAnswer.Denied => "a person refused this request",
        ApprovalAnswer.TimedOut => "nobody answered inside the window",
        ApprovalAnswer.AskedOnly => Ownership.SessionAuthority.NotAnsweredYet,
        ApprovalAnswer.Cancelled => ApprovalAnswers.StoppedWaiting,
        ApprovalAnswer.Busy => "another prompt was already waiting for an answer",
        ApprovalAnswer.Cooldown => _gate.RefusedLately(use),
        ApprovalAnswer.NoChannel => "there was nowhere to ask a person",
        ApprovalAnswer.Repeated => ApprovalAnswers.UsedAlready,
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
