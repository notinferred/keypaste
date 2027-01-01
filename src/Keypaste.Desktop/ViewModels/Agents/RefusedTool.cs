using Keypaste.Access;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What the person set to Never and nothing is connected by: a name, or every tool with no name. It is a row under the agents and the page that row opens.</summary>
internal sealed class RefusedTool : IAgentsRow
{
    /// <param name="who">Whom it refuses.</param>
    /// <param name="ask">Has it ask again.</param>
    /// <param name="connect">Opens what connects a tool by its name, or the choice of tools for none.</param>
    internal RefusedTool(Who who, Func<RefusedTool, Task> ask, Action<string?> connect)
    {
        Who = who;
        ConnectCommand = new RelayCommand(() => connect(who.Name));
        WhenItAsks =
        [
            new AgentSettingRow(new AgentSettingWords("when-it-asks", [new Word(Strings.WhenItAsks)], Never)
            {
                Beside = Refuses,
                Signs = Signs,
                Choices =
                [
                    new AgentSettingChoice(SettingWords.Answer(AccessRule.Ask), false, new AsyncRelayCommand(() => ask(this))) { Signs = AnswerSigns.Of([AccessRule.Ask]), Under = Strings.ItAsksYouEachTime },
                    new AgentSettingChoice(Never, true, new RelayCommand(() => { })) { Signs = Signs, Under = Refuses },
                ],
            }),
        ];
    }

    /// <summary>Whom it refuses.</summary>
    internal Who Who { get; }

    /// <summary>What it is called, whole, so that two alike in their first letters are told apart.</summary>
    internal string Name => Who.Name is not { } name ? Strings.ToolsWithNoName : McpClientCatalog.Find(name)?.DisplayName ?? ShownName.Of(name, AgentNames.MaximumLength);

    /// <summary>Its tool's mark, or null for the plain icon.</summary>
    internal string? Mark => Marks.OfTool(Who.Name);

    /// <summary>What to know of it, under its name.</summary>
    internal string About => Who.Name is null ? Strings.NotConnectedAnyProgramCanAskWithoutAName : Strings.NotConnectedAnyProgramCanUseThisName;

    /// <summary>Its answer.</summary>
    internal string Never { get; } = SettingWords.Answer(AccessRule.Block);

    /// <summary>The sign before its answer.</summary>
    internal AnswerSigns Signs { get; } = AnswerSigns.Of([AccessRule.Block]);

    /// <inheritdoc/>
    public string Spoken => $"{Name}, {Never}";

    /// <summary>The one row of its page.</summary>
    internal IReadOnlyList<AgentSettingRow> WhenItAsks { get; }

    /// <summary>Connects it.</summary>
    internal RelayCommand ConnectCommand { get; }

    private string Refuses => Who.Name is null ? Strings.RefusesEveryToolThatGivesNoName : Strings.RefusesEverythingUsingThisName;

    /// <summary>Whom the person refuses everything and no agent's page shows.</summary>
    /// <param name="access">What is set.</param>
    /// <param name="connected">The names that have a page.</param>
    internal static IEnumerable<Who> Among(LinkedAccess access, IReadOnlySet<string> connected) =>
        access.Sentences.Access.Where(said => IsNever(access, said)).Select(said => said.Who).Distinct()
            .Where(who => who == Who.Unnamed || (who.Name is { } name && !connected.Contains(name)));

    /// <summary>The settings without what refuses it.</summary>
    /// <param name="now">What is set.</param>
    internal AccessSentences AskingAgain(LinkedAccess now) =>
        now.Sentences with { Access = [.. now.Sentences.Access.Where(said => said.Who != Who || !IsNever(now, said))] };

    private static bool IsNever(LinkedAccess access, AccessSentence said) =>
        said is { IsDefault: false, HasEnded: false, Answer: AccessRule.Block, Kind: null } && said.Actions.HasFlag(AgentAccessTree.Every)
        && (said.Place.Vault is null || said.Place.Vault == access.Vault) && said.Place with { Vault = null, InSight = false } == AccessPlace.Everywhere;
}
