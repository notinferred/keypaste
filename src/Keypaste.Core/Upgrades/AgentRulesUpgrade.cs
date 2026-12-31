using Keypaste.Core.Agents;

namespace Keypaste.Core.Upgrades;

/// <summary>
/// The one step that turns the agent rules an earlier keypaste sealed into this one's form, as they are read; the owner then writes them
/// once. What refuses, asks, hides or limits is carried over as it is, and no agent may do more than before.
/// </summary>
internal static class AgentRulesUpgrade
{
    /// <summary>The form of keypaste 1.0.2 and earlier, whose file carries no format version (<see cref="EarlierRulesFile"/>).</summary>
    internal const int FirstFormat = 1;

    /// <summary>The form of keypaste 1.1.0 to 1.1.2, where an agent was known by its name alone.</summary>
    internal const int SecondFormat = 2;

    private const AccessActions _asksAtMost = AccessActions.Make | AccessActions.Replace;

    /// <summary>What the rules of <see cref="FirstFormat"/> say, their Blocks as the sentences they become.</summary>
    /// <param name="agents">The agents the file names.</param>
    /// <param name="earlier">What the file says of them.</param>
    /// <param name="here">The vault it was sealed for.</param>
    /// <param name="items">The vault's live items.</param>
    /// <returns>The rules in this keypaste's form.</returns>
    internal static AgentRules FromFirst(AgentRules agents, EarlierRules earlier, KnownVault here, IReadOnlyList<MappedItem> items) =>
        agents with { Sentences = AccessConversion.Convert(earlier, here, items) };

    /// <summary>
    /// What the rules of <see cref="SecondFormat"/> say. No agent in them was confirmed to be the program it was set up for. A yes to use keys
    /// was only ever given for commands, since no web request could be made, and one to make or replace a secret always asked. Reading values
    /// is off, and each yes to it ends. A wide yes is for what its asker could see then.
    /// </summary>
    /// <param name="written">The rules as the file says them.</param>
    /// <returns>The rules in this keypaste's form; the same rules always give the same IDs.</returns>
    internal static AgentRules FromSecond(AgentRules written)
    {
        ArgumentNullException.ThrowIfNull(written);

        var access = written.Sentences.Access;
        var refused = access.Where(sentence => sentence.Answer == AccessRule.Block).Aggregate(AccessActions.None, (all, never) => all | never.Actions);

        // Making a secret goes by using keys, so what refuses the one refuses the other; and without a default, what nothing covers is refused.
        refused |= (refused & AccessActions.Use) != 0 ? AccessActions.Make : AccessActions.None;
        var asks = AccessSentences.Defaults.Access.All(access.Contains) ? _asksAtMost & ~refused : AccessActions.None;

        var scopes = Scopes(written.Sentences.Seen);

        return written with
        {
            Sentences = written.Sentences with
            {
                Access = [.. access.SelectMany(sentence => sentence.Answer == AccessRule.Allow ? Narrowed(sentence, asks) : [sentence]).Select(sentence => Keeping(sentence, scopes)), .. HeldUp(access, (_asksAtMost & ~asks) | AccessActions.Read)],
                Seen = scopes,
            },
        };
    }

    // A choice was a whole-vault restriction followed by a separate setting for each tick.
    private static List<SightSentence> Scopes(IReadOnlyList<SightSentence> seen)
    {
        var choices = seen.Where(sentence => sentence is { IsDefault: false, HasEnded: false, End: null, Sight: Sight.Shown, Place.IsPartOfAVault: true, OtherFields.Count: 0 })
            .GroupBy(sentence => (sentence.Who, sentence.Place.Vault)).ToDictionary(group => group.Key);
        List<SightSentence> scopes = [];
        HashSet<string> included = new(StringComparer.Ordinal);
        foreach (var sentence in seen)
        {
            if (sentence is { IsDefault: false, HasEnded: false, End: null, Sight: Sight.Unlisted, Place.IsPartOfAVault: false }
                && choices.Remove((sentence.Who, sentence.Place.Vault), out var shown))
            {
                included.UnionWith(shown.Select(choice => choice.Id));
                scopes.Add(sentence with { Choices = [.. shown.Select(choice => choice.Place)] });
            }
            else
            {
                scopes.Add(HidesTheRest(sentence) ? ProjectsAlone(sentence, seen) : sentence);
            }
        }

        scopes.RemoveAll(sentence => included.Contains(sentence.Id));
        return scopes;
    }

    // What the form had for an agent connected to ask each time: nothing outside projects, and of projects what all agents see.
    private static bool HidesTheRest(SightSentence sentence) =>
        sentence is { IsDefault: false, Who.Kind: AskerKind.Agent, Sight: Sight.Unlisted, Place: { Stages: StageKind.None, Project: null, Names: null, Folder: null, Item: null, Pattern: null } };

    /// <summary>That as a scope of the agent's own: each project all agents see, and of a folder, an item or a pattern they see what is in one.</summary>
    private static SightSentence ProjectsAlone(SightSentence own, IReadOnlyList<SightSentence> seen)
    {
        var vault = own.Place.Vault;
        var all = seen.Where(sentence => sentence is { IsDefault: false, HasEnded: false, Sight: not Sight.Never } && sentence.Who == Who.AllAgents
            && (sentence.Place.Vault is null || sentence.Place.Vault == vault)).ToList();
        return own with
        {
            Place = new AccessPlace { Vault = vault },
            Choices = all.Count == 0 ? [new AccessPlace { Vault = vault, Stages = StageKind.Any }]
                : [.. SeenChoice.InProjects(all.SelectMany(sentence => sentence.Shown))],
        };
    }

    /// <summary>A wide yes with what its asker sees by the sentences there are, by its own where it has any.</summary>
    private static AccessSentence Keeping(AccessSentence sentence, IReadOnlyList<SightSentence> seen)
    {
        if (sentence is not { Answer: AccessRule.Allow, Place.IsWide: true, Who.Kind: not AskerKind.Terminals })
        {
            return sentence;
        }

        var vault = sentence.Place.Vault;
        var said = seen.Where(each => each is { IsDefault: false, HasEnded: false, Sight: not Sight.Never } && (vault is null || each.Place.Vault is null || each.Place.Vault == vault)).ToList();
        var own = said.Where(each => each.Who == sentence.Who).ToList();
        var scope = own.Count > 0 ? own : [.. said.Where(each => each.Who == Who.AllAgents)];
        var choice = SeenChoice.Of(scope);
        var here = vault ?? said.Select(each => each.Place.Vault).FirstOrDefault(id => id is not null);
        var shown = scope.Count == 0 || choice.Kind == SeenKind.All ? null : scope.SelectMany(each => each.Shown);
        return sentence with { Kept = choice.Kept(here, shown) };
    }

    /// <summary>
    /// The nevers of all agents that an agent's own yes held up over an ask of all agents inside them, as that agent's own: where the yes only
    /// ends, that ask would lift them for it. Making a secret goes by web requests too, so a yes for those alone held up what refuses making one.
    /// </summary>
    /// <param name="access">The sentences as the file says them.</param>
    /// <param name="ended">What a yes only ends for.</param>
    private static IEnumerable<AccessSentence> HeldUp(IReadOnlyList<AccessSentence> access, AccessActions ended)
    {
        var said = access.Where(sentence => !sentence.IsDefault).ToList();
        var asked = SpokenOf(said.Where(sentence => sentence.Who == Who.AllAgents && sentence.Answer == AccessRule.Ask)) & ended;

        return from yeses in said.Where(sentence => sentence.Who.Kind == AskerKind.Agent && sentence.Answer == AccessRule.Allow).GroupBy(yes => yes.Who)
               let held = yeses.Aggregate(AccessActions.None, (all, yes) => all | ((yes.Actions & AccessActions.Commands) != 0 ? yes.Actions : SpokenOf([yes])))
               from never in said.Where(sentence => sentence.Who == Who.AllAgents && sentence.Answer == AccessRule.Block)
               let actions = SpokenOf([never]) & held & asked
               where actions != AccessActions.None
               select never with { Id = IdOf($"{never.Id}\n{yeses.Key.Name}"), Who = yeses.Key, Actions = actions };

        static AccessActions SpokenOf(IEnumerable<AccessSentence> sentences) =>
            sentences.Aggregate(AccessActions.None, (all, one) => all | one.Actions | ((one.Actions & AccessActions.WebRequests) != 0 ? AccessActions.Make : AccessActions.None));
    }

    /// <summary>A yes for what can still go unasked, and an ask for what always asked.</summary>
    /// <param name="yes">The yes.</param>
    /// <param name="asked">
    /// What an ask may take the place of a yes for: nothing the rules refuse anywhere, since an ask outlives a deleted project and a renamed
    /// field as a yes doesn't, and there it could lift a never.
    /// </param>
    private static IEnumerable<AccessSentence> Narrowed(AccessSentence yes, AccessActions asked)
    {
        var kept = yes.Actions & ~(_asksAtMost | AccessActions.WebRequests | AccessActions.Read);
        var asks = yes.HasEnded ? AccessActions.None : yes.Actions & asked;

        if (kept != AccessActions.None)
        {
            yield return yes with { Actions = kept };
        }

        if (asks != AccessActions.None)
        {
            yield return yes with { Id = kept == AccessActions.None ? yes.Id : IdOf($"{yes.Id}\nask"), Actions = asks, Answer = AccessRule.Ask, Picks = [] };
        }
    }

    private static string IdOf(string from) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(from)))[..16];
}
