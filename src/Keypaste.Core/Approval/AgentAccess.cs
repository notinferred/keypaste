using Keypaste.Core.Agents;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// What one agent sees of the open vault and may do in it, read once for each request, so a request is never judged by the sentences of
/// two moments. The one place that asks them for an agent.
/// </summary>
/// <remarks>
/// An agent has nothing of a vault nobody connected it in, whatever that vault's sentences say, not even names, and is told what it would
/// be of an item that isn't there. One without a name is held to what all agents are, and sees none of it that its own setup line didn't show:
/// nothing the person says can name it, so its line is the only thing that ever narrowed it alone.
/// </remarks>
public sealed class AgentAccess : IAgentSight
{
    private readonly EntryExposure? _limit;

    internal AgentAccess(LinkedAccess linked, AgentRules rules, string? label, IReadOnlyList<string> line, DateTimeOffset now)
    {
        (Linked, Rules, Who, Now) = (linked, rules, Who.Asking(label), now);
        _limit = Who.Name is null ? EntryExposure.LimitOf(line) : null;
        IsConnected = Who.Name is not { } name || rules.Agents.Any(agent => string.Equals(agent.Name, name, StringComparison.Ordinal));
    }

    /// <summary>What decides.</summary>
    public LinkedAccess Linked { get; }

    /// <summary>Who asks.</summary>
    public Who Who { get; }

    /// <summary>The moment it is decided at.</summary>
    public DateTimeOffset Now { get; }

    internal AgentRules Rules { get; }

    /// <summary>Whether the person connected it in this vault; an agent without a name counts as all agents do.</summary>
    internal bool IsConnected { get; }

    /// <inheritdoc/>
    public ExposureReach Reach(EntryName name, IEnumerable<string> tags) =>
        Permits(name, tags, SaveRequestRules.Password) ? ExposureReach.Entry
        : IsConnected && Linked.Named(name, tags).Any(item => item.Subjects.Any(subject => IsInLimit(name, tags, subject.Name) && IsShown([item], subject))) ? ExposureReach.ProjectFields
        : ExposureReach.None;

    /// <inheritdoc/>
    public bool Permits(EntryName name, IEnumerable<string> tags, string field) =>
        IsConnected && IsInLimit(name, tags, field) && IsShown(Linked.Named(name, tags), RequestSubject.OfField(field));

    // keypaste's own records are no items, whatever a sentence covers.
    private bool IsInLimit(EntryName name, IEnumerable<string> tags, string field) =>
        !ReservedGroups.IsReserved(name.GroupPath) && (_limit is null || _limit.Permits(name, tags, field));

    private bool IsShown(IReadOnlyList<MappedItem> items, RequestSubject field) =>
        items.All(item => Linked.RequestFor(Who, AccessActions.Read, item, field, new RuledType(FieldType.Text)).Sees(Now).Sight == Sight.Shown);

    /// <summary>How the sentences decide something done to a whole item: the strictest answer for its password and each field and file it holds.</summary>
    /// <param name="asked">What is asked for.</param>
    /// <param name="name">The item.</param>
    /// <param name="item">Its UUID as hex.</param>
    /// <returns>The decision.</returns>
    internal DecidedRule DecideItem(AskedFor asked, EntryName name, string item) =>
        Linked.Named(name with { Uuid = item }, []).SelectMany(held => held.Subjects).Prepend(RequestSubject.OfField(SaveRequestRules.Password)).Distinct()
            .Select(field => Decide(asked, new AskedKey(field.Name, name.Title, item, field, new RuledType(FieldType.Text)), null))
            .MaxBy(decided => DecidedRule.Strictness(decided.Rule));

    /// <summary>How the sentences decide one key.</summary>
    /// <param name="asked">What is asked for.</param>
    /// <param name="key">The key.</param>
    /// <param name="place">The environment it is asked for in, or null when none was named.</param>
    /// <param name="hasValue">For a save, whether the vault holds a value for the key; null, for nobody looked, counts as yes.</param>
    /// <returns>The decision.</returns>
    internal DecidedRule Decide(AskedFor asked, AskedKey key, AskedPlace? place, bool? hasValue = null)
    {
        var decision = IsConnected ? new AgentAsk(Who, Who.Name ?? string.Empty, asked, [key]) { In = place, KeyHasValue = hasValue }.Decide(Linked, Now) : new AccessDecision(AccessRule.Block, null);
        var said = Linked.Sentence(decision.By);

        return new DecidedRule(decision.Answer, said is null or { IsDefault: true } ? RuleLevel.Default : RuleLevel.Rule, key.Kind, key.Kind.Release)
        {
            Said = said,
            Asked = key.Field,
        };
    }
}
