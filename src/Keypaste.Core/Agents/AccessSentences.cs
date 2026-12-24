namespace Keypaste.Core.Agents;

/// <summary>
/// What agents may do and see, as sentences: those the person wrote and the defaults under them. It decides nothing until
/// <see cref="AccessMap.Follow"/> has found what each sentence means in the open vault.
/// </summary>
/// <param name="Access">What agents may do.</param>
/// <param name="Seen">What they can see.</param>
/// <param name="Suggestions">When they may suggest a setting.</param>
public sealed record AccessSentences(IReadOnlyList<AccessSentence> Access, IReadOnlyList<SightSentence> Seen, IReadOnlyList<SuggestSentence> Suggestions)
{
    /// <summary>
    /// What holds before the person writes anything: every project is seen, every action asks, and the value of a private key, a passkey or
    /// a setup key itself is not read. Making a secret has no default of its own, since it follows using that stage's keys.
    /// </summary>
    public static AccessSentences Defaults { get; } = new(
        [
            Default("ask", _asked, null, AccessRule.Ask),
            .. RuledType.All.Where(kind => kind.NamedOnly).SelectMany(kind => new[]
            {
                Default($"read-{kind.Token}", AccessActions.Read, kind, AccessRule.Block),
                Default($"ask-{kind.Token}", _asked & ~AccessActions.Read, kind, AccessRule.Ask),
            }),
        ],
        [new SightSentence("default-projects", null, new AccessPlace { Stages = StageKind.Any }, Sight.Shown) { IsDefault = true }],
        []);

    private const AccessActions _asked =
        AccessActions.Read | AccessActions.Use | AccessActions.Save | AccessActions.Edit | AccessActions.Replace | AccessActions.DeleteForever;

    private static AccessSentence Default(string name, AccessActions actions, RuledType? kind, AccessRule answer) =>
        new($"default-{name}", null, actions, AccessPlace.Everywhere, kind, answer) { IsDefault = true };

    /// <summary>These with one more sentence, in place of what the person wrote before for the same agent, action, place and kind.</summary>
    /// <param name="sentence">The sentence.</param>
    /// <returns>The new sentences.</returns>
    /// <remarks>Both name a project as it is called now once <see cref="AccessMap.Follow"/> has read them.</remarks>
    public AccessSentences With(AccessSentence sentence)
    {
        ArgumentNullException.ThrowIfNull(sentence);

        return this with
        {
            Access =
            [
                .. Access
                    .Select(held => !held.IsDefault && Same(held, sentence) && held.Kind == sentence.Kind ? held with { Actions = held.Actions & ~sentence.Actions } : held)
                    .Where(held => held.Actions != AccessActions.None),
                sentence,
            ],
        };
    }

    /// <summary>These with one more sentence about what an agent sees, in place of what the person wrote before for the same agent and place.</summary>
    /// <param name="sentence">The sentence.</param>
    /// <returns>The new sentences.</returns>
    public AccessSentences With(SightSentence sentence)
    {
        ArgumentNullException.ThrowIfNull(sentence);
        return this with { Seen = [.. Seen.Where(held => held.IsDefault || !Same(held, sentence)), sentence] };
    }

    private static bool Same(AccessStatement held, AccessStatement added) =>
        string.Equals(held.Agent, added.Agent, StringComparison.Ordinal) && held.Place == added.Place;
}
