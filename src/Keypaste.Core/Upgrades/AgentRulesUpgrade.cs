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
            Sentences = written.Sentences with { Access = [.. access.SelectMany(sentence => sentence.Answer == AccessRule.Allow ? Narrowed(sentence, asks) : [sentence])] },
        };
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
            yield return yes with { Id = kept == AccessActions.None ? yes.Id : AskIdOf(yes.Id), Actions = asks, Answer = AccessRule.Ask, Picks = [] };
        }
    }

    private static string AskIdOf(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}\nask")))[..16];
}
