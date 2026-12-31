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
    /// was only ever given for commands, since no web request could be made, and one to make or replace a secret always asked.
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

        return written with
        {
            Sentences = written.Sentences with { Access = [.. access.SelectMany(sentence => sentence.Answer == AccessRule.Allow ? Narrowed(sentence, asks) : [sentence]), .. HeldUp(access, _asksAtMost & ~asks)] },
        };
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
        var kept = yes.Actions & ~(_asksAtMost | AccessActions.WebRequests);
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
