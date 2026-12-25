using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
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

    private readonly ICredentialSource _source;
    private readonly IEntryNameLister _lister;
    private readonly ApprovalGate _gate;
    private readonly IAgentRules _rules;
    private readonly Action<string>? _narrate;
    private readonly Func<EntryName, bool> _requiresLiveApproval;
    private readonly UntilLockedAnswers _untilLocked = new();

    // The type each field was asked about under, so a refusal given for one type does not hold back the field once its type changes.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FieldType> _askedAs = new(StringComparer.Ordinal);

    /// <summary>Builds the handler over its four seams.</summary>
    /// <param name="source">Where entries are resolved and one field is read.</param>
    /// <param name="lister">Where names come from. Deliberately not the same seam.</param>
    /// <param name="gate">Where a human is asked, and where the deadline lives.</param>
    /// <param name="rules">The rules every agent's request is decided by; <see cref="IAgentRules.Defaults"/> asks about every value.</param>
    /// <param name="narrate">Optional: a line of running commentary for the operator's terminal.</param>
    /// <param name="requiresLiveApproval">
    /// Which entries are asked about every time, a protected environment's; null means the
    /// source's own answer (<see cref="ICredentialSource.RequiresLiveApproval"/>).
    /// </param>
    /// <exception cref="ArgumentNullException">Any of the four seams is null.</exception>
    public ApproverHandler(
        ICredentialSource source,
        IEntryNameLister lister,
        ApprovalGate gate,
        IAgentRules rules,
        Action<string>? narrate = null,
        Func<EntryName, bool>? requiresLiveApproval = null)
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
        _requiresLiveApproval = requiresLiveApproval ?? source.RequiresLiveApproval;
    }

    /// <summary>Raised as Always allows that last until the vault locks end, naming each and why.</summary>
    public event EventHandler<UntilLockedEnding>? UntilLockedEnding
    {
        add => _untilLocked.Ending += value;
        remove => _untilLocked.Ending -= value;
    }

    /// <summary>The Always allows one agent holds until the vault locks.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>Its answers.</returns>
    public IReadOnlyList<UntilLockedAnswer> UntilLockedOf(string agent) => _untilLocked.Of(agent);

    /// <summary>Every Always allow that lasts until the vault locks, for every agent.</summary>
    /// <returns>The answers, in no order.</returns>
    public IReadOnlyList<UntilLockedAnswer> UntilLockedHeld() => _untilLocked.All();

    /// <summary>Ends every Always allow one agent holds until the vault locks, as the person's End does; its saved rules stay.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>How many ended.</returns>
    public int EndUntilLocked(string agent) => _untilLocked.EndByPerson(agent);

    /// <summary>Raised after an Always allow that lasts until the vault locks is held or ends, on the thread that changed it.</summary>
    public event EventHandler? UntilLockedChanged
    {
        add => _untilLocked.Changed += value;
        remove => _untilLocked.Changed -= value;
    }

    /// <summary>Raised, on the thread that answered it, when a person chose Always allow on a card and it could not be kept, with why.</summary>
    public event EventHandler<string>? AlwaysAllowNotKept;

    /// <summary>Ends one Always allow that lasts until the vault locks.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>Whether it was held.</returns>
    public bool ForgetUntilLocked(UntilLockedAnswer answer) => _untilLocked.Forget(answer);

    /// <summary>Holds Always allows until <paramref name="lifetime"/> ends, ending every one an earlier unlock held.</summary>
    /// <param name="lifetime">The unlock now served.</param>
    public void ServeUntilLocked(SessionLifetime lifetime) => _untilLocked.Serve(lifetime);

    /// <summary>Whether a release of this entry is asked about live every time, as a protected environment's is.</summary>
    /// <param name="name">The entry.</param>
    /// <returns><see langword="true"/> when every release of it is asked about.</returns>
    public bool RequiresLiveApproval(EntryName name) => _requiresLiveApproval(name);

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

    /// <summary>Changes the rules as this owner does, sealing what it writes.</summary>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether the rules now hold the change.</returns>
    /// <remarks>
    /// A refusal a person gave for a field whose rule the change moves ends with it, so the field is decided by the new rule; an
    /// Always allow that lasts until the vault locks ends with any change to its agent's rules, every agent's included.
    /// </remarks>
    public bool TryChangeRules(Func<AgentRules, AgentRules> change, out string problem) => TryChangeRules(change, null, out problem);

    /// <summary>Changes the rules as this owner does for one agent, ending that agent's Always allows that last until the vault locks whatever the change was.</summary>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="agent">The agent the change is for, or null for one that names none.</param>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether the rules now hold the change.</returns>
    /// <remarks>Named, so removing an agent the rules never listed still ends what it holds.</remarks>
    public bool TryChangeRules(Func<AgentRules, AgentRules> change, string? agent, out string problem)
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
            _untilLocked.EndMoved(after);
        }

        if (agent is not null)
        {
            _untilLocked.EndAgent(agent);
        }

        return true;
    }

    /// <summary>Starts the ignored rules over as this owner does, once the person said so, ending each Always allow until the vault locks that the new rules no longer give.</summary>
    /// <param name="said">Why the rules were ignored when the person was asked, or null when they couldn't be read; nothing changes when that is no longer so.</param>
    /// <param name="problem">Why nothing changed, otherwise empty.</param>
    /// <returns>Whether the rules started over.</returns>
    public bool TryStartOver(string? said, out string problem)
    {
        if (!_rules.TryStartOver(said, out problem))
        {
            return false;
        }

        if (_rules.TryRead(out var after, out _))
        {
            _untilLocked.EndMoved(after);
        }

        return true;
    }

    /// <summary>Whether a change to the rules moved how a cooldown key's field is decided, for any agent; never for a key naming no field, such as a run's.</summary>
    private bool Moved(AgentRules? before, AgentRules after, string cooldownKey)
    {
        var bar = cooldownKey.IndexOf('|', StringComparison.Ordinal);

        if (bar < 0)
        {
            return false;
        }

        var subject = RequestSubject.Parse(cooldownKey[(bar + 1)..]);
        var resolved = _source.TryResolve(cooldownKey[..bar], out var name, out _);
        var item = resolved ? _source.ItemId(name!) : null;
        FieldType? type = !resolved ? null
            : !subject.IsAttachment && string.Equals(subject.Name, CredentialFields.Attachment, StringComparison.Ordinal) ? HeldType(name!, subject.Name)
            : TypeOf(name!, subject);

        return before is null || !string.Equals(before.Governing(item, subject, type), after.Governing(item, subject, type), StringComparison.Ordinal);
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

    /// <summary>How the rules decide one agent's request for one field or attachment of an entry, and what a release of it carries.</summary>
    /// <param name="rules">The rules now.</param>
    /// <param name="agent">The agent's name, or null for an unnamed one.</param>
    /// <param name="name">The entry.</param>
    /// <param name="subject">The field as a request names it, or the attachment.</param>
    /// <returns>The decision.</returns>
    public DecidedRule Decide(AgentRules rules, string? agent, EntryName name, RequestSubject subject)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(subject);

        var decided = rules.Decide(agent, _source.ItemId(name), subject, TypeOf(name, subject), ProjectTag.ProjectsOf(_source.Tags(name)));
        return !subject.IsAttachment && !CredentialFields.IsRequestWord(subject.Name) && _source.IsNotSecret(name, subject.Name) ? decided.ForNotSecret() : decided;
    }

    /// <summary>How the rules decide one text variable of a run's set for one agent: its own field, even one called <c>totp</c> or <c>attachment</c>.</summary>
    /// <param name="rules">The rules now.</param>
    /// <param name="agent">The agent's name, or null for an unnamed one.</param>
    /// <param name="name">The entry holding it.</param>
    /// <param name="field">A standard field, or a custom field by its name.</param>
    /// <returns>The decision.</returns>
    public DecidedRule DecideVariable(AgentRules rules, string? agent, EntryName name, string field)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);

        if (CredentialFields.IsStandard(field))
        {
            return Decide(rules, agent, name, field);
        }

        var decided = rules.DecideHeld(agent, _source.ItemId(name), field, HeldType(name, field), ProjectTag.ProjectsOf(_source.Tags(name)));
        return _source.IsNotSecret(name, field) ? decided.ForNotSecret() : decided;
    }

    /// <summary>How the rules decide a value the vault does not hold: as a Secret, never looser, since it has no type yet.</summary>
    /// <param name="rules">The rules now.</param>
    /// <param name="agent">The agent's name, or null for an unnamed one.</param>
    /// <param name="field">The field it is to be kept in.</param>
    /// <param name="projects">The projects it is for.</param>
    /// <returns>The decision.</returns>
    public static DecidedRule DecideMissing(AgentRules rules, string? agent, RequestSubject field, IReadOnlyList<string> projects)
    {
        ArgumentNullException.ThrowIfNull(rules);

        return rules.Decide(agent, null, field, FieldType.Secret, projects);
    }

    /// <summary>Whether an agent may ask to run a command at all, and what says it may not.</summary>
    /// <param name="rules">The rules now.</param>
    /// <param name="agent">The agent's name, or null for an unnamed one.</param>
    /// <param name="decider">What decided a refusal, otherwise null.</param>
    /// <returns><see langword="true"/> when it may; each command is still asked about.</returns>
    public static bool MayRun(AgentRules rules, string? agent, [NotNullWhen(false)] out AuditDecider? decider)
    {
        ArgumentNullException.ThrowIfNull(rules);

        decider = rules.Runs(agent) ? null
            : agent is not null && rules.RunFor(agent) is false ? AuditDecider.OfNamedRule($"runs for {agent}") : AuditDecider.Default;
        return decider is null;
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
        if (!AgentSight.TryRead(request.Exposure, out var sight, out _))
        {
            return ValueTask.FromResult(
                new NamesReply(false, [], "this bridge's --expose is not usable", true) { Refusal = AuditMethod.Failed });
        }

        if (!_rules.TryRead(out _, out var problem))
        {
            _narrate?.Invoke($"refused a listing: {Unusable(problem)}");
            return ValueTask.FromResult(new NamesReply(false, [], Unusable(problem), true) { Refusal = AuditMethod.Failed });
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

        if (!AgentSight.TryRead(request.Exposure, out var sight, out _))
        {
            return ValueTask.FromResult(
                new FindReply(false, [], "this bridge's --expose is not usable", true) { Refusal = AuditMethod.Failed });
        }

        if (!_rules.TryRead(out var rules, out var problem))
        {
            _narrate?.Invoke($"refused a search: {Unusable(problem)}");
            return ValueTask.FromResult(new FindReply(false, [], Unusable(problem), true) { Refusal = AuditMethod.Failed });
        }

        var query = request.Query;

        if (query.IsEmpty)
        {
            return ValueTask.FromResult(
                new FindReply(false, [], "a search names text, a host, a kind, a related item or a project", true) { Refusal = AuditMethod.InvalidRequest });
        }

        if (!_lister.TryIndex(sight, rules.Shows(Named(request.ClientLabel), FieldType.Text), rules.ShowsLinkedHosts, out var index, out var failure))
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

        if (!AgentSight.TryRead(request.Exposure, out var sight, out var globError))
        {
            return Refused(AuditMethod.Failed, $"this bridge's --expose is not usable: {globError}");
        }

        if (!_rules.TryRead(out var rules, out var unusable))
        {
            _narrate?.Invoke($"refused a request: {Unusable(unusable)}");
            return Refused(AuditMethod.Failed, Unusable(unusable));
        }

        if (!_source.TryResolve(request.Entry, out var name, out var failure))
        {
            if (failure == CredentialFailure.Ambiguous && _source.TryChoose(request.Entry, out var items, out failure))
            {
                return await PickAsync(request, rules, sight, items, connectionId, cancellationToken).ConfigureAwait(false);
            }

            return Unresolved(failure);
        }

        return await DecideAsync(request, rules, sight, name, connectionId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Releases the item's field a person chose among a value prompt's suggestions with Use this, as an approved request for it is released:
    /// the person's click is the answer, so nobody is asked again, but everything else is checked again now, after it. The item is found
    /// by its ID, never its path; the field must be one an agent may ever be given; a protected stage's item is refused, being asked only in
    /// its own prompt; for an agent, the bridge must reach the field and no Block may cover it; and the read is of the saved file, with
    /// placeholders filled as any release fills them.
    /// </summary>
    /// <param name="request">The field as a request for it, with the asking agent's bridge, or none for a run or the hook.</param>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="forAgent">Whether an agent asked, whose bridge and rules apply; a run or the hook is the person's own terminal.</param>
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

        if (!AgentSight.TryRead(request.Exposure, out var sight, out var globError))
        {
            return Refused(AuditMethod.Failed, $"this bridge's --expose is not usable: {globError}");
        }

        if (!_rules.TryRead(out var rules, out var unusable))
        {
            return Refused(AuditMethod.Failed, Unusable(unusable));
        }

        if (_source.ItemNamed(item) is not { } name)
        {
            return Refused(AuditMethod.VaultChanged, "the item the person chose is no longer in the vault, or no longer one item");
        }

        var display = EntryName.Shown(name);

        if (RequiresLiveApproval(name))
        {
            return Refused(AuditMethod.VaultChanged, "the item the person chose is now in a protected stage, which is asked about only in its own prompt", display) with { Item = item };
        }

        // A person's own run or hook is decided as Every agent is for the release form: a rule naming a type gives no more to a terminal than to an agent.
        var decided = Decide(rules, null, name, Subject(request));

        if (!forAgent && decided.Rule == AccessRule.Block && decided.Target.NamedOnly)
        {
            return Refused(AuditMethod.Blocked, Blocked(decided), display) with { Item = item, Typed = decided.Named, Decided = AuditDecider.Of(decided) };
        }

        if (forAgent)
        {
            if (!Reaches(sight, name, request.Field))
            {
                return Refused(AuditMethod.OutOfScope, "the item is outside what this agent can see through this bridge") with { Item = item };
            }

            decided = Decide(rules, Named(request), name, Subject(request));

            if (decided.Rule == AccessRule.Block)
            {
                return Refused(AuditMethod.Blocked, Blocked(decided), display) with { Item = item, Typed = decided.Named, Decided = AuditDecider.Of(decided) };
            }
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
    private bool Reaches(IAgentSight sight, EntryName name, string field) =>
        sight.Permits(name, _source.Tags(name), field);

    /// <summary>Why a request for a field none of these items holds is refused before a person is asked, naming the fields the agent may ask for instead; null when one holds it.</summary>
    private string? Lacking(IAgentSight sight, IReadOnlyList<EntryName> names, string field)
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
    /// A field whose whole value is a reference is decided as its source: the source's type and rule decide it and the source is read, as
    /// one credential, and the prompt and the log line name both fields. The bridge must reach both items. A reference that leads nowhere is
    /// refused, never released as its text (law 7).
    /// </remarks>
    private async ValueTask<CredentialReply> DecideAsync(
        CredentialRequest request,
        AgentRules rules,
        IAgentSight sight,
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
            return Refused(AuditMethod.OutOfScope, "the item is outside what this agent can see through this bridge");
        }

        if (!sight.Permits(name, _source.Tags(name), request.Field))
        {
            return Refused(AuditMethod.OutOfScope, "this agent reaches the item through an environment tag, which lets it see only the item's environment variables");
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
                var through = new Referred(name, request.Field, source.Shown, RequiresLiveApproval(name));

                if (!sight.Permits(source.Item, _source.Tags(source.Item), source.Field))
                {
                    return Refused(AuditMethod.OutOfScope, $"the field is a reference to {source.Shown}, which this agent can't reach through this bridge", EntryName.Shown(name)) with { Item = _source.ItemId(name) };
                }

                var reply = await DecideAsync(request with { Field = source.Field }, rules, sight, source.Item, connectionId, cancellationToken, through).ConfigureAwait(false);

                // The line names the field asked for, and in its reason the source that decided it.
                return reply with { Entry = EntryName.Shown(name), Item = _source.ItemId(name), Typed = through.Naming(reply.Typed) };
            }
        }

        var display = EntryName.Shown(name);
        var itemId = _source.ItemId(name);

        var subject = Subject(request);
        var agent = Named(request);
        var decided = Decide(rules, agent, name, subject);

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

        // A protected environment's value is asked about every time, as a run of its set is: no rule or always answer releases it.
        var live = RequiresLiveApproval(name) || referred?.Live == true;

        // So is a value the person typed at this agent's request, which a rule or an always answer would otherwise hand back to it (T-77).
        var typed = TypedForThis(name, request.Field, agent);
        var everyTime = live || typed is not null;

        if (decided.Rule == AccessRule.Allow && !everyTime)
        {
            return Unasked(request, name, itemId, display, cooldownKey, Allowed(decided), AllowedBy(decided), AuditDecider.Of(decided), decided, cancellationToken);
        }

        // After a Block, a protected item and every rule that allows: an answer that lasts until the vault locks only spares a question.
        if (!everyTime && agent is not null && itemId is not null && !decided.Target.NamedOnly && _untilLocked.Holds(new UntilLockedAnswer(agent, itemId, subject), rules, decided.Target.Type))
        {
            return Unasked(
                request,
                name,
                itemId,
                display,
                cooldownKey,
                $"released without asking: the person allows this item's {decided.Target.One} to this agent until the vault locks",
                $"this item's {decided.Target.One} allowed until the vault locks",
                AuditDecider.OfNamedRule($"this item's {decided.Target.One}, until the vault locks"),
                decided,
                cancellationToken,
                AuditMethod.UntilLocked);
        }

        var lasts = rules.AlwaysAllowLasts;
        var offersAlways = !everyTime && agent is not null && itemId is not null && HasRoom(rules);
        var prompt = ApprovalPrompt.For(request.ClientName, referred?.Name ?? name, referred?.Asked ?? Subject(request).Shown, request.Reason, request.ClientLabel) with
        {
            Item = itemId,
            Protected = live,
            TypedFor = typed,
            OffersAlways = offersAlways,
            AlwaysLasts = lasts,
            Typed = decided.Named,
        };
        _askedAs[cooldownKey] = decided.Type;
        var answer = await _gate.AskAsync(cooldownKey, prompt, cancellationToken, ApprovalGate.Asker(request.ClientLabel, connectionId)).ConfigureAwait(false);
        var unremembered = answer switch
        {
            ApprovalAnswer.AlwaysAllowed when lasts == AlwaysAllowLasts.UntilLocked => Hold(new UntilLockedAnswer(agent!, itemId!, subject), display, decided.Target.Type),
            ApprovalAnswer.AlwaysAllowed => Remember(held => held.Remembering(new RememberedAnswer(agent!, itemId!, subject, AccessRule.Allow), confirmed: true)),
            _ => null,
        };
        SayNotKept(unremembered);
        var approved = (answer, lasts, unremembered) switch
        {
            (not ApprovalAnswer.AlwaysAllowed, _, _) => "a person approved this one request",
            (_, AlwaysAllowLasts.UntilLocked, null) => UntilLockedAnswers.ApprovedUntilLocked,
            (_, _, null) => "a person approved this request and always allows this item's field to this agent",
            _ => $"a person approved this one request; keypaste could not keep Always allow: {unremembered}",
        };

        return Answered(request, name, itemId, display, cooldownKey, prompt.Client, answer, Lasting(answer, lasts, unremembered), approved, decided, cancellationToken);
    }

    /// <summary>The mark of a value the person typed at this agent's request, or null when they typed it for another agent or for none.</summary>
    private TypedMark? TypedForThis(EntryName name, string field, string? agent) =>
        _source.TypedFor(name, field) is { } mark && string.Equals(mark.Agent, agent ?? string.Empty, StringComparison.Ordinal) ? mark : null;

    /// <summary>Whether this agent's request for this field is asked every time: a protected environment's, or a value the person typed at its request.</summary>
    private bool AskedEveryTime(EntryName name, string field, string? agent) => RequiresLiveApproval(name) || TypedForThis(name, field, agent) is not null;

    /// <summary>Whether a new Always allow has room where the setting keeps it: in memory until the vault locks, or in the rules file.</summary>
    private bool HasRoom(AgentRules rules) =>
        rules.AlwaysAllowLasts == AlwaysAllowLasts.UntilLocked ? _untilLocked.HasRoom : rules.HasRoom;

    /// <summary>Holds a person's Always allow in memory until the vault locks, under the agent's rules now.</summary>
    /// <returns>Null once it holds, otherwise why it does not.</returns>
    internal string? Hold(UntilLockedAnswer answer, string shown, FieldType? type = null)
    {
        if (!_rules.TryRead(out var now, out var problem))
        {
            return Unusable(problem);
        }

        return _untilLocked.Keep(answer, now.GoverningAgent(answer.Agent), shown, type)
            ? null
            : $"the vault locked, or keypaste already holds {AgentRules.MaximumRemembered} answers until the vault locks";
    }

    /// <summary>How the operator's terminal says a prompted release lasts.</summary>
    private static string Lasting(ApprovalAnswer answer, AlwaysAllowLasts lasts, string? unremembered) => (answer, lasts, unremembered) switch
    {
        (ApprovalAnswer.AlwaysAllowed, AlwaysAllowLasts.UntilLocked, null) => ", and until the vault locks",
        (ApprovalAnswer.AlwaysAllowed, _, null) => ", and always from now on",
        _ => " once",
    };

    /// <summary>The agent a request's answers are remembered for: its bridge's label when it names one, otherwise null, which Settings alone decides.</summary>
    private static string? Named(CredentialRequest request) => Named(request.ClientLabel);

    private static string? Named(string? label) => AgentNames.IsNamed(label) ? label : null;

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
    /// the agent did not name one item, so nothing is released unasked, whatever the rule for the field.
    /// </summary>
    /// <remarks>
    /// Only the items the agent can see whose field is not Blocked are offered, so one it cannot get is never shown to be
    /// there; when that leaves one, the request is decided as one naming it. Of those,
    /// the ones that hold the field are put to the person. Exactly the picked item's field is read, by its UUID, once the person allows it.
    /// </remarks>
    private async ValueTask<CredentialReply> PickAsync(
        CredentialRequest request,
        AgentRules rules,
        IAgentSight sight,
        IReadOnlyList<AnsweringItem> items,
        string connectionId,
        CancellationToken cancellationToken)
    {
        var agent = Named(request);
        var subject = Subject(request);

        List<AnsweringItem> seen = [.. items.Where(item => Reaches(sight, item.Name, request.Field))];

        List<AnsweringItem> offered = [.. seen.Where(item => Decide(rules, agent, item.Name, subject).Rule != AccessRule.Block)];

        switch (offered.Count)
        {
            case 0 when seen.Count > 0:
                return Refused(AuditMethod.Blocked, "every item answering to that name holds the field as a type blocked for this agent") with { Decided = AuditDecider.Of(Decide(rules, agent, seen[0].Name, subject)) };
            case 0:
                return Refused(AuditMethod.OutOfScope, "the item is outside what this agent can see through this bridge");
            case 1:
                return await DecideAsync(request, rules, sight, offered[0].Name, connectionId, cancellationToken).ConfigureAwait(false);
        }

        if (request.Attachment is null)
        {
            if (Lacking(sight, [.. offered.Select(item => item.Name)], request.Field) is { } lacking)
            {
                return Refused(AuditMethod.InvalidRequest, lacking, EntryName.Shown(offered[0].Name));
            }

            // One left is still put to the person: the agent named several items, and a rule never settles which.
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

        // The pick answers what an Ask would put, among the items offered now, so a field edited into a Blocked type is never released by it,
        // and a target only a named rule loosens is never released by a pick.
        if (agent is not null
            && rules.PickFor(agent, request.Entry, subject) is { } kept
            && offered.FirstOrDefault(item => string.Equals(item.Name.Uuid, kept, StringComparison.OrdinalIgnoreCase)) is { } always
            && Decide(rules, agent, always.Name, subject) is { Target.NamedOnly: false } pickedRule
            && rules.DecidePicked(agent, kept, subject, TypeOf(always.Name, subject), ProjectTag.ProjectsOf(_source.Tags(always.Name))) == AccessRule.Allow
            && !AskedEveryTime(always.Name, request.Field, agent))
        {
            return Unasked(
                request,
                always.Name,
                always.Name.Uuid,
                display,
                CooldownKey(always.Name, subject),
                "released without asking: the person always picks this item for that name for this agent",
                "this pick always allowed",
                AuditDecider.OfNamedRule("this item for that name"),
                pickedRule,
                cancellationToken);
        }

        if (agent is not null
            && _untilLocked.PickFor(agent, request.Entry, subject) is { } heldPick
            && offered.FirstOrDefault(item => string.Equals(item.Name.Uuid, heldPick.Item, StringComparison.OrdinalIgnoreCase)) is { } chosen
            && Decide(rules, agent, chosen.Name, subject) is { Target.NamedOnly: false } chosenRule
            && rules.DecidePicked(agent, heldPick.Item, subject, TypeOf(chosen.Name, subject), ProjectTag.ProjectsOf(_source.Tags(chosen.Name))) == AccessRule.Allow
            && !AskedEveryTime(chosen.Name, request.Field, agent)
            && _untilLocked.Holds(heldPick, rules, chosenRule.Target.Type))
        {
            return Unasked(
                request,
                chosen.Name,
                chosen.Name.Uuid,
                display,
                CooldownKey(chosen.Name, subject),
                "released without asking: the person picks this item for that name for this agent until the vault locks",
                "this pick allowed until the vault locks",
                AuditDecider.OfNamedRule("this item for that name, until the vault locks"),
                chosenRule,
                cancellationToken,
                AuditMethod.UntilLocked);
        }

        var lasts = rules.AlwaysAllowLasts;
        List<ItemCandidate> candidates = [.. offered.Select(item => Candidate(item) with { Protected = RequiresLiveApproval(item.Name) })];
        var offersAlways = agent is not null && HasRoom(rules) && !offered.Any(item => AskedEveryTime(item.Name, request.Field, agent));
        var prompt = ApprovalPrompt.For(request.ClientName, shared, Subject(request).Shown, request.Reason, request.ClientLabel) with
        {
            Candidates = candidates,
            OffersAlways = offersAlways,
            AlwaysLasts = lasts,
            Typed = string.Join(", ", offered.Select(item => Decide(rules, agent, item.Name, subject).Named).Distinct(StringComparer.Ordinal)),
        };
        var pick = await _gate.AskPickingAsync(cooldownKeys, prompt, cancellationToken, ApprovalGate.Asker(request.ClientLabel, connectionId)).ConfigureAwait(false);
        var picked = pick.Picked is { } index ? candidates[index] : null;
        var unremembered = (pick.Answer, picked, lasts) switch
        {
            (ApprovalAnswer.AlwaysAllowed, not null, AlwaysAllowLasts.UntilLocked) => Hold(new UntilLockedAnswer(agent!, picked.Item, subject, request.Entry), EntryName.Shown(picked.Name), TypeOf(picked.Name, subject)),
            (ApprovalAnswer.AlwaysAllowed, not null, _) => Remember(held => held.Remembering(new RememberedPick(agent!, request.Entry, subject, picked.Item), confirmed: true)),
            _ => null,
        };
        SayNotKept(unremembered);
        var approved = (pick.Answer, lasts, unremembered) switch
        {
            (not ApprovalAnswer.AlwaysAllowed, _, _) => "a person picked this item and approved this one request",
            (_, AlwaysAllowLasts.UntilLocked, null) => UntilLockedAnswers.PickedUntilLocked,
            (_, _, null) => "a person picked this item and always gives it to this agent for that name",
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
            Decide(rules, agent, picked?.Name ?? shared, subject),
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
    private static string Allowed(DecidedRule decided) => decided.Level switch
    {
        RuleLevel.Item => $"released without asking: the person always allows this item's {decided.Target.One} to this agent",
        RuleLevel.Rule => $"released without asking: the person allows {decided.By!.Scope}",
        _ => $"released without asking: agents get {decided.Target.Shown} without asking unless the person sets a rule",
    };

    /// <summary>The answer that allowed a release, as the operator's terminal names it.</summary>
    private static string AllowedBy(DecidedRule decided) => decided.Level switch
    {
        RuleLevel.Item => $"this item's {decided.Target.One} always allowed",
        RuleLevel.Rule => $"{decided.By!.Scope} allowed",
        _ => $"{decided.Target.Shown} allowed by default",
    };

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
    public static string Blocked(DecidedRule decided) => decided.Level switch
    {
        RuleLevel.Item => $"the person always refuses this item's {decided.Target.One} to this agent",
        RuleLevel.Rule => $"the person blocks {decided.By!.Scope}",
        _ when decided.Target.NamedOnly => $"{decided.Target.Shown} are never released unless the person allows them by name in the app",
        _ => $"{decided.Target.Shown} are blocked for agents",
    };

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
    /// <param name="Source">The source, as <see cref="ReferenceSource.Shown"/> names it.</param>
    /// <param name="Live">Whether the referring item is asked about every time, as a protected environment's is.</param>
    private sealed record Referred(EntryName Name, string Field, string Source, bool Live)
    {
        /// <summary>What a prompt says is asked for: the field, then the source, such as <c>STRIPE_KEY → work/Stripe › password</c>.</summary>
        internal string Asked => $"{EntryNameSanitizer.Sanitize(Field).Text} → {Source}";

        /// <summary>How the operator's terminal names the request.</summary>
        internal string Display => $"{EntryName.Shown(Name)} › {Asked}";

        /// <summary>The type and release form a line names, after the source that decided them.</summary>
        internal string Naming(string? typed) => typed is { Length: > 0 } ? $"reference to {Source}; {typed}" : $"reference to {Source}";
    }
}
