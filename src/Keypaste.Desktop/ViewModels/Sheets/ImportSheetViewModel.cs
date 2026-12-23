using Keypaste.Core;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Sheets;

/// <summary>
/// The import sheet (DESIGN 204): what kind of file comes in and which file, before the KeePass dialog, the export's review or the
/// <c>.env</c>'s review opens.
/// </summary>
/// <remarks>
/// It reads nothing itself: Continue hands the chosen file to the shell, which opens it as a KeePass database or as the export a
/// reader recognizes, whichever of those was chosen, since another app's export holds every secret readable and the kind decides only
/// that warning. A <c>.env</c> names no project, so the person names it here and its stage in the review; none is assumed when there
/// are several.
/// </remarks>
internal sealed partial class ImportSheetViewModel : ObservableObject
{
    private readonly ImportPickers _pick;
    private readonly ImportDestinations _open;
    private readonly Action _close;

    /// <param name="vault">The vault the items come into, by name.</param>
    /// <param name="projects">The vault's projects, by name.</param>
    /// <param name="project">The project in view, or null.</param>
    /// <param name="pick">The system's file pickers, each answering null when cancelled.</param>
    /// <param name="open">Opens the chosen file in what imports it.</param>
    /// <param name="close">Closes the sheet.</param>
    internal ImportSheetViewModel(string vault, IReadOnlyList<string> projects, string? project, ImportPickers pick, ImportDestinations open, Action close)
    {
        Sub = UseText.ItemsComeInto(vault);
        Projects = projects;
        Project = projects.Count == 1 ? projects[0] : project;
        _pick = pick;
        _open = open;
        _close = close;
    }

    /// <summary>"Items come into the Personal vault."</summary>
    internal string Sub { get; }

    /// <summary>The kind of file chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsKeePass), nameof(IsExport), nameof(IsDotEnv), nameof(WarnsPlaintext), nameof(ChoosesProject), nameof(NamesProject))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    internal partial ImportKind Kind { get; set; }

    internal bool IsKeePass
    {
        get => Kind is ImportKind.KeePass;
        set => Choose(ImportKind.KeePass, value);
    }

    internal bool IsExport
    {
        get => Kind is ImportKind.Export;
        set => Choose(ImportKind.Export, value);
    }

    internal bool IsDotEnv
    {
        get => Kind is ImportKind.DotEnv;
        set => Choose(ImportKind.DotEnv, value);
    }

    /// <summary>The file chosen, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileShown), nameof(HasFile), nameof(ChoosesProject), nameof(NamesProject))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    internal partial string File { get; set; } = string.Empty;

    internal bool HasFile => File.Length > 0;

    /// <summary>The file as the sheet shows it, inert.</summary>
    internal string FileShown => HasFile ? DisplayTextSanitizer.Sanitize(File).Text : Strings.NoFileChosen;

    /// <summary>Whether the plaintext warning shows: an export is chosen, and it holds every secret readable.</summary>
    internal bool WarnsPlaintext => IsExport;

    /// <summary>The projects a <c>.env</c> can go into.</summary>
    internal IReadOnlyList<string> Projects { get; }

    /// <summary>The project the <c>.env</c> goes into: one chosen from <see cref="Projects"/>, or the name typed for the vault's first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectProblem), nameof(HasProjectProblem))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    internal partial string? Project { get; set; }

    internal bool ChoosesProject => GoesIntoProject && Projects.Count > 0;

    /// <summary>Whether the vault has no project yet, so the sheet asks for the first one's name.</summary>
    internal bool NamesProject => GoesIntoProject && Projects.Count == 0;

    /// <summary>Why the name typed can't name a project, or null.</summary>
    internal string? ProjectProblem =>
        !string.IsNullOrWhiteSpace(Project) && !EnvConvention.IsValidProject(Project, out var invalid) ? UseText.ProjectNameRefused(Project, invalid) : null;

    internal bool HasProjectProblem => ProjectProblem is not null;

    private bool GoesIntoProject => IsDotEnv && !File.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

    private bool CanContinue => HasFile && (!GoesIntoProject || (!string.IsNullOrWhiteSpace(Project) && !HasProjectProblem));

    // A radio button also reports being let go, which says nothing about the one chosen in its place.
    private void Choose(ImportKind kind, bool chosen)
    {
        if (chosen)
        {
            Kind = kind;
        }
    }

    /// <summary>Choose…: the system's picker, the <c>.env</c>'s showing hidden files.</summary>
    [RelayCommand]
    private async Task ChooseAsync()
    {
        if (await (IsDotEnv ? _pick.DotEnv() : _pick.Import()).ConfigureAwait(true) is { } path)
        {
            File = path;
        }
    }

    /// <summary>Continue: the chosen file opens in what imports it.</summary>
    [RelayCommand(CanExecute = nameof(CanContinue))]
    private void Continue()
    {
        var (file, project) = (File, GoesIntoProject ? Project : null);
        _close();

        if (project is null)
        {
            _open.Import(file);
        }
        else
        {
            _open.DotEnv(project, file);
        }
    }

    [RelayCommand]
    private void Cancel() => _close();
}
