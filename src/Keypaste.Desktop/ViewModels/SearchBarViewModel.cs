using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels;

/// <summary>Where the search bar looks, from its scope pill.</summary>
internal enum SearchScope
{
    /// <summary>The folder or smart group Items shows, offered only while one is in view.</summary>
    ThisFolder = 0,

    /// <summary>Every item of the vault in view.</summary>
    ThisVault = 1,

    /// <summary>Every unlocked vault, offered only while more than one is unlocked.</summary>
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

    /// <summary>Save this search, offered while a search is in effect.</summary>
    SaveSearch,

    /// <summary>A heading over a group, such as Saved searches, which takes no choice.</summary>
    Heading,
}

/// <summary>What the search bar asks of the window it sits in: what to suggest, and what choosing does.</summary>
internal interface ISearchBarHost
{
    /// <summary>The items a query finds in a scope, matched by Core, in the list's order.</summary>
    IReadOnlyList<EntryRow> Find(string query, SearchScope scope);

    /// <summary>The folders and smart groups a scope holds, as the sidebar lists them.</summary>
    IReadOnlyList<object> Places(SearchScope scope);

    /// <summary>The tags the items of a scope carry, each once in any case, with how many items carry it.</summary>
    IReadOnlyList<(string Tag, int Count)> Tags(SearchScope scope);

    /// <summary>The names of the fields the items of a scope hold, never their values.</summary>
    IReadOnlyList<string> FieldNames(SearchScope scope);

    /// <summary>The names the scopes give the place in view and the vault in view.</summary>
    (string Place, string Vault) ScopeNames { get; }

    /// <summary>Whether a folder or smart group is in view, rather than a place of the whole vault, so This folder differs from This vault.</summary>
    bool FolderInView { get; }

    /// <summary>Whether more than one vault is unlocked, so All vaults differs from This vault.</summary>
    bool SeveralVaultsUnlocked { get; }

    /// <summary>Runs a search in the list, and says how many items it found.</summary>
    int Run(string query, SearchScope scope);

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

    /// <summary>The saved searches of the vault in view, which the dropdown lists while nothing is typed.</summary>
    IReadOnlyList<SmartGroupRow> SavedSearches => [];
}

/// <summary>One suggestion under the search bar: its icon or tile, its words with what matched bold, its second line, and a trailing action.</summary>
internal sealed partial class SearchSuggestion : ObservableObject
{
    /// <summary>Whether the search shortcut began the search, so Return copies rather than opens.</summary>
    private readonly bool _handsBack;

    internal SearchSuggestion(SuggestionKind kind, string text, string detail = "", string trail = "", EntryRow? item = null, object? place = null, string? writes = null, bool handsBack = false)
    {
        Kind = kind;
        Text = text;
        Detail = detail;
        Trail = trail;
        Item = item;
        Place = place;
        Writes = writes;
        _handsBack = handsBack;
    }

    internal SuggestionKind Kind { get; }

    /// <summary>What it says; an item's title, a folder's or tag's name, a query.</summary>
    internal string Text { get; }

    /// <summary>Where what was typed lies in <see cref="Text"/>, drawn bold.</summary>
    internal IReadOnlyList<TextSpan> TextMarks { get; init; } = [];

    /// <summary>Its second line: why an item matched, or the term a folder, tag or website writes; empty for a query.</summary>
    internal string Detail { get; }

    /// <summary>Where what was typed lies in <see cref="Detail"/>, drawn bold.</summary>
    internal IReadOnlyList<TextSpan> DetailMarks { get; init; } = [];

    /// <summary>Whether it takes two lines, its second the detail, so its row is 48 tall rather than 32.</summary>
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
        SuggestionKind.SaveSearch => "plus",
        _ => "search",
    };

    /// <summary>A recent search can be forgotten and an item's password copied, by a button at the row's end.</summary>
    internal bool HasAction => Kind is SuggestionKind.Recent or SuggestionKind.Item;

    internal string ActionIcon => Kind == SuggestionKind.Recent ? "x" : "key";

    internal string ActionLabel => Kind == SuggestionKind.Recent ? Strings.RemoveFromRecentSearches
        : _handsBack ? UseText.CopyWithKeys(ReturnKey, ShortcutText.ShiftChord("C"), ShortcutText.Chord("T"))
        : UseText.CopyOrOpenWithKeys(ShortcutText.Chord(ReturnKey), ReturnKey);

    private static string ReturnKey => OperatingSystem.IsMacOS() ? "↩" : "Enter";

    /// <summary>The search it writes into the bar: a tag's or website's term, or a whole query; none for an item or a place, which open.</summary>
    internal string? Writes { get; }

    /// <summary>Whether it is a heading, which the arrows pass over and a press does not choose.</summary>
    internal bool IsHeading => Kind == SuggestionKind.Heading;

    /// <summary>The one the arrows rest on, which Return chooses.</summary>
    [ObservableProperty]
    internal partial bool IsActive { get; set; }

    /// <summary>What a screen reader says of it: its words and second line, which hold no value.</summary>
    public override string ToString() => string.Join(", ", new[] { Text, Detail, Trail }.Where(part => part.Length > 0));
}

/// <summary>One choice of a menu in the filter form: what it says and the value it writes, empty for Any.</summary>
internal sealed record FilterChoice(string Label, string Value)
{
    public override string ToString() => Label;
}

/// <summary>One choice of the scope pill's menu.</summary>
internal sealed record SearchScopeChoice(SearchScope Scope, string Label, string Detail, bool IsChosen, IRelayCommand Command)
{
    internal string? Mark => IsChosen ? "check" : null;
}

/// <summary>
/// The title bar's search, the app's one: a scope pill, the field, a filter and a go button; a dropdown of recent
/// searches and top items while it is empty, and of suggestions in one list ranked by fit as it is typed, each once, what matched bold;
/// nothing is chosen until ↓ or ↑, so Return searches what is typed, filling Items' list with the results. The bar holds the whole
/// search as text, its terms read by <see cref="SearchQuery"/>; the filter opens a form in the dropdown's place that writes its rows into
/// the bar as terms and reads them back. The search shortcut opens it handing back: a copy then hides keypaste.
/// </summary>
/// <remarks>
/// <b>Nothing here matches or copies.</b> The items come from <see cref="ISearchBarHost.Find"/>, which asks Core's
/// <see cref="Vault.Search"/>, so a query never reads a value; folders, tags and websites are ranked by Core's <see cref="SearchMatcher"/>
/// over their names. A copy is the item pane's own command through the window's clearing clipboard. Recent searches are the host's, in
/// memory for the vault in view and only once a search found something; none is written down.
/// </remarks>
internal sealed partial class SearchBarViewModel : ObservableObject
{
    private const int _suggestionsTyping = 10;
    private const int _recentSearches = 3;
    private const int _topItems = 3;

    private readonly ISearchBarHost _host;
    private readonly List<SearchTerm> _keptTerms = [];
    private bool _settingText;

    internal SearchBarViewModel(ISearchBarHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    /// <summary>What is typed, which suggests as it changes and searches on Return.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GoClears), nameof(GoIcon), nameof(GoLabel), nameof(HasSearch))]
    [NotifyCanExecuteChangedFor(nameof(GoCommand))]
    internal partial string Text { get; set; } = string.Empty;

    /// <summary>The search the list shows, empty while it shows a place.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching), nameof(IsFiltered), nameof(GoClears), nameof(GoIcon), nameof(GoLabel), nameof(HasSearch))]
    [NotifyCanExecuteChangedFor(nameof(GoCommand))]
    internal partial string Query { get; private set; } = string.Empty;

    /// <summary>Whether the field holds the keyboard, which opens the dropdown.</summary>
    [ObservableProperty]
    internal partial bool IsFocused { get; set; }

    [ObservableProperty]
    internal partial bool IsDropdownOpen { get; private set; }

    /// <summary>Whether the filter form is open under the bar, in the dropdown's place.</summary>
    [ObservableProperty]
    internal partial bool IsFilterOpen { get; set; }

    /// <summary>Whether the scope pill's menu is open, which the dropdown gives way to until it closes.</summary>
    [ObservableProperty]
    internal partial bool IsScopeMenuOpen { get; set; }

    /// <summary>The dropdown's rows, one list with no headings.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<SearchSuggestion> Suggestions { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScopeLabel), nameof(ScopeName), nameof(FieldName), nameof(ScopeChoices))]
    internal partial SearchScope Scope { get; private set; } = SearchScope.ThisVault;

    /// <summary>Whether a copy hides keypaste, as after the search shortcut from another app.</summary>
    [ObservableProperty]
    internal partial bool HandsBack { get; private set; }

    /// <summary>What a screen reader is told: the suggestion Return would choose or copy, or how many items a search found.</summary>
    [ObservableProperty]
    internal partial string Announcement { get; private set; } = string.Empty;

    /// <summary>The field's tooltip: what it is and the chord that reaches it.</summary>
    public static string Tooltip => UseText.SearchWithKeys(ShellViewModel.SearchShortcut);

    /// <summary>Whether the list shows a search's results.</summary>
    internal bool IsSearching => Query.Length > 0;

    /// <summary>Whether there is something Escape or × clears: a search the list shows, or text typed in the field.</summary>
    internal bool HasSearch => IsSearching || Text.Trim().Length > 0;

    /// <summary>The field's placeholder: Search, and how many items the vault in view holds once the shell has counted them.</summary>
    [ObservableProperty]
    internal partial string Placeholder { get; set; } = Strings.Search;

    /// <summary>The chord that reaches the field, shown dim at its right while it rests.</summary>
    public static string ShortcutHint => Views.Shell.WindowChrome.System == Views.Shell.TitleBarSystem.MacOS ? "⌘K" : "Ctrl K";

    /// <summary>Whether the search the list shows holds a term, which the filter button shows in the accent.</summary>
    internal bool IsFiltered => SearchQuery.Read(Query).Terms.Count > 0;

    /// <summary>The go button is × while the list shows the search typed, or a search with the field emptied, and → otherwise.</summary>
    internal bool GoClears => IsSearching && (Text.Trim().Length == 0 || string.Equals(Text.Trim(), Query, StringComparison.Ordinal));

    internal string GoIcon => GoClears ? "x" : "arrow-right";

    internal string GoLabel => GoClears ? Strings.ClearSearch : Strings.Search;

    internal string ScopeLabel => Label(Scope);

    /// <summary>The scope pill's name, which says what it chooses.</summary>
    internal string ScopeName => UseText.SearchScope(ScopeLabel);

    /// <summary>The field's accessible name, which says the scope, since the pill is hidden while the bar rests.</summary>
    internal string FieldName => UseText.SearchWithScope(ScopeLabel);

    /// <summary>The scopes that differ from This vault now: This folder while a folder or smart group is in view, and All vaults while several are unlocked.</summary>
    internal IReadOnlyList<SearchScope> OfferedScopes =>
    [
        .. _host.FolderInView ? [SearchScope.ThisFolder] : Array.Empty<SearchScope>(),
        SearchScope.ThisVault,
        .. _host.SeveralVaultsUnlocked ? [SearchScope.AllVaults] : Array.Empty<SearchScope>(),
    ];

    /// <summary>Whether the pill has a choice to offer; with This vault alone it only names the scope, and its menu does not open.</summary>
    internal bool HasScopeChoice => OfferedScopes.Count > 1;

    internal IReadOnlyList<SearchScopeChoice> ScopeChoices =>
    [
        .. OfferedScopes.Select(scope => new SearchScopeChoice(scope, Label(scope), ScopeDetail(scope), scope == Scope, ChooseScopeCommand)),
    ];

    /// <summary>The form's Search in: the scope pill's choices.</summary>
    internal IReadOnlyList<FilterChoice> FormScopes => [.. OfferedScopes.Select(FormScopeOf)];

    /// <summary>The form's Changed: Any, or within a day, a week, a month or a year.</summary>
    public static IReadOnlyList<FilterChoice> ChangedChoices =>
    [
        new(Strings.Any, string.Empty),
        new(Strings.Today, SearchQuery.Today),
        new(Strings.PastSevenDays, SearchQuery.DaysValue(7)),
        new(Strings.PastThirtyDays, SearchQuery.DaysValue(30)),
        new(Strings.PastYear, SearchQuery.DaysValue(365)),
    ];

    /// <summary>The form's Expires within: Any, or within a week, a month or three.</summary>
    public static IReadOnlyList<FilterChoice> ExpiresChoices =>
    [
        new(Strings.Any, string.Empty),
        new(Strings.WithinSevenDays, SearchQuery.DaysValue(7)),
        new(Strings.WithinThirtyDays, SearchQuery.DaysValue(30)),
        new(Strings.WithinNinetyDays, SearchQuery.DaysValue(90)),
    ];

    /// <summary>The form's Kind: Any, then each kind as the app names it.</summary>
    public static IReadOnlyList<FilterChoice> KindChoices =>
    [
        new(Strings.Any, string.Empty),
        .. SmartGroups.Kinds.Select(kind => new FilterChoice(EntryKinds.ChoiceLabel(Enum.Parse<EntryKind>(kind)), kind.ToLowerInvariant())),
    ];

    /// <summary>The form's Folder and Has field choices, Any first, read from the scope as the form opens.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<FilterChoice> FolderChoices { get; private set; } = [new(Strings.Any, string.Empty)];

    [ObservableProperty]
    internal partial IReadOnlyList<FilterChoice> FieldChoices { get; private set; } = [new(Strings.Any, string.Empty)];

    [ObservableProperty]
    internal partial FilterChoice FormScope { get; set; } = FormScopeOf(SearchScope.ThisVault);

    [ObservableProperty]
    internal partial string FormTitle { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string FormUsername { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string FormWebsite { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial string FormTag { get; set; } = string.Empty;

    /// <summary>The form's Keywords: the words the matcher finds, written into the bar after the terms.</summary>
    [ObservableProperty]
    internal partial string FormKeywords { get; set; } = string.Empty;

    [ObservableProperty]
    internal partial FilterChoice FormChanged { get; set; } = ChangedChoices[0];

    [ObservableProperty]
    internal partial bool FormOneTimeCode { get; set; }

    /// <summary>Whether Add more options shows Kind, Folder, Has field, Has attachment and Expires within.</summary>
    [ObservableProperty]
    internal partial bool ShowsMoreOptions { get; set; }

    [ObservableProperty]
    internal partial FilterChoice FormKind { get; set; } = KindChoices[0];

    [ObservableProperty]
    internal partial FilterChoice FormFolder { get; set; } = new(Strings.Any, string.Empty);

    [ObservableProperty]
    internal partial FilterChoice FormField { get; set; } = new(Strings.Any, string.Empty);

    [ObservableProperty]
    internal partial bool FormAttachment { get; set; }

    [ObservableProperty]
    internal partial FilterChoice FormExpires { get; set; } = ExpiresChoices[0];

    // A menu's list replaced under it clears its choice for a moment; the form reads that as Any rather than nothing.
    partial void OnFormScopeChanged(FilterChoice value) => FormScope = value ?? FormScopeOf(SearchScope.ThisVault);

    partial void OnFormChangedChanged(FilterChoice value) => FormChanged = value ?? ChangedChoices[0];

    partial void OnFormKindChanged(FilterChoice value) => FormKind = value ?? KindChoices[0];

    partial void OnFormFolderChanged(FilterChoice value) => FormFolder = value ?? FolderChoices[0];

    partial void OnFormFieldChanged(FilterChoice value) => FormField = value ?? FieldChoices[0];

    partial void OnFormExpiresChanged(FilterChoice value) => FormExpires = value ?? ExpiresChoices[0];

    /// <summary>The filter form opens in the dropdown's place, filled from what the bar holds.</summary>
    partial void OnIsFilterOpenChanged(bool value)
    {
        if (value)
        {
            IsDropdownOpen = false;
            OpenFilter();
        }
    }

    /// <summary>The form filled from the bar's text: each term in its row, a term no row shows kept as it is, and the rest its keywords.</summary>
    internal void OpenFilter()
    {
        var parts = SearchQuery.Read(Text);
        HashSet<string> shown = [];
        _keptTerms.Clear();

        string? Take(string name, Func<string, bool>? shows = null)
        {
            var term = parts.Terms.FirstOrDefault(term => term.Name == name && (shows?.Invoke(term.Value) ?? true));
            return term is not null && shown.Add(name + ":" + term.Value.ToUpperInvariant()) ? term.Value : null;
        }

        var any = new FilterChoice(Strings.Any, string.Empty);
        FormScope = FormScopeOf(Scope);
        FormTitle = Take(SearchQuery.Title) ?? string.Empty;
        FormUsername = Take(SearchQuery.User) ?? string.Empty;
        FormWebsite = Take(SearchQuery.Site) ?? string.Empty;
        FormTag = Take(SearchQuery.Tag) ?? string.Empty;
        FormChanged = Choice(ChangedChoices, Take(SearchQuery.Changed, value => Choice(ChangedChoices, value) is not null)) ?? any;
        FormOneTimeCode = Take(SearchQuery.Has, value => value.Equals(SearchQuery.OneTimeCode, StringComparison.OrdinalIgnoreCase)) is not null;
        FormKind = Choice(KindChoices, Take(SearchQuery.Kind, value => Choice(KindChoices, value) is not null)) ?? any;
        FormAttachment = Take(SearchQuery.Has, value => value.Equals(SearchQuery.Attachment, StringComparison.OrdinalIgnoreCase)) is not null;
        FormExpires = Choice(ExpiresChoices, Take(SearchQuery.Expires, value => Choice(ExpiresChoices, value) is not null)) ?? any;

        var folder = Take(SearchQuery.Folder) is { } typedFolder ? SearchQuery.GroupPathOf(typedFolder) : null;
        List<FilterChoice> folders = [.. _host.Places(Scope).OfType<FolderRow>().Select(row => new FilterChoice(row.Name, row.GroupPath)).DistinctBy(choice => choice.Value, StringComparer.Ordinal)];
        FolderChoices = [any, .. folders, .. folder is not null && !folders.Any(choice => choice.Value.Equals(folder, StringComparison.OrdinalIgnoreCase)) ? [new FilterChoice(VaultFolders.NameOf(folder), folder)] : Array.Empty<FilterChoice>()];
        FormFolder = folder is null ? FolderChoices[0] : FolderChoices.First(choice => choice.Value.Equals(folder, StringComparison.OrdinalIgnoreCase));

        var field = Take(SearchQuery.Field);
        List<FilterChoice> fields = [.. _host.FieldNames(Scope).Order(StringComparer.CurrentCultureIgnoreCase).Select(name => new FilterChoice(name, name))];
        FieldChoices = [any, .. fields, .. field is not null && !fields.Any(choice => choice.Value.Equals(field, StringComparison.OrdinalIgnoreCase)) ? [new FilterChoice(field, field)] : Array.Empty<FilterChoice>()];
        FormField = field is null ? FieldChoices[0] : FieldChoices.First(choice => choice.Value.Equals(field, StringComparison.OrdinalIgnoreCase));

        _keptTerms.AddRange(parts.Terms.Where(term => !shown.Contains(term.Name + ":" + term.Value.ToUpperInvariant())));
        FormKeywords = SearchQuery.Write([], parts.Words);
        ShowsMoreOptions = FormKind.Value.Length > 0 || FormFolder.Value.Length > 0 || FormField.Value.Length > 0 || FormAttachment || FormExpires.Value.Length > 0;
    }

    private static FilterChoice? Choice(IReadOnlyList<FilterChoice> choices, string? value) =>
        value is null ? null
        : choices.FirstOrDefault(choice => choice.Value.Length > 0 && (choice.Value.Equals(value, StringComparison.OrdinalIgnoreCase) || SearchQuery.DaysOf(choice.Value) is { } days && days == SearchQuery.DaysOf(value)));

    /// <summary>The form's rows as the bar's text: its terms in the form's order, then any term it kept, then its keywords.</summary>
    internal string FormText()
    {
        List<SearchTerm> terms = [];

        void Add(string name, string value)
        {
            if (value.Trim().Length > 0)
            {
                terms.Add(new SearchTerm(name, value.Trim()));
            }
        }

        Add(SearchQuery.Title, FormTitle);
        Add(SearchQuery.User, FormUsername);
        Add(SearchQuery.Site, FormWebsite);
        Add(SearchQuery.Tag, FormTag);
        Add(SearchQuery.Kind, FormKind.Value);

        if (FormFolder.Value.Length > 0)
        {
            terms.Add(SearchQuery.FolderTerm(FormFolder.Value));
        }

        Add(SearchQuery.Changed, FormChanged.Value);
        Add(SearchQuery.Has, FormOneTimeCode ? SearchQuery.OneTimeCode : string.Empty);
        Add(SearchQuery.Has, FormAttachment ? SearchQuery.Attachment : string.Empty);
        Add(SearchQuery.Field, FormField.Value);
        Add(SearchQuery.Expires, FormExpires.Value);
        terms.AddRange(_keptTerms);

        var written = SearchQuery.Write(terms, []);
        var keywords = FormKeywords.Trim();
        return written.Length > 0 && keywords.Length > 0 ? written + " " + keywords : written + keywords;
    }

    /// <summary>The form's Search, or Return in it: its rows written into the bar as text and run, in the scope it chose, and the form closes.</summary>
    [RelayCommand]
    private void ApplyFilter()
    {
        var text = FormText();
        var chosen = Enum.Parse<SearchScope>(FormScope.Value);
        Scope = OfferedScopes.Contains(chosen) ? chosen : SearchScope.ThisVault;
        IsFilterOpen = false;

        if (text.Length > 0)
        {
            Run(text);
        }
        else
        {
            Clear();
        }
    }

    /// <summary>The form's Save search: its rows run as the bar's search, kept as a smart group.</summary>
    [RelayCommand]
    private void SaveFilter()
    {
        ApplyFilter();
        _host.SaveSearch();
    }

    [RelayCommand]
    private void ShowMoreOptions() => ShowsMoreOptions = true;

    private SearchSuggestion? Active => Suggestions.FirstOrDefault(row => row.IsActive);

    private static FilterChoice FormScopeOf(SearchScope scope) => new(Label(scope), scope.ToString());

    private string ScopeDetail(SearchScope scope) => scope switch
    {
        SearchScope.ThisFolder => _host.ScopeNames.Place,
        SearchScope.ThisVault => _host.ScopeNames.Vault,
        _ => string.Empty,
    };

    private static string Label(SearchScope scope) => scope switch
    {
        SearchScope.ThisFolder => Strings.ThisFolder,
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

    /// <summary>
    /// The place in view or the vaults unlocked changed, so the scopes offered and the names they give may have; a scope no longer offered
    /// falls back to This vault.
    /// </summary>
    internal void ScopesChanged()
    {
        OnPropertyChanged(nameof(ScopeChoices));
        OnPropertyChanged(nameof(FormScopes));
        OnPropertyChanged(nameof(HasScopeChoice));

        if (!OfferedScopes.Contains(Scope))
        {
            ChooseScope(SearchScope.ThisVault);
        }
    }

    partial void OnTextChanged(string value)
    {
        if (!_settingText)
        {
            Refresh();
        }
    }

    /// <summary>The scope menu closes the dropdown while it is open, and the dropdown comes back as it closes while the field holds the keyboard.</summary>
    partial void OnIsScopeMenuOpenChanged(bool value) => IsDropdownOpen = IsFocused && !IsFilterOpen && !value;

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
        List<SearchSuggestion> rows = [];

        if (typed.Length == 0)
        {
            if (_host.SavedSearches is { Count: > 0 } saved)
            {
                rows.Add(new SearchSuggestion(SuggestionKind.Heading, Strings.SavedSearches));
                rows.AddRange(saved.Select(row => new SearchSuggestion(SuggestionKind.SmartGroup, row.Title, trail: row.Count, place: row)));
            }

            rows.AddRange(_host.RecentSearches.Take(_recentSearches).Select(query => new SearchSuggestion(SuggestionKind.Recent, query, writes: query)));
            rows.AddRange(TopItems().Select(ItemSuggestion));
        }
        else
        {
            rows.AddRange(Suggested(typed).Take(_suggestionsTyping - 1));
            rows.Add(new SearchSuggestion(SuggestionKind.Search, typed, writes: typed) { TextMarks = [new TextSpan(0, typed.Length)] });
        }

        // The search in effect can be kept as a saved search, from the field's own menu.
        if (IsSearching && string.Equals(typed, Query, StringComparison.Ordinal))
        {
            rows.Add(new SearchSuggestion(SuggestionKind.SaveSearch, UseText.SaveThisSearch(Query)));
        }

        Suggestions = rows;

        // Handing back, the first item is chosen, so Return copies at once; otherwise nothing is until ↓, so Return searches what is typed.
        if (HandsBack && Suggestions.FirstOrDefault(row => row.Kind == SuggestionKind.Item) is { } first)
        {
            first.IsActive = true;
            Announcement = first.ToString();
        }

        IsDropdownOpen = IsFocused && !IsFilterOpen && !IsScopeMenuOpen;
    }

    /// <summary>
    /// What typing suggests, best fit first: the items the whole text finds, by Core's score, and the folders, smart groups, tags and websites
    /// whose names hold the word being typed, scored by the same matcher as an item's title, since the name is what each of them is called;
    /// a word typed after <c>folder:</c>, <c>tag:</c> or <c>site:</c> suggests only that kind. A place ranks before an item it ties with,
    /// since it holds several.
    /// </summary>
    private IEnumerable<SearchSuggestion> Suggested(string typed)
    {
        List<(SearchSuggestion Row, int Score, int Order)> ranked = [];
        var (_, term, word) = SearchQuery.Typing(Text);
        var words = SearchText.OfWords(word);

        void Rank(SearchSuggestion row, int score, int order) => ranked.Add((row, score, order));

        SearchHit? Fit(string name) => words.IsBlank ? null : SearchMatcher.Match(words, [new SearchName(SearchField.Title, name)]);

        IReadOnlyList<TextSpan> Spans(SearchHit hit) => hit.Names is [{ } found] ? found.Spans : [];

        foreach (var item in Ranked(_host.Find(typed, Scope)).Take(_suggestionsTyping))
        {
            Rank(ItemSuggestion(item), item.SearchScore, 4);
        }

        foreach (var place in term is null or SearchQuery.Folder ? _host.Places(Scope) : [])
        {
            if (place is FolderRow folder && Fit(folder.Name) is { } folderHit)
            {
                var writes = SearchQuery.Written(SearchQuery.FolderTerm(folder.GroupPath));
                Rank(new SearchSuggestion(SuggestionKind.Folder, folder.Name, UseText.TermWithCount(writes, folder.Count), place: folder) { TextMarks = Spans(folderHit) }, folderHit.Score, 0);
            }
            else if (term is null && place is SmartGroupRow smart && Fit(smart.Title) is { } smartHit)
            {
                Rank(new SearchSuggestion(SuggestionKind.SmartGroup, smart.Title, Strings.SmartGroup, place: smart) { TextMarks = Spans(smartHit) }, smartHit.Score, 1);
            }
        }

        foreach (var (tag, count) in term is null or SearchQuery.Tag ? _host.Tags(Scope) : [])
        {
            var shown = EntryNameSanitizer.Sanitize(tag).Text;

            if (Fit(tag) is { } tagHit)
            {
                var writes = SearchQuery.Written(new SearchTerm(SearchQuery.Tag, tag));
                IReadOnlyList<TextSpan> marks = string.Equals(shown, tag, StringComparison.Ordinal) ? Spans(tagHit) : [];
                Rank(new SearchSuggestion(SuggestionKind.Tag, shown, UseText.TermWithCount(writes, count.ToString(CultureInfo.CurrentCulture)), writes: writes) { TextMarks = marks }, tagHit.Score, 2);
            }
        }

        if (term is null or SearchQuery.Site && !words.IsBlank)
        {
            foreach (var site in _host.Find(string.Empty, Scope).Where(item => item.Site.Length > 0).GroupBy(item => item.Site, StringComparer.OrdinalIgnoreCase))
            {
                if (Fit(site.Key) is { } siteHit)
                {
                    var writes = SearchQuery.Written(new SearchTerm(SearchQuery.Site, site.Key));
                    Rank(new SearchSuggestion(SuggestionKind.Website, site.Key, UseText.TermWithCount(writes, site.Count().ToString(CultureInfo.CurrentCulture)), writes: writes) { TextMarks = Spans(siteHit) }, siteHit.Score, 3);
                }
            }
        }

        return ranked.OrderByDescending(row => row.Score).ThenBy(row => row.Order).Select(row => row.Row);
    }

    /// <summary>An item as a suggestion: its title with what matched bold, why it matched, and its folder or vault.</summary>
    private SearchSuggestion ItemSuggestion(EntryRow item)
    {
        var (detail, marks) = WhyMatched(item);
        return new(SuggestionKind.Item, item.DisplayName, detail, Scope == SearchScope.AllVaults && item.VaultName.Length > 0 ? item.VaultName : FolderOf(item), item, handsBack: HandsBack)
        {
            TextMarks = item.TitleMarks,
            DetailMarks = marks,
        };
    }

    /// <summary>An item's second line: its username, then the tags, website or folder a search found it by, such as "maya@acme.dev · tag work", with what matched in them.</summary>
    private static (string Detail, IReadOnlyList<TextSpan> Marks) WhyMatched(EntryRow item)
    {
        List<string> parts = [];
        List<TextSpan> marks = [];
        var at = 0;

        void Add(string part, IEnumerable<TextSpan> spans)
        {
            if (part.Length == 0)
            {
                return;
            }

            at += parts.Count > 0 ? UseText.DetailSeparator.Length : 0;
            marks.AddRange(spans.Select(span => span with { Start = span.Start + at }));
            parts.Add(part);
            at += part.Length;
        }

        Add(item.DisplayUsername, item.UsernameMarks);

        if (item.Fields.HasFlag(MatchedFields.Tag) && item.Tags.Count > 0)
        {
            var tags = UseText.MatchedTags(item.Tags.Select(tag => EntryNameSanitizer.Sanitize(tag).Text));
            Add(tags, item.TagMarksIn(tags));
        }

        if (item.Fields.HasFlag(MatchedFields.Url) && !item.Fields.HasFlag(MatchedFields.Title) && !item.Fields.HasFlag(MatchedFields.Username))
        {
            Add(item.Site, []);
        }

        Add(item.FolderReason, item.FolderReasonMarks);
        return (string.Join(UseText.DetailSeparator, parts), marks);
    }

    private static string FolderOf(EntryRow item) => VaultFolders.IsFolder(item.GroupPath) ? VaultFolders.NameOf(item.GroupPath) : string.Empty;

    /// <summary>Top items, while nothing is typed: those the person copied from last, then favorites; an item neither used nor a favorite is none.</summary>
    private IEnumerable<EntryRow> TopItems() =>
        _host.Find(string.Empty, Scope)
            .Where(item => item.CopiedTicks is not null || item.IsFavorite)
            .OrderByDescending(item => item.CopiedTicks ?? long.MinValue)
            .ThenByDescending(item => item.CopyCount)
            .ThenByDescending(item => item.IsFavorite)
            .Take(_topItems);

    /// <summary>The best match by Core's search score first, then by the person's last copy from it.</summary>
    internal static IEnumerable<EntryRow> Ranked(IEnumerable<EntryRow> items) =>
        items.OrderByDescending(item => item.SearchScore)
            .ThenByDescending(item => item.CopiedTicks ?? long.MinValue)
            .ThenByDescending(item => item.CopyCount);

    /// <summary>↓ or ↑: the next or previous suggestion, round from the last to the first.</summary>
    internal void MoveActive(int by)
    {
        var rows = Suggestions.Where(row => !row.IsHeading).ToList();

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
            if ((active ?? Suggestions.FirstOrDefault(row => row.Kind == SuggestionKind.Item)) is { Item: { } item })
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
        else if (Text.Trim().Length > 0)
        {
            Run(Text);
        }
    }

    /// <summary>⇧⌘C or ⌘T while handing back: the chosen item's username or one-time code.</summary>
    internal async Task<bool> CopyChosenAsync(SearchCopy what)
    {
        if (!HandsBack || (Active ?? Suggestions.FirstOrDefault(row => row.Kind == SuggestionKind.Item)) is not { Item: { } item })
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

    /// <summary>A suggestion pressed or chosen by Return: an item or a place opens; a tag or website writes its term in place of the word being typed and runs it; a search runs.</summary>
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
            case SuggestionKind.Tag or SuggestionKind.Website:
                Run(Text[..SearchQuery.Typing(Text).Start] + suggestion.Writes);
                break;
            case SuggestionKind.SaveSearch:
                IsDropdownOpen = false;
                _host.SaveSearch();
                break;
            case SuggestionKind.Heading:
                break;
            default:
                Run(suggestion.Writes ?? suggestion.Text);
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
    private bool CanGo() => GoClears || Text.Trim().Length > 0;

    /// <summary>The go button: searches what is typed, or once it has run, clears it.</summary>
    [RelayCommand(CanExecute = nameof(CanGo))]
    private void Go()
    {
        if (GoClears)
        {
            Clear();
        }
        else if (Text.Trim().Length > 0)
        {
            Run(Text);
        }
    }

    [RelayCommand]
    private void ChooseScope(SearchScope scope)
    {
        if (scope == Scope || !OfferedScopes.Contains(scope))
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

        var found = _host.Run(query, Scope);

        // The menu is made again for the search now in effect, so ↓ or the next focus offers Save this search; it stays closed until then.
        Refresh();
        IsDropdownOpen = false;
        Announcement = UseText.Results(found);

        if (found > 0 && query.Length > 0)
        {
            _host.RememberSearch(query);
        }
    }

    /// <summary>× or Escape: the list shows its place again.</summary>
    internal void Clear()
    {
        SetText(string.Empty);
        Query = string.Empty;
        _host.Run(string.Empty, Scope);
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
