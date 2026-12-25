namespace Keypaste.Core.Agents;

/// <summary>
/// A setting an agent suggests, which the person sees as the change it is and which only their press makes. The change is a yes as Always
/// allow keeps one (<see cref="AgentYes"/>), so its card's words, the sentences it writes and its line in Activity come from one value too.
/// </summary>
/// <param name="Yes">What it suggests: how much it covers, the answer and the end.</param>
public sealed record AgentSuggestion(AgentYes Yes)
{
    /// <summary>A suggestion to answer otherwise when an agent uses keys.</summary>
    /// <param name="ask">Who suggests it and why, for <see cref="AskedFor.Setting"/>, with the environment it is about, or one of the project's.</param>
    /// <param name="answer">The answer it suggests.</param>
    /// <param name="size">How much it covers: an environment, a project, or a kind of environment or all of them in every project.</param>
    /// <returns>The suggestion.</returns>
    public static AgentSuggestion Of(AgentAsk ask, AccessRule answer, YesSize size)
    {
        ArgumentNullException.ThrowIfNull(ask);

        if (ask.For != AskedFor.Setting || size == YesSize.Key || (size is YesSize.Environment or YesSize.Project && ask.In is null))
        {
            throw new ArgumentException("A suggested setting names the environment or the project it is about.", nameof(ask));
        }

        // A looser answer ends by itself unless the person says otherwise; a stricter one stays.
        return new(new AgentYes(ask, size)
        {
            Answer = answer,
            With = answer == AccessRule.Allow ? AccessActions.Make : AccessActions.None,
            Until = answer == AccessRule.Allow ? AccessEnd.AtLock : null,
        });
    }

    /// <summary>The sizes the person can choose from: the one suggested and those of its kind.</summary>
    public IReadOnlyList<YesSize> Sizes => Yes.Size switch
    {
        YesSize.Environment or YesSize.Project => [YesSize.Environment, YesSize.Project],
        _ => [YesSize.Development, YesSize.Production, YesSize.Projects],
    };

    /// <summary>What its card asks.</summary>
    /// <param name="terms">What it comes to.</param>
    /// <returns>The question.</returns>
    public static string Question(YesTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);

        var place = terms.Sentences[0].Place switch
        {
            { Names: { Stage: { } environment } names } => $"{ShownName.Of(names.Project)} {ShownName.Of(environment)}",
            { Names: { } names } => ShownName.Of(names.Project),
            { Stages: StageKind.Production } => "production",
            { Stages: StageKind.Development } => "development",
            _ => "all projects",
        };

        return terms.Yes.Answer switch
        {
            AccessRule.Allow => $"Stop asking for {place}?",
            AccessRule.Block => $"Never use {place}?",
            _ => $"Ask for {place}?",
        };
    }
}
