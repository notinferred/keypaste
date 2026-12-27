using Keypaste.Core.Projects;

namespace Keypaste.Desktop.Session;

/// <summary>A folder on this computer that a project's code is in, and the .env keypaste may keep there.</summary>
/// <param name="Path">The folder's whole path.</param>
/// <param name="Environment">The environment its .env holds, or held last; empty when that is gone from the vault.</param>
internal sealed record ProjectFolder(string Path, string Environment)
{
    /// <summary>Whether keypaste writes the .env and keeps it up to date.</summary>
    internal bool KeepsFile { get; init; }

    internal EnvFileStop Stop { get; init; }

    /// <summary>How the .env stands, or null while none is kept.</summary>
    internal KeptEnvState? File { get; init; }

    /// <summary>Whether a .env that was to go when keypaste closed is back in its place.</summary>
    internal bool IsBack { get; init; }

    /// <summary>The folders beside the .env that hold one that came out of its place, while none is kept.</summary>
    internal IReadOnlyList<string> Copies { get; init; } = [];

    /// <summary>A linked folder as the screens show it.</summary>
    internal static ProjectFolder Of(KeptEnvFolder folder) => folder.File is not { } file
        ? new ProjectFolder(folder.Path, folder.Stage ?? string.Empty) { Stop = folder.IsThere ? EnvFileStop.None : EnvFileStop.FolderGone, IsBack = folder.IsBack, Copies = folder.Copies }
        : new ProjectFolder(folder.Path, file.Stage ?? folder.Stage ?? string.Empty) { KeepsFile = true, Stop = StopOf(file), File = file, IsBack = folder.IsBack };

    private static EnvFileStop StopOf(KeptEnvState file) => file.Status switch
    {
        KeptEnvStatus.UpToDate => EnvFileStop.None,
        KeptEnvStatus.ChangedByHand => EnvFileStop.ChangedByHand,
        KeptEnvStatus.Unreadable => EnvFileStop.Unreadable,
        KeptEnvStatus.Removed => EnvFileStop.FileDeleted,
        KeptEnvStatus.StageGone => EnvFileStop.EnvironmentGone,
        KeptEnvStatus.GitWouldCommit => file.Git switch
        {
            KeptEnvGit.Tracked => EnvFileStop.GitSavesIt,
            KeptEnvGit.Unknown => EnvFileStop.GitCantSay,
            _ => EnvFileStop.NotIgnored,
        },
        KeptEnvStatus.Waiting => EnvFileStop.Waiting,
        KeptEnvStatus.NotConfirmed => EnvFileStop.NotConfirmed,
        KeptEnvStatus.LeavesOut => EnvFileStop.LeavesOut,
        KeptEnvStatus.NotKept => EnvFileStop.NotKept,
        _ => file.Problem == KeptEnvDiskProblem.FolderGone ? EnvFileStop.FolderGone : EnvFileStop.CannotWrite,
    };
}
