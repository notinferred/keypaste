using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>The title bar's search: what it suggests, where it searches, what Save search keeps, and the copy the search shortcut hands back after.</summary>
internal sealed partial class ShellViewModel : ISearchBarHost
{
    // The fields KeePass gives every item, which Has field never offers: a filter by them would hold nearly everything.
    private static readonly HashSet<string> _standardFields = new(StringComparer.OrdinalIgnoreCase) { "Title", "UserName", "Password", "URL", "Notes" };

    private SearchBarViewModel? _searchBar;
    private EntriesViewModel? _finder;
    private SearchScope _finderScope;
    private IReadOnlyList<AppVaultSession> _finderVaults = [];
    private (ItemPlace, string?, string?) _finderPlace;

    /// <summary>The title bar's search, the app's one.</summary>
    internal SearchBarViewModel SearchBar => _searchBar ??= new SearchBarViewModel(this);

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

    /// <summary>Any vault's lock forgets every vault's recent searches.</summary>
    private void ForgetRecentSearches(object? sender, VaultLockReason reason) => _recentSearches.Clear();

    /// <summary>Why Save search cannot keep exactly what the list shows, or null: a smart group belongs to one vault, so a search of every vault cannot be one.</summary>
    internal string? SaveSearchProblem => SearchBar.Scope == SearchScope.AllVaults || _allAccounts ? Strings.CannotSaveEveryVaultsSearch : null;

    private bool CanSaveSearch() => SaveSearchProblem is null;

    /// <summary>Save search's name, which starts as the query.</summary>
    [ObservableProperty]
    internal partial string SaveSearchName { get; set; } = string.Empty;

    /// <summary>What Save search keeps and where, said in its popover.</summary>
    internal string SaveSearchNote => SaveSearchProblem ?? UseText.SaveSearchNote(SearchBar.Query);

    (string Place, string Vault) ISearchBarHost.ScopeNames => (_allAccounts ? Strings.AllAccounts : PlaceName(), _itemsVault.IsLocked ? string.Empty : _itemsVault.Title);

    bool ISearchBarHost.FolderInView => !_allAccounts && _place is ItemPlace.Folder or ItemPlace.Smart;

    bool ISearchBarHost.SeveralVaultsUnlocked => UnlockedSections.Count > 1;

    private string PlaceName() => _place switch
    {
        ItemPlace.Folder => VaultFolders.NameOf(_folder ?? string.Empty),
        ItemPlace.Smart => EntryNameSanitizer.Sanitize(_smartGroup?.Name ?? string.Empty).Text,
        _ => ItemPlaces.Title(_place),
    };

    /// <summary>The vaults a scope searches: every unlocked one, or the one in view.</summary>
    private IReadOnlyList<VaultSection> VaultsIn(SearchScope scope) =>
        scope == SearchScope.AllVaults || _allAccounts ? UnlockedSections : _itemsVault.IsLocked ? [] : [_itemsVault];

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
            .. vaults.SelectMany(vault => vault.Folders.Select(folder => (object)new FolderRow(vault, folder.GroupPath, folder.Name, Shown(folder.Count)))),
            .. SavedSearchRows(vaults),
        ];
    }

    /// <summary>The saved searches of <paramref name="vaults"/>, each with how many items meet it, as the search field's menu lists them.</summary>
    internal static IReadOnlyList<SmartGroupRow> SavedSearchRows(IReadOnlyList<VaultSection> vaults) =>
        [.. vaults.SelectMany(vault => vault.SmartGroups.Select(smart => new SmartGroupRow(vault, smart.Group, Shown(smart.Count), vaults.Count > 1)))];

    /// <summary>The saved searches of the vault in view, which the search field's menu lists while it holds the keyboard.</summary>
    internal IReadOnlyList<SmartGroupRow> SavedSearches => _itemsVault.IsLocked ? [] : SavedSearchRows([_itemsVault]);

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
        [.. VaultsIn(scope).SelectMany(vault => vault.Session.Read(open => SmartGroups.ItemsOf(open), []).SelectMany(item => item.Fields)).Where(name => !_standardFields.Contains(name)).Distinct(StringComparer.OrdinalIgnoreCase)];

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
            return _finder;
        }

        _finder?.Dispose();
        _finder = null;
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
        _finder = new EntriesViewModel(home.Session, Clipboard, ReferenceEquals(home.Session, _session) ? EntryActivity : null, post: _post, table: Tables.Items, alsoListed: others, titleOf: session => SectionOf(session).Title)
        {
            VaultTitle = home.Title,
            Place = scope == SearchScope.ThisFolder ? _place : ItemPlace.All,
            Folder = scope == SearchScope.ThisFolder ? _folder : null,
            SmartGroup = scope == SearchScope.ThisFolder ? _smartGroup : null,
        };

        return _finder;
    }

    int ISearchBarHost.Run(string query, SearchScope scope)
    {
        var searching = query.Length > 0;

        if (Content is EntriesViewModel shown && shown.ListsSeveralVaults != (_allAccounts || (searching && scope == SearchScope.AllVaults && UnlockedSections.Count > 1)))
        {
            // The list holds other vaults' items only while it spans them, so a search of every vault builds it again.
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

        finder.Selected = finder.Rows.FirstOrDefault(row => row.Uuid == item.Uuid && ReferenceEquals(row.Vault, item.Vault) && row.Is(item.Name));

        if (finder.Detail is not { } detail)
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

        var landed = Clipboard.Landings;
        await command.ExecuteAsync(null).ConfigureAwait(true);
        return Clipboard.Landings > landed;
    }

    void ISearchBarHost.HandBackAfterSearch() => HandBackFromSearch?.Invoke();

    IReadOnlyList<SmartGroupRow> ISearchBarHost.SavedSearches => SavedSearches;

    /// <summary>Names the search to save after the bar's search, cut to the longest name a saved search takes.</summary>
    internal void BeginSaveSearch()
    {
        var name = SearchBar.Query;
        SaveSearchName = name.Length > SmartGroups.MaximumNameLength ? name[..SmartGroups.MaximumNameLength].TrimEnd() : name;
        OnPropertyChanged(nameof(SaveSearchNote));
        SaveSearchCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The filter form's Save search: the search it just ran kept under the name Save search's popover would start with.</summary>
    void ISearchBarHost.SaveSearch()
    {
        if (!SearchBar.IsSearching)
        {
            ShowToast(Strings.TypeASearchToSave, ToastTone.Warning);
            return;
        }

        BeginSaveSearch();
        Forget(SaveSearchAsync());
    }

    /// <summary>Save: the bar's whole search, each term a condition of its own and its words one saved search, and its scope's place kept as a smart group of the vault in view, listed under Smart groups and kept up to date as items change.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveSearch))]
    private async Task SaveSearchAsync()
    {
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

        var saved = SmartGroups.New(SaveSearchName.Trim().Length > 0 ? SaveSearchName : SearchBar.Query, conditions);

        if (!SmartGroups.IsValid(saved, out var problem))
        {
            ShowToast(problem, ToastTone.Warning);
            return;
        }

        // The same search saved twice before the first save lands is kept once.
        if (await WriteSmartGroupsAsync(_itemsVault, groups => groups.Any(kept => SameSearch(kept, saved)) ? null : [.. groups, saved]).ConfigureAwait(true) is { } failed)
        {
            ShowToast(failed, ToastTone.Warning);
            return;
        }

        ShowToast(UseText.SmartGroupAdded(saved.Name), ToastTone.Information);
    }

    private static bool SameSearch(SmartGroup kept, SmartGroup saved) =>
        string.Equals(kept.Name, saved.Name, StringComparison.Ordinal) && kept.Conditions.SequenceEqual(saved.Conditions);

    /// <summary>The search shortcut and Find leave a finder built over vaults that may since have locked.</summary>
    private void DisposeFinder()
    {
        _finder?.Dispose();
        _finder = null;
        _finderVaults = [];
    }
}
