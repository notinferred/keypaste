using System.Collections.ObjectModel;
using System.Globalization;
using Keypaste.Core.Agents;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Messages.Requests;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// An agent's page, or that of all agents: what it can use, see and change, each row's answer the engine's own, and each change made of
/// the sentences a card would keep. Beside All agents, an agent's page holds only what is set for it alone.
/// </summary>
internal sealed partial class AgentPageViewModel : ObservableObject
{
    /// <summary>The longest name a page shows whole; its row cuts one that has no room.</summary>
    internal const int LongestName = 64;

    private readonly IAgentAccess _access;
    private readonly IAgentTools _tools;
    private readonly TimeProvider _clock;
    private readonly IAgentPageOwner _owner;
    private Dictionary<string, string> _titles = new(StringComparer.OrdinalIgnoreCase);
    private AgentAccessPage _page = null!;
    private AllowTerms _allow = AllowTerms.OfAllAgents;
    private AddPlacesViewModel? _adding;
    private bool _showsReading;
    private bool _showsChanges;
    private ToolQuestion? _question;
    private bool _isLeft;
    private int _looks;

    /// <param name="access">What decides, and what there is to pick from.</param>
    /// <param name="tools">The tools, for what loads keypaste and the question a tool asks by itself.</param>
    /// <param name="clock">Tells the time.</param>
    /// <param name="owner">The screen it is on.</param>
    /// <param name="agent">Whose page it is, or null for all agents.</param>
    internal AgentPageViewModel(IAgentAccess access, IAgentTools tools, TimeProvider clock, IAgentPageOwner owner, ConnectedAgent? agent)
    {
        (_access, _tools, _clock, _owner, Agent) = (access, tools, clock, owner, agent);
        Refresh(agent);
    }

    /// <summary>The look for the question its tool asks by itself.</summary>
    internal Task Looking { get; private set; } = Task.CompletedTask;

    /// <summary>Whose page it is, or null for all agents.</summary>
    internal ConnectedAgent? Agent { get; private set; }

    /// <summary>Whether it is the page of all agents.</summary>
    internal bool IsAll => Agent is null;

    /// <summary>Whether it is one agent's page beside that of all agents, which holds only what is its own.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoldsSettings), nameof(ShowsToday))]
    internal partial bool IsBesideAll { get; private set; }

    /// <summary>Whether it holds every setting.</summary>
    internal bool HoldsSettings => !IsBesideAll;

    /// <summary>What it is called.</summary>
    internal string Title => Agent is null ? Strings.AllAgents : ShownName.Of(Agent.Title, LongestName);

    /// <summary>The tool's mark, or null for the plain icon.</summary>
    internal string? Mark => Marks.OfTool(Agent?.Tool);

    /// <summary>The icon where there is no mark.</summary>
    internal string Icon => IsAll ? "users" : "cpu";

    /// <summary>Who made it and where it is, under its name.</summary>
    internal IReadOnlyList<Word> Where => Agent?.Maker is { } maker ? [new Word(maker.Words.TrimEnd('.') + ". "), .. At] : At;

    private IReadOnlyList<Word> At => Agent switch
    {
        null => [],
        { Presence: AgentPresence.InSession, Folder: { Length: > 0 } folder } => [new Word(Strings.InFolderWord), new Word(ShownName.Of(folder, LongestName), IsName: true)],
        { Presence: AgentPresence.InSession } => [new Word(Strings.InSession)],
        { Presence: AgentPresence.NotLoaded } => [new Word(Strings.NotLoadedYet)],
        _ => [new Word(Strings.RecentlySeen)],
    };

    /// <summary>The marks of the agents it is for, on the page of all of them.</summary>
    internal IReadOnlyList<string> AllMarks { get; private set; } = [];

    /// <summary>What to do so its tool loads keypaste, or nothing.</summary>
    internal IReadOnlyList<Word> LoadWords { get; private set; } = [];

    /// <summary>Whether its tool holds keypaste and hasn't loaded it.</summary>
    internal bool AwaitsLoad => Agent?.Presence == AgentPresence.NotLoaded;

    /// <summary>What the person has to see or to say before what the page sets can hold.</summary>
    internal IReadOnlyList<AgentPageNote> Notes { get; private set; } = [];

    /// <summary>What to know of which program its settings are for, each on a note of its own.</summary>
    internal IReadOnlyList<AgentPageFact> Facts { get; private set; } = [];

    /// <summary>What it can use.</summary>
    internal ObservableCollection<AgentSettingRow> Uses { get; } = [];

    /// <summary>What else it may do.</summary>
    internal ObservableCollection<AgentSettingRow> Others { get; } = [];

    /// <summary>What is set for it alone.</summary>
    internal ObservableCollection<AgentSettingRow> Own { get; } = [];

    /// <summary>Whether something is set for it alone.</summary>
    internal bool HasOwn => Own.Count > 0;

    /// <summary>Over what is set for it alone.</summary>
    internal string OwnHeading => UseText.OnlyFor(Title);

    /// <summary>Where everything else comes from.</summary>
    internal string RestWords => HasOwn ? Strings.TheRestFollowsAllAgents : Strings.FollowsAllAgents;

    /// <summary>When it asks, and the link that changes it.</summary>
    internal string WhenWords => UseText.WhenItAsks(WhenSheetViewModel.Words(_page.When()));

    /// <summary>What it did today.</summary>
    internal ObservableCollection<AgentDeedRow> Today { get; } = [];

    /// <summary>Whether it shows what it did today.</summary>
    internal bool ShowsToday => Today.Count > 0 && !IsAll && HoldsSettings;

    /// <summary>What an override can be about.</summary>
    internal IReadOnlyList<AgentSettingChoice> OverrideChoices =>
    [
        new(Strings.AProjectOrItemEllipsis, false, AddPlaceCommand),
        new(Strings.WhenItAsksEllipsis, false, ChangeWhenCommand),
        new(Strings.WhatItCanSeeEllipsis, false, new RelayCommand(() => OpenSeen(null))),
        .. _page.HasOwnTogether ? [] : (IEnumerable<AgentSettingChoice>)[Choice(Strings.HowManyValuesAtOnce, false, _page.AskTogether(_page.MostTogether))],
    ];

    /// <summary>Reads everything again, keeping the rows that stay.</summary>
    /// <param name="agent">What is known of the agent now, or null for all agents.</param>
    internal void Refresh(ConnectedAgent? agent)
    {
        Fill(agent);
        Looking = LookForQuestionAsync();
    }

    /// <summary>Ends it, so a look still under way shows nothing.</summary>
    internal void Leave() => _isLeft = true;

    private void Fill(ConnectedAgent? agent)
    {
        Agent = agent;
        IsBesideAll = agent is not null && _access.Agents.Count > 1;
        _titles = _access.Holds.Items.DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(item => item.Id, item => item.Title, StringComparer.OrdinalIgnoreCase);
        _page = new AgentAccessPage(_access, agent is null ? Who.AllAgents : Who.Agent(agent.Name), !IsBesideAll, Now, _titles.GetValueOrDefault);
        AllMarks = IsAll ? [.. _access.Agents.Select(each => Marks.OfTool(each.Tool)).OfType<string>().Distinct(StringComparer.Ordinal)] : [];
        LoadWords = AwaitsLoad ? LoadWordsOf() : [];
        _allow = agent is null ? AllowTerms.OfAllAgents : new AllowTerms(agent.Standing, agent.Title);
        _adding?.Follow(_allow);
        List<AgentPageFact> facts = [.. Unproven(agent), .. FactsOf(agent?.Standing)];

        if (!facts.SequenceEqual(Facts))
        {
            Facts = facts;
        }

        List<AgentPageNote> notes = [.. _access.Refusal is { } refusal ? [Refused(refusal)] : (IEnumerable<AgentPageNote>)[], .. _access.Moved is { } moved ? [WhichVault(moved)] : (IEnumerable<AgentPageNote>)[], .. agent?.Standing?.Confirmed == AgentConfirmation.No ? [NotYours()] : (IEnumerable<AgentPageNote>)[]];

        // The same notes stay as they are, so the keyboard stays on their buttons.
        if (!notes.Select(note => note.Spoken).SequenceEqual(Notes.Select(note => note.Spoken), StringComparer.Ordinal))
        {
            Notes = notes;
        }

        AgentSettingRow.Show(Uses, IsBesideAll ? [] : [.. _page.CanUse().Select(row => Said(row, row.Name))]);
        AgentSettingRow.Show(Others, IsBesideAll ? [] : [Seen(), .. Reading(), Together(), .. Changing(), .. Suggesting(), .. AnyProgram(), .. OwnQuestion()]);
        AgentSettingRow.Show(Own, !IsBesideAll ? [] :
        [
            .. _page.Overrides().Select(row => Said(row, row.Name)),
            .. _page.HasOwnSight ? [Seen()] : (IEnumerable<AgentSettingWords>)[],
            .. _page.HasOwnTogether ? [Together()] : (IEnumerable<AgentSettingWords>)[],
            .. _page.HasOwnSuggest ? Suggesting() : [],
            .. AnyProgram(),
            .. OwnQuestion(),
        ]);

        Today.Clear();

        foreach (var deed in agent is null ? [] : _access.Today(agent.Name))
        {
            Today.Add(new AgentDeedRow(deed.Words, SettingWords.Ago(deed.At, Now, isShort: true)));
        }

        OnPropertyChanged(string.Empty);
    }

    private AgentPageNote Refused(AgentsRefusal refusal) => new(
        string.Empty,
        [new Word(refusal.IsLog ? UseText.EveryRequestIsRefused(refusal.Reason) : UseText.AgentsCantReach(refusal.Reason))],
        string.Empty,
        [
            refusal.IsLog
                ? new AgentSettingChoice(ShownPath.InFolderLabel, false, new AsyncRelayCommand(_owner.ShowLogFileAsync))
                : new AgentSettingChoice(Strings.LockAndTryAgain, false, new AsyncRelayCommand(_owner.LockAsync)),
        ]);

    private AgentPageNote WhichVault(MovedVault vault) => new(
        Strings.IsThisTheSameVaultMoved,
        UseText.WhereItWas(ShownName.Of(vault.Name, LongestName), vault.From, vault.Now),
        Strings.IfItMovedOrIsACopy,
        [
            new AgentSettingChoice(Strings.ItsACopy, false, new AsyncRelayCommand(() => _owner.SettleMoveAsync(isMoved: false))),
            new AgentSettingChoice(Strings.ItMoved, false, new AsyncRelayCommand(() => _owner.SettleMoveAsync(isMoved: true))),
        ]);

    private AgentPageNote NotYours() => new(
        UseText.IsntYours(Title),
        [new Word(Strings.ItAsksEachTimeNeverStays)],
        string.Empty,
        [new AgentSettingChoice(Strings.ConnectAgainEllipsis, false, new RelayCommand(() => _owner.ConnectAgain(Agent!)))]);

    // A tool that replaced its own file while open can't be checked until it is started again, one that runs on Node.js can't be at all, and what runs under its name could be anything.
    private IEnumerable<AgentPageFact> Unproven(ConnectedAgent? agent) =>
        agent is { Presence: AgentPresence.InSession, Maker.Check: MakerCheck.Unknown, Standing: { IsChecked: true, IsAnyProgram: false } standing }
            ? [new AgentPageFact(UseText.CantTellWhoMadeTheRunning(Title) + (standing is { CanBeAnyProgram: true, Confirmed: not AgentConfirmation.No } ? $" {Strings.OrLetAnyProgram}" : string.Empty), IsWarning: true)]
            : [];

    private IEnumerable<AgentPageFact> FactsOf(AgentStanding? standing) => standing switch
    {
        null or { Confirmed: AgentConfirmation.No } => [],
        { IsAnyProgram: true } => [new AgentPageFact(UseText.AnyProgramGets(Title), IsWarning: true)],
        _ =>
        [
            .. standing is { Maker: null, IsChecked: false } ? [new AgentPageFact(UseText.NobodyCanCheck(Title))] : (IEnumerable<AgentPageFact>)[],
            .. standing.Confirmed == AgentConfirmation.NotAsked ? [new AgentPageFact(UseText.AsksIfStillYours(Title))] : (IEnumerable<AgentPageFact>)[],
        ],
    };

    // Offered beside what refuses it, never for a tool the person said isn't theirs: that is said again by connecting it.
    private IEnumerable<AgentSettingWords> AnyProgram() => Agent is not { Standing: { CanBeAnyProgram: true, Confirmed: not AgentConfirmation.No } standing } ? [] :
    [
        new AgentSettingWords("any-program", [new Word(Strings.AnyProgramUsingThisName)], AnyWords(standing.IsAnyProgram))
        {
            Signs = AnySigns(standing.IsAnyProgram),
            Choices =
            [
                Any(false),
                Any(true),
                AgentSettingChoice.Why(Strings.AnyProgramThenGetsWhatYouSet),
            ],
        },
    ];

    private AgentSettingChoice Any(bool isAny) => new(AnyWords(isAny), isAny == Agent?.Standing?.IsAnyProgram, new AsyncRelayCommand(async () =>
    {
        if (Agent is { Standing: { } standing } agent && standing.IsAnyProgram != isAny)
        {
            await _owner.LetAnyProgramAsync(agent.Name, isAny);
        }
    }))
    {
        Signs = AnySigns(isAny),
    };

    private static string AnyWords(bool isAny) => isAny ? Strings.GetsWhatYouSet : SettingWords.Answer(AccessRule.Ask);

    private static AnswerSigns AnySigns(bool isAny) => AnswerSigns.Of([isAny ? AccessRule.Allow : AccessRule.Ask]);

    private DateTimeOffset Now => _clock.GetLocalNow();

    private Word[] LoadWordsOf()
    {
        if (Tool?.LoadCommand is not { } command)
        {
            return [new Word(UseText.StartAgain(Title))];
        }

        var words = UseText.TypeIn(command, Title);
        var at = words.IndexOf(command, StringComparison.Ordinal);
        return [new Word(words[..at]), new Word(command, IsName: true), new Word(words[(at + command.Length)..])];
    }

    /// <summary>Opens the sheet that gives a project or an item an answer of its own.</summary>
    [RelayCommand]
    private void AddPlace() => _owner.Show(_adding = new AddPlacesViewModel(
        Strings.AddAProjectOrItem,
        _access,
        Now,
        _allow,
        (places, answer, end) => _owner.SaveAsync(access => Added(access, places, answer, end), _allow.Standing),
        () => _owner.Show(null)));

    // All of the places or none, so what the sheet said holds for each.
    private AccessSentences Added(LinkedAccess access, IEnumerable<AccessPlace> places, AccessRule answer, AccessEnd? end)
    {
        var kept = access;

        foreach (var place in places)
        {
            var changed = _page.Add(place, answer, end)(kept);

            if (ReferenceEquals(changed, kept.Sentences))
            {
                return access.Sentences;
            }

            kept = _access.Read(changed);
        }

        return kept.Sentences;
    }

    /// <summary>Opens the sheet that chooses when it asks.</summary>
    [RelayCommand]
    private void ChangeWhen()
    {
        var shown = _allow.Standing;
        _owner.Show(new WhenSheetViewModel(_page.When(), StillAsk(), SaveAsync, () => _owner.Show(null)));

        // Told once that the tool started again, the person's next press is for the run there is then.
        Task<string?> SaveAsync(WhenItAsks when)
        {
            (var before, shown) = (shown, _allow.Standing);
            return _owner.SaveAsync(_page.Ask(when), before);
        }
    }

    /// <summary>Why a change that fits nowhere changed nothing, naming what stands in its way where that is one setting.</summary>
    /// <param name="change">The change.</param>
    internal string WhyUnfit(Func<LinkedAccess, AccessSentences> change) => _page.InTheWay(change) is not { } found ? Strings.AnotherSettingStandsInTheWay
        : UseText.StandsInTheWay($"{Word.Join(found.Row.Name)}: {found.Row.AnswerWords}", found.IsOfAllAgents);

    // Renaming, editing and replacing always ask, so other changes end the list whatever the rows say.
    private string StillAsk()
    {
        var uses = _page.CanUse();
        var changes = AgentAccessPage.Changes.Where(action => _page.Doing(action)[0].Answer == AccessRule.Ask).ToList();
        return UseText.StillAsk(
        [
            .. uses.Any(row => !row.IsGeneral && row.Answer == AccessRule.Ask) ? [Strings.TheOnesYouSetToAsk] : (IEnumerable<string>)[],
            .. uses.Any(row => row is { IsGeneral: true, Kinds.Count: > 0, Answer: AccessRule.Ask }) ? [Strings.PrivateKeysInAList, Strings.PasskeysInAList] : (IEnumerable<string>)[],
            .. _page.Doing(AccessActions.Read)[0].Answer == AccessRule.Ask ? [Strings.ReadingSecretValues] : (IEnumerable<string>)[],
            .. changes.Count == AgentAccessPage.Changes.Count ? [] : changes.Select(action => action switch
            {
                AccessActions.Save => Strings.SavingKeysItWasGiven,
                AccessActions.Edit => Strings.MovingToTrash,
                _ => Strings.DeletingForever,
            }),
            Strings.OtherChanges,
        ]);
    }

    [RelayCommand]
    private void ShowAll() => _owner.ShowAll();

    [RelayCommand]
    private void ShowLog() => _owner.ShowLog();

    [RelayCommand]
    private void Repair() => _owner.Repair(Agent!);

    [RelayCommand]
    private void Disconnect() => _owner.Disconnect(Agent!);

    private AgentTool? Tool => _tools.Tools.FirstOrDefault(tool => tool.Id == Agent?.Tool);

    private async Task<ToolQuestion?> LookForQuestionAsync()
    {
        var look = ++_looks;
        var found = Tool is { } tool ? await _tools.QuestionAsync(tool) : null;

        // Only the last look shows: an earlier one can come back after it, with what the file said before.
        if (_isLeft || look != _looks)
        {
            return found;
        }

        (var before, _question) = (_question, found);

        if ((before?.File, before?.IsStopped) != (_question?.File, _question?.IsStopped))
        {
            Fill(Agent);
        }

        return found;
    }

    private IEnumerable<AgentSettingWords> OwnQuestion() => (_question, Tool) is not ({ } question, { } tool) ? [] :
    [
        new AgentSettingWords("own-question", [new Word(UseText.OwnQuestionOf(tool.Name))], question.IsStopped ? Strings.DoesntAsk : SettingWords.Answer(AccessRule.Ask))
        {
            Signs = AnswerSigns.Of([question.IsStopped ? AccessRule.Allow : AccessRule.Ask]),
            Press = () => Looking = OpenQuestionAsync(),
        },
    ];

    // Read again first, so the sheet shows the lines as the file has them now.
    private async Task OpenQuestionAsync()
    {
        var found = await LookForQuestionAsync();

        if (!_isLeft && (found, Tool) is ({ } question, { } tool))
        {
            _owner.Show(new OwnQuestionViewModel(question, tool, CloseQuestion) { Mark = Mark, Icon = Icon });
        }
    }

    private void CloseQuestion()
    {
        _owner.Show(null);
        Looking = LookForQuestionAsync();
    }

    private void OpenSeen(SeenKind? kind)
    {
        var seen = SeenChoice.Of(_access.Current, _page.Who);
        _owner.Show(new SeeSheetViewModel(
            UseText.WhatCanItSee(Title),
            _access.Holds,
            seen with { Kind = kind ?? seen.Kind },
            choice => _owner.SaveAsync(_page.See(choice)),
            () => _owner.Show(null))
        { Mark = Mark, Icon = Icon });
    }

    private AgentSettingChoice Choice(string label, bool chosen, Func<LinkedAccess, AccessSentences> change)
    {
        var shown = _allow.Standing;
        return new(label, chosen, new AsyncRelayCommand(async () =>
        {
            if (!chosen)
            {
                await _owner.SaveAsync(change, shown);
            }
        }));
    }

    // Beside All agents, what is its own can go by them again.
    private IEnumerable<AgentSettingChoice> Following(Func<LinkedAccess, AccessSentences> change) =>
        IsBesideAll ? [AgentSettingChoice.Rule, Choice(Strings.FollowAllAgents, false, change)] : [];

    private AgentSettingWords Seen()
    {
        var seen = SeenChoice.Of(_access.Current, _page.Who);
        var shown = seen.Kind == SeenKind.Picked ? _access.Holds.Shown(seen) : 0;
        return new AgentSettingWords("see", [new Word(Strings.CanSee)], shown > 0 ? UseText.Items(shown) : seen.Words())
        {
            Choices =
            [
                AgentSettingChoice.Heading(Strings.NamesNeverValues),
                Choice(Strings.AllItems, seen.Kind == SeenKind.All, _page.See(SeenChoice.Everything)) with { Count = _access.Holds.Items.Count.ToString("N0", CultureInfo.CurrentCulture) },
                new(Strings.ProjectsEllipsis, seen.Kind == SeenKind.Projects, new RelayCommand(() => OpenSeen(SeenKind.Projects)))
                {
                    Count = seen.AllProjects ? Strings.AllLabel : UseText.SomeOf(seen.Projects.Count, _access.Holds.Projects.Count),
                },
                new(Strings.YouPickEllipsis, seen.Kind == SeenKind.Picked, new RelayCommand(() => OpenSeen(SeenKind.Picked))),
                .. Following(_page.FollowSight()),
            ],
        };
    }

    // A tool whose Allows count for no program yet gets the default at most, whatever is set.
    private string? WhyNoMore => _allow.Standing is not { HasItsAllows: false } standing ? null
        : standing.Confirmed == AgentConfirmation.Yes ? UseText.UpToUntilAllowed(SetRequestRules.DefaultFields)
        : _allow.WhyNot;

    private AgentSettingWords Together() => new("together", [new Word(Strings.ValuesInOneRequest)], UseText.ValuesAtOnce(_page.MostTogether))
    {
        Choices =
        [
            AgentSettingChoice.Heading(Strings.SeveralAtOnceAlwaysAsk),
            .. Enumerable.Range(1, SetRequestRules.MaximumFields).Select(most => WhyNoMore is { } why && most > SetRequestRules.DefaultFields
                ? new AgentSettingChoice(UseText.ValuesAtOnce(most), most == _page.MostTogether, null) { Off = why }
                : Choice(UseText.ValuesAtOnce(most), most == _page.MostTogether, _page.AskTogether(most))),
            .. WhyNoMore is { } said ? [AgentSettingChoice.Why(said)] : (IEnumerable<AgentSettingChoice>)[],
            .. Following(_page.FollowTogether()),
        ],
    };

    private IEnumerable<AgentSettingWords> Suggesting() => AgentAccessPage.OffersSuggesting ? [Suggests()] : [];

    private AgentSettingWords Suggests()
    {
        var when = _access.Current.Suggests(_page.Who).When;
        return new AgentSettingWords("suggest", [new Word(Strings.SuggestSettings)], Words(when))
        {
            Choices = [.. new[] { SuggestWhen.BroughtUp, SuggestWhen.Anytime, SuggestWhen.Never }.Select(each => Choice(Words(each), each == when, _page.Suggest(each))), .. Following(_page.FollowSuggest())],
        };

        static string Words(SuggestWhen when) => when switch
        {
            SuggestWhen.Anytime => Strings.Anytime,
            SuggestWhen.Never => Strings.NeverLabel,
            _ => Strings.WhenIBringItUp,
        };
    }

    private IEnumerable<AgentSettingWords> Reading()
    {
        var rows = _page.Doing(AccessActions.Read);
        var (general, named) = (rows[0], rows[1]);

        // A never is told beside the answer by its own name, since a closed row can't say less than what holds; so is what those that have to be named get where nobody chose it.
        var nevers = general.Answer == AccessRule.Block ? [] : rows.Where(row => !row.IsGeneral && row.Answer == AccessRule.Block).ToList();
        var leavesNamed = named.Answer != general.Answer && (!named.IsOwn || named.Answer == AccessRule.Block);
        List<AccessRule> answers = [.. rows.Where(row => !nevers.Contains(row) && !(row == named && (leavesNamed || !row.IsOwn))).Select(row => row.Answer)];

        // A mark answers only an ask nobody set.
        var marked = general is { Answer: AccessRule.Ask, IsGiven: false } ? AccessRule.Allow : general.Answer;
        var leavesMarked = _access.KeysNotSecret > 0 && marked != general.Answer;

        yield return Whole("reading", general.Name[0].Text, answers, _showsReading, () => _showsReading = !_showsReading) with
        {
            Except = SettingWords.Except(
            [
                .. nevers.Select(InAList).Concat(general.Excepted).Distinct(StringComparer.Ordinal),
                .. leavesNamed ? [Strings.PrivateKeysInAList, Strings.PasskeysInAList, Strings.SetupKeysInAList] : (IEnumerable<string>)[],
                .. leavesMarked ? [Strings.KeysMarkedNotSecretInAList] : (IEnumerable<string>)[],
            ]),
        };

        if (!_showsReading)
        {
            yield break;
        }

        foreach (var row in rows)
        {
            yield return Said(row, row == general ? [new Word(SettingWords.Place(row.Place)[0].Text)] : row.Name) with { IsPart = true };
        }

        if (_access.KeysNotSecret > 0)
        {
            var isNever = marked == AccessRule.Block;
            var isAskedSomewhere = marked == AccessRule.Allow && rows.Any(row => row is { IsGeneral: false, IsOwn: true, Answer: AccessRule.Ask });
            yield return new AgentSettingWords("not-secret", [new Word(Strings.KeysMarkedNotSecret)], SettingWords.Answer(marked))
            {
                Signs = AnswerSigns.Of([marked]),
                Except = !rows.Any(row => row != named && (row.Answer == AccessRule.Block) != isNever) ? isAskedSomewhere ? Strings.ExceptWhereYouAddedAsks : string.Empty : isNever ? Strings.ExceptWhereReadingIsNotNever : isAskedSomewhere ? Strings.ExceptWhereYouAddedAsksOrNever : Strings.ExceptWhereReadingIsNever,
                IsPart = true,
            };
        }
    }

    // A name of the person's own stays as it is.
    private static string InAList(AccessRow row) => row.Name[0] is { IsName: false, Text: [var first, var second, ..] words } && !char.IsUpper(second)
        ? $"{char.ToLowerInvariant(first)}{words[1..]}{Word.Join([.. row.Name.Skip(1)])}"
        : Word.Join(row.Name);

    private IEnumerable<AgentSettingWords> Changing()
    {
        var parts = AgentAccessPage.Changes.Select(_page.Doing).ToList();
        var follows = parts[0][0].FollowsUse ? _page.CanUse().Where(row => row.Kinds.Count == 0).Select(row => row.Answer) : [];
        List<AccessRule> answers = [.. parts.SelectMany(rows => rows).Where(row => !row.FollowsUse).Select(row => row.Answer), .. follows];

        return
        [
            Whole("changing", Strings.AddAndChangeItems, answers, _showsChanges, () => _showsChanges = !_showsChanges),
            .. _showsChanges
                ? parts.SelectMany(rows => rows.Select(row => Said(row, row == rows[0] ? row.Name : [.. rows[0].Name, new Word(Strings.InValueJoin), .. row.Name]) with { IsPart = true }))
                : [],
        ];
    }

    private AgentSettingWords Whole(string key, string name, List<AccessRule> answers, bool shows, Action turn)
    {
        var signs = AnswerSigns.Of(answers);
        var differ = answers.Distinct().Count() > 1;
        return new AgentSettingWords(key, [new Word(name)], !differ ? SettingWords.Answer(answers[0]) : signs.IsAsk ? Strings.SomeAsk : Strings.SomeNever)
        {
            Signs = signs,
            ShowsParts = shows,
            Press = () =>
            {
                turn();
                Refresh(Agent);
            },
        };
    }

    private AgentSettingWords Said(AccessRow row, IReadOnlyList<Word> name) => new(row.Key, name, row.AnswerWords)
    {
        Signs = row.FollowsUse ? AnswerSigns.None : AnswerSigns.Of([row.Answer]),
        Except = row.Except,
        Until = _allow.EndWords(row, Now),
        Choices = [.. Answers(row), .. Ends(row), .. Removes(row)],
    };

    private IEnumerable<AgentSettingChoice> Answers(AccessRow row)
    {
        if (row.Actions == AccessActions.Make)
        {
            yield return Choice(Strings.FollowsTheProject, row.FollowsUse, _page.Remove(row));
        }

        foreach (var answer in new[] { AccessRule.Ask, AccessRule.Allow, AccessRule.Block })
        {
            if (answer == AccessRule.Allow && _allow.WhyNot is { } why)
            {
                foreach (var line in AllowTerms.Blocked(why, !row.FollowsUse && row.Answer == AccessRule.Allow))
                {
                    yield return line;
                }

                continue;
            }

            // A yes given here ends at the lock, or with the one run it is for, until the person says otherwise.
            var change = _page.Answer(row, answer, answer == AccessRule.Allow ? _allow.FirstEnd : null);
            yield return Choice(SettingWords.Answer(answer), !row.FollowsUse && row.Answer == answer, change) with { Signs = AnswerSigns.Of([answer]) };
        }
    }

    private IEnumerable<AgentSettingChoice> Ends(AccessRow row) => row is { IsOwn: true, FollowsUse: false, Answer: AccessRule.Allow } && _allow.WhyNot is null
        ? [AgentSettingChoice.Rule, .. _allow.Ends(Now).Select(end => Choice(end.Words, row.End == end.End, _page.Answer(row, row.Answer, end.End)))]
        : [];

    // Asks takes an answer away where that is what is left without it; where something wider answers otherwise, only Remove does.
    private IEnumerable<AgentSettingChoice> Removes(AccessRow row) => (IsBesideAll, row) switch
    {
        (true, _) => Following(_page.Remove(row)),
        (_, { IsOwn: true, Answer: AccessRule.Ask }) => [AgentSettingChoice.Rule, Choice(Strings.Remove, false, _page.Remove(row))],
        _ => [],
    };
}
