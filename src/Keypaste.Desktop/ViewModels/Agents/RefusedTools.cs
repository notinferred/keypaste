using Keypaste.Access;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The rows of what the person set to Never for everything and no agent's page shows: names nothing is connected by, and every tool with no name.</summary>
/// <param name="access">What is set.</param>
/// <param name="connected">The names that have a page.</param>
/// <param name="save">Saves a change.</param>
internal sealed class RefusedTools(LinkedAccess access, IReadOnlySet<string> connected, Func<Func<LinkedAccess, AccessSentences>, Task> save)
{
    /// <summary>The rows, each of which goes once it is set to ask again.</summary>
    internal IReadOnlyList<AgentSettingWords> Rows =>
    [
        .. access.Sentences.Access.Where(said => IsNever(access, said)).Select(said => said.Who).Distinct()
            .Where(who => who == Who.Unnamed || (who.Name is { } name && !connected.Contains(name)))
            .Select(Row)
            .OrderBy(row => row.Key.Length == 0)
            .ThenBy(row => Word.Join(row.Name), StringComparer.CurrentCultureIgnoreCase),
    ];

    private AgentSettingWords Row(Who who) => new(who.Name ?? string.Empty, [new Word(TitleOf(who))], SettingWords.Answer(AccessRule.Block))
    {
        Signs = AnswerSigns.Of([AccessRule.Block]),
        Choices =
        [
            new AgentSettingChoice(SettingWords.Answer(AccessRule.Ask), false, new AsyncRelayCommand(() => save(now => AskingAgain(now, who)))) { Signs = AnswerSigns.Of([AccessRule.Ask]), Under = Strings.ItAsksYouEachTime },
            new AgentSettingChoice(SettingWords.Answer(AccessRule.Block), true, new RelayCommand(() => { }))
            {
                Signs = AnswerSigns.Of([AccessRule.Block]),
                Under = who == Who.Unnamed ? Strings.RefusesEveryToolThatGivesNoName : Strings.RefusesEverythingUsingThisName,
            },
        ],
    };

    // Whole, so that two alike in their first letters are told apart.
    private static string TitleOf(Who who) => who.Name is not { } name ? Strings.ToolsWithNoName : McpClientCatalog.Find(name)?.DisplayName ?? ShownName.Of(name, AgentNames.MaximumLength);

    private static AccessSentences AskingAgain(LinkedAccess now, Who who) =>
        now.Sentences with { Access = [.. now.Sentences.Access.Where(said => said.Who != who || !IsNever(now, said))] };

    private static bool IsNever(LinkedAccess access, AccessSentence said) =>
        said is { IsDefault: false, HasEnded: false, Answer: AccessRule.Block, Kind: null } && said.Actions.HasFlag(AgentAccessTree.Every)
        && (said.Place.Vault is null || said.Place.Vault == access.Vault) && said.Place with { Vault = null, InSight = false } == AccessPlace.Everywhere;
}
