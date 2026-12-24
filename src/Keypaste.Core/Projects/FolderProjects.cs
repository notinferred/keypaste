using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Approval;

namespace Keypaste.Core.Projects;

/// <summary>Reads which project a folder's <c>.env.keypaste</c> names, for a command that names none and asks nobody.</summary>
public static class FolderProjects
{
    /// <summary>The project of a file whose seal holds in this vault, in a folder this computer allowed for it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="folders">The folders this computer allowed for its projects.</param>
    /// <param name="folder">The folder holding the file.</param>
    /// <param name="file">The file, read as far as its project line.</param>
    /// <param name="home">The person's home folder, written <c>~</c>, or null.</param>
    /// <param name="project">The project by its name in the vault, when this returns true.</param>
    /// <param name="error">Why the file cannot name the project, in words a command prefixes; otherwise empty.</param>
    /// <returns>False when the seal does not hold, the project is not in this vault, or this computer has not allowed the folder.</returns>
    /// <remarks>A copied sealed file still verifies, so only the folder's Yes keeps a cloned repository from choosing another of the person's projects (T-76).</remarks>
    public static bool TryName(Vault vault, FolderAllowances folders, string folder, SealedEnvFile file, string? home, [NotNullWhen(true)] out string? project, out string error)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(file);

        project = null;

        if (file.TryVerify(vault, out var verified, out var problem) != EnvSealCheck.Verified || verified!.ProjectIn(vault) is not { } record)
        {
            error = $"{Path.Combine(folder, EnvReferenceFile.FileName)} cannot name the project: {problem.TrimEnd('.')}; seal it with `keypaste project use`, or name a project";
            return false;
        }

        if (!folders.Allows(folder, verified.ProjectId))
        {
            error = $"{FolderAllowPrompt.ShownFolder(folder, home)} uses project {EntryNameSanitizer.Sanitize(record.Name).Text}, which this computer has not allowed yet; "
                + "name the project, or allow the folder with `keypaste project use` there";
            return false;
        }

        project = record.Name;
        error = string.Empty;
        return true;
    }
}
