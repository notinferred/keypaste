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
    internal const string FileName = KeptEnvFiles.FileName;

    private readonly IProjectFiles _files;
    private readonly ProjectTableViewModel _table;
    private readonly IVaultFilePicker? _picker;
    private readonly ProjectTableActions _actions;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private bool _disposed;

    internal ProjectFilesViewModel(IProjectFiles files, ProjectTableViewModel table, IVaultFilePicker? picker, ProjectTableActions actions)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(actions);
        _files = files;
        _table = table;
        _picker = picker;
        _actions = actions;
        _files.Changed += OnChanged;
        _table.PropertyChanged += OnTableChanged;
        Changes.Follow(LinkCommand);
        Read();
    }

    private VaultChanges Changes => _table.VaultChanges;

    private bool CanChange => Changes.Allowed;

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
    internal bool NeedsYou => Folders.Any(folder => folder.KeepsFile && IsForYou(folder.Stop));

    /// <summary>Opens the import check on a folder's own file, for an environment to take what it holds.</summary>
    internal Func<string, string, Task> CheckFile { get; init; } = (_, _) => Task.CompletedTask;

    /// <summary>What a screen reader calls the page's tab.</summary>
    internal string PageLabel => NeedsYou ? Strings.OnThisComputerNeedsYou : Strings.OnThisComputer;

    /// <summary>Links a folder the person chooses, and asks whether it keeps a .env.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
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
        || (await _table.MakeAsync().ConfigureAwait(true)
            && Said(await _files.LinkAsync(Project, folder, _table.Environments.First(_table.IsSaved)).ConfigureAwait(true)));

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

        if (folder.Stop is EnvFileStop.ChangedByHand or EnvFileStop.Unreadable)
        {
            await AskHandEditsAsync(folder, environment).ConfigureAwait(true);
            return;
        }

        if (!Said(await _files.HoldAsync(folder.Path, environment).ConfigureAwait(true)))
        {
            return;
        }

        var held = folder.Environment;
        SayWritten(folder.Path, UseText.EnvNowHolds(Shown(environment)), SwapNote(environment), held.Length > 0 ? ToastAction.Undo(() => _ = PutBackAsync()) : null);

        async Task PutBackAsync() => Said(await _files.HoldAsync(folder.Path, held).ConfigureAwait(true));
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
        await _files.FollowAsync().ConfigureAwait(true);
        Read();
        List<ProjectFolder> reached = [.. Folders.Where(folder => folder.KeepsFile && environments.Contains(folder.Environment, StringComparer.Ordinal))];

        if (reached.Find(folder => folder.Stop != EnvFileStop.None) is { } waiting)
        {
            return NoteOf(waiting, string.Empty);
        }

        if (reached.Count == 0)
        {
            return null;
        }

        // With files in several folders, the folders say which were written.
        var updated = Folders.Count(folder => folder.KeepsFile) > 1 ? UseText.EnvUpdatedIn([.. reached.Select(folder => NameOf(folder.Path))]) : Strings.EnvUpdated;
        var keys = reached.SelectMany(folder => TellPrivateKeys(folder) ?? []).Distinct(StringComparer.Ordinal).ToList();
        return new SaveNote(string.Join(' ', ((string?[])[updated, Strings.RestartYourApp, keys.Count > 0 ? UseText.PrivateKeyInIt(Named(keys)) : null]).OfType<string>()));
    }

    /// <summary>How a folder's file was left by something done to it elsewhere, for that notice.</summary>
    /// <param name="folder">The folder's path.</param>
    /// <param name="written">What to say when it is as it should be.</param>
    internal SaveNote? NoteOf(string folder, string written)
    {
        Read();
        return Find(folder) is { KeepsFile: true } held ? NoteOf(held, written) : new SaveNote(written);
    }

    private SaveNote NoteOf(ProjectFolder folder, string written)
    {
        if (folder.Stop == EnvFileStop.None)
        {
            return new SaveNote(TellPrivateKeys(folder) is { } keys ? $"{written} {UseText.PrivateKeyInIt(Named(keys))}" : written);
        }

        var words = folder.Stop switch
        {
            EnvFileStop.ChangedByHand => Strings.EnvWaitsForHandEdit,
            EnvFileStop.LeavesOut when folder.File?.IsBehind != true => Strings.EnvUpdatedWithoutKeys,
            var stop => UseText.EnvWasntUpdatedIn(NameOf(folder.Path), WordsOf(stop)),
        };

        return new SaveNote(words, AnswerTo(folder.Stop) is { } answer
            ? new ToastAction(answer, () => _ = SeeAsync(folder.Path)) { Stands = TimeSpan.FromSeconds(10) }
            : null);
    }

    /// <summary>The private keys that first went into a file, which counts as told once this names them; null when there is none.</summary>
    private IReadOnlyList<string>? TellPrivateKeys(ProjectFolder folder)
    {
        if (folder.File is not { NewPrivateKeys: { Count: > 0 } keys })
        {
            return null;
        }

        _ = _files.ToldOfPrivateKeysAsync(folder);
        return keys;
    }

    /// <summary>Remembers what the page told, as it is left.</summary>
    internal void Leave()
    {
        foreach (var folder in Folders)
        {
            TellPrivateKeys(folder);
        }
    }

    /// <summary>Says something was done to a folder's file only once the file is so; a question it still leaves is asked, and anything else is in its line.</summary>
    private void SayWritten(string path, string said, string? details, ToastAction? undo)
    {
        Read();

        if (Find(path) is { Stop: EnvFileStop.LeavesOut } folder)
        {
            AskWhatIsLeftOut(folder);
        }
        else if (Find(path) is { KeepsFile: true, Stop: EnvFileStop.None })
        {
            _actions.Say(said, details, undo);
        }
    }

    private ProjectFolder? Find(string path) => Folders.FirstOrDefault(folder => PathIdentity.SameFile(folder.Path, path));

    private Task SeeAsync(string path) => !_disposed && Find(path) is { KeepsFile: true, Stop: not EnvFileStop.None } folder ? SettleAsync(folder) : Task.CompletedTask;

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

        Folders = _files.FoldersOf(Project);
        Rows = [.. Folders.Select(RowFor)];
        Tell();
        _ = SeeAgainAsync();
    }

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
