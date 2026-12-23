using Keypaste.Core;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// The Environments place: the project the sidebar chose, its stages and its variables masked.
/// </summary>
/// <remarks>
/// <para>
/// A project is the entries whose own tags name it, and a variable is an env-named field of one of
/// them, read through <see cref="ProjectCatalog"/> and <see cref="EnvResolution"/> and
/// written through <see cref="EnvStore"/>. Nothing about where a variable lives is decided here,
/// which is what lets <c>keypaste project ls</c> and <c>keypaste run</c> see what this screen writes the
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

    internal EnvSetsViewModel(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        IVaultFilePicker? picker = null,
        Action<string, ToastTone>? toast = null,
        Action<EntryName>? openItem = null,
        ProjectConnections? connections = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);

        _session = session;
        _clipboard = clipboard;
        _picker = picker;
        _toast = toast;
        _openItem = openItem;
        _connections = connections ?? new();

        BeginAddCommand = new RelayCommand(BeginAdd, () => !IsAdding);
        CancelAddCommand = new RelayCommand(CancelAdd, () => IsAdding);
        ConfirmAddCommand = new RelayCommand(StartBlank, () => IsAdding);
        StartBlankCommand = new RelayCommand(StartBlank, () => StartsReady);
        StartDotEnvCommand = new RelayCommand(StartDotEnv, () => StartsReady);
        StartFolderCommand = new AsyncRelayCommand(StartFolderAsync, () => StartsReady && _picker is not null);
        OpenTakenCommand = new RelayCommand(OpenTaken, () => IsNameTaken);
        BeginImportCommand = new RelayCommand(BeginAdd, () => !IsAdding);
        ConfirmFixCommand = new AsyncRelayCommand(ConfirmFixAsync, () => PendingFix is not null);
        CancelFixCommand = new RelayCommand(() => PendingFix = null, () => PendingFix is not null);

        Reload();
    }

    /// <inheritdoc/>
    public string? UnsavedDraft => NewProjectDraft() ?? OpenProject?.UnsavedDraft;

    internal Func<string?> NewProjectDraft => () => IsAdding && !string.IsNullOrWhiteSpace(NewProject) ? "this new project" : null;

    /// <summary>Every environment in the vault, by name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProjects), nameof(IsEmpty))]
    internal partial IReadOnlyList<string> Projects { get; private set; } = [];

    internal bool HasProjects => Projects.Count > 0;

    /// <summary>Every tag in the vault that starts like a project tag and puts its entry in no project, as <c>keypaste project ls</c> warns of them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMalformedTags))]
    internal partial IReadOnlyList<EnvTagProblemRow> MalformedTags { get; private set; } = [];

    internal bool HasMalformedTags => MalformedTags.Count > 0;

    /// <summary>The tag whose change to lower case is being asked about, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingFix))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmFixCommand), nameof(CancelFixCommand))]
    internal partial EnvTagProblemRow? PendingFix { get; private set; }

    internal bool IsConfirmingFix => PendingFix is not null;

    /// <summary>What changing the tag reaches, shown before it is written.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> FixLines { get; private set; } = [];

    internal AsyncRelayCommand ConfirmFixCommand { get; }

    internal RelayCommand CancelFixCommand { get; }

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
                OnPropertyChanged(nameof(ShowsStages));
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
    [NotifyPropertyChangedFor(nameof(StartsReady), nameof(ShowsStages), nameof(IsEmpty))]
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

    /// <summary>Raised as New project opens, so its name takes the keyboard.</summary>
    [ObservableProperty]
    internal partial int NameFocusRequests { get; private set; }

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
    internal string FolderLine => ReadingFolder is { } folder ? UseText.ReadingFolder(ProjectFolderViewModel.ShownPath(folder)) : Strings.StartFolderLine;

    /// <summary>The open project's stages show unless one is being made, which shows its own first stage.</summary>
    internal bool ShowsStages => HasOpenProject && !IsAdding;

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
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Projects = [];
            MalformedTags = [];
            OpenProject = null;
            return;
        }

        var wanted = OpenProject?.Name;

        ReadCatalog(vault);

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
        using var read = _session.Read();

        if (read.Vault is { } vault)
        {
            ReadCatalog(vault);
        }
    }

    private void ReadCatalog(Vault vault)
    {
        var catalog = ProjectCatalog.Read(vault);
        Projects = catalog.Names;
        PendingFix = null;
        MalformedTags = [.. catalog.Problems.Select(Row)];

        EnvTagProblemRow Row(ProjectTagProblem problem)
        {
            EnvTagProblemRow? row = null;
            row = new EnvTagProblemRow(problem, new RelayCommand(() => _openItem?.Invoke(problem.Entry)), new RelayCommand(() => AskFix(row!)));
            return row;
        }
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

        OpenProject = null;
        Projects = [];
        MalformedTags = [];
    }

    [RelayCommand]
    private void Open(string? project)
    {
        Error = null;
        Notice = null;

        OpenProject = project is null
            ? null
            : new EnvProjectViewModel(
                _session,
                _clipboard,
                project,
                message => Error = message,
                Announce,
                _picker,
                Reload,
                RefreshProjects,
                _connections.FolderGit)
            {
                GeneratorPreferences = _connections.GeneratorPreferences,
                RunCommandCopied = _connections.RunCommandCopied,
                ShellHookNeedsLink = _connections.ShellHookNeedsLink,
                EndTerminalGrants = _connections.EndTerminalGrants,
                AskDiscard = _connections.AskDiscard,
                OpenItem = _openItem,
                OfferUndo = _connections.OfferUndo,
                Renamed = renamed =>
                {
                    RefreshProjects();
                    Open(renamed);
                },
                Deleted = () =>
                {
                    OpenProject = null;
                    Reload();
                },
            };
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

    private void AskFix(EnvTagProblemRow row)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault || row.Fixed is not { } tag)
        {
            return;
        }

        try
        {
            FixLines = ProjectTagChange.Preview(vault, row.Problem.Entry, [tag], adding: true)?.Describe() ?? [];
            PendingFix = row;
            Error = null;
        }
        catch (VaultException e)
        {
            Error = e.Message;
        }
    }

    /// <summary>Takes the cased-wrong tag off its item and puts the lower-case one on, and saves.</summary>
    private async Task ConfirmFixAsync()
    {
        if (PendingFix is not { Fixed: { } tag } row)
        {
            return;
        }

        PendingFix = null;
        var entry = row.Problem.Entry;
        var write = await _session.WriteAsync(vault => vault.RemoveTags(entry, [row.Problem.Tag]) | vault.AddTag(entry, tag), changed => changed, DroppedEdit.Of(_session.Identity, entry)).ConfigureAwait(true);

        if (write.Problem("change the tag again") is { } problem)
        {
            Error = problem;
            return;
        }

        Error = null;
        Reload();
    }

    private void BeginAdd()
    {
        _addingTo = _session.Lifetime;
        NewProject = string.Empty;
        RefuseNewProject(null);
        IsAdding = true;
        Error = null;
        NameFocusRequests++;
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

        if (ProjectCatalog.Read(vault).Find(project) is not null)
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

    private void StartBlank() => ConfirmAdd()?.Setup.Show();

    private void StartDotEnv() => ConfirmAdd()?.Paste.PasteCommand.Press();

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
                ConfirmAdd()?.Folder.ReviewFile(path);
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
            ConfirmAdd()?.Folder.ReviewFolder(folder, found);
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
