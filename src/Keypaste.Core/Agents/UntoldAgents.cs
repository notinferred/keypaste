namespace Keypaste.Core.Agents;

/// <summary>
/// What a vault's rules hold of agents nobody can say are connected or disconnected, since their IDs on this computer can't be read or are
/// gone (<see cref="AgentConnections"/>). None of it is followed, and the next change writes it back, so it holds again once the IDs do.
/// </summary>
/// <param name="Agents">The agents.</param>
/// <param name="Access">What they and, where no other agent is connected, all agents may do without asking.</param>
/// <param name="Seen">What they were shown.</param>
/// <param name="Together">How many values more than without a number of their own they may ask for in one request.</param>
/// <param name="Reading">Whether they had values read into their conversation.</param>
internal sealed record UntoldAgents(IReadOnlyList<KnownAgent> Agents, IReadOnlyList<AccessSentence> Access, IReadOnlyList<SightSentence> Seen, IReadOnlyList<TogetherSentence> Together, IReadOnlyList<ReadingSentence> Reading)
{
    /// <summary>What rules hold that they don't without some agents, which count as disconnected.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="without">The rules without them.</param>
    internal static UntoldAgents Of(AgentRules rules, AgentRules without)
    {
        var earlier = rules.Untold ?? new UntoldAgents([], [], [], [], []);
        var (all, left) = (rules.Sentences, without.Sentences);
        return new UntoldAgents(
            [.. earlier.Agents, .. rules.Agents.ExceptBy(without.Agents.Select(agent => agent.Name), agent => agent.Name, StringComparer.Ordinal)],
            [.. earlier.Access, .. all.Access.ExceptBy(left.Access.Select(sentence => sentence.Id), sentence => sentence.Id, StringComparer.Ordinal)],
            [.. earlier.Seen, .. all.Seen.Except(left.Seen)],
            [.. earlier.Together, .. all.Together.ExceptBy(left.Together.Select(sentence => sentence.Id), sentence => sentence.Id, StringComparer.Ordinal)],
            [.. earlier.Reading, .. all.Reading.ExceptBy(left.Reading.Select(sentence => sentence.Id), sentence => sentence.Id, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Rules with all of it again, to be written. An agent connected again meanwhile starts anew, and what all agents had goes with the last
    /// one it is for: any other agent connected would have it too, though nobody showed the person that. For the same reason a change that
    /// gives all agents more disconnects these, which nothing showed the person either.
    /// </summary>
    /// <param name="rules">The rules a change came to.</param>
    /// <param name="before">The rules it was made to, or null where they start over.</param>
    /// <param name="whole">The rules to write.</param>
    /// <param name="problem">Why nothing is to be written, otherwise empty.</param>
    /// <returns>False where an agent was connected that would have what all agents had.</returns>
    internal bool TryAddTo(AgentRules rules, AgentRules? before, out AgentRules whole, out string problem)
    {
        (whole, problem) = (rules, string.Empty);
        List<KnownAgent> agents = [.. Agents.Where(agent => !rules.Agents.Any(connected => string.Equals(connected.Name, agent.Name, StringComparison.Ordinal)))];
        var isOfAll = Access.Any(sentence => sentence.Who == Who.AllAgents) || Seen.Any(sentence => sentence.Who == Who.AllAgents) || Together.Any(sentence => sentence.Who == Who.AllAgents) || Reading.Any(sentence => sentence.Who == Who.AllAgents);

        if (isOfAll && rules.Agents.Count > 0 && agents.Count > 0)
        {
            problem = $"keypaste can't tell which tools are connected on this computer, since {AgentConnections.FileName} can't be read or lost some, and connecting this one now would end what all agents have. "
                + $"Put that file back, or run `keypaste agents rm` for each of these first: {string.Join(", ", agents.Select(agent => agent.Name))}";
            return false;
        }

        if (before is not null && GivesAllAgentsMore(before.Sentences, rules.Sentences))
        {
            whole = rules with { Untold = null };
            return true;
        }

        var sentences = rules.Sentences;
        var shown = Seen.Where(sentence => IsKept(sentence.Who)).ToList();
        whole = rules with
        {
            Untold = null,
            Agents = [.. rules.Agents, .. agents],
            Sentences = sentences with
            {
                Access = [.. sentences.Access, .. Access.Where(sentence => IsKept(sentence.Who))],
                Seen = [.. sentences.Seen.ExceptBy(shown.Select(sentence => sentence.Id), sentence => sentence.Id, StringComparer.Ordinal), .. shown],
                Together = [.. sentences.Together, .. Together.Where(sentence => IsKept(sentence.Who))],
                Reading = [.. sentences.Reading, .. Reading.Where(sentence => IsKept(sentence.Who))],
            },
        };
        return true;

        bool IsKept(Who who) => who == Who.AllAgents ? rules.Agents.Count == 0 : agents.Exists(agent => string.Equals(agent.Name, who.Name, StringComparison.Ordinal));
    }

    private static bool GivesAllAgentsMore(AccessSentences before, AccessSentences after)
    {
        var (had, have) = (OfAll(before), OfAll(after));
        return after.MostTogether(Who.AllAgents) > before.MostTogether(Who.AllAgents)
            || have.Except(had).Any(said => said.Gives)

            // With no yes left for all agents, one ask or never fewer gives nothing.
            || had.Except(have).Any(said => !said.Gives && (said.Sentence is not AccessSentence || have.Any(each => each is { Gives: true, Sentence: AccessSentence })));

        static List<(object Sentence, bool Gives)> OfAll(AccessSentences sentences) =>
        [
            .. sentences.Access.Where(said => said.Who == Who.AllAgents && !said.IsDefault).Select(said => ((object)said, said.Answer == AccessRule.Allow)),
            .. sentences.Seen.Where(said => said.Who == Who.AllAgents && !said.IsDefault).Select(said => ((object)said, said.Shown.Any())),
            .. sentences.Reading.Where(said => said.Who == Who.AllAgents).Select(said => ((object)said, said.IsOn)),
        ];
    }
}
