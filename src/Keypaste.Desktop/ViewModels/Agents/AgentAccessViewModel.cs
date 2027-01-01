using System.Collections.ObjectModel;
using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Core.Clients;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>
/// What happens when an agent, or any of them, uses something it can find: a tree from everything down to one item, each answer the engine's
/// own, and what else it may do. Beside All agents, one agent's holds only what is set for it alone.
/// </summary>
internal sealed partial class AgentAccessViewModel : ObservableObject
{
    private readonly IAgentAccess _access;
    private readonly IAgentTools _tools;
    private readonly TimeProvider _clock;
    private readonly IAgentPageOwner _owner;
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private IReadOnlyList<AccessSetting> _deciding = [];
    private HashSet<string> _marked = [];
    private Dictionary<string, ContentItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private AgentAccessTree _tree = null!;
    private IReadOnlyList<AccessNode> _all = [];
    private AnswerMenu _menu = null!;
    private AllowTerms _allow = AllowTerms.OfAllAgents;
    private ConnectedAgent? _agent;
    private string _title = string.Empty;
    private AddPlacesViewModel? _adding;
    private ToolQuestion? _question;
    private bool _isFilled;
    private bool _isLeft;
    private int _looks;

    /// <param name="access">What decides, and what there is to pick from.</param>
    /// <param name="tools">The tools, for the question a tool asks by itself.</param>
    /// <param name="clock">Tells the time.</param>
    /// <param name="owner">The screen it is on.</param>
    internal AgentAccessViewModel(IAgentAccess access, IAgentTools tools, TimeProvider clock, IAgentPageOwner owner) =>
        (_access, _tools, _clock, _owner) = (access, tools, clock, owner);

    /// <summary>The look for the question its tool asks by itself.</summary>
    internal Task Looking { get; private set; } = Task.CompletedTask;

    /// <summary>Everything it can find.</summary>
    internal ObservableCollection<AgentSettingRow> Everything { get; } = [];

    /// <summary>All projects, production, and each project with its environments.</summary>
    internal ObservableCollection<AgentSettingRow> Projects { get; } = [];

    /// <summary>Each kind outside projects with its folders and items.</summary>
    internal ObservableCollection<AgentSettingRow> Outside { get; } = [];

    /// <summary>What else it may do.</summary>
    internal ObservableCollection<AgentSettingRow> Also { get; } = [];

    /// <summary>Each setting no other row is about, such as one for what it can't find now, so whatever is set can be seen and removed.</summary>
    internal ObservableCollection<AgentSettingRow> Rest { get; } = [];

    /// <summary>What is set for it alone, beside All agents.</summary>
    internal ObservableCollection<AgentSettingRow> Own { get; } = [];

    /// <summary>What it did today.</summary>
    internal ObservableCollection<AgentDeedRow> Today { get; } = [];

    /// <summary>Whether something outside projects shows.</summary>
    internal bool HasOutside => Outside.Count > 0;

    /// <summary>Whether there is a setting no other row is about.</summary>
    internal bool HasRest => Rest.Count > 0;

    /// <summary>Whether something is set for it alone.</summary>
    internal bool HasOwn => Own.Count > 0;

    /// <summary>Whether it shows what it did today.</summary>
    internal bool ShowsToday => Today.Count > 0;

    /// <summary>Whether it is one agent's beside that of all agents, which holds only what is its own.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoldsAll), nameof(HoldsOwn))]
    internal partial bool IsBesideAll { get; private set; }

    /// <summary>Whether what decides can be told: until the person says which vault this is, no row names a project of it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoldsAll), nameof(HoldsOwn))]
    internal partial bool IsSettled { get; private set; }

    /// <summary>Whether it holds every row.</summary>
    internal bool HoldsAll => IsSettled && !IsBesideAll;

    /// <summary>Whether it holds only what is its own.</summary>
    internal bool HoldsOwn => IsSettled && IsBesideAll;

    /// <summary>Over what is set for it alone.</summary>
    internal string OwnHeading => UseText.OnlyFor(_title);

    /// <summary>Where everything else comes from.</summary>
    internal string RestWords => HasOwn ? Strings.TheRestFollowsAllAgents : Strings.FollowsAllAgents;

    /// <summary>What an override can be about.</summary>
    internal IReadOnlyList<AgentSettingChoice> OverrideChoices =>
    [
        new(Strings.AProjectItemOrMoreEllipsis, false, new RelayCommand(AddOverride)),
        .. _isFilled && _tree.HasOwnTogether ? [] : (IEnumerable<AgentSettingChoice>)[new(Strings.ValuesInOneRequest, false, new AsyncRelayCommand(() => SaveAsync(_tree.AskTogether(_tree.MostTogether))))],
    ];

    /// <summary>The marked rows the view has yet to bring to the person, in the order they are drawn.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<AgentSettingRow> Reached { get; private set; } = [];

    /// <summary>The request the person came from, which a marked row's menu tells each answer's effect on, or null.</summary>
    internal RequestNoticeViewModel? Request { get; set; }

    private DateTimeOffset Now => _clock.GetLocalNow();

    private AgentTool? Tool => _tools.Tools.FirstOrDefault(tool => tool.Id == _agent?.Tool);

    /// <summary>Reads it again, keeping the rows that stay.</summary>
    /// <param name="who">Whose it is.</param>
    /// <param name="agent">What is known of the agent, or null for all agents.</param>
    /// <param name="title">What it is called.</param>
    /// <param name="isBesideAll">Whether it is one agent's beside that of all agents.</param>
    internal void Fill(Who who, ConnectedAgent? agent, string title, bool isBesideAll)
    {
        (_agent, _title, IsBesideAll, _isFilled) = (agent, title, isBesideAll, true);
        var contents = _access.Contents;
        _items = contents.Items.DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        _tree = new AgentAccessTree(_access, who, contents, Now);
        _allow = agent is null ? AllowTerms.OfAllAgents : new AllowTerms(agent.Standing, agent.Title);
        _menu = new AnswerMenu(_tree, _access.Current.Sentences.Access, _allow, Now, agent is null ? null : title, change => _owner.SaveAsync(change, agent?.Standing))
        {
            IsBesideAll = isBesideAll,
            Maker = agent?.Maker is { Check: MakerCheck.Matches, Name: { Length: > 0 } maker } ? maker : null,
            TitleOf = name => ShownName.Of(_access.Agents.FirstOrDefault(each => each.Name == name)?.Title ?? name, AgentPageViewModel.LongestName),
        };
        _adding?.Follow(_allow);

        IsSettled = _tree.CanChange;
        _all = IsSettled ? _tree.Top() : [];
        ShowRows();
        Today.Clear();

        foreach (var deed in agent is null ? [] : _access.Today(agent.Name))
        {
            Today.Add(new AgentDeedRow(deed.Words, SettingWords.Ago(deed.At, Now, isShort: true)));
        }

        OnPropertyChanged(string.Empty);
    }

    // Told apart from reading, so opening a row works out only what is in it.
    private void ShowRows()
    {
        var (top, rest) = Split();
        var own = HoldsOwn ? OwnAndDeciding(top, rest) : [];
        Show(Everything, IsBesideAll ? [] : Rows(top, AccessNodeKind.Everything));
        Show(Projects, IsBesideAll ? [] : Rows(top, AccessNodeKind.Projects, AccessNodeKind.Production, AccessNodeKind.Project));
        Show(Outside, IsBesideAll ? [] : Rows(top, AccessNodeKind.Outside));
        Show(Rest, IsBesideAll ? [] : [.. rest.Select(Flat)]);
        Show(Also, IsBesideAll ? [] : [.. PrivateKeys(top), .. Reading(top), Together(), .. Changing(top), .. AnyProgram(), .. OwnQuestion()]);
        Show(Own, HoldsOwn ? [.. own, .. _tree.HasOwnTogether ? [Together()] : (IEnumerable<AgentSettingWords>)[], .. AnyProgram(), .. OwnQuestion()] : []);

        void Show(ObservableCollection<AgentSettingRow> rows, IReadOnlyList<AgentSettingWords> next) =>
            AgentSettingRow.Show(rows, _marked.Count == 0 ? next : [.. next.Select(words => words with { IsMarked = _marked.Contains(words.Key) })]);
    }

    // The settings no other row is about come last, some of them for a project or a kind it can't find.
    private (List<AccessNode> Top, List<AccessNode> Others) Split()
    {
        var top = _all.Take(_all.Select(row => row.Kind).ToList().IndexOf(AccessNodeKind.Changes) + 1).ToList();
        return (top, _all.Skip(top.Count).ToList());
    }

    /// <summary>
    /// Opens the page at settings and marks the row of each, or else the nearest row over it in its own project, folder or kind, which decides where nothing
    /// narrower is set. Everything and All projects never stand in for a row that isn't there, since a change of theirs would reach further than what was asked for.
    /// Beside All agents, a row that isn't the agent's own is added with the answer it follows.
    /// </summary>
    /// <param name="settings">The settings.</param>
    /// <returns>Whether any of them has a row here.</returns>
    internal bool Reach(IReadOnlyList<AccessSetting> settings)
    {
        _deciding = settings;
        _marked = IsBesideAll ? [] : [.. settings.Select(Unfold).OfType<string>()];
        ShowRows();
        Reached = [.. new[] { Everything, Projects, Outside, Also, Rest, Own }.SelectMany(rows => rows).Where(row => row.IsMarked)];
        return Reached.Count > 0;
    }

    /// <summary>Gives the view the rows to bring to the person, once.</summary>
    internal IReadOnlyList<AgentSettingRow> TakeReached()
    {
        var reached = Reached;
        Reached = [];
        return reached;
    }

    /// <summary>Marks nothing any more.</summary>
    internal void Unmark()
    {
        (_deciding, _marked) = ([], []);

        // Only the page in view is read, so the other has no rows to draw.
        if (_isFilled)
        {
            ShowRows();
        }
    }

    // The key of the row for a setting, once what it is in is open; null where no row is.
    private string? Unfold(AccessSetting setting)
    {
        var (top, rest) = Split();
        var path = PathTo(top, setting);

        if (path.Count == 0)
        {
            return Nearest(rest, setting) is { } other ? KeyOf(other) : null;
        }

        // Adding and changing opens to a flat list, and every other row to rows inside it.
        if (path[0].Kind == AccessNodeKind.Changes)
        {
            if (path.Count > 1)
            {
                _open.Add(path[0].Key);
            }

            return KeyOf(path[^1]);
        }

        var key = string.Empty;

        foreach (var row in path)
        {
            if (key.Length > 0)
            {
                _open.Add(key);
            }

            key = $"{key}/{KeyOf(row)}";
        }

        return key;
    }

    private List<AccessNode> PathTo(IEnumerable<AccessNode> top, AccessSetting setting)
    {
        List<AccessNode> path = [];

        for (var rows = top; Nearest(rows, setting) is { } row; rows = row.HasParts ? _tree.Under(row) : [])
        {
            path.Add(row);
        }

        return path;
    }

    // What is set for the agent alone, then each row that decides the request and isn't.
    private List<AgentSettingWords> OwnAndDeciding(IReadOnlyList<AccessNode> top, IReadOnlyList<AccessNode> rest)
    {
        var own = OwnRows(top, rest).DistinctBy(KeyOf, StringComparer.Ordinal).ToList();
        var deciding = _deciding.Select(Deciding).OfType<AccessNode>().DistinctBy(KeyOf, StringComparer.Ordinal).ToList();
        _marked = [.. deciding.Select(KeyOf)];
        return [.. own.Select(Flat), .. deciding.ExceptBy(own.Select(KeyOf), KeyOf, StringComparer.Ordinal).Select(row => Flat(row) with { Except = Strings.FollowsAllAgents })];

        // A wider setting of its own is marked where it is what decides.
        AccessNode? Deciding(AccessSetting setting)
        {
            var held = Nearest(own, setting);
            var exact = PathTo(top, setting) is [.., var last] ? Named(last) : Nearest(rest, setting);
            return held is not null && exact is null or { Source: AccessSource.Own } ? held : exact;
        }

        // Out of the tree, a place is called by its project too.
        AccessNode Named(AccessNode row) => row is { Actions: AccessActions.Use, Kinds.Count: 0, Kind: AccessNodeKind.Environment or AccessNodeKind.Item or AccessNodeKind.Field or AccessNodeKind.Folder } ? _tree.At(row.Place) : row;
    }

    private AccessNode? Nearest(IEnumerable<AccessNode> rows, AccessSetting setting) => rows.Where(row => IsFor(row, setting)).MaxBy(row => row.Kind);

    private bool IsFor(AccessNode row, AccessSetting setting) =>
        (row.Actions & setting.Actions) != 0
        && (row.Kinds.Count > 0 ? setting.Kind is { } kind && row.Kinds.Contains(kind) : setting.Kind is not { NamedOnly: true } || row.Kind is AccessNodeKind.ReadValues or AccessNodeKind.Changes or AccessNodeKind.Change)
        && (row.Kind is AccessNodeKind.ReadValues or AccessNodeKind.Changes or AccessNodeKind.Change || (row.Kind == AccessNodeKind.PrivateKeys && row.Place.InSight) || Holds(row.Place, setting.Place));

    private bool Holds(AccessPlace row, AccessPlace place)
    {
        var item = place.Item is { } id && _items.TryGetValue(id, out var held) ? held : null;
        var outside = place.Outside ?? (item is { Projects.Count: 0 } ? OutsideKinds.Of(item.Kind) : null);
        return row switch
        {
            { Field: { } field } => row.Item == place.Item && field.Key == place.Field?.Key,
            { Item: { } own } => own == place.Item,
            { Folder: { } folder } => (row.Outside is null || row.Outside == outside) && Folders().Contains(folder, StringComparer.OrdinalIgnoreCase),
            { Outside: { } kind } => kind == outside,
            { Stage: { } stage } => row.Project == place.Project && stage == place.Stage,
            { Project: { } project, Stages: null } => project == place.Project,
            _ => place is { Project: null, Folder: null, Item: null, Outside: null } && (row.Stages, row.InSight) == (place.Stages, place.InSight),
        };

        IEnumerable<string> Folders() => item?.Folders
            ?? (place.Folder is { } at ? [at, .. _access.Contents.Folders.FirstOrDefault(each => string.Equals(each.Id, at, StringComparison.OrdinalIgnoreCase))?.Within ?? []] : []);
    }

    /// <summary>Looks again for the question its tool asks by itself, whichever page is in view.</summary>
    /// <param name="agent">What is known of the agent, or null for all agents.</param>
    internal void LookForQuestion(ConnectedAgent? agent)
    {
        _agent = agent;
        Looking = LookForQuestionAsync();
    }

    /// <summary>Ends it, so a look still under way shows nothing.</summary>
    internal void Leave() => _isLeft = true;

    private Task<string?> SaveAsync(Func<LinkedAccess, AccessSentences> change) => _owner.SaveAsync(change, _allow.Standing);

    private IReadOnlyList<AgentSettingWords> Rows(IEnumerable<AccessNode> top, params AccessNodeKind[] kinds) =>
        [.. top.Where(row => kinds.Contains(row.Kind)).SelectMany(row => Opened(row, row.Kind == AccessNodeKind.Production ? 1 : 0, string.Empty, []))];

    // Until a project has an ID, only its names tell its settings from another project's.
    private static string KeyOf(AccessNode row) => row.Place is { Project: null, Names: { } names }
        ? $"{row.Key}|{names.Project}:{names.Stage}:{names.IsExpected}" : row.Key;

    // A row, and the rows inside it while it is open.
    private IEnumerable<AgentSettingWords> Opened(AccessNode row, int level, string over, IReadOnlyList<Word> inside)
    {
        // An item in two environments has a row in each, so its key says where.
        var said = Said(row);
        var key = $"{over}/{said.Key}";
        var isOpen = row.HasParts && _open.Contains(key);

        yield return said with
        {
            Key = key,
            Icon = AccessIcons.Of(row, item => _items.TryGetValue(item, out var held) ? EntryKinds.Icon(EntryKinds.Of(held.Kind)) : null),
            Level = over.Length > 0 && !row.HasParts ? level + 1 : level,
            Inside = inside,
            ShowsParts = row.HasParts ? isOpen : null,
            Turn = row.HasParts ? () => Turn(key) : null,
        };

        foreach (var part in isOpen ? _tree.Under(row).SelectMany(each => Opened(each, level + 1, key, said.Name)) : [])
        {
            yield return part;
        }
    }

    private void Turn(string key)
    {
        if (!_open.Remove(key))
        {
            _open.Add(key);
        }

        ShowRows();
    }

    private void Refill() => Fill(_tree.Who, _agent, _title, IsBesideAll);

    // The title of a folder or of an item outside projects is words, not a name in code.
    private AccessNode Titled(AccessNode row) => row.Kind == AccessNodeKind.Folder || (row is { Kind: AccessNodeKind.Item, Place.Item: { } item } && _items.TryGetValue(item, out var held) && held.Projects.Count == 0)
        ? row with { Name = [.. row.Name.Select(word => word with { IsName = false })] } : row;

    private AgentSettingWords Said(AccessNode found)
    {
        var row = Titled(found);
        var signs = AnswerSigns.Of(row.Answers);
        return new(KeyOf(row), row.Kind switch
        {
            AccessNodeKind.Production => [new Word(Strings.ProductionInEveryProject)],
            AccessNodeKind.ReadValues => [new Word(Strings.ReadValuesIntoTheConversation)],
            _ => row.Name,
        }, row.Answer is { } only ? SettingWords.Answer(only) : signs.IsNo ? Strings.SomeNever : Strings.SomeAsk)
        {
            Signs = signs,
            Until = _menu.Until(row),
            Offer = () => _menu.Of(found, Request is { IsWaiting: true } request && IsMarked(found) ? (answer, change) => request.ComesTo(answer, DecidingSettings.AnswerTo(request.Question.Ask, _access.Read(change.Write(_access.Current)), Now)) : null),
        };
    }

    // A row in the tree is marked by the key of where it is drawn, which ends in its own.
    private bool IsMarked(AccessNode row) => _marked.Any(key => key == KeyOf(row) || key.EndsWith($"/{KeyOf(row)}", StringComparison.Ordinal));

    // Alone in its table, so its name says what it is a part of.
    private AgentSettingWords Flat(AccessNode row) => row.Actions == AccessActions.Use || row.Kind is AccessNodeKind.ReadValues or AccessNodeKind.Change || (row.Kind == AccessNodeKind.PrivateKeys && row.Place.InSight) ? Said(row) : Within(SettingWords.Action(row.Actions), row);

    private AgentSettingWords Within(string action, AccessNode row) => Said(row) with { Name = [new Word(action + Strings.InValueJoin), .. row.Name] };

    // What is said of a place is found by its own row, and what is said of a kind of value or an action by the rows for those.
    private IEnumerable<AccessNode> OwnRows(IReadOnlyList<AccessNode> top, IReadOnlyList<AccessNode> rest) =>
    [
        .. _access.Current.Sentences.Access.Where(said => said is { IsDefault: false, Kind: null } && said.Who == _tree.Who && (said.Actions & AccessActions.Use) != 0).Select(said => _tree.At(said.Place)).Where(row => row.Said is not null),
        .. top.Where(row => row.Kind is AccessNodeKind.PrivateKeys or AccessNodeKind.ReadValues or AccessNodeKind.Changes).SelectMany(WithParts).Where(row => row is { Said: not null, Kind: not AccessNodeKind.Changes }),
        .. rest.Where(row => row.Said is not null),
    ];

    private IEnumerable<AccessNode> WithParts(AccessNode row) => row.HasParts ? _tree.Under(row).SelectMany(WithParts).Prepend(row) : [row];

    // Told where it may find one, or something is set about them, since no wider row gives them.
    private IEnumerable<AgentSettingWords> PrivateKeys(IEnumerable<AccessNode> top) => top.Where(row => row.Kind == AccessNodeKind.PrivateKeys)
        .Where(row => row.Source != AccessSource.Default || row.HasParts || SeenChoice.Of(_access.Current, _tree.Who).Outside.Contains(OutsideKind.PrivateKeys) || _tree.Covers(row).Items > 0)
        .SelectMany(row => Opened(row, 0, string.Empty, []));

    private IEnumerable<AgentSettingWords> Reading(IEnumerable<AccessNode> top)
    {
        foreach (var row in top.Where(row => row.Kind == AccessNodeKind.ReadValues))
        {
            // A mark answers only an ask nobody set.
            var hasMarked = _access.Contents.KeysNotSecret > 0 && row.Source is AccessSource.Default or AccessSource.Several && row.Answers.Contains(AccessRule.Ask);
            var isFirst = true;

            foreach (var words in Opened(row, 0, string.Empty, []))
            {
                yield return isFirst && hasMarked ? words with { Except = SettingWords.Except([Strings.KeysMarkedNotSecretInAList]) } : words;
                isFirst = false;
            }

            if (hasMarked && _open.Contains($"/{row.Key}"))
            {
                yield return new AgentSettingWords("not-secret", [new Word(Strings.KeysMarkedNotSecret)], SettingWords.Answer(AccessRule.Allow))
                {
                    Signs = AnswerSigns.Of([AccessRule.Allow]),
                    Except = row.Source == AccessSource.Several ? Strings.ExceptWhereYouAddedAsksOrNever : string.Empty,
                    Level = 2,
                };
            }
        }
    }

    private IEnumerable<AgentSettingWords> Changing(IEnumerable<AccessNode> top)
    {
        foreach (var row in top.Where(row => row.Kind == AccessNodeKind.Changes))
        {
            var isOpen = _open.Contains(row.Key);
            yield return Said(row) with { Offer = null, ShowsParts = isOpen, Press = () => Turn(row.Key) };

            foreach (var part in isOpen ? _tree.Under(row) : [])
            {
                yield return Said(part) with { IsPart = true };

                foreach (var place in _tree.Under(part))
                {
                    yield return Within(SettingWords.Action(part.Actions), place) with { IsPart = true };
                }
            }
        }
    }

    // Offered beside what refuses it, never for a tool the person said isn't theirs: that is said again by connecting it.
    private IEnumerable<AgentSettingWords> AnyProgram() => _agent is not { Standing: { CanBeAnyProgram: true, Confirmed: not AgentConfirmation.No } standing } ? [] :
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

    private AgentSettingChoice Any(bool isAny) => new(AnyWords(isAny), isAny == _agent?.Standing?.IsAnyProgram, new AsyncRelayCommand(async () =>
    {
        if (_agent is { Standing: { } standing } agent && standing.IsAnyProgram != isAny)
        {
            await _owner.LetAnyProgramAsync(agent.Name, isAny);
        }
    }))
    {
        Signs = AnySigns(isAny),
    };

    private static string AnyWords(bool isAny) => isAny ? Strings.GetsWhatYouSet : SettingWords.Answer(AccessRule.Ask);

    private static AnswerSigns AnySigns(bool isAny) => AnswerSigns.Of([isAny ? AccessRule.Allow : AccessRule.Ask]);

    // A tool whose Allows count for no program yet gets the default at most, whatever is set.
    private string? WhyNoMore => _allow.Standing is not { HasItsAllows: false } standing ? null
        : standing.Confirmed == AgentConfirmation.Yes ? UseText.UpToUntilAllowed(SetRequestRules.DefaultFields)
        : _allow.WhyNot;

    private AgentSettingWords Together() => new("together", [new Word(Strings.ValuesInOneRequest)], UseText.ValuesAtOnce(_tree.MostTogether))
    {
        Choices =
        [
            AgentSettingChoice.Heading(Strings.SeveralAtOnceAlwaysAsk),
            .. Enumerable.Range(1, SetRequestRules.MaximumFields).Select(most => WhyNoMore is { } why && most > SetRequestRules.DefaultFields
                ? new AgentSettingChoice(UseText.ValuesAtOnce(most), most == _tree.MostTogether, null) { Off = why }
                : new AgentSettingChoice(UseText.ValuesAtOnce(most), most == _tree.MostTogether, new AsyncRelayCommand(() => most == _tree.MostTogether ? Task.CompletedTask : SaveAsync(_tree.AskTogether(most))))),
            .. WhyNoMore is { } said ? [AgentSettingChoice.Why(said)] : (IEnumerable<AgentSettingChoice>)[],
            .. _tree.HasOwnTogether ? _menu.Remove(_tree.FollowTogether()) : [],
        ],
    };

    /// <summary>Opens the sheet that gives a folder or an item an answer of its own.</summary>
    [RelayCommand]
    private void AddItem() => Add(Strings.AddAnItem, AddPlacesViewModel.FoldersAndItems(_access));

    // Everything a row of the whole tree can be about, since beside All agents none of them shows until it is set.
    private void AddOverride()
    {
        var top = _tree.Top().Where(row => row.Place.InSight || row.Kind is AccessNodeKind.Projects or AccessNodeKind.Production or AccessNodeKind.Outside).ToList();
        Add(Strings.AddAnOverride,
        [
            (Strings.General, top.Where(row => row.Kind is not (AccessNodeKind.Changes or AccessNodeKind.Other)).Concat(top.Where(row => row.Kind == AccessNodeKind.Changes).SelectMany(_tree.Under))
                .Select(row => new AddablePlace(Word.Join(Said(row).Name), AccessIcons.Of(row, _ => null), false, row.Place) { Row = row })),
            AddPlacesViewModel.Projects(_access),
            .. AddPlacesViewModel.FoldersAndItems(_access),
        ]);
    }

    private void Add(string title, IReadOnlyList<(string Heading, IEnumerable<AddablePlace> Places)> groups) => _owner.Show(_adding = new AddPlacesViewModel(
        title,
        groups,
        _access.Contents.Items.Count,
        (Now, _allow),
        (places, answer, end) => _owner.SaveAsync(access => Added(access, places, answer, end), _allow.Standing),
        () => _owner.Show(null)));

    // All of the places or none, so what the sheet said holds for each.
    private AccessSentences Added(LinkedAccess access, IEnumerable<AddablePlace> places, AccessRule answer, AccessEnd? end)
    {
        var kept = access;

        foreach (var place in places)
        {
            var changed = _tree.Change(place.Row ?? _tree.At(place.Place), answer, end).Write(kept);

            if (ReferenceEquals(changed, kept.Sentences))
            {
                return access.Sentences;
            }

            kept = _access.Read(changed);
        }

        return kept.Sentences;
    }

    [RelayCommand]
    private void ShowAll() => _owner.ShowAll();

    [RelayCommand]
    private void ShowLog() => _owner.ShowLog();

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
            if (_isFilled)
            {
                Refill();
            }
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
            _owner.Show(new OwnQuestionViewModel(question, tool, CloseQuestion) { Mark = Marks.OfTool(_agent?.Tool), Icon = "cpu" });
        }
    }

    private void CloseQuestion()
    {
        _owner.Show(null);
        Looking = LookForQuestionAsync();
    }
}
