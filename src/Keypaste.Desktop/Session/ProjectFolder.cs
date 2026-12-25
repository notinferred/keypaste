namespace Keypaste.Desktop.Session;

/// <summary>A folder on this computer that a project's code is in, and the .env keypaste may keep there.</summary>
/// <param name="Path">The folder's whole path.</param>
/// <param name="Environment">The environment its .env holds, or held last.</param>
internal sealed record ProjectFolder(string Path, string Environment)
{
    /// <summary>Whether keypaste writes the .env and keeps it up to date.</summary>
    internal bool KeepsFile { get; init; }

    internal EnvFileStop Stop { get; init; }
}
