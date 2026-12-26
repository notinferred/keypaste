using Keypaste.Core.Projects;

namespace Keypaste.Desktop.Session;

/// <summary>The .env files keypaste keeps in projects' folders on this computer, as a project's screens need them. Every answer that changes something says why it couldn't, or null; how the file stands then is in <see cref="FoldersOf"/>.</summary>
internal interface IProjectFiles
{
    /// <summary>A folder or its file changed, whoever changed it. Raised on any thread.</summary>
    event EventHandler? Changed;

    /// <summary>The project's folders, in the order they were linked, as they were last looked at.</summary>
    /// <param name="project">The project.</param>
    IReadOnlyList<ProjectFolder> FoldersOf(string project);

    /// <summary>Links a folder without a .env, or has a linked one go by another environment.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder's whole path.</param>
    /// <param name="environment">The environment its app gets.</param>
    Task<string?> LinkAsync(string project, string folder, string environment);

    /// <summary>Unlinks a folder; a file still kept there is left as it is.</summary>
    /// <param name="folder">The folder.</param>
    Task<EnvFileStopped> UnlinkAsync(string folder);

    /// <summary>Says a folder that isn't there was moved to another place.</summary>
    /// <param name="folder">Where it was.</param>
    /// <param name="moved">Where it is.</param>
    Task<string?> RelinkAsync(string folder, string moved);

    /// <summary>What Git does with a folder's .env, asked before one is written there.</summary>
    /// <param name="folder">The folder.</param>
    Task<EnvFileFacts> LookAsync(string folder);

    /// <summary>Whether the folder's own .env holds something the environment doesn't, which an import takes first.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="environment">The environment.</param>
    Task<bool> NeedsImportAsync(string project, string folder, string environment);

    /// <summary>Links the folder where it isn't yet, writes its .env from one environment and keeps it up to date from then on.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="environment">The one environment it holds.</param>
    /// <param name="keep">What the person was told and chose.</param>
    Task<string?> KeepAsync(string project, string folder, string environment, EnvFileKeep keep);

    /// <summary>Has a kept file hold another environment; it is written again whole, so nothing of the last one stays.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="environment">The environment.</param>
    Task<string?> HoldAsync(string folder, string environment);

    /// <summary>Stops keeping a .env and leaves the folder linked.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="removeFile">Removes the file rather than leaving it with the values it has.</param>
    Task<EnvFileStopped> StopAsync(string folder, bool removeFile);

    /// <summary>Links a folder and removes the .env just imported from it, while it holds what was read and the environment has all of it.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="environment">The environment its app gets.</param>
    /// <param name="read">The hash of what was read.</param>
    Task<string?> RemoveImportedAsync(string project, string folder, string environment, byte[] read);

    /// <summary>Does what its problem's button says, then writes it: adds it to .gitignore, puts it back or tries again.</summary>
    /// <param name="folder">The folder.</param>
    Task<string?> FixAsync(ProjectFolder folder);

    /// <summary>Goes on writing a file though Git takes it as far as the folder said.</summary>
    /// <param name="folder">The folder as it was shown.</param>
    Task<string?> WriteAnywayAsync(ProjectFolder folder);

    /// <summary>Goes on with a file this computer couldn't tell the person chose.</summary>
    /// <param name="folder">The folder as it was shown.</param>
    Task<string?> ConfirmAsync(ProjectFolder folder);

    /// <summary>Goes on without the keys the file can't be given.</summary>
    /// <param name="folder">The folder as it was shown.</param>
    Task<string?> GoWithoutAsync(ProjectFolder folder);

    /// <summary>Writes a file for the programs found in its folder.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="reader">What reads it.</param>
    Task<string?> WriteForAsync(string folder, KeptEnvReader reader);

    /// <summary>Remembers that the person was shown which private keys went into a file.</summary>
    /// <param name="folder">The folder as it was shown.</param>
    Task ToldOfPrivateKeysAsync(ProjectFolder folder);

    /// <summary>What was changed by hand in a folder's .env, or null when nothing is.</summary>
    /// <param name="folder">The folder.</param>
    Task<HandChanges?> HandEditsAsync(string folder);

    /// <summary>Settles the changes made by hand that were shown: saves them in the vault, or writes keypaste's values over them.</summary>
    /// <param name="shown">What was shown; a later edit is asked about again.</param>
    /// <param name="take">Whether they are saved in the vault.</param>
    Task<string?> SettleAsync(HandChanges shown, bool take);

    /// <summary>Finishes once the files were brought up to date with the last save, as far as each could be.</summary>
    Task FollowAsync();
}
