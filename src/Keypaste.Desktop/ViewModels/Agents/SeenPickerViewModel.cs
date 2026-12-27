using System.Collections.ObjectModel;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What an agent can see, chosen in one of three ways: every item, projects, or places and items ticked one by one. It holds names, never values.</summary>
internal sealed partial class SeenPickerViewModel : ObservableObject
{
    private readonly VaultHoldings _holds;
    private readonly HashSet<string> _projects;
    private readonly HashSet<string> _folders;
    private readonly HashSet<string> _items;
    private readonly Dictionary<string, SeenRow> _itemRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly ChoiceTile _allTile;
    private readonly ChoiceTile _projectsTile;
    private readonly ChoiceTile _pickedTile;
    private bool _allProjects;
    private bool _everything;

    /// <param name="holds">What the vault holds.</param>
    /// <param name="start">What is chosen at first.</param>
    internal SeenPickerViewModel(VaultHoldings holds, SeenChoice start)
    {
        _holds = holds;
        _projects = new(start.Projects, StringComparer.OrdinalIgnoreCase);
        _folders = new(start.Folders, StringComparer.OrdinalIgnoreCase);
        _items = new(start.Items, StringComparer.OrdinalIgnoreCase);
        _allProjects = start.AllProjects;

        _allTile = new("layers", Strings.AllItems, () => Take(SeenKind.All)) { Small = Number(holds.Items.Count) };
        _projectsTile = new("box", Strings.Projects, () => Take(SeenKind.Projects));
        _pickedTile = new("square-check", Strings.YouPick, () => Take(SeenKind.Picked));
        Tiles = [_allTile, _projectsTile, _pickedTile];

        ProjectRows = [EveryProject(isAlone: true), .. holds.Projects.Select(project => Project(project, isInside: true))];
        Places =
        [
            new SeenRow(ShownName.Of(holds.Name), null),
            new SeenRow(Strings.AllItems, ToggleEverything) { Icon = "layers", Count = Number(holds.Items.Count), Lists = () => holds.Items, Holds = () => _everything },
            .. holds.Projects.Count == 0 ? [] : (IEnumerable<SeenRow>)[new SeenRow(Strings.Projects, null), EveryProject(isAlone: false), .. holds.Projects.Select(project => Project(project, isInside: false))],
            .. holds.Folders.Count == 0 ? [] : (IEnumerable<SeenRow>)[new SeenRow(Strings.Folders, null), NoFolder(), .. holds.Folders.Select(Folder)],
        ];
        Place = Places[1];
        Kind = start.Kind;
        TileOf(start.Kind).IsTaken = true;
        Update();
        List();
    }

    /// <summary>The three ways.</summary>
    internal IReadOnlyList<ChoiceTile> Tiles { get; }

    /// <summary>The way taken.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsProjects), nameof(ShowsPicker), nameof(Choice))]
    internal partial SeenKind Kind { get; private set; }

    /// <summary>Whether the projects show under the tiles.</summary>
    internal bool ShowsProjects => Kind == SeenKind.Projects;

    /// <summary>Whether places and items show under the tiles.</summary>
    internal bool ShowsPicker => Kind == SeenKind.Picked;

    /// <summary>All projects, then each, without a count of their items.</summary>
    internal IReadOnlyList<SeenRow> ProjectRows { get; }

    /// <summary>The vault's places, as the sidebar lists them.</summary>
    internal IReadOnlyList<SeenRow> Places { get; }

    /// <summary>The place whose items are listed.</summary>
    [ObservableProperty]
    internal partial SeenRow? Place { get; set; }

    /// <summary>The items of that place, or those found in it.</summary>
    internal ObservableCollection<SeenRow> Items { get; } = [];

    /// <summary>Whether the search found nothing.</summary>
    internal bool FindsNothing => Items.Count == 0;

    /// <summary>What is searched for.</summary>
    [ObservableProperty]
    internal partial string Find { get; set; } = string.Empty;

    /// <summary>What the empty search box says.</summary>
    internal string FindWords => UseText.SearchItems(_holds.Items.Count);

    /// <summary>What is chosen.</summary>
    internal SeenChoice Choice => Kind switch
    {
        SeenKind.All => SeenChoice.Everything,
        SeenKind.Projects => SeenChoice.EveryProject with { AllProjects = _allProjects, Projects = _allProjects ? SeenChoice.EveryProject.Projects : Copy(_projects) },
        _ when _everything => SeenChoice.Everything,
        _ => new SeenChoice(SeenKind.Picked, _allProjects, _allProjects ? SeenChoice.EveryProject.Projects : Copy(_projects), Copy(_folders), Copy(_items)),
    };

    partial void OnPlaceChanged(SeenRow? value)
    {
        if (value is not null)
        {
            List();
        }
    }

    partial void OnFindChanged(string value) => List();

    private static HashSet<string> Copy(HashSet<string> ids) => new(ids, StringComparer.OrdinalIgnoreCase);

    private static string Number(int count) => count.ToString("N0", CultureInfo.CurrentCulture);

    private ChoiceTile TileOf(SeenKind kind) => kind switch
    {
        SeenKind.All => _allTile,
        SeenKind.Projects => _projectsTile,
        _ => _pickedTile,
    };

    private void Take(SeenKind kind)
    {
        Kind = kind;

        foreach (var tile in Tiles)
        {
            tile.IsTaken = tile == TileOf(kind);
        }

        Update();
    }

    private SeenRow EveryProject(bool isAlone) => new(Strings.AllProjects, ToggleAllProjects)
    {
        Icon = "box",
        Count = isAlone ? string.Empty : Number(_holds.Items.Count(item => item.Projects.Count > 0)),
        Lists = () => _holds.Items.Where(item => item.Projects.Count > 0),
        Holds = () => _allProjects,
    };

    private SeenRow Project(HeldPlace project, bool isInside) => new(ShownName.Of(project.Name, AgentPageViewModel.LongestName), () => Flip(_projects, project.Id))
    {
        Icon = "box",
        IsName = true,
        IsInside = isInside,
        Count = isInside ? string.Empty : Number(_holds.Items.Count(item => IsIn(item.Projects, project.Id))),
        Lists = () => _holds.Items.Where(item => IsIn(item.Projects, project.Id)),
        Holds = () => _projects.Contains(project.Id),
        IsCovered = () => _allProjects,
    };

    private SeenRow Folder(HeldPlace folder) => new(ShownName.Of(folder.Name, AgentPageViewModel.LongestName), () => Flip(_folders, folder.Id))
    {
        Icon = "folder",
        Count = Number(_holds.Items.Count(item => IsIn(item.Folders, folder.Id))),
        Lists = () => _holds.Items.Where(item => IsIn(item.Folders, folder.Id)),
        Holds = () => _folders.Contains(folder.Id),
        IsCovered = () => folder.Around.Any(_folders.Contains),
    };

    // The items in no folder have no place a setting could name, so its tick is theirs.
    private SeenRow NoFolder()
    {
        IEnumerable<HeldItem> loose = _holds.Items.Where(item => item is { Folders.Count: 0, Projects.Count: 0 });
        return new SeenRow(Strings.NoFolder, () => FlipAll(loose)) { Count = Number(loose.Count()), Lists = () => loose, Holds = () => loose.Any() && loose.All(Sees) };
    }

    private SeenRow Item(HeldItem item)
    {
        if (!_itemRows.TryGetValue(item.Id, out var row))
        {
            row = new SeenRow(ShownName.Of(item.Title, AgentPageViewModel.LongestName), () => Flip(_items, item.Id))
            {
                Icon = item.Icon,
                IsName = item.IsName,
                Holds = () => _items.Contains(item.Id),
                IsCovered = () => IsCovered(item),
            };
            _itemRows.Add(item.Id, row);
        }

        return row;
    }

    private bool IsCovered(HeldItem item) =>
        _everything || (_allProjects && item.Projects.Count > 0) || item.Projects.Any(_projects.Contains) || item.Folders.Any(_folders.Contains);

    private bool Sees(HeldItem item) => IsCovered(item) || _items.Contains(item.Id);

    private static bool IsIn(IReadOnlyList<string> places, string id) => places.Contains(id, StringComparer.OrdinalIgnoreCase);

    private void ToggleEverything()
    {
        _everything = !_everything;
        Update();
    }

    private void ToggleAllProjects()
    {
        _allProjects = !_allProjects;
        _projects.Clear();

        // Under the Projects tile a person opens All projects to leave one out, so the rest stay ticked.
        if (!_allProjects && Kind == SeenKind.Projects)
        {
            _projects.UnionWith(_holds.Projects.Select(project => project.Id));
        }

        Update();
    }

    private void Flip(HashSet<string> ticked, string id)
    {
        if (!ticked.Remove(id))
        {
            ticked.Add(id);
        }

        Update();
    }

    private void FlipAll(IEnumerable<HeldItem> items)
    {
        List<string> ids = [.. items.Select(item => item.Id)];

        if (ids.TrueForAll(_items.Contains))
        {
            _items.ExceptWith(ids);
        }
        else
        {
            _items.UnionWith(ids);
        }

        Update();
    }

    private void Update()
    {
        var seen = _holds.Items.Count(Sees);

        // Under the Projects tile each project's own box shows what is ticked, so All projects says only whether it is.
        foreach (var row in ProjectRows)
        {
            row.Refresh(_everything, false);
        }

        foreach (var row in Places.Where(row => !row.IsHeading))
        {
            row.Refresh(_everything && row != Places[1], row.Lists!().Any(Sees));
        }

        foreach (var row in _itemRows.Values)
        {
            row.Refresh(_everything, false);
        }

        _projectsTile.Small = _allProjects ? Strings.AllLabel : UseText.SomeOf(_holds.Projects.Count(project => _projects.Contains(project.Id)), _holds.Projects.Count);
        _pickedTile.Small = Kind == SeenKind.Picked ? Number(seen) : Strings.AnyItem;
        OnPropertyChanged(nameof(Choice));
    }

    private void List()
    {
        var words = Find.Trim();
        Items.Clear();

        foreach (var item in Place?.Lists?.Invoke() ?? [])
        {
            var row = Item(item);
            var at = words.Length == 0 ? 0 : row.Name.IndexOf(words, StringComparison.CurrentCultureIgnoreCase);

            if (at >= 0)
            {
                row.Found = words.Length == 0 ? [] : [new TextSpan(at, Math.Min(words.Length, row.Name.Length - at))];
                row.Refresh(_everything, false);
                Items.Add(row);
            }
        }

        OnPropertyChanged(nameof(FindsNothing));
    }
}
