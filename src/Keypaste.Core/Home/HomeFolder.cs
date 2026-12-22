namespace Keypaste.Core.Home;

/// <summary>How a path is written for a person to read: the home folder as <c>~</c>.</summary>
public static class HomeFolder
{
    /// <summary>A path written from <c>~</c> when it is the person's home folder or under it, else as given.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The path to show; it is not sanitized.</returns>
    public static string Shorten(string path) => Shorten(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>A path written from <c>~</c> when it is <paramref name="home"/> or under it, else as given.</summary>
    /// <param name="path">The path.</param>
    /// <param name="home">The person's home folder, or null.</param>
    /// <returns>The path to show; it is not sanitized.</returns>
    public static string Shorten(string path, string? home) => Under(path, home) ?? path;

    /// <summary>The path written from <c>~</c> when it is <paramref name="home"/> or under it, by this platform's case rule for file names; else null.</summary>
    internal static string? Under(string path, string? home)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (home is not { Length: > 0 })
        {
            return null;
        }

        var root = Path.TrimEndingDirectorySeparator(home);
        return string.Equals(path, root, PathIdentity.Comparison) || path.StartsWith(root + Path.DirectorySeparatorChar, PathIdentity.Comparison)
            ? "~" + path[root.Length..]
            : null;
    }
}
