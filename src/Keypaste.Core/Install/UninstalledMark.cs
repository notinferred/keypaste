using System.Globalization;
using Keypaste.Core.Home;

namespace Keypaste.Core.Install;

/// <summary>
/// The mark a finished <c>keypaste uninstall</c> or Help › Uninstall keypaste… leaves in keypaste's home, which removal keeps, so no
/// request starts keypaste again while the way it was installed removes its files (THREATS.md T-81). The person's own start of the app
/// clears it.
/// </summary>
/// <remarks>The file holds the time it was left, as text; only whether it is there counts.</remarks>
public static class UninstalledMark
{
    /// <summary>Why a request that found keypaste closed started nothing while the mark is there.</summary>
    public const string Reason = "keypaste was uninstalled from this computer, so nothing starts it for a request until you open it yourself";

    /// <summary>Leaves the mark in <paramref name="home"/>.</summary>
    /// <param name="home">keypaste's home.</param>
    /// <param name="at">When the removal finished.</param>
    public static void Leave(string home, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        try
        {
            if (File.Exists(PathIn(home)) && !IsLeft(home))
            {
                // The person's own file in another case, which this disk finds under the mark's name.
                return;
            }

            HomeFiles.Replace(PathIn(home), Encoding.UTF8.GetBytes(at.ToString("O", CultureInfo.InvariantCulture)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unmarked, a request may start keypaste while its files are being removed, as before the mark.
        }
    }

    /// <summary>Whether the mark is in <paramref name="home"/>.</summary>
    /// <param name="home">keypaste's home.</param>
    /// <returns>Whether a removal finished since the person last opened keypaste.</returns>
    public static bool IsLeft(string home)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        try
        {
            return Directory.EnumerateFiles(home, KeypasteHome.UninstalledFileName).Any(file => Path.GetFileName(file) == KeypasteHome.UninstalledFileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Clears the mark from <paramref name="home"/>, if it is there; a mark that cannot be cleared never stops the start that clears it.</summary>
    /// <param name="home">keypaste's home.</param>
    public static void Clear(string home)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);

        try
        {
            if (IsLeft(home))
            {
                HomeFiles.Delete(PathIn(home));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left, it keeps requests from starting keypaste until a later start of the person's clears it.
        }
    }

    private static string PathIn(string home) => Path.Combine(home, KeypasteHome.UninstalledFileName);
}
