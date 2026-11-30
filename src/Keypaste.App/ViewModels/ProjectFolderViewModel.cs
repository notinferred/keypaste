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
/// <c>.env</c> to <c>.gitignore</c> and deletes <c>.env</c> only while it holds what was read.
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
        CancelMoveCommand = new RelayCommand(CancelMove, () => IsReviewingMove);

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

    /// <summary>The project's folder, as typed or chosen in the form.</summary>
    [ObservableProperty]
    internal partial string Directory { get; set; } = string.Empty;

    /// <summary>The stage the folder uses, as chosen in the form.</summary>
    [ObservableProperty]
    internal partial string Stage { get; set; } = EnvProfileNames.Default;

    /// <summary>The stages the form offers.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Stages { get; private set; } = [EnvProfileNames.Default];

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

    /// <summary>Whether the banner offers Move into keypaste: the folder's <c>.env</c> holds plain values under names its stage lacks, and Not now was not pressed.</summary>
    internal bool OffersMove => !_dismissed && Scan is { OffersMove: true };

    /// <summary>"Found a .env in this folder with 6 variables that aren't in dev yet."</summary>
    internal string BannerText => Scan is { } scan && Mapping is { } mapping
        ? UseText.FoundDotEnv(scan.NotInStage.Count, EntryNameSanitizer.Sanitize(mapping.Stage).Text)
        : string.Empty;

    /// <summary>Whether the move's review waits for an answer.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginMoveCommand), nameof(ConfirmMoveCommand), nameof(CancelMoveCommand))]
    internal partial bool IsReviewingMove { get; private set; }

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

    /// <summary>Whether <c>.env</c> is deleted once everything else is done; on by default.</summary>
    [ObservableProperty]
    internal partial bool DeleteAfterward { get; set; } = true;

    /// <summary>What deleting the file does not undo: disk blocks, backups and git history.</summary>
    [ObservableProperty]
    internal partial string DeleteWarning { get; private set; } = string.Empty;

    /// <summary>Move into keypaste: reads the folder's <c>.env</c> and shows what moving it does, writing nothing.</summary>
    internal RelayCommand BeginMoveCommand { get; }

    internal RelayCommand ConfirmMoveCommand { get; }

    internal RelayCommand CancelMoveCommand { get; }

    private string MappingsPath => KeypasteHome.ProjectsPath(_session.Home);

    /// <summary>Reads the folder's <c>.env</c> again and offers the stages the project has, after the project reads the vault.</summary>
    internal void Refresh(IReadOnlyList<string> stages)
    {
        Stages = stages.Count > 0 ? stages : [EnvProfileNames.Default];
        Scan = Mapping is { } mapping && System.IO.Directory.Exists(mapping.Directory) && _session.IsUnlocked
            ? FolderEnvScan.Scan(mapping.Directory, _keysOf(mapping.Stage))
            : null;
    }

    /// <summary>Forgets what the folder's file held and what a review read, as a lock does.</summary>
    internal void Forget()
    {
        CancelMove();
        Scan = null;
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
        if (Mapping is not { } mapping || _session.Unlocked is not { } vault)
        {
            _report("The vault is locked. Unlock it, then try again.");
            return;
        }

        var adoption = FolderAdoption.Prepare(vault, mapping.Directory, _project, mapping.Stage, Git);
        _adoption = adoption;
        MoveRefusal = adoption.Refusal is { } refusal ? EntryNameSanitizer.SanitizeProse(refusal, 1024).Text.TrimEnd('.') + ". Nothing was moved." : string.Empty;
        MoveRows = [.. adoption.Rows.Select(row => EnvPastePreviewRow.Of(row, _project))];
        MoveNotes = NotesFor(adoption);
        DeleteWarning = adoption.Repository is { } repository
            ? $"{EnvImportViewModel.OverwriteWarning} It is inside the git repository at {Shown(repository)}, and deleting it does not remove it from git history."
            : EnvImportViewModel.OverwriteWarning;
        DeleteAfterward = true;
        IsReviewingMove = true;
        ConfirmMoveCommand.NotifyCanExecuteChanged();
        _report(null);
    }

    private static List<string> NotesFor(FolderAdoption adoption)
    {
        List<string> notes = [];

        if (adoption.Refusal is not null)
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

        if (adoption.Warnings.HasFlag(FolderAdoptionWarnings.ReferenceFileIgnored))
        {
            notes.Add(Strings.ReferenceFileIsIgnoredByGit);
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
            DeleteAfterward);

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
        _announce(result.Cleanup is SourceCleanup.Deleted ? Strings.MovedIntoKeypasteAndDeleted : Strings.MovedIntoKeypaste, ToastTone.Success);
    }

    private void CancelMove()
    {
        _adoption = null;
        MoveRows = [];
        MoveNotes = [];
        MoveRefusal = string.Empty;
        DeleteWarning = string.Empty;
        IsReviewingMove = false;
        ConfirmMoveCommand.NotifyCanExecuteChanged();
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
