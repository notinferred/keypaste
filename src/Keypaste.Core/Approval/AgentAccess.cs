using Keypaste.Core.Agents;
using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// What one agent sees of the open vault and may do in it, read once for each request, so a request is never judged by the sentences of
/// two moments. The one place that asks them for an agent.
/// </summary>
/// <remarks>
/// An agent has nothing of a vault nobody connected it in, whatever that vault's sentences say, not even names, and is told only
/// that it isn't connected. One without a name sees what all agents see and none of it that its own setup line didn't show:
/// nothing the person says can name it, so its line is the only thing that ever narrowed it alone. It is refused what all agents never get,
/// and asks for what they get without asking, but for reading a value marked "not secret". It runs no command, whatever all agents may.
/// </remarks>
public sealed class AgentAccess : IAgentSight
{
    private readonly EntryExposure? _limit;

    /// <param name="linked">What is set, read against the open vault.</param>
    /// <param name="rules">The agents connected in it.</param>
    /// <param name="label">The agent's label, or null for one without a name.</param>
    /// <param name="line">The patterns its setup line showed it, which hold only an agent without a name.</param>
    /// <param name="now">The moment.</param>
    public AgentAccess(LinkedAccess linked, AgentRules rules, string? label, IReadOnlyList<string> line, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(linked);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(line);

        (Linked, Rules, Who, Now) = (linked, rules, Who.Asking(label), now);
        _limit = Who.Name is null ? EntryExposure.LimitOf(line) : null;
        var known = Who.Name is { } name ? rules.Agents.FirstOrDefault(agent => string.Equals(agent.Name, name, StringComparison.Ordinal)) : null;
        IsConnected = Who.Name is null || known is not null;
        Names = known is { SawLess: true } || (Who.Name is null && rules.AsksUnlessBlocked) ? new Nothing() : this;
    }

    /// <summary>What decides.</summary>
    public LinkedAccess Linked { get; }

    /// <summary>Who asks.</summary>
    public Who Who { get; }

    /// <summary>The moment it is decided at.</summary>
    public DateTimeOffset Now { get; }

    internal AgentRules Rules { get; }

    /// <summary>How many values it may ask for in one request: never more than the default for an agent without a name, nor while the rules the person set can't be followed.</summary>
    internal int MostTogether => Math.Min(Linked.Sentences.MostTogether(Who), Who.Name is null || Rules.AsksUnlessBlocked ? SetRequestRules.DefaultFields : SetRequestRules.MaximumFields);

    /// <summary>Whether the person connected it in this vault; an agent without a name counts as all agents do.</summary>
    internal bool IsConnected { get; }

    /// <summary>
    /// What it is told the names of: what it can see, or nothing while the rules aren't used for one that saw less than a newly connected
    /// agent does by them, and for one without a name. It can still ask for what it names itself.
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

    private ExposureReach Reach(IReadOnlyList<MappedItem> items, EntryName name, IEnumerable<string> tags) =>
        Permits(items, name, tags, SaveRequestRules.Password) ? ExposureReach.Entry
        : IsConnected && items.Any(item => item.Subjects.Any(subject => IsInLimit(name, tags, subject.Name) && IsShown([item], subject))) ? ExposureReach.ProjectFields
        : ExposureReach.None;

    private bool Permits(IReadOnlyList<MappedItem> items, EntryName name, IEnumerable<string> tags, string field) =>
        IsConnected && IsInLimit(name, tags, field) && IsShown(items, RequestSubject.OfField(field));

    // keypaste's own records are no items, whatever a sentence covers.
    private bool IsInLimit(EntryName name, IEnumerable<string> tags, string field) =>
        !ReservedGroups.IsReserved(name.GroupPath) && (_limit is null || _limit.Permits(name, tags, field));

    private bool IsShown(IReadOnlyList<MappedItem> items, RequestSubject field) =>
        items.All(item => Linked.RequestFor(Who, AccessActions.Read, item, field, new RuledType(FieldType.Text)).Sees(Now).Sight == Sight.Shown);

    /// <summary>How the sentences decide one key: for an agent without a name an ask where they say yes, unless it reads a value marked "not secret".</summary>
    /// <param name="asked">What is asked for.</param>
    /// <param name="key">The key.</param>
    /// <param name="place">The environment it is asked for in, or null when none was named.</param>
    /// <param name="hasValue">For a save, whether the vault holds a value for the key; null, for nobody looked, counts as yes.</param>
    /// <returns>The decision.</returns>
    internal DecidedRule Decide(AskedFor asked, AskedKey key, AskedPlace? place, bool? hasValue = null)
    {
        var decision = IsConnected ? new AgentAsk(Who, Who.Name ?? string.Empty, asked, [key]) { In = place, KeyHasValue = hasValue }.Decide(Linked, Now) : new AccessDecision(AccessRule.Block, null);

        if (decision.Answer == AccessRule.Allow && Who.Name is null && !(asked == AskedFor.Read && key.IsNotSecret))
        {
            decision = new AccessDecision(AccessRule.Ask, null);
        }

        var said = Linked.Sentence(decision.By);

        return new DecidedRule(decision.Answer, said is null or { IsDefault: true } ? RuleLevel.Default : RuleLevel.Rule, key.Kind, key.Kind.Release)
        {
            Said = said,
            Asked = key.Field,
        };
    }

    private sealed class Nothing : IAgentSight
    {
        public ExposureReach Reach(EntryName name, IEnumerable<string> tags) => ExposureReach.None;

        public bool Permits(EntryName name, IEnumerable<string> tags, string field) => false;
    }
}
