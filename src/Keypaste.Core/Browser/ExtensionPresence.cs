namespace Keypaste.Core.Browser;

/// <summary>Whether keypaste's extension is installed in a browser, as its profile folders show.</summary>
public enum ExtensionState
{
    /// <summary>No profile folder of the browser exists.</summary>
    BrowserNotFound,

    /// <summary>The browser has profiles and none holds the extension.</summary>
    NotFound,

    /// <summary>A profile holds the extension.</summary>
    Installed,
}

/// <summary>
/// Finds keypaste's extension in a browser's profiles from folder and file names alone: it lists the folders in the browser's
/// profiles folder and asks whether a name exists in each, never opening a file or changing anything.
/// </summary>
/// <remarks>
/// A Chromium-family browser keeps a store-installed extension in <c>&lt;profile&gt;/Extensions/&lt;id&gt;</c>, its profiles
/// named <c>Default</c> and <c>Profile &lt;n&gt;</c>, and Firefox in <c>&lt;profile&gt;/extensions/&lt;id&gt;.xpi</c>, as does
/// LibreWolf, each profile holding <c>prefs.js</c> or <c>extensions</c>; an extension loaded unpacked appears in neither.
/// </remarks>
public static class ExtensionPresence
{
    /// <summary>Whether <paramref name="browser"/>'s profiles hold keypaste's extension.</summary>
    /// <param name="places">The user's folders.</param>
    /// <param name="browser">The browser.</param>
    /// <returns>What the folders show.</returns>
    public static ExtensionState Of(HostPlaces places, HostBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(places);

        var firefox = HostPlaces.RunsFirefoxAddOn(browser);
        var profiles = places.ProfileFolders(browser).Where(Directory.Exists).SelectMany(folder => Profiles(folder, firefox)).ToList();

        if (profiles.Count == 0)
        {
            return ExtensionState.BrowserNotFound;
        }

        return profiles.Any(profile => Holds(firefox, profile)) ? ExtensionState.Installed : ExtensionState.NotFound;
    }

    private static bool Holds(bool firefox, string profile) =>
        firefox
            ? File.Exists(Path.Combine(profile, "extensions", BrowserIdentity.FirefoxAddOns.Id + ".xpi"))
            : Directory.Exists(Path.Combine(profile, "Extensions", BrowserIdentity.ChromeWebStore.Id))
                || Directory.Exists(Path.Combine(profile, "Extensions", BrowserIdentity.EdgeAddOns.Id));

    // A Chromium user data directory holds its profiles beside folders of its own, told apart by name; Firefox's holds only profiles.
    private static IEnumerable<string> Profiles(string folder, bool firefox)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(folder).Where(directory => firefox ? IsFirefoxProfile(directory) : IsChromiumProfile(directory))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsChromiumProfile(string directory)
    {
        var name = Path.GetFileName(directory);
        return name == "Default" || name.StartsWith("Profile ", StringComparison.Ordinal);
    }

    private static bool IsFirefoxProfile(string directory) =>
        File.Exists(Path.Combine(directory, "prefs.js")) || Directory.Exists(Path.Combine(directory, "extensions"));
}
