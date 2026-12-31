using Keypaste.Core;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Search;

/// <summary>
/// The title bar's search, the app's one: a scope pill, the field, a filter and a go button; a dropdown of recent
/// searches and top items while it is empty, and of suggestions in one list ranked by fit as it is typed, each once, what matched bold;
/// nothing is chosen until ↓ or ↑, so Return searches what is typed, filling Items' list with the results. The bar holds the whole
/// search as text, its terms read by <see cref="SearchQuery"/>; the filter opens a form in the dropdown's place that writes its rows into
/// the bar as terms and reads them back. The search shortcut opens it handing back: a copy then hides keypaste.
/// </summary>
/// <remarks>
/// <b>Nothing here matches or copies.</b> The items come from <see cref="ISearchBarHost.Find"/>, which asks Core's
/// <see cref="Vault.SearchShown"/>, so a query never reads a hidden value; folders, tags and websites are ranked by Core's <see cref="SearchMatcher"/>
/// over their names. A copy is the item pane's own command through the window's clearing clipboard. Recent searches are the host's, in
/// memory for the vault in view and only once a search found something; none is written down.
/// </remarks>
internal sealed partial class SearchBarViewModel : ObservableObject
{
    private const int _suggestionsTyping = 10;
    private const int _environmentsTyping = 3;
    private const int _recentSearches = 3;
    private const int _topItems = 3;

    private readonly ISearchBarHost _host;

    // The place listing every open vault that the scope was last set for, and whether the person chose the scope there.
    private ItemPlace? _spanningPlace;
    private bool _choseScope;
    private readonly List<SearchTerm> _keptTerms = [];

    // Positions in the bar's text distinguish a vanished choice from a term typed by hand without keeping its name.
    private readonly HashSet<int> _termsFromVaults = [];
    private bool _settingText;

    private ChoiceState _choice;

    // The suggestion the announcement names, while it names one.
    private SearchSuggestion? _said;
    private bool _allVaultsStandsIn;

    internal SearchBarViewModel(ISearchBarHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    /// <summary>Who settled what Return acts on in the suggestions; only the person's own act moves it on from Gone.</summary>
    private enum ChoiceState
    {
        /// <summary>A search nobody has chosen in.</summary>
        Untouched,

        /// <summary>The person moved to a suggestion.</summary>
        Picked,

        /// <summary>What was chosen left the suggestions, so Return does nothing while handing back until the person moves to one or searches anew.</summary>
        Gone,
    }

    /// <summary>What the suggestions are read for, which decides whether an item may be chosen for the person.</summary>
    private enum Reading
    {
        /// <summary>The person typed or started the search.</summary>
        NewSearch,

        /// <summary>The person chose where to search.</summary>
        ChosenScope,

        /// <summary>Something else changed, such as a vault opening.</summary>
        Change,
    }

    /// <summary>What is typed, which suggests as it changes and searches on Return.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GoClears), nameof(HasSearch))]
    [NotifyCanExecuteChangedFor(nameof(GoCommand))]
    internal partial string Text { get; set; } = string.Empty;

    /// <summary>The search the list shows, empty while it shows a place.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching), nameof(IsFiltered), nameof(GoClears), nameof(HasSearch))]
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
    public static string ShortcutHint => ShortcutText.Chord("K");

    /// <summary>Whether the search the list shows holds a term, which the filter button shows in the accent.</summary>
    internal bool IsFiltered => SearchQuery.Read(Query).Terms.Count > 0;

    /// <summary>The field's × shows while there is something to clear: a search the list shows, or text typed; Return runs what is typed.</summary>
    internal bool GoClears => HasSearch;

    /// <summary>Whether the list shows the search the field holds, so Return goes to its results rather than searching again.</summary>
    internal bool ShowsWhatIsTyped => IsSearching && string.Equals(Text.Trim(), Query, StringComparison.Ordinal);

    internal string ScopeLabel => Label(Scope);

    /// <summary>The scope pill's name, which says what it chooses.</summary>
    internal string ScopeName => UseText.SearchScope(ScopeLabel);

    /// <summary>The field's accessible name, which says the scope, since the pill is hidden while the bar rests.</summary>
    internal string FieldName => UseText.SearchWithScope(ScopeLabel);

    /// <summary>The scopes that differ from This vault now: This folder while a folder or smart group is in view, and All vaults while several are unlocked.</summary>
    internal IReadOnlyList<SearchScope> OfferedScopes =>
    [
        .. _host.FolderInView ? [SearchScope.ThisFolder] : Array.Empty<SearchScope>(),
        .. _host.OnlyOtherVaultsOpen ? Array.Empty<SearchScope>() : [SearchScope.ThisVault],
        .. _host.SeveralVaultsUnlocked || _host.OnlyOtherVaultsOpen ? [SearchScope.AllVaults] : Array.Empty<SearchScope>(),
    ];

    /// <summary>Whether the pill has a choice to offer; with This vault alone it only names the scope, and its menu does not open.</summary>
    internal bool HasScopeChoice => OfferedScopes.Count > 1;

    internal IReadOnlyList<SearchScopeChoice> ScopeChoices =>
    [
        .. OfferedScopes.Select(scope => new SearchScopeChoice(scope, Label(scope), _host.ScopeDetail(scope), scope == Scope, ChooseScopeCommand)),
    ];

    private static FilterChoice AnyChoice => new(Strings.Any, string.Empty);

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

    // A list being replaced clears its selection. It can take Any only after the new choices are in place.
    [ObservableProperty]
    internal partial FilterChoice? FormFolder { get; set; } = AnyChoice;

    [ObservableProperty]
    internal partial FilterChoice? FormField { get; set; } = AnyChoice;

    [ObservableProperty]
    internal partial bool FormAttachment { get; set; }

    [ObservableProperty]
    internal partial FilterChoice FormExpires { get; set; } = ExpiresChoices[0];

    // A menu's list replaced under it clears its choice for a moment; the form reads that as Any rather than nothing.
    partial void OnFormChangedChanged(FilterChoice value) => FormChanged = value ?? ChangedChoices[0];

    partial void OnFormKindChanged(FilterChoice value) => FormKind = value ?? KindChoices[0];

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
        var terms = ReadFilterChoices(parts.Terms);
        HashSet<string> shown = [];
        _keptTerms.Clear();

        string? Take(string name, Func<string, bool>? shows = null)
        {
            var term = terms.FirstOrDefault(term => term.Name == name && (shows?.Invoke(term.Value) ?? true));
            return term is not null && shown.Add(name + ":" + term.Value.ToUpperInvariant()) ? term.Value : null;
        }

        FormTitle = Take(SearchQuery.Title) ?? string.Empty;
        FormUsername = Take(SearchQuery.User) ?? string.Empty;
        FormWebsite = Take(SearchQuery.Site) ?? string.Empty;
        FormTag = Take(SearchQuery.Tag) ?? string.Empty;
        FormChanged = Choice(ChangedChoices, Take(SearchQuery.Changed, value => Choice(ChangedChoices, value) is not null)) ?? AnyChoice;
        FormOneTimeCode = Take(SearchQuery.Has, value => value.Equals(SearchQuery.OneTimeCode, StringComparison.OrdinalIgnoreCase)) is not null;
        FormKind = Choice(KindChoices, Take(SearchQuery.Kind, value => Choice(KindChoices, value) is not null)) ?? AnyChoice;
        FormAttachment = Take(SearchQuery.Has, value => value.Equals(SearchQuery.Attachment, StringComparison.OrdinalIgnoreCase)) is not null;
        FormExpires = Choice(ExpiresChoices, Take(SearchQuery.Expires, value => Choice(ExpiresChoices, value) is not null)) ?? AnyChoice;

        var folder = Take(SearchQuery.Folder) is { } typedFolder ? SearchQuery.GroupPathOf(typedFolder) : null;
        var field = Take(SearchQuery.Field);
        ChooseFolderAndField(folder, field);

        _keptTerms.AddRange(terms.Where(term => !shown.Contains(term.Name + ":" + term.Value.ToUpperInvariant())));
        FormKeywords = SearchQuery.Write([], parts.Words);
        ShowsMoreOptions = FormKind.Value.Length > 0 || FormFolder?.Value.Length > 0 || FormField?.Value.Length > 0 || FormAttachment || FormExpires.Value.Length > 0;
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

        if (FormFolder?.Value is { Length: > 0 } folder)
        {
            terms.Add(SearchQuery.FolderTerm(folder));
        }

        Add(SearchQuery.Changed, FormChanged.Value);
        Add(SearchQuery.Has, FormOneTimeCode ? SearchQuery.OneTimeCode : string.Empty);
        Add(SearchQuery.Has, FormAttachment ? SearchQuery.Attachment : string.Empty);
        Add(SearchQuery.Field, FormField?.Value ?? string.Empty);
        Add(SearchQuery.Expires, FormExpires.Value);
        terms.AddRange(_keptTerms);

        var written = SearchQuery.Write(terms, []);
        var keywords = FormKeywords.Trim();
        return written.Length > 0 && keywords.Length > 0 ? written + " " + keywords : written + keywords;
    }

    /// <summary>The form's Search, or Return in it: its rows written into the bar as text and run in the bar's scope, and the form closes.</summary>
    [RelayCommand]
    private void ApplyFilter()
    {
        var text = FormText();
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
        Refresh(Reading.NewSearch);
    }

    /// <summary>The list's search changed outside the bar, so the bar says it.</summary>
    internal void Show(string query)
    {
        Query = query.Trim();
        SetText(Query);
    }

    /// <summary>The search in force ended elsewhere, so the bar says none, keeping what is typed and not yet run.</summary>
    internal void Forget()
    {
        if (ShowsWhatIsTyped)
        {
            SetText(string.Empty);
        }

        Query = string.Empty;
    }

    /// <summary>
    /// The place in view or the vaults unlocked changed, so the scopes offered and the names they give may have; a scope no longer offered
    /// falls back to the place's own.
    /// </summary>
    internal void ScopesChanged()
    {
        OnPropertyChanged(nameof(ScopeChoices));
        OnPropertyChanged(nameof(HasScopeChoice));

        var spans = _host.SpanningPlace is not null;
        var scope = ScopeOfPlace();

        if (spans)
        {
            // Its list already holds every open vault, so nothing is searched again and no unsaved work is asked about.
            Scope = scope;
        }
        else
        {
            SearchIn(scope, asked: false);
        }
    }

    /// <summary>The window is about to show another place: one that lists every open vault starts, and leaves, with its own scope, before its list is made.</summary>
    internal void PlaceChanged()
    {
        if (_host.SpanningPlace != _spanningPlace)
        {
            Scope = ScopeOfPlace();
        }
    }

    /// <summary>
    /// The scope in force for the place in view: the one chosen there while it is offered, else its default, All vaults where the place lists
    /// them and This vault elsewhere. While the vault in view is locked, All vaults stands in for This vault, which comes back with it.
    /// </summary>
    private SearchScope ScopeOfPlace()
    {
        var arrived = _host.SpanningPlace != _spanningPlace;
        _spanningPlace = _host.SpanningPlace;
        _choseScope &= !arrived;
        var offered = OfferedScopes;
        var stoodIn = _allVaultsStandsIn;
        _allVaultsStandsIn = _spanningPlace is null && !offered.Contains(SearchScope.ThisVault) && (stoodIn || Scope != SearchScope.AllVaults);

        return _allVaultsStandsIn ? SearchScope.AllVaults
            : !arrived && !stoodIn && (_choseScope || _spanningPlace is null) && offered.Contains(Scope) ? Scope
            : _spanningPlace is not null && offered.Contains(SearchScope.AllVaults) ? SearchScope.AllVaults
            : SearchScope.ThisVault;
    }

    /// <summary>
    /// A vault opened, locked or closed: the scope settles, then the suggestions and the filter form are read again, once, from the vaults
    /// open now, leaving what is typed and an open or closed dropdown as they are. What Return would copy stays chosen while its vault is
    /// open; once it is gone nothing is, and no key copies another item in its place until the person chooses.
    /// </summary>
    internal void VaultsChanged()
    {
        Scope = ScopeOfPlace();
        ReadFilterChoicesAgain();

        ReadAgainInPlace();

        // A name last said, such as a locked vault's item, is not left to be read once the suggestions no longer hold it.
        if (_said is { } said && !Suggestions.Any(row => row.IsSameAs(said)))
        {
            _said = null;
            Announcement = string.Empty;
        }
    }

    /// <summary>The suggestions read again under what is typed, for a change the person didn't make in the search, leaving the dropdown open or closed as it is.</summary>
    private void ReadAgainInPlace()
    {
        // The field's focus reads them again, with nothing chosen.
        if (!IsFocused)
        {
            Suggestions = [];
            _choice = _choice == ChoiceState.Picked ? ChoiceState.Gone : _choice;
            return;
        }

        var wasOpen = IsDropdownOpen;
        ReadSuggestions(Reading.Change);
        IsDropdownOpen = wasOpen && Suggestions.Count > 0;
    }

    /// <summary>What a copy from the search takes: the item highlighted in the open dropdown, and otherwise nothing, since the person can't see which it would be.</summary>
    private SearchSuggestion? Copied => IsDropdownOpen && Active is { Item: not null } row ? row : null;

    private SearchSuggestion? FirstItem => Suggestions.FirstOrDefault(row => row.Kind == SuggestionKind.Item);

    /// <summary>Keep the form's edits when the vaults change, dropping names only a departed vault offered.</summary>
    internal void ReadFilterChoicesAgain()
    {
        var terms = SearchQuery.Read(Text).Terms;
        foreach (var (index, term) in terms.Index())
        {
            if (Offered(term, FolderChoices, FieldChoices))
            {
                _termsFromVaults.Add(index);
            }
        }

        if (!IsFilterOpen)
        {
            _keptTerms.RemoveAll(term => term.Name is SearchQuery.Folder or SearchQuery.Field);
            FolderChoices = [AnyChoice];
            FieldChoices = [AnyChoice];
            ChooseFolderAndField(null, null);
            return;
        }

        var (folder, field) = (FormFolder?.Value, FormField?.Value);
        var available = ReadFilterChoices(terms);
        _keptTerms.RemoveAll(term => term.Name is SearchQuery.Folder or SearchQuery.Field && !available.Contains(term));
        ChooseFolderAndField(folder, field);
    }

    private void ChooseFolderAndField(string? folder, string? field)
    {
        FormFolder = FolderChoices.FirstOrDefault(choice => choice.Value.Equals(folder, StringComparison.OrdinalIgnoreCase)) ?? FolderChoices[0];
        FormField = FieldChoices.FirstOrDefault(choice => choice.Value.Equals(field, StringComparison.OrdinalIgnoreCase)) ?? FieldChoices[0];
    }

    private static bool Offered(SearchTerm term, IReadOnlyList<FilterChoice> folders, IReadOnlyList<FilterChoice> fields) => term.Name switch
    {
        SearchQuery.Folder => HasChoice(folders, SearchQuery.GroupPathOf(term.Value)),
        SearchQuery.Field => HasChoice(fields, term.Value),
        _ => false,
    };

    private static bool HasChoice(IReadOnlyList<FilterChoice> choices, string value) =>
        choices.Any(choice => !choice.FromText && choice.Value.Equals(value, StringComparison.OrdinalIgnoreCase));

    private List<SearchTerm> ReadFilterChoices(IReadOnlyList<SearchTerm> terms)
    {
        List<FilterChoice> folders = [AnyChoice, .. _host.Places(Scope).OfType<FolderRow>().Select(row => new FilterChoice(row.Name, row.GroupPath)).DistinctBy(choice => choice.Value, StringComparer.Ordinal)];
        List<FilterChoice> fields = [AnyChoice, .. _host.FieldNames(Scope).Order(StringComparer.CurrentCultureIgnoreCase).Select(name => new FilterChoice(name, name))];
        var available = terms.Where((term, index) => !_termsFromVaults.Contains(index) || Offered(term, folders, fields)).ToList();

        if (available.Find(term => term.Name == SearchQuery.Folder) is { } typed)
        {
            var folder = SearchQuery.GroupPathOf(typed.Value);
            if (!HasChoice(folders, folder))
            {
                folders.Add(new FilterChoice(VaultFolders.NameOf(folder), folder) { FromText = true });
            }
        }

        if (available.Find(term => term.Name == SearchQuery.Field)?.Value is { } field && !HasChoice(fields, field))
        {
            fields.Add(new FilterChoice(field, field) { FromText = true });
        }

        FolderChoices = folders;
        FieldChoices = fields;
        return available;
    }

    partial void OnTextChanged(string value)
    {
        _termsFromVaults.Clear();
        if (!_settingText)
        {
            Refresh(Reading.NewSearch);
        }
    }

    /// <summary>The scope menu closes the dropdown while it is open, and the dropdown comes back as it closes while the field holds the keyboard.</summary>
    partial void OnIsScopeMenuOpenChanged(bool value) => IsDropdownOpen = DropsDown;

    /// <summary>Whether the dropdown shows: while the field holds the keyboard with nothing over it, and only with a row to list, since an empty one is a bare box under the field.</summary>
    private bool DropsDown => IsFocused && !IsFilterOpen && !IsScopeMenuOpen && Suggestions.Count > 0;

    partial void OnIsFocusedChanged(bool value)
    {
        if (value)
        {
            IsFilterOpen = false;
            Refresh(_choice == ChoiceState.Untouched ? Reading.NewSearch : Reading.Change);
        }
        else
        {
            // A click elsewhere ends what the search shortcut began, without a copy.
            IsDropdownOpen = false;
            HandsBack = false;

            if (_choice == ChoiceState.Untouched)
            {
                Activate(null);
            }
        }
    }

    private void SetText(string text)
    {
        _settingText = true;
        Text = text;
        _settingText = false;
    }

    /// <summary>Reads the suggestions for what is typed, and opens the dropdown while the field has the keyboard.</summary>
    private void Refresh(Reading reading)
    {
        ReadSuggestions(reading);
        IsDropdownOpen = DropsDown;
    }

    /// <summary>
    /// The one way the suggestions are read, so that no reading chooses for the person: what was chosen stays chosen, and once it is no
    /// longer listed nothing is. Only the person's own act has the first item chosen for it: a new search, or a scope chosen for one that had
    /// found no item yet. An item that arrives by itself is listed, not chosen, and no key copies it.
    /// </summary>
    private void ReadSuggestions(Reading reading)
    {
        var chosen = Active;
        Suggestions = Suggest();

        if (reading == Reading.NewSearch)
        {
            _choice = ChoiceState.Untouched;
            ChooseFirstToCopy();
            return;
        }

        if (chosen is null)
        {
            if (reading == Reading.ChosenScope)
            {
                ChooseFirstToCopy();
            }
        }
        else if (Suggestions.FirstOrDefault(row => row.IsSameAs(chosen)) is { } kept)
        {
            Activate(kept);
        }
        else
        {
            _choice = ChoiceState.Gone;
            _said = null;
            Announcement = UseText.ItemsSelected(0);
        }
    }

    /// <summary>Handing back, the first item is chosen, so Return copies at once; otherwise nothing is until ↓, so Return searches what is typed.</summary>
    private void ChooseFirstToCopy()
    {
        if (HandsBack && _choice == ChoiceState.Untouched && FirstItem is { } first)
        {
            Activate(first);
            Say(first);
        }
    }

    private void Say(SearchSuggestion suggestion)
    {
        _said = suggestion;
        Announcement = suggestion.ToString();
    }

    private void Activate(SearchSuggestion? chosen)
    {
        foreach (var row in Suggestions)
        {
            row.IsActive = ReferenceEquals(row, chosen);
        }
    }

    /// <summary>
    /// The dropdown's rows for what is typed: with nothing typed, Recent searches,
    /// Last used and Saved searches, each under its heading; while typing, the projects, folders, tags and websites the word fits, then the
    /// items found, then Search and Save this search; a line parts each group from the one above.
    /// </summary>
    private List<SearchSuggestion> Suggest()
    {
        var typed = Text.Trim();
        List<SearchSuggestion> rows = [];

        void Group(IReadOnlyList<SearchSuggestion> group, string? heading = null)
        {
            if (group.Count == 0)
            {
                return;
            }

            var first = heading is null ? group[0] : new SearchSuggestion(SuggestionKind.Heading, heading);
            first.StartsGroup = rows.Count > 0;
            rows.Add(first);
            rows.AddRange(heading is null ? group.Skip(1) : group);
        }

        if (typed.Length == 0)
        {
            Group([.. _host.RecentSearches.Take(_recentSearches).Select(query => new SearchSuggestion(SuggestionKind.Recent, query, writes: query))], Strings.RecentSearches);
            // A last used item names its account under its title and its place at its end, so same-named accounts are told apart; its vault, once the one in view is locked.
            Group([.. TopItems().Select(item => new SearchSuggestion(SuggestionKind.Item, item.DisplayName, item.DisplayUsername, _host.OnlyOtherVaultsOpen ? Whereabouts(item) : PlaceName(item), item, handsBack: HandsBack))], Strings.LastUsed);
            Group([.. _host.SavedSearches.Select(row => new SearchSuggestion(SuggestionKind.SmartGroup, row.Title, trail: row.Count, place: row))], Strings.SavedSearches);
        }
        else
        {
            var suggested = Suggested(typed).Take(_suggestionsTyping - 1).ToList();
            Group([.. suggested.Where(row => row.Kind != SuggestionKind.Item)]);
            Group([.. suggested.Where(row => row.Kind == SuggestionKind.Item)]);
        }

        List<SearchSuggestion> actions = [];

        if (typed.Length > 0)
        {
            actions.Add(new SearchSuggestion(SuggestionKind.Search, UseText.SearchFor(typed), writes: typed));
        }

        // The search in effect can be kept as a saved search, from the field's own menu.
        if (ShowsWhatIsTyped)
        {
            actions.Add(new SearchSuggestion(SuggestionKind.SaveSearch, UseText.SaveThisSearch(Query)));
        }

        Group(actions);
        return rows;
    }

    /// <summary>
    /// What typing suggests, best fit first: the items the whole text finds, by Core's score, and the folders, smart groups, projects, tags and websites
    /// whose names hold the word being typed, scored by the same matcher as an item's title, since the name is what each of them is called;
    /// a word typed after <c>folder:</c>, <c>tag:</c> or <c>site:</c> suggests only that kind. A place ranks before an item it ties with,
    /// since it holds several; an environment has to be named itself, with any other word in its project's name. An item with a word found only inside it comes after all of them, as it does in the list.
    /// </summary>
    private IEnumerable<SearchSuggestion> Suggested(string typed)
    {
        List<(SearchSuggestion Row, bool Inside, int Score, int Order)> ranked = [];
        List<(SearchSuggestion Row, int Score)> named = [];
        var (_, term, word) = SearchQuery.Typing(Text);
        var words = SearchText.OfWords(word);

        void Rank(SearchSuggestion row, int score, int order) => ranked.Add((row, row.Item is { IsFoundInside: true }, score, order));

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
                Rank(new SearchSuggestion(SuggestionKind.Folder, folder.Name, UseText.TermWithCount(writes, folder.Items), place: folder) { TextMarks = Spans(folderHit) }, folderHit.Score, 0);
            }
            else if (term is null && place is SmartGroupRow smart && Fit(smart.Title) is { } smartHit)
            {
                Rank(new SearchSuggestion(SuggestionKind.SmartGroup, smart.Title, Strings.SmartGroup, place: smart) { TextMarks = Spans(smartHit) }, smartHit.Score, 1);
            }
        }

        foreach (var (project, environments) in term is null ? _host.Projects(Scope) : [])
        {
            if (Fit(project.Name) is { } projectHit)
            {
                var shown = EntryNameSanitizer.Sanitize(project.Name).Text;
                Rank(new SearchSuggestion(SuggestionKind.Project, shown, Kind(Strings.Project, project), place: project) { TextMarks = Marked(shown, project.Name, Spans(projectHit)) }, projectHit.Score, 1);
            }

            named.AddRange(environments.SelectMany(environment => Environment(project, environment)));
        }

        // Many projects share an environment's name, so the best few leave room for the rest; the project's name beside it reaches any.
        foreach (var (row, score) in named.OrderByDescending(found => found.Score).Take(_environmentsTyping))
        {
            Rank(row, score, 1);
        }

        foreach (var (tag, count) in term is null or SearchQuery.Tag ? _host.Tags(Scope) : [])
        {
            var shown = EntryNameSanitizer.Sanitize(tag).Text;

            if (Fit(tag) is { } tagHit)
            {
                var writes = SearchQuery.Written(new SearchTerm(SearchQuery.Tag, tag));
                IReadOnlyList<TextSpan> marks = string.Equals(shown, tag, StringComparison.Ordinal) ? Spans(tagHit) : [];
                Rank(new SearchSuggestion(SuggestionKind.Tag, shown, UseText.TermWithCount(writes, count), writes: writes) { TextMarks = marks }, tagHit.Score, 2);
            }
        }

        if (term is null or SearchQuery.Site && !words.IsBlank)
        {
            foreach (var site in _host.Find(string.Empty, Scope).Where(item => item.Site.Length > 0).GroupBy(item => item.Site, StringComparer.OrdinalIgnoreCase))
            {
                if (Fit(site.Key) is { } siteHit)
                {
                    var writes = SearchQuery.Written(new SearchTerm(SearchQuery.Site, site.Key));
                    Rank(new SearchSuggestion(SuggestionKind.Website, site.Key, UseText.TermWithCount(writes, site.Count()), writes: writes) { TextMarks = Spans(siteHit) }, siteHit.Score, 3);
                }
            }
        }

        return ranked.OrderBy(row => row.Inside).ThenByDescending(row => row.Score).ThenBy(row => row.Order).Select(row => row.Row);
    }

    /// <summary>An environment the whole text names, with "shop staging" or "staging" alone; none where the text names only its project.</summary>
    private IEnumerable<(SearchSuggestion Row, int Score)> Environment(ProjectRow project, string environment)
    {
        if (SearchMatcher.Match(SearchText.OfWords(Text), [new SearchName(SearchField.Title, environment), new SearchName(SearchField.Group, project.Name)]) is not { } hit
            || !hit.Names.Any(name => name.Name.Field == SearchField.Title))
        {
            yield break;
        }

        var text = UseText.ProjectStage(new ProjectMembership(project.Name, environment));
        var marks = hit.Names.SelectMany(name => Marked(text, name.Name.Text, name.Spans, fromEnd: name.Name.Field == SearchField.Title)).OrderBy(span => span.Start).ToList();
        yield return (new SearchSuggestion(SuggestionKind.Environment, text, Kind(Strings.Environment, project), place: new ProjectStage(project, environment)) { TextMarks = marks }, hit.Score);
    }

    // What a project's row is, and whose where several vaults are searched, as two may hold projects of one name.
    private string Kind(string kind, ProjectRow project) => Scope == SearchScope.AllVaults ? kind + UseText.DetailSeparator + project.Vault.Title : kind;

    // Where the matches in a name lie in the words that show it, at their start or their end; none where showing it changed it.
    private static IReadOnlyList<TextSpan> Marked(string text, string name, IReadOnlyList<TextSpan> spans, bool fromEnd = false)
    {
        var at = fromEnd ? text.Length - name.Length : 0;
        return at >= 0 && string.CompareOrdinal(text, at, name, 0, name.Length) == 0 ? [.. spans.Select(span => span with { Start = span.Start + at })] : [];
    }

    /// <summary>An item as a suggestion while typing: its title with what matched, and on its second line its username, why else it matched and where it is.</summary>
    private SearchSuggestion ItemSuggestion(EntryRow item)
    {
        var (detail, marks) = Detail(item);
        return new(SuggestionKind.Item, item.DisplayName, detail, item: item, handsBack: HandsBack) { TextMarks = item.TitleMarks, DetailMarks = marks };
    }

    /// <summary>
    /// An item's second line, such as "maya@acme.dev · tag work · in Work": its username, which tells same-named accounts apart and which
    /// the search shortcut's promise names items by; the tags, website, field, attachment or notes a search found it by; and where it is, the folder a search found
    /// it in or its place (A13); with what matched marked.
    /// </summary>
    private (string Detail, IReadOnlyList<TextSpan> Marks) Detail(EntryRow item)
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

        // A project's stage tag is no reason to name: its project already says where the item is.
        if (item.Fields.HasFlag(MatchedFields.Tag) && item.Tags.Where(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.None).ToList() is { Count: > 0 } named)
        {
            var tags = item.TagsFound(named);
            Add(tags.Text, tags.Marks);
        }

        if (item.Fields.HasFlag(MatchedFields.Url) && !item.Fields.HasFlag(MatchedFields.Title) && !item.Fields.HasFlag(MatchedFields.Username))
        {
            Add(item.Site, []);
        }

        Add(item.FoundInside.Text, item.FoundInside.Marks);

        if (item.FolderReason.Length > 0)
        {
            Add(item.FolderReason, item.FolderReasonMarks);
        }
        else
        {
            Add(Whereabouts(item), []);
        }

        return (string.Join(UseText.DetailSeparator, parts), marks);
    }

    /// <summary>Where an item is, under its title while typing: its vault across vaults, a variable's stages, its project, "in" its folder, or nothing for No folder.</summary>
    private string Whereabouts(EntryRow item) =>
        Scope == SearchScope.AllVaults && item.VaultName.Length > 0 ? (item.IsVariable ? item.StageLine + UseText.DetailSeparator : string.Empty) + item.VaultName
        : ProjectOf(item) is { } project ? project
        : FolderOf(item) is { Length: > 0 } folder ? UseText.InFolder(folder)
        : string.Empty;

    /// <summary>Where an item is, at the end of its row under Last used: a variable's stages, its project or its folder.</summary>
    private static string PlaceName(EntryRow item) => ProjectOf(item) ?? FolderOf(item);

    private static string? ProjectOf(EntryRow item) => item.IsVariable ? item.StageLine : item.Project.Length > 0 ? EntryNameSanitizer.Sanitize(item.Project).Text : null;

    private static string FolderOf(EntryRow item) => VaultFolders.IsFolder(item.GroupPath) ? VaultFolders.NameOf(item.GroupPath) : string.Empty;

    /// <summary>Top items, while nothing is typed: those the person copied from last, then favorites; an item neither used nor a favorite is none.</summary>
    private IEnumerable<EntryRow> TopItems() =>
        _host.Find(string.Empty, Scope)
            .Where(item => item.CopiedTicks is not null || item.IsFavorite)
            .OrderByDescending(item => item.CopiedTicks ?? long.MinValue)
            .ThenByDescending(item => item.CopyCount)
            .ThenByDescending(item => item.IsFavorite)
            .Take(_topItems);

    /// <summary>Items found by names alone before those with a word found only inside them, each by Core's search score, then by the person's last copy from it.</summary>
    internal static IEnumerable<EntryRow> Ranked(IEnumerable<EntryRow> items) =>
        items.OrderBy(item => item.IsFoundInside)
            .ThenByDescending(item => item.SearchScore)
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
        _choice = ChoiceState.Picked;
        var at = rows.FindIndex(row => row.IsActive);
        var next = at < 0 ? (by > 0 ? 0 : rows.Count - 1) : ((at + by) % rows.Count + rows.Count) % rows.Count;

        Activate(rows[next]);
        Say(rows[next]);
    }

    /// <summary>Return: opens the item, folder or smart group chosen, searches for anything else, or with ⌘ copies the chosen item's password; handing back, copies the chosen item's password.</summary>
    internal async Task ReturnAsync(bool command)
    {
        var active = IsDropdownOpen ? Active : null;

        if ((HandsBack || command) && (await CopyChosenAsync(SearchCopy.Password).ConfigureAwait(true) || command || _choice == ChoiceState.Gone))
        {
            return;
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

    /// <summary>Whether a copy has an item to take: the one highlighted in the open dropdown.</summary>
    internal bool CanCopyChosen => Copied is not null;

    /// <summary>Copies from the item highlighted in the open dropdown; false, copying nothing, where there is none.</summary>
    internal async Task<bool> CopyChosenAsync(SearchCopy what)
    {
        if (Copied is not { Item: { } item })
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
                ForgetChoice();
                _host.Open(suggestion.Item!);
                break;
            case SuggestionKind.Folder or SuggestionKind.SmartGroup or SuggestionKind.Project or SuggestionKind.Environment:
                IsDropdownOpen = false;
                HandsBack = false;
                SetText(string.Empty);
                Query = string.Empty;
                // The search ended here, so what it suggested goes with it.
                ReadSuggestions(Reading.NewSearch);
                _host.Open(suggestion.Place!);
                break;
            case SuggestionKind.Tag or SuggestionKind.Website:
                Run(Text[..SearchQuery.Typing(Text).Start] + suggestion.Writes);
                break;
            case SuggestionKind.SaveSearch:
                IsDropdownOpen = false;
                ForgetChoice();
                _host.SaveSearch();
                break;
            case SuggestionKind.Heading:
                break;
            default:
                Run(suggestion.Writes ?? suggestion.Text);
                break;
        }
    }

    /// <summary>The person's choice was acted on, so the next one starts over.</summary>
    private void ForgetChoice()
    {
        _choice = ChoiceState.Untouched;
        Activate(null);
    }

    /// <summary>A recent search's end button: forgets it.</summary>
    [RelayCommand]
    private void Act(SearchSuggestion suggestion)
    {
        if (suggestion.Kind == SuggestionKind.Recent)
        {
            _host.ForgetSearch(suggestion.Text);
            Refresh(Reading.Change);
        }
    }

    /// <summary>The × is off while there is nothing to clear.</summary>
    private bool CanGo() => GoClears;

    /// <summary>The ×: clears what is typed and the search the list shows.</summary>
    [RelayCommand(CanExecute = nameof(CanGo))]
    private void Go() => Clear();

    [RelayCommand]
    private void ChooseScope(SearchScope scope)
    {
        _choseScope = true;
        _allVaultsStandsIn = false;
        SearchIn(scope, asked: true);
    }

    /// <summary>Searches another scope: the person <paramref name="asked"/> for it, or the one in force is no longer offered, which leaves what is being typed alone.</summary>
    private void SearchIn(SearchScope scope, bool asked)
    {
        if (scope == Scope || !OfferedScopes.Contains(scope))
        {
            return;
        }

        if (!IsSearching)
        {
            Scope = scope;

            if (asked)
            {
                Refresh(Reading.ChosenScope);
            }
            else
            {
                ReadAgainInPlace();
            }

            return;
        }

        // Leave both the list and the scope alone until any draft has been dealt with.
        var query = Query;
        _host.BeforeSearch(() =>
        {
            Scope = scope;

            if (asked)
            {
                RunNow(query, Reading.ChosenScope);
            }
            else
            {
                _host.Run(query, Scope);
                ReadAgainInPlace();
            }
        });
    }

    /// <summary>Searches the list, and keeps the search among recent ones when it found something.</summary>
    internal void Run(string text) => _host.BeforeSearch(() => RunNow(text.Trim(), Reading.NewSearch));

    private void RunNow(string query, Reading reading)
    {
        IsDropdownOpen = false;
        HandsBack = false;
        SetText(query);
        Query = query;

        var found = _host.Run(query, Scope);

        // The menu is made again for the search now in effect, so ↓ or the next focus offers Save this search; it stays closed until then.
        ReadSuggestions(reading);
        _said = null;
        Announcement = UseText.Results(found);

        if (found > 0 && query.Length > 0)
        {
            _host.RememberSearch(query);
        }
    }

    /// <summary>× or Escape: the list shows its place again.</summary>
    internal void Clear()
    {
        if (IsSearching)
        {
            _host.BeforeSearch(ClearNow);
            return;
        }

        ClearNow();
    }

    private void ClearNow()
    {
        SetText(string.Empty);
        Query = string.Empty;
        _host.Run(string.Empty, Scope);
        Refresh(Reading.NewSearch);
    }

    private async Task CopyAsync(EntryRow item, SearchCopy what)
    {
        var handsBack = HandsBack;

        if (await _host.CopyAsync(item, what).ConfigureAwait(true) && handsBack)
        {
            HandsBack = false;
            IsDropdownOpen = false;
            SetText(Query);
            ReadSuggestions(Reading.NewSearch);
            _host.HandBackAfterSearch();
        }
    }
}
