using System.Collections.Concurrent;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// The Entries screen: each vault's items as one list, searchable, arranged in sections, and one entry's detail.
/// </summary>
/// <remarks>
/// <para>
/// <b>Everything here is rebuilt from the vault rather than cached across a lock.</b>
/// <see cref="ShellViewModel"/> disposes its content on every navigation and on every lock, so this
/// object's lifetime is bounded by an open vault.
/// </para>
/// <para>
/// <b>Only Move to folder moves an item.</b> An item keeps the group the file holds it in, which the CLI, search and agents read;
/// grouping by folder only shows it, and a move, from Move to folder or a drag onto a folder, says when it changes which agents
/// see the item. What must not be duplicated is a <em>rule</em> — where an entry lives, what a name may contain — and those stay in
/// <see cref="EntryNameSanitizer"/>, <see cref="VaultFolders"/> and the core's own addressing.
/// </para>
/// </remarks>
internal sealed partial class EntriesViewModel : ObservableObject, IDisposable, IHoldsDraft
{
    private readonly AppVaultSession _session;
    private IReadOnlyList<AppVaultSession> _alsoListed;
    private readonly Func<AppVaultSession, string> _titleOf;

    // Whether rows name their vault even with one listed, as while a search of the open vaults stands in for a locked one.
    private readonly bool _namesVault;
    private readonly ClipboardCountdown _clipboard;

    private IReadOnlyList<EntryRow> _all = [];
    private IReadOnlyList<EntryRow>? _sorted;
    private TableOrder? _sortedBy;
    private readonly EntryActivitySource? _activity;
    private readonly IWebLauncher? _web;
    private readonly Action<Action>? _post;
    private readonly IVaultFilePicker? _picker;
    private EntryName? _selection;
    private AppVaultSession? _selectionVault;
    private EntryName? _pinned;
    private AppVaultSession? _pinnedVault;
    private EntryDetailViewModel? _detail;
    private string _search = string.Empty;
    private string? _matchedQuery;
    private Dictionary<(AppVaultSession Vault, string Uuid, EntryName Name), EntryMatch> _matches = [];
    private Undoable? _undo;
    private NewItemViewModel? _newItem;

    internal EntriesViewModel(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        EntryActivitySource? activity = null,
        IWebLauncher? web = null,
        Action<Action>? post = null,
        IVaultFilePicker? picker = null,
        TableState? table = null,
        IReadOnlyList<AppVaultSession>? alsoListed = null,
        Func<AppVaultSession, string>? titleOf = null,
        bool namesVault = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);

        _session = session;
        _alsoListed = [.. (alsoListed ?? []).Where(other => !ReferenceEquals(other, session))];
        _titleOf = titleOf ?? (_ => string.Empty);
        _namesVault = namesVault;
        _clipboard = clipboard;
        _activity = activity;
        _web = web;
        _post = post;
        _picker = picker;

        Table = table ?? TableStates.NewItems();
        Table.OrderChanged += OnOrderChanged;

        BeginAddCommand = _session.Changes.Command(BeginAdd, () => !IsAdding);
        BeginAddOfKindCommand = _session.Changes.Command<ItemTemplate>(BeginAddOfKind, _ => !IsAdding);
        DeleteCommand = new AsyncRelayCommand(
            DeleteOrAskAsync,
            () => Selected is not null && !IsConfirmingDelete && ChosenCanChange);
        ConfirmDeleteCommand = new AsyncRelayCommand(() => DeleteAsync(_asked), () => IsConfirmingDelete);
        CancelDeleteCommand = new RelayCommand(
            () => IsConfirmingDelete = false,
            () => IsConfirmingDelete);

        DuplicateCommand = new AsyncRelayCommand(DuplicateAsync, () => Selected is not null && ChosenCanChange);

        foreach (var listed in ListedVaults)
        {
            FollowVault(listed);
        }

        Reload();

        if (_activity is not null)
        {
            _activity.Changed += OnActivity;
            ApplyActivity();
        }
    }

    private void FollowVault(AppVaultSession listed)
    {
        listed.Edited += OnVaultEdited;
        listed.Used += OnUsed;
        listed.WriteEnded += OnWriteEnded;

        foreach (var command in (IRelayCommand[])[DeleteCommand, DuplicateCommand, MoveToCommand, NewFolderForChosenItemsCommand, BeginMoveCommand, UndoCommand])
        {
            listed.Changes.Follow(command);
        }
    }

    /// <summary>How many days before a certificate expires its row warns, as Settings › General sets it.</summary>
    internal Func<int>? CertificateWarningDays { get; init; }

    private int WarnDays => CertificateWarningDays?.Invoke() ?? Core.Settings.AppSettings.DefaultCertificateWarningDays;

    /// <summary>Which of the vault's places the list shows: every item, one kind of them, a folder's or a smart group's.</summary>
    internal ItemPlace Place
    {
        get => _place;
        set => Show(value, _folder, _smartGroup);
    }

    private ItemPlace _place;
    private string? _folder;
    private SmartGroup? _smartGroup;
    private HashSet<string> _smartMatches = new(StringComparer.Ordinal);

    /// <summary>The group path of the folder the list shows while <see cref="Place"/> is <see cref="ItemPlace.Folder"/>; set before the place when the screen is made.</summary>
    internal string? Folder
    {
        get => _folder;
        init => _folder = value;
    }

    /// <summary>The smart group the list shows while <see cref="Place"/> is <see cref="ItemPlace.Smart"/>; set before the place when the screen is made.</summary>
    internal SmartGroup? SmartGroup
    {
        get => _smartGroup;
        init => _smartGroup = value;
    }

    /// <summary>Lists one of the vault's places: a kind's, a folder's by its group path or a smart group's.</summary>
    internal void Show(ItemPlace place, string? folder = null, SmartGroup? smartGroup = null)
    {
        folder = place == ItemPlace.Folder ? folder : null;
        smartGroup = place == ItemPlace.Smart ? smartGroup : null;

        if (_place == place && string.Equals(_folder, folder, StringComparison.Ordinal) && Equals(_smartGroup, smartGroup))
        {
            return;
        }

        _place = place;
        _folder = folder;
        _smartGroup = smartGroup;
        ReadSmartMatches();
        OnPropertyChanged(nameof(Place));
        OnPropertyChanged(nameof(OrderChoices));
        OnPropertyChanged(nameof(ListTitle));
        OnPropertyChanged(nameof(ListEmptyNote));
        OnPropertyChanged(nameof(ListEmptyIsVaultEmpty));
        OnPropertyChanged(nameof(ListEmptyOffersNothing));
        OnPropertyChanged(nameof(ShowsListMenus));
        OnPropertyChanged(nameof(ShowsKindMenu));
        OnPropertyChanged(nameof(ListCount));
        _pinned = null;
        Filter();
        ClosePaneTheListHid();
    }

    /// <summary>Reads which of the vault's items meet the smart group shown, through Core's rule; none for any other place.</summary>
    private void ReadSmartMatches()
    {
        _smartMatches = new(StringComparer.Ordinal);

        using var read = _session.Read();

        if (_smartGroup is not { } group || read.Vault is not { } vault)
        {
            return;
        }

        var now = _session.Clock.GetLocalNow();
        _smartMatches.UnionWith(SmartGroups.ItemsOf(vault, SmartGroups.Searches(group)).Where(item => SmartGroups.Matches(group, item, now, _session.Clock.LocalTimeZone)).Select(item => item.Name.Uuid!));
    }

    /// <summary>The vault's title, which the item's kind line and the list's header name.</summary>
    internal string VaultTitle { get; init; } = string.Empty;

    /// <summary>The title of the open item's vault, which the pane's kind line names.</summary>
    internal string ItemVaultTitle => ListsSeveralVaults && _selectionVault is { } vault ? _titleOf(vault) : VaultTitle;

    /// <summary>Whether the list holds the items of several vaults, as Favorites, Shared with me and a search of All vaults do, each row naming its vault.</summary>
    internal bool ListsSeveralVaults => _alsoListed.Count > 0;

    private bool NamesVaults => ListsSeveralVaults || _namesVault;

    /// <summary>The vault the list is of, whose items come first and which New item adds to.</summary>
    internal AppVaultSession Home => _session;

    /// <summary>The vaults whose items the list holds, this one first.</summary>
    private IEnumerable<AppVaultSession> ListedVaults => [_session, .. _alsoListed];

    /// <summary>The vaults whose items the list holds, this one first, which a lock of any of them makes the shell read again.</summary>
    internal IReadOnlyList<AppVaultSession> Vaults => [.. ListedVaults];

    /// <summary>Lists other vaults beside this one from now on, reading the list again and leaving an open form as it is typed.</summary>
    /// <param name="others">The unlocked vaults to list after this one.</param>
    internal void ListBeside(IReadOnlyList<AppVaultSession> others)
    {
        ArgumentNullException.ThrowIfNull(others);

        foreach (var listed in _alsoListed)
        {
            listed.Edited -= OnVaultEdited;
            listed.Used -= OnUsed;
            listed.WriteEnded -= OnWriteEnded;
            LetGoOfRowsOf(listed);
        }

        _alsoListed = [.. others.Where(other => !ReferenceEquals(other, _session))];

        foreach (var listed in _alsoListed)
        {
            FollowVault(listed);
        }

        if (_undo is { Vault.IsUnlocked: false })
        {
            Offer(null, null);
        }

        OnPropertyChanged(nameof(ListsSeveralVaults));

        if (Detail is not { IsEditing: true })
        {
            Reload();
            return;
        }

        // The edited item can be renamed or gone in what the list now reads, which its pane takes in once the edit closes.
        ReadRows();
        ApplyActivity();
        _changeHeldOff = true;
    }

    /// <summary>The vault a row's item is in.</summary>
    private AppVaultSession SessionOf(EntryRow row) => row.Vault ?? _session;

    /// <summary>The vault of the open item when <paramref name="item"/> names it, UUID and all, or null.</summary>
    internal AppVaultSession? VaultOfOpen(EntryName item) =>
        Detail?.Name is { } open && open == item && string.Equals(open.Uuid, item.Uuid, StringComparison.Ordinal) ? _selectionVault : null;

    /// <summary>Whether a row's item is in this screen's own vault, which the list's forms change.</summary>
    private bool IsHome(EntryRow row) => ReferenceEquals(SessionOf(row), _session);

    private bool SameVault(EntryRow row, AppVaultSession? vault) => vault is null || ReferenceEquals(SessionOf(row), vault);

    private bool IsSelected(EntryRow row) => row.Is(_selection) && SameVault(row, _selectionVault);

    /// <summary>Whether the list finds project variables with no search typed, as the search field's own list does.</summary>
    internal bool FindsVariables
    {
        get => _findsVariables;
        init
        {
            _findsVariables = value;
            Filter();
        }
    }

    private readonly bool _findsVariables;

    /// <summary>Whether the list shows All items or a kind of them, which leave out the project variables that their projects and search list.</summary>
    private bool LeavesOutVariables => !IsSearching && !FindsVariables && Place is not (ItemPlace.Favorites or ItemPlace.Shared or ItemPlace.Folder or ItemPlace.Smart);

    /// <summary>Whether All items is empty only because every item of the vault is a project variable.</summary>
    private bool HoldsOnlyVariables => Place == ItemPlace.All && LeavesOutVariables && _all.Count > 0 && _all.All(row => row.IsVariable);

    /// <summary>What the list header names, which is what the search covers: the place showing.</summary>
    internal string ListTitle => IsSearching ? Strings.SearchResults : Place switch
    {
        ItemPlace.Folder => VaultFolders.NameOf(_folder ?? string.Empty),
        ItemPlace.Smart => EntryNameSanitizer.Sanitize(_smartGroup?.Name ?? string.Empty).Text,
        _ => ItemPlaces.Title(Place),
    };

    /// <summary>How the list is sorted and sized.</summary>
    internal TableState Table { get; }

    /// <summary>What matches the search and the place, in the table's order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListedRows), nameof(ListCount), nameof(ShowsListMenus), nameof(ShowsKindMenu), nameof(ShowsListEmpty), nameof(ShowsPlaceholder), nameof(Selected), nameof(DeletePrompt))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand), nameof(DuplicateCommand))]
    internal partial IReadOnlyList<EntryRow> Rows { get; private set; } = [];

    /// <summary>How many items the list shows, beside its title, as the sidebar counts a place; empty while a place other than Favorites shows none of the vault's items.</summary>
    internal string ListCount => Rows.Count > 0 || IsSearching || !ShowsKindMenu ? Rows.Count.ToString(CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>Whether the header offers its menus to sort, group and narrow the list: not while All items has nothing of the vault's to list, nor while a search found nothing of any kind.</summary>
    internal bool ShowsListMenus => !ListEmptyIsVaultEmpty && !HoldsOnlyVariables && !(IsSearching && Rows.Count == 0 && _kind == ItemPlace.All);

    /// <summary>Whether the header offers All kinds too: not over Favorites while nothing is starred, unless a kind already narrows it.</summary>
    internal bool ShowsKindMenu => ShowsListMenus && !(Place == ItemPlace.Favorites && Rows.Count == 0 && _kind == ItemPlace.All);

    /// <summary>Whether the list has nothing to show, not even the item being made, so it says why instead of standing blank.</summary>
    internal bool ShowsListEmpty => Rows.Count == 0 && !IsAdding && _session.Unlocked is not null;

    /// <summary>Why the list is empty: nothing matched the filter, or there is nothing where it is looking.</summary>
    internal string ListEmptyNote =>
        Search.Trim() is { Length: > 0 } query
            ? UseText.NoResultsFor(DisplayTextSanitizer.Sanitize(query, 64).Text)
            : Place == ItemPlace.Favorites
                ? Strings.NoFavoritesYet
            : Place == ItemPlace.Shared
                ? Strings.NoSharedItemsYet
            : Place == ItemPlace.Smart
                ? Strings.NoItemsMatchThisSavedSearch
            : Place != ItemPlace.All
                ? UseText.NoItemsIn(ListTitle)
            : HoldsOnlyVariables
                ? Strings.OnlyProjectVariables
                : Strings.NoItemsYet;

    /// <summary>Whether a search found nothing, and searching every open vault is no wider, so clearing it is the next step.</summary>
    internal bool ListEmptyOffersClearSearch => IsSearching && !ListEmptyOffersAllVaults;

    /// <summary>Whether a search found nothing and other vaults are open that it left out.</summary>
    internal bool ListEmptyOffersAllVaults => IsSearching && WidenSearch?.Invoke() is not null && _scope != SearchScope.AllVaults;

    /// <summary>What runs the search in every open vault, read at each use since vaults open and lock; null while there is no other to search.</summary>
    internal Func<Action?>? WidenSearch { get; init; }

    /// <summary>Another vault opened, locked or closed, so what an empty search offers may have changed.</summary>
    internal void OpenVaultsChanged()
    {
        OnPropertyChanged(nameof(ListEmptyOffersAllVaults));
        OnPropertyChanged(nameof(ListEmptyOffersClearSearch));
    }

    /// <summary>Clears the search box, which the shell owns.</summary>
    internal Action? ClearSearchBox { get; set; }

    internal Generators Generators { get; init; } = new();

    /// <summary>Hides any value on screen before the open item is read again; the shell's.</summary>
    internal Action? EndReveals { get; init; }

    [RelayCommand]
    private void SearchAllVaults() => WidenSearch?.Invoke()?.Invoke();

    [RelayCommand]
    private void ClearSearch() => ClearSearchBox?.Invoke();

    /// <summary>
    /// Whether the list is empty because the vault holds no item at all, as a new one does, so it offers
    /// the two ways to a first item, New item and Import, and no menu to sort or narrow it.
    /// </summary>
    internal bool ListEmptyIsVaultEmpty => TotalCount == 0 && !IsSearching && Place == ItemPlace.All;

    /// <summary>The empty list's line stands with no link under it, as in Favorites with nothing starred.</summary>
    internal bool ListEmptyOffersNothing => !ListEmptyIsVaultEmpty && !IsSearching;

    /// <summary>The search box.</summary>
    /// <remarks>
    /// <para>
    /// <b>The matching happens in <see cref="Vault.Search"/>, not here.</b> A query covers titles, group
    /// paths, usernames, URLs and the entry's own tags, and core returns names, a
    /// <see cref="MatchedFields"/> and the tags matched, so the rule for what a query may reach is
    /// core's alone.
    /// </para>
    /// <para>
    /// A password, a note and a custom field cannot be searched: core never reads them, so a query is
    /// never a way to confirm a secret without opening the entry that holds it.
    /// </para>
    /// </remarks>
    internal string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value))
            {
                OnPropertyChanged(nameof(IsSearching));
                OnPropertyChanged(nameof(ListTitle));
                OnPropertyChanged(nameof(ListEmptyNote));
                OnPropertyChanged(nameof(ListEmptyOffersClearSearch));
                OnPropertyChanged(nameof(ListEmptyOffersAllVaults));
                OnPropertyChanged(nameof(ListEmptyIsVaultEmpty));
                OnPropertyChanged(nameof(ListEmptyOffersNothing));
                OnPropertyChanged(nameof(ShowsListMenus));
                OnPropertyChanged(nameof(ShowsKindMenu));
                OnPropertyChanged(nameof(ListCount));
                // A new query is a new question, so an entry held in the list by the last one stops
                // being held by this one.
                _pinned = null;
                ReturnToList();
                Filter();

                if (_search.Trim().Length == 0)
                {
                    ForgetReveals();
                }

                ChooseFirstMatchForHidden();
            }
        }
    }

    /// <summary>The pane shows only what the list does, so a query that hides the chosen item chooses its first match instead, and closes the pane when nothing matches.</summary>
    private void ChooseFirstMatchForHidden()
    {
        if (_selection is null || Rows.Any(IsSelected))
        {
            return;
        }

        if (!IsAdding && FirstDrawn() is { } first)
        {
            MoveSelection(first.Name, SessionOf(first));
        }
        else
        {
            Select(null);
        }
    }

    /// <summary>A search asks for the list, so a new item's form holding nothing to lose gives way to it; the shell has already asked about one that does.</summary>
    private void ReturnToList()
    {
        if (IsAdding && PaneDraft is null)
        {
            NewItem = null;
        }
    }

    /// <summary>The pane shows only what the list does, so the place just chosen closes an item it hid.</summary>
    private void ClosePaneTheListHid()
    {
        if (_selection is not null && !Rows.Any(IsSelected))
        {
            Select(null);
        }
    }

    /// <summary>The selected row, or null.</summary>
    /// <remarks>
    /// <para>
    /// <b>Held as the name that reaches the item rather than as the row object, so what the list does to its rows
    /// does not decide the selection.</b> The list writes null back into this property whenever the
    /// row it had selected leaves <see cref="Rows"/>. A null from the list is therefore ignored;
    /// <see cref="Select"/> is how the selection is deliberately dropped or moved: by a query or place that
    /// hides it, <see cref="Dispose"/>, the locked branch of <see cref="Reload"/> and a completed delete.
    /// </para>
    /// <para>
    /// The getter looks the row up in the current list, so an equal row selected again is the same
    /// value and the list highlights it the moment it comes back.
    /// </para>
    /// <para>
    /// A variable opened beside a list that leaves it out is selected with no row of its own there: a
    /// row put in while it is open and taken out at the next choice would move the rows under that choice.
    /// </para>
    /// <para>
    /// While the add form stands in the pane's place no row is selected, so the list does not
    /// highlight an entry the pane is not showing; choosing one closes the form.
    /// </para>
    /// </remarks>
    internal EntryRow? Selected
    {
        get => IsAdding ? null : OpenRow;
        set
        {
            // The list writes the row it was just told to show, which is no choice to act on.
            if (value is not { } row || (!IsAdding && IsSelected(row)))
            {
                return;
            }

            if (PaneDraft is { } draft && AskDiscard is { } ask)
            {
                ask(draft, () => MoveSelection(row.Name, SessionOf(row)), () => OnPropertyChanged(nameof(Selected)));
                return;
            }

            MoveSelection(row.Name, SessionOf(row));
        }
    }

    /// <summary>The open item where the list holds it: its row, or a variable's own where the list leaves variables out.</summary>
    private EntryRow? OpenRow => _selection is null
        ? null
        : Rows.FirstOrDefault(IsSelected) ?? (LeavesOutVariables ? _all.FirstOrDefault(row => row.IsVariable && IsSelected(row)) : null);

    private bool _changeHeldOff;

    private bool HoldsChangesOff => UnsavedDraft is not null || Detail is { IsEditing: true };

    private void MoveSelection(EntryName name, AppVaultSession vault)
    {
        if (IsAdding)
        {
            CloseAdd();
        }

        Select(name, vault);
        ShowHeldChange();
    }

    /// <summary>How this screen asks "Discard …?" before choosing a row loses a draft; the shell's, or none to lose it unasked.</summary>
    internal Action<string, Action, Action?>? AskDiscard { get; init; }

    /// <summary>What times the item pane's Hide a revealed value after.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <inheritdoc/>
    public string? UnsavedDraft => PaneDraft;

    /// <inheritdoc/>
    public bool HoldsUnsavedIn(AppVaultSession vault) => ((IItemForm?)_newItem)?.HoldsUnsavedIn(vault) == true || ((IItemForm?)Detail)?.HoldsUnsavedIn(vault) == true;

    // What choosing another row would lose.
    private string? PaneDraft => _newItem?.UnsavedDraft ?? Detail?.UnsavedDraft;

    internal Func<string?> NewItemDraft => () => _newItem?.UnsavedDraft;

    /// <summary>
    /// Whether the delete confirmation is showing.
    /// </summary>
    /// <remarks>
    /// A second click rather than a modal, and the one place in this screen where
    /// <c>KpDanger</c> appears — <c>Tokens.axaml</c> reserves it for exactly this. In a vault with
    /// a recycle bin the entry can be recovered; in one whose owner turned the bin off it cannot,
    /// and <see cref="DeletePrompt"/> says which vault this is rather than guessing.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeletePrompt), nameof(DeleteAction))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand), nameof(ConfirmDeleteCommand), nameof(CancelDeleteCommand))]
    internal partial bool IsConfirmingDelete { get; private set; }

    /// <summary>What the confirmation asks, which only a vault with its Trash turned off asks, since there a delete is for good.</summary>
    internal string DeletePrompt => Asked switch
    {
        [] => string.Empty,
        [var row] => $"Delete {row.SentenceName} forever?",
        var several => UseText.DeleteItemsForeverQuestion(several.Count),
    };

    /// <summary>The confirmation's action, named for how many items it erases.</summary>
    internal string DeleteAction => UseText.DeleteItemsForever(Asked.Count);

    private IReadOnlyList<EntryRow> Asked => IsConfirmingDelete ? _asked : Chosen;

    /// <summary>The list's sorts: each of its columns, and which way the one in force runs.</summary>
    internal IReadOnlyList<SortChoice> SortChoices => Table.SortChoices;

    /// <summary>A sort from the list's Recent menu: its column, run its own way, or as it runs while it is in force.</summary>
    [RelayCommand]
    private void SortBy(string column) => Table.Choose(column);

    /// <summary>The Recent menu's Ascending or Descending: the sort in force, run that way.</summary>
    [RelayCommand]
    private void RunSort(bool descending) => Table.Run(descending);

    /// <summary>The way back from an item that stands in the list's place, asking first about a draft it would lose.</summary>
    [RelayCommand]
    private void CloseItem()
    {
        if (PaneDraft is { } draft && AskDiscard is { } ask)
        {
            ask(draft, DropPane, static () => { });
            return;
        }

        DropPane();
    }

    private void DropPane()
    {
        NewItem = null;
        Select(null);
    }

    /// <summary>Find asks for the search, so a comparison gives way and, where the detail stands in the list's place, the item closes too.</summary>
    /// <param name="listIsHidden">Whether the view is showing the detail in the list's place.</param>
    internal void MakeSearchReachable(bool listIsHidden)
    {
        if (listIsHidden)
        {
            CloseItem();
        }

        ReturnToList();
    }

    /// <summary>Whether an item or the new-item form stands in the detail's place, so a width that cannot hold both shows it instead of the list.</summary>
    internal bool HasOpenPane => _detail is not null || IsAdding;

    /// <summary>The selected entry's fields, or null when nothing is selected.</summary>
    internal EntryDetailViewModel? Detail
    {
        get => _detail;
        private set
        {
            var previous = _detail;

            if (previous is not null)
            {
                previous.PropertyChanged -= OnDetailChanged;
                previous.ListedFactsChanged -= OnListedFactsChanged;
                previous.Renamed -= FollowRenamed;
                previous.OpenRequested -= OpenOther;
                previous.AddUserRequested -= AddUserOn;
            }

            if (value is not null)
            {
                value.PropertyChanged += OnDetailChanged;
                value.ListedFactsChanged += OnListedFactsChanged;
                value.Renamed += FollowRenamed;
                value.OpenRequested += OpenOther;
                value.AddUserRequested += AddUserOn;
            }

            if (SetProperty(ref _detail, value))
            {
                OnPropertyChanged(nameof(HasOpenPane));
                OnPropertyChanged(nameof(ShowsPlaceholder));
                OnPropertyChanged(nameof(OffersRowCopy));
                // Disposed on the way out, not left to a collection: it holds a username, a URL and
                // a notes field read from an open vault, and the lock has to mean something.
                LetGo(previous);
            }
        }
    }

    /// <summary>Whether Return on the chosen row copies its password: one item is chosen, and the pane beside the list shows it holding one.</summary>
    internal bool OffersRowCopy => _detail is { HasPassword: true, IsEditing: false } && Chosen.Count == 1;

    /// <summary>Copies the chosen item's password from its row, as the pane's own Copy does.</summary>
    [RelayCommand(CanExecute = nameof(CanCopyRow))]
    private void CopyRow(EntryRow? row) => _detail?.CopyPasswordCommand.Execute(null);

    private bool CanCopyRow(EntryRow? row) => OffersRowCopy && row is not null && ReferenceEquals(row, Selected) && row.Is(_detail!.Name);

    /// <summary>Whether the pane's place says to choose an entry: nothing is open and nothing is being made.</summary>
    internal bool ShowsPlaceholder => _detail is null && !IsAdding && Rows.Count > 0;

    /// <summary>A calm sentence when something did not work, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    internal partial string? Error { get; private set; }

    internal bool HasError => Error is not null;

    [RelayCommand]
    private void DismissError() => Error = null;

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    private void ReportAttachment(string message, bool saved, AppVaultSession session)
    {
        if (saved && SavedCopy is { } warning)
        {
            warning(message, session);
        }
        else
        {
            Toast?.Invoke(message, ToastTone.Information);
        }
    }

    /// <summary>What the last deletion did, or null.</summary>
    /// <remarks>
    /// Reported after the act, from the outcome core returned, so a vault whose recycle bin was
    /// switched off between the confirmation and the deletion cannot make this line wrong. The CLI
    /// says the same thing for the same reason.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    internal partial string? Notice { get; private set; }

    internal bool HasNotice => Notice is not null;

    /// <summary>What the notice names where that is a machine name, which it draws in the monospace.</summary>
    [ObservableProperty]
    internal partial string? NoticeMachineName { get; private set; }

    /// <summary>Whether the last deletion can still be taken back from here.</summary>
    internal bool CanUndo => _undo is { } last && (last.Vault ?? _session).Changes.Allowed;

    /// <summary>Whether the last change was a delete, which the notice's Restore link puts back.</summary>
    internal bool OffersRestore => _undo is { Restores: true };

    /// <summary>Whether the notice offers Undo for the last change, as a field's deletion does.</summary>
    internal bool OffersUndoLink => _undo is { Restores: false, Linked: true };

    /// <summary>Whether the notice shows Undo's key beside its Restore or Undo, which the same key does.</summary>
    internal bool OffersUndoKey => OffersRestore || OffersUndoLink;

    /// <summary>Whether the notice reports a deletion, an item moved to Trash or a field deleted, which it marks with the trash, not the check.</summary>
    internal bool NoticeIsDeletion => _undo is { Restores: true } or { Deletes: true };

    /// <summary>How many entries the vault holds, for the empty state.</summary>
    internal int TotalCount => _all.Count;

    /// <summary>Whether the add form is showing.</summary>
    internal bool IsAdding => _newItem is not null;

    /// <summary>The New item form while it is open.</summary>
    internal NewItemViewModel? NewItem
    {
        get => _newItem;
        private set
        {
            var old = _newItem;

            if (SetProperty(ref _newItem, value))
            {
                if (old is not null)
                {
                    old.PropertyChanged -= OnNewItemChanged;
                }

                if (value is not null)
                {
                    value.PropertyChanged += OnNewItemChanged;
                    value.Created = created => ShowCreated(value, created);
                }

                _newRow = null;
                OnPropertyChanged(nameof(IsAdding));
                OnPropertyChanged(nameof(Selected));
                OnPropertyChanged(nameof(ListedRows));
                OnPropertyChanged(nameof(ListSelection));
                OnPropertyChanged(nameof(HasOpenPane));
                OnPropertyChanged(nameof(ShowsPlaceholder));
                OnPropertyChanged(nameof(DeletePrompt));
                OnPropertyChanged(nameof(ShowsListEmpty));
                BeginAddCommand.NotifyCanExecuteChanged();
                BeginAddOfKindCommand.NotifyCanExecuteChanged();
                CancelAddCommand.NotifyCanExecuteChanged();
                DeleteCommand.NotifyCanExecuteChanged();
                DuplicateCommand.NotifyCanExecuteChanged();

                LetGo(old);
            }
        }
    }

    private bool _handsOver;
    private bool _disposed;

    /// <summary>Whether the list is over and holds nothing.</summary>
    internal bool IsClosed => _disposed;

    /// <summary>The form open over the list, New item or the open item's Edit, or null.</summary>
    internal IItemForm? OpenForm => (IItemForm?)_newItem ?? (Detail is { IsEditing: true } editing ? editing : null);

    /// <summary>Keeps a form left while it is being saved, so a save that fails brings it back; none closes it at once.</summary>
    internal Action<IItemForm>? KeepUntilSaved { get; init; }

    // Closed, a form or a pane drops what it holds, unless another screen shows it next or its save may still need it.
    private void LetGo(IItemForm? form)
    {
        if (form is null || _handsOver)
        {
            return;
        }

        if (KeepUntilSaved is { } keep && form is { IsWriting: true, IsLockedOut: false })
        {
            keep(form);
        }
        else
        {
            form.Dispose();
        }
    }

    /// <summary>Lets go of the open form with what is typed in it, for <see cref="TakeOver"/> to show on the screen that replaces this one; null where another vault's lock would lose nothing.</summary>
    internal IItemForm? HandOver()
    {
        if (OpenForm is not { OutlivesAnotherVaultsLock: true } form)
        {
            return null;
        }

        _handsOver = true;

        if (IsAdding)
        {
            NewItem = null;
        }
        else
        {
            Select(null);
        }

        _handsOver = false;
        return form;
    }

    /// <summary>Whether the form can show beside this list: New item only in the vault it adds to, an Edit in any the list holds.</summary>
    internal bool CanShow(IItemForm form) => form is NewItemViewModel ? ReferenceEquals(form.SavesIn, _session) : ListedVaults.Contains(form.SavesIn);

    /// <summary>Shows a form another screen handed over, or one whose save failed after it was left, as it was typed.</summary>
    internal void TakeOver(IItemForm form)
    {
        ArgumentNullException.ThrowIfNull(form);

        if (form is NewItemViewModel adding)
        {
            adding.MoveTo(_clipboard, Toast);
            NewItem = adding;
            return;
        }

        var pane = (EntryDetailViewModel)form;
        pane.MoveTo(_clipboard, message => Error = message, moved => Reselect(moved, pane.SavesIn));
        Connect(pane, pane.SavesIn);
        Error = null;
        Select(pane.Name, pane.SavesIn, pane);
        HoldInList();

        // What another program or a terminal changed since the edit opened shows once it closes.
        _changeHeldOff = true;
    }

    // A form being saved is not cancelled: its item may already be written, and its fields are being read.
    private bool CanCancelAdd => _newItem is { IsSaving: false };

    private void OnNewItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NewItemViewModel.IsSaving))
        {
            CancelAddCommand.NotifyCanExecuteChanged();
        }

        // The list's row names the kind being made, which a kind switch changes.
        if (e.PropertyName == nameof(NewItemViewModel.SelectedTemplate))
        {
            _newRow = null;
            OnPropertyChanged(nameof(ListedRows));
            OnPropertyChanged(nameof(ListSelection));
        }
    }

    private NewItemRow? _newRow;

    /// <summary>The list's row for the item being made, at the top of the list while its form is open, or null.</summary>
    internal NewItemRow? NewRow => _newItem?.SelectedTemplate is { } kind ? _newRow ??= new NewItemRow(UseText.NewOfKind(kind.Label), kind.Icon) : null;

    /// <summary>What the list shows chosen: the item being made while its form is open, else the selected row, or none while it leaves that item out; choosing a row chooses it.</summary>
    internal object? ListSelection
    {
        get => (object?)NewRow ?? (IsAdding ? null : Rows.FirstOrDefault(IsSelected));
        set
        {
            if (value is EntryRow row)
            {
                Selected = row;
            }
        }
    }

    private void OnDetailChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EntryDetailViewModel.HasPassword) or nameof(EntryDetailViewModel.IsViewing))
        {
            OnPropertyChanged(nameof(OffersRowCopy));
        }
    }

    /// <summary>Copies the chosen items, each beside itself under a new title, and selects the open one's copy.</summary>
    internal AsyncRelayCommand DuplicateCommand { get; }

    /// <summary>Shows a toast, such as the vault a new item was saved in.</summary>
    internal Action<string, ToastTone>? Toast { get; init; }

    internal Action<string, AppVaultSession>? SavedCopy { get; init; }

    /// <summary>An empty list's New item: the form of the kind the list is narrowed to, or a login's where it holds every kind.</summary>
    internal RelayCommand BeginAddCommand { get; }

    /// <summary>Opens the form of the template it is given.</summary>
    internal RelayCommand<ItemTemplate> BeginAddOfKindCommand { get; }

    /// <summary>Whether several vaults are open, so a new item names the one it goes to; the shell says, and alone there is no other.</summary>
    internal Func<bool>? AddsToOneOfSeveralVaults { get; init; }

    /// <summary>Asks for confirmation. It does not delete.</summary>
    internal AsyncRelayCommand DeleteCommand { get; }

    /// <summary>Deletes, having been confirmed.</summary>
    internal AsyncRelayCommand ConfirmDeleteCommand { get; }

    internal RelayCommand CancelDeleteCommand { get; }

    /// <summary>Reads the vault again, keeping the selection if it survived, and holding it in a list that no longer holds it.</summary>
    internal void Reload() => ReadList(holdsOpenItem: true);

    private void ReadList(bool holdsOpenItem)
    {
        if (_session.Unlocked is null)
        {
            _all = [];
            _readAhead.Clear();
            _sorted = null;
            Rows = [];
            Select(null);
            Forget();

            // A half-entered password is as much a secret as a stored one, and the screen is about
            // to be disposed anyway. Closing the form here disposes it on whichever path runs.
            NewItem = null;
            return;
        }

        var wanted = _selection;
        var wantedVault = _selectionVault;
        ReadRows();

        if (holdsOpenItem || OpenRow is not null)
        {
            SelectIfListed(wanted, wantedVault);
        }
        else
        {
            Select(null);
        }

        TellPaneAboutItsName(Detail);
        ApplyActivity();
    }

    /// <summary>Reads the list's rows again from the vaults it holds, leaving the open item's pane alone.</summary>
    private void ReadRows()
    {
        _all = [.. RowsOf(_session), .. _alsoListed.SelectMany(RowsOf)];
        _sorted = null;
        CountCertificateDays();
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ListEmptyIsVaultEmpty));
        OnPropertyChanged(nameof(ListEmptyOffersNothing));
        OnPropertyChanged(nameof(ShowsListMenus));
        OnPropertyChanged(nameof(ShowsKindMenu));
        OnPropertyChanged(nameof(ListCount));
        OnPropertyChanged(nameof(ListEmptyNote));

        // The vault changed underneath, so an answer about the old one is not an answer about this.
        _matchedQuery = null;
        ReadSmartMatches();

        Filter();
        ApplyAttention();
    }

    /// <summary>Counts the days before each certificate expires, for every row and the open item at one time: as the list is read and as an item opens, since a window can stay open for days.</summary>
    private void CountCertificateDays()
    {
        var now = _session.Clock.GetUtcNow();

        // Rows holds rows of _all, or a query's copies of them.
        foreach (var row in _all.Concat(Rows))
        {
            row.CountCertificateDays(now);
        }

        Detail?.CountCertificateDays(now);
    }

    /// <summary>One vault's items as the list's rows, naming the vault where the list holds several or is asked to; names and times, never a value.</summary>
    private List<EntryRow> RowsOf(AppVaultSession session)
    {
        using var read = session.Read();

        if (read.Vault is not { } vault)
        {
            LetGoOfRowsOf(session);
            return [];
        }

        var drawn = _drawn[session] = DrawnFor(session);
        var shown = ReferenceEquals(session, _taken?.Session) ? _taken?.Ahead.Read : null;

        // The next write's own reading stays for the change it shows.
        if (shown is null && _readAhead.Of(session) is { } ahead)
        {
            shown = ahead.For(vault);
            _readAhead.Drop(session, ahead);
        }

        try
        {
            return shown?.Drawn == drawn ? shown.Rows : RowsOf(vault, session, drawn);
        }
        catch (ObjectDisposedException) when (!ReferenceEquals(session.Unlocked, vault))
        {
            // Still reading past the read's grace after a lock or a merge let go of the copy: the rows are those of what replaced it.
            return RowsOf(session);
        }
    }

    /// <summary>What a row says besides its item, and how many copies were counted, which change no number of the vault's.</summary>
    private readonly record struct Drawn(string VaultName, int WarnDays, int Uses);

    private Drawn DrawnFor(AppVaultSession session) => new(NamesVaults ? _titleOf(session) : string.Empty, WarnDays, Volatile.Read(ref _uses));

    private int _uses;

    // What the last reading drew each listed vault's rows with, for a write's own thread to draw them with again.
    private readonly ConcurrentDictionary<AppVaultSession, Drawn> _drawn = [];

    // The rows as a write left them, until the list is next read or its vault locks.
    private readonly ReadsAhead<DrawnRows> _readAhead = new();

    private sealed record DrawnRows(Drawn Drawn, List<EntryRow> Rows);

    // What the change being shown left, which is shown as it is even where the vault has changed again.
    private (AppVaultSession Session, ReadAhead<DrawnRows> Ahead)? _taken;

    private void LetGoOfRowsOf(AppVaultSession session)
    {
        _drawn.TryRemove(session, out _);
        _readAhead.Drop(session);
    }

    // On the write's own thread, so the window never stands still for the items of the whole vault.
    private void OnWriteEnded(object? sender, bool saved)
    {
        if (!saved || Volatile.Read(ref _disposed) || sender is not AppVaultSession session || !_drawn.TryGetValue(session, out var last))
        {
            return;
        }

        var drawn = last with { Uses = Volatile.Read(ref _uses) };
        _readAhead.Read(session, vault => new DrawnRows(drawn, RowsOf(vault, session, drawn)));

        // Closed or locked meanwhile.
        if (Volatile.Read(ref _disposed) || !session.IsUnlocked)
        {
            _readAhead.Clear();
        }
    }

    private static List<EntryRow> RowsOf(Vault vault, AppVaultSession session, Drawn drawn)
    {
        var items = vault.ReadItems();
        var tells = SameNameTells.Of(items);
        var titleTells = SameNameTells.OfTitles(items);
        var heldTwice = items.CountBy(item => item.Name.Uuid!, StringComparer.Ordinal).Where(holders => holders.Value > 1).Select(holders => holders.Key).ToHashSet(StringComparer.Ordinal);

        return [.. items
            .Select(item => new EntryRow(item.Name.Title, item.Name.GroupPath)
            {
                Uuid = item.Name.Uuid!,
                Vault = session,
                VaultName = drawn.VaultName,
                SharesItsUuid = heldTwice.Contains(item.Name.Uuid!),
                SharedNameTell = tells.Of(item.Name),
                SharedTitleTell = titleTells.Of(item.Name),
                Kind = EntryKinds.Of(item.Kind),
                Certificate = item.Certificate,
                CertificateWarnDays = drawn.WarnDays,
                Variable = item.Variable?.Variable,
                StageLine = item.Variable is { } variable ? UseText.StageLine(variable.Where) : string.Empty,
                Username = item.Username,
                Url = item.Url,
                Modified = item.Modified,
                IsFavorite = Favorites.AreFavorite(item.Tags),
                IsShared = item.Tags.Contains(Core.Online.ShareReceipt.SharedTag, StringComparer.Ordinal),
                Project = item.Tags.Select(ProjectTag.Read).FirstOrDefault(tag => tag.Kind == ProjectTagKind.Member)?.Project ?? string.Empty,
                ChangedText = UseText.Changed(item.Modified),
                CopiedTicks = item.Used?.LastUsed.UtcTicks,
                CopyCount = item.Used?.Count ?? 0,
            })];
    }

    /// <summary>Reads the vault again after a merge, a browser's, an agent's or a terminal's change, or an undo, and the open item too, which <see cref="Reload"/> leaves to the pane that made the change; a draft or an edit holds this off until its form closes.</summary>
    /// <remarks>A renamed item already has a new pane, and a removed one none.</remarks>
    internal void ShowChangeFromElsewhere()
    {
        if (HoldsChangesOff)
        {
            _changeHeldOff = true;
            return;
        }

        _changeHeldOff = false;
        EndReveals?.Invoke();
        Rereading?.Invoke();

        var open = Detail;
        Reload();

        if (open is not null && ReferenceEquals(open, Detail))
        {
            open.ReadAgain();
        }

        Reread?.Invoke();
    }

    /// <summary>Shows a vault's change from elsewhere as the write that made it read it, leaving it marked while another write is to show both.</summary>
    /// <param name="session">The vault.</param>
    /// <param name="unshown">The vaults with a change to show.</param>
    internal void ShowChangeFromElsewhere(AppVaultSession session, ConcurrentDictionary<AppVaultSession, long> unshown)
    {
        // The rows stay for when the form closes.
        if (HoldsChangesOff)
        {
            if (unshown.TryRemove(session, out _))
            {
                ShowChangeFromElsewhere();
            }

            return;
        }

        if (!_readAhead.TryTake(session, unshown, out var ahead))
        {
            return;
        }

        _taken = ahead is null ? null : (session, ahead);

        try
        {
            ShowChangeFromElsewhere();
        }
        finally
        {
            _taken = null;
        }
    }

    /// <summary>Raised before the rows are replaced by a change from elsewhere, which would leave the keyboard on nothing and choose one item of several.</summary>
    internal event Action? Rereading;

    /// <summary>Raised once they are replaced, before the person can choose anything in them.</summary>
    internal event Action? Reread;

    /// <summary>Shows an item an undo changed or put back, its open pane too, whose rows still hold what the change left; a form open by then stays, and the change shows once it closes.</summary>
    private void ShowPutBack(EntryName name, AppVaultSession vault)
    {
        var holdsNoForm = HoldsNoForm;
        ShowChangeFromElsewhere();

        if (holdsNoForm)
        {
            SelectIfListed(name, vault);
        }
    }

    private void ShowHeldChange()
    {
        if (_changeHeldOff)
        {
            ShowChangeFromElsewhere();
        }
    }

    private void OnActivity(object? sender, EventArgs e) => ApplyActivity();

    /// <summary>Gives every row and the open pane the latest picture of what agents did, never a value.</summary>
    private void ApplyActivity()
    {
        if (_activity?.Current is not { } picture)
        {
            return;
        }

        var now = _session.Clock.GetUtcNow();
        var lastUseMoved = false;

        // Rows holds rows of _all, or a query's copies of them, and each object takes the picture once.
        HashSet<EntryRow> applied = new(ReferenceEqualityComparer.Instance);

        // The picture is this vault's own; another listed vault's items keep no dot.
        foreach (var row in _all.Concat(Rows).Where(IsHome))
        {
            if (!applied.Add(row))
            {
                continue;
            }

            var lastUsed = row.LastUsedTicks;
            row.Apply(picture, now);
            lastUseMoved |= lastUsed != row.LastUsedTicks;
        }

        Detail?.Apply(picture);

        if (!lastUseMoved)
        {
            return;
        }

        if (_sortedBy?.Column == TableStates.Recent)
        {
            _sorted = null;
        }

        if (Table.Order?.Column == TableStates.Recent && Listed() is var listed && !listed.Select(row => row.Uuid).SequenceEqual(Rows.Select(row => row.Uuid), StringComparer.Ordinal))
        {
            Rows = listed;
        }
    }

    // A sort is no question about the vault: the selection, the pane and whatever an edit is holding in the list stay.
    private void OnOrderChanged()
    {
        Rows = Listed();
        OnPropertyChanged(nameof(SortChoices));
        OnPropertyChanged(nameof(OrderChoices));
        OnPropertyChanged(nameof(OrderTitle));
    }

    /// <summary>
    /// Drops the query, the result and everything typed into a form.
    /// </summary>
    /// <remarks>
    /// A query is what somebody was looking for in this vault, and a result is a list of its entry
    /// names; neither belongs to a locked app. Called from <see cref="Reload"/> when the vault is
    /// locked and from <see cref="Dispose"/>, because the lock has to hold on whichever path runs.
    /// </remarks>
    private void Forget()
    {
        _search = string.Empty;
        _matchedQuery = string.Empty;
        _matches = [];
        _pinned = null;

        OnPropertyChanged(nameof(Search));
        OnPropertyChanged(nameof(ListEmptyNote));
        OnPropertyChanged(nameof(ListEmptyOffersClearSearch));
        OnPropertyChanged(nameof(ListEmptyOffersAllVaults));
        OnPropertyChanged(nameof(ListEmptyIsVaultEmpty));
        OnPropertyChanged(nameof(ListEmptyOffersNothing));
        OnPropertyChanged(nameof(ShowsListMenus));
        OnPropertyChanged(nameof(ShowsKindMenu));
        OnPropertyChanged(nameof(ListCount));
    }

    /// <summary>Nothing derived from the vault outlives this.</summary>
    public void Dispose()
    {
        _disposed = true;

        foreach (var listed in ListedVaults)
        {
            listed.Edited -= OnVaultEdited;
            listed.Used -= OnUsed;
            listed.WriteEnded -= OnWriteEnded;
        }

        Table.OrderChanged -= OnOrderChanged;
        StopFollowingAttention();

        if (_activity is not null)
        {
            _activity.Changed -= OnActivity;
        }

        _all = [];
        _readAhead.Clear();
        _sorted = null;
        Rows = [];
        Select(null);
        Forget();
        Detail = null;
        Offer(null, null);
        NewItem = null;
    }

    private EntryDetailViewModel? Build(EntryName name, AppVaultSession session)
    {
        VaultEntry? found;
        try
        {
            // By the row's item, not its path or its title: two rows can share either, and building
            // the pane from the wrong one is what made its copy button serve a secret nobody selected.
            using var read = session.Read();
            found = read.Vault?.Find(name);
        }
        catch (VaultException e)
        {
            Error = e.Message;
            return null;
        }

        if (found is not { } entry)
        {
            Error = "That item could not be read. The vault may have locked: unlock it, then try again.";
            return null;
        }

        Error = null;
        var detail = new EntryDetailViewModel(session, _clipboard, entry, message => Error = message, moved => Reselect(moved, session), _web, _post, _picker) { Generators = Generators, Clock = Clock, VaultName = NamesVaults ? _titleOf(session) : null, CertificateWarnDays = WarnDays };
        Connect(detail, session);
        TellPaneAboutItsName(detail);
        return detail;
    }

    /// <summary>Gives the pane what it asks of the screen it is on, which another screen gives it again when it moves there.</summary>
    private void Connect(EntryDetailViewModel detail, AppVaultSession session)
    {
        var name = detail.Name;
        detail.Withdraw = notice => Error = Error == notice ? null : Error;
        detail.Tell = (said, saved) => ReportAttachment(said, saved, session);
        detail.AskDiscard = AskDiscard;
        detail.FormClosed = ShowHeldChange;
        detail.ImportAsVariables = ImportAsVariables is { } import ? item => import(item, session) : null;
        detail.OpenStage = stage => OpenStage?.Invoke(stage, session);
        detail.OffersUndo = said => CanUndo && Notice == said;
        detail.OfferUndo = (notice, field, reverse, deletes) => Offer(reverse is null ? null : new Undoable(reverse, () => ShowPutBack(name, session), Vault: session, Linked: true, Deletes: deletes), notice, field);
        detail.FollowSecurity(SecurityChecks?.Invoke(session));
    }

    /// <summary>Tells the pane whether another item has its name now, which a write elsewhere can change while it stays open.</summary>
    private void TellPaneAboutItsName(EntryDetailViewModel? detail)
    {
        if (detail is not null && _all.FirstOrDefault(row => row.Is(detail.Name) && SameVault(row, _selectionVault)) is { } row)
        {
            detail.ShowSharedName(row.SharesItsName, row.SharedNameTell is { Length: 0 });
        }
    }

    /// <summary>Reads the list again and lands on the entry a restore left behind, unless a merge took it to Trash.</summary>
    /// <remarks>
    /// An <see cref="EntryRow"/> is a record, so reselecting an equal row changes nothing.
    /// </remarks>
    private void OnListedFactsChanged(EntryName name) => Reselect(name, _selectionVault ?? _session);

    /// <summary>Opens another item of the same vault, as a server card's user row does.</summary>
    private void OpenOther(EntryName name) => SelectIfListed(name, _selectionVault ?? _session);

    /// <summary>Add another user…: New item's Database form in the item's vault, holding the server's connection and no user or password.</summary>
    private void AddUserOn(ServerConnection connection)
    {
        Open(ItemTemplate.Database);
        _newItem?.StartAsUserOf(connection);
    }

    private void Reselect(EntryName name, AppVaultSession vault)
    {
        Reload();
        SelectIfListed(name, vault);
        ShowHeldChange();
    }

    /// <summary>Selects what the vault still holds, and holds it in the list until the next query or place, because an edit or another program's save is not the person hiding it.</summary>
    private void SelectIfListed(EntryName? name, AppVaultSession? vault)
    {
        var row = _all.FirstOrDefault(row => row.Is(name) && SameVault(row, vault));
        Select(row?.Name, row is null ? null : SessionOf(row));
        HoldInList();
    }

    private void HoldInList()
    {
        if (_selection is { } selected && !Rows.Any(IsSelected))
        {
            Pin(selected, _selectionVault);
            Filter();
        }
    }

    /// <summary>Whether the pane shows that item of that vault.</summary>
    internal bool IsShowing(EntryName name, AppVaultSession vault) =>
        Detail is not null && string.Equals(_selection?.Uuid, name.Uuid, StringComparison.Ordinal) && ReferenceEquals(_selectionVault, vault);

    /// <summary>Opens an item the shell was asked to show, whether or not the list lists it; a name the vault no longer holds changes nothing.</summary>
    internal void ShowItem(EntryName name, AppVaultSession vault)
    {
        // The item may have come while an open edit, which this leaves, held the list back.
        if (_changeHeldOff)
        {
            ReadRows();
        }

        if (_all.Any(row => row.Is(name) && SameVault(row, vault)))
        {
            SelectIfListed(name, vault);
            ShowHeldChange();
        }
    }

    private void Pin(EntryName? name, AppVaultSession? vault)
    {
        _pinned = name;
        _pinnedVault = vault;
    }

    /// <summary>Narrows the list to the place and the current query.</summary>
    /// <remarks>
    /// Runs on every place change and every reselect as well as every keystroke, so the core search
    /// is cached against the query it answered: only a changed query costs a read of the vault.
    /// </remarks>
    private void Filter() => Rows = Listed();

    private List<EntryRow> Listed()
    {
        var query = Search.Trim();

        Match(query);

        List<EntryRow> rows = [];
        List<EntryRow> foundInside = [];
        var asksForTag = SearchQuery.Parse(query).Tags.Count > 0;

        foreach (var row in Sorted().Where(row => InScope(row) && OfKind(row)))
        {
            if (query.Length == 0)
            {
                rows.Add(row);
            }
            else if (_matches.TryGetValue((SessionOf(row), row.Uuid, row.Name), out var match))
            {
                var found = row with { Fields = match.Fields, Tags = match.Tags, SearchScore = match.Score, Marks = match.Marks, AsksForTag = asksForTag };
                (found.IsFoundInside ? foundInside : rows).Add(found);
            }
        }

        // What an item is called, where it is or whose it is comes before a word inside it, each in the list's order.
        rows.AddRange(foundInside);

        // An entry just renamed out of its own result stays where the person is looking at it. It is
        // held only until the query changes, which is when they asked a different question.
        if (_pinned is { } pin && !rows.Any(row => row.Is(pin) && SameVault(row, _pinnedVault)))
        {
            if (_all.FirstOrDefault(row => row.Is(pin) && SameVault(row, _pinnedVault)) is { } held && !(held.IsVariable && LeavesOutVariables))
            {
                rows.Insert(0, held);
            }
        }

        return rows;
    }

    private bool InPlace(EntryRow row) => Place switch
    {
        ItemPlace.Favorites => row.IsFavorite,
        ItemPlace.Shared => row.IsShared,
        ItemPlace.Folder => IsHome(row) && string.Equals(row.GroupPath, _folder, StringComparison.Ordinal),
        ItemPlace.Smart => IsHome(row) && _smartMatches.Contains(row.Uuid),
        _ => ItemPlaces.Holds(Place, row.Kind) && !(row.IsVariable && LeavesOutVariables),
    };

    /// <summary>Every row under the order in force, sorted once per reload, order or change of a sorted last use rather than per keystroke.</summary>
    /// <remarks>The sort is stable and no key reads what a query's copy changes, so filtering this keeps the order sorting the filtered rows gives.</remarks>
    private IReadOnlyList<EntryRow> Sorted()
    {
        if (_sorted is null || _sortedBy != Table.Order)
        {
            _sortedBy = Table.Order;
            _sorted = [.. TableSorting.Sorted(_all, _sortedBy, SortValueOf, TieBetween)];
        }

        return _sorted;
    }

    /// <summary>What a row shows in a column, so the list reads in the order its words do. Only names and times: a row holds no value to read.</summary>
    private static SortValue SortValueOf(EntryRow row, string column) => column switch
    {
        TableStates.Title => new(row.DisplayTitle),
        TableStates.Kind => new(row.KindLabel),
        TableStates.Modified => SortValue.At(row.ModifiedTicks),
        _ => SortValue.At(row.RecentTicks),
    };

    private static int TieBetween(EntryRow left, EntryRow right)
    {
        var compared = TableSorting.CompareText(left.DisplayTitle, right.DisplayTitle);
        compared = compared != 0 ? compared : TableSorting.CompareText(left.GroupPath, right.GroupPath);
        compared = compared != 0 ? compared : string.CompareOrdinal(left.Title, right.Title);
        compared = compared != 0 ? compared : string.CompareOrdinal(left.GroupPath, right.GroupPath);
        compared = compared != 0 ? compared : TableSorting.CompareText(left.DisplayUsername, right.DisplayUsername);
        return compared != 0 ? compared : string.CompareOrdinal(left.Uuid, right.Uuid);
    }

    /// <summary>Asks core which entries the query is in, unless it already answered this one.</summary>
    private void Match(string query)
    {
        if (query.Length == 0)
        {
            _matchedQuery = string.Empty;
            _matches = [];
            return;
        }

        if (string.Equals(_matchedQuery, query, StringComparison.Ordinal))
        {
            return;
        }

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            _matchedQuery = null;
            _matches = [];
            return;
        }

        _matchedQuery = query;
        _matches = [];

        // A damaged file can hold one UUID under two names, or both under one, where the later match stands for both rows.
        foreach (var match in vault.SearchShown(query))
        {
            _matches[(_session, match.Uuid, match.Name)] = match;
        }

        foreach (var other in _alsoListed)
        {
            try
            {
                using var otherRead = other.Read();

                foreach (var match in otherRead.Vault?.SearchShown(query) ?? [])
                {
                    _matches[(other, match.Uuid, match.Name)] = match;
                }
            }
            catch (ObjectDisposedException)
            {
                // That vault's copy was let go of and closed as it was still being searched.
            }
        }
    }

    /// <summary>Moves the selection, or drops it, and rebuilds the pane when it moved.</summary>
    /// <remarks>
    /// <b>Only another item or a changed title rebuilds the pane</b>; an item in another folder keeps its pane, and an edit begun in it. A reload that lands on the same entry —
    /// which is every reload after an edit, a restore or an organize elsewhere — must leave the
    /// pane object alone: it keeps its own values current, and its history section is open because
    /// somebody opened it. Replacing it would dispose the pane in the middle of the interaction
    /// that asked for the reload.
    /// </remarks>
    /// <param name="name">The item, or null for none.</param>
    /// <param name="vault">The vault it is in; the list's own when left out.</param>
    /// <param name="pane">The item's pane from another screen, shown in place of a new one.</param>
    private void Select(EntryName? name, AppVaultSession? vault = null, EntryDetailViewModel? pane = null)
    {
        vault = name is null ? null : vault ?? _session;
        var moved = pane is not null || _selection?.Uuid != name?.Uuid || _selection != name || !ReferenceEquals(_selectionVault, vault);
        var followed = pane is null && moved && Detail is not null && _selection is { } was && was.Uuid == name?.Uuid && was.Title == name?.Title
            && ReferenceEquals(_selectionVault, vault) && !_all.Any(row => row.SharesItsUuid && row.Uuid == was.Uuid);
        _selection = name;
        _selectionVault = vault;

        if (followed)
        {
            Detail!.FollowTo(name!);
        }
        else if (moved)
        {
            // The add form stands in the pane's place, so choosing an entry to look at closes it.
            if (name is not null && IsAdding)
            {
                CloseAdd();
            }

            Detail = name is null ? null : pane ?? Build(name, vault!);
            CountCertificateDays();

            if (Detail is not null && _activity?.Current is { } picture)
            {
                Detail.Apply(picture);
            }
        }

        IsConfirmingDelete = false;

        if (moved)
        {
            RevealSelected();
        }

        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(ItemVaultTitle));
        OnPropertyChanged(nameof(DeletePrompt));
        OnPropertyChanged(nameof(Chosen));
        OnPropertyChanged(nameof(HasSeveralChosen));
        FoldersMayDiffer();
        OnPropertyChanged(nameof(MoveTitle));
        DeleteCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
    }

    private void BeginAdd() => Open(ItemPlaces.TemplateOf(KindOrPlace) ?? ItemTemplate.Login);

    private void BeginAddOfKind(ItemTemplate kind) => Open(kind);

    /// <summary>What an item's Import as variables does: previews its <c>.env</c> text in a project of the vault it is in; null offers nothing.</summary>
    internal Action<EntryName, AppVaultSession>? ImportAsVariables { get; init; }

    /// <summary>Opens a project's stage of a vault in Projects, as a variable's page and Details' Projects row do; the shell's.</summary>
    internal Action<ProjectMembership, AppVaultSession>? OpenStage { get; init; }

    /// <summary>Opens New item in the vault in view, as the template's form.</summary>
    private void Open(ItemTemplate template)
    {
        if (_session.Unlocked is null)
        {
            Error = "The vault is locked. Unlock it, then try again.";
            return;
        }

        Notice = null;
        Error = null;
        NewItem = new NewItemViewModel(_session, _clipboard, template)
        {
            Generators = Generators,
            Clock = Clock,
            Post = _post ?? (run => run()),
            Toast = Toast,
            VaultName = AddsToOneOfSeveralVaults?.Invoke() == true ? VaultTitle : null,
            Folder = Place == ItemPlace.Folder ? _folder ?? string.Empty : string.Empty,
        };
    }

    /// <summary>The form's Cancel: closes it, and puts the browser back in front of a form the browser asked for.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelAdd))]
    private void CancelAdd()
    {
        var handBack = _newItem?.HandBack;
        CloseAdd();
        handBack?.Invoke();
    }

    private void CloseAdd()
    {
        NewItem = null;
        Error = null;
        ShowHeldChange();
    }

    [RelayCommand]
    private async Task ConfirmAddAsync()
    {
        if (_newItem is { } form && await form.CreateAsync().ConfigureAwait(true) is { } name)
        {
            form.Created?.Invoke(name);
        }
    }

    private void ShowCreated(NewItemViewModel form, EntryName name)
    {
        var handBack = form.HandBack;

        // Left while it was saving: what the person went on to stays as it is.
        if (_disposed || !ReferenceEquals(form, _newItem))
        {
            if (!_disposed)
            {
                ShowChangeFromElsewhere();
            }

            SaySaved(name);
            SayTypesUnrecorded(form);
            handBack?.Invoke();
            return;
        }

        NewItem = null;
        Error = null;
        Reload();
        Selected = Rows.FirstOrDefault(row => row.Name == name && SameVault(row, _session));

        // An item of a kind its place does not list is not in view to select.
        if (Selected is null)
        {
            SaySaved(name);
        }

        ShowHeldChange();
        SayTypesUnrecorded(form);
        handBack?.Invoke();
    }

    private void SaySaved(EntryName name) => Toast?.Invoke($"Saved {EntryNameSanitizer.Sanitize(name.Title).Text} in {VaultTitle}.", ToastTone.Success);

    private void SayTypesUnrecorded(NewItemViewModel form)
    {
        if (form.TypesUnrecorded is { } unrecorded)
        {
            Toast?.Invoke(unrecorded, ToastTone.Warning);
        }
    }

    /// <summary>The rows the question about deleting for good names, so its answer erases those and no others.</summary>
    private IReadOnlyList<EntryRow> _asked = [];

    partial void OnIsConfirmingDeleteChanged(bool value)
    {
        if (!value)
        {
            _asked = [];
        }
    }

    private async Task DeleteOrAskAsync()
    {
        var rows = Chosen;

        if (!AreOfOneVault(rows, "go to Trash together"))
        {
            return;
        }

        if (rows is [var first, ..] && SessionOf(first).Read(vault => vault.RecyclesDeletedEntries, false))
        {
            await DeleteAsync(rows).ConfigureAwait(true);
        }
        else
        {
            _asked = rows;
            IsConfirmingDelete = true;
        }
    }

    /// <summary>Whether the rows are of one vault, whose one save changes them all or none; says so when they are not.</summary>
    private bool AreOfOneVault(IReadOnlyList<EntryRow> rows, string act)
    {
        if (rows.All(row => SameVault(row, SessionOf(rows[0]))))
        {
            return true;
        }

        Error = $"Items from two vaults cannot {act}. Choose items of one vault.";
        return false;
    }

    /// <summary>What a lost change to the rows is said to be about: the one item, or how many.</summary>
    private static DroppedEdit? About(AppVaultSession session, IReadOnlyList<EntryRow> rows) =>
        rows is [var only] ? DroppedEdit.Of(session.Identity, only.Name) : DroppedEdit.Of(session.Identity, UseText.Items(rows.Count));

    /// <summary>Deletes the rows' items, of one vault, in one save: all of them, or none when one is gone.</summary>
    private async Task DeleteAsync(IReadOnlyList<EntryRow> rows)
    {
        Offer(null, null);

        if (rows is not [var first, ..])
        {
            return;
        }

        var session = SessionOf(first);
        var open = (Selected ?? first).Name;
        EntryName[] names = [.. rows.Select(row => row.Name)];
        var write = await session.WriteAsync(
            vault => names.All(name => vault.Find(name) is not null)
                ? names.Select(name => (Outcome: vault.RemoveEntry(name, out var id), Recycled: id)).ToArray()
                : [],
            removals => removals.Length > 0,
            About(session, rows)).ConfigureAwait(true);

        if (write.Problem(rows.Count == 1 ? "delete this again" : "delete them again") is { } problem)
        {
            Error = problem;
            return;
        }

        IsConfirmingDelete = false;

        if (write.Outcome == WriteOutcome.NothingToSave)
        {
            Error = rows.Count == 1
                ? "That item is not in this vault any more. Choose another."
                : "One of those items is not in this vault any more, so none was deleted. Choose them again.";
            Reload();
            return;
        }

        RecycledEntryId[] recycled = [.. write.Value!.Where(removal => removal.Outcome == DeletionOutcome.Recycled).Select(removal => removal.Recycled)];
        var name = rows.Count == 1 ? first.SentenceName : UseText.Items(rows.Count);

        foreach (var id in recycled)
        {
            session.NotePersonDeleted(id);
        }

        Select(null);
        Reload();

        // Last, because Reload and the selection it clears both drop a pending offer.
        Offer(
            recycled.Length > 0
                ? new Undoable(
                    vault => PutBack(vault, recycled),
                    () => ShowPutBack(open, session),
                    Restores: true,
                    Vault: session)
                : null,
            recycled.Length > 0
                ? UseText.MovedToTrash(name)
                : $"Deleted {name}.",
            rows.Count == 1 ? name : null);
    }

    /// <summary>Restores every item from Trash, or none when one is no longer there.</summary>
    private static bool PutBack(Vault vault, IReadOnlyList<RecycledEntryId> recycled)
    {
        var held = vault.ReadRecycled().Select(row => row.Id).ToHashSet();
        return recycled.All(held.Contains)
            && recycled.Select(vault.RestoreRecycled).ToList().TrueForAll(outcome => outcome is RestoreOutcome.Restored or RestoreOutcome.RestoredToRoot);
    }

    internal const string CouldNotUndo = "That could not be undone, because the vault has changed since. Nothing was changed. Make the change by hand.";

    /// <summary>What an undo says beside a form it left open, since what it changed may not show until the form closes.</summary>
    internal const string UndoneBesideForm = "Undone. What you have open stays as it was.";

    /// <summary>Reverses the last delete, move, duplicate or folder's deletion through its inverse write.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        if (_undo is not { } last)
        {
            return;
        }

        var write = await (last.Vault ?? _session).WriteAsync(last.Reverse, reversed => reversed).ConfigureAwait(true);

        if (write.Problem("undo this again") is { } problem)
        {
            // Trying ended the offer, as any write does, and it was taken back, so it can be tried again.
            Offer(last, Notice, NoticeMachineName);
            Error = problem;
            return;
        }

        Offer(null, null);

        if (last.InNotice is { } offer)
        {
            WithdrawOffer?.Invoke(offer);
        }

        if (write.Outcome != WriteOutcome.Saved)
        {
            Error = CouldNotUndo;
            return;
        }

        Error = null;

        if (!HoldsNoForm)
        {
            Toast?.Invoke(UndoneBesideForm, ToastTone.Success);
        }

        last.Show();
    }

    /// <summary>Whether no form or draft on this screen would be left behind by a drag taking an item or a file to its item, or by an undo showing what it changed.</summary>
    internal bool HoldsNoForm => UnsavedDraft is null && !IsAdding && Detail is not { IsEditing: true };

    /// <summary>Follows an item an edit gave another title.</summary>
    private void FollowRenamed(EntryName moved)
    {
        // Held in the result even when its new name no longer answers the query that found it, so
        // the entry does not vanish from under somebody at the moment they renamed it.
        Pin(moved, _session);
        Reselect(moved, _session);
    }

    /// <summary>Closes whatever else is open, so one form is on screen at a time.</summary>
    private void CloseOtherForms()
    {
        Notice = null;
        NewItem = null;
        IsConfirmingDelete = false;
    }

    /// <summary>
    /// Copies every chosen item beside itself in one save, all of them or none, selects the open item's copy and says which project tags
    /// the copies left out.
    /// </summary>
    /// <remarks>
    /// The copy is held in the result and followed as an organized item is, so it does not vanish under a
    /// query its new title no longer answers. A project takes one item for each variable, so a
    /// copy is in no project until somebody tags it, and the note says so.
    /// </remarks>
    private async Task DuplicateAsync()
    {
        var rows = Chosen;

        if (rows.Count == 0 || !AreOfOneVault(rows, "be duplicated together"))
        {
            return;
        }

        CloseOtherForms();

        var session = SessionOf(rows[0]);
        var open = Math.Max(rows.ToList().FindIndex(IsSelected), 0);
        var write = await session.WriteAsync(
            vault =>
            {
                // Every refusal is found before anything is copied, so it is all or none.
                foreach (var row in rows)
                {
                    if (vault.CloneRefusal(row.Name) is { } refusal)
                    {
                        return new Copies([], [], row, refusal);
                    }
                }

                List<EntryName> made = [];
                List<string> dropped = [];

                foreach (var row in rows)
                {
                    vault.CloneEntry(row.Name, out var copy, out var left);
                    made.Add(copy!);
                    dropped.AddRange(left);
                }

                return new Copies(made, [.. dropped.Distinct(StringComparer.Ordinal)], null, default);
            },
            copies => copies.Made.Count > 0,
            About(session, rows)).ConfigureAwait(true);

        if (write.Problem(rows.Count == 1 ? "duplicate it again" : "duplicate them again") is { } problem)
        {
            Error = problem;
            return;
        }

        var copies = write.Value!;

        if (copies.RefusedRow is { } refused)
        {
            Error = (copies.Refusal, rows.Count) switch
            {
                (OrganizeOutcome.NameRefused, 1) => "keypaste could not give a copy of this item a title it accepts. Rename the item, then duplicate it.",
                (OrganizeOutcome.NameRefused, _) => $"keypaste could not give a copy of {refused.SentenceName} a title it accepts, so nothing was duplicated. Rename it, then duplicate them again.",
                (_, 1) => "That item is not in this vault any more. Choose another.",
                _ => "One of those items is not in this vault any more, so nothing was duplicated. Choose them again.",
            };
            return;
        }

        Error = null;
        Pin(copies.Made[open], session);
        Reselect(copies.Made[open], session);
        Offer(
            new Undoable(vault => RemoveAll(vault, copies.Made), () => ShowPutBack(rows[open].Name, session), Vault: session),
            Duplicated(rows, copies));
    }

    /// <summary>What one Duplicate did: each copy's name and the project tags the copies left out, or the row refused and why, when nothing was copied.</summary>
    private sealed record Copies(IReadOnlyList<EntryName> Made, IReadOnlyList<string> Dropped, EntryRow? RefusedRow, OrganizeOutcome Refusal);

    /// <summary>Undo of a duplicate: every copy goes, or none when one is gone already.</summary>
    private static bool RemoveAll(Vault vault, IReadOnlyList<EntryName> made) =>
        made.All(copy => vault.Find(copy) is not null)
        && made.Select(copy => vault.RemoveEntry(copy, out _)).ToList().TrueForAll(outcome => outcome != DeletionOutcome.NothingMatched);

    /// <summary>What the app says a duplicate made, naming any project tag the copies left out and never a value.</summary>
    private static string Duplicated(IReadOnlyList<EntryRow> rows, Copies copies)
    {
        var made = rows.Count == 1
            ? $"Duplicated {EntryNameSanitizer.Sanitize(rows[0].Title).Text} as {EntryNameSanitizer.Sanitize(copies.Made[0].Title).Text}."
            : $"Duplicated {UseText.Items(rows.Count)}.";

        if (copies.Dropped.Count == 0)
        {
            return made;
        }

        var tags = string.Join(", ", copies.Dropped.Select(tag => EntryNameSanitizer.Sanitize(tag).Text));
        var which = copies.Dropped.Count == 1 ? $"the project tag {tags}" : $"the project tags {tags}";
        const string Why = "because a project takes one item for each variable.";

        return rows.Count == 1
            ? $"{made} The copy leaves out {which}, {Why} Tag the copy to put it in another project."
            : $"{made} The copies leave out {which}, {Why} Tag a copy to put it in another project.";
    }

    /// <summary>
    /// What the app says when core refused an entry a new name.
    /// </summary>
    /// <remarks>
    /// The rejected name is never echoed. Where core refused on a naming rule, the rule is asked
    /// for its own reason rather than a second copy of it being written here, which is the move
    /// <see cref="ConfirmAddAsync"/> makes with the sanitizer.
    /// </remarks>
    internal static string Refusal(OrganizeOutcome outcome, EntryName target)
    {
        switch (outcome)
        {
            case OrganizeOutcome.NothingMatched:
                return "That item is not in this vault any more. Choose another.";

            case OrganizeOutcome.DestinationUnchanged:
                return "That is already its name. Type another, or cancel.";

            case OrganizeOutcome.DestinationOccupied:
                return "Another item beside it already has this name. Choose another name.";

            case OrganizeOutcome.DestinationAmbiguous:
                return "That would leave two items answering to one path, and keypaste could not tell them apart afterwards. Choose another name.";

            case OrganizeOutcome.DestinationReserved:
                return "keypaste keeps that folder for its own records. Choose another.";

            case OrganizeOutcome.NameRefused:
                VaultNameRules.IsValidTitle(target.Title, out var why);
                return $"keypaste will not use that title: {why}. Choose another.";

            default:
                return "That change could not be made. Check the name, then try again.";
        }
    }

    /// <summary>Holds the last change's undo, or drops it, with what the notice says.</summary>
    private void Offer(Undoable? undo, string? notice, string? names = null)
    {
        _undo = undo;
        NoticeMachineName = names is not null && EntryRow.IsMachineTitle(names) ? names : null;
        Notice = notice;
        NotifyUndoChanged();
    }

    // Any write, from anywhere, ends the undo, so a reverse never overwrites newer work; a write here offers its own once it returns.
    /// <summary>Gives the rows of an item the person just copied from its new use, which search ranks by.</summary>
    private void OnUsed(object? sender, PersonUsed used)
    {
        Interlocked.Increment(ref _uses);

        foreach (var row in _all.Concat(Rows).Where(row => ReferenceEquals(row.Vault, sender) && row.Is(used.Item)))
        {
            row.CopiedTicks = used.At.UtcTicks;
            row.CopyCount++;
        }
    }

    private void OnVaultEdited(object? sender, VaultEdit edit)
    {
        _undo = null;

        if (_post is { } post)
        {
            post(NotifyUndoChanged);
        }
        else
        {
            _built.Run(NotifyUndoChanged);
        }
    }

    private readonly WindowThread _built = new();

    private void NotifyUndoChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(OffersRestore));
        OnPropertyChanged(nameof(OffersUndoLink));
        OnPropertyChanged(nameof(OffersUndoKey));
        OnPropertyChanged(nameof(NoticeIsDeletion));
        UndoCommand.NotifyCanExecuteChanged();
    }

    private sealed record Undoable(Func<Vault, bool> Reverse, Action Show, bool Restores = false, AppVaultSession? Vault = null, bool Linked = false, bool Deletes = false, ToastAction? InNotice = null);
}
