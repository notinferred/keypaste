using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>What the search bar asks of the window it sits in: what to suggest, and what choosing does.</summary>
internal interface ISearchBarHost
{
    /// <summary>The items a query finds in a scope, matched by Core, in the list's order.</summary>
    IReadOnlyList<EntryRow> Find(string query, SearchScope scope);

    /// <summary>The folders and smart groups a scope holds, as the sidebar lists them.</summary>
    IReadOnlyList<object> Places(SearchScope scope);

    /// <summary>The projects a scope's open vaults hold, each with its environments; none of a locked vault.</summary>
    IReadOnlyList<(ProjectRow Project, IReadOnlyList<string> Environments)> Projects(SearchScope scope);

    /// <summary>The tags the items of a scope carry, each once in any case, with how many items carry it.</summary>
    IReadOnlyList<(string Tag, int Count)> Tags(SearchScope scope);

    /// <summary>The names of the fields the items of a scope hold, never their values.</summary>
    IReadOnlyList<string> FieldNames(SearchScope scope);

    /// <summary>How much a scope searches, as its menu says it: "9 items", or "2 open" for every vault.</summary>
    string ScopeDetail(SearchScope scope);

    /// <summary>Whether a folder or smart group is in view, rather than a place of the whole vault, so This folder differs from This vault.</summary>
    bool FolderInView { get; }

    /// <summary>Whether more than one vault is unlocked, so All vaults differs from This vault.</summary>
    bool SeveralVaultsUnlocked { get; }

    /// <summary>The place in view when it lists every open vault, as Favorites does, so a search from it starts over all of them; null for a place of one vault.</summary>
    ItemPlace? SpanningPlace { get; }

    /// <summary>Whether the vault in view is locked while another is open, so This vault has nothing to search.</summary>
    bool OnlyOtherVaultsOpen { get; }

    /// <summary>Checks for unsaved work before a search changes the list or replaces it with another scope.</summary>
    void BeforeSearch(Action change);

    /// <summary>Runs a search in the list, and says how many items it found.</summary>
    int Run(string query, SearchScope scope);

    /// <summary>Opens an item, a folder, a smart group, a project or one of its environments.</summary>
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

    /// <summary>The saved searches of the vault in view, which the dropdown lists while nothing is typed.</summary>
    IReadOnlyList<SmartGroupRow> SavedSearches => [];
}
