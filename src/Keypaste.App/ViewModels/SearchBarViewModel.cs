using Keypaste.App.Resources;
using Keypaste.Core;

namespace Keypaste.App.ViewModels;

/// <summary>Where the search bar looks, from its scope pill.</summary>
internal enum SearchScope
{
    /// <summary>The place Items shows: a kind, a folder or a smart group.</summary>
    CurrentFolder = 0,

    /// <summary>Every item of the vault in view.</summary>
    ThisVault = 1,

    /// <summary>Every unlocked vault.</summary>
    AllVaults = 2,
}

/// <summary>What a copy from the search bar copies, by the item pane's own commands.</summary>
internal enum SearchCopy
{
    Password,
    Username,
    OneTimeCode,
}

/// <summary>What kind of thing a suggestion under the search bar is.</summary>
internal enum SuggestionKind
{
    Recent,
    Item,
    Folder,
    SmartGroup,
    Tag,
    Website,
    Search,
}

/// <summary>What the search bar asks of the window it sits in: what to suggest, and what choosing does.</summary>
internal interface ISearchBarHost
{
    /// <summary>The items a query finds in a scope, matched by Core, in the list's order.</summary>
    IReadOnlyList<EntryRow> Find(string query, SearchScope scope);

    /// <summary>The folders and smart groups a scope holds, as the sidebar lists them.</summary>
    IReadOnlyList<object> Places(SearchScope scope);

    /// <summary>The tags the items of a scope carry.</summary>
    IReadOnlyList<string> Tags(SearchScope scope);

    /// <summary>The names of the fields the items of a scope hold, never their values.</summary>
    IReadOnlyList<string> FieldNames(SearchScope scope);

    /// <summary>The names the scopes give the place in view and the vault in view.</summary>
    (string Place, string Vault) ScopeNames { get; }

    /// <summary>Runs a search in the list, and says how many items it found.</summary>
    int Run(string query, SearchScope scope, IReadOnlyList<SmartCondition> filter);

    /// <summary>Opens an item, a folder or a smart group.</summary>
    void Open(object chosen);

    /// <summary>Copies an item's value through the window's clearing clipboard; whether it landed.</summary>
    Task<bool> CopyAsync(EntryRow item, SearchCopy what);

    /// <summary>Hides keypaste so the app the search shortcut was pressed in is in front again.</summary>
    void HandBackAfterSearch();

    /// <summary>The searches run in the vault in view, newest first, kept in memory only and forgotten on any lock.</summary>
    IReadOnlyList<string> RecentSearches { get; }

    /// <summary>Remembers a search that found something, for the vault in view.</summary>
    void RememberSearch(string query);

    /// <summary>Keeps the search the list shows as a smart group of the vault in view, named for what it asks, and says how it went.</summary>
    void SaveSearch();

    /// <summary>Forgets a recent search.</summary>
    void ForgetSearch(string query);
}

/// <summary>A separator between kinds of suggestion, named for a screen reader.</summary>
internal sealed record SuggestionHeading(string Title, bool IsFirst)
{
    public override string ToString() => Title;
}

/// <summary>One key and what it does, drawn as a keycap at the dropdown's foot.</summary>
internal sealed record KeyHint(string Keys, string Does);

/// <summary>One suggestion under the search bar: its icon or tile, its words with the typed part bold, and a trailing action.</summary>
internal sealed partial class SearchSuggestion : ObservableObject
{
    internal SearchSuggestion(SuggestionKind kind, string text, string typed, string detail = "", string trail = "", EntryRow? item = null, object? place = null)
    {
        Kind = kind;
        Text = text;
        Detail = detail;
        Trail = trail;
        Item = item;
        Place = place;

        var at = typed.Length == 0 ? -1 : text.IndexOf(typed, StringComparison.OrdinalIgnoreCase);
        Before = at < 0 ? text : text[..at];
        Match = at < 0 ? string.Empty : text.Substring(at, typed.Length);
        After = at < 0 ? string.Empty : text[(at + typed.Length)..];
    }

    internal SuggestionKind Kind { get; }

    /// <summary>What it says; an item's title, a folder's name, a query.</summary>
    internal string Text { get; }

    internal string Before { get; }

    /// <summary>The typed part, drawn bold.</summary>
    internal string Match { get; }

    internal string After { get; }

    /// <summary>Its second line: an item's username, what a place is; empty for a query.</summary>
    internal string Detail { get; }

    internal bool HasDetail => Detail.Length > 0;

    /// <summary>What sits at its end: an item's folder or vault.</summary>
    internal string Trail { get; }

    internal EntryRow? Item { get; }

    /// <summary>The sidebar's row a folder or smart group suggestion opens.</summary>
    internal object? Place { get; }

    internal bool HasTile => Item is not null;

    internal string Icon => Kind switch
    {
        SuggestionKind.Recent => "clock",
        SuggestionKind.Folder => "folder",
        SuggestionKind.SmartGroup => "folder-search",
        SuggestionKind.Tag => "tag",
        SuggestionKind.Website => "globe",
        _ => "search",
    };

    /// <summary>A recent search can be forgotten and an item's password copied, by a button at the row's end.</summary>
    internal bool HasAction => Kind is SuggestionKind.Recent or SuggestionKind.Item;

    internal string ActionIcon => Kind == SuggestionKind.Recent ? "x" : "key-round";

    internal string ActionLabel => Kind == SuggestionKind.Recent
        ? Strings.RemoveFromRecentSearches
        : UseText.CopyPasswordWithKeys(OperatingSystem.IsMacOS() ? "⌘↩" : "Ctrl+Enter");

    /// <summary>The one the arrows rest on, which Return chooses.</summary>
    [ObservableProperty]
    internal partial bool IsActive { get; set; }

    /// <summary>What a screen reader says of it: its words and second line, which hold no value.</summary>
    public override string ToString() => string.Join(", ", new[] { Text, Detail, Trail }.Where(part => part.Length > 0));
}

/// <summary>One kind the filter can narrow to, a chip in its panel.</summary>
internal sealed partial class FilterKindChip(string kind, string label, Action<FilterKindChip> choose) : ObservableObject
{
    /// <summary>The kind as a smart group's condition names it, or empty for any.</summary>
    internal string Kind { get; } = kind;

    internal string Label { get; } = label;

    [ObservableProperty]
    internal partial bool IsChosen { get; set; }

    [RelayCommand]
    private void Choose() => choose(this);

    public override string ToString() => Label;
}

/// <summary>One choice of the scope pill's menu.</summary>
internal sealed record SearchScopeChoice(SearchScope Scope, string Label, string Detail, bool IsChosen, IRelayCommand Command)
{
    internal string? Mark => IsChosen ? "check" : null;
}

/// <summary>
/// The title bar's search, the app's one: a scope pill, the field, a filter and a go button; a dropdown of recent
/// searches and top items while it is empty, and of mixed suggestions with the typed part bold as it is typed; Return searches,
/// filling Items' list with the results. The filter opens a panel in the dropdown's place, never beside it. The search shortcut
/// opens it handing back: a copy then hides keypaste.
/// </summary>
/// <remarks>
/// <b>Nothing here matches or copies.</b> The items come from <see cref="ISearchBarHost.Find"/>, which asks Core's
/// <see cref="Vault.Search"/>, so a query never reads a value; a copy is the item pane's own command through the window's clearing
/// clipboard. Recent searches are the host's, in memory for the vault in view and only once a search found something; none is written down.
/// </remarks>
internal sealed partial class SearchBarViewModel : ObservableObject
{
    private const int _itemsTyping = 4;
    private const int _recentSearches = 3;
    private const int _topItems = 3;
    private const int _placesTyping = 2;

    private readonly ISearchBarHost _host;
    private IReadOnlyList<SmartCondition> _filter = [];
    private bool _settingText;

    internal SearchBarViewModel(ISearchBarHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    /// <summary>What is typed, which suggests as it changes and searches on Return.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GoClears), nameof(GoIcon), nameof(GoLabel), nameof(Keys))]
    [NotifyCanExecuteChangedFor(nameof(GoCommand))]
    internal partial string Text { get; set; } = string.Empty;

    /// <summary>The search the list shows, empty while it shows a place.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching), nameof(GoClears), nameof(GoIcon), nameof(GoLabel))]
    [NotifyCanExecuteChangedFor(nameof(GoCommand))]
    internal partial string Query { get; private set; } = string.Empty;

    /// <summary>Whether the field holds the keyboard, which opens the dropdown.</summary>
    [ObservableProperty]
    internal partial bool IsFocused { get; set; }

    [ObservableProperty]
    internal partial bool IsDropdownOpen { get; private set; }

    /// <summary>Whether the filter's panel is open under the bar, in the dropdown's place.</summary>
    [ObservableProperty]
    internal partial bool IsFilterOpen { get; set; }

    /// <summary>The dropdown's rows: separators between kinds, and suggestions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNoSuggestion), nameof(NoSuggestion))]
    internal partial IReadOnlyList<object> Suggestions { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScopeLabel), nameof(ScopeName), nameof(Placeholder), nameof(ScopeChoices))]
    internal partial SearchScope Scope { get; private set; } = SearchScope.ThisVault;

    /// <summary>Whether a copy hides keypaste, as after the search shortcut from another app.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Keys))]
    internal partial bool HandsBack { get; private set; }

    /// <summary>What a screen reader is told: the suggestion Return would choose or copy, or how many items a search found.</summary>
    [ObservableProperty]
    internal partial string Announcement { get; private set; } = string.Empty;

    /// <summary>The field's tooltip: what it is and the chord that reaches it.</summary>
    public static string Tooltip => UseText.SearchWithKeys(ShellViewModel.SearchShortcut);

    /// <summary>Whether the list shows a search's results.</summary>
    internal bool IsSearching => Query.Length > 0 || _filter.Count > 0;

    /// <summary>The go button is × while the list shows the search typed, or a search with the field emptied, and → otherwise.</summary>
    internal bool GoClears => IsSearching && (Text.Trim().Length == 0 || string.Equals(Text.Trim(), Query, StringComparison.Ordinal));

    internal string GoIcon => GoClears ? "x" : "arrow-right";

    internal string GoLabel => GoClears ? Strings.ClearSearch : Strings.Search;

    internal string ScopeLabel => Label(Scope);

    /// <summary>The scope pill's name, which says what it chooses.</summary>
    internal string ScopeName => UseText.SearchScope(ScopeLabel);

    /// <summary>The field's placeholder, which names where it looks.</summary>
    internal string Placeholder => Scope switch
    {
        SearchScope.AllVaults => Strings.SearchAllVaults,
        SearchScope.CurrentFolder when _host.ScopeNames.Place.Length > 0 => UseText.SearchIn(_host.ScopeNames.Place),
        _ when _host.ScopeNames.Vault.Length > 0 => UseText.SearchIn(_host.ScopeNames.Vault),
        _ => Strings.Search,
    };

    internal IReadOnlyList<SearchScopeChoice> ScopeChoices =>
    [
        .. new[] { (SearchScope.CurrentFolder, _host.ScopeNames.Place), (SearchScope.ThisVault, _host.ScopeNames.Vault), (SearchScope.AllVaults, string.Empty) }
            .Select(choice => new SearchScopeChoice(choice.Item1, Label(choice.Item1), choice.Item2, choice.Item1 == Scope, ChooseScopeCommand)),
    ];

    /// <summary>The filter in force, as smart group conditions.</summary>
    internal IReadOnlyList<SmartCondition> Filter
    {
        get => _filter;
        set
        {
            _filter = value ?? [];
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsFiltered));
            OnPropertyChanged(nameof(IsSearching));
            OnPropertyChanged(nameof(GoClears));
            OnPropertyChanged(nameof(GoIcon));
            OnPropertyChanged(nameof(GoLabel));
            GoCommand.NotifyCanExecuteChanged();
        }
    }

    internal bool IsFiltered => _filter.Count > 0;

    internal bool ShowsNoSuggestion => Text.Trim().Length > 0 && !Suggestions.OfType<SearchSuggestion>().Any();

    internal string NoSuggestion => UseText.NoSuggestions(OperatingSystem.IsMacOS() ? "↩" : "Enter", Text.Trim());

    /// <summary>The keys the dropdown's foot names, for what the field is doing.</summary>
    internal IReadOnlyList<KeyHint> Keys =>
        HandsBack
            ? [new(OperatingSystem.IsMacOS() ? "↩" : "Enter", Strings.CopyPassword), new(ShortcutText.ShiftChord("C"), Strings.Username), new(ShortcutText.Chord("T"), Strings.OneTimeCode), new("esc", Strings.BackToTheApp)]
            : Text.Length > 0
                ? [new("↑↓", Strings.Move), new(OperatingSystem.IsMacOS() ? "↩" : "Enter", Strings.OpenItemOrSearch), new(OperatingSystem.IsMacOS() ? "⌘↩" : "Ctrl+Enter", Strings.CopyPassword), new("esc", Strings.ClearSearch)]
                : [new("↑↓", Strings.Move), new(OperatingSystem.IsMacOS() ? "↩" : "Enter", Strings.Search), new("esc", Strings.Close)];

    /// <summary>The filter's kinds, Any first.</summary>
    internal IReadOnlyList<FilterKindChip> FilterKinds => _filterKinds ??=
    [
        new FilterKindChip(string.Empty, Strings.Any, ChooseFilterKind) { IsChosen = true },
        .. SmartGroups.Kinds.Select(kind => new FilterKindChip(kind, EntryKinds.ChoiceLabel(Enum.Parse<EntryKind>(kind)), ChooseFilterKind)),
    ];

    private IReadOnlyList<FilterKindChip>? _filterKinds;

    /// <summary>The filter's choices of tag, folder and field, Any first, read as its panel opens.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> FilterTags { get; private set; } = [];

    [ObservableProperty]
    internal partial IReadOnlyList<string> FilterFolders { get; private set; } = [];

    [ObservableProperty]
    internal partial IReadOnlyList<string> FilterFields { get; private set; } = [];

    public static IReadOnlyList<string> FilterExpiries { get; } = [Strings.Any, "7", "30", "90"];

    [ObservableProperty]
    internal partial string FilterTag { get; set; } = Strings.Any;

    [ObservableProperty]
    internal partial string FilterFolder { get; set; } = Strings.Any;

    [ObservableProperty]
    internal partial string FilterExpiry { get; set; } = Strings.Any;

    [ObservableProperty]
    internal partial string FilterField { get; set; } = Strings.Any;

    /// <summary>What the website must contain, empty for any.</summary>
    [ObservableProperty]
    internal partial string FilterWebsite { get; set; } = string.Empty;

    /// <summary>The filter in force in words, as chips in the results' header.</summary>
    internal IReadOnlyList<string> FilterChips => [.. _filter.Select(Chip)];

    private static string Chip(SmartCondition condition) => condition.Rule switch
    {
        SmartRule.KindIs => EntryKinds.ChoiceLabel(Enum.Parse<EntryKind>(condition.Value)),
        SmartRule.TagIs => "#" + condition.Value,
        SmartRule.FolderIs => UseText.InFolder(VaultFolders.NameOf(condition.Value)),
        SmartRule.ExpiresWithin => UseText.ExpiresWithinDays(condition.Value),
        SmartRule.HasField => UseText.HasField(condition.Value),
        SmartRule.WebsiteContains => UseText.WebsiteContains(condition.Value),
        _ => condition.Value,
    };

    /// <summary>The filter's panel opens in the dropdown's place, its choices read from the scope and what is in force shown.</summary>
    partial void OnIsFilterOpenChanged(bool value)
    {
        if (value)
        {
            IsDropdownOpen = false;
            OpenFilter();
        }
    }

    /// <summary>The filter's choices read from the scope, and what is in force shown.</summary>
    internal void OpenFilter()
    {
        IReadOnlyList<string> Any(IEnumerable<string> names) => [Strings.Any, .. names.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];
        string Chosen(SmartRule rule) => _filter.FirstOrDefault(condition => condition.Rule == rule)?.Value ?? Strings.Any;

        FilterTags = Any(_host.Tags(Scope));
        FilterFolders = Any(_host.Places(Scope).OfType<FolderRow>().Select(folder => folder.GroupPath));
        FilterFields = Any(_host.FieldNames(Scope));
        FilterTag = Chosen(SmartRule.TagIs);
        FilterFolder = Chosen(SmartRule.FolderIs);
        FilterExpiry = Chosen(SmartRule.ExpiresWithin);
        FilterField = Chosen(SmartRule.HasField);
        FilterWebsite = _filter.FirstOrDefault(condition => condition.Rule == SmartRule.WebsiteContains)?.Value ?? string.Empty;
        var kind = Chosen(SmartRule.KindIs);

        foreach (var chip in FilterKinds)
        {
            chip.IsChosen = string.Equals(chip.Kind, kind, StringComparison.Ordinal) || (chip.Kind.Length == 0 && kind == Strings.Any);
        }
    }

    private void ChooseFilterKind(FilterKindChip chosen)
    {
        foreach (var chip in FilterKinds)
        {
            chip.IsChosen = ReferenceEquals(chip, chosen);
        }
    }

    /// <summary>The filter's Search: what its panel holds narrows the search, which runs, and the panel closes.</summary>
    [RelayCommand]
    private void ApplyFilter()
    {
        Filter = PanelConditions();
        OnPropertyChanged(nameof(FilterChips));
        IsFilterOpen = false;
        Run(Text);
    }

    /// <summary>The filter's Save search: what its panel holds and anything typed run as a search, kept as a smart group.</summary>
    [RelayCommand]
    private void SaveFilter()
    {
        ApplyFilter();
        _host.SaveSearch();
    }

    /// <summary>What the panel's rows hold, as smart group conditions.</summary>
    private List<SmartCondition> PanelConditions()
    {
        List<SmartCondition> conditions = [];

        if (FilterKinds.FirstOrDefault(chip => chip.IsChosen && chip.Kind.Length > 0) is { } kind)
        {
            conditions.Add(new(SmartRule.KindIs, kind.Kind));
        }

        foreach (var (rule, value) in new[] { (SmartRule.TagIs, FilterTag), (SmartRule.FolderIs, FilterFolder), (SmartRule.ExpiresWithin, FilterExpiry), (SmartRule.HasField, FilterField) })
        {
            if (value is { Length: > 0 } chosen && chosen != Strings.Any)
            {
                conditions.Add(new(rule, chosen));
            }
        }

        if (FilterWebsite.Trim() is { Length: > 0 } website)
        {
            conditions.Add(new(SmartRule.WebsiteContains, website));
        }

        return conditions;
    }

    /// <summary>The filter's Clear: nothing narrows the search any more.</summary>
    [RelayCommand]
    private void ClearFilter()
    {
        Filter = [];
        OnPropertyChanged(nameof(FilterChips));
        OpenFilter();

        if (IsSearching || Text.Trim().Length > 0)
        {
            Run(Text);
        }
        else
        {
            _host.Run(string.Empty, Scope, []);
        }
    }

    private SearchSuggestion? Active => Suggestions.OfType<SearchSuggestion>().FirstOrDefault(row => row.IsActive);

    private static string Label(SearchScope scope) => scope switch
    {
        SearchScope.CurrentFolder => Strings.CurrentFolder,
        SearchScope.AllVaults => Strings.AllVaults,
        _ => Strings.ThisVault,
    };

    /// <summary>The search shortcut, or Find: the field holds the keyboard, empty, its dropdown open; handing back after a copy when asked.</summary>
    internal void Start(bool handsBack)
    {
        HandsBack = handsBack;
        SetText(Query);
        Refresh();
    }

    /// <summary>The list's search changed outside the bar, so the bar says it.</summary>
    internal void Show(string query)
    {
        Query = query.Trim();
        SetText(Query);
    }

    /// <summary>The names the scopes give changed, as the place or vault in view did.</summary>
    internal void NamesChanged()
    {
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(ScopeChoices));
    }

    partial void OnTextChanged(string value)
    {
        if (!_settingText)
        {
            Refresh();
        }
    }

    partial void OnIsFocusedChanged(bool value)
    {
        if (value)
        {
            IsFilterOpen = false;
            Refresh();
        }
        else
        {
            // A click elsewhere ends what the search shortcut began, without a copy.
            IsDropdownOpen = false;
            HandsBack = false;
        }
    }

    private void SetText(string text)
    {
        _settingText = true;
        Text = text;
        _settingText = false;
    }

    /// <summary>Rebuilds the dropdown for what is typed, and opens it while the field has the keyboard.</summary>
    private void Refresh()
    {
        var typed = Text.Trim();
        List<object> rows = [];
        List<SearchSuggestion> group = [];

        void Close(string title)
        {
            if (group.Count > 0)
            {
                rows.Add(new SuggestionHeading(title, rows.Count == 0));
                rows.AddRange(group);
                group = [];
            }
        }

        var recent = _host.RecentSearches;

        if (typed.Length == 0)
        {
            group.AddRange(recent.Take(_recentSearches).Select(query => new SearchSuggestion(SuggestionKind.Recent, query, string.Empty)));
            Close(Strings.RecentSearches);
            group.AddRange(TopItems().Select(item => ItemSuggestion(item, string.Empty)));
            Close(Strings.TopItems);
        }
        else
        {
            var bare = SearchQuery.TagOf(typed) is { } tagged ? tagged : typed;
            group.AddRange(Ranked(_host.Find(typed, Scope), bare).Take(_itemsTyping).Select(item => ItemSuggestion(item, bare)));
            Close(Strings.Items);

            foreach (var place in _host.Places(Scope))
            {
                if (place is FolderRow folder && folder.Name.Contains(typed, StringComparison.OrdinalIgnoreCase) && group.Count(row => row.Kind == SuggestionKind.Folder) < _placesTyping)
                {
                    group.Add(new SearchSuggestion(SuggestionKind.Folder, folder.Name, typed, UseText.FolderWithCount(folder.Count), place: folder));
                }
                else if (place is SmartGroupRow smart && smart.Title.Contains(typed, StringComparison.OrdinalIgnoreCase) && group.Count(row => row.Kind == SuggestionKind.SmartGroup) < _placesTyping)
                {
                    group.Add(new SearchSuggestion(SuggestionKind.SmartGroup, smart.Title, typed, Strings.SmartGroup, place: smart));
                }
            }

            foreach (var tag in _host.Tags(Scope).Where(tag => tag.StartsWith(bare, StringComparison.OrdinalIgnoreCase)).Take(_placesTyping))
            {
                group.Add(new SearchSuggestion(SuggestionKind.Tag, SearchQuery.TagPrefix + tag, typed, Strings.Tag));
            }

            Close(Strings.FoldersSmartGroupsAndTags);

            foreach (var site in _host.Find(typed, Scope).Where(item => item.DisplayUrl.Contains(typed, StringComparison.OrdinalIgnoreCase)).Select(item => item.Site).Where(site => site.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(_placesTyping))
            {
                group.Add(new SearchSuggestion(SuggestionKind.Website, site, typed, Strings.Website));
            }

            Close(Strings.Websites);
            group.AddRange(recent.Where(query => query.Contains(typed, StringComparison.OrdinalIgnoreCase) && !string.Equals(query, typed, StringComparison.OrdinalIgnoreCase)).Take(3).Select(query => new SearchSuggestion(SuggestionKind.Search, query, typed)));
            Close(Strings.SearchSuggestions);
        }

        Suggestions = rows;

        // Handing back, the first item is chosen, so Return copies at once; otherwise nothing is until ↓, so Return searches what is typed.
        if (HandsBack && rows.OfType<SearchSuggestion>().FirstOrDefault(row => row.Kind == SuggestionKind.Item) is { } first)
        {
            first.IsActive = true;
            Announcement = first.ToString();
        }

        IsDropdownOpen = IsFocused && !IsFilterOpen;
        OnPropertyChanged(nameof(ShowsNoSuggestion));
        OnPropertyChanged(nameof(NoSuggestion));
    }

    private SearchSuggestion ItemSuggestion(EntryRow item, string typed) =>
        new(SuggestionKind.Item, item.DisplayName, typed, item.DisplayUsername, Scope == SearchScope.AllVaults && item.VaultName.Length > 0 ? item.VaultName : FolderOf(item), item);

    private static string FolderOf(EntryRow item) => VaultFolders.IsFolder(item.GroupPath) ? VaultFolders.NameOf(item.GroupPath) : string.Empty;

    /// <summary>Top items, while nothing is typed: those the person copied from last, then favorites; an item neither used nor a favorite is none.</summary>
    private IEnumerable<EntryRow> TopItems() =>
        _host.Find(string.Empty, Scope)
            .Where(item => item.CopiedTicks is not null || item.IsFavorite)
            .OrderByDescending(item => item.CopiedTicks ?? long.MinValue)
            .ThenByDescending(item => item.CopyCount)
            .ThenByDescending(item => item.IsFavorite)
            .Take(_topItems);

    /// <summary>A title starting with the typed text first, then one holding it, then the rest; each by the person's last copy from it.</summary>
    internal static IEnumerable<EntryRow> Ranked(IEnumerable<EntryRow> items, string typed) =>
        items.OrderBy(item => item.DisplayTitle.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0 : item.DisplayTitle.Contains(typed, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenByDescending(item => item.CopiedTicks ?? long.MinValue)
            .ThenByDescending(item => item.CopyCount);

    /// <summary>↓ or ↑: the next or previous suggestion, round from the last to the first.</summary>
    internal void MoveActive(int by)
    {
        List<SearchSuggestion> rows = [.. Suggestions.OfType<SearchSuggestion>()];

        if (rows.Count == 0)
        {
            return;
        }

        IsDropdownOpen = true;
        var at = rows.FindIndex(row => row.IsActive);
        var next = at < 0 ? (by > 0 ? 0 : rows.Count - 1) : ((at + by) % rows.Count + rows.Count) % rows.Count;

        foreach (var row in rows)
        {
            row.IsActive = false;
        }

        rows[next].IsActive = true;
        Announcement = rows[next].ToString();
    }

    /// <summary>Return: opens the item, folder or smart group chosen, searches for anything else, or with ⌘ copies an item's password; handing back, copies the chosen item's password.</summary>
    internal async Task ReturnAsync(bool command)
    {
        var active = IsDropdownOpen ? Active : null;

        if (HandsBack || command)
        {
            if ((active ?? Suggestions.OfType<SearchSuggestion>().FirstOrDefault(row => row.Kind == SuggestionKind.Item)) is { Item: { } item })
            {
                await CopyAsync(item, SearchCopy.Password).ConfigureAwait(true);
                return;
            }

            if (command)
            {
                return;
            }
        }

        if (active is not null)
        {
            Choose(active);
        }
        else if (Text.Trim().Length > 0 || IsFiltered)
        {
            Run(Text);
        }
    }

    /// <summary>⇧⌘C or ⌘T while handing back: the chosen item's username or one-time code.</summary>
    internal async Task<bool> CopyChosenAsync(SearchCopy what)
    {
        if (!HandsBack || (Active ?? Suggestions.OfType<SearchSuggestion>().FirstOrDefault(row => row.Kind == SuggestionKind.Item)) is not { Item: { } item })
        {
            return false;
        }

        await CopyAsync(item, what).ConfigureAwait(true);
        return true;
    }

    /// <summary>Escape: hands back while the shortcut began it; otherwise puts back the search the list shows, then clears it, and false once there is nothing left, so the field is left.</summary>
    internal bool Escape()
    {
        if (HandsBack)
        {
            HandsBack = false;
            IsDropdownOpen = false;
            _host.HandBackAfterSearch();
            return true;
        }

        if (!string.Equals(Text.Trim(), Query, StringComparison.Ordinal))
        {
            Text = Query;
            return true;
        }

        if (IsSearching)
        {
            Clear();
            return true;
        }

        IsDropdownOpen = false;
        return false;
    }

    /// <summary>A suggestion pressed or chosen by Return.</summary>
    [RelayCommand]
    private void Choose(SearchSuggestion suggestion)
    {
        switch (suggestion.Kind)
        {
            case SuggestionKind.Item when HandsBack:
                _ = CopyAsync(suggestion.Item!, SearchCopy.Password);
                break;
            case SuggestionKind.Item:
                IsDropdownOpen = false;
                _host.Open(suggestion.Item!);
                break;
            case SuggestionKind.Folder or SuggestionKind.SmartGroup:
                IsDropdownOpen = false;
                SetText(string.Empty);
                Query = string.Empty;
                _host.Open(suggestion.Place!);
                break;
            default:
                Run(suggestion.Text);
                break;
        }
    }

    /// <summary>A row's end button: forgets a recent search, or copies an item's password.</summary>
    [RelayCommand]
    private void Act(SearchSuggestion suggestion)
    {
        if (suggestion.Kind == SuggestionKind.Recent)
        {
            _host.ForgetSearch(suggestion.Text);
            Refresh();
        }
        else if (suggestion.Item is { } item)
        {
            _ = CopyAsync(item, SearchCopy.Password);
        }
    }

    /// <summary>The go button is off while there is nothing to search and nothing to clear.</summary>
    private bool CanGo() => GoClears || Text.Trim().Length > 0 || IsFiltered;

    /// <summary>The go button: searches what is typed, or once it has run, clears it.</summary>
    [RelayCommand(CanExecute = nameof(CanGo))]
    private void Go()
    {
        if (GoClears)
        {
            Clear();
        }
        else if (Text.Trim().Length > 0 || IsFiltered)
        {
            Run(Text);
        }
    }

    [RelayCommand]
    private void ChooseScope(SearchScope scope)
    {
        if (scope == Scope)
        {
            return;
        }

        Scope = scope;

        // A search under way looks again where it now points.
        if (IsSearching)
        {
            Run(Query);
        }
        else
        {
            Refresh();
        }
    }

    /// <summary>Searches the list, and keeps the search among recent ones when it found something.</summary>
    internal void Run(string text)
    {
        var query = text.Trim();
        IsDropdownOpen = false;
        HandsBack = false;
        SetText(query);
        Query = query;

        var found = _host.Run(query, Scope, _filter);
        Announcement = UseText.Results(found);

        if (found > 0 && query.Length > 0)
        {
            _host.RememberSearch(query);
        }
    }

    /// <summary>× or Escape: the list shows its place again, the filter gone.</summary>
    internal void Clear()
    {
        Filter = [];
        OnPropertyChanged(nameof(FilterChips));
        SetText(string.Empty);
        Query = string.Empty;
        _host.Run(string.Empty, Scope, []);
        Refresh();
    }

    private async Task CopyAsync(EntryRow item, SearchCopy what)
    {
        var handsBack = HandsBack;

        if (await _host.CopyAsync(item, what).ConfigureAwait(true) && handsBack)
        {
            HandsBack = false;
            IsDropdownOpen = false;
            SetText(Query);
            _host.HandBackAfterSearch();
        }
    }
}
