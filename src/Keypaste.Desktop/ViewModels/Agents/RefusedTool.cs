using Keypaste.Access;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What the person set to Never and nothing is connected by: a name, or every tool with no name. It is a row under the agents and the page that row opens.</summary>
internal sealed class RefusedTool : IAgentsRow
{
    private readonly AsyncRelayCommand _askCommand;

    // Whether another Never goes on refusing it some of what it asks for once this one is gone.
    private bool _leavesNever;

    /// <param name="who">Whom it refuses.</param>
    /// <param name="access">What is set.</param>
    /// <param name="ask">Has it ask again.</param>
    /// <param name="connect">Opens what connects a tool by its name, or the choice of tools for none.</param>
    internal RefusedTool(Who who, LinkedAccess access, Func<RefusedTool, Task> ask, Action<string?> connect)
    {
        Who = who;
        ConnectCommand = new RelayCommand(() => connect(who.Name));
        _askCommand = new AsyncRelayCommand(() => ask(this));
        _leavesNever = LeavesNever(access);
        WhenItAsks = [new AgentSettingRow(WhenItAsksWords())];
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

    /// <summary>What a screen reader says once it asks again, with what stays on Never, as the menu said before.</summary>
    internal string SaidAsking => $"{Name}: {SettingWords.Answer(AccessRule.Ask)}{(_leavesNever ? $". {Strings.ItAsksEachTimeNeverStays}" : string.Empty)}";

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

    /// <summary>The settings without what refuses it, and with an Ask of its own for what all agents' Never for everything would go on refusing it.</summary>
    /// <param name="now">What is set.</param>
    internal AccessSentences AskingAgain(LinkedAccess now)
    {
        var kept = now.Sentences.Access.Where(said => said.Who != Who || !IsNever(now, said)).ToList();
        var refused = kept.Where(said => said.Who == Who.AllAgents && IsEverywhere(now, said)).Aggregate(AccessActions.None, (all, said) => all | said.Actions);

        if (refused != AccessActions.None)
        {
            kept.Add(new AccessSentence(AccessStatement.NewId(), Who, refused, new AccessPlace { Vault = now.Vault }, null, AccessRule.Ask));
        }

        return now.Sentences with { Access = kept };
    }

    /// <summary>Has its menu tell what asking comes to by what is set now.</summary>
    /// <param name="access">What is set.</param>
    internal void Refresh(LinkedAccess access)
    {
        if (LeavesNever(access) is var leaves && leaves != _leavesNever)
        {
            _leavesNever = leaves;
            WhenItAsks[0].Words = WhenItAsksWords();
        }
    }

    private AgentSettingWords WhenItAsksWords() => new("when-it-asks", [new Word(Strings.WhenItAsks)], Never)
    {
        Beside = Refuses,
        Signs = Signs,
        Choices =
        [
            new AgentSettingChoice(SettingWords.Answer(AccessRule.Ask), false, _askCommand) { Signs = AnswerSigns.Of([AccessRule.Ask]), Under = _leavesNever ? Strings.ItAsksEachTimeNeverStays : Strings.ItAsksYouEachTime },
            new AgentSettingChoice(Never, true, new RelayCommand(() => { })) { Signs = Signs, Under = Refuses },
        ],
    };

    private bool LeavesNever(LinkedAccess access) => access.Sentences.Access.Any(said =>
        IsNeverHere(access, said) && (said.Who == Who ? !IsNever(access, said) : said.Who == Who.AllAgents && !IsEverywhere(access, said)));

    private static bool IsNever(LinkedAccess access, AccessSentence said) => IsEverywhere(access, said) && said.Actions.HasFlag(AgentAccessTree.Every);

    private static bool IsEverywhere(LinkedAccess access, AccessSentence said) =>
        IsNeverHere(access, said) && said.Kind is null && said.Place with { Vault = null, InSight = false } == AccessPlace.Everywhere;

    private static bool IsNeverHere(LinkedAccess access, AccessSentence said) =>
        said is { IsDefault: false, HasEnded: false, Answer: AccessRule.Block } && (said.Place.Vault is null || said.Place.Vault == access.Vault);
}
