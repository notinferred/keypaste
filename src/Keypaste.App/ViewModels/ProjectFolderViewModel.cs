using Keypaste.App.Resources;
using Keypaste.App.Session;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;

namespace Keypaste.App.ViewModels;

/// <summary>
/// The folder a project lives in on this computer and the stage it uses there, as <c>projects.json</c> maps them for this
/// vault, and moving a plain <c>.env</c> found in it into keypaste.
/// </summary>
/// <remarks>
/// <para>
/// The mapping holds a folder, a stage and the command <c>keypaste run</c> was last given, never a value. A command saved
/// before is kept when the folder or stage changes, so an older <c>keypaste run</c> still finds the project.
/// </para>
/// <para>
/// Every file write is core's: <see cref="FolderAdoption"/> imports the values, writes <c>.env.keypaste</c>, adds
/// <c>.env</c> to <c>.gitignore</c> and deletes <c>.env</c> only while it holds what was read, and <see cref="ImportUndo"/>
/// puts back what it changed.
/// </para>
/// </remarks>
internal sealed partial class ProjectFolderViewModel : ObservableObject
{
    private readonly AppVaultSession _session;
    private readonly string _project;
    private readonly IVaultFilePicker? _picker;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Func<string, IReadOnlyList<string>> _keysOf;
    private readonly Action _moved;

    private FolderAdoption? _adoption;
    private ImportUndo? _undo;
    private bool _dismissed;

    /// <param name="session">The vault the project is in.</param>
    /// <param name="project">The project, as the vault holds it.</param>
    /// <param name="picker">Where a folder is chosen, or null where there is none.</param>
    /// <param name="report">Shows a problem on the screen.</param>
    /// <param name="announce">Shows an outcome as a toast.</param>
    /// <param name="keysOf">The names a stage holds, which a folder's <c>.env</c> is set against.</param>
    /// <param name="moved">Reads the project again once a move wrote values.</param>
    internal ProjectFolderViewModel(
        AppVaultSession session,
        string project,
        IVaultFilePicker? picker,
        Action<string?> report,
        Action<string?, ToastTone> announce,
        Func<string, IReadOnlyList<string>>? keysOf = null,
        Action? moved = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(announce);

        _session = session;
        _project = project;
        _picker = picker;
        _report = report;
        _announce = announce;
        _keysOf = keysOf ?? (static _ => []);
        _moved = moved ?? (static () => { });

        ChooseDirectoryCommand = new AsyncRelayCommand(ChooseDirectoryAsync, () => _picker is not null);
        ChooseFolderCommand = new AsyncRelayCommand(ChooseFolderAsync, () => _picker is not null);
        BeginMoveCommand = new RelayCommand(BeginMove, () => OffersMove && !IsReviewingMove);
        ConfirmMoveCommand = new RelayCommand(ConfirmMove, () => IsReviewingMove && _adoption is { Refusal: null });
        ImportKeepCommand = new RelayCommand(ImportKeep, () => IsReviewingMove && _adoption is { ImportRefusal: null });
        ChooseFileCommand = new AsyncRelayCommand(ChooseFileAsync, () => _picker is not null);
        ChooseFolderOfFileCommand = new AsyncRelayCommand(ChooseFolderOfFileAsync, () => _picker is not null);
        CancelMoveCommand = new RelayCommand(CancelMove, () => IsReviewingMove);
        BeginUndoCommand = new RelayCommand(BeginUndo, () => UndoRecord is not null && !IsReviewingUndo);
        ConfirmUndoCommand = new RelayCommand(ConfirmUndo, () => IsReviewingUndo && _undo is { Refusal: null });
        CancelUndoCommand = new RelayCommand(CancelUndo, () => IsReviewingUndo);

        if (ProjectMappings.TryLoad(MappingsPath, out var mappings)
            && _session.VaultPath is { } vault
            && ProjectMappings.Find(mappings, vault, project) is { } mapping)
        {
            Mapping = mapping;
            Directory = mapping.Directory;
            Stage = mapping.Stage;
        }
    }

    /// <summary>What git is asked through, for a test to answer in its place; null for git itself.</summary>
    internal IProcessRunner? Git { get; init; }

    /// <summary>What a conversion's time and an undo's offer are judged by.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Shows an outcome as a toast with a button, such as a conversion's Undo import; null where there is none, and the outcome is announced alone.</summary>
    internal Action<string, ToastAction>? Offer { get; set; }

    /// <summary>The project's folder, as typed or chosen in the form.</summary>
    [ObservableProperty]
    internal partial string Directory { get; set; } = string.Empty;

    /// <summary>The stage the folder uses, as chosen in the form.</summary>
    [ObservableProperty]
    internal partial string Stage { get; set; } = EnvProfileNames.Default;

    /// <summary>The stages the form offers.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Stages { get; private set; } = [EnvProfileNames.Default];

    partial void OnStagesChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(ReviewStages));

    /// <summary>What leaving would lose: a folder or stage the form changed, or null.</summary>
    internal string? UnsavedDraft =>
        IsSettingUp && (Directory.Trim() != (Mapping?.Directory ?? string.Empty) || Stage != (Mapping?.Stage ?? EnvProfileNames.Default))
            ? "this project's folder"
            : null;

    /// <summary>The saved mapping, or null until a folder is chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMapped), nameof(FolderLine), nameof(StageLine), nameof(FolderTip))]
    internal partial ProjectMapping? Mapping { get; private set; }

    internal bool IsMapped => Mapping is not null;

    /// <summary>The folder as the line under the title shows it, the home folder as <c>~</c>.</summary>
    internal string FolderLine => Mapping is { } mapping ? Shown(Tilde(mapping.Directory)) : Strings.NoFolderOnThisComputer;

    /// <summary>The folder's stage, beside it on the line.</summary>
    internal string StageLine => Mapping is { } mapping ? EntryNameSanitizer.Sanitize(mapping.Stage).Text : string.Empty;

    /// <summary>What the line's tooltip says: the whole folder, and what its stage is for.</summary>
    internal string FolderTip => Mapping is { } mapping
        ? $"{Shown(mapping.Directory)}\n{UseText.FolderUsesStage(EntryNameSanitizer.Sanitize(mapping.Stage).Text)}"
        : Strings.ChooseTheFolderThisProjectLivesIn;

    /// <summary>Whether the form for the folder and stage is open.</summary>
    [ObservableProperty]
    internal partial bool IsSettingUp { get; private set; }

    /// <summary>Choose… in the form: a folder from the system's picker.</summary>
    internal AsyncRelayCommand ChooseDirectoryCommand { get; }

    /// <summary>Choose folder…, on a project with none: picks one and saves it with the default stage.</summary>
    internal AsyncRelayCommand ChooseFolderCommand { get; }

    /// <summary>What the folder's <c>.env</c> holds against its stage, by name, or null with no folder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersMove), nameof(BannerText))]
    [NotifyCanExecuteChangedFor(nameof(BeginMoveCommand))]
    internal partial FolderEnvScan? Scan { get; private set; }

    /// <summary>Whether the banner offers Import…: the folder's <c>.env</c> holds plain values under names its stage lacks, and Not now was not pressed.</summary>
    internal bool OffersMove => !_dismissed && Scan is { OffersMove: true };

    /// <summary>"Found a .env in this folder with 6 variables that aren't in dev yet."</summary>
    internal string BannerText => Scan is { } scan && Mapping is { } mapping
        ? UseText.FoundDotEnv(scan.NotInStage.Count, EntryNameSanitizer.Sanitize(mapping.Stage).Text)
        : string.Empty;

    /// <summary>Whether the move's review waits for an answer.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginMoveCommand), nameof(ConfirmMoveCommand), nameof(CancelMoveCommand), nameof(ImportKeepCommand))]
    internal partial bool IsReviewingMove { get; private set; }

    /// <summary>The review's heading: the file and the stage it goes to, such as "prod.env into dev".</summary>
    [ObservableProperty]
    internal partial string ReviewTitle { get; private set; } = string.Empty;

    /// <summary>Why Import and convert to references is off while Import and keep the file is not, such as another .env.keypaste beside the file; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoveOnlyRefusal))]
    internal partial string MoveOnlyRefusal { get; private set; } = string.Empty;

    internal bool HasMoveOnlyRefusal => MoveOnlyRefusal.Length > 0;

    /// <summary>The stage a chosen file goes to: the one the screen shows.</summary>
    internal Func<string> SelectedStage { get; init; } = static () => EnvProfileNames.Default;

    /// <summary>Import .env…: a file from anywhere, reviewed with its two choices.</summary>
    internal AsyncRelayCommand ChooseFileCommand { get; }

    /// <summary>Import from folder…: a folder chosen where a dialog hides dot-files, its .env and .env.* files offered.</summary>
    internal AsyncRelayCommand ChooseFolderOfFileCommand { get; }

    /// <summary>The line under Import .env… saying how to show hidden files, where the platform's dialog hides them; empty elsewhere.</summary>
    /// <remarks>macOS's panel shows them, as keypaste opens it, and Windows does not hide dot-files.</remarks>
    internal string HiddenFilesHint { get; } = OperatingSystem.IsLinux() ? Strings.HiddenFilesLinux : string.Empty;

    internal bool HasHiddenFilesHint => HiddenFilesHint.Length > 0;

    /// <summary>Import and keep the file: the values go into the stage and the file stays exactly as it is.</summary>
    internal RelayCommand ImportKeepCommand { get; }

    /// <summary>What moving does to each name, never a value.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EnvPastePreviewRow> MoveRows { get; private set; } = [];

    /// <summary>What the move does to the folder, and what git says the person should know, in sentences.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> MoveNotes { get; private set; } = [];

    /// <summary>Why the folder's <c>.env</c> cannot be moved, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoveRefusal))]
    internal partial string MoveRefusal { get; private set; } = string.Empty;

    internal bool HasMoveRefusal => MoveRefusal.Length > 0;

    /// <summary>What converting, which removes the old file, does not undo: disk blocks, backups and git history; the convert button's tooltip.</summary>
    [ObservableProperty]
    internal partial string DeleteWarning { get; private set; } = string.Empty;

    /// <summary>Import…: reads the folder's <c>.env</c> and shows what moving it does, writing nothing.</summary>
    internal RelayCommand BeginMoveCommand { get; }

    internal RelayCommand ConfirmMoveCommand { get; }

    internal RelayCommand CancelMoveCommand { get; }

    internal const string OverwriteWarning =
        "Deleting removes the file but does not overwrite the disk blocks it used: on an SSD, a copy-on-write file system " +
        "or a volume with snapshots or backups, its contents can outlive it. If these values may have leaked, rotate them.";

    private string MappingsPath => KeypasteHome.ProjectsPath(_session.Home);

    /// <summary>This keypaste home's identity, which a conversion's record is bound to; null until one is made.</summary>
    private string? HomeId => Core.Agents.AgentRulesFile.Shared(_session.Home).HomeId();

    /// <summary>The project's latest conversion that can still be undone, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersUndo))]
    [NotifyCanExecuteChangedFor(nameof(BeginUndoCommand))]
    internal partial ImportRecord? UndoRecord { get; private set; }

    /// <summary>Whether the project's menu offers Undo import….</summary>
    internal bool OffersUndo => UndoRecord is not null;

    /// <summary>Whether an undo's preview waits for an answer.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginUndoCommand), nameof(ConfirmUndoCommand), nameof(CancelUndoCommand))]
    internal partial bool IsReviewingUndo { get; private set; }

    /// <summary>The preview's heading, such as "Undo importing .env".</summary>
    [ObservableProperty]
    internal partial string UndoTitle { get; private set; } = string.Empty;

    /// <summary>What undoing does to each file, and each file it leaves because it changed since, in sentences.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> UndoNotes { get; private set; } = [];

    /// <summary>Why the import cannot be undone, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUndoRefusal))]
    internal partial string UndoRefusal { get; private set; } = string.Empty;

    internal bool HasUndoRefusal => UndoRefusal.Length > 0;

    /// <summary>The choice to remove the variables still as the import wrote them, naming them; empty when there are none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersVariableRemoval))]
    internal partial string UndoRemovable { get; private set; } = string.Empty;

    internal bool OffersVariableRemoval => UndoRemovable.Length > 0;

    /// <summary>Whether undoing also removes those variables; off until chosen.</summary>
    [ObservableProperty]
    internal partial bool RemovesVariables { get; set; }

    /// <summary>Undo import…: shows what undoing the latest conversion does, writing nothing.</summary>
    internal RelayCommand BeginUndoCommand { get; }

    internal RelayCommand ConfirmUndoCommand { get; }

    internal RelayCommand CancelUndoCommand { get; }

    /// <summary>Takes the environment's folder out of <c>projects.json</c>, as deleting the environment does; false when the file could not be written.</summary>
    internal bool RemoveMapping()
    {
        if (_session.VaultPath is not { } vault || Mapping is null)
        {
            return true;
        }

        return ProjectMappings.TryLoad(MappingsPath, out var mappings) && ProjectMappings.Save(MappingsPath, ProjectMappings.Remove(mappings, vault, _project));
    }

    /// <summary>Keeps the environment's folder and stage under its new name, as renaming it does; false when the file could not be written.</summary>
    internal bool RenameMapping(string renamed)
    {
        if (_session.VaultPath is not { } vault || Mapping is null)
        {
            return true;
        }

        return ProjectMappings.TryLoad(MappingsPath, out var mappings) && ProjectMappings.Save(MappingsPath, ProjectMappings.Rename(mappings, vault, _project, renamed));
    }

    /// <summary>Keeps the folder on a stage under its new name when it used the stage that was renamed; false when the file could not be written.</summary>
    internal bool RenameStage(string stage, string renamed)
    {
        if (_session.VaultPath is not { } vault || Mapping is not { } mapping || !string.Equals(mapping.Stage, stage, StringComparison.Ordinal))
        {
            return true;
        }

        var moved = mapping with { Stage = renamed };

        if (!ProjectMappings.TryLoad(MappingsPath, out var mappings) || !ProjectMappings.Save(MappingsPath, ProjectMappings.Put(mappings, moved)))
        {
            return false;
        }

        Mapping = moved;
        Stage = renamed;
        return true;
    }

    /// <summary>The folder's own <c>.env.keypaste</c>, which a rename can point at the new name, or null with no folder.</summary>
    internal string? ReferencePath => Mapping is { } mapping ? Path.Combine(mapping.Directory, EnvReferenceFile.FileName) : null;

    /// <summary>The file as a line shows it, the home folder as <c>~</c>.</summary>
    internal static string ShownPath(string path) => Shown(Tilde(path));

    /// <summary>Reads the folder's <c>.env</c> again and offers the stages the project has, after the project reads the vault.</summary>
    internal void Refresh(IReadOnlyList<string> stages)
    {
        Stages = stages.Count > 0 ? stages : [EnvProfileNames.Default];
        Scan = Mapping is { } mapping && System.IO.Directory.Exists(mapping.Directory) && _session.IsUnlocked
            ? FolderEnvScan.Scan(mapping.Directory, _keysOf(mapping.Stage))
            : null;
        using var read = _session.Read();
        UndoRecord = read.Vault is { } vault ? ImportRecords.Latest(vault, _project, Clock.GetUtcNow(), HomeId) : null;
    }

    /// <summary>Forgets what the folder's file held and what a review read, as a lock does.</summary>
    internal void Forget()
    {
        CancelMove();
        CancelUndo();
        Scan = null;
        UndoRecord = null;
    }

    /// <summary>Change…: opens the form for the folder and stage.</summary>
    [RelayCommand]
    internal void SetUp()
    {
        Directory = Mapping?.Directory ?? string.Empty;
        Stage = Mapping?.Stage ?? EnvProfileNames.Default;
        IsSettingUp = true;
    }

    /// <summary>Not now: hides the banner until the project is opened again.</summary>
    [RelayCommand]
    private void Dismiss()
    {
        _dismissed = true;
        OnPropertyChanged(nameof(OffersMove));
        BeginMoveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Closes the form, putting back what is saved.</summary>
    [RelayCommand]
    private void CancelSetUp()
    {
        Directory = Mapping?.Directory ?? string.Empty;
        Stage = Mapping?.Stage ?? EnvProfileNames.Default;
        IsSettingUp = false;
        _report(null);
    }

    private async Task ChooseDirectoryAsync()
    {
        if (_picker is not null && await _picker.PickFolderAsync().ConfigureAwait(true) is { } picked)
        {
            Directory = picked;
        }
    }

    private async Task ChooseFolderAsync()
    {
        if (_picker is not null && await _picker.PickFolderAsync().ConfigureAwait(true) is { } picked)
        {
            Directory = picked;
            Stage = Mapping?.Stage ?? EnvProfileNames.Default;
            Save();
        }
    }

    [RelayCommand]
    private void Save()
    {
        if (_session.VaultPath is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        var directory = Directory.Trim();

        if (!ProjectMappings.IsUsable(directory, command: null, out var invalid))
        {
            _report(invalid);
            return;
        }

        if (!System.IO.Directory.Exists(directory))
        {
            _report($"There is no folder at {directory}. Choose one that exists.");
            return;
        }

        if (!EnvProfileNames.IsValid(Stage, out var stageProblem))
        {
            _report(stageProblem);
            return;
        }

        // A file that could not be read is left as it is rather than replaced by this one mapping.
        if (!ProjectMappings.TryLoad(MappingsPath, out var mappings))
        {
            _report($"{MappingsPath} could not be read, so it was left as it is. Fix or delete it, then save again.");
            return;
        }

        // The command saved before stays, so a keypaste run from before this screen still finds the project.
        var saved = ProjectMappings.Find(mappings, vault, _project) ?? new ProjectMapping(vault, _project, directory);
        var mapping = saved with { Directory = directory, Stage = Stage };

        if (!ProjectMappings.Save(MappingsPath, ProjectMappings.Put(mappings, mapping)))
        {
            _report($"{MappingsPath} could not be written. Check that you can write to it, then save again.");
            return;
        }

        Mapping = mapping;
        Directory = directory;
        IsSettingUp = false;
        _dismissed = false;
        CancelMove();
        Refresh(Stages);
        _report(null);
    }

    private void BeginMove()
    {
        if (Mapping is not { } mapping)
        {
            return;
        }

        Begin([Path.Combine(mapping.Directory, FolderEnvScan.DotEnvName)], mapping.Stage);
    }

    private async Task ChooseFileAsync()
    {
        if (_picker is not null && await _picker.PickDotEnvAsync(Mapping?.Directory).ConfigureAwait(true) is { } path)
        {
            // macOS's panel takes a folder too, for the files it holds.
            if (System.IO.Directory.Exists(path))
            {
                BeginFolder(path);
            }
            else
            {
                ReviewFile(path);
            }
        }
    }

    private async Task ChooseFolderOfFileAsync()
    {
        if (_picker is not null && await _picker.PickDotEnvFolderAsync(Mapping?.Directory).ConfigureAwait(true) is { } folder)
        {
            BeginFolder(folder);
        }
    }

    private void BeginFolder(string folder)
    {
        var found = FolderEnvScan.Candidates(folder);

        if (found.Count == 0)
        {
            _report($"There is no .env in {Shown(folder)}. Choose the folder that holds it, or the file itself.");
            return;
        }

        Begin(found, null);
    }

    /// <summary>Reads a <c>.env</c> from anywhere and shows what bringing it into a stage does, with its two choices; writes nothing.</summary>
    internal void ReviewFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Begin([Path.GetFullPath(path)], null);
    }

    /// <summary>The files a chosen folder holds, when it holds more than one, for the review's File menu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersFiles))]
    internal partial IReadOnlyList<string> ReviewFiles { get; private set; } = [];

    internal bool OffersFiles => ReviewFiles.Count > 1;

    /// <summary>The file reviewed, by name; choosing another reviews that one.</summary>
    internal string? ReviewFileName
    {
        get => _reviewed is null ? null : Path.GetFileName(_reviewed);
        set
        {
            if (value is not null && _files.FirstOrDefault(path => string.Equals(Path.GetFileName(path), value, StringComparison.Ordinal)) is { } path && path != _reviewed)
            {
                _reviewed = path;
                ReviewStage = StageFor(path, null);
            }
        }
    }

    /// <summary>The stages the review's Stage menu offers: the environment's, then New stage….</summary>
    internal IReadOnlyList<string> ReviewStages => [.. Stages.Union(ReviewStage is { } chosen && chosen != Strings.NewStageLabel ? [chosen] : [], StringComparer.Ordinal), Strings.NewStageLabel];

    /// <summary>The stage the file goes to; New stage… asks for a name.</summary>
    internal string? ReviewStage
    {
        get => _reviewStage;
        set
        {
            if (value is null || !SetProperty(ref _reviewStage, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ReviewStages));
            OnPropertyChanged(nameof(IsNamingStage));

            if (!IsNamingStage)
            {
                Prepare(value);
            }
            else if (EnvProfileNames.IsValid(NewReviewStage, out _))
            {
                Prepare(NewReviewStage);
            }
        }
    }

    /// <summary>Whether New stage… is chosen, so its name is typed beside the menu.</summary>
    internal bool IsNamingStage => string.Equals(_reviewStage, Strings.NewStageLabel, StringComparison.Ordinal);

    /// <summary>The new stage's name, in lower case with dashes as it is typed; the stage is made when the file is brought in.</summary>
    internal string NewReviewStage
    {
        get => _newReviewStage;
        set
        {
            if (SetProperty(ref _newReviewStage, EnvNameTyping.Stage(value ?? string.Empty)) && IsNamingStage && EnvProfileNames.IsValid(_newReviewStage, out _))
            {
                Prepare(_newReviewStage);
            }
        }
    }

    private IReadOnlyList<string> _files = [];
    private string? _reviewed;
    private string? _reviewStage;
    private string _newReviewStage = string.Empty;

    private void Begin(IReadOnlyList<string> files, string? stage)
    {
        if (_session.Unlocked is null)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        _files = files;
        _reviewed = files[0];
        ReviewFiles = [.. files.Select(Path.GetFileName).OfType<string>()];
        OnPropertyChanged(nameof(ReviewFileName));
        _newReviewStage = string.Empty;
        OnPropertyChanged(nameof(NewReviewStage));
        _reviewStage = null;
        ReviewStage = StageFor(files[0], stage);
    }

    /// <summary>The stage a file goes to at first: the one asked for, else one its name says, such as .env.staging, else the one the screen shows.</summary>
    /// <remarks>.env.production goes to prod only where the environment already uses prod, so it never splits one stage in two.</remarks>
    private string StageFor(string path, string? asked)
    {
        if (asked is not null)
        {
            return asked;
        }

        var name = Path.GetFileName(path);

        if (name.StartsWith(FolderEnvScan.DotEnvName + ".", StringComparison.Ordinal)
            && EnvNameTyping.Stage(name[(FolderEnvScan.DotEnvName.Length + 1)..]) is { Length: > 0 } suffix
            && suffix is not ("local" or "example" or "sample" or "template" or "defaults")
            && EnvProfileNames.IsValid(suffix, out _))
        {
            return suffix == "production" && Stages.Contains("prod", StringComparer.Ordinal) ? "prod" : suffix;
        }

        return SelectedStage();
    }

    private void Prepare(string stage)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault || _reviewed is null)
        {
            return;
        }

        Review(FolderAdoption.PrepareFile(vault, _reviewed, _project, stage, Git));
    }

    private void Review(FolderAdoption adoption)
    {
        _adoption?.Forget();
        _adoption = adoption;
        var file = Path.GetFileName(adoption.DotEnvPath);
        ReviewTitle = UseText.ImportFile(Shown(file));
        MoveRefusal = adoption.ImportRefusal is { } refusal ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + ". Nothing was brought in." : string.Empty;
        MoveOnlyRefusal = adoption.ImportRefusal is null && adoption.Refusal is { } moveOnly ? EntryNameSanitizer.SanitizeProse(moveOnly, 1024).Text.TrimEnd('.') + ", so it can only be imported and kept." : string.Empty;
        MoveRows = [.. adoption.Rows.Select(row => EnvPastePreviewRow.Of(row, _project, adoption.Stage))];
        MoveNotes = NotesFor(adoption);
        DeleteWarning = adoption.Repository is { } repository
            ? $"{OverwriteWarning} It is inside the git repository at {Shown(repository)}, and deleting it does not remove it from git history."
            : OverwriteWarning;
        IsReviewingMove = true;
        ConfirmMoveCommand.NotifyCanExecuteChanged();
        ImportKeepCommand.NotifyCanExecuteChanged();
        _report(null);
    }

    private void ImportKeep()
    {
        if (_adoption is not { ImportRefusal: null } adoption)
        {
            return;
        }

        var result = adoption.ImportOnly(edit =>
        {
            var write = _session.Write(edit, changed => changed);
            return write.Outcome is WriteOutcome.Saved or WriteOutcome.NothingToSave ? null : write.Problem("import it again");
        });

        var file = Shown(Path.GetFileName(adoption.DotEnvPath));
        CancelMove();

        if (!result.Succeeded)
        {
            _report(Shown($"Nothing was imported: {result.Problem.TrimEnd('.')}."));
            return;
        }

        _moved();
        Refresh(Stages);
        _report(null);
        _announce(UseText.ImportedKeepingFile(file), ToastTone.Success);
    }

    private static List<string> NotesFor(FolderAdoption adoption)
    {
        List<string> notes = [];

        if (adoption.ImportRefusal is not null)
        {
            return notes;
        }

        notes.Add(adoption.WritesReferenceFile ? Strings.MoveWritesReferences : Strings.MoveKeepsReferences);

        if (adoption.Repository is not null)
        {
            notes.Add(Strings.MoveIgnoresDotEnv);
        }

        if (adoption.Warnings.HasFlag(FolderAdoptionWarnings.DotEnvTracked))
        {
            notes.Add(Strings.DotEnvIsTrackedByGit);
        }

        if (adoption.Warnings.HasFlag(FolderAdoptionWarnings.GitUnchecked))
        {
            notes.Add(Strings.GitCouldNotBeAsked);
        }

        return notes;
    }

    private void ConfirmMove()
    {
        if (_adoption is not { Refusal: null } adoption)
        {
            return;
        }

        var result = adoption.Apply(
            edit =>
            {
                var write = _session.Write(edit, changed => changed);
                return write.Outcome is WriteOutcome.Saved or WriteOutcome.NothingToSave ? null : write.Problem("move it again");
            },
            deleteDotEnv: true,
            Core.Agents.AgentRulesFile.Shared(_session.Home).TryEnsureHomeId(out var home, out _) ? home : null,
            Clock);

        CancelMove();

        if (result.Done.Contains(FolderAdoptionStep.Vault))
        {
            _moved();
        }

        Refresh(Stages);

        if (!result.Succeeded)
        {
            _report(Shown($"{Stopped(result.Failed)} {result.Problem.TrimEnd('.')}."));
            return;
        }

        _report(null);
        AllowFolder(adoption.ReferencePath);
        var converted = UseText.Converted(Shown(Path.GetFileName(adoption.DotEnvPath)));

        if (Offer is not null && UndoRecord is not null)
        {
            Offer(converted, new ToastAction(Strings.UndoImport, BeginUndo));
        }
        else
        {
            _announce(converted, ToastTone.Success);
        }
    }

    /// <summary>Records this computer's Yes for the folder the person just moved into keypaste, once its sealed file verifies.</summary>
    private void AllowFolder(string referencePath)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault
            || _session.FoldersOf(vault) is not { } folders
            || !EnvFileDiscovery.TryRead(new DiscoveredEnvFile(Path.GetDirectoryName(referencePath)!, referencePath), out var bytes, out _)
            || SealedEnvFile.TryRead(bytes, out var file, out _) != SealedEnvFileRead.Read
            || file!.TryVerify(vault, out var verified, out _) != EnvSealCheck.Verified)
        {
            return;
        }

        folders.TryAllow(Path.GetDirectoryName(referencePath)!, verified!.ProjectId, verified.ShownText, _session.Clock.GetUtcNow(), out _);
    }

    private void BeginUndo()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault || UndoRecord is not { } record)
        {
            return;
        }

        CancelMove();
        _undo?.Dispose();
        _undo = ImportUndo.Prepare(vault, record, HomeId);
        var file = Shown(Path.GetFileName(record.DotEnvPath));
        UndoTitle = UseText.UndoImportTitle(file);
        UndoRefusal = _undo.Refusal is { } refusal ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + "." : string.Empty;
        UndoNotes = _undo.Refusal is null ? UndoNotesFor(_undo, file) : [];
        UndoRemovable = _undo.Refusal is null && _undo.Removable.Count > 0
            ? UseText.UndoRemoveVariables(EntryNameSanitizer.Sanitize(record.Stage).Text, Shown(string.Join(", ", _undo.Removable.Select(variable => variable.Key))))
            : string.Empty;
        RemovesVariables = false;
        IsReviewingUndo = true;
        ConfirmUndoCommand.NotifyCanExecuteChanged();
        _report(null);
    }

    private static List<string> UndoNotesFor(ImportUndo undo, string file)
    {
        List<string> notes = [];

        notes.AddRange(undo.DotEnv switch
        {
            ImportUndoAction.Undoes => [UseText.UndoRestoresDotEnv(file)],
            ImportUndoAction.ChangedSince => [UseText.UndoDotEnvChanged(file)],
            _ => [],
        });
        notes.AddRange(undo.ReferenceFile switch
        {
            ImportUndoAction.Undoes => [Strings.UndoRemovesReferences],
            ImportUndoAction.ChangedSince => [Strings.UndoReferencesChanged],
            _ => [],
        });
        notes.AddRange(undo.GitIgnore switch
        {
            ImportUndoAction.Undoes => [Strings.UndoRemovesGitIgnoreLine],
            ImportUndoAction.ChangedSince => [Strings.UndoGitIgnoreChanged],
            _ => [],
        });

        if (undo.ChangedVariables.Count > 0)
        {
            notes.Add(UseText.UndoVariablesChanged(Shown(string.Join(", ", undo.ChangedVariables.Select(variable => variable.Key)))));
        }

        if (!undo.DoesAnything)
        {
            notes.Add(Strings.UndoNothingToDo);
        }

        return notes;
    }

    private void ConfirmUndo()
    {
        if (_undo is not { Refusal: null } undo)
        {
            return;
        }

        var result = undo.Apply(
            edit =>
            {
                var write = _session.Write(edit, changed => changed);
                return write.Outcome is WriteOutcome.Saved or WriteOutcome.NothingToSave ? null : write.Problem("undo it again");
            },
            RemovesVariables);

        var file = Shown(Path.GetFileName(undo.DotEnvPath));
        CancelUndo();

        if (result.Done.Contains(ImportUndoStep.Vault))
        {
            _moved();
        }

        Refresh(Stages);

        if (!result.Succeeded)
        {
            _report(Shown($"{UndoStopped(result.Done)} {result.Problem.TrimEnd('.')}."));
            return;
        }

        _report(null);
        _announce(UseText.UndidImport(file), ToastTone.Success);
    }

    private void CancelUndo()
    {
        _undo?.Dispose();
        _undo = null;
        UndoNotes = [];
        UndoRefusal = string.Empty;
        UndoRemovable = string.Empty;
        RemovesVariables = false;
        IsReviewingUndo = false;
        ConfirmUndoCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Where an undo stopped, before why; the import stays offered so undoing can be tried again.</summary>
    private static string UndoStopped(IReadOnlyList<ImportUndoStep> done) => done.Count == 0
        ? "Nothing was undone:"
        : done.Contains(ImportUndoStep.DotEnv) ? ".env is back, but the rest was not undone:" : "Part of the import was undone, but not all of it:";

    private void CancelMove()
    {
        _adoption?.Forget();
        _adoption = null;
        MoveRows = [];
        MoveNotes = [];
        MoveRefusal = string.Empty;
        MoveOnlyRefusal = string.Empty;
        DeleteWarning = string.Empty;
        IsReviewingMove = false;
        ConfirmMoveCommand.NotifyCanExecuteChanged();
        ImportKeepCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Where a move stopped, before why.</summary>
    private static string Stopped(FolderAdoptionStep? step) => step switch
    {
        FolderAdoptionStep.Vault => "Nothing was moved:",
        FolderAdoptionStep.ReferenceFile => "The values are in keypaste, but .env.keypaste was not written:",
        FolderAdoptionStep.GitIgnore => "The values are in keypaste and .env.keypaste is written, but .gitignore was not changed:",
        _ => "Everything else is done, but .env was kept:",
    };

    private static string Tilde(string directory)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        return home.Length > 0 && (directory == home || directory.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            ? "~" + directory[home.Length..]
            : directory;
    }

    private static string Shown(string text) => DisplayTextSanitizer.Sanitize(text, 2048).Text;
}
