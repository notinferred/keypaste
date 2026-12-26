using Keypaste.Core.Projects;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>Folders and files as a test or a drawing gives them, with nothing on the disk.</summary>
internal sealed class MadeUpProjectFiles : IProjectFiles
{
    private readonly Dictionary<string, List<ProjectFolder>> _folders = new(StringComparer.Ordinal);

    public event EventHandler? Changed;

    /// <summary>What the next <see cref="LookAsync"/> answers.</summary>
    internal Func<string, EnvFileFacts> Facts { get; set; } = _ => default;

    /// <summary>What the next <see cref="HandEditsAsync"/> answers.</summary>
    internal Func<string, HandChanges?> Edits { get; set; } = _ => new HandChanges([new HandEdit("MADE_UP") { Value = "made-up" }]) { Environment = "dev" };

    /// <summary>What each change waits for, as a write to the disk would keep it waiting.</summary>
    internal Task Writing { get; set; } = Task.CompletedTask;

    /// <summary>What happens as a project's folders are asked for, which is between a page's reading of its table and of its notices.</summary>
    internal Action Asked { get; set; } = () => { };

    public IReadOnlyList<ProjectFolder> FoldersOf(string project)
    {
        Asked();
        return _folders.TryGetValue(project, out var folders) ? [.. folders] : [];
    }

    /// <summary>Puts a project's folders as they are given.</summary>
    internal void Set(string project, params IEnumerable<ProjectFolder> folders)
    {
        _folders[project] = [.. folders];
        Tell();
    }

    public Task<string?> LinkAsync(string project, string folder, string environment)
    {
        if (!Of(project).Exists(held => Is(held, folder)))
        {
            Of(project).Add(new ProjectFolder(folder, environment));
        }

        Tell();
        return Task.FromResult<string?>(null);
    }

    public Task<EnvFileStopped> UnlinkAsync(string folder)
    {
        foreach (var folders in _folders.Values)
        {
            folders.RemoveAll(held => Is(held, folder));
        }

        Tell();
        return Task.FromResult(new EnvFileStopped(null, []));
    }

    public Task<string?> RelinkAsync(string folder, string moved) => ChangeAsync(folder, held => held with { Path = moved, Stop = EnvFileStop.None });

    public Task<EnvFileFacts> LookAsync(string folder) => Task.FromResult(Facts(folder));

    public Task<bool> NeedsImportAsync(string project, string folder, string environment) => Task.FromResult(false);

    public async Task<string?> KeepAsync(string project, string folder, string environment, EnvFileKeep keep)
    {
        await LinkAsync(project, folder, environment).ConfigureAwait(true);
        return await ChangeAsync(folder, held => held with { Environment = environment, KeepsFile = true, Stop = EnvFileStop.None }).ConfigureAwait(true);
    }

    public Task<string?> HoldAsync(string folder, string environment) => ChangeAsync(folder, held => held with { Environment = environment });

    public async Task<EnvFileStopped> StopAsync(string folder, bool removeFile) =>
        new(await ChangeAsync(folder, held => held with { KeepsFile = false, Stop = EnvFileStop.None }).ConfigureAwait(true), []);

    public async Task<string?> RemoveImportedAsync(string project, string folder, string environment, byte[] read)
    {
        await LinkAsync(project, folder, environment).ConfigureAwait(true);
        return (await StopAsync(folder, removeFile: true).ConfigureAwait(true)).Problem;
    }

    public Task<string?> FixAsync(ProjectFolder folder) => SettledAsync(folder.Path);

    public Task<string?> WriteAnywayAsync(ProjectFolder folder) => SettledAsync(folder.Path);

    public Task<string?> ConfirmAsync(ProjectFolder folder) => SettledAsync(folder.Path);

    public Task<string?> GoWithoutAsync(ProjectFolder folder) => SettledAsync(folder.Path);

    public Task<string?> WriteForAsync(string folder, KeptEnvReader reader) => SettledAsync(folder);

    public Task ToldOfPrivateKeysAsync(ProjectFolder folder) => Task.CompletedTask;

    public Task<HandChanges?> HandEditsAsync(string folder) => Task.FromResult(
        _folders.Values.SelectMany(held => held).Any(held => Is(held, folder) && held.Stop is EnvFileStop.ChangedByHand or EnvFileStop.Unreadable) ? Edits(folder) : null);

    public Task<string?> SettleAsync(HandChanges shown, bool take) =>
        SettledAsync(_folders.Values.SelectMany(held => held).First(held => held.Stop is EnvFileStop.ChangedByHand or EnvFileStop.Unreadable).Path);

    public Task FollowAsync() => Task.CompletedTask;

    private static bool Is(ProjectFolder held, string folder) => string.Equals(held.Path, folder, StringComparison.Ordinal);

    private List<ProjectFolder> Of(string project)
    {
        if (!_folders.TryGetValue(project, out var folders))
        {
            _folders[project] = folders = [];
        }

        return folders;
    }

    private Task<string?> SettledAsync(string folder) => ChangeAsync(folder, held => held with { Stop = EnvFileStop.None });

    private async Task<string?> ChangeAsync(string folder, Func<ProjectFolder, ProjectFolder> change)
    {
        await Writing.ConfigureAwait(true);

        foreach (var folders in _folders.Values)
        {
            if (folders.FindIndex(held => Is(held, folder)) is >= 0 and var at)
            {
                folders[at] = change(folders[at]);
            }
        }

        Tell();
        return null;
    }

    private void Tell() => Changed?.Invoke(this, EventArgs.Empty);
}
