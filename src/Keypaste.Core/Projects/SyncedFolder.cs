namespace Keypaste.Core.Projects;

/// <summary>Whether a folder's path says that a service copies it to other computers, read from the path alone.</summary>
/// <remarks>
/// It finds the folders these services make themselves. It misses a folder one was only pointed at, such as Desktop and Documents in
/// iCloud Drive on a Mac, so nothing found is never said to mean the folder isn't synced.
/// </remarks>
public static class SyncedFolder
{
    private static readonly (string Folder, string Service)[] _named =
    [
        ("Mobile Documents", "iCloud Drive"),
        ("iCloudDrive", "iCloud Drive"),
        ("Dropbox", "Dropbox"),
        ("OneDrive", "OneDrive"),
        ("GoogleDrive", "Google Drive"),
        ("Google Drive", "Google Drive"),
        ("My Drive", "Google Drive"),
    ];

    /// <summary>The service whose folder this is in.</summary>
    /// <param name="folder">The folder's canonical path.</param>
    /// <returns>The service's name, or null when the path names none.</returns>
    public static string? Of(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);

        var parts = folder.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // A service adds an account or a company to its folder's name: after a dash where macOS keeps them together, otherwise as "Name - Company" or "Name (Company)".
        var together = parts.Contains("CloudStorage", StringComparer.Ordinal);
        return parts
            .SelectMany(part => _named.Where(known => string.Equals(part, known.Folder, StringComparison.OrdinalIgnoreCase)
                || (together && part.StartsWith(known.Folder + "-", StringComparison.OrdinalIgnoreCase))
                || part.StartsWith(known.Folder + " (", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith(known.Folder + " - ", StringComparison.OrdinalIgnoreCase)))
            .Select(known => known.Service)
            .FirstOrDefault();
    }
}
