using Keypaste.App.Resources;
using Keypaste.App.Session;
using Keypaste.Core;

namespace Keypaste.App.ViewModels;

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

    /// <summary>Whether the toolbar offers Save search: Items shows a search's results.</summary>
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

    /// <summary>
    /// Why Save search cannot keep exactly what the list shows, or null: a smart group belongs to one vault and names one kind, so a search of
    /// every vault, or within a place of several kinds, cannot be one.
    /// </summary>
    internal string? SaveSearchProblem =>
        SearchBar.Scope == SearchScope.AllVaults || _allAccounts ? Strings.CannotSaveEveryVaultsSearch
        : SearchBar.Scope == SearchScope.CurrentFolder && _place is ItemPlace.Logins or ItemPlace.Other ? Strings.CannotSaveSeveralKindsSearch
        : null;

    private bool CanSaveSearch() => SaveSearchProblem is null;

    /// <summary>The condition a place adds to a search within it, or null for a place of every item.</summary>
    private SmartCondition? PlaceCondition() => _place switch
    {
        ItemPlace.Folder when _folder is { } folder => new SmartCondition(SmartRule.FolderIs, folder),
        ItemPlace.Favorites => new SmartCondition(SmartRule.TagIs, Favorites.Tag),
        ItemPlace.Shared => new SmartCondition(SmartRule.TagIs, Core.Sharing.ShareReceipt.SharedTag),
        ItemPlace.ApiKeys => new SmartCondition(SmartRule.KindIs, nameof(EntryKind.ApiKey)),
        ItemPlace.Cards => new SmartCondition(SmartRule.KindIs, nameof(EntryKind.Card)),
        ItemPlace.Notes => new SmartCondition(SmartRule.KindIs, nameof(EntryKind.Note)),
        ItemPlace.Servers => new SmartCondition(SmartRule.KindIs, nameof(EntryKind.Server)),
        ItemPlace.Databases => new SmartCondition(SmartRule.KindIs, nameof(EntryKind.Database)),
        _ => null,
    };

    /// <summary>Save search's name, which starts as the query.</summary>
    [ObservableProperty]
    internal partial string SaveSearchName { get; set; } = string.Empty;

    /// <summary>What Save search keeps and where, said in its popover.</summary>
    internal string SaveSearchNote => SaveSearchProblem ?? UseText.SaveSearchNote(SearchBar.Query.Length > 0 ? SearchBar.Query : string.Join(" ", SearchBar.FilterChips));

    (string Place, string Vault) ISearchBarHost.ScopeNames => (_allAccounts ? Strings.AllAccounts : PlaceName(), _itemsVault.IsLocked ? string.Empty : _itemsVault.Title);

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
        return [.. SidebarRows.Where(row => row is FolderRow folder ? vaults.Contains(folder.Vault) : row is SmartGroupRow smart && vaults.Contains(smart.Vault))];
    }

    IReadOnlyList<string> ISearchBarHost.Tags(SearchScope scope) =>
        [.. VaultsIn(scope).SelectMany(vault => vault.Session.Unlocked is { } open ? TagsInUse.Of(open) : []).Where(tag => !tag.StartsWith(ProjectTag.Prefix, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];

    IReadOnlyList<string> ISearchBarHost.FieldNames(SearchScope scope) =>
        [.. VaultsIn(scope).SelectMany(vault => vault.Session.Unlocked is { } open ? SmartGroups.ItemsOf(open).SelectMany(item => item.Fields) : []).Where(name => !_standardFields.Contains(name)).Distinct(StringComparer.OrdinalIgnoreCase)];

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
            Place = scope == SearchScope.CurrentFolder ? _place : ItemPlace.All,
            Folder = scope == SearchScope.CurrentFolder ? _folder : null,
            SmartGroup = scope == SearchScope.CurrentFolder ? _smartGroup : null,
        };

        return _finder;
    }

    int ISearchBarHost.Run(string query, SearchScope scope, IReadOnlyList<SmartCondition> filter)
    {
        var searching = query.Length > 0 || filter.Count > 0;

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
                entries.SearchFilter = filter;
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
                SearchBar.Filter = [];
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

    /// <summary>Save search's popover opens, its name the query, or with none the filter's words, cut to the longest name a smart group takes.</summary>
    internal void BeginSaveSearch()
    {
        var name = SearchBar.Query.Length > 0 ? SearchBar.Query : string.Join(" ", SearchBar.FilterChips);
        SaveSearchName = name.Length > SmartGroups.MaximumNameLength ? name[..SmartGroups.MaximumNameLength].TrimEnd() : name;
        OnPropertyChanged(nameof(SaveSearchNote));
        SaveSearchCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The filter panel's Save search: the search it just ran kept under the name Save search's popover would start with.</summary>
    void ISearchBarHost.SaveSearch()
    {
        if (!SearchBar.IsSearching)
        {
            ShowToast(Strings.TypeASearchOrChooseAFilterToSave, ToastTone.Warning);
            return;
        }

        BeginSaveSearch();
        SaveSearch();
    }

    /// <summary>Save: the search, its scope's place and its filter kept as a smart group of the vault in view, listed under Smart groups and kept up to date as items change.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveSearch))]
    private void SaveSearch()
    {
        if (SaveSearchProblem is { } refused)
        {
            ShowToast(refused, ToastTone.Warning);
            return;
        }

        List<SmartCondition> conditions = [];

        if (SearchBar.Query.Length > 0)
        {
            conditions.Add(new SmartCondition(SmartRule.SearchFinds, SearchBar.Query));
        }

        if (SearchBar.Scope == SearchScope.CurrentFolder)
        {
            if (_place == ItemPlace.Smart && _smartGroup is { } group)
            {
                conditions.AddRange(group.Conditions);
            }
            else if (PlaceCondition() is { } place)
            {
                conditions.Add(place);
            }
        }

        conditions.AddRange(SearchBar.Filter);
        var saved = SmartGroups.New(SaveSearchName.Trim().Length > 0 ? SaveSearchName : SearchBar.Query, conditions);

        if (!SmartGroups.IsValid(saved, out var problem))
        {
            ShowToast(problem, ToastTone.Warning);
            return;
        }

        if (WriteSmartGroups(_itemsVault, groups => [.. groups, saved]) is { } failed)
        {
            ShowToast(failed, ToastTone.Warning);
            return;
        }

        ShowToast(UseText.SmartGroupAdded(saved.Name), ToastTone.Information);
    }

    /// <summary>The search shortcut and Find leave a finder built over vaults that may since have locked.</summary>
    private void DisposeFinder()
    {
        _finder?.Dispose();
        _finder = null;
        _finderVaults = [];
    }
}
