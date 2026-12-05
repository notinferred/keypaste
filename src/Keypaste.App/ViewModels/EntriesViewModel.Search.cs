using Keypaste.App.Resources;
using Keypaste.App.Session;
using Keypaste.Core;

namespace Keypaste.App.ViewModels;

/// <summary>Items' list as the search bar fills it: Search results, Top results then All results, within the bar's scope and filter.</summary>
internal sealed partial class EntriesViewModel
{
    /// <summary>How many of a search's best matches Top results holds; All results holds the rest, so no item is listed twice.</summary>
    internal const int TopResultCount = 3;

    private SearchScope _scope = SearchScope.CurrentFolder;
    private IReadOnlyList<SmartCondition> _searchFilter = [];
    private HashSet<(AppVaultSession, string)>? _filterMatches;

    /// <summary>Where a search looks: the place in view, the vault in view or every vault listed.</summary>
    internal SearchScope Scope
    {
        get => _scope;
        set
        {
            if (_scope != value)
            {
                _scope = value;
                Filter();
            }
        }
    }

    /// <summary>What the search bar's filter asks of every result, as smart group conditions read by Core.</summary>
    internal IReadOnlyList<SmartCondition> SearchFilter
    {
        get => _searchFilter;
        set
        {
            _searchFilter = value ?? [];
            _filterMatches = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSearching));
            OnPropertyChanged(nameof(ListTitle));
            Filter();
        }
    }

    /// <summary>Whether the list shows a search's results rather than its place.</summary>
    internal bool IsSearching => Search.Trim().Length > 0 || _searchFilter.Count > 0;

    /// <summary>Whether a row is within the search's scope while a search runs, a folder's taking in the folders inside it, or in the place shown otherwise.</summary>
    private bool InScope(EntryRow row)
    {
        if (!IsSearching)
        {
            return InPlace(row);
        }

        var inScope = _scope switch
        {
            SearchScope.CurrentFolder when Place == ItemPlace.Folder => IsHome(row) && VaultFolders.Holds(_folder ?? string.Empty, row.GroupPath, StringComparison.Ordinal),
            SearchScope.CurrentFolder => InPlace(row),
            SearchScope.ThisVault => IsHome(row) || ListsSeveralVaults,
            _ => true,
        };

        return inScope && (_searchFilter.Count == 0 || FilterMatches().Contains((SessionOf(row), row.Uuid)));
    }

    /// <summary>The items the filter's conditions find, read through Core's smart group rule once per filter and reload.</summary>
    private HashSet<(AppVaultSession, string)> FilterMatches()
    {
        if (_filterMatches is { } read)
        {
            return read;
        }

        read = [];
        var group = new SmartGroup(string.Empty, string.Empty, _searchFilter);

        foreach (var vault in ListedVaults)
        {
            if (vault.Unlocked is not { } open)
            {
                continue;
            }

            var now = vault.Clock.GetUtcNow();
            read.UnionWith(SmartGroups.ItemsOf(open).Where(item => SmartGroups.Matches(group, item, now)).Select(item => (vault, item.Name.Uuid!)));
        }

        _filterMatches = read;
        return read;
    }

    /// <summary>What a row marks in yellow: the text the search found in its title or username; nothing for a tag asked for whole.</summary>
    private static string HighlightOf(string query) => SearchQuery.TagOf(query) is null ? query : string.Empty;

    /// <summary>Search results' two sections: its best few, then the rest.</summary>
    private IEnumerable<(string Key, string Title, IReadOnlyList<EntryRow> Rows)> ResultSections()
    {
        List<EntryRow> ranked = [.. SearchBarViewModel.Ranked(Rows)];

        if (ranked.Count <= TopResultCount)
        {
            return [("search:all", Strings.AllResults, Rows)];
        }

        List<EntryRow> top = [.. ranked.Take(TopResultCount)];
        return
        [
            ("search:top", Strings.TopResults, top),
            ("search:all", Strings.AllResults, [.. Rows.Where(row => !top.Contains(row))]),
        ];
    }
}
