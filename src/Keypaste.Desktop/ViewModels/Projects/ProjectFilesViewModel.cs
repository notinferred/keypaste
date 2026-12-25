using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>A project's folders on this computer and the .env keypaste keeps in them, which the page On this computer shows.</summary>
internal sealed partial class ProjectFilesViewModel : ObservableObject, IDisposable
{
    internal const string FileName = ".env";

    private readonly IProjectFiles _files;
    private readonly ProjectTableViewModel _table;
    private readonly ProjectSealViewModel _seal;
    private readonly IVaultFilePicker? _picker;
    private readonly ProjectTableActions _actions;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private bool _disposed;

    internal ProjectFilesViewModel(IProjectFiles files, ProjectTableViewModel table, ProjectSealViewModel seal, IVaultFilePicker? picker, ProjectTableActions actions)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(seal);
        ArgumentNullException.ThrowIfNull(actions);
        _files = files;
        _table = table;
        _seal = seal;
        _picker = picker;
        _actions = actions;
        _files.Changed += OnChanged;
        _table.PropertyChanged += OnTableChanged;
        _seal.PropertyChanged += OnSealChanged;
        Read();
    }

    private string Project => _table.Project;

    [ObservableProperty]
    internal partial IReadOnlyList<ProjectFolder> Folders { get; private set; } = [];

    [ObservableProperty]
    internal partial IReadOnlyList<ProjectFolderRow> Rows { get; private set; } = [];

    internal bool HasFolders => Folders.Count > 0;

    internal bool HasNoFolders => !HasFolders;

    /// <summary>The question about a file that is open, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking), nameof(ShowsHandEdits))]
    internal partial object? Question { get; private set; }

    internal bool IsAsking => Question is not null;

    internal bool ShowsHandEdits => Question is HandEditsViewModel;

    /// <summary>Whether a folder's file has a problem only the person can settle.</summary>
    internal bool NeedsYou => Folders.Any(folder => folder is { KeepsFile: true, Stop: not EnvFileStop.None });

    /// <summary>What a screen reader calls the page's tab.</summary>
    internal string PageLabel => NeedsYou ? Strings.OnThisComputerNeedsYou : Strings.OnThisComputer;

    /// <summary>Links a folder the person chooses, and asks whether it keeps a .env.</summary>
    [RelayCommand]
    internal async Task LinkAsync()
    {
        if (_picker is null || await _picker.PickDotEnvFolderAsync(null).ConfigureAwait(true) is not { } path || _disposed)
        {
            return;
        }

        var folder = Path.GetFullPath(path);

        if (!await LinkAsync(folder).ConfigureAwait(true))
        {
            return;
        }

        if (Folders.FirstOrDefault(held => PathIdentity.SameFile(held.Path, folder)) is { KeepsFile: false } linked)
        {
            await AskKeepAsync(linked).ConfigureAwait(true);
        }
    }

    /// <summary>Links a folder already chosen, unless it is linked, and says whether it is now.</summary>
    internal async Task<bool> LinkAsync(string folder) =>
        Folders.Any(held => PathIdentity.SameFile(held.Path, folder))
        || Said(await _files.LinkAsync(Project, folder, _table.Environments[0]).ConfigureAwait(true));

    /// <summary>Has a folder hold another environment. A change made by hand is settled first.</summary>
    internal async Task HoldAsync(ProjectFolder folder, string environment)
    {
        if (string.Equals(folder.Environment, environment, StringComparison.Ordinal))
        {
            // A switch pressed again must stay chosen.
            Read();
            return;
        }

        _table.EndEdit();

        if (folder.Stop == EnvFileStop.ChangedByHand)
        {
            await AskHandEditsAsync(folder, environment).ConfigureAwait(true);
            return;
        }

        if (!Said(await _files.HoldAsync(Project, folder.Path, environment).ConfigureAwait(true)))
        {
            return;
        }

        var held = folder.Environment;
        _actions.Say(UseText.EnvNowHolds(Shown(environment)), SwapNote(environment), ToastAction.Undo(() => _ = PutBackAsync()));

        async Task PutBackAsync() => Said(await _files.HoldAsync(Project, folder.Path, held).ConfigureAwait(true));
    }

    private string SwapNote(string environment)
    {
        var lacks = _table.NotIn(environment);
        return string.Join(' ', ((string?[])[
            lacks.Count > 0 ? UseText.NotInIt(Named(lacks)) + "." : null,
            IsProduction(environment) ? UseText.SecretsOnThisDisk(Shown(environment)) + "." : null,
            Strings.RestartYourApp]).OfType<string>());
    }

    /// <summary>What a save did to the files it reaches, for its notice.</summary>
    internal async Task<SaveNote?> UpdateAsync(IReadOnlyCollection<string> environments)
    {
        List<ProjectFolder> kept = [.. Folders.Where(folder => folder.KeepsFile)];
        List<ProjectFolder> reached = [.. kept.Where(folder => folder.Stop == EnvFileStop.None && environments.Contains(folder.Environment, StringComparer.Ordinal))];
        var written = await _files.UpdateAsync(Project, environments).ConfigureAwait(true);

        if (written.ChangedByHand is { } waiting)
        {
            return new SaveNote(Strings.EnvWaitsForHandEdit, Folders.Any(folder => folder.Path == waiting)
                ? new ToastAction(Strings.SeeChanges, () => _ = SeeAsync(waiting)) { Stands = TimeSpan.FromSeconds(10) }
                : null);
        }

        return written.Updated switch
        {
            0 => null,

            // With files in several folders, the folders say which were written, unless a login's value reached another project's too.
            var updated when kept.Count > 1 && reached.Count == updated => new SaveNote($"{UseText.EnvUpdatedIn([.. reached.Select(folder => NameOf(folder.Path))])} {Strings.RestartYourApp}"),
            1 => new SaveNote($"{Strings.EnvUpdated} {Strings.RestartYourApp}"),
            var updated => new SaveNote(UseText.EnvFilesUpdated(updated)),
        };
    }

    private Task SeeAsync(string path) => !_disposed && Folders.FirstOrDefault(folder => folder.Path == path) is { } folder ? AskHandEditsAsync(folder, null) : Task.CompletedTask;

    private void OnTableChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(ProjectTableViewModel.Environments))
        {
            Read();
        }
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        if (_context is null || ReferenceEquals(SynchronizationContext.Current, _context))
        {
            Read();
        }
        else
        {
            _context.Post(_ => Read(), null);
        }
    }

    private void Read()
    {
        if (_disposed)
        {
            return;
        }

        var linked = _files.FoldersOf(Project);
        var first = _table.Environments.Count > 0 ? _table.Environments[0] : string.Empty;
        Folders = [.. linked, .. _seal.Folders.Where(allowed => !linked.Any(folder => PathIdentity.SameFile(folder.Path, allowed)))
            .Select(allowed => new ProjectFolder(allowed, first))];
        Rows = [.. Folders.Select(RowFor)];
        Tell();
    }

    private void OnSealChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectSealViewModel.Allowed))
        {
            Read();
        }
    }

    private bool IsLinked(string folder) => _files.FoldersOf(Project).Any(held => PathIdentity.SameFile(held.Path, folder));

    /// <summary>What this computer allowed a folder.</summary>
    private List<FolderAllowance> AllowedIn(string folder) => [.. _seal.Allowed.Where(allow => PathIdentity.SameFile(allow.Folder, folder))];

    private void Tell() => OnPropertyChanged(string.Empty);

    /// <summary>Says a problem, and answers whether there was none.</summary>
    private bool Said(string? problem)
    {
        _actions.Report(problem is null ? null : EntryNameSanitizer.SanitizeProse(problem, 1024).Text);
        return problem is null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _files.Changed -= OnChanged;
        _table.PropertyChanged -= OnTableChanged;
        _seal.PropertyChanged -= OnSealChanged;
        Close();
        Rows = [];
        Folders = [];
    }

    internal static string Shown(string name) => EntryNameSanitizer.Sanitize(name).Text;

    internal static string FileIn(string folder) => ShownPath.Of(Path.Combine(folder, FileName));

    internal static string NameOf(string folder) => Shown(Path.GetFileName(folder.TrimEnd('/', '\\')));

    /// <summary>What a sentence about a .env sets in monospace, and names of its own.</summary>
    internal static string WordsWith(IEnumerable<string> names) => string.Join('|', [FileName, ".gitignore", .. names.Select(Shown)]);

    internal static bool IsProduction(string environment) =>
        environment.StartsWith("prod", StringComparison.OrdinalIgnoreCase) || environment.StartsWith("live", StringComparison.OrdinalIgnoreCase);

    /// <summary>"A, B and 3 more".</summary>
    internal static string Named(IReadOnlyList<string> keys) => UseText.And(keys.Count > 3 ? [.. keys.Take(2).Select(Shown), UseText.More(keys.Count - 2)] : [.. keys.Select(Shown)]);
}
