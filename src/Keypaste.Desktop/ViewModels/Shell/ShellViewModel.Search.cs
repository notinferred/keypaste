using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Vaults;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>The title bar's search: what it suggests, where it searches, what Save search keeps, and the copy the search shortcut hands back after.</summary>
internal sealed partial class ShellViewModel : ISearchBarHost
{
    private SearchBarViewModel? _searchBar;
    private EntriesViewModel? _finder;

    // An edit or a merge since the finder read its vaults, which it reads again only when the search next asks.
    private bool _finderIsStale;
    private SearchScope _finderScope;
    private IReadOnlyList<AppVaultSession> _finderVaults = [];
    private (ItemPlace, string?, string?) _finderPlace;

    /// <summary>The title bar's search, the app's one.</summary>
    internal SearchBarViewModel SearchBar => _searchBar ??= NewSearchBar();

    private SearchBarViewModel NewSearchBar()
    {
        var bar = new SearchBarViewModel(this);
        bar.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SearchBarViewModel.Scope))
            {
                bar.Placeholder = SearchPlaceholder;
                OnPropertyChanged(nameof(SearchPlaceholder));

                if (_allAccounts && Content is EntriesViewModel entries)
                {
                    entries.Scope = bar.Scope;
                }
            }
        };
        return bar;
    }

    /// <summary>Hides keypaste so the app the search shortcut was pressed in is in front again; the app's.</summary>
    internal Action? HandBackFromSearch { get; init; }

    /// <summary>Whether the search's menu offers Save this search: All items shows a search's results.</summary>
    internal bool ShowsSaveSearch => Content is EntriesViewModel && SearchBar.IsSearching;

    /// <summary>How many searches the bar offers again for a vault.</summary>
    private const int _recentSearchCount = 5;

    // Each vault's recent searches, in memory only: item names never reach a file, and any lock forgets them all.
    private readonly Dictionary<AppVaultSession, List<string>> _recentSearches = [];

    /// <summary>The searches run in the vault in view, newest first, kept in memory until any lock.</summary>
    public IReadOnlyList<string> RecentSearches =>
        !_itemsVault.IsLocked && _recentSearches.TryGetValue(_itemsVault.Session, out var recent) ? recent : [];

    /// <summary>Whether any vault's recent searches are held in memory.</summary>
    internal bool HoldsRecentSearches => _recentSearches.Values.Any(recent => recent.Count > 0);

    /// <summary>The vaults whose items the search's dropdown holds in memory.</summary>
    internal IReadOnlyList<AppVaultSession> VaultsHeldForSearch => _finder?.Vaults ?? [];

    void ISearchBarHost.RememberSearch(string query)
    {
        if (_itemsVault.IsLocked)
        {
            return;
        }

        var recent = _recentSearches.TryGetValue(_itemsVault.Session, out var kept) ? kept : _recentSearches[_itemsVault.Session] = [];
        recent.RemoveAll(earlier => string.Equals(earlier, query, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, query);

        if (recent.Count > _recentSearchCount)
        {
            recent.RemoveRange(_recentSearchCount, recent.Count - _recentSearchCount);
        }
    }

    void ISearchBarHost.ForgetSearch(string query)
    {
        if (_recentSearches.TryGetValue(_itemsVault.Session, out var recent))
        {
            recent.RemoveAll(earlier => string.Equals(earlier, query, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void OnSearchVaultLocked(object? sender, VaultLockReason reason)
    {
        _recentSearches.Clear();
        // A single vault has no change of the vault list to refresh the filter.
        Post(() => _searchBar?.ReadFilterChoicesAgain());
    }

    /// <summary>Why Save search cannot keep exactly what the list shows, or null: a smart group belongs to one vault, so a search of every vault cannot be one, and a vault that can't be changed takes none.</summary>
    internal string? SaveSearchProblem => SearchBar.Scope == SearchScope.AllVaults ? Strings.CannotSaveEveryVaultsSearch : _itemsVault.Session.Changes.ReadOnlyNote;

    string ISearchBarHost.ScopeDetail(SearchScope scope) =>
        scope == SearchScope.AllVaults ? UseText.VaultsOpen(UnlockedSections.Count) : UseText.Items(CountIn(scope));

    /// <summary>How many items the folder in view holds with the folders inside it, which a search of it takes in, or its saved search, or how many a search can find in the vault in view or in every open one.</summary>
    private int CountIn(SearchScope scope) => scope switch
    {
        SearchScope.ThisFolder => _place switch
        {
            ItemPlace.Folder => _itemsVault.Folders.Where(folder => VaultFolders.Holds(_folder ?? string.Empty, folder.GroupPath, StringComparison.Ordinal)).Sum(folder => folder.Count),
            ItemPlace.Smart => _itemsVault.SmartGroups.Where(smart => string.Equals(smart.Group.Id, _smartGroup?.Id, StringComparison.Ordinal)).Sum(smart => smart.Count),
            _ => 0,
        },
        SearchScope.AllVaults => UnlockedSections.Sum(vault => vault.SearchableCount),
        _ => _itemsVault.SearchableCount,
    };

    bool ISearchBarHost.FolderInView => !_allAccounts && _place is ItemPlace.Folder or ItemPlace.Smart;

    bool ISearchBarHost.SeveralVaultsUnlocked => UnlockedSections.Count > 1;

    ItemPlace? ISearchBarHost.SpanningPlace => _allAccounts ? _place : null;

    bool ISearchBarHost.OnlyOtherVaultsOpen => _itemsVault.IsLocked && UnlockedSections.Count > 0;

    private string PlaceName() => _place switch
    {
        ItemPlace.Folder => VaultFolders.NameOf(_folder ?? string.Empty),
        ItemPlace.Smart => EntryNameSanitizer.Sanitize(_smartGroup?.Name ?? string.Empty).Text,
        _ => ItemPlaces.Title(_place),
    };

    /// <summary>The vaults a scope searches: every unlocked one, or the one in view.</summary>
    private IReadOnlyList<VaultSection> VaultsIn(SearchScope scope) =>
        scope == SearchScope.AllVaults ? UnlockedSections : _itemsVault.IsLocked ? [] : [_itemsVault];

    IReadOnlyList<EntryRow> ISearchBarHost.Find(string query, SearchScope scope)
    {
        if (Finder(scope) is not { } finder)
        {
            return [];
        }

        finder.Search = query;
        return finder.Rows;
    }

    IReadOnlyList<object> ISearchBarHost.Places(SearchScope scope)
    {
        var vaults = VaultsIn(scope);
        return
        [
            .. vaults.SelectMany(vault => vault.Folders.Select(folder => (object)new FolderRow(vault, folder.GroupPath, folder.Name, folder.Count))),
            .. SavedSearchRows(vaults),
        ];
    }

    /// <summary>The saved searches of <paramref name="vaults"/>, each with how many items meet it, as the search field's menu lists them.</summary>
    internal static IReadOnlyList<SmartGroupRow> SavedSearchRows(IReadOnlyList<VaultSection> vaults) =>
        [.. vaults.SelectMany(vault => vault.SmartGroups.Select(smart => new SmartGroupRow(vault, smart.Group, smart.Count, vaults.Count > 1)))];

    /// <summary>The saved searches of the vault in view, which the search field's menu lists while it holds the keyboard.</summary>
    internal IReadOnlyList<SmartGroupRow> SavedSearches => _itemsVault.IsLocked ? [] : SavedSearchRows([_itemsVault]);

    IReadOnlyList<(ProjectRow Project, IReadOnlyList<string> Environments)> ISearchBarHost.Projects(SearchScope scope) =>
    [
        .. VaultsIn(scope).SelectMany(vault => (vault.Projects ?? []).Select(project => (new ProjectRow(vault, project.Name), (IReadOnlyList<string>)[.. project.Environments.Select(environment => environment.Name)]))),
    ];

    IReadOnlyList<(string Tag, int Count)> ISearchBarHost.Tags(SearchScope scope) =>
    [
        .. VaultsIn(scope)
            .SelectMany(vault => vault.Session.Read(open => open.ReadTags(), []).Where(item => !ReservedGroups.IsReserved(item.Name.GroupPath)))
            .SelectMany(item => item.Tags.Distinct(StringComparer.OrdinalIgnoreCase))
            .Where(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.None)
            .GroupBy(tag => tag, StringComparer.OrdinalIgnoreCase)
            .Select(tagged => (tagged.Key, tagged.Count())),
    ];

    IReadOnlyList<string> ISearchBarHost.FieldNames(SearchScope scope) =>
        [.. VaultsIn(scope).SelectMany(vault => vault.Session.Read(open => SmartGroups.ItemsOf(open), []).SelectMany(item => item.Fields)).Where(name => !FieldNameRules.IsStandard(name)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Items' list over a scope's vaults for the dropdown, kept while the scope and the unlocked vaults stay: it matches as Items does,
    /// through Core, and its pane's commands are what a copy from the search runs.
    /// </summary>
    private EntriesViewModel? Finder(SearchScope scope)
    {
        var vaults = VaultsIn(scope);
        var place = (_place, _folder, _smartGroup?.Id);

        if (_finder is not null && _finderScope == scope && _finderPlace == place && _finderVaults.SequenceEqual(vaults.Select(vault => vault.Session)))
        {
            if (_finderIsStale)
            {
                _finderIsStale = false;
                _finder.Reload();
            }

            return _finder;
        }

        _finder?.Dispose();
        _finder = null;
        _finderIsStale = false;
        _finderScope = scope;
        _finderPlace = place;
        _finderVaults = [.. vaults.Select(vault => vault.Session)];

        if (vaults.Count == 0)
        {
            return null;
        }

        var home = vaults[0];
        IReadOnlyList<AppVaultSession> others = [.. vaults.Skip(1).Select(vault => vault.Session)];
        // The activity source reads the vault this window opened, so only that vault's rows carry their last use, as on Items.
        _finder = new EntriesViewModel(home.Session, Clipboard, ReferenceEquals(home.Session, _session) ? EntryActivity : null, post: _post, table: Tables.Items, alsoListed: others, titleOf: session => SectionOf(session).Title, namesVault: scope == SearchScope.AllVaults && _itemsVault.IsLocked)
        {
            VaultTitle = home.Title,
            FindsVariables = true,
            Place = scope == SearchScope.ThisFolder ? _place : ItemPlace.All,
            Folder = scope == SearchScope.ThisFolder ? _folder : null,
            SmartGroup = scope == SearchScope.ThisFolder ? _smartGroup : null,
        };

        return _finder;
    }

    void ISearchBarHost.BeforeSearch(Action change) => Leave(change, () => SearchBar.Show(Search));

    int ISearchBarHost.Run(string query, SearchScope scope)
    {
        var searching = query.Length > 0;

        if ((Content is EntriesViewModel shown && !shown.Vaults.ToHashSet().SetEquals([VaultForItems.Session, .. OthersListed(VaultForItems)]))
            || (_current.Kind == DestinationKind.Entries && ShowsLockedForm != Content is LockedVaultViewModel))
        {
            // The list holds the vaults it was built over, so a search of others, or of one that opened since, builds it again, and clearing
            // one over a locked vault in view brings that vault's form back.
            _search = query;
            Show(_current);
            OnPropertyChanged(nameof(Search));
        }
        else
        {
            if (Content is EntriesViewModel entries)
            {
                entries.Scope = scope;
            }

            Search = query;
        }

        OnPropertyChanged(nameof(ShowsSaveSearch));

        // A search shows its first result, so the item pane is never blank beside results.
        if (searching)
        {
            EntriesInView?.ChooseFirstMatch();
        }

        return EntriesInView?.Rows.Count ?? 0;
    }

    void ISearchBarHost.Open(object chosen)
    {
        switch (chosen)
        {
            case EntryRow item:
                OpenEntry(item.Name, item.Vault ?? _session);
                break;
            case ProjectRow project:
                OnProjectOf(project);
                break;
            case ProjectStage stage:
                OnProjectOf(stage.Project, project => project.Table.Open(stage.Environment));
                break;
            default:
                Search = string.Empty;
                SelectedSidebarRow = chosen;
                break;
        }
    }

    async Task<bool> ISearchBarHost.CopyAsync(EntryRow item, SearchCopy what)
    {
        if (_finder is not { } finder)
        {
            return false;
        }

        if (!finder.Rows.Contains(item))
        {
            finder.Search = string.Empty;
        }

        var found = finder.Rows.FirstOrDefault(row => row.IsSameItem(item));
        finder.Selected = found;

        // Choosing no row leaves the last one chosen, whose value must not be copied in this one's place.
        if (found is null || finder.Detail is not { } detail)
        {
            ShowToast(finder.Error ?? Strings.ThatCouldntBeCopiedTryAgain, ToastTone.Warning);
            return false;
        }

        var (command, missing) = what switch
        {
            SearchCopy.Username => ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand?)detail.CopyUsernameCommand, Strings.ThisItemHasNoUsernameToCopy),
            SearchCopy.OneTimeCode => (detail.Totp?.CopyCommand, Strings.ThisItemHasNoOneTimeCode),
            _ => (detail.CopyPasswordCommand, Strings.ThisItemHasNoPasswordToCopy),
        };

        if (command is null || !command.CanExecute(null))
        {
            ShowToast(missing, ToastTone.Warning);
            return false;
        }

        detail.MatchCopyFeedback(EntriesInView?.Detail);
        var landed = Clipboard.Landings;
        await command.ExecuteAsync(null).ConfigureAwait(true);
        return Clipboard.Landings > landed;
    }

    void ISearchBarHost.HandBackAfterSearch() => HandBackFromSearch?.Invoke();

    IReadOnlyList<SmartGroupRow> ISearchBarHost.SavedSearches => SavedSearches;

    /// <summary>
    /// Save this search, or the filter's Save search: the saved search editor, holding the bar's whole search, each term a condition of
    /// its own and its words one "Search finds", with the folder or saved search in view when it searches This folder, named for what it
    /// asks (A15).
    /// </summary>
    void ISearchBarHost.SaveSearch()
    {
        if (!SearchBar.IsSearching)
        {
            ShowToast(Strings.TypeASearchToSave, ToastTone.Warning);
            return;
        }

        if (SaveSearchProblem is { } refused)
        {
            ShowToast(refused, ToastTone.Warning);
            return;
        }

        List<SmartCondition> conditions = [.. SearchQuery.Conditions(SearchBar.Query)];

        if (SearchBar.Scope == SearchScope.ThisFolder)
        {
            if (_place == ItemPlace.Smart && _smartGroup is { } group)
            {
                conditions.AddRange(group.Conditions);
            }
            else if (_place == ItemPlace.Folder && _folder is { } folder)
            {
                conditions.Add(new SmartCondition(SmartRule.FolderIs, folder));
            }
        }

        var name = SearchBar.Query;
        BeginSmartGroup(_itemsVault, null, SmartGroups.New(name.Length > SmartGroups.MaximumNameLength ? name[..SmartGroups.MaximumNameLength].TrimEnd() : name, conditions));
    }

    /// <summary>
    /// A vault opened, locked or closed: the search settles its scope once, before the list is made again, and keeps nothing read from a
    /// vault that is gone; the empty list offers what is open now.
    /// </summary>
    private void FollowOpenVaults()
    {
        _followedStates = LockStates(Account.Vaults);

        if (_finderVaults.Any(session => !UnlockedSections.Any(open => ReferenceEquals(open.Session, session))))
        {
            DisposeFinder();
        }

        SearchBar.VaultsChanged();

        if (EntriesInView is { } entries)
        {
            entries.Scope = SearchBar.Scope;
            entries.OpenVaultsChanged();
        }
    }

    /// <summary>The search in force ends without its list being shown, so nothing on screen changes but the field that said it.</summary>
    private void ForgetSearchLeftBehind()
    {
        _search = string.Empty;
        SearchBar.Forget();
        OnPropertyChanged(nameof(Search));
    }

    /// <summary>The search shortcut and Find leave a finder built over vaults that may since have locked.</summary>
    private void DisposeFinder()
    {
        _finder?.Dispose();
        _finder = null;
        _finderVaults = [];
    }
}
