using Keypaste.Core;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>Items' list as the search bar fills it: Search results, Top results then All results, within the bar's scope.</summary>
internal sealed partial class EntriesViewModel
{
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

    /// <summary>
    /// Search results' sections: Top results, the items whose title is the whole of what was searched for, then All results, the rest; while
    /// no title is, or every one is, one list under no heading (app 7; app additions A13).
    /// </summary>
    private IEnumerable<(string Key, string Title, IReadOnlyList<EntryRow> Rows)> ResultSections()
    {
        var words = string.Join(' ', SearchQuery.Read(Search).Words);
        List<EntryRow> top = [.. SearchBarViewModel.Ranked(Rows.Where(row => words.Length > 0 && string.Equals(row.DisplayTitle, words, StringComparison.OrdinalIgnoreCase)))];

        if (top.Count == 0 || top.Count == Rows.Count)
        {
            return [("search:all", string.Empty, Rows)];
        }

        return
        [
            ("search:top", Strings.TopResults, top),
            ("search:all", Strings.AllResults, [.. Rows.Where(row => !top.Contains(row))]),
        ];
    }
}
