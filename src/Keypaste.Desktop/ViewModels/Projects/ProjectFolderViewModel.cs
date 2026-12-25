using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>
/// Bringing a <c>.env</c> from anywhere into a project's stage, reviewed first (<see cref="DotEnvFileImport"/>), which leaves the file as it is.
/// </summary>
internal sealed partial class ProjectFolderViewModel : ObservableObject
{
    private readonly AppVaultSession _session;
    private readonly string _project;
    private readonly IVaultFilePicker? _picker;
    private readonly Action<string?> _report;
    private readonly Action<string?, ToastTone> _announce;
    private readonly Action _moved;

    private readonly EnvReviewChoices _choices;
    private DotEnvFileImport? _import;

    /// <param name="session">The vault the project is in.</param>
    /// <param name="project">The project, as the vault holds it.</param>
    /// <param name="picker">Where a folder is chosen, or null where there is none.</param>
    /// <param name="report">Shows a problem on the screen.</param>
    /// <param name="announce">Shows an outcome as a toast.</param>
    /// <param name="moved">Reads the project again once a move wrote values.</param>
    internal ProjectFolderViewModel(
        AppVaultSession session,
        string project,
        IVaultFilePicker? picker,
        Action<string?> report,
        Action<string?, ToastTone> announce,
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
        _moved = moved ?? (static () => { });
        _choices = new EnvReviewChoices(PlanAgain, offersLinks: false);

        ImportKeepCommand = new AsyncRelayCommand(ImportKeepAsync, () => IsReviewingMove && _import is { Refusal: null, LeavesEverythingOut: false });
        ChooseFileCommand = new AsyncRelayCommand(ChooseFileAsync, () => _picker is not null);
        CancelMoveCommand = new RelayCommand(CancelMove, () => IsReviewingMove);
    }

    /// <summary>What git is asked through, for a test to answer in its place; null for git itself.</summary>
    internal IProcessRunner? Git { get; init; }

    /// <summary>The stages a file can be brought into.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Stages { get; private set; } = [EnvProfileNames.Default];

    partial void OnStagesChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(ReviewStages));

    /// <summary>Whether the move's review waits for an answer.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelMoveCommand), nameof(ImportKeepCommand))]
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

    /// <summary>The stage a chosen file goes to: the one the screen shows.</summary>
    internal Func<string> SelectedStage { get; init; } = static () => EnvProfileNames.Default;

    /// <summary>Import .env…: a file from anywhere, reviewed first.</summary>
    internal AsyncRelayCommand ChooseFileCommand { get; }

    /// <summary>Import: the values go into the stage and the file stays exactly as it is.</summary>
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

    /// <summary>Why the folder's <c>.env</c> cannot be moved, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoveRefusal))]
    internal partial string MoveRefusal { get; private set; } = string.Empty;

    internal bool HasMoveRefusal => MoveRefusal.Length > 0;

    internal RelayCommand CancelMoveCommand { get; }

    /// <summary>The file as a line shows it, the home folder as <c>~</c>.</summary>
    internal static string ShownPath(string path) => Shown(HomeFolder.Shorten(path));

    /// <summary>Offers the stages the project has, after the project reads the vault.</summary>
    internal void Refresh(IReadOnlyList<string> stages)
    {
        var choices = stages.Count > 0 ? stages : [EnvProfileNames.Default];
        if (!Stages.SequenceEqual(choices, StringComparer.Ordinal))
        {
            Stages = choices;
        }
    }

    /// <summary>Forgets what a review read, as a lock does.</summary>
    internal void Forget()
    {
        CancelMove();
    }

    private async Task ChooseFileAsync()
    {
        if (_picker is not null && await _picker.PickDotEnvAsync(null).ConfigureAwait(true) is { } path)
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

    /// <summary>Reads a <c>.env</c> from anywhere and shows what bringing it into a stage does; writes nothing.</summary>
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
        // Two files can target the same stage. Each needs a fresh plan for its own contents.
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

        var plan = DotEnvFileImport.Prepare(vault, _reviewed, _project, stage, Git);
        plan.Choose(vault, _choices.Now);
        Review(plan);
    }

    /// <summary>Plans the file already read again with the choices as they are now.</summary>
    private void PlanAgain()
    {
        using var read = _session.Read();

        if (read.Vault is { } vault && _import is { } import)
        {
            import.Choose(vault, _choices.Now);
            Review(import);
        }
    }

    private void Review(DotEnvFileImport import)
    {
        if (!ReferenceEquals(_import, import))
        {
            _import?.Forget();
            _import = import;
        }

        var file = Path.GetFileName(import.FilePath);
        ReviewTitle = UseText.ImportFile(Shown(file));
        var folder = ShownPath(import.Folder);
        var project = EntryNameSanitizer.Sanitize(_project).Text;
        ReviewSub = UseText.FromFolderIntoProject(folder, project);
        ReviewSubWords = $"{folder}|{project}";

        // A line refused for the type chosen on it says so itself.
        MoveRefusal = import.Rows.Count == 0 && import.Refusal is { } refusal ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + ". Nothing was brought in." : string.Empty;
        MoveRows = [.. _choices.Rows(import.Rows, _project, import.Stage).Zip(import.Rows, (shown, row) => shown with { Reading = UseText.Reading(row.Notes) })];
        GitWarning = GitWarningFor(import, Shown(file));
        IsReviewingMove = true;
        ImportKeepCommand.NotifyCanExecuteChanged();
        _report(null);
    }

    private async Task ImportKeepAsync()
    {
        if (_import is not { Refusal: null } import)
        {
            return;
        }

        var save = new ProjectVariableSave(_session, _project);
        var result = await _session.WritingAsync(() => import.Import(edit =>
        {
            var write = save.Write(edit);
            return write.Outcome is WriteOutcome.Saved or WriteOutcome.NothingToSave ? null : write.Problem("import it again");
        })).ConfigureAwait(true);

        var current = FinishReview(import);
        var file = Shown(Path.GetFileName(import.FilePath));

        if (result is { } problem)
        {
            if (current)
            {
                _report(Stopped(import, problem));
            }

            return;
        }

        _moved();
        Refresh(Stages);
        _announce(current && !IsReviewingMove ? UseText.ImportedKeepingFile(file) : UseText.ImportedIntoStage(file, import.Stage), ToastTone.Success);
    }

    private static string GitWarningFor(DotEnvFileImport import, string file) => import switch
    {
        { Rows.Count: 0 } => string.Empty,
        { IsTracked: true } => UseText.GitTracksFile(file),
        { IsGitUnchecked: true } => UseText.GitUncheckedFile(file),
        _ => string.Empty,
    };

    private bool FinishReview(DotEnvFileImport import)
    {
        if (!ReferenceEquals(_import, import))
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
        _import?.Forget();
        _import = null;
        MoveRows = [];
        GitWarning = string.Empty;
        MoveRefusal = string.Empty;
        ImportKeepCommand.NotifyCanExecuteChanged();
    }

    private static string Stopped(DotEnvFileImport import, string why)
    {
        var file = Shown(Path.GetFileName(import.FilePath));
        var problem = EntryNameSanitizer.SanitizeProse(why, 1024).Text.TrimEnd('.');
        return UseText.ImportStopped(file, import.Stage, problem);
    }

    private static string Shown(string text) => DisplayTextSanitizer.Sanitize(text, 2048).Text;
}
