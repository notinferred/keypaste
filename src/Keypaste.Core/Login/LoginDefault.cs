using System.Security;
using Keypaste.Core.Home;
using Keypaste.Core.Install;

namespace Keypaste.Core.Login;

/// <summary>What the first installed start did to Open at login.</summary>
public enum LoginChange
{
    /// <summary>No new entry was needed or safe to add.</summary>
    Unchanged,

    /// <summary>The system accepted a new entry, possibly subject to approval.</summary>
    Added,

    /// <summary>The system wouldn't allow the entry.</summary>
    Refused,
}

/// <summary>One opportunity to add a login item for this user, independent of any version or copy of app.toml.</summary>
public static class LoginDefault
{
    /// <summary>Claims the attempt before asking the system, including when an earlier entry is already there or held off.</summary>
    /// <param name="home">The user's keypaste folder shared by the copies that use this login item.</param>
    /// <param name="route">How the desktop app was installed.</param>
    /// <param name="item">The user's login item.</param>
    /// <param name="atLogin">A login already started this copy, even if its entry has since gone.</param>
    /// <param name="settingsReadable">Whether the app could read its settings at startup.</param>
    /// <returns>What to report in this run.</returns>
    public static LoginChange Apply(string home, InstallRoute route, ILoginItem item, bool atLogin = false, bool settingsReadable = true)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(item);

        if (item.RunsFromTemporaryLocation || !Installed(route) || !Remember(home) || !settingsReadable)
        {
            return LoginChange.Unchanged;
        }

        if (atLogin)
        {
            item.KeepCurrent();
            return LoginChange.Unchanged;
        }

        return item.AddByDefault();
    }

    /// <summary>A choice in Settings also uses up the default, even if made before the first installed start.</summary>
    /// <param name="home">The user's keypaste folder.</param>
    /// <returns>True only to the copy that made the mark. An unreadable mark or an unwritable folder gives no permission.</returns>
    public static bool Remember(string home)
    {
        ArgumentException.ThrowIfNullOrEmpty(home);
        var path = Path.Combine(home, KeypasteHome.LoginDefaultFileName);
        try
        {
            // The existence check only saves a failed create on subsequent starts.
            if (File.Exists(path))
            {
                return false;
            }

            HomeFiles.CreateOwnerOnlyFolder(home);
            HomeFiles.Mark(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    /// <summary>Whether the installed desktop program can be named in a login item that will still work next time.</summary>
    /// <param name="route">How the desktop app was installed.</param>
    public static bool Installed(InstallRoute route) => route switch
    {
        { By: InstalledBy.Apt or InstalledBy.Dnf or InstalledBy.Scoop } => true,
        { By: InstalledBy.App, SelfUpdate.Kind: UpdateKind.WindowsInstaller } => true,
        { By: InstalledBy.App, SelfUpdate: { Kind: UpdateKind.MacBundle, InstalledPath: var bundle } } =>
            bundle.StartsWith("/Applications/", StringComparison.Ordinal)
            || bundle.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/Applications/", StringComparison.Ordinal),
        // The mount lasts only until the app quits. The AppImage it names must last until the next login.
        { By: InstalledBy.App, SelfUpdate: { Kind: UpdateKind.LinuxAppImage, InstalledPath: var image } } =>
            image.StartsWith('/', StringComparison.Ordinal)
            && !image.StartsWith("/tmp/", StringComparison.Ordinal)
            && !image.StartsWith("/var/tmp/", StringComparison.Ordinal)
            && !image.StartsWith("/run/", StringComparison.Ordinal)
            && !image.StartsWith("/dev/shm/", StringComparison.Ordinal)
            && !image.StartsWith(Path.GetTempPath(), StringComparison.Ordinal),
        _ => false,
    };
}
