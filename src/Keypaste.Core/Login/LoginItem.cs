using Keypaste.Infrastructure;

namespace Keypaste.Core.Login;

/// <summary>Whose entry is where keypaste writes its login entry.</summary>
public enum LoginEntry
{
    /// <summary>Nothing is there.</summary>
    None,

    /// <summary>Exactly what keypaste writes, for this copy or another.</summary>
    Keypaste,

    /// <summary>Something keypaste would not have written, such as the person's own entry.</summary>
    NotKeypaste,
}

/// <summary>The per-user entry that opens the desktop app when the person logs in.</summary>
public interface ILoginItem
{
    /// <summary>Gets whether the entry is there and starts this copy of the app.</summary>
    bool IsEnabled { get; }

    /// <summary>Gets whose entry is there, whichever copy of the app it starts, as removing keypaste from this computer asks.</summary>
    LoginEntry Entry => IsEnabled ? LoginEntry.Keypaste : LoginEntry.None;

    /// <summary>Gets where the entry is, as the person would look for it.</summary>
    string Place => string.Empty;

    /// <summary>Gets whether the entry is there but waits for the person's yes in the system's own settings before it starts anything.</summary>
    bool AwaitsApproval => false;

    /// <summary>Gets whether this copy runs from a place that is gone once it quits or its disk image is ejected, so no entry is written for it.</summary>
    bool RunsFromTemporaryLocation => false;

    /// <summary>Adds an absent entry without replacing an existing one or clearing a system switch as a manual change may.</summary>
    /// <returns>What the system allowed.</returns>
    LoginChange AddByDefault() =>
        Entry != LoginEntry.None || AwaitsApproval || IsEnabled ? LoginChange.Unchanged
        : Enable() ? LoginChange.Added : LoginChange.Refused;

    /// <summary>Writes the entry.</summary>
    /// <returns><see langword="false"/> when it could not be written, or this copy runs from the disk image or from a temporary copy macOS made.</returns>
    bool Enable();

    /// <summary>Removes the entry.</summary>
    /// <returns><see langword="false"/> when it could not be removed.</returns>
    bool Disable();

    /// <summary>Re-points or moves over an entry keypaste wrote for a program that no longer exists, such as an app since moved.</summary>
    /// <returns>Whether the entry changed.</returns>
    bool KeepCurrent() => false;
}

/// <summary>Chooses the login mechanism for this platform and the program it starts.</summary>
public static class LoginItems
{
    /// <summary>Marks a start at login on Windows, Linux and earlier macOS LaunchAgents.</summary>
    public const string BackgroundFlag = "--background";

    /// <summary>The login entry for the running app.</summary>
    /// <returns>The entry, or null where there is no per-user mechanism or no program path.</returns>
    public static ILoginItem? ForThisProcess()
    {
        var program = ProgramPath(
            Environment.ProcessPath,
            AppContext.BaseDirectory,
            Environment.GetEnvironmentVariable("APPIMAGE"),
            Environment.GetEnvironmentVariable("APPDIR"));

        if (program is null)
        {
            return null;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (string.IsNullOrEmpty(home))
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsRunKey(new RegistryRunKey(), new RegistryStartupApproval(), program);
        }

        if (OperatingSystem.IsMacOS())
        {
            return new MacLoginItem(new MainAppService(), new MacLaunchAgent(home, program, LaunchdApproval.ForThisUser()), program);
        }

        if (OperatingSystem.IsLinux())
        {
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_DIRS");
            return new XdgAutostart(
                XdgAutostart.DirectoryFor(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"), home),
                program,
                string.IsNullOrEmpty(config) ? ["/etc/xdg"] : config.Split(':').Where(Path.IsPathFullyQualified));
        }

        return null;
    }

    /// <summary>The file a login should start: the AppImage when the app runs from inside one, else this process.</summary>
    /// <param name="processPath">This process's executable.</param>
    /// <param name="appDirectory">The app's own directory.</param>
    /// <param name="appImage">The <c>APPIMAGE</c> environment variable.</param>
    /// <param name="appDir">The <c>APPDIR</c> environment variable.</param>
    /// <returns>The program, or null when there is none.</returns>
    /// <remarks>An AppImage is mounted at a new path on every launch, so its own process path does not outlive it.</remarks>
    public static string? ProgramPath(string? processPath, string appDirectory, string? appImage, string? appDir)
    {
        if (appImage is { Length: > 0 } && appDir is { Length: > 0 } && IsWithin(appDirectory, appDir))
        {
            return Path.GetFullPath(appImage);
        }

        return processPath is { Length: > 0 } ? processPath : null;
    }

    /// <summary>Whether <paramref name="args"/> identify a start at login.</summary>
    /// <param name="args">The process's arguments.</param>
    /// <returns><see langword="true"/> when <see cref="BackgroundFlag"/> is among them.</returns>
    public static bool StartsAtLogin(IEnumerable<string> args) =>
        args.Any(arg => string.Equals(arg, BackgroundFlag, StringComparison.Ordinal));

    // An unreadable entry is not an invitation to replace it.
    internal static bool Absent(string path)
    {
        try
        {
            File.GetAttributes(path);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static bool WriteFile(string path, string text, bool replace = true)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            // launchd ignores an agent that others can write.
            using var file = AtomicFile.Stage(
                path,
                Encoding.UTF8.GetBytes(text),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            if (replace)
            {
                file.Commit();
            }
            else
            {
                file.CommitWithoutReplacing();
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static string? ReadFile(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsWithin(string directory, string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;

        return full.StartsWith(prefix, StringComparison.Ordinal);
    }
}
