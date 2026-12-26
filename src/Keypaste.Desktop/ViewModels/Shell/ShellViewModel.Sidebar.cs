using System.Collections.ObjectModel;
using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Vaults;

namespace Keypaste.Desktop.ViewModels.Shell;

/// <summary>The sidebar, the icon rail it folds to, the vault menu, and the way they lay out at each width.</summary>
internal sealed partial class ShellViewModel
{
    private readonly Dictionary<AppVaultSession, VaultSection> _sections = [];
    private VaultSection _itemsVault;
    private ItemPlace _place;
    private bool _allAccounts;
    private bool _rebuildingSidebar;

    // The vaults and their locks as the screen in view last followed them: an edit's count can see a lock first, and must not hide it.
    private string _followedStates = string.Empty;
    private (VaultSection Vault, string Path)? _creating;
    private string? _folder;
    private SmartGroup? _smartGroup;

    /// <summary>A picker that asks nothing, for a shell composed without one.</summary>
    private sealed class NoFilePicker : IVaultFilePicker
    {
        internal static NoFilePicker Instance { get; } = new();

        public Task<string?> PickExistingAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickNewAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickExportDestinationAsync(string suggestedName) => Task.FromResult<string?>(null);

        public Task<string?> PickKeyfileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickDotEnvAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
    }

    /// <summary>The vaults open in the app, whose sections the sidebar lists; null where only the vault in view is open.</summary>
    internal OpenVaults? Vaults
    {
        get => _vaults;
        init
        {
            _vaults = value;

            // The open vaults watch the vault in view's file once they hold it.
            if (OpenOf(_session) is not null)
            {
                _ownWatch?.Dispose();
                _ownWatch = null;
            }

            Count();
            _followedStates = LockStates(Account.Vaults);
        }
    }

    private readonly OpenVaults? _vaults;

    /// <summary>The local account and its vaults, the one in view first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VaultMenuRows))]
    internal partial AccountSection Account { get; private set; }

    /// <summary>How Items' list is grouped and folded, kept while the app runs as the screen is rebuilt.</summary>
    internal ListArrangement ItemArrangement { get; } = new();

    /// <summary>The vault whose places Items, Environments and Trash show.</summary>
    internal VaultSection VaultInView => _itemsVault;

    /// <summary>Whether the person folded the sidebar to the icon rail with View › Hide sidebar; kept at every width and across locks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSidebar), nameof(ShowsRail))]
    internal partial bool SidebarHidden { get; private set; }

    /// <summary>Whether the window is under <c>WindowChrome.RailBelow</c> wide, where the sidebar folds to the icon rail; the view judges it from the window's width.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSidebar), nameof(ShowsRail))]
    internal partial bool IsNarrow { get; set; }

    /// <summary>Whether All items, one of its places, Projects or Trash is in view: what the sidebar's main list chooses.</summary>
    internal bool ShowsItemsPlace => Destinations.PlaceOf(_current).Kind == DestinationKind.Entries;

    /// <summary>The sidebar's 56 px icon rail stands in its place: in a window under the rail's width, or once the person hid the sidebar.</summary>
    internal bool ShowsRail => IsNarrow || SidebarHidden;

    /// <summary>Whether the sidebar shows at its full width, with its names and counts.</summary>
    internal bool ShowsSidebar => !ShowsRail;

    /// <summary>View › Hide sidebar and Show sidebar: the sidebar folds to the icon rail, or opens again where the window has room for it.</summary>
    internal void ToggleSidebar() => SidebarHidden = !SidebarHidden;

    /// <summary>The order of the places always at the sidebar's foot.</summary>
    private static readonly DestinationKind[] _footOrder = [DestinationKind.Recommendations, DestinationKind.AgentActivity, DestinationKind.Settings];

    /// <summary>The places at the sidebar's foot, in order: Suggestions while it lists something, then Security, Agents and Settings.</summary>
    internal ObservableCollection<NavItem> FootPlaces { get; }

    /// <summary>Security at the sidebar's foot, whose count says how many findings need review.</summary>
    internal NavItem SecurityPlace => FootPlaces.Single(item => item.Destination.Kind == DestinationKind.Recommendations);

    /// <summary>The foot's row for the place <see cref="Current"/> is, or is under; null on All items and the places above the foot.</summary>
    internal NavItem? SelectedFootPlace
    {
        get => FootPlaces.FirstOrDefault(item => item.Destination == Destinations.PlaceOf(_current));
        set
        {
            if (value is not null)
            {
                Current = value.Destination;
            }
        }
    }

    /// <summary>The vault menu's rows: each open vault and its lock state, with a tick beside the vault in view.</summary>
    internal IReadOnlyList<VaultRow> VaultMenuRows =>
        [.. Account.Vaults.Select(vault => new VaultRow(vault, vault.IsExpanded, vault.IsLocked, SaveMarkOf(vault)) { IsInView = vault == _itemsVault })];

    /// <summary>The sidebar's heading: the vault in view, whose menu switches vaults and whose context menu acts on it.</summary>
    internal VaultRow VaultHeading => new(_itemsVault, _itemsVault.IsExpanded, _itemsVault.IsLocked, SaveMarkOf(_itemsVault));

    /// <summary>The vault menu's choice of a vault: every item of it, or its unlock form while it is locked.</summary>
    [RelayCommand]
    private void ShowVaultFromMenu(VaultRow? row)
    {
        if (row is not null && Account.Vaults.Contains(row.Vault))
        {
            ShowVault(row.Vault);
        }
    }

    /// <summary>
    /// The sidebar's places above its foot, for the vault in view: All items, Favorites once it holds a starred item, Shared with me once an item from
    /// a share link is added, and Trash; then Projects and its projects, and Folders and its folders.
    /// </summary>
    /// <remarks>One list, so the arrow keys walk the sidebar as a person reads it.</remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RailRows))]
    internal partial IReadOnlyList<object> SidebarRows { get; private set; } = [];

    /// <summary>Raised before <see cref="SidebarRows"/> changes, which draws every row again, and before a place leaves <see cref="FootPlaces"/>, either of which would leave the keyboard on nothing.</summary>
    internal event Action? SidebarRedrawing;

    partial void OnSidebarRowsChanging(IReadOnlyList<object> value) => SidebarRedrawing?.Invoke();

    /// <summary>Whether two rows go to the same place, whatever each counts.</summary>
    internal static bool IsSamePlace(object? row, object? other)
    {
        return Equals(Uncounted(row), Uncounted(other));

        static object? Uncounted(object? row) => row switch
        {
            PlaceRow place => place with { Count = string.Empty },
            ProjectRow project => project with { Count = 0 },
            FolderRow folder => folder with { Items = 0 },
            _ => row,
        };
    }

    /// <summary>The rows the rail draws: each place, and each group's label standing for the projects or folders under it.</summary>
    internal IReadOnlyList<object> RailRows => [.. SidebarRows.Where(row => row is PlaceRow or SectionRow)];

    /// <summary>The vault's projects, by name, with how many entries each holds.</summary>
    internal IReadOnlyList<ProjectRow> Projects
    {
        get => _projects;
        private set
        {
            if (_projects.SequenceEqual(value))
            {
                return;
            }

            _projects = value;
            OnPropertyChanged();
            RebuildSidebar();
        }
    }

    /// <summary>The sidebar row for where the shell is, or null on a place the sidebar does not list. Choosing a row goes there.</summary>
    internal object? SelectedSidebarRow
    {
        get
        {
            if (!ShowsItemsPlace)
            {
                return null;
            }

            switch (_current.Kind)
            {
                case DestinationKind.EnvSets:
                    return SidebarRows.OfType<ProjectRow>().FirstOrDefault(row => string.Equals(row.Name, _openProject, StringComparison.Ordinal));
                case DestinationKind.Trash:
                    return PlaceRowOf(_itemsVault, ItemPlace.Trash);
            }

            if (_itemsVault.IsLocked && !_allAccounts)
            {
                return PlaceRowOf(_itemsVault, ItemPlace.All);
            }

            if (_place is ItemPlace.Favorites or ItemPlace.Shared)
            {
                return SidebarRows.OfType<PlaceRow>().FirstOrDefault(row => row.IsTop && row.Place == _place);
            }

            if (_place == ItemPlace.Folder)
            {
                return SidebarRows.OfType<FolderRow>().FirstOrDefault(row => row.Vault == _itemsVault && string.Equals(row.GroupPath, _folder, StringComparison.Ordinal));
            }

            // A saved search opens from the search field and narrows the vault's items, so All items stays the place chosen.
            if (_place == ItemPlace.Smart)
            {
                return PlaceRowOf(_itemsVault, ItemPlace.All);
            }

            return PlaceRowOf(_itemsVault, ItemPlace.All);
        }
        set
        {
            // Replacing the rows makes the list re-select, and write back, whichever row it had.
            if (_rebuildingSidebar || value is null || Equals(value, SelectedSidebarRow))
            {
                return;
            }

            switch (value)
            {
                case PlaceRow { Vault: null } top:
                    ShowPlace(_itemsVault, top.Place, allAccounts: true);
                    break;
                case SectionRow { IsPlace: true }:
                    ShowVaultScreen(_itemsVault, DestinationKind.EnvSets);
                    break;
                case PlaceRow { Place: ItemPlace.Trash, Vault: { } vault }:
                    ShowVaultScreen(vault, DestinationKind.Trash);
                    break;
                case PlaceRow { Vault: { } vault } place:
                    ShowPlace(vault, place.Place, clearSearch: place.Place == ItemPlace.All);
                    break;
                case ProjectRow project:
                    OpenProject(project.Name);
                    break;
                case FolderRow folder:
                    ShowPlace(folder.Vault, ItemPlace.Folder, clearSearch: true, folder: folder.GroupPath);
                    break;
                case SmartGroupRow smart:
                    ShowPlace(smart.Vault, ItemPlace.Smart, smartGroup: smart.Group);
                    break;
                case NavItem item:
                    SelectedFootPlace = item;
                    break;
            }
        }
    }

    /// <summary>The rail's row for <see cref="SelectedSidebarRow"/>: a project's or folder's group, whose label stands for it on the rail, and Projects with none open.</summary>
    internal object? SelectedRailRow
    {
        get => SelectedSidebarRow switch
        {
            ProjectRow => SidebarRows.OfType<SectionRow>().FirstOrDefault(row => row.IsPlace),
            null when _current.Kind == DestinationKind.EnvSets && ShowsItemsPlace => SidebarRows.OfType<SectionRow>().FirstOrDefault(row => row.IsPlace),
            FolderRow => SidebarRows.OfType<SectionRow>().FirstOrDefault(row => !row.IsPlace),
            var row => row,
        };
        set
        {
            if (value is not SectionRow { IsPlace: false } && !Equals(value, SelectedRailRow))
            {
                SelectedSidebarRow = value;
            }
        }
    }

    /// <summary>Locks one vault and leaves every other open; with only the vault in view open, that is the app's lock.</summary>
    internal Task LockAloneAsync(VaultSection vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return OpenOf(vault.Session) is { } open
            ? Vaults!.LockAloneAsync(open)
            : vault.Session.LockAsync(VaultLockReason.Manual);
    }

    /// <summary>Locks every open vault together, as Lock, the idle lock and Ctrl/Cmd+L do.</summary>
    private Task LockAllAsync() =>
        AsksBeforeDroppingShare(ShareLeave.Lock, () => _ = LockEveryVaultAsync()) ? Task.CompletedTask : LockEveryVaultAsync();

    private Task LockEveryVaultAsync() => Vaults?.LockAllAsync(VaultLockReason.Manual) ?? _session.LockAsync(VaultLockReason.Manual);

    /// <summary>Add vault…: opens an existing vault into the local account, its own claim, pipe and rules, and shows its unlock form.</summary>
    [RelayCommand]
    private async Task OpenVaultAsync()
    {
        if (_picker is null || Vaults is null || await _picker.PickExistingAsync().ConfigureAwait(true) is not { } path || _disposed)
        {
            return;
        }

        if (!Core.KdbxHeader.IsVaultFile(path))
        {
            ShowToast("That isn't a KeePass vault. Choose a .kdbx file.", ToastTone.Warning);
            return;
        }

        if (Vaults.Holding(path) is null && Vaults.Listed.Count >= Core.Settings.LocalAccount.MaximumVaults)
        {
            ShowToast($"{AccountSection.LocalTitle} holds {UseText.Vaults(Core.Settings.LocalAccount.MaximumVaults)} at most. Close one first.", ToastTone.Warning);
            return;
        }

        ShowVault(SectionOf(Vaults.Add(path).Session));
    }

    /// <summary>Add vault…: creates a vault where the person chooses and opens it into the local account.</summary>
    [RelayCommand]
    private async Task CreateVaultAsync()
    {
        if (_picker is null || Vaults is null || await _picker.PickNewAsync().ConfigureAwait(true) is not { } path || _disposed)
        {
            return;
        }

        if (Vaults.Listed.Count >= Core.Settings.LocalAccount.MaximumVaults)
        {
            ShowToast($"{AccountSection.LocalTitle} holds {UseText.Vaults(Core.Settings.LocalAccount.MaximumVaults)} at most. Close one first.", ToastTone.Warning);
            return;
        }

        var section = SectionOf(Vaults.Add().Session);
        _creating = (section, path);
        ShowVault(section);
    }

    /// <summary>A vault's menu: closes it and forgets it in the recent list, the local account and the chosen vault; its file stays where it is.</summary>
    internal void CloseVault(VaultSection vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        if (OpenOf(vault.Session) is not { } open)
        {
            return;
        }

        Leave(() =>
        {
            if (_itemsVault == vault)
            {
                _itemsVault = SectionOf(_session);
            }

            Vaults!.Remove(open);
            Count();
            FollowOpenVaults();
            Show(_current);
        });
    }

    /// <summary>The open vault the shell was built on, whose own screens it shows and whose lock alone builds the window again on another.</summary>
    internal AppVaultSession Anchor => _session;

    /// <summary>Lists every item of an open vault's section, or shows its unlock form while it is locked.</summary>
    internal void ShowVaultOf(AppVaultSession session)
    {
        if (Account.Vaults.FirstOrDefault(vault => vault.Session == session) is { } vault)
        {
            ShowVault(vault);
        }
    }

    /// <summary>Lists every item of a vault, or shows its unlock form while it is locked, which ends a search whose results would stand in the form's place.</summary>
    private void ShowVault(VaultSection vault)
    {
        Count();

        ShowPlace(vault, ItemPlace.All, clearSearch: vault.IsLocked && SearchBar.IsSearching);
    }

    /// <summary>
    /// New login in the site's vault, asked for in a page's list and started from the page, whose Save and Cancel put the browser back in
    /// front, or that vault's unlock form where it locked meanwhile.
    /// </summary>
    /// <param name="vaultName">The vault the list named, by its file's name, or empty for the vault in view.</param>
    /// <param name="page">What a new login starts with.</param>
    /// <param name="awaitsClick">Whether the window came up without the keyboard, so New login asks for a click.</param>
    internal void StartLogin(string vaultName, NewLoginPage page, bool awaitsClick)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (_disposed)
        {
            return;
        }

        var named = vaultName.Length > 0 && Vaults?.Named(vaultName) is { } open ? SectionOf(open.Session) : null;

        var vault = named ?? VaultForScreens;

        Leave(() =>
        {
            Search = string.Empty;
            Count();

            if (vault.IsLocked)
            {
                ShowVault(vault);
                return;
            }

            ShowPlace(vault, ItemPlace.All);

            if (Content is EntriesViewModel entries)
            {
                entries.BeginAddOfKindCommand.Press(ItemTemplate.Login);
                entries.NewItem?.StartFrom(page, HandBack, awaitsClick);
            }
        });
    }

    /// <summary>Whether the list's room shows the unlock form of the vault at <paramref name="path"/>.</summary>
    internal bool IsAsking(string path) => Content is LockedVaultViewModel { Vault: var shown } && Core.Settings.ChosenVault.Same(shown.VaultPath, path);

    /// <summary>Shows a locked vault's form for a request, keeping what is typed in one already up.</summary>
    /// <param name="session">The locked vault's session.</param>
    /// <returns>The form, or null while what the person was doing here asks first.</returns>
    internal UnlockViewModel? ShowLocked(AppVaultSession session)
    {
        if (_disposed)
        {
            return null;
        }

        var vault = SectionOf(session);

        // A form already up keeps what is typed in it.
        if (Content is not LockedVaultViewModel shown || shown.Vault != vault)
        {
            Leave(() => ShowVault(vault));
        }

        if (Content is not LockedVaultViewModel locked || locked.Vault != vault)
        {
            return null;
        }

        return locked.Unlock;
    }

    /// <summary>A locked vault's form in the list's room: unlocking it, or creating the vault just added.</summary>
    private LockedVaultViewModel LockedVault()
    {
        var vault = _itemsVault;
        UnlockViewModel? opening = null;
        var unlock = opening = new UnlockViewModel(
            vault.Session,
            Home,
            _picker ?? NoFilePicker.Instance,
            () =>
            {
                var move = opening?.ToolsToMove;

                // An unlock that ends as the shell goes still opens its vault in the window.
                PostEvenDisposed(() =>
                {
                    Unlocked(vault);

                    if (move is { } moved)
                    {
                        _ = MoveToolsAsync(moved.From, moved.To);
                    }
                });
            },
            _post,
            paste: Clipboard.TryPasteIntoAsync,
            tools: Tools);
        FollowLockedForm?.Invoke(unlock);

        if (_creating is { } creating && creating.Vault == vault)
        {
            unlock.BeginCreate(creating.Path);

            // Cancelling the create form drops the place it was for; a created vault is unlocked by then.
            unlock.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(UnlockViewModel.IsCreating) && !unlock.IsCreating && !vault.Session.IsUnlocked)
                {
                    Post(() => DropCreated(vault));
                }
            };
        }
        else if (vault.VaultPath.Length > 0)
        {
            unlock.Offer(vault.VaultPath);
        }

        return new LockedVaultViewModel(vault, unlock);
    }

    private void DropCreated(VaultSection vault)
    {
        if (_creating?.Vault != vault || OpenOf(vault.Session) is not { } open)
        {
            return;
        }

        _creating = null;
        _itemsVault = SectionOf(_session);
        Vaults!.Close(open);
        Count();
        ShowEveryItem();
    }

    /// <summary>A vault unlocked from the unlock card rather than its form in the list's room: counted and shown as if from its form.</summary>
    /// <param name="session">The vault's session.</param>
    internal void UnlockedElsewhere(AppVaultSession session)
    {
        if (!_disposed)
        {
            Unlocked(SectionOf(session));
        }
    }

    /// <summary>A vault unlocked from its form: its places are counted and its items listed.</summary>
    private void Unlocked(VaultSection vault)
    {
        if (_disposed)
        {
            OpenedAfterClosing?.Invoke(vault.Session);
            return;
        }

        if (_creating?.Vault == vault)
        {
            _creating = null;
        }

        CountWhenAVaultChanged();

        if (_itemsVault == vault && Content is LockedVaultViewModel)
        {
            ShowVault(vault);
        }

        OpenedHere?.Invoke(vault.Session);
    }

    /// <summary>The open vault of a section's session, or null where only the vault in view is open.</summary>
    private OpenVault? OpenOf(AppVaultSession session) =>
        Vaults?.All.FirstOrDefault(open => ReferenceEquals(open.Session, session));

    /// <summary>The authority serving a vault, or null.</summary>
    private AppAuthority? AuthorityOf(AppVaultSession session) =>
        OpenOf(session)?.Authority ?? (ReferenceEquals(session, _session) ? Authority : null);

    /// <summary>What ends terminals' grants to load a stage or a project once it is renamed or gone, whichever open vault's approver holds them, since a terminal attached to one vault can load from another.</summary>
    /// <param name="vault">The vault the stage is in.</param>
    /// <param name="project">The project.</param>
    /// <param name="stage">The stage, or null for every stage.</param>
    private Action ShellGrantsOf(AppVaultSession vault, string project, string? stage)
    {
        if (vault.Identity is not { } identity || vault.Read(open => ShellGrantScope.Of(open, identity, project, stage), null) is not { } gone)
        {
            return () => { };
        }

        return () =>
        {
            foreach (var authority in Vaults?.All.Select(open => open.Authority) ?? (Authority is { } only ? [only] : []))
            {
                authority.EndShellGrants(gone);
            }
        };
    }

    /// <summary>The unlocked vaults' sections, the one in view first.</summary>
    private IReadOnlyList<VaultSection> UnlockedSections => [.. Account.Vaults.Where(vault => !vault.IsLocked)];

    /// <summary>A screen's vault picker: each unlocked vault, after every one of them where <paramref name="withAll"/>.</summary>
    private List<VaultChoice> VaultChoices(bool withAll)
    {
        List<VaultChoice> choices = withAll ? [new VaultChoice(Strings.AllVaults, null)] : [];
        choices.AddRange(UnlockedSections.Select(vault => new VaultChoice(vault.Title, vault.Session)));
        return choices;
    }

    /// <summary>The section a picker's choice names, or <paramref name="otherwise"/> when it is not unlocked now.</summary>
    private VaultSection Chosen(VaultSection? chosen, VaultSection otherwise) =>
        chosen is { IsLocked: false } && Account.Vaults.Contains(chosen) ? chosen : otherwise;

    /// <summary>The vault a screen that acts on one vault shows first: the vault in view, or the window's own while that is locked.</summary>
    private VaultSection VaultForScreens => _itemsVault.IsLocked ? SectionOf(_session) : _itemsVault;

    /// <summary>A tap or a rail menu choice can repeat a selection without changing the list's selected row.</summary>
    internal void ActivateSidebarRow(object row)
    {
        if (!Equals(row, SelectedSidebarRow))
        {
            SelectedSidebarRow = row;
        }
        else if (row is PlaceRow { Place: ItemPlace.All } && _place == ItemPlace.Smart)
        {
            ShowPlace(_itemsVault, ItemPlace.All, clearSearch: true);
        }
        else if (row is FolderRow or PlaceRow { Place: ItemPlace.All } && SearchBar.HasSearch)
        {
            SearchBar.Clear();
        }
    }

    /// <summary>Every item of the vault in view.</summary>
    internal void ShowEveryItem()
    {
        ShowPlace(_itemsVault, ItemPlace.All);
    }

    /// <summary>
    /// The vault New adds to, which its menu names: the vault in view, or the first open one while that is locked, as on a place listing every
    /// open vault, which outlasts the lock, or on Settings.
    /// </summary>
    private VaultSection VaultForItems => _itemsVault.IsLocked && UnlockedSections is [var open, ..] ? open : _itemsVault;

    /// <summary>Raised when ⌘N asks for New's menu.</summary>
    internal event EventHandler? NewMenuRequested;

    /// <summary>File › New item… and ⌘N: opens New's menu, where the person chooses what to make.</summary>
    internal void OpenNewMenu() => NewMenuRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>One of New's templates: its form, saving in the vault its menu names.</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void NewItemOfKind(ItemTemplate kind) => OnItemsPlace()?.BeginAddOfKindCommand.Press(kind);

    /// <summary>The heading of New's menu, naming the vault it adds to.</summary>
    internal string NewItemHeading => $"New in {VaultForItems.Title}";

    /// <summary>Whether the vault New adds to can be changed.</summary>
    internal bool CanAdd => VaultForItems.CanChange;

    /// <summary>What New's tooltip says: the vault it adds to, or why nothing can be added to it.</summary>
    internal string NewTip => VaultForItems.Session.Changes.ReadOnlyNote ?? NewItemHeading;

    private bool CanImport => VaultForScreens.CanChange;

    /// <summary>What New and the other commands that add to the vault in view say, once that vault or what its file allows changed.</summary>
    private void NotifyNew()
    {
        OnPropertyChanged(nameof(NewItemHeading));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(NewTip));

        foreach (var command in (IRelayCommand[])[NewItemOfKindCommand, NewProjectCommand, NewFolderCommand, NewSmartGroupCommand, ImportCommand, ImportEnvCommand, ShareCommand])
        {
            command.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Whether New adds to one of several unlocked vaults, so its menu names the one.</summary>
    internal bool AddsToOneOfSeveralVaults => UnlockedSections.Count > 1;

    private EntriesViewModel? OnItemsPlace()
    {
        // A locked vault's items are its unlock form, so the item goes to the vault New's menu names.
        if (_itemsVault.IsLocked && !_allAccounts)
        {
            ShowPlace(VaultForItems, ItemPlace.All);
        }
        else if (_current.Kind != DestinationKind.Entries)
        {
            Current = Destinations.Of(DestinationKind.Entries);
        }

        return Content as EntriesViewModel;
    }

    /// <summary>What the title bar's search says while empty: how many items its scope holds, the name of the place in view while that holds none, or Search while no vault it would search is open.</summary>
    internal string SearchPlaceholder =>
        VaultsIn(SearchBar.Scope).Count == 0 ? Strings.Search
        : CountIn(SearchBar.Scope) is > 0 and var count ? UseText.SearchItems(count)
        : SearchBar.Scope == SearchScope.AllVaults ? Strings.SearchAllVaults
        : UseText.SearchVault(SearchBar.Scope == SearchScope.ThisFolder ? PlaceName() : _itemsVault.Title);

    private PlaceRow? PlaceRowOf(VaultSection vault, ItemPlace place) =>
        SidebarRows.OfType<PlaceRow>().FirstOrDefault(row => row.Vault == vault && row.Place == place);

    /// <summary>The section of an open vault's session, made the first time it is asked for.</summary>
    internal VaultSection SectionOf(AppVaultSession session)
    {
        if (ReferenceEquals(session, _itemsVault.Session))
        {
            return _itemsVault;
        }

        if (!_sections.TryGetValue(session, out var section))
        {
            section = new VaultSection(session, () => Vaults?.PathOf(session));
            _sections[session] = section;
        }

        return section;
    }

    /// <summary>Lists one of a vault's places on Items: a kind's, or a folder's or smart group's when one is given.</summary>
    private void ShowPlace(VaultSection vault, ItemPlace place, bool clearSearch = false, bool allAccounts = false, string? folder = null, SmartGroup? smartGroup = null) => Leave(() =>
    {
        if (clearSearch && SearchBar.HasSearch)
        {
            SearchBar.Clear();
        }

        var switched = vault != _itemsVault || _allAccounts != allAccounts;
        _itemsVault = vault;
        _place = place;
        _folder = folder;
        _smartGroup = smartGroup;
        _allAccounts = allAccounts;
        SearchBar.PlaceChanged();

        if (switched && _current.Kind == DestinationKind.Entries)
        {
            Show(_current);
        }
        else
        {
            MoveTo(Destinations.Of(DestinationKind.Entries));
        }

        if (Content is EntriesViewModel entries)
        {
            entries.Show(place, folder, smartGroup);
        }

        RebuildSidebar();
        OnPropertyChanged(nameof(SelectedSidebarRow));
        OnPropertyChanged(nameof(SearchPlaceholder));
        NotifyNew();
        OnPropertyChanged(nameof(VaultHeading));
        OnPropertyChanged(nameof(VaultMenuRows));
    });

    /// <summary>Lists every item of <paramref name="vault"/> on Items.</summary>
    private void ShowEveryItemNow(VaultSection vault)
    {
        var switched = vault != _itemsVault || _allAccounts;
        _itemsVault = vault;
        _place = ItemPlace.All;
        _folder = null;
        _smartGroup = null;
        _allAccounts = false;
        SearchBar.PlaceChanged();

        if (switched && _current.Kind == DestinationKind.Entries)
        {
            Show(_current);
        }
        else
        {
            MoveTo(Destinations.Of(DestinationKind.Entries));
        }

        if (Content is EntriesViewModel entries)
        {
            entries.Place = ItemPlace.All;
        }

        OnPropertyChanged(nameof(SelectedSidebarRow));
    }

    /// <summary>Shows a vault's Environments or Trash.</summary>
    private void ShowVaultScreen(VaultSection vault, DestinationKind kind) => Leave(() => ShowVaultScreenNow(vault, kind));

    private void ShowVaultScreenNow(VaultSection vault, DestinationKind kind)
    {
        var switched = vault != _itemsVault;
        _itemsVault = vault;
        _allAccounts = false;
        SearchBar.PlaceChanged();

        if (switched && _current.Kind == kind)
        {
            Show(_current);
        }
        else
        {
            MoveTo(Destinations.Of(kind));
        }

        RebuildSidebar();
        OnPropertyChanged(nameof(SelectedSidebarRow));
        OnPropertyChanged(nameof(VaultHeading));
        OnPropertyChanged(nameof(VaultMenuRows));
    }

    private List<object> SidebarOf()
    {
        var vault = _itemsVault;
        List<object> rows = [new PlaceRow(vault, ItemPlace.All, vault.IsLocked ? string.Empty : Shown(vault.CountOf(ItemPlace.All)))];

        // Favorites and Shared with me list every open vault's, as the search's All vaults does. Favorites waits until the vault in view has a
        // starred item, or while it is the place in view, so a star taken off there by mistake can be put back.
        if (HasFavorites || _place == ItemPlace.Favorites)
        {
            rows.Add(new PlaceRow(null, ItemPlace.Favorites, Shown(Account.Vaults.Sum(open => open.CountOf(ItemPlace.Favorites)))));
        }

        // Shared with me waits until an item from a share link is added, or while it is the place in view.
        var shared = Account.Vaults.Sum(open => open.CountOf(ItemPlace.Shared));
        if (shared > 0 || _place == ItemPlace.Shared)
        {
            rows.Add(new PlaceRow(null, ItemPlace.Shared, Shown(shared)));
        }

        if (vault.IsLocked)
        {
            return rows;
        }

        rows.Add(new PlaceRow(vault, ItemPlace.Trash, string.Empty));
        rows.Add(new SectionRow(ItemPlace.Environments));
        var renaming = (Content as EnvSetsViewModel)?.RenamingProject;
        rows.AddRange(_projects.Select(project => string.Equals(project.Name, renaming?.Name, StringComparison.Ordinal) ? project with { Renaming = renaming } : project));

        // A project just made holds nothing yet, so the vault doesn't list it; the sidebar does while it is open, after the vault's; so does one whose rename is being saved.
        if (_openProject is { } open && !_projects.Any(project => string.Equals(project.Name, open, StringComparison.Ordinal)))
        {
            rows.Add(new ProjectRow(open, 0) { Renaming = renaming });
        }

        if (vault.Folders.Count > 0)
        {
            rows.Add(new SectionRow(ItemPlace.Folder));
            rows.AddRange(vault.Folders.Select(folder => new FolderRow(vault, folder.GroupPath, folder.Name, folder.Count)));
        }

        return rows;
    }

    private bool HasFavorites => _itemsVault.CountOf(ItemPlace.Favorites) > 0;

    /// <summary>Leaving Favorites once the vault in view has none: its row goes, and coming back to the items lists them all.</summary>
    private void ForgetEmptyFavorites()
    {
        if (_place == ItemPlace.Favorites && !HasFavorites)
        {
            _place = ItemPlace.All;
            _allAccounts = false;
            SearchBar.PlaceChanged();
            RebuildSidebar();
        }
    }

    private static string Shown(int count) => UseText.Count(count, hideZero: true);

    private void ShowSecurityCount()
    {
        var needsReview = Recommendations.NeedsReview + _scans.Values.Sum(scan => scan.NeedsReview);
        SecurityPlace.Count = needsReview > 0 ? needsReview.ToString(CultureInfo.InvariantCulture) : string.Empty;
        ListSuggestions();
    }

    /// <summary>Replaces the sidebar's rows when they differ, keeping the list from writing back the row it had.</summary>
    private void RebuildSidebar()
    {
        SearchBar.Placeholder = SearchPlaceholder;
        var rows = SidebarOf();

        if (rows.SequenceEqual(SidebarRows))
        {
            return;
        }

        _rebuildingSidebar = true;

        try
        {
            SidebarRows = rows;
        }
        finally
        {
            _rebuildingSidebar = false;
        }

        OnPropertyChanged(nameof(SelectedSidebarRow));
    }

    /// <summary>The open vaults' sections, the one in view first, keeping each one's folds.</summary>
    private IReadOnlyList<VaultSection> Sections()
    {
        var sessions = Vaults?.Listed.Select(vault => vault.Session).ToList() ?? [_session];

        if (!sessions.Contains(_session))
        {
            sessions.Insert(0, _session);
        }

        foreach (var gone in _sections.Keys.Where(session => !sessions.Contains(session)).ToList())
        {
            _sections.Remove(gone);
        }

        return [.. sessions.Select(SectionOf)];
    }

    /// <summary>The sections of the vaults open now, which the local account lists from here on; the vault in view is one of them.</summary>
    private IReadOnlyList<VaultSection> ListVaults()
    {
        var inView = SectionOf(_session);
        _sections[_session] = inView;
        var sections = Sections();

        if (!sections.Contains(_itemsVault))
        {
            _itemsVault = inView;
        }

        if (!sections.SequenceEqual(Account.Vaults))
        {
            Account = Account with { Vaults = sections };
        }

        return sections;
    }

    /// <summary>Counts each vault's places and the projects of the vault in view for the sidebar, and its lock state.</summary>
    /// <param name="edited">The vault an edit changed, which with any vault opened, closed, locked or unlocked since its count is all that is counted again; null counts every vault.</param>
    private void Count(AppVaultSession? edited = null)
    {
        if (_disposed)
        {
            return;
        }

        var sections = ListVaults();

        // Every edit raises its own vault's count, so a vault neither edited nor opened again since its count still holds it.
        foreach (var section in sections.Where(section => edited is null || ReferenceEquals(section.Session, edited) || !section.CountsVaultOpenNow))
        {
            section.Count();
        }

        Toasts.KeepReportsFrom(UnlockedSections.Select(section => section.Session.Identity?.Key));
        FollowVaults();
        KeepScans();

        IReadOnlyList<ProjectListing> projects = [];

        if (_itemsVault.Session.IsUnlocked)
        {
            // Null when the vault locked as its section read it.
            if (_itemsVault.Projects is not { } listed)
            {
                return;
            }

            projects = listed;
        }

        _projects = [.. projects.Select(project => new ProjectRow(project.Name, project.Environments.SelectMany(environment => environment.Items).DistinctBy(item => (item, item.Uuid)).Count()))];
        OnPropertyChanged(nameof(Projects));
        RebuildSidebar();
    }

    /// <summary>Shows and counts again when another vault opened, locked or closed since the screen last followed them; the status tick asks.</summary>
    internal void CountWhenAVaultChanged()
    {
        // The share dialog holds its item's title and a typed passphrase, so it closes with its vault's lock whichever count saw the lock first.
        if (_shareVault is { IsUnlocked: false })
        {
            CloseShare();
        }

        if (Vaults is null || string.Equals(LockStates([.. Vaults.Listed.Select(vault => SectionOf(vault.Session))]), _followedStates, StringComparison.Ordinal))
        {
            return;
        }

        var contentLocked = _contentVaults.Any(session => !session.IsUnlocked);

        // Only results on screen outlast the lock of the vault in view: a search left behind for another screen ends with it.
        if (_itemsVault.IsLocked && Content is not EntriesViewModel && _followedStates.Split(',').Contains(LockState(_itemsVault, locked: false)))
        {
            ForgetSearchLeftBehind();
        }

        // A New item form or an Edit with something typed stays through another vault's lock, unlock or opening; only the list beside it is read again.
        var typing = EntriesInView is { OpenForm: { OutlivesAnotherVaultsLock: true } form } listed ? (Items: listed, Form: form) : default;
        RememberDroppedEdit();

        // The list keeps its own vault while that is open, and otherwise goes on from the vault being typed for.
        if (typing.Items is { } items)
        {
            _itemsVault = SectionOf(items.Home.IsUnlocked ? items.Home : typing.Form.SavesIn);
        }

        // A place listing every open vault outlasts the lock of the one in view.
        if (_itemsVault.IsLocked && !_allAccounts)
        {
            _place = ItemPlace.All;
            _folder = null;
            _smartGroup = null;
        }

        ListVaults();
        FollowOpenVaults();

        // Nothing read from a vault outlives its lock, a screen of several vaults reads them again, and a locked vault's place shows its form.
        var stale = contentLocked || (EntriesInView is null ? _contentSpansVaults : ListsEveryVault)
            || (ShowsItemsPlace && ShowsLockedForm != Content is LockedVaultViewModel);

        if (stale && ShowsItemsPlace && _itemsVault.IsLocked && !_allAccounts && _current.Kind != DestinationKind.Entries)
        {
            MoveTo(Destinations.Of(DestinationKind.Entries));
        }
        else if (stale && typing.Items is { Home.IsUnlocked: true } shown)
        {
            shown.ListBeside(OthersListed(_itemsVault));
            _contentVaults = ContentVaults();
        }
        else if (stale && !contentLocked && EntriesInView is { } beside && ReferenceEquals(beside.Home, VaultForItems.Session))
        {
            // A vault that opened only adds its items, so the item in the pane stays open.
            beside.ListBeside(OthersListed(VaultForItems));
            _contentVaults = ContentVaults();
        }
        else if (stale && typing.Items?.HandOver() is { } handed)
        {
            Show(_current);
            TakeOver(handed);
        }
        else if (stale)
        {
            Show(_current);
        }

        Count();
        OnPropertyChanged(nameof(VaultMenuRows));
        OnPropertyChanged(nameof(SearchPlaceholder));
        NotifyNew();
        OnPropertyChanged(nameof(SelectedSidebarRow));
        ShowDroppedEdits();
    }

    private static string LockStates(IReadOnlyList<VaultSection> sections) =>
        string.Join(",", sections.Select(section => LockState(section, section.IsLocked)));

    private static string LockState(VaultSection section, bool locked) =>
        string.Create(CultureInfo.InvariantCulture, $"{section.Session.GetHashCode()}:{locked}");

    private void SetCount(DestinationKind kind, int count)
    {
        foreach (var item in FootPlaces.Where(item => item.Destination.Kind == kind))
        {
            item.Count = count > 0 ? count.ToString(CultureInfo.InvariantCulture) : string.Empty;
        }
    }
}
