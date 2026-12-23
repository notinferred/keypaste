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
    internal bool IsSearching => !string.IsNullOrWhiteSpace(Search);

    /// <summary>Whether a row is within the search's scope while a search runs, a folder's taking in the folders inside it, or in the place shown otherwise.</summary>
    private bool InScope(EntryRow row) => !IsSearching ? InPlace(row) : _scope switch
    {
        SearchScope.ThisFolder when Place == ItemPlace.Folder => IsHome(row) && VaultFolders.Holds(_folder ?? string.Empty, row.GroupPath, StringComparison.Ordinal),
        SearchScope.ThisFolder => InPlace(row),
        SearchScope.ThisVault => IsHome(row) || ListsSeveralVaults,
        _ => true,
    };

    /// <summary>Only a mixed list needs a heading and ranking for the exact title matches.</summary>
    private IEnumerable<(string Key, string Title, IReadOnlyList<EntryRow> Rows)> ResultSections()
    {
        var words = string.Join(' ', SearchQuery.Read(Search).Words);
        bool ExactTitle(EntryRow row) => string.Equals(row.DisplayTitle, words, StringComparison.OrdinalIgnoreCase) || (row.IsVariable && string.Equals(row.Title, words, StringComparison.OrdinalIgnoreCase));

        List<EntryRow> top = words.Length == 0 ? [] : [.. Rows.Where(ExactTitle)];
        if (top.Count == 0 || top.Count == Rows.Count)
        {
            return [("search:all", string.Empty, Rows)];
        }

        return
        [
            ("search:top", Strings.TopResults, [.. SearchBarViewModel.Ranked(top)]),
            ("search:all", Strings.AllResults, [.. Rows.Where(row => !ExactTitle(row))]),
        ];
    }
}
