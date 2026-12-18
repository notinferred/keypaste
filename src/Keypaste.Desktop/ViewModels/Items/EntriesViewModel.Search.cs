using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>Items' list as the search bar fills it: Search results, Top results then All results, within the bar's scope.</summary>
internal sealed partial class EntriesViewModel
{
    /// <summary>How many of a search's best matches Top results holds; All results holds the rest, so no item is listed twice.</summary>
    internal const int TopResultCount = 3;

    private SearchScope _scope = SearchScope.ThisFolder;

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

    /// <summary>Whether the list shows a search's results rather than its place.</summary>
    internal bool IsSearching => Search.Trim().Length > 0;

    /// <summary>Whether a row is within the search's scope while a search runs, a folder's taking in the folders inside it, or in the place shown otherwise.</summary>
    private bool InScope(EntryRow row) => !IsSearching ? InPlace(row) : _scope switch
    {
        SearchScope.ThisFolder when Place == ItemPlace.Folder => IsHome(row) && VaultFolders.Holds(_folder ?? string.Empty, row.GroupPath, StringComparison.Ordinal),
        SearchScope.ThisFolder => InPlace(row),
        SearchScope.ThisVault => IsHome(row) || ListsSeveralVaults,
        _ => true,
    };

    /// <summary>Search results' two sections, its best few then the rest, or while there are no more than the few, one list under no heading (app 7).</summary>
    private IEnumerable<(string Key, string Title, IReadOnlyList<EntryRow> Rows)> ResultSections()
    {
        List<EntryRow> ranked = [.. SearchBarViewModel.Ranked(Rows)];

        if (ranked.Count <= TopResultCount)
        {
            return [("search:all", string.Empty, Rows)];
        }

        List<EntryRow> top = [.. ranked.Take(TopResultCount)];
        return
        [
            ("search:top", Strings.TopResults, top),
            ("search:all", Strings.AllResults, [.. Rows.Where(row => !top.Contains(row))]),
        ];
    }
}
