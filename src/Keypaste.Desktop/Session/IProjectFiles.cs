namespace Keypaste.Desktop.Session;

/// <summary>The .env files keypaste keeps in projects' folders on this computer, as a project's screens need them. Every answer that changes something says why it couldn't, or null.</summary>
internal interface IProjectFiles
{
    /// <summary>A folder or its file changed, whoever changed it. Raised on any thread.</summary>
    event EventHandler? Changed;

    /// <summary>The project's folders, in the order they were linked.</summary>
    /// <param name="project">The project.</param>
    IReadOnlyList<ProjectFolder> FoldersOf(string project);

    /// <summary>Links a folder without a .env, or finds it linked already.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder's whole path.</param>
    /// <param name="environment">The environment its app gets.</param>
    Task<string?> LinkAsync(string project, string folder, string environment);

    /// <summary>Unlinks a folder; a file still kept there is left as it is.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    Task<string?> UnlinkAsync(string project, string folder);

    /// <summary>Says a folder that isn't there was moved to another place.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">Where it was.</param>
    /// <param name="moved">Where it is.</param>
    Task<string?> RelinkAsync(string project, string folder, string moved);

    /// <summary>What Git does with a folder's .env, asked before one is written there.</summary>
    /// <param name="folder">The folder.</param>
    Task<EnvFileFacts> LookAsync(string folder);

    /// <summary>Links the folder where it isn't yet, writes its .env from one environment and keeps it up to date from then on.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="environment">The one environment it holds.</param>
    /// <param name="ignoreInGit">Adds it to the folder's .gitignore first.</param>
    Task<string?> KeepAsync(string project, string folder, string environment, bool ignoreInGit);

    /// <summary>Has a folder hold another environment; a kept file is written again whole, so nothing of the last one stays.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="environment">The environment.</param>
    Task<string?> HoldAsync(string project, string folder, string environment);

    /// <summary>Stops keeping a .env and leaves the folder linked.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="removeFile">Removes the file rather than leaving it with the values it has.</param>
    Task<string?> StopAsync(string project, string folder, bool removeFile);

    /// <summary>Links a folder and removes the .env just imported from it. The caller has checked that the file is still what was read.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="environment">The environment its app gets.</param>
    Task<string?> RemoveImportedAsync(string project, string folder, string environment);

    /// <summary>Does what its problem's button says, then writes it: adds it to .gitignore, puts it back or tries again.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    Task<string?> FixAsync(string project, string folder);

    /// <summary>What was changed by hand in a folder's .env.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    Task<IReadOnlyList<HandEdit>> HandEditsAsync(string project, string folder);

    /// <summary>Settles changes made by hand: saves them in the vault, or writes keypaste's values over them.</summary>
    /// <param name="project">The project.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="take">Whether they are saved in the vault.</param>
    Task<string?> SettleAsync(string project, string folder, bool take);

    /// <summary>Brings the files up to date after a save.</summary>
    /// <param name="project">The project saved.</param>
    /// <param name="environments">The environments whose values changed.</param>
    Task<EnvFilesWritten> UpdateAsync(string project, IReadOnlyCollection<string> environments);
}
