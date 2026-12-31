namespace Keypaste.Access;

/// <summary>Who a change to an item lets do more with it, by what the person set.</summary>
/// <param name="Who">All agents, or one agent something is set for.</param>
/// <param name="Before">What a request of theirs gets now.</param>
/// <param name="After">What it gets after the change, which is less strict.</param>
public sealed record AgentGain(Who Who, AccessRule Before, AccessRule After)
{
    private static readonly IReadOnlyList<AccessActions> _single = [.. Enum.GetValues<AccessActions>().Where(action => System.Numerics.BitOperations.IsPow2((int)action))];

    /// <summary>Who another type for a field lets do more with its value.</summary>
    /// <param name="access">What is set for the open vault.</param>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The field's name.</param>
    /// <param name="from">The type that decides it now.</param>
    /// <param name="to">The type it is given.</param>
    /// <param name="now">The time.</param>
    /// <returns>All agents first, then each agent whose answers change otherwise; empty when nobody gets more.</returns>
    public static IReadOnlyList<AgentGain> ByType(LinkedAccess access, string item, string field, FieldType from, FieldType to, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(access);

        return from == to ? [] : Of(access, who => access.StagesOf(item).Prepend(null).SelectMany(stage => _single.Select(action =>
            (Before: LinkedAccess.Strictest(Asked(from, who, action, stage)).Answer, After: Asked(to, who, action, stage).MinBy(decided => DecidedRule.Strictness(decided.Answer))?.Answer ?? AccessRule.Block))));

        // Of a one-time code both what it gives and its setup key count, since another type gives the stored key itself.
        IEnumerable<AccessDecision> Asked(FieldType type, Who who, AccessActions action, KeyStage? stage) =>
            (type == FieldType.OneTimeCode ? new[] { new RuledType(type), new RuledType(type, SetupKey: true) } : [new RuledType(type)])
                .Select(kind => access.Request(who, action, item, RequestSubject.OfField(field), kind, stage)?.Decide(now)).OfType<AccessDecision>();
    }

    internal static bool IsByLeaving(LinkedAccess access, string item, IReadOnlySet<KeyStage> left, List<(RequestSubject Subject, RuledType Kind)> values, DateTimeOffset now)
    {
        return Of(access, who => values.SelectMany(value => _single.Select(action =>
            (Answer(access.Request(who, action, item, value.Subject, value.Kind)), Answer(access.RequestWithout(who, action, item, value.Subject, value.Kind, left)))))).Count > 0;

        AccessRule Answer(AccessRequest? asked) => asked?.Decide(now).Answer ?? AccessRule.Block;
    }

    /// <summary>Who can be given a value that agents don't get unless the person allows it, and gets it the most freely.</summary>
    /// <param name="access">What is set for the open vault.</param>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The field's name.</param>
    /// <param name="kind">The kind of value.</param>
    /// <param name="now">The time.</param>
    /// <returns>Them, or null when nobody is.</returns>
    public static Who? Reader(LinkedAccess access, string item, string field, RuledType kind, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(access);

        return access.Askers
            .Select(who => (Who: who, access.Request(who, AccessActions.Read, item, RequestSubject.OfField(field), kind)?.Decide(now).Answer))
            .Where(asked => asked.Answer is AccessRule.Ask or AccessRule.Allow)
            .OrderBy(asked => DecidedRule.Strictness(asked.Answer!.Value))
            .Select(asked => asked.Who)
            .FirstOrDefault();
    }

    private static List<AgentGain> Of(LinkedAccess access, Func<Who, IEnumerable<(AccessRule Before, AccessRule After)>> asked)
    {
        List<AgentGain> gains = [];

        foreach (var who in access.Askers)
        {
            var most = asked(who).Where(answers => DecidedRule.Strictness(answers.After) < DecidedRule.Strictness(answers.Before))
                .OrderBy(answers => DecidedRule.Strictness(answers.After)).ThenByDescending(answers => DecidedRule.Strictness(answers.Before))
                .Select(answers => new AgentGain(who, answers.Before, answers.After)).FirstOrDefault();

            // What all agents get is said once, for them all.
            if (most is not null && !gains.Exists(gain => gain.Before == most.Before && gain.After == most.After))
            {
                gains.Add(most);
            }
        }

        return gains;
    }
}
