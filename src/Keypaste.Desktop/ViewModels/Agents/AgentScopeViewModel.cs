using System.Collections.ObjectModel;
using Keypaste.Access;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What an agent, or all of them, can find: a switch for each kind, the projects to tick, and the folders and items the person picked. Beside All agents, one agent has a scope of its own or follows theirs.</summary>
internal sealed partial class AgentScopeViewModel : ObservableObject
{
    private readonly IAgentAccess _access;
    private readonly IAgentPageOwner _owner;
    private readonly AgentTabsViewModel _tabs;
    private readonly TimeProvider _clock;
    private readonly ObservableCollection<SeenRow> _projects = [];
    private readonly Dictionary<ScopeKind, ScopeRow> _rows;
    private AgentScopePage _page = null!;
    private IReadOnlyList<ScopeSetting> _marked = [];

    /// <param name="access">What decides, and what there is to pick from.</param>
    /// <param name="owner">The screen it is on.</param>
    /// <param name="tabs">The page in view.</param>
    /// <param name="clock">Tells the time.</param>
    internal AgentScopeViewModel(IAgentAccess access, IAgentPageOwner owner, AgentTabsViewModel tabs, TimeProvider clock)
    {
        (_access, _owner, _tabs, _clock) = (access, owner, tabs, clock);
        (ScopeKind Kind, string Icon, string Name)[] switches =
        [
            (ScopeKind.Everything, "layers", Strings.Everything),
            (ScopeKind.Projects, "box", Strings.Projects),
            .. OutsideKinds.All.Select(kind => (SwitchOf(kind), AccessIcons.Of(kind), SettingWords.Outside(kind))),
            (ScopeKind.ReadValues, "eye", SettingWords.Action(AccessActions.Read)),
        ];
        _rows = switches.ToDictionary(row => row.Kind, row => new ScopeRow(row.Icon, row.Name)
        {
            Turn = () => Turn(row.Kind),
            List = row.Kind == ScopeKind.Projects ? _projects : null,
        });
        Everything = [_rows[ScopeKind.Everything]];
        Kinds = [.. _rows.Where(row => row.Key is not (ScopeKind.Everything or ScopeKind.ReadValues)).Select(row => row.Value)];
        Values = [_rows[ScopeKind.ReadValues]];
    }

    /// <summary>The switch for a kind of item outside projects.</summary>
    internal static ScopeKind SwitchOf(OutsideKind kind) => kind switch
    {
        OutsideKind.Logins => ScopeKind.Logins,
        OutsideKind.Notes => ScopeKind.Notes,
        OutsideKind.Cards => ScopeKind.Cards,
        OutsideKind.PrivateKeys => ScopeKind.PrivateKeys,
        _ => ScopeKind.Others,
    };

    internal static string PickName(ScopePick pick)
    {
        if (pick.Name is not { } name)
        {
            return pick.IsFolder ? Strings.Folder : Strings.ItemLabel;
        }

        var projectOrFolder = pick.IsFolder || pick.Restriction?.Names is not null;
        return ShownName.Of(name, projectOrFolder ? ShownName.WholeLength : AgentPageViewModel.LongestName);
    }

    /// <summary>The switch for everything.</summary>
    internal IReadOnlyList<ScopeRow> Everything { get; }

    /// <summary>The switches for projects and for each kind outside them.</summary>
    internal IReadOnlyList<ScopeRow> Kinds { get; }

    /// <summary>The folders and items the person picked.</summary>
    internal ObservableCollection<ScopeRow> Picked { get; } = [];

    /// <summary>Whether something is picked.</summary>
    internal bool HasPicked => Picked.Count > 0;

    /// <summary>Whether values may be read into the conversation.</summary>
    internal IReadOnlyList<ScopeRow> Values { get; }

    /// <summary>Whether it is one agent's beside that of all agents.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsRows), nameof(FollowsAll), nameof(ShowsReading), nameof(FollowsReading), nameof(FollowWords))]
    internal partial bool IsBesideAll { get; private set; }

    /// <summary>What the button says when the shared page is listed and when it isn't.</summary>
    internal string FollowWords => IsBesideAll ? Strings.FollowAllAgents : Strings.UseSharedSettings;

    /// <summary>Whether the agent has a scope of its own to remove.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsRows), nameof(FollowsAll))]
    internal partial bool CanFollowAll { get; private set; }

    /// <summary>Whether the switches show.</summary>
    internal bool ShowsRows => !FollowsAll || _marked.Any(setting => setting.Kind != ScopeKind.ReadValues);

    /// <summary>Whether a link to All agents takes the place of the scope switches, or stands over them where one of them decides a request.</summary>
    internal bool FollowsAll => IsBesideAll && !CanFollowAll;

    /// <summary>Whether reading values is set for the agent alone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsReading), nameof(FollowsReading))]
    internal partial bool CanFollowReading { get; private set; }

    /// <summary>Whether the switch for reading values shows, which is its own beside what it can find.</summary>
    internal bool ShowsReading => !FollowsReading || _marked.Any(setting => setting.Kind == ScopeKind.ReadValues);

    /// <summary>Whether a link to All agents takes the place of the Read values switch, or stands under it where it decides a request.</summary>
    internal bool FollowsReading => IsBesideAll && !CanFollowReading;

    /// <summary>Whether everything is refused by one Never, which leaves nothing to find whatever is on here.</summary>
    [ObservableProperty]
    internal partial bool IsAllNever { get; private set; }

    /// <summary>What stands over it beside All agents.</summary>
    [ObservableProperty]
    internal partial string OwnHeading { get; private set; } = string.Empty;

    /// <summary>The marked rows the view has yet to bring to the person, each a <see cref="ScopeRow"/> or a project's <see cref="SeenRow"/>.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<ObservableObject> Reached { get; private set; } = [];

    /// <summary>Opens the page at settings and marks the row of each, or the switch over a project that isn't in its list. Those the page follows all agents in show for it too, and turning one gives the agent its own.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>Whether there are any.</returns>
    internal bool Reach(IReadOnlyList<ScopeSetting> settings)
    {
        _marked = settings;
        List<ObservableObject> reached = [];

        foreach (var setting in _marked)
        {
            var row = _rows[setting.Kind];
            var project = ProjectOf(setting);
            row.IsOpen |= project is not null;
            reached.Add((ObservableObject?)project ?? row);
        }

        Mark();
        Reached = [.. reached.Distinct()];
        return reached.Count > 0;
    }

    /// <summary>Gives the view the rows to bring to the person, once.</summary>
    internal IReadOnlyList<ObservableObject> TakeReached()
    {
        var reached = Reached;
        Reached = [];
        return reached;
    }

    /// <summary>Marks nothing any more.</summary>
    internal void Unmark()
    {
        _marked = [];
        Mark();
    }

    private SeenRow? ProjectOf(ScopeSetting setting) =>
        setting is { Kind: ScopeKind.Projects, Project: { } id } ? _projects.FirstOrDefault(row => string.Equals(row.Id, id, StringComparison.OrdinalIgnoreCase)) : null;

    private void Mark()
    {
        OnPropertyChanged(nameof(ShowsRows));
        OnPropertyChanged(nameof(ShowsReading));

        foreach (var (kind, row) in _rows)
        {
            row.IsMarked = _marked.Any(setting => setting.Kind == kind && ProjectOf(setting) is null);
        }

        foreach (var project in _projects)
        {
            project.IsMarked = _marked.Any(setting => ProjectOf(setting) == project);
        }
    }

    /// <summary>Reads it again, keeping the rows that stay.</summary>
    /// <param name="who">Whose it is.</param>
    /// <param name="title">What the agent is called.</param>
    /// <param name="isBesideAll">Whether it is one agent's beside that of all agents.</param>
    internal void Fill(Who who, string title, bool isBesideAll)
    {
        var contents = _access.Contents;
        _page = new AgentScopePage(_access, who, contents);
        (IsBesideAll, OwnHeading) = (isBesideAll, UseText.OnlyFor(title));
        CanFollowAll = _access.Current.HasOwnScope(who);
        CanFollowReading = _access.Current.HasOwnReading(who);
        IsAllNever = IsNever(who, contents);

        foreach (var state in _page.Switches)
        {
            var row = _rows[state.Kind];

            // Everything is on only where all of it is, what is added later included.
            row.IsOn = state.Kind == ScopeKind.Everything ? state.State == SwitchState.On : state.State != SwitchState.Off;
            row.About = UseText.About(state, contents.Items.Count);

            if (state.Kind == ScopeKind.Projects)
            {
                row.Count = state.IsForLater ? Strings.AllLabel : UseText.SomeOf(state.On, state.Of);
                ShowProjects(state.IsForLater);
            }
        }

        ShowPicked(contents);
        Mark();
    }

    /// <summary>Opens the sheet that picks folders and items it can find.</summary>
    [RelayCommand]
    private void AddPick()
    {
        var held = _page.Picks.Where(pick => pick.Restriction is null).Select(pick => pick.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _owner.Show(new AddPlacesViewModel(
            Strings.AddAFolderOrItem,
            [.. AddPlacesViewModel.FoldersAndItems(_access).Select(group => (group.Heading, group.Places.Where(place => !held.Contains(place.Place.Folder ?? place.Place.Item!))))],
            _access.Contents.Items.Count,
            answer: null,
            (places, _, _) => _owner.SaveAsync(_page.Pick([.. places.Select(place => place.Place.Folder).OfType<string>()], [.. places.Select(place => place.Place.Item).OfType<string>()])),
            () => _owner.Show(null)));
    }

    /// <summary>Gives the agent a scope of its own, which starts as what it finds now.</summary>
    [RelayCommand]
    private Task<string?> AddOverrideAsync() => _owner.SaveAsync(_page.Choose(_page.Switches.Single(row => row.Kind == ScopeKind.Projects).IsForLater ? null : Ticked()));

    /// <summary>Lets it find what all agents do again.</summary>
    [RelayCommand]
    private Task<string?> FollowAllAsync() => _owner.SaveAsync(_page.FollowAll());

    /// <summary>Gives the agent a setting of its own for reading values, which starts as it is now.</summary>
    [RelayCommand]
    private Task<string?> AddReadingOverrideAsync() => _owner.SaveAsync(_page.Turn(ScopeKind.ReadValues, _access.Current.Reads(_page.Who).IsOn));

    /// <summary>Lets reading values go by all agents' again.</summary>
    [RelayCommand]
    private Task<string?> FollowAllReadingAsync() => _owner.SaveAsync(_page.FollowAllReading());

    [RelayCommand]
    private void ShowAll() => _owner.ShowAll();

    /// <summary>Shows what is set to Never.</summary>
    [RelayCommand]
    private void ShowAccess() => _tabs.Chosen = AgentTab.Access;

    private void Turn(ScopeKind kind) => _ = _owner.SaveAsync(_page.Turn(kind, _rows[kind].IsOn != true));

    private void ShowProjects(bool isAll)
    {
        var projects = _page.Projects;
        List<(string Name, bool IsOn, string? Id)> next = [(Strings.AllProjects, isAll, null), .. projects.Select(project => (ShownName.Of(project.Name, ShownName.WholeLength), project.IsOn, (string?)project.Id))];

        for (var at = _projects.Count - 1; at >= 0; at--)
        {
            if (at >= next.Count || next[at].Id != _projects[at].Id || next[at].Name != _projects[at].Name)
            {
                _projects.RemoveAt(at);
            }
        }

        foreach (var (at, (name, isOn, id)) in next.Index())
        {
            if (at >= _projects.Count || _projects[at].Id != id || _projects[at].Name != name)
            {
                _projects.Insert(at, new SeenRow(name, () => Tick(id)) { Id = id, Icon = "box", IsName = id is not null, IsInside = id is not null, Count = id is null ? Strings.NewOnesIncluded : string.Empty });
            }

            // Under All projects each is covered, so one is left out by unticking All projects first.
            (_projects[at].IsOn, _projects[at].IsIncluded) = (isOn && (id is null || !isAll), isAll && id is not null);
        }
    }

    // Looked for only where a Never is for everything, since what each value gets is worked out from every item.
    private bool IsNever(Who who, VaultContents contents) =>
        _access.Current is { MayBe.Count: 0, Vault: { } vault } access
        && access.Sentences.Access.Any(said => said is { IsDefault: false, Answer: AccessRule.Block, Kind: null, Place: { Item: null, Folder: null, Project: null } } && (said.Who == who || said.Who == Who.AllAgents) && said.Actions.HasFlag(AccessActions.Commands))
        && new AgentAccessTree(_access, who, contents, _clock.GetLocalNow()).At(new AccessPlace { Vault = vault, InSight = true }).Answers is [AccessRule.Block];

    private HashSet<string> Ticked() => _page.Projects.Where(project => project.IsOn).Select(project => project.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // All projects unticked leaves each of today's ticked, for the person to leave one out.
    private void Tick(string? id)
    {
        var ticked = Ticked();
        var isAll = _projects[0].IsOn;

        if (id is not null && !ticked.Remove(id))
        {
            ticked.Add(id);
        }

        _ = _owner.SaveAsync(_page.Choose(id is null && !isAll ? null : ticked));
    }

    private void ShowPicked(VaultContents contents)
    {
        var picks = _page.Picks;
        var previous = Picked.ToDictionary(row => row.Key, StringComparer.Ordinal);
        var items = picks.Any(pick => !pick.IsFolder && pick.Restriction is null) ? contents.Items.ToLookup(item => item.Id, StringComparer.OrdinalIgnoreCase) : null;
        var folders = picks.Any(pick => pick.IsFolder && pick.Restriction is null) ? contents.Items.SelectMany(item => item.Folders).ToLookup(id => id, StringComparer.OrdinalIgnoreCase) : null;

        foreach (var (at, pick) in picks.Index())
        {
            var row = RowOf(pick, items?[pick.Id].FirstOrDefault(), folders?[pick.Id].Count() ?? 0);
            if (previous.TryGetValue(row.Key, out var held) && row.IsSame(held))
            {
                held.About = row.About;
                row = held;
            }

            if (at == Picked.Count)
            {
                Picked.Add(row);
            }
            else if (Picked[at] != row)
            {
                Picked[at] = row;
            }
        }

        while (Picked.Count > picks.Count)
        {
            Picked.RemoveAt(Picked.Count - 1);
        }

        OnPropertyChanged(nameof(HasPicked));
    }

    private ScopeRow RowOf(ScopePick pick, ContentItem? item, int inFolder)
    {
        var kind = item is null ? EntryKind.None : EntryKinds.Of(item.Kind);
        return new ScopeRow(pick.IsFolder ? "folder" : EntryKinds.Icon(kind), PickName(pick))
        {
            Key = pick.Key,
            About = pick switch
            {
                { Restriction: not null } => string.Empty,
                { Name: null } => Strings.NoLongerInTheVault,
                { IsFolder: true } => UseText.FolderWith(inFolder),
                _ => EntryKinds.Label(kind),
            },
            Remove = () => _ = _owner.SaveAsync(_page.Remove(pick)),
        };
    }
}
