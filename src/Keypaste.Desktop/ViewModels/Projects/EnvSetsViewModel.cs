using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// Projects: the one the sidebar chose, or the page that makes a new one.
/// </summary>
/// <remarks>
/// <para>
/// A project is the entries whose own tags name it, and a variable is an env-named field of one of
/// them, read through <see cref="ProjectCatalog"/> and <see cref="EnvResolution"/> and
/// written through <see cref="EnvStore"/>. Nothing about where a variable lives is decided here,
/// which is what lets <c>keypaste project ls</c> and an agent's run see what this screen writes the
/// moment it is written.
/// </para>
/// <para>
/// <b>Only the open project's variables are ever read.</b> A card knows a project's name and how
/// many variables it holds; the values behind a card nobody opened are never fetched, so a screen
/// showing eight projects has read one project's worth of anything.
/// </para>
/// </remarks>
internal sealed partial class EnvSetsViewModel : ObservableObject, IDisposable, IHoldsDraft
{
    private readonly AppVaultSession _session;
    private SessionLifetime? _addingTo;
    private object _draft = new();
    private string? _newProjectRefusal;
    private readonly ClipboardCountdown _clipboard;
    private readonly IVaultFilePicker? _picker;
    private readonly Action<string, ToastTone>? _toast;
    private readonly Action<EntryName>? _openItem;
    private readonly ProjectConnections _connections;

    private EnvProjectViewModel? _open;
    private bool _closed;

    /// <param name="session">The vault.</param>
    /// <param name="clipboard">What a copy goes through.</param>
    /// <param name="picker">What asks for a file or folder, or null for none.</param>
    /// <param name="toast">What says an outcome, or null to say it over the page.</param>
    /// <param name="openItem">Opens an item in Items.</param>
    /// <param name="connections">What the projects ask of the rest of the window.</param>
    /// <param name="opens">The project to open and the table another screen let go of; null opens the first project.</param>
    internal EnvSetsViewModel(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        IVaultFilePicker? picker = null,
        Action<string, ToastTone>? toast = null,
        Action<EntryName>? openItem = null,
        ProjectConnections? connections = null,
        (string Project, ProjectTableViewModel? Table)? opens = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);

        _session = session;
        _clipboard = clipboard;
        _picker = picker;
        _toast = toast;
        _openItem = openItem;
        _connections = connections ?? new();

        BeginAddCommand = session.Changes.Command(BeginAdd, () => !IsAdding);
        CancelAddCommand = new RelayCommand(CancelAdd, () => IsAdding);
        ConfirmAddCommand = new RelayCommand(StartBlank, () => IsAdding);
        StartBlankCommand = new RelayCommand(StartBlank, () => StartsReady);
        StartDotEnvCommand = new RelayCommand(StartDotEnv, () => StartsReady);
        StartFolderCommand = new AsyncRelayCommand(StartFolderAsync, () => StartsReady && _picker is not null);
        OpenTakenCommand = new RelayCommand(OpenTaken, () => IsNameTaken);
        BeginImportCommand = session.Changes.Command(BeginAdd, () => !IsAdding);

        session.WriteEnded += OnWriteEnded;

        if (opens is { } chosen)
        {
            RefreshProjects();
            Open(chosen.Project, chosen.Table);
        }
        else
        {
            Reload();
        }
    }

    /// <inheritdoc/>
    public string? UnsavedDraft => NewProjectDraft() ?? OpenProject?.UnsavedDraft;

    /// <inheritdoc/>
    public bool HoldsUnsavedIn(AppVaultSession vault) =>
        (ReferenceEquals(_session, vault) && NewProjectDraft() is not null) || (OpenProject is { UnsavedDraft: not null } project && ReferenceEquals(project.Table.Session, vault));

    internal Func<string?> NewProjectDraft => () => IsAdding && !string.IsNullOrWhiteSpace(NewProject) ? "this new project" : null;

    /// <summary>Every environment in the vault, by name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProjects), nameof(IsEmpty))]
    internal partial IReadOnlyList<string> Projects { get; private set; } = [];

    internal bool HasProjects => Projects.Count > 0;

    /// <summary>Every tag in the vault that starts like a project tag and puts its entry in no project, as <c>keypaste project ls</c> warns of them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IgnoredTag), nameof(HasIgnoredTag))]
    internal partial IReadOnlyList<EnvTagProblemRow> MalformedTags { get; private set; } = [];

    // Closed for as long as Projects shows; opening it again says them again.
    private readonly HashSet<ProjectTagProblem> _closedTags = [];

    /// <summary>The ignored tag the window's foot names, one at a time, or null.</summary>
    internal EnvTagProblemRow? IgnoredTag => MalformedTags.FirstOrDefault(row => !_closedTags.Contains(row.Problem));

    internal bool HasIgnoredTag => IgnoredTag is not null;

    /// <summary>Import .env… with no project yet: opens New project, whose starts take a .env from the clipboard or a folder once it is named.</summary>
    internal RelayCommand BeginImportCommand { get; }

    /// <summary>The project whose table is showing, or null.</summary>
    internal EnvProjectViewModel? OpenProject
    {
        get => _open;
        private set
        {
            var previous = _open;

            if (SetProperty(ref _open, value))
            {
                previous?.PropertyChanged -= OnOpenProjectChanged;
                value?.PropertyChanged += OnOpenProjectChanged;
                OnPropertyChanged(nameof(HasOpenProject));
                OnPropertyChanged(nameof(RenamingProject));
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(ShowsProject));
                // Disposed on the way out: it holds a reveal slot and a table read from an open
                // vault, and leaving it alive would keep both after the card was closed.
                previous?.Dispose();
            }
        }
    }

    internal bool HasOpenProject => _open is not null;

    /// <summary>The open project while its new name is typed where its name reads, or null.</summary>
    internal EnvProjectViewModel? RenamingProject => _open is { IsRenaming: true } renaming ? renaming : null;

    private void OnOpenProjectChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EnvProjectViewModel.IsRenaming))
        {
            OnPropertyChanged(nameof(RenamingProject));
        }
    }

    /// <summary>Whether there is no project to show, open, in the vault or being made.</summary>
    internal bool IsEmpty => !HasProjects && !HasOpenProject && !IsAdding;

    /// <summary>A calm sentence when something did not work, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    internal partial string? Error { get; private set; }

    internal bool HasError => Error is not null;

    [RelayCommand]
    private void DismissError() => Error = null;

    [RelayCommand]
    private void DismissNotice() => Notice = null;

    /// <summary>What the last action did, or null.</summary>
    /// <remarks>
    /// Separate from <see cref="Error"/> because a removal that worked is not a failure, and a
    /// person needs to be told where the variable went. The screen draws them the same way.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    internal partial string? Notice { get; private set; }

    internal bool HasNotice => Notice is not null;

    /// <summary>Whether the New project screen is open: its name typed in place, and the starts under it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartsReady), nameof(ShowsProject), nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(BeginAddCommand), nameof(CancelAddCommand), nameof(ConfirmAddCommand), nameof(BeginImportCommand))]
    internal partial bool IsAdding { get; private set; }

    /// <summary>The name of the project being created.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewProjectProblem), nameof(HasNewProjectProblem), nameof(IsNameTaken), nameof(StartsReady), nameof(NewProjectLine))]
    internal partial string NewProject { get; set; } = string.Empty;

    /// <summary>
    /// Why the name typed can't name a new project, in the words under it, or null while it is empty or usable: what a start refused it for,
    /// else core's rule, else a project of that name already in the vault.
    /// </summary>
    internal string? NewProjectProblem => _newProjectRefusal ?? NameProblem(NewProject);

    internal bool HasNewProjectProblem => NewProjectProblem is not null;

    /// <summary>Whether the name typed is a project the vault already holds, which Open it opens.</summary>
    internal bool IsNameTaken => IsAdding && Projects.Contains(NewProject, StringComparer.Ordinal);

    /// <summary>The line under the name: the vault the project is made in.</summary>
    internal string NewProjectLine => UseText.NewProjectIn(EntryNameSanitizer.Sanitize(Path.GetFileNameWithoutExtension(_session.VaultPath ?? string.Empty)).Text);

    /// <summary>Asked as New project opens, which gives its name the keyboard.</summary>
    [ObservableProperty]
    internal partial FocusRequest? NameFocusRequest { get; private set; }

    /// <summary>Whether the starts can be chosen: each needs a name nothing refuses, and none is chosen while a folder is read.</summary>
    internal bool StartsReady => IsAdding && _addingTo is { IsLive: true } && !string.IsNullOrWhiteSpace(NewProject) && NewProjectProblem is null && ReadingFolder is null;

    /// <summary>Blank: the project opens on its first stage, empty, for its variables one by one.</summary>
    internal RelayCommand StartBlankCommand { get; }

    /// <summary>Paste or drop a .env: the project opens, and the <c>.env</c> on the clipboard is shown line by line before anything is saved.</summary>
    internal RelayCommand StartDotEnvCommand { get; }

    /// <summary>Choose a repository folder: the folder is read for its <c>.env</c> files, then the project opens on their review.</summary>
    internal AsyncRelayCommand StartFolderCommand { get; }

    /// <summary>Open it, beside a name already taken: opens that project and closes New project.</summary>
    internal RelayCommand OpenTakenCommand { get; }

    /// <summary>The folder being read for its <c>.env</c> files, as the start's line shows it, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartsReady), nameof(IsReadingFolder), nameof(FolderLine))]
    internal partial string? ReadingFolder { get; private set; }

    internal bool IsReadingFolder => ReadingFolder is not null;

    /// <summary>The folder start's line: what it does, or the folder it is reading.</summary>
    internal string FolderLine => ReadingFolder is { } folder ? UseText.ReadingFolder(ShownPath.Of(folder)) : Strings.StartFolderLine;

    /// <summary>The open project shows unless one is being made.</summary>
    internal bool ShowsProject => HasOpenProject && !IsAdding;

    private string? NameProblem(string project) =>
        string.IsNullOrWhiteSpace(project) ? null
        : !EnvConvention.IsValidProject(project, out var invalid) ? UseText.ProjectNameRefused(project, invalid)
        : Projects.Contains(project, StringComparer.Ordinal) ? UseText.ProjectExists(project)
        : null;

    partial void OnNewProjectChanged(string value)
    {
        _draft = new object();
        _newProjectRefusal = null;
        NotifyStarts();
    }

    partial void OnIsAddingChanged(bool value) => NotifyStarts();

    partial void OnReadingFolderChanged(string? value) => NotifyStarts();

    private void NotifyStarts()
    {
        StartBlankCommand?.NotifyCanExecuteChanged();
        StartDotEnvCommand?.NotifyCanExecuteChanged();
        StartFolderCommand?.NotifyCanExecuteChanged();
        OpenTakenCommand?.NotifyCanExecuteChanged();
    }

    private void RefuseNewProject(string? refusal)
    {
        _newProjectRefusal = refusal;
        OnPropertyChanged(nameof(NewProjectProblem));
        OnPropertyChanged(nameof(HasNewProjectProblem));
        OnPropertyChanged(nameof(StartsReady));
        NotifyStarts();
    }

    internal RelayCommand BeginAddCommand { get; }

    internal RelayCommand CancelAddCommand { get; }

    internal RelayCommand ConfirmAddCommand { get; }

    /// <summary>Reads the project list again, keeping the open card if it survived.</summary>
    internal void Reload()
    {
        if (_closed)
        {
            return;
        }

        if (!ReadCatalog())
        {
            Projects = [];
            MalformedTags = [];
            OpenProject = null;
            return;
        }

        var wanted = OpenProject?.Name;

        if (wanted is not null && Projects.Contains(wanted, StringComparer.Ordinal))
        {
            OpenProject?.Reload();
        }
        else
        {
            OpenProject = null;
        }

        // The screen always shows a project, as the design does; the first one until another is chosen.
        if (OpenProject is null && Projects.Count > 0)
        {
            Open(Projects[0]);
        }
    }

    /// <summary>Reads the project list and the malformed tags again, leaving the open project as it is.</summary>
    /// <remarks>
    /// A tag change on the open project can make a project or take its last entry away; the
    /// project stays open either way, as a new one does before its first entry.
    /// </remarks>
    internal void RefreshProjects()
    {
        if (!_closed)
        {
            _ = ReadCatalog();
        }
    }

    /// <summary>Reads the vault again after a change this project didn't make; with something half typed, only the project list, so what is typed stays.</summary>
    internal void ShowChangeFromElsewhere()
    {
        if (UnsavedDraft is null)
        {
            Reload();
        }
        else
        {
            OpenProject?.Table.Reload();
            RefreshProjects();
        }
    }

    private static ProjectCatalog CatalogOf(Vault vault) => ProjectCatalog.Read(vault.ReadTags());

    // The project list as a write left it, which holds no value.
    private ReadAhead<ProjectCatalog>? _ahead;

    // On the write's own thread, so the window never stands still for the tags of the whole vault.
    private void OnWriteEnded(object? sender, bool saved)
    {
        if (saved && !Volatile.Read(ref _closed)
            && _session.Read<ReadAhead<ProjectCatalog>?>(vault => ReadAhead<ProjectCatalog>.Of(vault, CatalogOf), null) is { } ahead)
        {
            Interlocked.Exchange(ref _ahead, ahead);
        }
    }

    /// <summary>Reads the project list and the malformed tags, and answers whether the vault is open.</summary>
    private bool ReadCatalog()
    {
        var ahead = Interlocked.Exchange(ref _ahead, null);

        if (_session.Read<ProjectCatalog?>(vault => ahead?.For(vault) ?? CatalogOf(vault), null) is not { } catalog)
        {
            return false;
        }

        Projects = catalog.Names;
        MalformedTags = [.. catalog.Problems.Select(Row)];
        return true;

        EnvTagProblemRow Row(ProjectTagProblem problem) => new(
            problem,
            new RelayCommand(() => _openItem?.Invoke(problem.Entry)),
            _session.Changes.Command(() => ChangeTagAsync(problem)),
            new RelayCommand(() =>
            {
                _closedTags.Add(problem);
                OnPropertyChanged(nameof(IgnoredTag));
                OnPropertyChanged(nameof(HasIgnoredTag));
            }));
    }

    /// <summary>How many variables a project holds, without opening it.</summary>
    /// <remarks>
    /// A count rather than a table: a card says how much is behind it, and reading eight projects'
    /// values to draw eight cards would be reading seven projects nobody asked about.
    /// </remarks>
    internal int CountIn(string project)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return 0;
        }

        try
        {
            return EnvResolution.List(vault, project, EnvProfileNames.Default).Variables.Count;
        }
        catch (VaultException)
        {
            return 0;
        }
    }

    /// <summary>Nothing derived from the vault outlives this.</summary>
    public void Dispose()
    {
        if (IsAdding)
        {
            CancelAdd();
        }

        _closed = true;
        _session.WriteEnded -= OnWriteEnded;
        Interlocked.Exchange(ref _ahead, null);
        OpenProject = null;
        Projects = [];
        MalformedTags = [];
    }

    /// <summary>Opens the project of a table the screen before this one let go of, which goes on as it was.</summary>
    internal void TakeOver(ProjectTableViewModel table) => Open(table.Project, table);

    [RelayCommand]
    private void Open(string? project) => Open(project, null);

    private void Open(string? project, ProjectTableViewModel? table)
    {
        Error = null;
        Notice = null;

        if (project is null)
        {
            OpenProject = null;
            return;
        }

        // A project opened from elsewhere, such as its sidebar row, takes the form's place; one with something typed was asked about first.
        if (IsAdding)
        {
            CancelAdd();
        }

        EnvProjectViewModel? opened = null;
        OpenProject = opened = new EnvProjectViewModel(
            _session,
            _clipboard,
            project,
            message =>
            {
                // What a project says once it is left still shows, but it clears nothing the one in view said.
                if (message is not null || IsInView())
                {
                    Error = message;
                }
            },
            Announce,
            _picker,
            RefreshProjects,
            _connections,
            table)
        {
            Renamed = renamed =>
            {
                if (IsInView())
                {
                    RefreshProjects();
                    Open(renamed, opened!.HandOverTable());
                }
                else
                {
                    _connections.ChangedElsewhere?.Invoke();
                }
            },
            Deleted = () =>
            {
                if (IsInView())
                {
                    OpenProject = null;
                    Reload();
                }
                else
                {
                    _connections.ChangedElsewhere?.Invoke();
                }
            },
        };

        // A save can end after another project was opened, or after this screen was left.
        bool IsInView() => ReferenceEquals(OpenProject, opened);
    }

    private void Announce(string? outcome, ToastTone tone)
    {
        if (_toast is null)
        {
            Notice = outcome;
        }
        else if (!string.IsNullOrWhiteSpace(outcome))
        {
            _toast(outcome, tone);
        }
    }

    /// <summary>Takes the cased-wrong tag off its item and puts the lower-case one on, and saves.</summary>
    private async Task ChangeTagAsync(ProjectTagProblem problem)
    {
        if (EnvTagProblemRow.FixedOf(problem) is not { } tag)
        {
            return;
        }

        var write = await _session.WriteAsync(vault => vault.RemoveTags(problem.Entry, [problem.Tag]) | vault.AddTag(problem.Entry, tag), changed => changed, DroppedEdit.Of(_session.Identity, problem.Entry)).ConfigureAwait(true);
        Error = write.Problem("change the tag again");

        if (Error is null)
        {
            Announce(UseText.ItemIsInStage(EntryNameSanitizer.Sanitize(problem.Entry.Title).Text, EntryNameSanitizer.Sanitize(ProjectTag.Read(tag).Environment!).Text), ToastTone.Success);
            Reload();
        }
    }

    private void BeginAdd()
    {
        _addingTo = _session.Lifetime;
        NewProject = string.Empty;
        RefuseNewProject(null);
        IsAdding = true;
        Error = null;
        NameFocusRequest = new FocusRequest();
    }

    private void CancelAdd()
    {
        _addingTo = null;
        IsAdding = false;
        ReadingFolder = null;
        NewProject = string.Empty;
        RefuseNewProject(null);
        Error = null;
    }

    /// <summary>Opens the project named, which holds nothing yet; a refused name stays on New project with why.</summary>
    private EnvProjectViewModel? ConfirmAdd()
    {
        if (!IsAdding || ReadingFolder is not null || string.IsNullOrWhiteSpace(NewProject))
        {
            return null;
        }

        using var read = _session.Read();

        if (read.Vault is not { } vault || _addingTo is not { } lifetime || !ReferenceEquals(_session.UnlockedFor(lifetime), vault))
        {
            Error = "The vault is locked. Unlock it, then try again.";
            return null;
        }

        var project = NewProject;

        // Core's rule, so this screen and `keypaste project set` refuse the same names and cannot drift.
        if (!EnvConvention.IsValidProject(project, out var invalid))
        {
            RefuseNewProject(UseText.ProjectNameRefused(project, invalid));
            return null;
        }

        if (ProjectCatalog.Read(vault.ReadTags()).Find(project) is not null)
        {
            RefuseNewProject(UseText.ProjectExists(project));
            return null;
        }

        // A project's first variable creates its first tagged item. Opening the project writes nothing.
        IsAdding = false;
        _addingTo = null;
        Error = null;
        if (!lifetime.IsLive)
        {
            return null;
        }

        Open(project);
        return lifetime.IsLive && string.Equals(OpenProject?.Name, project, StringComparison.Ordinal) ? OpenProject : null;
    }

    private void StartBlank() => ConfirmAdd();

    private void StartDotEnv() => ConfirmAdd()?.Table.PasteCommand.Execute(null);

    /// <summary>A dropped file belongs to this name and this draft, even when the next one has the same name.</summary>
    internal FileDrop? OfferDotEnv(string path, string file)
    {
        if (!StartsReady)
        {
            return null;
        }

        var draft = _draft;
        var project = DisplayTextSanitizer.Sanitize(NewProject).Text;
        return new FileDrop($"Import {file} into {project}", Take, OnItem: false, Icon: "braces", Draft: draft);

        void Take()
        {
            if (ReferenceEquals(draft, _draft) && StartsReady)
            {
                _ = ConfirmAdd()?.CheckFileAsync(path);
            }
        }
    }

    /// <summary>Reads the chosen folder off the window's thread, its line and spinner saying so, then opens the project on its files' review.</summary>
    private async Task StartFolderAsync()
    {
        var draft = _draft;
        if (_picker is null || !StartsReady)
        {
            return;
        }

        var folder = await _picker.PickDotEnvFolderAsync(null).ConfigureAwait(true);
        if (folder is null || !ReferenceEquals(draft, _draft) || !StartsReady)
        {
            return;
        }

        IReadOnlyList<string> found;
        ReadingFolder = folder;

        try
        {
            if (!ReferenceEquals(draft, _draft) || _addingTo is not { IsLive: true })
            {
                return;
            }

            found = await Task.Run(() => FolderEnvScan.Candidates(folder)).ConfigureAwait(true);
        }
        finally
        {
            ReadingFolder = null;
        }

        if (ReferenceEquals(draft, _draft) && StartsReady)
        {
            await StartInAsync(folder, found).ConfigureAwait(true);
        }
    }

    private async Task StartInAsync(string folder, IReadOnlyList<string> found)
    {
        if (ConfirmAdd() is { } project && await project.Files.LinkAsync(folder).ConfigureAwait(true) && found is [var file, ..])
        {
            await project.CheckFileAsync(file).ConfigureAwait(true);
        }
    }

    private void OpenTaken()
    {
        if (!IsNameTaken || _addingTo is not { IsLive: true })
        {
            return;
        }

        var project = NewProject;
        CancelAdd();
        Open(project);
    }
}
