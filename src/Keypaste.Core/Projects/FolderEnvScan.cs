namespace Keypaste.Core.Projects;

/// <summary>The <c>.env</c> files a folder holds, by path; none is read.</summary>
public static class FolderEnvScan
{
    /// <summary>The file a project folder's plain values are in.</summary>
    public const string DotEnvName = ".env";

    /// <summary>The <c>.env</c> files a folder holds: <c>.env</c> first, then its <c>.env.&lt;name&gt;</c> variants by name, never <c>.env.keypaste</c>, which keypaste 1.0 wrote and which holds no values.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>Their full paths; none when the folder is missing or unreadable.</returns>
    public static IReadOnlyList<string> Candidates(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        try
        {
            return
            [
                .. Directory.EnumerateFiles(folder, DotEnvName + "*", SearchOption.TopDirectoryOnly)
                    .Where(path => Path.GetFileName(path) is var name
                        && (string.Equals(name, DotEnvName, StringComparison.Ordinal) || name.StartsWith(DotEnvName + ".", StringComparison.Ordinal))
                        && !string.Equals(name, ".env.keypaste", StringComparison.Ordinal))
                    .OrderBy(path => string.Equals(Path.GetFileName(path), DotEnvName, StringComparison.Ordinal) ? 0 : 1)
                    .ThenBy(path => Path.GetFileName(path), StringComparer.Ordinal),
            ];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }
}
