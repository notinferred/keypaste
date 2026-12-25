namespace Keypaste.Desktop.Session;

/// <summary>Remembers what the screens ask of <see cref="IProjectFiles"/> until the app closes. It writes nothing on the disk: it stands where the engine that does will be.</summary>
internal sealed class ProjectFilesStandIn : IProjectFiles
{
    private readonly Dictionary<string, List<ProjectFolder>> _folders = new(StringComparer.Ordinal);

    public event EventHandler? Changed;

    /// <summary>What the next <see cref="LookAsync"/> answers.</summary>
    internal Func<string, EnvFileFacts> Facts { get; set; } = _ => default;

    /// <summary>What the next <see cref="HandEditsAsync"/> answers.</summary>
    internal Func<string, IReadOnlyList<HandEdit>> Edits { get; set; } = _ => [];

    /// <summary>What each change waits for, as a write to the disk would keep it waiting.</summary>
    internal Task Writing { get; set; } = Task.CompletedTask;

    public IReadOnlyList<ProjectFolder> FoldersOf(string project) => _folders.TryGetValue(project, out var folders) ? [.. folders] : [];

    /// <summary>Puts a project's folders as they are given.</summary>
    internal void Set(string project, params IEnumerable<ProjectFolder> folders)
    {
        _folders[project] = [.. folders];
        Tell();
    }

    public Task<string?> LinkAsync(string project, string folder, string environment)
    {
        if (Find(project, folder) is null)
        {
            Of(project).Add(new ProjectFolder(folder, environment));
        }

        return Told();
    }

    public Task<string?> UnlinkAsync(string project, string folder)
    {
        Of(project).RemoveAll(held => Is(held, folder));
        return Told();
    }

    public Task<string?> RelinkAsync(string project, string folder, string moved) =>
        Change(project, folder, held => held with { Path = moved, Stop = EnvFileStop.None });

    public Task<EnvFileFacts> LookAsync(string folder) => Task.FromResult(Facts(folder));

    public Task<string?> KeepAsync(string project, string folder, string environment, bool ignoreInGit)
    {
        if (Find(project, folder) is null)
        {
            Of(project).Add(new ProjectFolder(folder, environment));
        }

        return Change(project, folder, held => held with { Environment = environment, KeepsFile = true, Stop = EnvFileStop.None });
    }

    public Task<string?> HoldAsync(string project, string folder, string environment) => Change(project, folder, held => held with { Environment = environment });

    public Task<string?> StopAsync(string project, string folder, bool removeFile) =>
        Change(project, folder, held => held with { KeepsFile = false, Stop = EnvFileStop.None });

    public async Task<string?> RemoveImportedAsync(string project, string folder, string environment)
    {
        await LinkAsync(project, folder, environment).ConfigureAwait(false);
        return await StopAsync(project, folder, removeFile: true).ConfigureAwait(false);
    }

    public Task<string?> FixAsync(string project, string folder) => Change(project, folder, held => held with { Stop = EnvFileStop.None });

    public Task<IReadOnlyList<HandEdit>> HandEditsAsync(string project, string folder) => Task.FromResult(Edits(folder));

    public Task<string?> SettleAsync(string project, string folder, bool take) => FixAsync(project, folder);

    public Task<EnvFilesWritten> UpdateAsync(string project, IReadOnlyCollection<string> environments)
    {
        var reached = FoldersOf(project).Where(folder => folder.KeepsFile && environments.Contains(folder.Environment, StringComparer.Ordinal)).ToList();
        return Task.FromResult(new EnvFilesWritten(
            reached.Count(folder => folder.Stop == EnvFileStop.None),
            reached.Find(folder => folder.Stop == EnvFileStop.ChangedByHand)?.Path));
    }

    private static bool Is(ProjectFolder held, string folder) => string.Equals(held.Path, folder, StringComparison.Ordinal);

    private List<ProjectFolder> Of(string project)
    {
        if (!_folders.TryGetValue(project, out var folders))
        {
            _folders[project] = folders = [];
        }

        return folders;
    }

    private ProjectFolder? Find(string project, string folder) => Of(project).Find(held => Is(held, folder));

    private async Task<string?> Change(string project, string folder, Func<ProjectFolder, ProjectFolder> change)
    {
        await Writing.ConfigureAwait(true);
        var folders = Of(project);

        if (folders.FindIndex(held => Is(held, folder)) is >= 0 and var at)
        {
            folders[at] = change(folders[at]);
        }

        Tell();
        return null;
    }

    private Task<string?> Told()
    {
        Tell();
        return Task.FromResult<string?>(null);
    }

    private void Tell() => Changed?.Invoke(this, EventArgs.Empty);
}
