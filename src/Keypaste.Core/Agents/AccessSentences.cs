namespace Keypaste.Core.Agents;

/// <summary>
/// What agents may do, as sentences the person wrote over the defaults they started with. Every request gets one answer, and the order
/// the sentences are in never changes it.
/// </summary>
/// <remarks>
/// <para>What the person wrote beats a default. An agent's own sentence beats one for all agents, except a never for all agents that the
/// agent's sentence doesn't name as exactly. A more exact sentence beats a wider one, and of those left the strictest decides.</para>
/// <para>Without asking reaches a production key only when the sentence names production. A setup key, private key or passkey is given
/// or asked about only when the sentence names that kind, so an answer about a one-time code never reaches its setup key. A never
/// always covers them.</para>
/// </remarks>
/// <param name="Written">What the person wrote.</param>
/// <param name="Defaults">What applies where they wrote nothing.</param>
public sealed record AccessSentences(IReadOnlyList<AccessSentence> Written, IReadOnlyList<AccessSentence> Defaults)
{
    /// <summary>The answer to a request.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The answer; <see cref="AccessRule.Block"/> where no sentence covers it.</returns>
    public AccessRule Decide(AccessRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Commands have always needed a name, which is what the person switches them on for.
        if (!AgentNames.IsNamed(request.Agent) && (request.Action & AccessActions.Use) != 0)
        {
            return AccessRule.Block;
        }

        return Among(Written, request) ?? Among(Defaults, request) ?? AccessRule.Block;
    }

    private static AccessRule? Among(IReadOnlyList<AccessSentence> sentences, AccessRequest request)
    {
        List<AccessSentence> covering = [.. sentences.Where(sentence => Covers(sentence, request))];
        List<AccessSentence> own = [.. covering.Where(sentence => sentence.Agent is not null)];

        if (own.Count > 0)
        {
            covering = [.. own, .. covering.Where(sentence => sentence is { Agent: null, Answer: AccessRule.Block } && !own.Exists(mine => IsAskedFor(mine.Place, request) && IsWithin(mine, sentence, request)))];
        }

        return covering
            .Where(sentence => !covering.Exists(other => IsMoreExact(other, sentence, request)))
            .OrderByDescending(sentence => DecidedRule.Strictness(sentence.Answer))
            .FirstOrDefault()?.Answer;
    }

    private static bool Covers(AccessSentence sentence, AccessRequest request)
    {
        var place = sentence.Place;
        var never = sentence.Answer == AccessRule.Block;

        return (sentence.Agent is null || string.Equals(sentence.Agent, request.Agent, StringComparison.Ordinal))
            && (sentence.Actions & request.Action) != 0
            && (sentence.Kind is { } kind ? kind == request.Kind : never || !request.Kind.NamedOnly)
            && (place.Vault is null || string.Equals(place.Vault, request.Vault, StringComparison.Ordinal))
            && (place.Item is null || string.Equals(place.Item, request.Item, StringComparison.OrdinalIgnoreCase))
            && (place.Field is null || (never ? request.Field.IsUnderBlockOf(place.Field) : request.Field == place.Field))
            && (!place.Production || request.IsProduction)
            && ((place.Project is null && place.Stage is null) || (sentence.Answer != AccessRule.Allow ? request.Stages.Any(stage => Names(place, stage)) : IsAskedFor(place, request)))
            && (sentence.Answer != AccessRule.Allow || !request.IsProduction || NamesProduction(place, request));
    }

    /// <summary>Whether everything one sentence is about lies within the other, both covering the request: an item is inside the project, stage and vault it is in now, and a field inside its kind.</summary>
    private static bool IsWithin(AccessSentence inner, AccessSentence outer, AccessRequest request)
    {
        var (small, wide) = (inner.Place, outer.Place);

        if ((wide.Item is not null && small.Item is null)
            || (wide.Field is not null && small.Field is null)
            || (outer.Kind is not null && inner.Kind is null && small.Field is null))
        {
            return false;
        }

        return small.Item is not null
            || ((wide.Vault is null || small.Vault is not null)
                && (wide.Project is null || string.Equals(wide.Project, small.Project, StringComparison.Ordinal))
                && (wide.Stage is null || string.Equals(wide.Stage, small.Stage, StringComparison.Ordinal))
                && (!wide.Production || NamesProduction(small, request)));
    }

    /// <summary>Whether one sentence sets the other aside. A never yields only to one about the stage asked for, not to one about another stage the key is also used in.</summary>
    private static bool IsMoreExact(AccessSentence one, AccessSentence other, AccessRequest request) =>
        (other.Answer != AccessRule.Block || IsAskedFor(one.Place, request))
        && IsNarrower(one, other, request) && !IsNarrower(other, one, request);

    private static bool IsNarrower(AccessSentence one, AccessSentence other, AccessRequest request) =>
        (other.Agent is null || one.Agent is not null)
        && (one.Actions & ~other.Actions) == 0
        && IsWithin(one, other, request);

    /// <summary>Whether a place covers the key where the agent asked for it, or anywhere it is used when the agent named no stage.</summary>
    private static bool IsAskedFor(AccessPlace place, AccessRequest request) =>
        (place.Project is null && place.Stage is null)
        || (request.AskedIn is { } asked ? Names(place, asked) : request.Stages.Any(stage => Names(place, stage)));

    private static bool Names(AccessPlace place, KeyStage stage) =>
        (place.Project is null || string.Equals(place.Project, stage.Project, StringComparison.Ordinal))
        && (place.Stage is null || string.Equals(place.Stage, stage.Stage, StringComparison.Ordinal));

    /// <summary>Whether a place names production, by saying so or by naming the stage, for every marked stage the key is used in.</summary>
    private static bool NamesProduction(AccessPlace place, AccessRequest request) =>
        (place.Production || place.Stage is not null) && request.Stages.All(stage => !stage.IsMarked || Names(place, stage));
}
