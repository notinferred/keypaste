using Keypaste.Core.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// What a person is shown the first time a run, the shell hook or an agent's run uses a folder on this computer: the folder, the
/// project its verified <c>.env.keypaste</c> names, the seal and the stage it loads. Its one allow is Allow this folder.
/// </summary>
/// <remarks>
/// The Yes is consent that this folder uses this project, kept on this computer; it releases no value, since every run and the hook
/// still ask as their rules say. A file copied from a folder this computer allowed says so, since its seal is good but the folder
/// is not the one the person allowed.
/// </remarks>
public sealed record FolderAllowPrompt
{
    /// <summary>The folder holding the file, sanitized, with the home folder written <c>~</c>.</summary>
    public required string Folder { get; init; }

    /// <summary>The project the verified file's ID names, by its name now, sanitized.</summary>
    public required string Project { get; init; }

    /// <summary>The ID of the key that sealed the file.</summary>
    public required string KeyId { get; init; }

    /// <summary>The stage the request loads: <c>dev</c> unless the person chose another.</summary>
    public required string Stage { get; init; }

    /// <summary>Another folder this computer allowed for the project, sanitized, when this file looks copied from it; otherwise null.</summary>
    public string? AllowedElsewhere { get; init; }

    /// <summary>The vault a folder's file releases the set from when it is not the vault the request named, sanitized; otherwise null.</summary>
    public string? ReleasedFrom { get; init; }

    /// <summary>Who is asking: <c>keypaste run</c>, the hook, or an agent's run, and the app it runs in.</summary>
    public RequesterIdentity Identity { get; init; } = new(EnvReleasePrompt.RunnerName, null);

    /// <summary>Builds the prompt.</summary>
    /// <param name="folder">The folder holding the file, as the requester gave it.</param>
    /// <param name="project">The project's name now.</param>
    /// <param name="keyId">The key that sealed the file.</param>
    /// <param name="stage">The stage loaded.</param>
    /// <param name="allowedElsewhere">Another folder allowed for the project, or null.</param>
    /// <param name="home">The person's home folder, written <c>~</c>, or null.</param>
    /// <returns>A prompt safe for any channel to render.</returns>
    public static FolderAllowPrompt For(string folder, string project, string keyId, string stage, string? allowedElsewhere, string? home)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(keyId);
        ArgumentNullException.ThrowIfNull(stage);

        return new FolderAllowPrompt
        {
            Folder = ShownFolder(folder, home),
            Project = EntryNameSanitizer.Sanitize(project).Text,
            KeyId = DisplayTextSanitizer.Sanitize(keyId, 16).Text,
            Stage = EntryNameSanitizer.Sanitize(stage).Text,
            AllowedElsewhere = allowedElsewhere is null ? null : ShownFolder(allowedElsewhere, home),
        };
    }

    /// <summary>A folder on one line, with the home folder written <c>~</c>, as every folder prompt shows it.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="home">The person's home folder, or null.</param>
    /// <returns>The folder as shown.</returns>
    public static string ShownFolder(string folder, string? home)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var shown = Under(folder, home) ?? (home is { Length: > 0 } ? Under(PathIdentity.Canonical(folder), PathIdentity.Canonical(home)) : null) ?? folder;

        return DisplayTextSanitizer.Sanitize(shown.Replace('\n', '\0').Replace('\r', '\0').Replace('\t', '\0'), EnvRequestRules.MaximumDirectoryLength).Text;
    }

    /// <summary>The folder written from <c>~</c> when it is the home folder or under it, else null.</summary>
    private static string? Under(string folder, string? home)
    {
        if (home is not { Length: > 0 })
        {
            return null;
        }

        var root = Path.TrimEndingDirectorySeparator(home);
        return string.Equals(folder, root, PathIdentity.Comparison) || folder.StartsWith(root + Path.DirectorySeparatorChar, PathIdentity.Comparison)
            ? "~" + folder[root.Length..]
            : null;
    }
}
