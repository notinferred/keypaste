using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using Keypaste.Cli.Styling;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Infrastructure;

namespace Keypaste.Cli.Commands;

/// <summary>The project verbs: <c>keypaste project &lt;command&gt;</c>.</summary>
internal static class ProjectCommand
{
    internal static Verb Command { get; } = new(
        "project",
        "list, show, set, import, export and compare a project's variables\n\n"
            + "a variable is a field of an item tagged env:<project> (the dev stage) or env:<project>:<stage>, "
            + "editable in KeePassXC. set and import write a new one on --entry, or as its own item "
            + "env/<project>/<KEY>, created tagged. with no project named, the one the nearest sealed .env.keypaste names is used. "
            + "to read a value: `keypaste get <item> --field <KEY> --reveal`")
    {
        ProjectListCommand.List, ProjectListCommand.Show, ProjectSetCommand.Command, ProjectRemoveCommand.Command,
        ProjectImportCommand.Command, ProjectExportCommand.Command, ProjectDiffCommand.Command, ProjectTagCommand.Tag, ProjectTagCommand.Untag,
        ProjectUseCommand.Command,
    };

    /// <summary>The stage a command line names with <c>--stage</c>, or with its former name <c>--profile</c>, or null.</summary>
    internal static string? NamedStage(ParseResult line) => line.GetValue(CliOptions.Stage) ?? line.GetValue(CliOptions.FormerProfile);

    /// <summary>The stage a command line names, <c>dev</c> when it names none.</summary>
    /// <returns>False with the reason when the name is not one keypaste resolves, or it is named twice.</returns>
    internal static bool TryStage(ParseResult line, out string stage, out string error)
    {
        if (line.GetValue(CliOptions.Stage) is not null && line.GetValue(CliOptions.FormerProfile) is not null)
        {
            stage = EnvProfileNames.Default;
            error = $"{CliOptions.FormerProfile.Name} is {CliOptions.Stage.Name}'s former name; pass {CliOptions.Stage.Name} alone";
            return false;
        }

        stage = NamedStage(line) ?? EnvProfileNames.Default;
        return EnvProfileNames.IsValid(stage, out error);
    }

    /// <summary>The project a command line names, else the one the nearest <c>.env.keypaste</c> at or above the working folder names.</summary>
    /// <param name="context">Where the working folder and the home folder come from.</param>
    /// <param name="named">The project the command line names, or null.</param>
    /// <param name="project">
    /// The project, when this returns true: as named, or as the file's project line spells it, which nothing uses until <see cref="TryVerified"/>
    /// reads it from the vault, or the keypaste app holding the vault reads it from the file it verifies (<see cref="OwnerRoute.Folder"/>).
    /// </param>
    /// <param name="folder">The folder's file when the project came from it, else null.</param>
    /// <param name="error">Why none, in words the verb prefixes.</param>
    /// <returns>False when none is named and no file with a project line is found.</returns>
    /// <remarks>Nothing under the file's project line is read here; the verb uses the project only once <see cref="TryVerified"/> checks the seal.</remarks>
    internal static bool TryProject(
        CliContext context,
        string? named,
        [NotNullWhen(true)] out string? project,
        out FolderProject? folder,
        out string error)
    {
        folder = null;
        project = named;
        error = string.Empty;

        if (project is not null)
        {
            return true;
        }

        if (!TryFolderProject(context, out folder, out error))
        {
            return false;
        }

        project = folder.File.ProjectHint;
        return true;
    }

    /// <summary>The nearest <c>.env.keypaste</c> at or above the working folder, stopping at the repository's root or home, read as far as its project line.</summary>
    /// <param name="context">Where the working folder and the home folder come from.</param>
    /// <param name="folder">The file, when this returns true.</param>
    /// <param name="error">Why none, in words the verb prefixes.</param>
    /// <param name="noFile">What to add when there is no file.</param>
    /// <returns>False when there is no file, it cannot be read, or it names no project.</returns>
    internal static bool TryFolderProject(CliContext context, [NotNullWhen(true)] out FolderProject? folder, out string error, string noFile = NameAProject)
    {
        folder = null;

        if (EnvFileDiscovery.Find(context.WorkingDirectory, RunCommand.HomeOf(context)) is not { } found)
        {
            error = $"no {EnvReferenceFile.FileName} at or above this folder names a project; {noFile}";
            return false;
        }

        if (!EnvFileDiscovery.TryRead(found, out var bytes, out var problem))
        {
            error = $"{problem}; name a project";
            return false;
        }

        switch (SealedEnvFile.TryRead(bytes, out var file, out problem))
        {
            case SealedEnvFileRead.Refused:
                error = $"{found.Path} cannot be used: {problem}; name a project";
                return false;

            case SealedEnvFileRead.NoHeader:
                error = $"{found.Path} names no project; name one, or give the file its project line with `keypaste project use <project>` in {found.Folder}, after `keypaste lock` if the app has the vault unlocked";
                return false;
        }

        folder = new FolderProject(found, file!, bytes);
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Checks the seal of the folder's file in the open vault and this computer's Yes for the folder and, when both hold, gives the project
    /// as the vault names it.
    /// </summary>
    /// <param name="context">Where the home folder comes from.</param>
    /// <param name="vaultPath">The vault's file, whose folder allows are read.</param>
    /// <param name="vault">The open vault.</param>
    /// <param name="folder">The folder's file, or null when the project was named, which passes unchanged.</param>
    /// <param name="named">The project as <see cref="TryProject"/> gave it.</param>
    /// <param name="project">The project: <paramref name="named"/> when named, else its name in the vault.</param>
    /// <param name="error">Why the file cannot name the project, in words the verb prefixes.</param>
    /// <returns>False when the seal does not verify, the project is not in this vault, or this computer has not allowed the folder.</returns>
    /// <remarks>A copied sealed file still verifies, so only the folder's Yes keeps a cloned repository from choosing another of the person's projects (T-76).</remarks>
    internal static bool TryVerified(CliContext context, string vaultPath, Vault vault, FolderProject? folder, string named, out string project, out string error)
    {
        project = named;
        error = string.Empty;

        if (folder is null)
        {
            return true;
        }

        if (folder.File.TryVerify(vault, out var verified, out var problem) != EnvSealCheck.Verified || verified!.ProjectIn(vault) is not { } record)
        {
            error = $"{folder.Found.Path} cannot name the project: {problem.TrimEnd('.')}; seal it with `keypaste project use`, or name a project";
            return false;
        }

        var keypasteHome = context.Environment.Get(KeypasteHome.EnvironmentVariable);
        var allows = FolderAllowances.For(keypasteHome, VaultIdentity.Of(KeypasteHome.Resolve(keypasteHome), vaultPath), () => vault, _ => new AgentSave(AgentSaveOutcome.Refused, "a project verb keeps no Yes"));

        if (!allows.Allows(folder.Found.Folder, verified.ProjectId))
        {
            error = $"{FolderAllowPrompt.ShownFolder(folder.Found.Folder, RunCommand.HomeOf(context))} uses project {EditLines.Named(record.Name)}, which this computer has not allowed yet; " +
                "name the project, or allow the folder by running `keypaste run` there in a terminal";
            return false;
        }

        project = record.Name;
        return true;
    }

    /// <summary>A done line's detail, <c> · &lt;project&gt;/&lt;stage&gt;</c>, when the folder's file chose the project, so a write never lands in a project unsaid; else empty.</summary>
    internal static string FolderDetail(CliContext context, FolderProject? folder, string project, string stage) =>
        folder is null ? string.Empty : $" {context.ConsoleStyle.Glyph(context.Stderr, Mark.Dot)} {EditLines.Named(project)}/{stage}";

    /// <summary>What a verb that could not infer a project asks for.</summary>
    internal const string NameAProject = "name a project, as in: keypaste run --stage dev acme-api -- npm start";
}

/// <summary>The <c>.env.keypaste</c> a project verb found nearest the working folder, its project named by its project line until the vault checks its seal.</summary>
/// <param name="Found">The file and its folder.</param>
/// <param name="File">The file, read as far as its project line.</param>
/// <param name="Bytes">The file exactly as read, which the keypaste app verifies when it holds the vault.</param>
internal sealed record FolderProject(DiscoveredEnvFile Found, SealedEnvFile File, byte[] Bytes);
