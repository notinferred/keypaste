using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Clients;
using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// What one agent sees of the open vault and may do in it, read once for each request, so a request is never judged by the sentences of
/// two moments. The one place that asks them for an agent.
/// </summary>
/// <remarks>
/// <para>
/// An agent nobody connected in the vault, and one without a name, are told no names and asked about for each use: they ask for what all
/// agents see, get nothing of it without asking, and are refused what all agents, or the name one gives, never get. One without a name sees
/// none of it that its own setup line didn't show: nothing the person says can name it, so its line is the only thing that ever narrowed it alone.
/// </para>
/// <para>
/// Any program can give a connected agent's name, so a yes, its own or all agents', counts only for the program the person has in mind
/// (<see cref="AgentStanding"/>). For any other nothing goes unasked, and it is held to the stricter of what is set with those yeses and
/// without them: one can lift a never, and one gone can leave an ask that a never held over. A program its maker's check says is another's is held to what refuses the agent and to what refuses all agents, and is told no names.
/// Where this system can check who made the tool of that name, neither is a program nobody can say that of, unless the person chose any program.
/// </para>
/// </remarks>
public sealed class AgentAccess : IAgentSight
{
    private static readonly RequestSubject[] _named = [RequestSubject.OfField("username"), RequestSubject.OfField("url"), RequestSubject.OfField("notes")];

    private static readonly RequestSubject _password = RequestSubject.OfField("password");

    private readonly EntryExposure? _limit;
    private readonly KnownAgent? _known;
    private readonly IReadOnlyList<Who> _heldTo;
    private readonly bool _mayBeTheTool;
    private readonly LinkedAccess _withYeses;

    /// <param name="linked">What is set, read against the open vault.</param>
    /// <param name="rules">The agents connected in it.</param>
    /// <param name="asker">Who asks.</param>
    /// <param name="line">The patterns its setup line showed it, which hold only an agent without a name.</param>
    /// <param name="now">The moment.</param>
    /// <param name="asOf">Which of the owner's changes to what is set it was read after.</param>
    public AgentAccess(LinkedAccess linked, AgentRules rules, AskingAgent asker, IReadOnlyList<string> line, DateTimeOffset now, int asOf = 0)
    {
        ArgumentNullException.ThrowIfNull(linked);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(asker);
        ArgumentNullException.ThrowIfNull(line);

        (Asker, Rules, Who, Now, Line, AsOf) = (asker, rules, Who.Asking(asker.Label), now, line, asOf);
        _limit = Who.Name is null ? EntryExposure.LimitOf(line) : null;
        _known = Who.Name is { } name ? rules.Agents.FirstOrDefault(agent => string.Equals(agent.Name, name, StringComparison.Ordinal)) : null;
        IsConnected = Who.Name is null || _known is not null;
        _mayBeTheTool = asker.Maker.Check != MakerCheck.Differs && (Who.Name is not { } named || ToolMaker.CheckedHere(named) is not { } made || ToolMaker.Proven(asker.Maker) == made);
        HasItsYeses = _known is not null && asker.Maker.Check != MakerCheck.Differs && (_known.IsAnyProgram || (_known.IsConfirmed
            && (_known.Maker is { } maker ? ToolMaker.Proven(asker.Maker)?.Token == maker : _known.Run is not null && _known.Run == asker.Run)));
        _heldTo = Who.Name is not null && (_known is null || asker.Maker.Check == MakerCheck.Differs) ? [Who, Who.AllAgents] : [Who];
        _withYeses = linked;
        Linked = HasItsYeses || Who.Name is null ? linked : ((IAccessReader)linked).Read(linked.Sentences.WithoutYeses());
        IsRecognized = _known is not null && (_mayBeTheTool || (_known.IsAnyProgram && asker.Maker.Check != MakerCheck.Differs));
        Names = !IsRecognized || _known!.SawLess ? new Nothing() : this;
    }

    /// <summary>What decides for a connected agent once it is known to be the person's tool, whatever program asks now.</summary>
    /// <param name="linked">What is set, read against the open vault.</param>
    /// <param name="rules">The agents connected in it.</param>
    /// <param name="agent">The agent's name, or null for one without a name.</param>
    /// <param name="now">The moment.</param>
    internal static AgentAccess AsItIsSet(LinkedAccess linked, AgentRules rules, string? agent, DateTimeOffset now) =>
        new(linked, rules with { Agents = [.. rules.Agents.Select(known => known with { IsAnyProgram = true })] }, new AskingAgent(agent, string.Empty), [], now);

    /// <summary>Who asks, as it was checked.</summary>
    internal AskingAgent Asker { get; }

    /// <summary>The patterns its setup line showed it.</summary>
    internal IReadOnlyList<string> Line { get; }

    /// <summary>Which of the owner's changes to what is set it was read after.</summary>
    internal int AsOf { get; }

    /// <summary>Whether what the person lets the agent and all agents do without asking counts for the program that asks.</summary>
    internal bool HasItsYeses { get; }

    /// <summary>Whether the person has to say first whether it is their tool. Where the tool's maker can be checked only a program that maker signed asks them, and nothing is asked that couldn't be kept.</summary>
    internal bool NeedsConfirming => _known is not null && Rules.AwaitsAnswer(_known.Name, _known.Connection) && _mayBeTheTool && !Rules.AsksUnlessBlocked;

    /// <summary>The agent's ID in the rules, which another connection of it doesn't have.</summary>
    internal string? Connection => _known?.Connection;

    /// <summary>Whether it is connected in this vault and the program can be the tool it says, or the person lets any program use that name.</summary>
    internal bool IsRecognized { get; }

    /// <summary>What a connected agent is told in place of names while nothing shows that the program is the tool it says; empty for any other.</summary>
    internal string WhyNotRecognized => IsRecognized || _known is not { Name: var name } ? string.Empty : NotRecognized(name, Asker.Maker.Check);

    /// <summary>Whether it is told names; one that isn't reads <see cref="NothingGiven"/> for whatever it names itself and doesn't get.</summary>
    internal bool IsToldNames => Names == this;

    /// <summary>The agent the program that asks is taken for, which an item it saved is marked as created by; null for one its yeses don't count for, since its name proves nothing.</summary>
    internal string? KnownAs => HasItsYeses ? Who.Name : null;

    /// <summary>What decides.</summary>
    public LinkedAccess Linked { get; }

    /// <summary>Who asks.</summary>
    public Who Who { get; }

    /// <summary>The moment it is decided at.</summary>
    public DateTimeOffset Now { get; }

    internal AgentRules Rules { get; }

    /// <summary>How many values it may ask for in one request: never more than the default for an agent whose yeses don't count, nor while the rules the person set can't be followed.</summary>
    internal int MostTogether => Math.Min(_heldTo.Min(Linked.Sentences.MostTogether), !HasItsYeses || Rules.AsksUnlessBlocked ? SetRequestRules.DefaultFields : SetRequestRules.MaximumFields);

    /// <summary>Whether the person connected it in this vault, without which a named agent searches and lists nothing; one without a name counts as connected.</summary>
    internal bool IsConnected { get; }

    /// <summary>
    /// What it is told the names of: what it can see, or nothing for one without a name or nobody connected, for a program that isn't recognized as the tool it says, and while
    /// the rules aren't used for one that saw less than a newly connected agent does by them. It can still ask for what it names itself.
    /// </summary>
    internal IAgentSight Names { get; }

    /// <inheritdoc/>
    public ExposureReach Reach(EntryName name, IEnumerable<string> tags) => Reach(Linked.Named(name, tags), name, tags);

    /// <summary>How much of an entry the agent may name once the entry, or a folder it is in, has another name or place.</summary>
    /// <param name="name">Its name now.</param>
    /// <param name="tags">Its own tags, which it keeps.</param>
    /// <param name="to">Where it will be.</param>
    /// <returns>The reach.</returns>
    public ExposureReach ReachOnce(EntryName name, IEnumerable<string> tags, NewPlace to)
    {
        ArgumentNullException.ThrowIfNull(to);

        return Reach([.. Linked.Named(name, tags).Select(item => item with { Name = to.Name, Folders = to.IsMove ? Linked.FoldersNamed(to.Name.GroupPath) : item.Folders })], to.Name, tags);
    }

    /// <inheritdoc/>
    public bool Permits(EntryName name, IEnumerable<string> tags, string field) => Permits(Linked.Named(name, tags), name, tags, field);

    /// <summary>Whether it may name one field of an entry asked for in an environment, which its scope has to be on for as well.</summary>
    /// <param name="name">The entry.</param>
    /// <param name="tags">Its own tags.</param>
    /// <param name="field">The field.</param>
    /// <param name="place">The environment, or null when none was named.</param>
    internal bool Permits(EntryName name, IEnumerable<string> tags, string field, AskedPlace? place) =>
        Permits(name, tags, field) && (place is null || Linked.Named(name, tags).All(item => FindsThrough(item, RequestSubject.OfField(field), place.Stage)));

    /// <summary>Why asking for an item it can't see is refused, for the person's log alone: one that isn't there would be refused too, or the person said Never to this one. Null where it is asked about as one that isn't there is.</summary>
    /// <param name="asked">What it asks to do.</param>
    /// <param name="name">The item, which is there.</param>
    /// <param name="tags">Its own tags.</param>
    /// <param name="field">The field.</param>
    /// <param name="place">The environment it was asked for in, or null when none was named.</param>
    internal LoggedAs? WhyRefused(AskedFor asked, EntryName name, IReadOnlyList<string> tags, RequestSubject field, AskedPlace? place)
    {
        var items = Linked.Named(name, tags);
        MappedItem added = new(string.Empty, null, place?.Tags ?? [], Linked.FoldersNamed(name.GroupPath));

        if (items.Any(item => IsNever(item, field, item.KindOf(field))) || !Permits([added], name, added.Tags, field.Name) || (place is not null && !FindsThrough(added, field, place.Stage)))
        {
            return WhyUnseen(name, tags, field, place);
        }

        return items.Select(item => DecideUnseen(asked, new AskedKey(field.Name, name.Title, item.Id, field, item.KindOf(field)), place)).FirstOrDefault(decided => decided.Rule == AccessRule.Block) is { Rule: AccessRule.Block } never
            ? new LoggedAs(AuditMethod.Blocked, ApproverHandler.Blocked(never)) { Decided = AuditDeciders.Of(never), Entries = [EntryName.Shown(name)], Items = [.. items.Select(item => item.Id)] }
            : null;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Shown(EntryName name, IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        var items = Linked.Named(name, tags);
        return [.. tags.Where(tag => ProjectTag.Read(tag) is not { Kind: ProjectTagKind.Member } member || items.All(item => item.Subjects.Append(_password).Any(field => FindsThrough(item, field, new KeyStage(member.Project!, member.Environment!)))))];
    }

    /// <summary>An item as a reply names it to the agent, which never tells it a project it can't find.</summary>
    /// <param name="name">The item.</param>
    /// <param name="tags">Its own tags.</param>
    internal string Told(EntryName name, IReadOnlyList<string> tags) =>
        EntryName.Shown(new EntryName(EnvConvention.ToldGroupPath(name.GroupPath, ProjectTag.ProjectsOf(Shown(name, tags))), name.Title));

    private bool FindsThrough(MappedItem item, RequestSubject field, KeyStage stage) => _heldTo.All(who => Linked.FindsThrough(who, item, field, stage, Now));

    /// <summary>Why a program that uses a tool's name isn't taken for it, and what the person can do where that would change it.</summary>
    /// <param name="agent">The name it gives.</param>
    /// <param name="check">What was found of its maker.</param>
    /// <returns>It, as a sentence for the agent.</returns>
    internal static string NotRecognized(string agent, MakerCheck check) =>
        "keypaste can't tell that this program is the tool it says it is, so it shows it no names."
        + (!ToolMaker.CanBeAnyProgram(agent) ? " Ask the person to restart this tool, then call again."
            : check != MakerCheck.Differs ? " Ask the person to let any program use this tool's name, on its page in keypaste under Agents, then call again."
            : string.Empty);

    // Whether each other field of an entry reached whole may be named is told by Permits.
    private ExposureReach Reach(IReadOnlyList<MappedItem> items, EntryName name, IEnumerable<string> tags) =>
        Permits(items, name, tags, SaveRequestRules.Password) ? ExposureReach.Entry
        : items.Any(item => item.Subjects.Concat(_named).Any(subject => IsInLimit(name, tags, subject.Name) && IsShown([item], subject))) ? ExposureReach.SomeFields
        : ExposureReach.None;

    private bool Permits(IReadOnlyList<MappedItem> items, EntryName name, IEnumerable<string> tags, string field) =>
        IsInLimit(name, tags, field) && IsShown(items, RequestSubject.OfField(field));

    // keypaste's own records are no items, whatever a sentence covers.
    private bool IsInLimit(EntryName name, IEnumerable<string> tags, string field) =>
        !ReservedGroups.IsReserved(name.GroupPath) && (_limit is null || _limit.Permits(name, tags, field));

    private bool IsShown(IReadOnlyList<MappedItem> items, RequestSubject field) => items.All(item => item.KindOf(field) is var kind && IsInScope(item, field, kind) && !IsNever(item, field, kind));

    // Where the person said nothing for all agents, what they show the agent alone is not refused to a program held to both.
    private bool IsInScope(MappedItem item, RequestSubject field, RuledType kind) => LeftOut(item, field, kind) is null;

    private (Who Who, string? By)? LeftOut(MappedItem item, RequestSubject field, RuledType kind) =>
        (from who in _heldTo
         let seen = Linked.RequestFor(who, AccessActions.Commands, item, field, kind).Sees(Now)
         where seen.Sight != Sight.Shown && (who == Who || seen.By is not null)
         select ((Who, string?)?)(who, seen.By)).FirstOrDefault();

    // What it may never use it isn't told of either.
    private bool IsNever(MappedItem item, RequestSubject field, RuledType kind) => NeverOn(item, field, kind) is not null;

    private AccessDecision? NeverOn(MappedItem item, RequestSubject field, RuledType kind) =>
        (from who in _heldTo
         from access in new[] { Linked, _withYeses }
         select access.RefusalOf(access.RequestFor(who, AccessActions.Commands, item, field, kind), Now)).FirstOrDefault(refusal => refusal is not null);

    /// <summary>Why it finds nothing of a field it can't see, for the person's log alone: what they set to Never, or whose scope leaves it out.</summary>
    /// <param name="name">The item.</param>
    /// <param name="tags">Its own tags.</param>
    /// <param name="field">The field.</param>
    /// <param name="place">The environment it was asked for in, or null when none was named.</param>
    internal LoggedAs WhyUnseen(EntryName name, IEnumerable<string> tags, RequestSubject field, AskedPlace? place = null)
    {
        var items = Linked.Named(name, tags);
        var hidden = items.FirstOrDefault(item => !IsShown([item], field)) ?? items[0];
        var isPlaceOff = place is not null && IsShown([hidden], field) && !FindsThrough(hidden, field, place.Stage);
        var kind = hidden.KindOf(field);

        return (!IsInLimit(name, tags, field.Name) ? new LoggedAs(AuditMethod.OutOfScope, "what the agent's setup line shows it leaves this out") { Decided = AuditDecider.Exposure } : Why()) with
        {
            Entries = [EntryName.Shown(name)],
            Items = hidden.Id.Length > 0 ? [hidden.Id] : [],
        };

        LoggedAs Why()
        {
            if (isPlaceOff)
            {
                return new LoggedAs(AuditMethod.OutOfScope, $"{ScopeOf(_heldTo.First(who => !Linked.FindsThrough(who, hidden, field, place!.Stage, Now)))} leaves {place!.Project} out");
            }

            var leftOut = LeftOut(hidden, field, kind);
            var never = leftOut is null ? NeverOn(hidden, field, kind) : null;
            var by = leftOut is { } scope ? scope.By : never?.By;
            var said = Linked.Sentence(by) ?? _withYeses.Sentence(by);
            var decided = new DecidedRule(AccessRule.Block, said is null or { IsDefault: true } ? RuleLevel.Default : RuleLevel.Rule, kind, kind.Release) { Said = said, Asked = field, FilledIn = never?.FilledIn };

            return leftOut is { Who: var who } && said is not SightSentence { Sight: Sight.Never }
                ? new LoggedAs(AuditMethod.OutOfScope, $"{ScopeOf(who)} leaves this out") { Decided = AuditDeciders.Of(decided) }
                : new LoggedAs(AuditMethod.Blocked, ApproverHandler.Blocked(decided)) { Decided = AuditDeciders.Of(decided) };
        }
    }

    /// <summary>The setting that keeps an item's field out of its sight, or null where none does.</summary>
    /// <param name="name">The item.</param>
    /// <param name="tags">Its own tags.</param>
    /// <param name="field">The field.</param>
    internal AccessStatement? LeftOutBy(EntryName name, IReadOnlyList<string> tags, RequestSubject field)
    {
        var by = Linked.Named(name, tags).Select(item => LeftOut(item, field, item.KindOf(field))).FirstOrDefault(left => left is not null)?.By;
        return Linked.Sentence(by) ?? _withYeses.Sentence(by);
    }

    /// <summary>Whether a field it could find is hidden since the person set using it to Never.</summary>
    /// <param name="name">The item.</param>
    /// <param name="tags">Its own tags.</param>
    /// <param name="field">The field.</param>
    internal bool IsHiddenByNever(EntryName name, IEnumerable<string> tags, string field)
    {
        var items = Linked.Named(name, tags);
        var subject = RequestSubject.OfField(field);
        return IsInLimit(name, tags, field) && items.All(item => IsInScope(item, subject, item.KindOf(subject))) && !IsShown(items, subject);
    }

    private string ScopeOf(Who who) => Linked.HasOwnScope(who) ? "this agent's own Scope" : "the Scope of all agents";

    /// <summary>Whether it may find something outside projects, which an overview leaves out whether there is anything or not.</summary>
    internal bool MayFindOutside => IsToldNames && SeenChoice.Of(Linked, Who) is var seen && (seen.Outside.Count > 0 || seen.Folders.Count > 0 || seen.Items.Count > 0 || seen.Others.Count > 0);

    /// <summary>Whether values may be read into its conversation.</summary>
    internal bool IsReading => _heldTo.All(who => Linked.Reads(who).IsOn);

    /// <summary>How the sentences decide one key: refused where it is out of the agent's sight, and an ask where they say yes to an agent whose yeses don't count.</summary>
    /// <param name="asked">What is asked for.</param>
    /// <param name="key">The key.</param>
    /// <param name="place">The environment it is asked for in, or null when none was named.</param>
    /// <param name="hasValue">For a save, whether the vault holds a value for the key; null, for nobody looked, counts as yes.</param>
    /// <returns>The decision.</returns>
    internal DecidedRule Decide(AskedFor asked, AskedKey key, AskedPlace? place, bool? hasValue = null)
    {
        // By the kind of value it turns out to be, which a listing can't know of one that fills in or follows another.
        if (key.Item is { } item && !Linked.Find(item).All(held => IsInScope(held, key.Field, key.Kind) && (place is null || FindsThrough(held, key.Field, place.Stage)) && (asked is AskedFor.Command or AskedFor.Pick || !IsNever(held, key.Field, key.Kind))))
        {
            return new DecidedRule(AccessRule.Block, RuleLevel.Default, key.Kind, key.Kind.Release) { Asked = key.Field, IsOutOfSight = true };
        }

        return DecideUnseen(asked, key, place, hasValue);
    }

    /// <summary>How the sentences decide one key whether the agent sees it or not.</summary>
    private DecidedRule DecideUnseen(AskedFor asked, AskedKey key, AskedPlace? place, bool? hasValue = null)
    {
        var decision = Decide((access, who) => new AgentAsk(who, who.Name ?? string.Empty, asked, [key]) { In = place, KeyHasValue = hasValue }.Decide(access, Now));
        var said = Linked.Sentence(decision.By);

        return new DecidedRule(decision.Answer, said is null or { IsDefault: true } ? RuleLevel.Default : RuleLevel.Rule, key.Kind, key.Kind.Release)
        {
            Said = said,
            Asked = key.Field,
            FilledIn = decision.FilledIn,
            IsReadingOff = decision.IsReadingOff,
        };
    }

    /// <summary>What is set comes to for the program that asks, whatever it asks for.</summary>
    /// <param name="decide">The answer some sentences give one asker.</param>
    /// <returns>The decision.</returns>
    internal AccessDecision Decide(Func<LinkedAccess, Who, AccessDecision> decide)
    {
        var decision = In(Linked);

        if (Linked != _withYeses && In(_withYeses) is var set && DecidedRule.Strictness(set.Answer) > DecidedRule.Strictness(decision.Answer))
        {
            decision = set;
        }

        return decision.Answer == AccessRule.Allow && !HasItsYeses ? new AccessDecision(AccessRule.Ask, null) : decision;

        AccessDecision In(LinkedAccess access) => LinkedAccess.Strictest(_heldTo.Select(who => decide(access, who)));
    }

    private sealed class Nothing : IAgentSight
    {
        public ExposureReach Reach(EntryName name, IEnumerable<string> tags) => ExposureReach.None;

        public bool Permits(EntryName name, IEnumerable<string> tags, string field) => false;
    }
}
