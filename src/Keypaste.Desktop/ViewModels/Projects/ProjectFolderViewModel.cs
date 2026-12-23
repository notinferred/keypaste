using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// The folder a project lives in on this computer, the first this computer allowed to use it through its sealed
/// <c>.env.keypaste</c>, and moving a plain <c>.env</c> found in it, or anywhere, into keypaste.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="FolderAdoption"/> imports the values. Conversion writes or keeps the project's sealed <c>.env.keypaste</c>,
/// updates <c>.gitignore</c> as needed and removes the source after checking both files. <see cref="ImportUndo"/> restores it.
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

    private readonly EnvReviewChoices _choices;
    private FolderAdoption? _adoption;
    private ImportFolderLinks? _links;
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
        _choices = new EnvReviewChoices(PlanAgain, offersLinks: false);

        BeginMoveCommand = new RelayCommand(BeginMove, () => OffersMove && !IsReviewingMove);
        ConfirmMoveCommand = new AsyncRelayCommand(ConfirmMoveAsync, () => IsReviewingMove && CanConvert);
        ImportKeepCommand = new AsyncRelayCommand(ImportKeepAsync, () => IsReviewingMove && _adoption is { ImportRefusal: null, LeavesEverythingOut: false });
        ChooseFileCommand = new AsyncRelayCommand(ChooseFileAsync, () => _picker is not null);
        ChooseFolderOfFileCommand = new AsyncRelayCommand(ChooseFolderOfFileAsync, () => _picker is not null);
        CancelMoveCommand = new RelayCommand(CancelMove, () => IsReviewingMove);
        BeginUndoCommand = new RelayCommand(BeginUndo, () => UndoRecord is not null && !IsReviewingUndo);
        ConfirmUndoCommand = new AsyncRelayCommand(ConfirmUndoAsync, () => IsReviewingUndo && _undo is { Refusal: null });
        CancelUndoCommand = new RelayCommand(CancelUndo, () => IsReviewingUndo);
    }

    /// <summary>What git is asked through, for a test to answer in its place; null for git itself.</summary>
    internal IProcessRunner? Git { get; init; }

    internal ProjectSetupViewModel? Setup { get; init; }

    internal bool CanConvert => _adoption is { Refusal: null } && (Setup?.Pending is null || _links is not null);

    /// <summary>Shows an outcome as a toast with a button, such as a conversion's Undo import; null where there is none, and the outcome is announced alone.</summary>
    internal Action<string, ToastAction>? Offer { get; set; }

    /// <summary>The project's folder on this computer: the first this computer allowed to use it, or null with none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReferencePath))]
    internal partial string? Folder { get; private set; }

    /// <summary>The stages a file can be brought into.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Stages { get; private set; } = [EnvProfileNames.Default];

    partial void OnStagesChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(ReviewStages));

    /// <summary>What the folder's <c>.env</c> holds against its stage, by name, or null with no folder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersMove), nameof(BannerText))]
    [NotifyCanExecuteChangedFor(nameof(BeginMoveCommand))]
    internal partial FolderEnvScan? Scan { get; private set; }

    /// <summary>Whether the notice offers Import… for names the stage lacks and the person has not dismissed the offer.</summary>
    internal bool OffersMove => !_dismissed && Scan is { OffersMove: true };

    /// <summary>"Found a .env in this folder with 6 variables that aren't in dev yet."</summary>
    internal string BannerText => Scan is { } scan
        ? UseText.FoundDotEnv(scan.NotInStage.Count, EnvProfileNames.Default)
        : string.Empty;

    /// <summary>The notice's tooltip: the whole folder.</summary>
    internal string FolderTip => Folder is { } folder ? Shown(folder) : string.Empty;

    /// <summary>Whether the move's review waits for an answer.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginMoveCommand), nameof(ConfirmMoveCommand), nameof(CancelMoveCommand), nameof(ImportKeepCommand))]
    internal partial bool IsReviewingMove { get; private set; }

    /// <summary>The review's heading, such as "Import prod.env".</summary>
    [ObservableProperty]
    internal partial string ReviewTitle { get; private set; } = string.Empty;

    /// <summary>The line under it: the folder the file is in and the project it goes to.</summary>
    [ObservableProperty]
    internal partial string ReviewSub { get; private set; } = string.Empty;

    /// <summary>That line's folder and project, set in the monospace.</summary>
    [ObservableProperty]
    internal partial string ReviewSubWords { get; private set; } = string.Empty;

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
    internal string HiddenFilesHint { get; } = DrawnSystem.Current == DesktopSystem.Linux ? UseText.HiddenFilesWithKeys(ShortcutText.Chord("H")) : string.Empty;

    internal bool HasHiddenFilesHint => HiddenFilesHint.Length > 0;

    /// <summary>Import and keep the file: the values go into the stage and the file stays exactly as it is.</summary>
    internal AsyncRelayCommand ImportKeepCommand { get; }

    /// <summary>What moving does to each name, never a value.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EnvPastePreviewRow> MoveRows { get; private set; } = [];

    partial void OnMoveRowsChanged(IReadOnlyList<EnvPastePreviewRow> value) => MoveLines = EnvReviewLine.Showing(value, MoveLines);

    /// <summary><see cref="MoveRows"/> as the sheet holds them, so a choice changes a line in its place.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EnvReviewLine> MoveLines { get; private set; } = [];

    /// <summary>What git says the person should know before importing: the file is tracked, or it couldn't be asked; empty when there is nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGitWarning))]
    internal partial string GitWarning { get; private set; } = string.Empty;

    internal bool HasGitWarning => GitWarning.Length > 0;

    /// <summary>What the move does to the folder, in sentences.</summary>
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

    internal AsyncRelayCommand ConfirmMoveCommand { get; }

    internal RelayCommand CancelMoveCommand { get; }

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

    internal AsyncRelayCommand ConfirmUndoCommand { get; }

    internal RelayCommand CancelUndoCommand { get; }

    /// <summary>The folder's own <c>.env.keypaste</c>, which a rename can point at the new name, or null with no folder.</summary>
    internal string? ReferencePath => Folder is { } folder ? Path.Combine(folder, EnvReferenceFile.FileName) : null;

    /// <summary>The file as a line shows it, the home folder as <c>~</c>.</summary>
    internal static string ShownPath(string path) => Shown(HomeFolder.Shorten(path));

    /// <summary>Reads which folder this computer allowed for the project and its <c>.env</c> again, and offers the stages the project has, after the project reads the vault.</summary>
    internal void Refresh(IReadOnlyList<string> stages)
    {
        var choices = stages.Count > 0 ? stages : [EnvProfileNames.Default];
        if (!Stages.SequenceEqual(choices, StringComparer.Ordinal))
        {
            Stages = choices;
        }

        using var read = _session.Read();
        Folder = read.Vault is { } open ? AllowedFolder(open) : null;
        Scan = Folder is { } folder && System.IO.Directory.Exists(folder) && _session.IsUnlocked
            ? FolderEnvScan.Scan(folder, _keysOf(EnvProfileNames.Default))
            : null;
        UndoRecord = read.Vault is { } vault ? ImportRecords.Latest(vault, _project, _session.Clock.GetUtcNow(), HomeId) : null;
    }

    /// <summary>The first folder this computer allowed to use the project, or null.</summary>
    private string? AllowedFolder(Vault vault) =>
        ProjectRecords.Find(vault, _project) is { } record && _session.FoldersOf(vault) is { } folders
            ? folders.All().FirstOrDefault(allow => ProjectRecords.FindById(vault, allow.ProjectId)?.Id == record.Id)?.Folder
            : null;

    /// <summary>Forgets what the folder's file held and what a review read, as a lock does.</summary>
    internal void Forget()
    {
        CancelMove();
        CancelUndo();
        Scan = null;
        UndoRecord = null;
    }

    /// <summary>Hides the notice until the project is opened again. The project's menu still offers import.</summary>
    [RelayCommand]
    private void Dismiss()
    {
        _dismissed = true;
        OnPropertyChanged(nameof(OffersMove));
        BeginMoveCommand.NotifyCanExecuteChanged();
    }

    private void BeginMove()
    {
        if (Folder is not { } folder)
        {
            return;
        }

        Begin([Path.Combine(folder, FolderEnvScan.DotEnvName)], EnvProfileNames.Default);
    }

    private async Task ChooseFileAsync()
    {
        if (_picker is not null && await _picker.PickDotEnvAsync(Folder).ConfigureAwait(true) is { } path)
        {
            ReviewChosen(path);
        }
    }

    /// <summary>Reviews what the <c>.env</c> picker answered: a file, or a folder for the files it holds, since macOS's panel takes both.</summary>
    internal void ReviewChosen(string path)
    {
        if (System.IO.Directory.Exists(path))
        {
            BeginFolder(path);
        }
        else
        {
            ReviewFile(path);
        }
    }

    private async Task ChooseFolderOfFileAsync()
    {
        if (_picker is not null && await _picker.PickDotEnvFolderAsync(Folder).ConfigureAwait(true) is { } folder)
        {
            BeginFolder(folder);
        }
    }

    private void BeginFolder(string folder) => ReviewFolder(folder, FolderEnvScan.Candidates(folder));

    /// <summary>Shows the review of the <c>.env</c> files a folder was found to hold, or says it holds none; writes nothing.</summary>
    internal void ReviewFolder(string folder, IReadOnlyList<string> found)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(found);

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
            var path = _files.FirstOrDefault(path => string.Equals(Path.GetFileName(path), value, StringComparison.Ordinal));
            if (!SetProperty(ref _reviewed, path))
            {
                return;
            }

            if (path is null)
            {
                ReviewTitle = string.Empty;
                Prepare();
                return;
            }

            _choices.Forget();
            ReviewAt(StageFor(path, null));
        }
    }

    /// <summary>The stages the review's Stage menu offers: the project's, then New stage….</summary>
    internal IReadOnlyList<string> ReviewStages => [.. Stages.Union(_suggestedStage is { } stage ? [stage] : [], StringComparer.Ordinal), Strings.NewStageLabel];

    /// <summary>The stage the file goes to; New stage… asks for a name.</summary>
    internal string? ReviewStage
    {
        get => _reviewStage;
        set
        {
            if (!SetProperty(ref _reviewStage, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsNamingStage));
            Prepare();
        }
    }

    /// <summary>Whether New stage… is chosen, so its name is typed beside the menu.</summary>
    internal bool IsNamingStage => string.Equals(_reviewStage, Strings.NewStageLabel, StringComparison.Ordinal);

    /// <summary>The proposed stage name. Valid names use lower case and dashes. Invalid input stays in the field for correction.</summary>
    internal string NewReviewStage
    {
        get => _newReviewStage;
        set
        {
            if (SetProperty(ref _newReviewStage, EnvNameTyping.ReviewStage(value ?? string.Empty)) && IsNamingStage)
            {
                Prepare();
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewReviewStageProblem), nameof(NewReviewStageHelp))]
    internal partial string? NewReviewStageProblem { get; private set; }

    /// <summary>What a screen reader hears for the new stage's name: what is wrong with it, or when the stage is saved.</summary>
    internal string NewReviewStageHelp => NewReviewStageProblem ?? Strings.ItsFirstVariableSavesIt;

    internal bool HasNewReviewStageProblem => NewReviewStageProblem is not null;

    private IReadOnlyList<string> _files = [];
    private string? _reviewed;
    private string? _suggestedStage;
    private string? _reviewStage;
    private string _newReviewStage = string.Empty;

    private void Begin(IReadOnlyList<string> files, string? stage)
    {
        if (_session.Unlocked is null)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        _choices.Forget();
        _files = files;
        ReviewFiles = [.. files.Select(Path.GetFileName).OfType<string>()];
        _reviewed = files[0];
        OnPropertyChanged(nameof(ReviewFileName));
        _newReviewStage = string.Empty;
        OnPropertyChanged(nameof(NewReviewStage));
        ReviewAt(StageFor(files[0], stage));
    }

    private void ReviewAt(string stage)
    {
        // Two files can target the same stage. Each needs a fresh plan for its own contents and cleanup.
        _reviewStage = null;

        // Replacing the menu's choices during a stage selection would undo that selection.
        if (!string.Equals(_suggestedStage, stage, StringComparison.Ordinal))
        {
            _suggestedStage = stage;
            OnPropertyChanged(nameof(ReviewStages));
        }

        ReviewStage = stage;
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

    private void Prepare()
    {
        // Refreshing the stage menu can replay a selection after the review has closed.
        if (_files.Count == 0)
        {
            return;
        }

        NewReviewStageProblem = null;
        if (_reviewed is null)
        {
            ClearPlan();
            MoveRefusal = Strings.ChooseReviewFile;
            return;
        }

        var stage = IsNamingStage ? NewReviewStage : ReviewStage;
        if (stage is null || !EnvProfileNames.IsValid(stage, out _) || (!IsNamingStage && !ReviewStages.Contains(stage, StringComparer.Ordinal)))
        {
            ClearPlan();
            if (IsNamingStage)
            {
                NewReviewStageProblem = NewReviewStage.Length == 0 ? null : UseText.ReviewStageRule;
            }
            else
            {
                MoveRefusal = Strings.ChooseReviewStage;
            }

            return;
        }

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            ClearPlan();
            return;
        }

        var adoption = FolderAdoption.PrepareFile(vault, _reviewed, _project, stage, Git);
        adoption.Choose(vault, _choices.Now);
        Review(adoption);
    }

    /// <summary>Plans the file already read again with the choices as they are now.</summary>
    private void PlanAgain()
    {
        using var read = _session.Read();

        if (read.Vault is { } vault && _adoption is { } adoption)
        {
            adoption.Choose(vault, _choices.Now);
            Review(adoption);
        }
    }

    private void Review(FolderAdoption adoption)
    {
        if (!ReferenceEquals(_adoption, adoption))
        {
            _adoption?.Forget();
            _adoption = adoption;
        }

        var file = Path.GetFileName(adoption.DotEnvPath);
        ReviewTitle = UseText.ImportFile(Shown(file));
        var folder = ShownPath(adoption.Folder);
        var project = EntryNameSanitizer.Sanitize(_project).Text;
        ReviewSub = UseText.FromFolderIntoProject(folder, project);
        ReviewSubWords = $"{folder}|{project}";

        // A line refused for the type chosen on it says so itself.
        MoveRefusal = adoption.Rows.Count == 0 && adoption.ImportRefusal is { } refusal ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + ". Nothing was brought in." : string.Empty;
        MoveOnlyRefusal = adoption.ImportRefusal is null && adoption.Refusal is { } moveOnly ? EntryNameSanitizer.SanitizeProse(moveOnly, 1024).Text.TrimEnd('.') + ", so it can only be imported and kept." : string.Empty;
        MoveRows = _choices.Rows(adoption.Rows, _project, adoption.Stage);
        GitWarning = GitWarningFor(adoption, Shown(file));
        RefreshLinkReview();
        DeleteWarning = UseText.DeleteSourceWarning(DisplayTextSanitizer.SanitizeLine(file),
            adoption.Repository is { } repository ? DisplayTextSanitizer.SanitizeLine(repository) : null);
        IsReviewingMove = true;
        ConfirmMoveCommand.NotifyCanExecuteChanged();
        ImportKeepCommand.NotifyCanExecuteChanged();
        _report(null);
    }

    internal void RefreshLinkReview()
    {
        if (_adoption is not { } adoption)
        {
            return;
        }

        _links = adoption.Refusal is null && Setup?.Pending is { } pending
            ? ImportFolderLinks.Review(_session, pending, adoption.Folder) : null;
        var notes = NotesFor(adoption, CanConvert);

        if (adoption.ImportRefusal is null && Setup is { Pending: not null, Link: { } link })
        {
            notes.Add(UseText.ImportLinksFolder(link.Shown, link.AutomaticLoading));
            if (adoption.Refusal is null)
            {
                if (_links is null)
                {
                    notes.Add(Strings.FolderLinkChanged);
                }
                else if (!_links.SameFolder)
                {
                    notes.Add(UseText.ConversionLinksFolder(ShownPath(_links.Source), _links.SourceAutomatic));
                }
            }
        }

        MoveNotes = notes;
        OnPropertyChanged(nameof(CanConvert));
        ConfirmMoveCommand.NotifyCanExecuteChanged();
    }

    private async Task ImportKeepAsync()
    {
        if (_adoption is not { ImportRefusal: null } adoption)
        {
            return;
        }

        var save = Setup?.PrepareSave() ?? new ProjectVariableSave(_session, _project);
        var result = await _session.WritingAsync(() => adoption.ImportOnly(edit =>
        {
            var write = save.Write(edit);
            return write.Outcome is WriteOutcome.Saved or WriteOutcome.NothingToSave ? null : write.Problem("import it again");
        })).ConfigureAwait(true);

        var current = FinishReview(adoption);
        var file = Shown(Path.GetFileName(adoption.DotEnvPath));

        if (!result.Succeeded)
        {
            if (current)
            {
                _report(Stopped(adoption, result));
            }

            return;
        }

        if (Setup is { } setup)
        {
            await setup.SavedAsync(save).ConfigureAwait(true);
        }

        _moved();
        Refresh(Stages);
        _announce(current && !IsReviewingMove ? UseText.ImportedKeepingFile(file) : UseText.ImportedIntoStage(file, adoption.Stage), ToastTone.Success);
    }

    private static List<string> NotesFor(FolderAdoption adoption, bool canConvert)
    {
        List<string> notes = [];

        if (adoption.ImportRefusal is not null)
        {
            return notes;
        }

        var file = Shown(Path.GetFileName(adoption.DotEnvPath));
        if (canConvert)
        {
            if (adoption.Repository is not null)
            {
                notes.Add(UseText.MoveIgnoresFile(file));
            }

            notes.Add(adoption.WritesReferenceFile ? Strings.MoveWritesReferences : Strings.MoveKeepsReferences);
        }

        return notes;
    }

    private static string GitWarningFor(FolderAdoption adoption, string file) => adoption switch
    {
        { Rows.Count: 0 } => string.Empty,
        _ when adoption.Warnings.HasFlag(FolderAdoptionWarnings.DotEnvTracked) => UseText.GitTracksFile(file),
        _ when adoption.Warnings.HasFlag(FolderAdoptionWarnings.GitUnchecked) => UseText.GitUncheckedFile(file),
        _ => string.Empty,
    };

    private async Task ConfirmMoveAsync()
    {
        if (_adoption is not { } adoption || !CanConvert)
        {
            return;
        }

        var session = _session;
        var lifetime = session.Lifetime;
        var project = _project;
        var home = Core.Agents.AgentRulesFile.Shared(session.Home).TryEnsureHomeId(out var id, out _) ? id : null;
        var clock = session.Clock;
        var links = _links;
        var save = Setup?.PrepareSave() ?? new ProjectVariableSave(session, _project);
        var result = await session.WritingAsync(() => adoption.Apply(
            edit =>
            {
                if (links is not null && links != ImportFolderLinks.Review(session, links.Selected, adoption.Folder))
                {
                    return Strings.FolderLinkChanged;
                }

                var write = save.Write(edit);
                return write.Outcome is WriteOutcome.Saved or WriteOutcome.NothingToSave ? null : write.Problem("move it again");
            },
            deleteDotEnv: true,
            home,
            clock)).ConfigureAwait(true);

        var current = FinishReview(adoption);
        var moved = result.Done.Contains(FolderAdoptionStep.Vault);
        if (!current && !moved)
        {
            return;
        }

        var sameFolder = links?.SameFolder == true;
        string? linkProblem = null;

        if (result.Succeeded && !sameFolder)
        {
            linkProblem = await session.WritingAsync(() =>
                AllowFolder(session, lifetime, project, adoption.ReferencePath, links, save.Updated)).ConfigureAwait(true);
        }

        if (moved)
        {
            if (Setup is { } setup)
            {
                if (sameFolder && !result.Succeeded)
                {
                    setup.CancelCommand.Execute(null);
                }

                if (await setup.SavedAsync(save, sameFolder).ConfigureAwait(true) is { } problem)
                {
                    linkProblem = linkProblem is null ? problem : $"{linkProblem} {problem}";
                }
            }

            _moved();
        }

        Refresh(Stages);

        if (links is not null && moved && (!result.Succeeded || linkProblem is not null))
        {
            linkProblem = $"{linkProblem} {links.Outcome(session, save.Updated?.RecordId)}".Trim();
        }

        if (!result.Succeeded)
        {
            var stopped = Stopped(adoption, result);
            _report(linkProblem is null ? stopped : $"{stopped} {linkProblem}");
            return;
        }

        if (linkProblem is not null)
        {
            _report(linkProblem);
        }

        var file = Shown(Path.GetFileName(adoption.DotEnvPath));
        var converted = current && !IsReviewingMove && linkProblem is null ? UseText.Converted(file) : UseText.ImportedIntoStage(file, adoption.Stage);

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
    private static string? AllowFolder(AppVaultSession session, SessionLifetime? lifetime, string project, string referencePath,
        ImportFolderLinks? links, ProjectFolderChoice? updated)
    {
        using var read = session.Read();
        var folder = Path.GetDirectoryName(referencePath)!;

        if (read.Vault is not { } vault || lifetime is null || !ReferenceEquals(vault, session.UnlockedFor(lifetime))
            || session.FoldersFor(lifetime) is not { } folders
            || (links is not null && (updated?.Matches(vault) != true || !links.StillReviewed(folder, folders)))
            || !EnvFileDiscovery.TryRead(new DiscoveredEnvFile(folder, referencePath), out var bytes, out _)
            || SealedEnvFile.TryRead(bytes, out var file, out _) != SealedEnvFileRead.Read
            || file!.TryVerify(vault, out var verified, out _) != EnvSealCheck.Verified
            || !string.Equals(verified!.ProjectIn(vault)?.Name, project, StringComparison.Ordinal))
        {
            return UseText.FolderPermissionFailed(Strings.FolderLinkChanged);
        }

        return folders.TryAllow(folder, verified.ProjectId, verified.ShownText, session.Clock.GetUtcNow(), out var why,
            links is { PreviousId: null } ? links.SourceAutomatic : null) ? null : UseText.FolderPermissionFailed(Shown(why));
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
        UndoRemovable = _undo.Refusal is null && _undo.RemovableKeys.Count > 0
            ? UseText.UndoRemoveVariables(EntryNameSanitizer.Sanitize(record.Stage).Text, Shown(string.Join(", ", _undo.RemovableKeys)))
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

        if (undo.ChangedKeys.Count > 0)
        {
            notes.Add(UseText.UndoVariablesChanged(Shown(string.Join(", ", undo.ChangedKeys))));
        }

        if (!undo.DoesAnything)
        {
            notes.Add(Strings.UndoNothingToDo);
        }

        return notes;
    }

    private async Task ConfirmUndoAsync()
    {
        if (_undo is not { Refusal: null } undo)
        {
            return;
        }

        var removesVariables = RemovesVariables;
        var result = await _session.WritingAsync(() => undo.Apply(
            edit =>
            {
                var write = _session.Write(edit, changed => changed);
                return write.Outcome is WriteOutcome.Saved or WriteOutcome.NothingToSave ? null : write.Problem("undo it again");
            },
            removesVariables)).ConfigureAwait(true);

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

    private bool FinishReview(FolderAdoption adoption)
    {
        if (!ReferenceEquals(_adoption, adoption))
        {
            return false;
        }

        CancelMove();
        _report(null);
        return true;
    }

    private void CancelMove()
    {
        IsReviewingMove = false;
        _files = [];
        _choices.Forget();
        ReviewFileName = null;
        ReviewFiles = [];
        ReviewStage = null;
        NewReviewStage = string.Empty;
        ClearPlan();
        NewReviewStageProblem = null;
    }

    private void ClearPlan()
    {
        _adoption?.Forget();
        _adoption = null;
        _links = null;
        OnPropertyChanged(nameof(CanConvert));
        MoveRows = [];
        MoveNotes = [];
        GitWarning = string.Empty;
        MoveRefusal = string.Empty;
        MoveOnlyRefusal = string.Empty;
        DeleteWarning = string.Empty;
        ConfirmMoveCommand.NotifyCanExecuteChanged();
        ImportKeepCommand.NotifyCanExecuteChanged();
    }

    private static string Stopped(FolderAdoption adoption, FolderAdoptionResult result)
    {
        var file = Shown(Path.GetFileName(adoption.DotEnvPath));
        var problem = EntryNameSanitizer.SanitizeProse(result.Problem, 1024).Text.TrimEnd('.');
        return UseText.ImportStopped(file, adoption.Stage, problem, result.Done.Contains(FolderAdoptionStep.Vault));
    }

    private static string Shown(string text) => DisplayTextSanitizer.Sanitize(text, 2048).Text;
}
