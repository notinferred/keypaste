using Keypaste.Access;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// The menu of a row's answer: what a change covers, the three answers and how long, then what the change leaves as it is. Choosing is the
/// only step, so all of it is said before.
/// </summary>
/// <param name="tree">What works out each change.</param>
/// <param name="settings">What was set when the rows were read.</param>
/// <param name="allow">What Without asking comes to for whose page it is.</param>
/// <param name="now">The time, whose offset is the person's.</param>
/// <param name="agent">Whose page it is, as it is shown, or null for all agents.</param>
/// <param name="save">Saves a change.</param>
internal sealed class AnswerMenu(AgentAccessTree tree, IReadOnlyList<AccessSentence> settings, AllowTerms allow, DateTimeOffset now, string? agent, Func<Func<LinkedAccess, AccessSentences>, Task> save)
{
    /// <summary>The company that made the tool, or null where nobody can say.</summary>
    internal string? Maker { get; init; }

    /// <summary>What an agent is called on a screen, by the name its settings are kept under.</summary>
    internal Func<string, string> TitleOf { get; init; } = name => name;

    /// <summary>What one agent gets at a place now, or null where that is mixed.</summary>
    internal Func<string, AccessPlace, AccessRule?> AnswerOf { get; init; } = (_, _) => null;

    /// <summary>Whether the row holds only what is set for the agent alone, beside the page of all agents.</summary>
    internal bool IsBesideAll { get; init; }

    /// <summary>When the row's own answer ends, left unsaid where it lasts until changed.</summary>
    /// <param name="row">The row.</param>
    internal string Until(AccessNode row) => OwnAllow(row) is { } own && (own.EndsWithRunOf is not null || !allow.Lasts(own.End))
        ? allow.EndWords(row with { End = own.End, EndsWithRunOf = own.EndsWithRunOf }, now) : string.Empty;

    // The tree's end can be that of a narrower setting, even when the row has an answer of its own.
    private AccessSentence? OwnAllow(AccessNode row)
    {
        if (row.Said != AccessRule.Allow)
        {
            return null;
        }

        var own = settings.Where(said => said is { IsDefault: false, HasEnded: false, Answer: AccessRule.Allow }
            && said.Who == tree.Who && (said.Actions & row.Actions) != 0
            && (said.Kind is { } kind ? row.Kinds.Contains(kind) : row.Kinds.Count == 0)
            && (said.End?.Time is not { } time || time > now) && SamePlace(row.Place, said.Place));
        return own.DistinctBy(said => (said.End, said.EndsWithRunOf)).Take(2).ToList() is [var only] ? only : null;
    }

    // Everything is also the row for an answer that names only this vault or no vault at all.
    private static bool SamePlace(AccessPlace row, AccessPlace saved) => saved == row
        || (row.InSight && (saved.Vault is null || saved.Vault == row.Vault) && saved with { Vault = null, InSight = false } == AccessPlace.Everywhere);

    /// <summary>The lines of a row's menu.</summary>
    /// <param name="row">The row.</param>
    /// <param name="goesUnset">Whether the row is there only because something is said of it.</param>
    internal IReadOnlyList<AgentSettingChoice> Of(AccessNode row, bool goesUnset)
    {
        var own = OwnAllow(row);

        // What a Never leaves is what an Ask does, but for the agents that keep another answer, which only the page of all agents names.
        var changes = _answers.Where(answer => answer != AccessRule.Block || agent is null).ToDictionary(answer => answer, answer => tree.Change(row, answer, answer == AccessRule.Allow ? own?.End : null));
        var differ = Differ(row, changes);
        return
        [
            AgentSettingChoice.Says(UseText.Covers(row, tree.Covers(row), agent, Maker), Strings.ProdIncluded),
            .. row.Source == AccessSource.AllAgents && agent is not null ? [AgentSettingChoice.Says([new Word(UseText.SetForAllAgents(agent))])] : (IEnumerable<AgentSettingChoice>)[],
            .. Answers(row, changes),
            .. Ends(row, own, differ.Count == 0),
            .. Leaves(row, changes, differ, own?.End),
            .. Following(row, goesUnset),
        ];
    }

    private static readonly AccessRule[] _answers = [AccessRule.Ask, AccessRule.Allow, AccessRule.Block];

    private IEnumerable<AgentSettingChoice> Answers(AccessNode row, Dictionary<AccessRule, AccessChange> changes)
    {
        foreach (var answer in _answers)
        {
            var holds = row.Answer is { } only ? only == answer : row.Said == answer;

            if (answer == AccessRule.Allow && allow.WhyNot is { } why)
            {
                foreach (var line in AllowTerms.Blocked(why, holds))
                {
                    yield return line;
                }

                continue;
            }

            var change = changes.TryGetValue(answer, out var shown) ? shown : tree.Change(row, answer);

            // One that holds by something wider can be chosen here too, so it stays once the wider one changes, and so can one a wider one set aside.
            yield return Choice(SettingWords.Answer(answer), holds, holds && row.Said == answer, change.Write) with
            {
                Signs = AnswerSigns.Of([answer]),
                Under = answer == AccessRule.Allow && row.Said != AccessRule.Allow ? allow.LastsAtFirst : string.Empty,
            };
        }
    }

    // Whether nothing in it asks any more, which another end is not to undo.
    private static bool IsFree(AccessNode row) => row is { Said: AccessRule.Allow, Answer: AccessRule.Allow };

    private IEnumerable<AgentSettingChoice> Ends(AccessNode row, AccessSentence? own, bool isForEach)
    {
        if (row.Said != AccessRule.Allow || allow.WhyNot is not null)
        {
            yield break;
        }

        yield return AgentSettingChoice.Rule;
        var replacing = !IsFree(row) ? AccessReplacing.None : isForEach ? AccessReplacing.Asks | AccessReplacing.Agents : AccessReplacing.Asks;

        foreach (var (end, words) in allow.Ends(now))
        {
            var holds = own is not null && own.End == end && (end is not null || own.EndsWithRunOf is null
                || (allow.Standing is { EndsWithItsRun: true } standing && standing.Agent == own.EndsWithRunOf));
            yield return new AgentSettingChoice(words, holds, Saving(tree.Change(row, AccessRule.Allow, end, replacing).Write));
        }
    }

    // The agents whose own answer there isn't the one chosen for all, but for those that got it along with the rest.
    private List<string> Differ(AccessNode row, Dictionary<AccessRule, AccessChange> changes) =>
        [.. changes.Values.SelectMany(change => change.Agents).Distinct(StringComparer.Ordinal).Where(name => !(IsFree(row) && AnswerOf(name, row.Place) == AccessRule.Allow)).OrderBy(TitleOf, StringComparer.CurrentCultureIgnoreCase)];

    private IEnumerable<AgentSettingChoice> Leaves(AccessNode row, Dictionary<AccessRule, AccessChange> changes, List<string> differ, AccessEnd? end)
    {
        var free = allow.WhyNot is null ? changes[AccessRule.Allow] : null;

        if (free is { Nevers.Count: > 0 })
        {
            yield return AgentSettingChoice.Rule;
            yield return Stays(Strings.StaysOnNever, free.Nevers);
        }

        if (changes[AccessRule.Ask].Allows is { Count: > 0 } allows)
        {
            yield return AgentSettingChoice.Rule;
            yield return Stays(Strings.StaysOnWithoutAsking, allows);
        }

        foreach (var line in Agents(row, differ, end))
        {
            yield return line;
        }

        if (free is { Asks.Count: > 0 } && !IsFree(row))
        {
            foreach (var line in AgentSettingChoice.StillAsks([.. free.Asks.Select(left => left.Name)], Saving(tree.Change(row, AccessRule.Allow, end, AccessReplacing.Asks).Write)))
            {
                yield return line;
            }
        }
        else if (row.Kind == AccessNodeKind.Everything)
        {
            yield return AgentSettingChoice.Rule;
            yield return AgentSettingChoice.Says([new Word(Strings.EverythingStaysOff)]);
        }
    }

    // One agent's own answer stays whichever is chosen for all. A press gives it the one in effect here, and a Never of its own stays even then.
    private IEnumerable<AgentSettingChoice> Agents(AccessNode row, List<string> differ, AccessEnd? end)
    {
        if (differ.Count == 0)
        {
            yield break;
        }

        var named = UseText.FirstPlaces([.. differ.Select(name => (IReadOnlyList<Word>)[new Word(TitleOf(name))])]);
        yield return AgentSettingChoice.Rule;
        yield return AgentSettingChoice.Says([new Word(Strings.KeepsItsOwnAnswer + "\n"), .. named], Strings.KeepsItsOwnAnswer);

        if ((row.Answer ?? row.Said) is { } holds && !(holds == AccessRule.Allow && allow.WhyNot is not null))
        {
            var left = tree.Change(row, holds, holds == AccessRule.Allow ? end : null, AccessReplacing.Agents);

            if (left.Agents.Count < differ.Count)
            {
                yield return new AgentSettingChoice(Strings.UseThisAnswerThereToo, false, Saving(left.Write)) { Line = AgentSettingChoice.LinkLine, Help = Word.Join(named) };
            }
        }
    }

    private IEnumerable<AgentSettingChoice> Following(AccessNode row, bool goesUnset) => row.Said is null ? []
        : IsBesideAll ? [AgentSettingChoice.Rule, Choice(Strings.FollowAllAgents, false, false, tree.Clear(row))]
        : goesUnset || row.Kind is AccessNodeKind.Item or AccessNodeKind.Field
            ? [AgentSettingChoice.Rule, Choice(Strings.Remove, false, false, tree.Clear(row))]
            : [];

    private static AgentSettingChoice Stays(string words, IReadOnlyList<AccessLeft> places) =>
        AgentSettingChoice.Says([new Word(words + "\n"), .. UseText.FirstPlaces([.. places.Select(left => left.Name)])], words);

    private AsyncRelayCommand Saving(Func<LinkedAccess, AccessSentences> change) => new(() => save(change));

    private AgentSettingChoice Choice(string label, bool holds, bool isSaid, Func<LinkedAccess, AccessSentences> change) => new(label, holds, isSaid ? new AsyncRelayCommand(() => Task.CompletedTask) : Saving(change));
}
