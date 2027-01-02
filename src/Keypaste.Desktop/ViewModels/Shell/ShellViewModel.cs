using System.Collections.Concurrent;
using Keypaste.Core;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Linking;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;

using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Suggestions;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Messages.Requests;

namespace Keypaste.Desktop.ViewModels.Shell;

internal sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan _statusTick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _countdownTick = TimeSpan.FromSeconds(1);

    private readonly AppVaultSession _session;
    private readonly IVaultFilePicker? _picker;
    private readonly IWebLauncher? _web;
    private readonly TimeProvider _clock;
    private readonly Action<Action>? _post;
    private readonly ITimer? _statusTimer;

    // What the Agents page last opened reads and changes; the page ends its own as it closes.
    private VaultAgents? _agentAccess;
    private AgentTools? _agentTools;

    private VaultFileWatch? _ownWatch;
    private readonly Dictionary<AppVaultSession, FollowedWatch?> _followed = [];
    private AppVaultSession? _statusSession;
    private ITimer? _countdownTimer;
    private TimeSpan _lockWindow;
    private DateTimeOffset _warnedWall;
    private long _warnedStamp;
    private Destination _current;
    private string _search = string.Empty;
    private IReadOnlyList<ProjectRow> _projects = [];
    private string? _openProject;
    private ItemPlace _kind = ItemPlace.All;
    private int _conflictedCopiesSaid;
    private bool _agentsServing;
    private bool _agentsRefusing;
    private string _agentsDetail = string.Empty;
    private string? _reloadFailure;
    private readonly Dictionary<AppVaultSession, DateTimeOffset> _updatedAt = [];

    // The vaults changed since the sidebar last counted them. A save marks its own on the thread pool.
    private readonly ConcurrentDictionary<AppVaultSession, long> _uncounted = [];
    private readonly ReadsAhead<VaultSection.Counted> _countedAhead = new();

    // Saved since Security last checked them, while more is being written.
    private readonly ConcurrentDictionary<AppVaultSession, byte> _unchecked = [];

    // Changed from outside the window since the screen in view last read them.
    private readonly ConcurrentDictionary<AppVaultSession, long> _unshown = [];

    // Tells one change marked in those from the next.
    private long _marks;
    private readonly AppUpdates? _updates;
    private bool _noticeStays;
    private readonly Action<string, string?, int?>? _openInPlace;
    private Action? _discard;
    private Action? _keep;
    private bool _disposed;
    private readonly Dictionary<AppVaultSession, RecommendationsViewModel> _scans = [];
    private IReadOnlyList<AppVaultSession> _contentVaults = [];
    private bool _contentSpansVaults;
    private VaultSection? _settingsVault;
    private PlaceSection? _openingSettingsSection;
    private VaultSection? _securityVault;

    internal ShellViewModel(
        AppVaultSession session,
        string? home,
        AppAuthority? authority,
        IAppClipboard? clipboard = null,
        TimeProvider? clock = null,
        Action<Action>? post = null,
        DesktopPreferences? preferences = null,
        string? notice = null,
        IVaultFilePicker? picker = null,
        Action<string, string?, int?>? openInPlace = null,
        IWebLauncher? web = null,
        bool isInView = true,
        Generators? generators = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        _session = session;
        _web = web;
        Notice = notice;
        _picker = picker;
        _openInPlace = openInPlace;
        Home = home;
        Authority = authority;
        Preferences = preferences ?? new DesktopPreferences(home);
        Generators = generators ?? new Generators(Preferences);
        Generators.PropertyChanged += OnGeneratorChanged;
        Generators.NotKept += OnGeneratedNotKept;
        SidebarHidden = Preferences.Current.SidebarHidden;
        Tables = TableStates.Read(Preferences.Current.TableSorts);
        _clock = clock ?? TimeProvider.System;
        _post = post;

        // Owned here rather than by each screen, so a copy made on Items still counts down after a
        // move to Environments, and the lock clears it with everything else the shell built.
        Clipboard = new ClipboardCountdown(
            clipboard ?? NoClipboard.Instance,
            _clock,
            post,
            Preferences.ClearsCopiedAfter);

        LockCommand = new AsyncRelayCommand(LockAllAsync);
        Toasts = new ToastStack(_clock, Post) { IsInView = isInView };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(HasImport) or nameof(HasShare) or nameof(HasReceived) or nameof(HasDiscardPrompt) or nameof(HasGenerator) or nameof(HasGeneratorHistory))
            {
                Toasts.IsHeld = HasImport || HasShare || HasReceived || HasDiscardPrompt || HasGenerator || HasGeneratorHistory;
            }

            if (e.PropertyName is nameof(SearchPlaceholder) or nameof(SelectedSidebarRow))
            {
                SearchBar.ScopesChanged();
            }

            if (e.PropertyName == nameof(SelectedSidebarRow))
            {
                OnPropertyChanged(nameof(SelectedRailRow));
            }
        };
        BackCommand = new RelayCommand(() => Current = Destinations.UpOf(Current), () => HasBack);
        ShareCommand = new RelayCommand<EntryName>(OpenShare, item => item is not null && Share is null && SharedFrom(item).Changes.Allowed);
        ImportCommand = new AsyncRelayCommand(() => OpenImportSheetAsync(), () => _picker is not null && !HasImport && CanImport);
        ExportCommand = new RelayCommand(OpenExportSheet, () => _picker is not null && VaultForScreens.Session.IsUnlocked && !HasImport);
        CancelTouchCommand = new RelayCommand(_session.CancelHardwareKeyWait, () => IsWaitingForTouch);

        FootPlaces = [.. _footOrder.Select(kind => new NavItem(Destinations.Of(kind)) { HasDot = kind == DestinationKind.AgentActivity })];
        _current = Destinations.Places[0];
        _itemsVault = new VaultSection(session);
        Account = new AccountSection(AccountSection.LocalTitle, [_itemsVault]);
        SidebarRows = SidebarOf();

        _session.LockingSoon += OnLockingSoon;
        _session.WaitingForTouch += OnWaitingForTouch;
        _ownWatch = new VaultFileWatch(session);

        if (authority is not null)
        {
            authority.TerminalEdited += OnTerminalEdited;
            authority.RulesChanged += OnRulesChanged;
            authority.RulesChangeUnrecorded += OnRulesChangeUnrecorded;
            authority.PairingsChanged += OnSetUpChanged;
        }

        HiddenSuggestions = new HiddenSuggestions(Preferences);
        Suggestions = new SuggestionsViewModel(() => HiddenSuggestions);
        Suggestions.Listed += (_, _) => PlaceSuggestions();

        AccessStrip = new AccessStripViewModel(
            () => Rules is { } rules ? Core.Agents.AccessUntilLock.Holders(rules) : [],
            agent => Rules is { } rules ? Core.Agents.AccessUntilLock.KeptBeyond(rules, agent, _clock.GetUtcNow()) : 0,
            EndAccess,
            ReviewAccess);
        AccessStrip.PropertyChanged += OnAccessStripChanged;

        if (authority is not null && _session.Identity is { } identity)
        {
            EntryActivity = new EntryActivitySource(
                authority, KeypasteHome.AuditPath(home), identity.Key, _clock, post);
        }

        Recommendations = new RecommendationsViewModel(session, home, OpenEntry, post, Preferences, web, name => ChangePassword(name, session)) { Toast = ShowToast };
        Recommendations.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(RecommendationsViewModel.NeedsReview) or nameof(RecommendationsViewModel.IsEmpty))
            {
                ShowSecurityCount();
            }

            if (e.PropertyName == nameof(RecommendationsViewModel.ConflictedCopies))
            {
                SayWhenACopyArrives();
            }
        };

        // Shown here rather than on the first navigation: assigning Current the destination it
        // already holds changes nothing, so the shell would open on a blank pane.
        Show(_current);
        ShowSecurityCount();
        ReadAuthority();
        ReadVaultStatus();

        _statusTimer = _clock.CreateTimer(_ => Post(OnStatusTick), null, _statusTick, _statusTick);
    }

    /// <summary>The .env files kept in projects' folders on this computer, in place of the open vault's own; null shows those.</summary>
    internal IProjectFiles? ProjectFiles { get; init; }

    /// <summary>
    /// What the restore that opened this vault did, what a merge of another program's save carried and named, or where a save left
    /// another program's data, until it is dismissed or the vault locks; a later notice follows one naming a conflict or that data
    /// rather than replacing it.
    /// </summary>
    /// <remarks>
    /// Said after the fact as well as before it, because only afterwards is it known whether the
    /// replaced file was kept, was already kept, or was never there.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice), nameof(ShowsUpgradeBackup), nameof(HasToastNotice), nameof(HasMergeNotice), nameof(NoticeHeadline), nameof(NoticeDetails))]
    internal partial string? Notice { get; private set; }

    internal bool HasNotice => Notice is not null;

    /// <summary>Whether the notice tells a merge of another program's save, which the foot's strip says above the access strip (A20).</summary>
    internal bool HasMergeNotice => HasNotice && _noticeIsMerge;

    /// <summary>Whether the notice is a toast at the window's foot: anything but a merge.</summary>
    internal bool HasToastNotice => HasNotice && !_noticeIsMerge;

    /// <summary>The notice's first line, said in the ink: the upgrade's "Vault upgraded. …".</summary>
    internal string? NoticeHeadline => Notice?.Split('\n', 2)[0];

    /// <summary>The notice's lines after its first, in muted under it, such as what an upgrade changed; null for a notice of one line.</summary>
    internal string? NoticeDetails => Notice?.Split('\n', 2) is [_, var details] ? details : null;

    /// <summary>The notice's machine names, which its strip sets in the monospace, split by a bar.</summary>
    [ObservableProperty]
    internal partial string? NoticeMachineNames { get; private set; }

    private bool _noticeIsMerge;

    /// <summary>How each table was sorted and sized, which outlives the screens drawing them and is kept with the window.</summary>
    internal TableStates Tables { get; }

    /// <summary>The table in view whose order Reset list order takes back, or null; Activity has no order to reset.</summary>
    internal TableState? TableInView => Content switch
    {
        EntriesViewModel => Tables.Items,
        TrashViewModel => Tables.Trash,
        _ => null,
    };

    /// <summary>What the notice says while the file holds another program's save that keypaste did not merge, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVaultChanged))]
    internal partial string? VaultChanged { get; private set; }

    internal bool HasVaultChanged => VaultChanged is not null;

    /// <summary>What a save keypaste did not merge means for agents, which the notice's tooltip holds while the notice says why, or null.</summary>
    [ObservableProperty]
    internal partial string? VaultChangedDetail { get; private set; }

    /// <summary>What the vault holds has just changed under the screen, whichever screen is open and whether or not it reads again.</summary>
    internal event Action? VaultMoved;

    /// <summary>The merge of another program's save the vault in view's watch started, or a completed task when none runs.</summary>
    internal Task Merging => WatchOf(ShownSession)?.Merging ?? Task.CompletedTask;

    /// <summary>The vault whose save state the title bar shows and whose banner offers Reload: the vault in view.</summary>
    private AppVaultSession ShownSession => VaultForScreens.Session;

    /// <summary>The watch merging another program's save of a vault's file.</summary>
    private VaultFileWatch? WatchOf(AppVaultSession session) =>
        OpenOf(session)?.Watch ?? (ReferenceEquals(session, _session) ? _ownWatch : null);

    /// <summary>A vault's file name, as a notice names it.</summary>
    private string FileNameOf(AppVaultSession session) =>
        (Vaults?.PathOf(session) ?? session.VaultPath) is { } path ? Shown(Path.GetFileName(path)) : string.Empty;

    /// <summary>Whether a save is waiting for the vault's YubiKey to be touched.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelTouchCommand))]
    [NotifyPropertyChangedFor(nameof(TouchKeyLabel))]
    internal partial bool IsWaitingForTouch { get; private set; }

    /// <summary>The key a save waits on, as its sheet names it: "YubiKey · slot 2".</summary>
    internal string TouchKeyLabel => UseText.HardwareKey(_session.HardwareKeySlot);

    /// <summary>Stops waiting for the YubiKey, so the save fails and writes nothing.</summary>
    internal RelayCommand CancelTouchCommand { get; }

    /// <summary>Recommendations, checked on unlock and after each save, and listed only on their screen under Settings.</summary>
    internal RecommendationsViewModel Recommendations { get; }

    /// <summary>The auto-clearing clipboard, and the toast that counts it down.</summary>
    internal ClipboardCountdown Clipboard { get; }

    /// <summary>The value of <c>KEYPASTE_HOME</c>, or null.</summary>
    internal string? Home { get; }

    /// <summary>What serves this vault to agents, or null where nothing does.</summary>
    internal AppAuthority? Authority { get; }

    /// <summary>What agents did with this vault's entries, read every few seconds; null where nothing serves agents.</summary>
    internal EntryActivitySource? EntryActivity { get; }


    /// <summary>The preferences the app was composed from.</summary>
    /// <remarks>
    /// Held here rather than re-read by the Settings screen, so the screen shows the timeout and
    /// theme that are actually in force. Two independent reads of one file agree only until they
    /// do not, and the moment they disagree is the moment a person is looking at a security
    /// setting that is not the one protecting them.
    /// </remarks>
    internal DesktopPreferences Preferences { get; }

    internal CaptureWarning CaptureWarning { get; init; } = new();

    /// <summary>Goes up from a screen to the screen or place it sits under.</summary>
    internal RelayCommand BackCommand { get; }

    /// <summary>Whether the shell shows a screen under a place, which offers Back.</summary>
    internal bool HasBack => _current.HasBack;

    /// <summary>What Back says: the screen or place it returns to.</summary>
    internal string BackTitle => Destinations.UpOf(_current).Title;

    /// <summary>An item's ⋯ menu: Share…, as a dialog over the screen.</summary>
    internal RelayCommand<EntryName> ShareCommand { get; }

    /// <summary>The share dialog while it is open, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShare))]
    [NotifyCanExecuteChangedFor(nameof(ShareCommand))]
    internal partial SharingViewModel? Share { get; private set; }

    internal bool HasShare => Share is not null;

    /// <summary>Opens the import sheet, which asks what kind of file and which, then shows its dialog over the shell.</summary>
    internal AsyncRelayCommand ImportCommand { get; }

    /// <summary>Opens the export sheet, which leads into the save dialog for an encrypted copy.</summary>
    internal RelayCommand ExportCommand { get; }

    /// <summary>The import sheet while it is open, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportSheet), nameof(HasImport))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand), nameof(ExportCommand))]
    internal partial ImportSheetViewModel? ImportSheet { get; private set; }

    /// <summary>The export sheet while it is open, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportSheet), nameof(HasImport))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand), nameof(ExportCommand))]
    internal partial ExportSheetViewModel? ExportSheet { get; private set; }

    internal bool HasImportSheet => ImportSheet is not null;

    internal bool HasExportSheet => ExportSheet is not null;

    /// <summary>The KeePass database import dialog while it is open, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKdbxImport), nameof(HasImport))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand), nameof(ExportCommand))]
    internal partial KdbxImportViewModel? Import { get; private set; }

    /// <summary>The export import dialog while it is open, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportImport), nameof(HasImport))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand), nameof(ExportCommand))]
    internal partial ExportImportViewModel? ExportImport { get; private set; }

    internal bool HasKdbxImport => Import is not null;

    internal bool HasExportImport => ExportImport is not null;

    /// <summary>Whether an import or export sheet or either import dialog is open, which holds the menus, toasts and dropped files back.</summary>
    internal bool HasImport => Import is not null || ExportImport is not null || ImportSheet is not null || ExportSheet is not null;

    /// <summary>
    /// Shows the import dialog for <paramref name="path"/>, replacing one already open: the KeePass database dialog for a file
    /// whose KeePass header reads, the export dialog for one an export reader recognizes, and otherwise the KeePass database
    /// dialog's refusal, naming the exports it is not either.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="into">The vault its items come into, which the import sheet named; null for the vault in view. Nothing opens once it has locked.</param>
    internal void OpenImport(string path, AppVaultSession? into = null)
    {
        ArgumentNullException.ThrowIfNull(path);

        var vault = into ?? ShownSession;

        if (_disposed || !vault.IsUnlocked)
        {
            return;
        }

        Import?.Dispose();
        ExportImport?.Dispose();

        var readers = Core.Import.ExportImport.Readers;

        if (!Core.Import.KdbxImport.TryProbe(path, out _, out _) && Core.Import.ExportImport.Recognize(path, readers) is not null)
        {
            var export = new ExportImportViewModel(vault, path, Imported, readers, _picker is null ? null : () => PickImportAsync(vault), _post, _picker is null ? null : () => _ = OpenImportSheetAsync(ImportKind.Export, path, SectionOf(vault)));

            export.Closed += (_, _) =>
            {
                if (ReferenceEquals(ExportImport, export))
                {
                    ExportImport = null;
                }
            };

            ExportImport = export;
            _ = export.ReadAsync();
            return;
        }

        var import = new KdbxImportViewModel(
            vault,
            path,
            _openInPlace ?? ((_, _, _) => _session.Lock(VaultLockReason.Manual)),
            Imported,
            _picker is null ? null : _picker.PickKeyfileAsync,
            _picker is null ? null : () => PickImportAsync(vault),
            Clipboard.TryPasteIntoAsync,
            _post,
            [.. readers.Select(reader => reader.Format)]);

        import.Closed += (_, _) =>
        {
            if (ReferenceEquals(Import, import))
            {
                Import = null;
            }
        };

        Import = import;
    }

    /// <summary>Says what an import copied, and rebuilds the screen so it lists the new items.</summary>
    private void Imported(string message)
    {
        if (_disposed)
        {
            return;
        }

        ShowDone(message);

        if (Content is not IHoldsDraft { UnsavedDraft: not null })
        {
            Show(_current);
        }
    }

    private Task OpenImportSheetAsync(ImportKind kind = ImportKind.KeePass, string file = "", VaultSection? into = null)
    {
        if (_picker is { } picker && !_disposed)
        {
            var vault = into ?? VaultForScreens;
            ShowImportSheet(vault, close => new ImportSheetViewModel(
                vault.Title,
                ProjectsOf(vault),
                (Content as EnvSetsViewModel)?.OpenProject?.Name,
                new ImportPickers(picker.PickImportAsync, picker.PickDotEnvAsync),
                new ImportDestinations(path => OpenImport(path, vault.Session), (project, path) => ReviewDotEnv(vault, project, path)),
                close)
            {
                Kind = kind,
                File = file,
            });
        }

        return Task.CompletedTask;
    }

    private static string[] ProjectsOf(VaultSection vault) => [.. (vault.Projects ?? []).Select(project => project.Name)];

    /// <summary>Shows an import sheet that names <paramref name="vault"/> until it closes or that vault locks, so its file never goes to another.</summary>
    private void ShowImportSheet(VaultSection vault, Func<Action, ImportSheetViewModel> made)
    {
        ImportSheet?.CancelCommand.Execute(null);
        ImportSheet = UntilLocked(vault, made, sheet =>
        {
            if (ReferenceEquals(ImportSheet, sheet))
            {
                ImportSheet = null;
            }
        });
    }

    /// <summary>Makes a sheet that names <paramref name="vault"/>, whose close, or that vault's lock, calls <paramref name="closed"/> with it.</summary>
    private T UntilLocked<T>(VaultSection vault, Func<Action, T> made, Action<T> closed)
        where T : class
    {
        T? sheet = null;
        sheet = made(Close);
        vault.Session.Locked += OnLocked;
        return sheet;

        void Close()
        {
            vault.Session.Locked -= OnLocked;

            if (sheet is not null)
            {
                closed(sheet);
            }
        }

        void OnLocked(object? sender, VaultLockReason reason)
        {
            if (_post is { } post)
            {
                post(Close);
            }
            else
            {
                Close();
            }
        }
    }

    private void OpenExportSheet()
    {
        if (_disposed || VaultForScreens is not { Session.Unlocked: { } open } vault)
        {
            return;
        }

        ExportSheet = UntilLocked(
            vault,
            close => new ExportSheetViewModel(vault.Title, open.ReadEntries().Count, UseText.FactorsOf(open), () => ExportCopyOf(vault), close),
            sheet =>
            {
                if (ReferenceEquals(ExportSheet, sheet))
                {
                    ExportSheet = null;
                }
            });
    }

    /// <summary>Opens Settings on <paramref name="vault"/> and asks there where its copy goes; nothing once it has locked, so no other vault is copied in its place.</summary>
    private void ExportCopyOf(VaultSection vault) => Leave(() =>
    {
        if (vault.IsLocked)
        {
            return;
        }

        var shown = SettingsVault();
        _settingsVault = vault;

        if (_current.Kind != DestinationKind.Settings)
        {
            MoveTo(Destinations.Of(DestinationKind.Settings));
        }
        else if (shown != vault)
        {
            // A reused page's vault picker would write its old choice back.
            EndPage();
            Content = null;
            _openingSettingsSection = SettingsSectionChoice.ThisVault;
            Show(_current);
        }

        (Content as SettingsViewModel)?.ExportCommand.Execute(null);
    });

    private async Task PickImportAsync(AppVaultSession into)
    {
        if (_picker is not null && await _picker.PickImportAsync().ConfigureAwait(true) is { } path)
        {
            OpenImport(path, into);
        }
    }

    /// <summary>The open vault's file name. The full path is a tooltip, never a heading.</summary>
    internal string VaultName => FileNameOf(ShownSession);

    /// <summary>The open vault's name as the sidebar heads it, its file's name without the extension, as Security's activity log names it.</summary>
    internal string VaultTitle => Path.GetFileNameWithoutExtension(VaultName);

    /// <summary>The open vault's full path, for the tooltip.</summary>
    internal string VaultPath => ShownSession.VaultPath ?? string.Empty;

    /// <summary>The titlebar's status line: whether the file holds what is open.</summary>
    [ObservableProperty]
    internal partial string VaultSaveWords { get; private set; } = string.Empty;

    /// <summary>The colour of the titlebar's dot.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VaultStatusOk), nameof(VaultStatusPending), nameof(VaultStatusDanger), nameof(ShowsVaultStatus))]
    internal partial StatusTone VaultStatusTone { get; private set; }

    internal bool VaultStatusOk => VaultStatusTone == StatusTone.Ok;

    internal bool VaultStatusPending => VaultStatusTone == StatusTone.Pending;

    internal bool VaultStatusDanger => VaultStatusTone == StatusTone.Danger;

    /// <summary>Whether the title bar says the vault file's state: while it doesn't hold what is open, and once another program's save was taken in.</summary>
    internal bool ShowsVaultStatus => VaultStatusTone != StatusTone.Ok || TookInAnotherSave;

    /// <summary>Whether the file holds what is open after another program's save was taken in.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsVaultStatus))]
    internal partial bool TookInAnotherSave { get; private set; }

    /// <summary>The titlebar's tooltip: when the file was saved, and where it is.</summary>
    [ObservableProperty]
    internal partial string VaultStatusDetail { get; private set; } = string.Empty;

    /// <summary>Locks now, off the UI thread, so the window keeps painting until the endpoint has stopped.</summary>
    internal AsyncRelayCommand LockCommand { get; }

    /// <summary>Whether this app is answering agents for the vault, as its authority says.</summary>
    internal bool AgentsServing
    {
        get => _agentsServing;
        private set
        {
            if (SetProperty(ref _agentsServing, value))
            {
                ShowAgentsStatus();
                ListSuggestions();
            }
        }
    }

    /// <summary>
    /// Whether this app answers agents for the vault but refuses every request, because its audit log
    /// will not open. The Agents row then shows a warning.
    /// </summary>
    internal bool AgentsRefusing
    {
        get => _agentsRefusing;
        private set
        {
            if (SetProperty(ref _agentsRefusing, value))
            {
                ShowAgentsStatus();
            }
        }
    }

    /// <summary>The Agents row's tooltip: what the authority knows, and nothing it does not.</summary>
    internal string AgentsDetail
    {
        get => _agentsDetail;
        private set
        {
            if (SetProperty(ref _agentsDetail, value))
            {
                AgentsRow.Detail = value;
            }
        }
    }

    /// <summary>The search in Items' list header, the app's only one, kept here across a trip to another place and rebuilds of the screen.</summary>
    internal string Search
    {
        get => _search;
        set
        {
            var before = _search;

            if (!SetProperty(ref _search, value ?? string.Empty))
            {
                return;
            }

            SearchBar.Show(_search);
            OnPropertyChanged(nameof(ShowsSaveSearch));

            if (Content is EntriesViewModel)
            {
                Leave(() => (Content as EntriesViewModel)!.Search = _search, () => TakeBackSearch(before));
            }
            else if (_search.Length > 0)
            {
                // A search typed from another place searches Items, which takes the query as it is built.
                Leave(() => MoveTo(Destinations.Of(DestinationKind.Entries)), () => TakeBackSearch(before));
            }
        }
    }

    private void TakeBackSearch(string before)
    {
        _search = before;
        SearchBar.Show(before);
        OnPropertyChanged(nameof(Search));
    }

    /// <summary>Raised when Find asks for the search, once Items is in view.</summary>
    internal event EventHandler? SearchFocusRequested;

    /// <summary>Find: the search is on Items, so it goes there from any other place, asking first about a draft it would leave.</summary>
    internal void FocusSearch()
    {
        if (_current.Kind == DestinationKind.Entries)
        {
            SearchFocusRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Leave(() =>
        {
            MoveTo(Destinations.Of(DestinationKind.Entries));
            SearchFocusRequested?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>
    /// The search shortcut's and Search…'s: Items, with its search emptied and holding the keyboard, from any place, asking
    /// first about a draft it would leave, as Find does.
    /// </summary>
    /// <param name="handsBack">Whether a copy then hides keypaste, as after the search shortcut from another app.</param>
    internal void StartSearch(bool handsBack = false)
    {
        // On Items nothing is left, so a draft is asked about only when the search changes, as typing in it asks.
        if (_current.Kind == DestinationKind.Entries)
        {
            StartOver(handsBack);

            if (!HasDiscardPrompt)
            {
                SearchFocusRequested?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        Leave(() =>
        {
            MoveTo(Destinations.Of(DestinationKind.Entries));
            StartOver(handsBack);
            SearchFocusRequested?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>
    /// The search starts empty, except over results beside a locked vault in view: clearing those would bring its unlock form, whose password
    /// would take what is typed next, so they stay, and the search's words are chosen for typing to replace.
    /// </summary>
    private void StartOver(bool handsBack)
    {
        if (!_itemsVault.IsLocked || _allAccounts || ShowsLockedForm)
        {
            SearchBar.Clear();
        }

        SearchBar.Start(handsBack);
    }

    /// <summary>Find's first chord on the search field, in the platform's own spelling.</summary>
    public static string SearchShortcut => ShortcutText.Chord("F");

    /// <summary>What the toast band is saying.</summary>
    internal ToastStack Toasts { get; }

    internal void ShowDone(string message) => ShowToast(message, ToastTone.Success);

    internal void ShowToast(string message, ToastTone tone) => ShowToast(message, tone, null);

    internal void ShowToast(string message, ToastTone tone, ToastAction? offer, string? details = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        if (_disposed)
        {
            offer?.Gone?.Invoke();
            return;
        }

        Toasts.Show(message, tone, offer, details);
    }

    /// <summary>Takes a notice down with what it offers, on the window's thread: a vault's lock asks from its own.</summary>
    private void WithdrawOffer(ToastAction offer) => Post(() => Toasts.Withdraw(offer));

    private void ShowSavedCopy(string message, AppVaultSession session)
    {
        if (!_disposed && session.IsUnlocked && session.Identity is { } identity)
        {
            Toasts.SavedCopy(message, identity.Key);
        }
    }

    /// <summary>Where the sidebar is.</summary>
    internal Destination Current
    {
        get => _current;
        set
        {
            if (value is not null && value != _current)
            {
                Leave(() => MoveTo(value));
            }
        }
    }

    private void MoveTo(Destination destination, AppVaultSession? agentsOf = null)
    {
        var left = _current.Kind;

        if (SetProperty(ref _current, destination, nameof(Current)))
        {
            OnPropertyChanged(nameof(CurrentTitle));
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(ShowsHeader));
            OnPropertyChanged(nameof(HasBack));
            OnPropertyChanged(nameof(BackTitle));
            OnPropertyChanged(nameof(SelectedFootPlace));
            OnPropertyChanged(nameof(ShowsItemsPlace));
            OnPropertyChanged(nameof(OffersAgents));
            BackCommand.NotifyCanExecuteChanged();

            if (left == DestinationKind.AgentActivity && destination.Kind != DestinationKind.AgentActivity)
            {
                WaitingForYou?.EndedIsToldCommand.Execute(null);
            }

            if (destination.Kind != DestinationKind.EnvSets)
            {
                _openProject = null;
            }

            if (destination.Kind != DestinationKind.Entries)
            {
                ForgetEmptyFavorites();
            }

            Show(destination, agentsOf);
            OnPropertyChanged(nameof(SelectedSidebarRow));
        }
    }

    // Asked in the window the generator stands over, so the generator goes first.
    partial void OnDiscardPromptChanging(string? value)
    {
        if (value is not null)
        {
            Generators.Close();
        }
    }

    /// <summary>What "Discard …?" names while it is asked over the window, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiscardPrompt))]
    internal partial string? DiscardPrompt { get; private set; }

    internal bool HasDiscardPrompt => DiscardPrompt is not null;

    /// <summary>Asks before losing <paramref name="draft"/>, which only <paramref name="discard"/> then does; asks one thing at a time.</summary>
    internal void AskDiscard(string draft, Action discard, Action? keep = null)
    {
        if (_disposed || HasDiscardPrompt)
        {
            keep?.Invoke();
            return;
        }

        _discard = discard;
        _keep = keep;
        DiscardPrompt = $"Discard {draft}?";
    }

    /// <summary>Closes the question without discarding, which answers its asker once that the person stayed, whoever or whatever closed it.</summary>
    [RelayCommand]
    private void KeepDraft()
    {
        var keep = _keep;
        CloseDiscardPrompt();
        keep?.Invoke();
    }

    [RelayCommand]
    private void ConfirmDiscard()
    {
        var discard = _discard;
        CloseDiscardPrompt();
        discard?.Invoke();
    }

    private void CloseDiscardPrompt()
    {
        _discard = null;
        _saveDraft = null;
        _keep = null;
        OffersSave = false;
        DiscardPrompt = null;
    }

    /// <summary>
    /// Does <paramref name="go"/>, which replaces or refilters the screen, once any draft on it is discarded.
    /// A rebuilt screen holds none, including when <paramref name="go"/> stays on this one.
    /// </summary>
    private void Leave(Action go, Action? keep = null)
    {
        if (AsksBeforeDroppingTable(go, keep))
        {
            return;
        }

        if (Content is IHoldsDraft { UnsavedDraft: { } draft })
        {
            AskDiscard(
                draft,
                () =>
                {
                    Show(_current);
                    go();
                },
                keep);
            return;
        }

        if (HasDiscardPrompt)
        {
            keep?.Invoke();
            return;
        }

        go();
    }

    // The app shares these notices across shell replacements. A partial lock may keep the same shell.
    internal List<DroppedEdit> DroppedEdits { get; init; } = [];

    private void Keep(DroppedEdit dropped)
    {
        if (!DroppedEdits.Contains(dropped))
        {
            DroppedEdits.Add(dropped);
        }
    }

    internal void RememberDroppedEdit()
    {
        DropFormsLockedOut();

        if (EditDroppedByLock is { } dropped)
        {
            Keep(dropped);
        }

        if (TableDroppedByLock is { } changes)
        {
            Keep(changes);
        }

        Toasts.KeepReportsFrom(UnlockedSections.Select(section => section.Session.Identity?.Key));
    }

    /// <summary>Names each open vault's lost changes. One leaves the list once it is told, so a lock before then leaves it for the next unlock.</summary>
    internal void ShowDroppedEdits()
    {
        foreach (var section in UnlockedSections)
        {
            if (section.Session.Identity is not { } vault)
            {
                continue;
            }

            foreach (var dropped in DroppedEdits.FindAll(each => each.VaultKey == vault.Key))
            {
                SayEditDropped(dropped);
            }
        }
    }

    /// <summary>
    /// After the unlock, the notice over the content that an item's changes were dropped by the lock, with Open item; it names the item, never a
    /// value, and moves nothing in the layout.
    /// </summary>
    internal void SayEditDropped(DroppedEdit dropped)
    {
        ArgumentNullException.ThrowIfNull(dropped);

        if (dropped.Said is { } said)
        {
            SayLost(said);
            return;
        }

        if (dropped.ImportedFrom is { } file)
        {
            SayLost(Resources.UseText.ImportNotSavedAtLock(file));
            return;
        }

        if (dropped.MergedFrom is { } copy)
        {
            SayLost(Resources.UseText.MergeNotSavedAtLock(copy));
            return;
        }

        if (dropped.Item is null)
        {
            SayLost(Resources.Strings.NewItemNotSavedAtLock);
            return;
        }

        if (dropped.ItemUuid is null)
        {
            SayLost(Resources.UseText.ChangesNotSavedAtLock(dropped.Item));
            return;
        }

        if (UnlockedSections.FirstOrDefault(section => section.Session.Identity?.Key == dropped.VaultKey) is not { } source)
        {
            return;
        }

        if (dropped.FindIn(source.Session) is null)
        {
            DroppedEdits.Remove(dropped);
            return;
        }

        // Opening the item can wait behind a discard prompt. Check the vault and the item again at the point of use.
        var offer = new ToastAction(Resources.Strings.OpenItem, () => Leave(() =>
        {
            if (!_disposed && UnlockedSections.Contains(source) && dropped.FindIn(source.Session) is { } item)
            {
                OpenEntry(item, source.Session);
            }
        }));
        SayLost(Resources.UseText.ChangesNotSavedAtLock(dropped.Item), offer);

        void SayLost(string message, ToastAction? offer = null) => Toasts.ShowLost(dropped, message, offer, () => DroppedEdits.Remove(dropped));
    }

    /// <summary>The current destination's title, for the content header.</summary>
    internal string CurrentTitle => _current.Title;

    /// <summary>The window's title with no screen in it, as on the unlock screen.</summary>
    internal const string BareWindowTitle = "keypaste";

    /// <summary>Only the screen's own fixed name, never a vault, group, project or item: the system's window list, taskbar and switcher all show it.</summary>
    internal string WindowTitle => $"{CurrentTitle} - {BareWindowTitle}";

    /// <summary>Whether the shell draws the title above a screen that does not draw its own.</summary>
    internal bool ShowsHeader => !_current.OwnsHeader;

    /// <summary>Whatever the current destination shows, of the type the window's strip and notices match to draw nothing for a screen that has none there.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EntriesInView), nameof(ProjectsInView), nameof(ShowsSaveSearch), nameof(DrawsOwnPanes), nameof(ShowsVaultActions))]
    internal partial ObservableObject? Content { get; private set; }

    /// <summary>Raised before the page in view is emptied and another takes its place, since a page that goes takes the keyboard with it.</summary>
    internal event Action? PageChanging;

    private void EndPage()
    {
        PageChanging?.Invoke();

        // Each vault's check lives as long as its unlock, and is disposed with the shell or the vault's lock.
        if (Content is not RecommendationsViewModel)
        {
            (Content as IDisposable)?.Dispose();
        }
    }

    partial void OnContentChanged(ObservableObject? value)
    {
        if (FootPlaces is not null)
        {
            AgentsRow.DotHidden = value is LockedVaultViewModel;
        }
    }

    /// <summary>Whether the title bar offers search, New and Lock: not while the vault in view is locked, as the lock screen offers none (app additions A05).</summary>
    internal bool ShowsVaultActions => Content is not LockedVaultViewModel;

    /// <summary>Whether the screen in view draws its own list and item panes over the backdrop, as All items does; any other sits on the item pane's tint.</summary>
    internal bool DrawsOwnPanes => Content is EntriesViewModel;

    /// <summary>Items, while it is the screen in view, whose New item and generator are sheets over the window.</summary>
    internal EntriesViewModel? EntriesInView => Content as EntriesViewModel;

    /// <summary>Projects, while it is the screen in view, whose generator is a sheet over the window.</summary>
    internal EnvSetsViewModel? ProjectsInView => Content as EnvSetsViewModel;

    /// <summary>
    /// A quiet line that appears shortly before the vault locks, counts the whole seconds left, rounded
    /// up, and disappears on any input.
    /// </summary>
    /// <remarks>
    /// Muted, not red, and not a dialog: an auto-lock is the most normal thing this app does. The seconds
    /// are asked of the clock at each tick, as <see cref="ClipboardCountdown"/> asks it, so a late tick
    /// never shows more time than is left.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCountdown))]
    internal partial string Countdown { get; private set; } = string.Empty;

    internal bool HasCountdown => Countdown.Length > 0;

    /// <summary>What a screen reader is told about the countdown: its first line, set once per warning, so it is announced once rather than every second.</summary>
    [ObservableProperty]
    internal partial string CountdownAnnouncement { get; private set; } = string.Empty;

    /// <summary>Clears the countdown, because somebody is evidently still here.</summary>
    internal void ClearCountdown()
    {
        _countdownTimer?.Dispose();
        _countdownTimer = null;
        Countdown = string.Empty;
        CountdownAnnouncement = string.Empty;
    }

    /// <summary>Moves to a place by its shortcut digit.</summary>
    /// <param name="digit">A place's position in the sidebar, from 1.</param>
    /// <returns><see langword="true"/> when a place matched.</returns>
    internal bool GoTo(int digit)
    {
        foreach (var destination in Navigation.Destinations.Places)
        {
            if (destination.Shortcut == digit)
            {
                Current = destination;
                return true;
            }
        }

        return false;
    }

    /// <summary>The names <see cref="CleanupWaitsOn"/> found, by sealing vault; read and written on the screen's thread.</summary>
    private readonly Dictionary<string, Task<string?>> _sealerNames = new(StringComparer.Ordinal);

    private Core.Audit.AuditCheckpointKey? CheckpointKey()
    {
        using var read = _session.Read();

        return read.Vault is { } vault && _session.Identity is { } identity ? Core.Audit.AuditCheckpointKey.Read(vault, identity) : null;
    }

    /// <summary>The file name of the vault that sealed the audit log, when none unlocked here is it; empty when no vault known here is it.</summary>
    /// <param name="sealedBy">The sealing vault, as <see cref="VaultIdentity.Key"/> names it.</param>
    /// <returns>Null when that vault is unlocked here, so this app's cleanup can check its seal.</returns>
    /// <remarks>The name is looked up once per sealing vault, off the screen's thread, since each path known here is resolved on disk.</remarks>
    private Task<string?> CleanupWaitsOn(string sealedBy)
    {
        List<AppVaultSession> open = Vaults is { } vaults ? [.. vaults.All.Select(vault => vault.Session)] : [_session];

        if (open.Any(session => session.IsUnlocked && session.Identity?.Key == sealedBy))
        {
            return Task.FromResult<string?>(null);
        }

        if (!_sealerNames.TryGetValue(sealedBy, out var named))
        {
            var home = _session.Home;
            List<string> held = [.. open.Select(session => Vaults?.PathOf(session) ?? session.VaultPath).OfType<string>()];
            named = Task.Run<string?>(() => LogViewModel.SealerName(
                home,
                held.Concat(Core.Recent.RecentVaults.Load(KeypasteHome.RecentPath(home)).Select(recent => recent.Path)),
                sealedBy));
            _sealerNames[sealedBy] = named;
        }

        return named;
    }

    /// <summary>Builds the current destination's content; nothing once disposed, which a save that ends after the lock still gets to.</summary>
    private void Show(Destination destination, AppVaultSession? agentsOf = null)
    {
        if (_disposed)
        {
            return;
        }

        // A lock can replace the screen while the question about what was typed on it is still open.
        KeepDraft();

        if (Content is EnvSetsViewModel previousProjects)
        {
            previousProjects.PropertyChanged -= OnProjectsChanged;
        }

        EndPage();

        if (_crashes is not null)
        {
            _crashes.Screen = CrashReporting.ScreenOf(destination.Kind);
        }

        _contentSpansVaults = false;
        var itemsVault = _itemsVault.Session;

        Content = destination.Kind switch
        {
            // The audit log is machine state, which is why `keypaste log` reads it without a vault.
            DestinationKind.Log => new LogViewModel(Home, _clock, Clipboard, ConnectAnAITool, CheckpointKey, () => _session.AuditAnchorAtUnlock, Authority is { } owner ? owner.AcknowledgeAuditAnchor : null, _post, CleanupWaitsOn, lines => Authority?.NamesNow(lines) ?? Core.Audit.AuditNames.None),
            DestinationKind.Settings => Settings(),
            DestinationKind.AgentActivity => AgentsScreen(agentsOf ?? VaultForScreens.Session),
            DestinationKind.Entries => ItemsScreen(),
            DestinationKind.EnvSets => new EnvSetsViewModel(
                itemsVault,
                Clipboard,
                _picker,
                ShowToast,
                name => OpenEntry(name, itemsVault),
                new ProjectConnections
                {
                    Generators = Generators,
                    ChangedElsewhere = ShowChangeInView,
                    Files = ProjectFiles ?? new KeptProjectFiles(OpenOf(itemsVault)?.EnvFiles),
                    Say = (said, details, undo) => ShowToast(said, ToastTone.Success, undo, details),
                    Withdraw = WithdrawOffer,
                    Warn = (said, details, settles) => ShowToast(said, ToastTone.Warning, settles, details),
                },
                opens: TakeOpening()),
            DestinationKind.Trash => new TrashViewModel(_itemsVault.Session, Clipboard, Tables.Trash),
            DestinationKind.Sharing => Sharing(SettingsVault().Session),
            DestinationKind.Diagnostics => new DiagnosticsViewModel(_session, Home, _crashes, Authority, Clipboard) { Toast = ShowToast, ShowAgain = ShowSettingsAgain },
            DestinationKind.Recommendations => SecurityInView,
            DestinationKind.Suggestions => Suggestions,
            _ => null,
        };

        _contentVaults = ContentVaults();

        if (Content is SuggestionsViewModel && _looked)
        {
            LookForSuggestions();
        }

        if (Content is EnvSetsViewModel projects)
        {
            projects.PropertyChanged += OnProjectsChanged;
            FollowOpenProject(projects);
        }

        Count();

        if (!ReferenceEquals(ShownSession, _statusSession))
        {
            ReadVaultStatus();
        }
    }

    /// <summary>The vaults the screen in view reads, whose lock makes it read again; none for a screen of the shell's own vault, whose lock builds the window again.</summary>
    private IReadOnlyList<AppVaultSession> ContentVaults()
    {
        switch (Content)
        {
            case EntriesViewModel shown:
                return shown.Vaults;
            case EnvSetsViewModel or TrashViewModel:
                return [_itemsVault.Session];
            case SettingsViewModel or SharingViewModel:
                return [_settingsVault?.Session ?? _session];
            case AgentsViewModel:
                return [VaultForScreens.Session];
            case RecommendationsViewModel check:
                return [check.Session, .. check.AlsoShown.Select(other => other.Session)];
            default:
                return [];
        }
    }

    /// <summary>The vault Settings and its sections' own screens act on: the one its picker chose, or the vault in view.</summary>
    private VaultSection SettingsVault()
    {
        var vault = Chosen(_settingsVault, VaultForScreens);
        _settingsVault = vault;
        return vault;
    }

    /// <summary>Settings, its This vault on the vault in view or the one its picker chose.</summary>
    private SettingsViewModel Settings()
    {
        var vault = SettingsVault();

        Preferences.ReadAgain();
        var section = _openingSettingsSection ?? SettingsSectionChoice.General;
        _openingSettingsSection = null;

        return new SettingsViewModel(vault.Session, Home, Preferences, _picker, Clipboard.TryPasteIntoAsync)
        {
            CaptureWarning = CaptureWarning,
            Toast = ShowToast,
            Section = section,
            OpenDiagnostics = () => Current = Destinations.Of(DestinationKind.Diagnostics),
            AskRemoval = AskRemoval,
            Login = LoginItem,
            CliLink = CliLink,
            CliProgram = CliProgram,
            Clipboard = Clipboard,
            SearchShortcut = GlobalSearch,
            Away = Away,
            ShowFile = _web is { } web ? web.ShowFileAsync : null,
            BrowserFill = Authority is null ? null : new BrowserFillViewModel(Authority, _post, _clock) { Toast = ShowToast },
            BrowserHosts = Authority is null || BrowserHosts is not { } hosts ? null : new BrowserHostsViewModel(hosts.Hosts, hosts.Unavailable) { Toast = ShowToast },
            Account = new AccountViewModel(AccountSignIn(), _clock, Terms) { Toast = ShowToast },
            Updates = Updates,
            ShowAgain = ShowSettingsAgain,
            VaultChoices = VaultChoices(withAll: false),
            ShowVault = choice => ShowAnother(choice, chosen => _settingsVault = chosen, () =>
            {
                if (Content is SettingsViewModel settings)
                {
                    settings.Section = SettingsSectionChoice.ThisVault;
                }
            }),
        };
    }

    /// <summary>Shows Settings or Diagnostics anew once the control that wrote is done, so every control shows the setting in force.</summary>
    private void ShowSettingsAgain() => UiThread.Post(() =>
    {
        if (Content is SettingsViewModel or DiagnosticsViewModel)
        {
            _openingSettingsSection = (Content as SettingsViewModel)?.Section;

            // The view is made anew too: a control that kept a refused value isn't told of a setting that never changed.
            EndPage();
            Content = null;
            Show(_current);
        }
    });

    /// <summary>Opens one of Settings' sections, on Settings itself or on the screen of its own that shows it.</summary>
    internal void OpenSettings(PlaceSection section) => OpenSection(section);

    /// <summary>Opens a place's section, Settings' or Security's, on its place or on the screen of its own that shows it.</summary>
    internal void OpenSection(PlaceSection section)
    {
        ArgumentNullException.ThrowIfNull(section);

        if (section.Screen is DestinationKind.Settings && Content is SettingsViewModel settings)
        {
            settings.Section = section;
            return;
        }

        _openingSettingsSection = section.Screen is DestinationKind.Settings ? section : null;
        Current = Destinations.Of(section.Screen);

        // A finding opens its own page under Findings, found again in the check Security shows.
        if (section.Finding is { } finding && Content is RecommendationsViewModel security)
        {
            security.Open(finding);
        }
    }

    /// <summary>What the app's check of the browsers did: Settings' browsers read again, and each browser another program took from keypaste said until dismissed.</summary>
    internal void TakeBrowserCheck(Core.Browser.HostCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);

        if (Content is SettingsViewModel { BrowserHosts: { } hosts })
        {
            hosts.Refresh();
        }

        foreach (var taken in check.TakenOver)
        {
            var browsers = string.Join(" and ", taken.SharesWith.Prepend(taken.Browser));
            Say($"Another program now answers keypaste's extension in {browsers}: {taken.Program}. Settings › Browser can put keypaste back.", stays: true);
        }
    }

    /// <summary>Security: one vault's check, or every unlocked vault's under each one's title.</summary>
    /// <remarks>A property, so CA2000 reads it as a check the shell keeps rather than one it makes per visit.</remarks>
    private RecommendationsViewModel SecurityInView => Security();

    private RecommendationsViewModel Security()
    {
        var unlocked = UnlockedSections;
        var all = _securityVault is null || !unlocked.Contains(_securityVault);
        var shown = all ? unlocked : [_securityVault!];
        List<RecommendationsViewModel> checks = [.. shown.Select(vault => ScanOf(vault.Session))];
        var first = checks.Count > 0 ? checks[0] : Recommendations;
        var choices = VaultChoices(withAll: true);
        var headed = all && checks.Count > 1;

        foreach (var check in _scans.Values.Append(Recommendations).Distinct())
        {
            check.IsListedUnderAnother = !ReferenceEquals(check, first);
            check.VaultHeading = headed && checks.Contains(check) ? SectionOf(check.Session).Title : string.Empty;
            check.AlsoShown = [];
            check.VaultChoices = [];
        }

        first.AlsoShown = all ? [.. checks.Skip(1)] : [];
        first.VaultChoices = choices;
        first.ShowVault = choice => ShowAnother(choice, chosen => _securityVault = chosen, null, allowsAll: true);
        _contentSpansVaults = all;
        return first;
    }

    /// <summary>The check of an unlocked vault's items, made the first time Security or its count asks for it.</summary>
    private RecommendationsViewModel ScanOf(AppVaultSession session)
    {
        if (ReferenceEquals(session, _session))
        {
            return Recommendations;
        }

        if (!_scans.TryGetValue(session, out var scan))
        {
            scan = new RecommendationsViewModel(session, Home, name => OpenEntry(name, session), _post, Preferences, _web, name => ChangePassword(name, session)) { Toast = ShowToast };
            scan.PropertyChanged += OnScanChanged;
            _scans[session] = scan;
        }

        return scan;
    }

    private void OnScanChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RecommendationsViewModel.NeedsReview) or nameof(RecommendationsViewModel.IsEmpty))
        {
            ShowSecurityCount();
        }
    }

    /// <summary>Starts a check for each unlocked vault that has none and drops the check of each vault that locked.</summary>
    private void KeepScans()
    {
        foreach (var locked in _scans.Keys.Where(session => !session.IsUnlocked || !Account.Vaults.Any(vault => vault.Session == session)).ToList())
        {
            var scan = _scans[locked];
            _scans.Remove(locked);
            scan.PropertyChanged -= OnScanChanged;
            scan.Dispose();
        }

        foreach (var vault in UnlockedSections)
        {
            _ = ScanOf(vault.Session);
        }

        ShowSecurityCount();
    }

    /// <summary>Shows the screen in view again for a vault its picker chose, asking first about a draft it would leave.</summary>
    private void ShowAnother(VaultChoice choice, Action<VaultSection?> choose, Action? then, bool allowsAll = false)
    {
        if (choice.Vault is null && !allowsAll)
        {
            return;
        }

        Leave(
            () =>
            {
                choose(choice.Vault is { } session ? SectionOf(session) : null);
                Show(_current);
                then?.Invoke();
            },
            () => OnPropertyChanged(nameof(Content)));
    }

    /// <summary>Items' list: the place in view, or a locked vault's form.</summary>
    private ObservableObject ItemsScreen() => ShowsLockedForm ? LockedVault() : Entries();

    /// <summary>Whether Items is the unlock form of the vault in view: it is locked, and no place or search of every vault has an open one to list.</summary>
    private bool ShowsLockedForm => _itemsVault.IsLocked && !_allAccounts && !(ListsEveryVault && UnlockedSections.Count > 0);

    private EntriesViewModel Entries()
    {
        var home = VaultForItems;
        var others = OthersListed(home);
        var inView = ReferenceEquals(home.Session, _session);
        var entries = new EntriesViewModel(home.Session, Clipboard, inView ? EntryActivity : null, _web, _post, _picker, Tables.Items, others, session => SectionOf(session).Title, namesVault: _itemsVault.IsLocked) { Generators = Generators, AskDiscard = AskDiscard, Clock = _clock, ImportAsVariables = ImportItemAsVariables, OpenStage = OpenStage, WidenSearch = () => UnlockedSections.Count > 1 ? () => SearchBar.ChooseScopeCommand.Execute(SearchScope.AllVaults) : null, Toast = ShowToast, EndReveals = () => VaultMoved?.Invoke(), SecurityChecks = ScanOf, Arrangement = ItemArrangement, Folder = _folder, SmartGroup = _smartGroup, Place = _place, Kind = _kind, KindChanged = kind => _kind = kind, FoldersChanged = CountFolders, NewFolderForChosen = NewFolderForChosen, VaultTitle = home.Title, AddsToOneOfSeveralVaults = () => AddsToOneOfSeveralVaults, OfferFoldersUndo = OfferFoldersUndo, WithdrawOffer = WithdrawOffer, SavedCopy = ShowSavedCopy, KeepUntilSaved = KeepUntilSaved, CertificateWarningDays = () => Preferences.Current.CertificateWarningDays };

        entries.ClearSearchBox = SearchBar.Clear;
        entries.Scope = SearchBar.Scope;

        if (_search.Length > 0)
        {
            entries.Search = _search;
        }

        return entries;
    }

    /// <summary>Whether Items' list holds every open vault: in a place that spans them, or while a search of All vaults shows.</summary>
    private bool ListsEveryVault => _allAccounts || (SearchBar.IsSearching && SearchBar.Scope == SearchScope.AllVaults);

    private IReadOnlyList<AppVaultSession> OthersListed(VaultSection home) => ListsEveryVault ? OthersUnlocked(home) : [];

    private IReadOnlyList<AppVaultSession> OthersUnlocked(VaultSection home) => [.. UnlockedSections.Where(vault => vault != home).Select(vault => vault.Session)];

    /// <summary>Shows Agents with one agent's page open.</summary>
    /// <param name="agent">The agent's name.</param>
    internal void OpenAgent(string agent) => Leave(() =>
    {
        MoveTo(Destinations.Of(DestinationKind.AgentActivity));
        (Content as AgentsViewModel)?.OpenAgent(agent);
    });

    /// <summary>
    /// Shows the Agents of a vault, once the person has settled what they were typing; the vault's unlock form where it is locked, since a lock ends its
    /// requests, and nothing where it isn't open any more.
    /// </summary>
    /// <param name="session">The vault, which comes into view.</param>
    /// <param name="open">Opens what is wanted there.</param>
    internal void OpenAgents(AppVaultSession session, Action<AgentsViewModel> open)
    {
        if (_disposed || Account.Vaults.FirstOrDefault(each => each.Session == session) is not { } vault)
        {
            return;
        }

        Leave(() =>
        {
            if (vault.IsLocked)
            {
                ShowLocked(session);
                return;
            }

            ShowVaultScreenNow(vault, DestinationKind.AgentActivity);

            if (Content is AgentsViewModel screen)
            {
                open(screen);
            }
        });
    }

    /// <summary>One vault's Agents, since each vault keeps its own agents' rules; nothing where it locked meanwhile, which builds the screen again.</summary>
    private AgentsViewModel? AgentsScreen(AppVaultSession session)
    {
        if (AgentsOf is { } source)
        {
            var (from, by) = source(session);
            return Page(from, by, null);
        }

        var authority = AuthorityOf(session) ?? throw new InvalidOperationException("nothing here answers agents for the vault in view");
        var access = _agentAccess = new VaultAgents(authority, KeypasteHome.AuditPath(Home), _clock, Post) { Tools = _toolsFound };

        if (!access.IsReadable)
        {
            access.Dispose();
            return null;
        }

        var connector = Tools() ?? throw new InvalidOperationException("nothing here finds or connects AI tools");
        var tools = _agentTools = new AgentTools(session, connector, () => LookForTools(access, connector));
        LookForTools(access, connector);
        return Page(access, tools, () =>
        {
            access.Dispose();
            tools.Dispose();
        });

        AgentsViewModel Page(IAgentAccess from, IAgentTools by, Action? closed) => new(from, by, Clipboard, _clock, () => Current = Destinations.Of(DestinationKind.Log))
        {
            WaitingForYou = WaitingForYou,
            Closed = closed,
            Lock = () => VaultForScreens is { } vault ? LockAloneAsync(vault) : Task.CompletedTask,
            ShowLogFile = () => _web?.ShowFileAsync(KeypasteHome.AuditPath(Home)) ?? Task.CompletedTask,
        };
    }

    private void OnProjectsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EnvSetsViewModel.OpenProject) or nameof(EnvSetsViewModel.IsAdding) or nameof(EnvSetsViewModel.RenamingProject) && sender is EnvSetsViewModel projects)
        {
            FollowOpenProject(projects);
        }
    }

    /// <summary>
    /// The sidebar highlights the project Environments has open, however it was opened, under its vault's Environments; none while New project
    /// is open, since the project being made isn't listed yet.
    /// </summary>
    private void FollowOpenProject(EnvSetsViewModel projects)
    {
        _openProject = projects.IsAdding ? null : projects.OpenProject?.Name;
        RebuildSidebar();
        OnPropertyChanged(nameof(SelectedSidebarRow));
    }

    /// <summary>How share links reach their server; the app's own transport when none is given.</summary>
    /// <remarks>Redirects are never followed, so an envelope reaches only the origin the link names.</remarks>
    internal HttpMessageHandler? ShareTransport { get; init; }

    /// <summary>The entry that opens the app at login, which Settings turns on and off; none where the platform has no per-user one.</summary>
    internal LoginPreference? LoginItem { get; init; }

    /// <summary>The <c>keypaste</c> a terminal runs, which Settings links to this app's own; none where the platform needs no link.</summary>
    internal ICliLink? CliLink { private get; init; }

    /// <summary>This app's <c>keypaste</c>, which Settings' line for a person without an administrator's password puts on <c>PATH</c>.</summary>
    internal string? CliProgram { private get; init; }

    /// <summary>The chord that searches keypaste from any app, which Settings › General chooses; none where the app composes none.</summary>
    internal SearchShortcut? GlobalSearch { get; init; }

    /// <summary>What says this computer sleeps or its screen locked, so Settings offers only the locks it can make; none offers both.</summary>
    internal ISystemAway? Away { get; init; }

    /// <summary>The browsers' hosts, which Settings › Browser turns on and off beside the pairings; none lists no browsers.</summary>
    internal BrowserHostSetup? BrowserHosts { get; init; }

    /// <summary>Puts the browser back in front once a new login it asked for is saved or cancelled; none leaves the window where it is.</summary>
    internal Action? HandBack { get; init; }

    /// <summary>Shows a vault whose unlock, started from its form here, ended after this shell was replaced; none leaves it unshown.</summary>
    internal Action<AppVaultSession>? OpenedAfterClosing { get; init; }

    /// <summary>Told once a locked vault opened from its form here or the unlock card, so New login waiting for it goes on; none does nothing.</summary>
    internal Action<AppVaultSession>? OpenedHere { get; init; }

    /// <summary>Lists the requests waiting for a locked vault on its form in the list's room, and keeps its field asleep as the unlock screen's; null lists none.</summary>
    internal Action<UnlockViewModel>? FollowLockedForm { get; init; }

    /// <summary>What Agents finds and connects AI tools through each time it opens.</summary>
    internal Func<ClientConnector?> Tools { get; init; } = () => null;

    /// <summary>What Agents reads and changes a vault's agents and tools by, or null for the authority serving that vault and <see cref="Tools"/>.</summary>
    internal Func<AppVaultSession, (IAgentAccess Access, IAgentTools Tools)>? AgentsOf { get; set; }

    /// <summary>Help › Uninstall keypaste…, made each time it is asked for; none offers no removal.</summary>
    internal Func<ComputerRemovalViewModel?> ComputerRemoval { get; init; } = () => null;

    /// <summary>Uninstall keypaste…'s dialog over the window, from its first look until it is put away.</summary>
    [ObservableProperty]
    internal partial ComputerRemovalViewModel? Removal { get; private set; }

    /// <summary>Whether Uninstall keypaste… can be asked for: none is already open.</summary>
    internal bool CanAskRemoval => Removal is not { IsOpen: true };

    /// <summary>Opens Uninstall keypaste… over the window and starts its look.</summary>
    internal void AskRemoval()
    {
        if (!CanAskRemoval || ComputerRemoval() is not { } removal)
        {
            return;
        }

        Removal?.Dispose();
        Removal = removal;
        removal.AskCommand.Press();
    }

    /// <summary>Lets go of an uninstall that has begun, for the screen a lock shows next; null when none has.</summary>
    internal ComputerRemovalViewModel? HandOverRemoval()
    {
        if (Removal is not { HasBegun: true } removal)
        {
            return null;
        }

        Removal = null;
        return removal;
    }

    /// <summary>Shows the uninstall the screen before this one handed over.</summary>
    internal void TakeRemoval(ComputerRemovalViewModel? removal) => Removal = removal;

    /// <summary>Asks for the terms of use the first time the person signs in or makes a share link; null asks nothing, as a test without them does.</summary>
    internal TermsGate? Terms { get; init; }

    /// <summary>The app's updates, which Settings › About and the notices at the window's foot draw; none where the app composed none.</summary>
    internal AppUpdates? Updates
    {
        get => _updates;
        init
        {
            _updates = value;

            if (value is not null)
            {
                value.PropertyChanged += OnUpdatesChanged;
            }
        }
    }

    internal bool ShowsUpdateNotice => _updates?.ShowsReadyStrip == true;

    /// <summary>The app's crash reports, which Settings switches and Diagnostics lists, told each screen's name; none where the app composed none.</summary>
    internal CrashReporting? Crashes
    {
        get => _crashes;
        init
        {
            _crashes = value;

            if (value is not null)
            {
                value.Screen = CrashReporting.ScreenOf(_current.Kind);
            }
        }
    }

    private readonly CrashReporting? _crashes;
    private AppVaultSession? _shareVault;

    private SharingViewModel Sharing(AppVaultSession vault, EntryName? what = null, Action? cancel = null)
    {
        var resolved = ShareEndpoint.TryResolve(null, Environment.GetEnvironmentVariable(ShareEndpoint.EnvironmentVariable), out var endpoint, out _);
        var auditPath = KeypasteHome.AuditPath(Home);

        // The unlock this opens in, so a link asked for before a lock is never recorded in the vault a later unlock opens.
        var unlock = vault.Lifetime;
        var about = DroppedEdit.Of(vault.Identity, Strings.SharedLinksChanged);
        var service = new ShareService(
#pragma warning disable RS0030 // The shell makes the share service's client.
            new ShareClient(ServiceTransport, endpoint ?? ShareEndpoint.Default),
#pragma warning restore RS0030
            _clock,
            KeypasteHome.Resolve(Home),
            Core.Audit.AuditActor.Person,
            () => Core.Audit.AuditLog.TryOpen(auditPath, _clock, out var log, out _) ? log : null)
        {
            Save = change =>
            {
                var saved = unlock is null ? Core.Agents.AgentSave.LockedFirst : SessionHost.Saved(vault.WriteFor(
                    unlock,
                    open =>
                    {
                        change(open);
                        return true;
                    },
                    changed => changed,
                    lockApart: false,
                    about));
                return saved.Holds ? null : saved.Reason;
            },
        };

        return new SharingViewModel(
            vault,
            Clipboard,
            service,
            ShowDone,
            resolved ? null : $"Sharing is off: {ShareEndpoint.EnvironmentVariable} may only name a local development server. Unset it, then restart keypaste.",
            what,
            cancel,
            ShareEndpoint.IsDefault(endpoint ?? ShareEndpoint.Default) ? AccountSignIn() : null,
            ShareEndpoint.IsDefault(endpoint ?? ShareEndpoint.Default) ? Terms : null,
            why => ShowToast(why, ToastTone.Warning));
    }

    /// <summary>Signs this computer in to the keypaste account, over the share links' transport.</summary>
    private AccountSignIn AccountSignIn() => AccountSignInOver(ServiceTransport, KeypasteHome.Resolve(Home), _clock);

    /// <summary>This computer's sign-in, over a transport the caller keeps; an uninstall ends it with no shell open.</summary>
    internal static AccountSignIn AccountSignInOver(HttpMessageHandler transport, string home, TimeProvider clock)
    {
#pragma warning disable RS0030 // The shell makes the account service's client.
        var client = new AccountClient(transport);
#pragma warning restore RS0030
        return new AccountSignIn(client, new AccountStore(home), clock);
    }

    /// <summary>The websites' icons for the items on screen, forgotten at any vault's lock; null where nothing is asked.</summary>
    internal SiteIcons? SiteIcons { get; init; }

    /// <summary>The app's transport to keypaste's services, which outlives the shell and is not the caller's to dispose.</summary>
    /// <param name="internet">The app's way to the internet.</param>
    /// <param name="given">A transport to send over in place of the internet, which stays its owner's; none outside a test.</param>
#pragma warning disable RS0030 // The one transport the shell's service clients share.
    internal static HttpMessageHandler ServiceTransportOver(InternetAccess internet, HttpMessageHandler? given = null) =>
        given is null ? SessionHost.ServiceTransport(internet) : internet.Over(given);
#pragma warning restore RS0030

    private HttpMessageHandler ServiceTransport => ServiceTransportOver(Preferences.Internet, ShareTransport);

    /// <summary>The app's one generator window, which outlives the shell where the app gives it.</summary>
    internal Generators Generators { get; }

    private GeneratorWindowViewModel? _generator;

    private void OnGeneratorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(HasGenerator));

    private void OnGeneratedNotKept(KeepFailure failure)
    {
        if (failure.Unsaid is { } lost)
        {
            // Kept as what a lock loses is, so a lock before anyone saw the notice leaves it for the next unlock.
            Keep(lost);
            ShowDroppedEdits();
        }
    }

    /// <summary>Whether the generator is open for the app, which waits behind it.</summary>
    internal bool HasGenerator => Generators.Shown is { IsOverApp: true };

    /// <summary>Whether a place's sheet shows over the window, as the window's panel for them tells.</summary>
    internal bool HasOpenSheet { get; set; }

    /// <summary>Whether New item, Edit, the item pane's question about a type or before a field is deleted is open, none of them a sheet over the window, which the menus wait behind as they do behind a dialog.</summary>
    internal bool HasOpenForm =>
        EntriesInView is { IsAdding: true }
        || EntriesInView?.Detail is { IsEditing: true } or { ShowsLoosening: true } or { IsRemovingField: true };

    /// <summary>Whether a dialog, a sheet or a form covers the window, which nothing may move the focus or the page out from under.</summary>
    internal bool IsCovered =>
        HasImport || HasShare || HasReceived || HasDiscardPrompt || HasGenerator || HasGeneratorHistory || HasOpenForm || HasOpenSheet || HasHandedPrompt || HasFolderPrompt || HasSmartGroupEditor || IsWaitingForTouch || !CanAskRemoval;

    /// <summary>What Generate's tooltip says: its name and, where it has one, its shortcut, or why the vault keeps no value.</summary>
    internal string GenerateTip => VaultForItems.Session.Changes.ReadOnlyNote
        ?? (DrawnSystem.IsMac ? $"{Strings.GeneratePassword}  ⌥⌘G" : Strings.GeneratePassword);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void OpenGenerator()
    {
        if (_disposed || Generators.IsOpenFor(null))
        {
            return;
        }

        // The vault in view keeps what the window makes, as it is the one the person is working in.
        var vault = ShownSession;
        _generator = new GeneratorWindowViewModel(Generators, Clipboard, value => GeneratorHistoryViewModel.KeepAsync(vault, value, null), history: OpenGeneratorHistory) { KeptIn = Generators.VaultName(vault) };
        Generators.Open(_generator);
    }

    /// <summary>File › Generator history…, and History in the generator: the vault's generator history, as a dialog over whatever screen is showing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGeneratorHistory))]
    internal partial GeneratorHistoryViewModel? GeneratorHistory { get; private set; }

    internal bool HasGeneratorHistory => GeneratorHistory is not null;

    [RelayCommand]
    private void OpenGeneratorHistory()
    {
        if (_disposed || GeneratorHistory is not null)
        {
            return;
        }

        Generators.Close(_generator);
        Generators.ShowApp?.Invoke();
        GeneratorHistory = new GeneratorHistoryViewModel(ShownSession, Clipboard, CloseGeneratorHistory);
    }

    [RelayCommand]
    private void CloseGeneratorHistory() => GeneratorHistory = null;

    /// <summary>A share link opened in keypaste, while its sheet is open, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReceived))]
    internal partial ReceiveShareViewModel? Received { get; private set; }

    internal bool HasReceived => Received is not null;

    /// <summary>File › Open share link…: the receive sheet, asking for a link to be pasted.</summary>
    [RelayCommand]
    private void OpenShareLink() => OpenReceived(null);

    /// <summary>
    /// Acts on a <c>keypaste:</c> link the system or a second start handed the app, which the app held while every vault
    /// was locked: a share link opens in the receive sheet, and a sign-in link is confirmed only where this computer asked
    /// for that sign-in.
    /// </summary>
    internal void TakeLink(HandedLink link)
    {
        ArgumentNullException.ThrowIfNull(link);

        if (_disposed)
        {
            return;
        }

        if (link.Kind == HandedLinkKind.Share)
        {
            if (ShareAddress.TryRead(link.Secret, out var address))
            {
                OpenReceived(address);
            }
            else
            {
                // One a later keypaste makes: the sheet says so, as it does of one pasted.
                OpenReceived(null);

                if (Received is { AsksLink: true } asking)
                {
                    asking.LinkText = link.Secret;
                }
            }

            return;
        }

        SignInConfirming = ConfirmSignInAsync(link);
    }

    /// <summary>The last sign-in link's confirmation, for a test to wait on.</summary>
    internal Task SignInConfirming { get; private set; } = Task.CompletedTask;

    private async Task ConfirmSignInAsync(HandedLink link)
    {
        var outcome = await AccountSignIn().ConfirmLinkAsync(link.Id, link.Secret, CancellationToken.None).ConfigureAwait(true);
        if (_disposed)
        {
            return;
        }

        switch (outcome.End)
        {
            case SignInLinkEnd.SignedIn:
                ShowDone(UseText.SignedInAs(EntryNameSanitizer.SanitizeProse(outcome.Account!.Email).Text));
                (Content as SettingsViewModel)?.Account?.Refresh();
                break;

            case SignInLinkEnd.NotAskedHere:
                ShowToast(Resources.Strings.SignInStartedElsewhere, ToastTone.Warning);
                break;

            case SignInLinkEnd.Expired:
                ShowToast(Resources.Strings.SignInLinkExpired, ToastTone.Warning);
                break;

            case SignInLinkEnd.Failed:
                ShowToast(SharingViewModel.Sentence(outcome.Message), ToastTone.Warning);
                break;
        }
    }

    /// <summary>
    /// Opens the receive sheet on a link, or asking for one to be pasted; one sheet at a time, the newer link in it, unless the
    /// open one shows a share not yet kept or is spending a view, which a newer link must not drop.
    /// </summary>
    internal void OpenReceived(ShareAddress? address)
    {
        if (_disposed)
        {
            return;
        }

        if (Received is { IsHolding: true } holding)
        {
            holding.SayAnotherLinkWaits();
            return;
        }

        CloseReceived();
#pragma warning disable RS0030 // The shell makes the share service's client.
        var opener = new ShareOpener(new ShareClient(ServiceTransport, ShareEndpoint.Default), new AccountStore(KeypasteHome.Resolve(Home)));
#pragma warning restore RS0030
        var received = new ReceiveShareViewModel(
            address,
            opener,
            Clipboard,
            () => Account.Vaults.Where(vault => vault.Session.IsUnlocked).Select(vault => new SaveInChoice(vault.Session, vault.Title)).FirstOrDefault(),
            (said, undo) => ShowToast(said, ToastTone.Success, undo),
            CloseReceived,
            _clock,
            AccountSignIn(),
            Terms)
        {
            UndoRefused = refused => ShowToast(refused, ToastTone.Warning),
        };
        Received = received;
        ReceivedOpening = received.StartAsync();
    }

    /// <summary>
    /// Asks in the receive sheet before <paramref name="leave"/> drops a share whose link will not open again, running
    /// <paramref name="then"/> once the person agrees; false where nothing would be lost, and the caller goes ahead.
    /// </summary>
    internal bool AsksBeforeDroppingShare(ShareLeave leave, Action then, Action? stayed = null)
    {
        if (Received is null)
        {
            return false;
        }

        Generators.Close();
        return Received.AskBeforeLeaving(leave, then, stayed);
    }

    /// <summary>Whether closing the shell now would lose a received share for good, which a lock that cannot ask then says.</summary>
    internal bool DropsShare => Received?.LosesOnClose == true;

    /// <summary>The receive sheet's first fetch, for a test to wait on.</summary>
    internal Task ReceivedOpening { get; private set; } = Task.CompletedTask;

    private void CloseReceived()
    {
        var received = Received;
        Received = null;
        received?.Dispose();
    }

    /// <summary>Opens the share dialog on one entry, over whatever screen is showing.</summary>
    internal void OpenShare(EntryName? item)
    {
        if (_disposed || item is null || Share is not null)
        {
            return;
        }

        // Another open vault can hold the item's UUID, so the share must read the vault the item is listed under.
        _shareVault = SharedFrom(item);
        var share = Sharing(_shareVault, item, CloseShare);
        Share = share;
    }

    private void CloseShare()
    {
        var share = Share;
        Share = null;
        _shareVault = null;
        share?.Dispose();
    }

    /// <summary>The vault Share shares an item from.</summary>
    private AppVaultSession SharedFrom(EntryName item) => EntriesInView?.VaultOfOpen(item) ?? VaultForScreens.Session;

    /// <summary>New project…, from the File menu, New's menu and Projects' +: Projects, in the vault New's menu names, with its create form open.</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void NewProject() => StartProject(VaultForItems);

    private void StartProject(VaultSection vault) => Leave(() =>
    {
        if (vault != _itemsVault)
        {
            ShowVaultScreenNow(vault, DestinationKind.EnvSets);
        }

        MoveTo(Destinations.Of(DestinationKind.EnvSets));

        if (Content is EnvSetsViewModel env)
        {
            env.BeginAddCommand.Press();
        }
    });

    /// <summary>Import .env…, in the File menu: the import sheet with a <c>.env</c> chosen, where the person says which project it goes into.</summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task ImportEnvAsync() => OpenImportSheetAsync(ImportKind.DotEnv);

    /// <summary>
    /// Import as variables, from an item's menu: its <c>.env</c> text previewed, as a paste is, in the project the item is tagged into, or its
    /// vault's only one, else the one the person chooses; with no project, one is started in that vault first.
    /// </summary>
    private void ImportItemAsVariables(EntryName item, AppVaultSession session)
    {
        var vault = SectionOf(session);
        var projects = ProjectsOf(vault);

        if (projects.Length == 0)
        {
            StartProject(vault);
            return;
        }

        IReadOnlyList<string> tags;

        using (var read = session.Read())
        {
            tags = read.Vault?.Tags(item) ?? [];
        }

        var tagged = tags.Select(ProjectTag.Read).FirstOrDefault(tag => tag.Kind == ProjectTagKind.Member && projects.Contains(tag.Project, StringComparer.Ordinal))?.Project;

        if (tagged is not null || projects.Length == 1)
        {
            Review(tagged ?? projects[0]);
            return;
        }

        ShowImportSheet(vault, close => new ImportSheetViewModel(UseText.VariablesFromItem(item.Title, vault.Title), projects, Review, close));

        void Review(string project) => Leave(() =>
        {
            ShowProject(project, vault);
            (Content as EnvSetsViewModel)?.OpenProject?.CheckItem(item);
        });
    }

    /// <summary>Opens Environments on a project.</summary>
    [RelayCommand]
    private void OpenProject(string? project)
    {
        if (project is not null)
        {
            Leave(() => ShowProject(project));
        }
    }

    /// <summary>Opens Projects on one stage of a project of <paramref name="session"/>'s vault.</summary>
    private void OpenStage(ProjectMembership stage, AppVaultSession session) => Leave(() =>
    {
        ShowProject(stage.Project, SectionOf(session));

        if (Content is EnvSetsViewModel { OpenProject: { } open } && string.Equals(open.Name, stage.Project, StringComparison.Ordinal))
        {
            open.Table.Open(stage.Environment);
        }
    });

    // The project a new Projects screen opens on, so it reads no other first.
    private (string Project, ProjectTableViewModel? Table)? _opening;

    private (string Project, ProjectTableViewModel? Table)? TakeOpening()
    {
        var opening = _opening;
        _opening = null;
        return opening;
    }

    private void ShowProject(string project, VaultSection? vault = null, ProjectTableViewModel? table = null)
    {
        _opening = (project, table);

        if (vault is not null && vault != _itemsVault)
        {
            ShowVaultScreenNow(vault, DestinationKind.EnvSets);
        }

        _openProject = project;
        MoveTo(Destinations.Of(DestinationKind.EnvSets));

        // The screen was there already.
        if (TakeOpening() is not null && Content is EnvSetsViewModel env)
        {
            if (table is null)
            {
                env.OpenCommand.Press(project);
            }
            else
            {
                env.TakeOver(table);
            }
        }

        OnPropertyChanged(nameof(SelectedSidebarRow));
    }

    /// <summary>Items listing every item with <paramref name="name"/> selected, the search cleared so the list holds it.</summary>
    internal void OpenEntry(EntryName name) => OpenEntry(name, _session);

    /// <summary>Items listing every item of <paramref name="vault"/>'s vault with <paramref name="name"/> selected.</summary>
    /// <returns>Whether the person sees it now: not while a question or a sheet covers the window, nor once the vault no longer holds it.</returns>
    internal bool OpenEntry(EntryName name, AppVaultSession vault)
    {
        ShowItem(name, vault, changePassword: false);
        return Content is EntriesViewModel entries && entries.IsShowing(name, vault) && !IsCovered;
    }

    /// <summary>Items with <paramref name="name"/> selected and in its edit, the generator open for a new password, as the item's Rotate opens it.</summary>
    internal void ChangePassword(EntryName name, AppVaultSession vault) => ShowItem(name, vault, changePassword: true);

    private void ShowItem(EntryName name, AppVaultSession vault, bool changePassword)
    {
        ArgumentNullException.ThrowIfNull(name);

        Leave(() =>
        {
            Search = string.Empty;
            ShowPlaceNow(SectionOf(vault), ItemPlace.All);

            if (Content is EntriesViewModel entries)
            {
                entries.ShowItem(name, vault);

                if (changePassword)
                {
                    entries.Detail?.GeneratePasswordCommand.Execute(null);
                }
            }
        });
    }

    private void SayWhenACopyArrives()
    {
        if (Recommendations.ConflictedCopies.Count > _conflictedCopiesSaid)
        {
            ShowToast(Resources.Strings.AnotherDevicesChangesWerentMerged, ToastTone.Information);
        }

        _conflictedCopiesSaid = Recommendations.ConflictedCopies.Count;
    }

    private void ReadAuthority()
    {
        if (_disposed)
        {
            return;
        }

        var status = Authority?.Status ?? new AuthorityStatus.Locked();

        // Said at unlock, without Activity open: the log no longer reaches the vault's last verified checkpoint.
        if (Authority?.AuditAnchorCheck is { } anchor && Core.Audit.AuditText.Fails(anchor) && Authority.ClaimAnchorNews())
        {
            Say($"{Core.Audit.AuditText.Kept(anchor)} Activity, in Agents, says what failed.", stays: true);
        }

        if (status is AuthorityStatus.Serving)
        {
            var activity = Authority!.Activity;
            // Every request waiting for the person: the one asked now and those behind it in the line, the count its cards' "n of N" gives.
            // Beside those, the ones nobody answered in time, unless their card is up again and so already in the line.
            var waiting = activity.InLine + (Unanswered?.Aside ?? 0);
            var clients = Core.Clients.McpClientCards.Count(Authority.Clients);

            AgentsRefusing = Authority.LastAuditFailure is not null;
            AgentsServing = true;

            var unwritten = Authority.LastAuditFailureIsWrite;

            if (AgentsRefusing && Authority.ClaimAuditFailureNews())
            {
                SayAuditFailure(unwritten);
            }

            AgentsDetail = AgentsRefusing
                ? unwritten ? "the audit log can't be written" : "the audit log won't open"
                : waiting > 0
                    ? $"{UseText.Count(waiting)} waiting · {ClientCount(clients)}"
                    : ClientCount(clients);
            SetCount(DestinationKind.AgentActivity, waiting);
            AgentsRow.Waiting = AgentsRefusing ? 0 : waiting;
            return;
        }

        AgentsServing = false;
        AgentsRefusing = false;
        AgentsDetail = status switch
        {
            AuthorityStatus.HeldBy => "another keypaste has this vault open",
            AuthorityStatus.NotServing => "agents cannot reach this vault",
            _ => string.Empty,
        };
        SetCount(DestinationKind.AgentActivity, 0);
        AgentsRow.Waiting = 0;
    }

    /// <summary>Agents' list of what waits for the person, which also holds the notice after a lock ended some, or null where none is kept.</summary>
    internal WaitingForYouViewModel? WaitingForYou { get; private init; }

    /// <summary>Whether the notice offers to show Agents, which it doesn't there.</summary>
    internal bool OffersAgents => _current.Kind != DestinationKind.AgentActivity;

    [RelayCommand]
    private void ShowAgents() => Current = Destinations.Of(DestinationKind.AgentActivity);

    /// <summary>The requests nobody answered in time, which Agents lists and its row counts, or null where none is kept.</summary>
    internal UnansweredRequests? Unanswered
    {
        get;
        init
        {
            field = value;

            if (value is null)
            {
                return;
            }

            WaitingForYou = new WaitingForYouViewModel(value, _clock, _post);
            WaitingForYou.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(WaitingForYouViewModel.Count))
                {
                    ReadAuthority();
                }
            };
        }
    }

    private NavItem AgentsRow => FootPlaces.Single(item => item.Destination.Kind == DestinationKind.AgentActivity);

    private void ShowAgentsStatus()
    {
        AgentsRow.DotLive = _agentsServing && !_agentsRefusing;
        AgentsRow.DotDanger = _agentsServing && _agentsRefusing;
    }

    private static string ClientCount(int count) => count switch
    {
        0 => "none connected",
        _ => $"{UseText.Count(count)} connected",
    };

    private void OnStatusTick()
    {
        ReadAuthority();
        AccessStrip.Refresh();
        CountWhenAVaultChanged();
        DropFormsLockedOut();
        ShowFormNotSaved();

        // A vault's mark for unsaved changes follows a save that failed, which no event names.
        RebuildSidebar();
    }

    /// <summary>
    /// Follows each listed vault's saves, merges and file watch, so another program's save of any open vault is merged and
    /// said, and the title bar and the sidebar say each vault's state; drops a vault no longer listed.
    /// </summary>
    private void FollowVaults()
    {
        List<AppVaultSession> listed = [.. Account.Vaults.Select(vault => vault.Session)];

        foreach (var gone in _followed.Keys.Where(session => !listed.Contains(session)).ToList())
        {
            Unfollow(gone);
        }

        foreach (var session in listed)
        {
            var watch = WatchOf(session);

            if (_followed.TryGetValue(session, out var followed))
            {
                if (ReferenceEquals(followed?.Watch, watch))
                {
                    continue;
                }

                followed?.Stop();
            }
            else
            {
                session.Saved += OnSaved;
                session.TypesConfirmed += OnTypesConfirmed;
                session.WritingChanged += OnWritingChanged;
                session.WriteEnded += OnWriteEnded;
                session.ReadingsEnded += OnReadingsEnded;
                session.Merged += OnMerged;
                session.Edited += OnEdited;
                session.WrittenFromOutside += OnWrittenFromOutside;
                session.QuickUnlockChanged += OnSetUpChanged;
                session.Locked += OnSearchVaultLocked;
                session.Changes.Changed += OnCanChange;

                if (OtherAuthorityOf(session) is { } authority)
                {
                    authority.RulesChanged += OnSetUpChanged;
                }
            }

            _followed[session] = watch is null ? null : new FollowedWatch(session, watch, () => Post(() => ShowWatched(watch)));
        }
    }

    // The shell's own is followed for as long as it lives.
    private AppAuthority? OtherAuthorityOf(AppVaultSession session) => AuthorityOf(session) is { } authority && !ReferenceEquals(authority, Authority) ? authority : null;

    private void Unfollow(AppVaultSession session)
    {
        session.Saved -= OnSaved;
        session.TypesConfirmed -= OnTypesConfirmed;
        session.WritingChanged -= OnWritingChanged;
        session.WriteEnded -= OnWriteEnded;
        session.ReadingsEnded -= OnReadingsEnded;
        session.Merged -= OnMerged;
        session.Edited -= OnEdited;
        session.WrittenFromOutside -= OnWrittenFromOutside;
        session.QuickUnlockChanged -= OnSetUpChanged;
        session.Locked -= OnSearchVaultLocked;
        session.Changes.Changed -= OnCanChange;

        if (OtherAuthorityOf(session) is { } authority)
        {
            authority.RulesChanged -= OnSetUpChanged;
        }

        _recentSearches.Remove(session);

        if (_followed.Remove(session, out var watch))
        {
            watch?.Stop();
        }

        _updatedAt.Remove(session);
        _uncounted.TryRemove(session, out _);
        _countedAhead.Drop(session);
        _unchecked.TryRemove(session, out _);
        _unshown.TryRemove(session, out _);
    }

    /// <summary>One vault's watch and what shows its changes. It asks the file on the watch's own thread, and a slow drive can answer after the shell is replaced, so it holds the shell only until <see cref="Stop"/>.</summary>
    private sealed class FollowedWatch
    {
        private readonly AppVaultSession _session;
        private volatile Action? _show;

        internal FollowedWatch(AppVaultSession session, VaultFileWatch watch, Action show)
        {
            _session = session;
            Watch = watch;
            _show = show;
            watch.Changed += OnChanged;
        }

        internal VaultFileWatch Watch { get; }

        internal void Stop()
        {
            Watch.Changed -= OnChanged;
            _show = null;
        }

        private void OnChanged(object? sender, EventArgs e)
        {
            _session.Changes.Look();
            _show?.Invoke();
        }
    }

    /// <summary>A vault's watch saw its file change or a merge start or finish: the title bar reads the vault in view again, and the sidebar its marks.</summary>
    private void ShowWatched(VaultFileWatch watch)
    {
        if (watch.Watches(ShownSession))
        {
            ReadVaultStatus();
        }

        RebuildSidebar();
    }

    /// <summary>A vault's file was marked read-only or can be written again: the controls that change that vault go off or come back.</summary>
    private void OnCanChange(object? sender, EventArgs e) => Post(() =>
    {
        if (sender is not VaultChanges changes)
        {
            return;
        }

        changes.Refresh();
        NotifyNew();
        ListSuggestions();
    });

    /// <summary>Whether the screen in view reads <paramref name="session"/>'s vault, which a merge or a reload of it shows again.</summary>
    private bool ReadsVault(AppVaultSession session) =>
        _contentVaults.Contains(session) || (_contentVaults.Count == 0 && ReferenceEquals(session, _session));

    /// <summary>What a vault's heading says beside its title: a merge of another program's save under way, or changes not yet in its file.</summary>
    private string SaveMarkOf(VaultSection vault) =>
        vault.IsLocked ? string.Empty
        : WatchOf(vault.Session)?.IsMerging == true ? "merging"
        : vault.Session.HasUnsaved ? "unsaved"
        : string.Empty;

    private void ReadVaultStatus()
    {
        if (_disposed)
        {
            return;
        }

        var session = ShownSession;

        if (!ReferenceEquals(session, _statusSession))
        {
            _statusSession = session;
            _reloadFailure = null;
        }

        using var read = session.Read();

        if (read.Vault is not { } vault || VaultName.Length == 0)
        {
            VaultSaveWords = string.Empty;
            VaultStatusDetail = string.Empty;
            VaultStatusTone = StatusTone.Ok;
            TookInAnotherSave = false;
            VaultChanged = null;
            return;
        }

        if (WatchOf(session)?.IsMerging == true)
        {
            ShowMerging();
            return;
        }

        if (session.IsWriting)
        {
            ShowSaving();
            return;
        }

        VaultSaveState state;

        try
        {
            state = vault.QuickSaveState();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        (VaultSaveWords, VaultStatusTone) = state.Status switch
        {
            VaultSaveStatus.Saved when _updatedAt.TryGetValue(session, out var updated) =>
                ($"updated {PersonTime.Clock(updated.ToLocalTime())}", StatusTone.Ok),
            VaultSaveStatus.Saved => ("saved", StatusTone.Ok),
            VaultSaveStatus.Unsaved => ("unsaved changes", StatusTone.Pending),
            VaultSaveStatus.ChangedOnDisk => ("changed on disk", StatusTone.Danger),
            _ => ("file unreadable", StatusTone.Danger),
        };

        TookInAnotherSave = state.Status == VaultSaveStatus.Saved && _updatedAt.ContainsKey(session);

        VaultStatusDetail = (state.Status, _updatedAt.TryGetValue(session, out var at) ? at : (DateTimeOffset?)null, state.SavedAt) switch
        {
            (VaultSaveStatus.Saved, { } updated, _) =>
                $"Updated from another program's save at {PersonTime.ClockWithSeconds(updated.ToLocalTime())} · {VaultPath}",
            (_, _, { } saved) => $"Saved {PersonTime.ClockWithSeconds(saved.ToLocalTime())} · {VaultPath}",
            _ => VaultPath,
        };

        OffersSaveOverFile = false;
        OffersReload = true;
        _offered = null;

        if (!File.Exists(vault.Path))
        {
            OffersSaveOverFile = true;
            VaultChanged = $"{VaultName} is no longer where it was. What's open here is safe until you lock it. Save it back, or put the file back and keypaste carries on.{LostAtLock(session, state)}";
            return;
        }

        if (state.Status != VaultSaveStatus.ChangedOnDisk)
        {
            _reloadFailure = null;
            VaultChanged = null;
            return;
        }

        // The vault's watch merges another program's save; Reload is offered for one keypaste did not merge.
        if (session.MergeRefusal() is { } refused)
        {
            var cantBeRead = refused.CantBeRead is not null;
            OffersSaveOverFile = refused.OffersSaveOver;
            OffersReload = !cantBeRead;
            _offered = refused;
            VaultChangedDetail = UseText.ChangedElsewhere(VaultName);
            VaultChanged = string.Concat(
                MergeNotice.NotMerged(refused, VaultName),
                LostAtLock(session, state),
                state.Unwritten && !cantBeRead ? Discarded() : string.Empty,
                _reloadFailure is { } failed && !cantBeRead ? $" Reloading failed: {failed}" : string.Empty);
            return;
        }

        if (session.Merges)
        {
            ShowMerging();
            return;
        }

        VaultChangedDetail = null;
        VaultChanged = string.Concat(
            UseText.ChangedElsewhere(VaultName),
            LostAtLock(session, state),
            state.Unwritten ? Discarded() : string.Empty,
            _reloadFailure is { } failure ? $" Reloading failed: {failure}" : string.Empty);
    }

    /// <summary>Opens Agents with its Connect sheet over it.</summary>
    private void ConnectAnAITool()
    {
        Current = Destinations.Of(DestinationKind.AgentActivity);
        (Content as AgentsViewModel)?.OpenConnect(null);
    }

    private void ShowSaving()
    {
        VaultSaveWords = "saving";
        VaultStatusTone = StatusTone.Pending;
        VaultStatusDetail = $"Saving · {VaultPath}";
        VaultChanged = null;
    }

    private void OnWritingChanged(object? sender, EventArgs e) => Post(ReadVaultStatus);

    private void OnReadingsEnded(object? sender, EventArgs e) => Post(() =>
    {
        if (sender is not AppVaultSession session)
        {
            return;
        }

        if (session.IsReadingDue)
        {
            // Another write follows, whose readings tell of this one too.
            return;
        }

        if (CountChanged(session))
        {
            ReadVaultStatus();
        }

        // Asked again, since one that began since has put out the readings, and its own show both.
        if (!session.IsReadingDue && ReadsVault(session) && Content is EntriesViewModel entries)
        {
            entries.ShowChangeFromElsewhere(session, _unshown);
        }
        else if (!session.IsReadingDue && _unshown.TryRemove(session, out _) && ReadsVault(session))
        {
            ShowChangeInView();
        }

        if (!session.IsReadingDue && _unchecked.TryRemove(session, out _) && session.IsUnlocked)
        {
            ScanOf(session).Check();
        }
    });

    private void ShowMerging()
    {
        VaultSaveWords = "merging";
        VaultStatusTone = StatusTone.Pending;
        VaultStatusDetail = $"Merging another program's save · {VaultPath}";
        VaultChanged = null;
    }

    private void OnMerged(object? sender, MergeResult merged)
    {
        if (sender is AppVaultSession session)
        {
            if (merged.Merged)
            {
                _uncounted[session] = Interlocked.Increment(ref _marks);
            }

            Post(() => ShowMerged(session, merged));
        }
    }

    /// <summary>
    /// Says what a merge of any open vault did, naming that vault, and shows the merged copy on the screen open now where it
    /// reads that vault, leaving an item being edited as typed, so its next save writes by name to the merged copy; a refusal
    /// is said by the banner the status reads.
    /// </summary>
    private void ShowMerged(AppVaultSession session, MergeResult merged)
    {
        if (merged.Merged)
        {
            _finderIsStale = true;
            var shown = ReadsVault(session);

            if (shown)
            {
                VaultMoved?.Invoke();
            }

            if (ReferenceEquals(session, ShownSession))
            {
                _reloadFailure = null;
            }

            if (merged.Outcome == VaultMergeSaveOutcome.Updated)
            {
                _updatedAt[session] = merged.At;
            }
            else
            {
                _updatedAt.Remove(session);
            }

            if (merged.Outcome == VaultMergeSaveOutcome.Saved)
            {
                var said = MergeNotice.Saved(merged, ReferenceEquals(session, ShownSession) ? null : FileNameOf(session));

                if (merged.LeftBehind is { } leftBehind)
                {
                    said = $"{said} {leftBehind.Text}";
                }

                if (merged.Unflushed)
                {
                    said = $"{said} {Vault.UnflushedText}";
                }

                Say(said, stays: MergeNotice.NamesAConflict(merged) || merged.LeftBehind is not null || merged.Unflushed, merge: true, MergeNotice.MachineNames(merged));
            }
            else
            {
                SaySaveNotices(merged.LeftBehind, merged.Unflushed);
            }

            CountChanged(session);

            switch (shown ? Content : null)
            {
                case null:
                    break;

                case EntriesViewModel entries:
                    entries.ShowChangeFromElsewhere();
                    break;

                case EnvSetsViewModel env:
                    env.ShowChangeFromElsewhere();
                    break;

                case IHoldsDraft { UnsavedDraft: not null }:
                    break;

                default:
                    Show(_current);
                    break;
            }

            if (session.IsUnlocked)
            {
                ScanOf(session).Check();
            }
        }

        ReadVaultStatus();
        RebuildSidebar();
    }

    [RelayCommand]
    private void DismissNotice()
    {
        _noticeIsMerge = false;
        Notice = null;
        UpgradeBackup = null;
        _noticeStays = false;
    }

    /// <summary>The copy of the vault the unlock's upgrade kept, which the notice offers to show in the file manager; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsUpgradeBackup))]
    internal partial string? UpgradeBackup { get; set; }

    /// <summary>Whether the notice offers Show backup.</summary>
    internal bool ShowsUpgradeBackup => UpgradeBackup is not null && HasNotice;

    /// <summary>Show backup: the copy the upgrade kept, in Finder, Explorer or the file manager.</summary>
    [RelayCommand]
    private async Task ShowBackupAsync()
    {
        if (UpgradeBackup is { } copy && _web is { } web)
        {
            await web.ShowFileAsync(copy).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Points the AI tools pinned to a moved vault's old place at <paramref name="to"/>, where it just opened, saying so while
    /// it runs and naming afterwards each tool changed and each left with what to run.
    /// </summary>
    internal async Task MoveToolsAsync(string from, string to)
    {
        var home = Home;
        string said;

        try
        {
            if (Tools() is not { } tools
                || (await Task.Run(() => McpVaultMove.Pinned(tools.Machine, from)).ConfigureAwait(true)).Count == 0)
            {
                return;
            }

            Say("Pointing AI tools at this vault's new place…", stays: false);
            said = ToolsMoved(await Task.Run(() => McpVaultMove.Repoint(tools.Machine, tools.Runner, home, tools.ApproverOverride, from, to)).ConfigureAwait(true), to)
                ?? "No AI tool names this vault's old place any more.";
        }
#pragma warning disable CA1031 // Nothing awaits this move, so whatever fails ends in a notice rather than unobserved.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            said = $"keypaste couldn't point AI tools at this vault's new place: {ex.Message}. Agents › Connect connects a tool again.";
        }

        Say(said, stays: true);
    }

    /// <summary>Which AI tools now reach a moved vault at <paramref name="vault"/>, where their files' originals are kept, and what to run for each left behind; null for none.</summary>
    internal static string? ToolsMoved(IReadOnlyList<McpRepointing> tools, string vault)
    {
        List<string> said = [];

        if (tools.Where(tool => tool.Repointed).Select(tool => tool.Client.DisplayName).ToList() is { Count: > 0 } repointed)
        {
            said.Add(UseText.NowReachThisVault(repointed.Count, Listed(repointed)));
        }

        foreach (var tool in tools.Where(tool => tool.Repointed && tool.Backup is not null))
        {
            said.Add($"The first original of {tool.Client.DisplayName}'s file is kept as {tool.Backup}.");
        }

        foreach (var tool in tools.Where(tool => !tool.Repointed))
        {
            var run = McpVaultMove.SetupCommand(tool.Client, vault);
            said.Add(tool.Removed
                ? $"{tool.Client.DisplayName} starts no keypaste now: keypaste removed its entry, then adding it back failed, since {tool.Problem}; run {run}."
                : $"{tool.Client.DisplayName} still names this vault's old place, since {tool.Problem}; run {run}.");
        }

        return said.Count > 0 ? string.Join(' ', said) : null;
    }

    /// <summary>Names as a sentence lists them: "A", "A and B", "A, B and C".</summary>
    internal static string Listed(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";

    /// <summary>Shows <paramref name="said"/>, after a standing notice that must stay until dismissed rather than in its place.</summary>
    /// <param name="said">What to say.</param>
    /// <param name="stays">Whether it stays until dismissed, so a later notice follows it rather than replacing it.</param>
    /// <param name="merge">Whether it tells a merge of another program's save, which the foot's strip says rather than a toast.</param>
    /// <param name="machineNames">The names in it to set in the monospace.</param>
    private void Say(string said, bool stays, bool merge = false, IReadOnlyList<string>? machineNames = null)
    {
        NoticeMachineNames = string.Join('|', (_noticeStays && Notice is not null && NoticeMachineNames is { } standingNames ? [standingNames] : Array.Empty<string>()).Concat(machineNames ?? []));
        _noticeIsMerge = merge || (_noticeStays && _noticeIsMerge && Notice is not null);
        Notice = _noticeStays && Notice is { } standing ? $"{standing} {said}" : said;
        _noticeStays |= stays;
    }

    /// <summary>That a lock loses what isn't saved, where there is such an edit: one the vault holds, or one still in a form of that vault, on the screen or left while it saved, since a refused save is taken back out of the vault.</summary>
    private string LostAtLock(AppVaultSession session, VaultSaveState state) =>
        state.Unwritten || (Content as IHoldsDraft)?.HoldsUnsavedIn(session) == true || _offScreen.Exists(form => form.HoldsUnsavedIn(session)) ? $" {Strings.UnsavedEditLostAtLock}" : string.Empty;

    /// <summary>What reloading would discard, naming the items changed here since the last save and never a value.</summary>
    private string Discarded()
    {
        var unsaved = ShownSession.Unsaved;
        var items = unsaved.Where(name => !ReservedGroups.IsReserved(name.GroupPath)).ToList();
        List<string> named = [.. items.Take(3).Select(Model.EntryName.Shown)];

        if (items.Count > 3)
        {
            named.Add(UseText.MoreItems(items.Count - 3));
        }

        if (unsaved.Count > items.Count)
        {
            named.Add("keypaste's own records");
        }

        return named.Count switch
        {
            0 => " Your last change here was not saved, and reloading discards it.",
            1 => $" Your change to {named[0]} was not saved, and reloading discards it.",
            _ => $" Your changes to {string.Join(", ", named.Take(named.Count - 1))} and {named[^1]} were not saved, and reloading discards them.",
        };
    }

    /// <summary>Opens what the file holds now in place of the open copy, offered once a merge was refused.</summary>
    [RelayCommand]
    private void Reload() => Leave(ReloadNow);

    /// <summary>Whether the banner offers to write what is open over a file that is gone or unreadable.</summary>
    [ObservableProperty]
    internal partial bool OffersSaveOverFile { get; private set; }

    /// <summary>Whether the banner offers Reload, which can't open a file whose format this keypaste can't read.</summary>
    [ObservableProperty]
    internal partial bool OffersReload { get; private set; }

    // The unreadable file the banner offers to replace, or null for one that is gone.
    private MergeResult? _offered;

    [RelayCommand]
    private void SaveOverFile()
    {
        if (!OffersSaveOverFile)
        {
            return;
        }

        if (ShownSession.SaveOpenCopyOverFile(_offered) is { } why && Notice?.Contains(why, StringComparison.Ordinal) != true)
        {
            Say(why, stays: true);
        }

        ReadVaultStatus();
    }

    private void ReloadNow()
    {
        var session = ShownSession;
        var result = session.Reload();

        if (_disposed || result.Outcome == ReloadOutcome.Locked)
        {
            return;
        }

        VaultMoved?.Invoke();

        if (result.Outcome == ReloadOutcome.Failed)
        {
            _reloadFailure = result.Reason;
            ReadVaultStatus();
            return;
        }

        _reloadFailure = null;
        Show(_current);
        ScanOf(session).Check();
        ReadVaultStatus();
        SaySaveNotices(session.TakeLeftBehind(), session.TakeUnflushedSave());
    }

    /// <summary>Says, until dismissed, what a save could not carry over with where the copy holding it is, and that the system did not flush the save.</summary>
    private void SaySaveNotices(VaultLeftBehind? leftBehind, bool unflushed)
    {
        if (leftBehind is not null)
        {
            Say(leftBehind.Text, stays: true);
        }

        if (unflushed)
        {
            Say(Vault.UnflushedText, stays: true);
        }
    }

    /// <summary>The check the save started may have read the rules before they held the types, so it runs again.</summary>
    private void OnTypesConfirmed(object? sender, EventArgs e) => Post(() =>
    {
        if (!_disposed && sender is AppVaultSession { IsUnlocked: true } session)
        {
            ScanOf(session).Check();
        }
    });

    private void OnSaved(object? sender, EventArgs e) => Post(() =>
    {
        if (sender is AppVaultSession session)
        {
            _updatedAt.Remove(session);
            ReadVaultStatus();

            SaySaveNotices(session.TakeLeftBehind(), session.TakeUnflushedSave());

            // A check reads the whole vault several times, so it begins once the save's own readings are done and the window has shown them.
            if (session.IsReadingDue)
            {
                _unchecked[session] = 0;
            }
            else if (session.IsUnlocked)
            {
                ScanOf(session).Check();
            }

            RebuildSidebar();
        }
    });

    /// <summary>A rule changed in this app may give agents a guessed field without asking, or stop giving one, so Security checks again.</summary>
    private void OnRulesChanged(object? sender, EventArgs e) => Post(() =>
    {
        Recommendations.Check();
        AccessStrip.Refresh();
        ListSuggestions();
    });

    /// <summary>Says the log failed for each change it missed, though the failure was told before or a later line ends it before the next look.</summary>
    private void OnRulesChangeUnrecorded(object? sender, EventArgs e)
    {
        // Read and claimed before a line written next clears the failure.
        var unwritten = Authority!.LastAuditFailureIsWrite;
        _ = Authority.ClaimAuditFailureNews();
        Post(() => SayAuditFailure(unwritten));
    }

    private void SayAuditFailure(bool unwritten) =>
        ShowToast(unwritten ? Resources.Strings.KeypasteCantWriteItsAuditLog : Resources.Strings.KeypasteIsRefusingEveryAgentRequest, ToastTone.Warning);

    // Agents carries the agent mark while the strip says an agent holds access.
    private void OnAccessStripChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AccessStripViewModel.IsShown))
        {
            AgentsRow.HasAgentMark = AccessStrip.IsShown;
        }
    }

    /// <summary>The access strip at the window's foot: agents allowed something until the vault locks.</summary>
    internal AccessStripViewModel AccessStrip { get; }

    private Core.Agents.AgentRules? Rules => Authority is { } authority && authority.TryRules(out var rules, out _) ? rules : null;

    /// <summary>The strip's End, which says so when nothing ended.</summary>
    private void EndAccess(string agent)
    {
        if (Authority?.ChangeRules(agent, rules => Core.Agents.AccessUntilLock.Ended(rules, agent)) is { Changed: false } kept)
        {
            ShowToast(kept.Reason, ToastTone.Warning);
        }
    }

    /// <summary>The strip's Review: Agents on the one agent holding access, or Agents when several do.</summary>
    private void ReviewAccess(string? agent)
    {
        if (agent is null)
        {
            Current = Destinations.Of(DestinationKind.AgentActivity);
        }
        else
        {
            OpenAgent(agent);
        }
    }

    private void OnTerminalEdited(object? sender, EditDone done) => Post(() =>
        ShowDone($"Saved keypaste {TerminalEdit.VerbOf(done.Action)} for {EntryNameSanitizer.SanitizePath(done.Item).Text}"));

    private void OnWrittenFromOutside(object? sender, EventArgs e)
    {
        if (sender is AppVaultSession session)
        {
            _unshown[session] = Interlocked.Increment(ref _marks);
        }
    }

    /// <summary>Shows a change made outside the screen in view on it: a browser's, an agent's or a terminal's, or an Undo pressed after its project was left.</summary>
    private void ShowChangeInView()
    {
        switch (Content)
        {
            case EntriesViewModel entries:
                entries.ShowChangeFromElsewhere();
                break;

            case EnvSetsViewModel env:
                env.ShowChangeFromElsewhere();
                break;
        }
    }

    private void OnEdited(object? sender, VaultEdit edit)
    {
        if (sender is not AppVaultSession session)
        {
            return;
        }

        // Marked before the window's thread looks, so an edit made as a save ends is counted by that end or by its own turn.
        _uncounted[session] = Interlocked.Increment(ref _marks);
        Post(() =>
        {
            _updatedAt.Remove(session);
            _finderIsStale = true;

            if (CountChanged(session))
            {
                ReadVaultStatus();
            }
        });
    }

    /// <summary>
    /// Counts a vault changed since its last count, unless a save of it is still being made or read: a count reads the whole vault
    /// and a save can hold hundreds of edits, so the last save under way has them all counted at once (<see cref="OnWriteEnded"/>).
    /// </summary>
    /// <returns>Whether it was counted.</returns>
    private bool CountChanged(AppVaultSession session)
    {
        if (!_countedAhead.TryTake(session, _uncounted, out var ahead))
        {
            return false;
        }

        Count(session, ahead);
        return true;
    }

    // On the write's own thread, so the window never stands still for a count of the whole vault.
    private void OnWriteEnded(object? sender, bool saved)
    {
        // A refused write changed the vault too, until it was taken back.
        if (sender is AppVaultSession session && _uncounted.ContainsKey(session))
        {
            _countedAhead.Read(session, vault => VaultSection.Read(vault, session.Clock));
        }
    }

    /// <summary>Runs <paramref name="action"/> on the window's thread, unless the shell is disposed by then: what it built would outlive the lock.</summary>
    private void Post(Action action) => PostEvenDisposed(() =>
    {
        if (!_disposed)
        {
            action();
        }
    });

    private void PostEvenDisposed(Action action)
    {
        if (_post is { } post)
        {
            post(action);
        }
        else
        {
            _built.Run(action);
        }
    }

    private readonly WindowThread _built = new();

    /// <summary>Lets a save run without the window waiting on it, saying so in a toast if it fails in a way it does not report itself, since nothing else would see it.</summary>
    internal void Forget(Task? saving)
    {
        saving?.ContinueWith(
            failed =>
            {
                // Read, so the failure is observed here and not raised again as unobserved when the task is collected.
                _ = failed.Exception;
                Post(() => ShowToast(Resources.Strings.ThatCouldntBeSavedTryAgain, ToastTone.Warning));
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void OnWaitingForTouch(object? sender, bool waiting) => Post(() => IsWaitingForTouch = waiting);

    /// <summary>Keeps the lock's deadline from the warning and counts down to it each second.</summary>
    private void OnLockingSoon(object? sender, TimeSpan remaining)
    {
        var wall = _clock.GetUtcNow();
        var stamp = _clock.GetTimestamp();

        Post(() =>
        {
            _countdownTimer?.Dispose();
            _lockWindow = remaining;
            _warnedWall = wall;
            _warnedStamp = stamp;
            _countdownTimer = _clock.CreateTimer(_ => Post(ShowCountdown), null, _countdownTick, _countdownTick);
            ShowCountdown();
            CountdownAnnouncement = Countdown;
        });
    }

    /// <summary>
    /// Says the whole seconds left, rounded up; past the deadline with the vault still open, the
    /// session saw activity this shell did not, so the line goes.
    /// </summary>
    private void ShowCountdown()
    {
        if (_countdownTimer is null)
        {
            return;
        }

        var wall = _clock.GetUtcNow() - _warnedWall;
        var monotonic = _clock.GetElapsedTime(_warnedStamp);
        var left = _lockWindow - (wall > monotonic ? wall : monotonic);

        if (left <= TimeSpan.Zero)
        {
            ClearCountdown();
            return;
        }

        Countdown = UseText.LockingIn((int)Math.Ceiling(left.TotalSeconds));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _looking.Cancel();
        _looking.Dispose();
        Removal?.Dispose();
        WaitingForYou?.Dispose();
        _agentAccess?.Dispose();
        _agentTools?.Dispose();
        _session.LockingSoon -= OnLockingSoon;
        _session.WaitingForTouch -= OnWaitingForTouch;

        foreach (var session in _followed.Keys.ToList())
        {
            Unfollow(session);
        }

        _ownWatch?.Dispose();
        _ownWatch = null;

        if (Authority is not null)
        {
            Authority.TerminalEdited -= OnTerminalEdited;
            Authority.RulesChanged -= OnRulesChanged;
            Authority.RulesChangeUnrecorded -= OnRulesChangeUnrecorded;
            Authority.PairingsChanged -= OnSetUpChanged;
        }

        SiteIcons?.Dispose();
        Recommendations.Dispose();
        DisposeFinder();

        foreach (var scan in _scans.Values)
        {
            scan.PropertyChanged -= OnScanChanged;
            scan.Dispose();
        }

        _scans.Clear();
        KeepDraft();
        CloseShare();
        CloseReceived();
        Generators.PropertyChanged -= OnGeneratorChanged;
        Generators.NotKept -= OnGeneratedNotKept;
        Generators.Close();
        CloseGeneratorHistory();

        _statusTimer?.Dispose();

        if (_updates is not null)
        {
            _updates.PropertyChanged -= OnUpdatesChanged;
        }

        Toasts.Dispose();
        _countdownTimer?.Dispose();
        EntryActivity?.Dispose();
        Import?.Dispose();
        Import = null;
        ExportImport?.Dispose();
        ExportImport = null;
        ImportSheet?.CancelCommand.Execute(null);
        ExportSheet?.CancelCommand.Execute(null);
        _noticeIsMerge = false;
        Notice = null;
        Projects = [];
        (Content as IDisposable)?.Dispose();
        Content = null;
        CloseFormsOffScreen();

        // A clipboard secret came from the open vault, so the lock clears it, unless the person has
        // copied something else since.
        Clipboard.Dispose();
    }

    private void OnUpdatesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(ShowsUpdateNotice));
}
