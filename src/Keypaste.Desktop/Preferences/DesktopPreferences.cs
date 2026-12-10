using Keypaste.Core.Home;
using Keypaste.Core.Settings;

namespace Keypaste.Desktop.Preferences;

/// <summary>
/// The one copy of <c>app.toml</c> this process works from.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read once, at composition, and shared from there.</b> The Settings screen and the session
/// hold the same object, so the idle timeout shown is the one in force
/// rather than a second read that happens to agree with the first. Only the chosen vault, and what
/// this version does not read, are read again when saving; any other edit made by hand while the
/// app is running takes effect at the next launch.
/// </para>
/// <para>
/// <b>Loading never writes.</b> <see cref="AppSettings.Load"/> answers a file it cannot parse with
/// <see cref="AppSettings.Default"/> and leaves the bytes exactly as they are; saving the
/// defaults back would destroy a hand edit at the moment its author was most likely to be part-way
/// through making it.
/// </para>
/// </remarks>
internal sealed class DesktopPreferences
{
    private readonly string _path;

    /// <summary>Reads the preferences for a <c>KEYPASTE_HOME</c>.</summary>
    /// <param name="home">The value of <c>KEYPASTE_HOME</c>, or null for the default location.</param>
    internal DesktopPreferences(string? home)
    {
        _path = KeypasteHome.SettingsPath(home);
        Current = AppSettings.Load(_path);
    }

    /// <summary>What the app is running as.</summary>
    internal AppSettings Current { get; private set; }

    /// <summary>The idle timeout in the shape the session takes it.</summary>
    /// <remarks>
    /// Always locks: <see cref="AppSettings.IdleTimeoutSeconds"/> clamps into its range on the way
    /// in, so there is no file that produces a session which stays open (SECURITY.md law 7).
    /// </remarks>
    internal TimeSpan IdleTimeout => TimeSpan.FromSeconds(Current.IdleTimeoutSeconds);

    /// <summary>Whether minimizing the window counts as leaving.</summary>
    /// <remarks>
    /// Read at each minimize rather than handed out once, so ticking the box in Settings arms
    /// <c>MinimizeLock</c> on the spot instead of at the next launch.
    /// </remarks>
    internal bool LockWhenMinimized => Current.LockWhenMinimized;

    /// <summary>Whether closing the window leaves the app in the menu bar or tray, its open vaults unlocked until they lock.</summary>
    /// <remarks>A Linux desktop may show no tray at all, so there it is off until chosen.</remarks>
    internal bool StaysInTray => Current.StayInTray ?? !OperatingSystem.IsLinux();

    /// <summary>Whether this system offers minimizing into the tray: Windows and Linux, since a Mac's apps minimize into the Dock.</summary>
    internal static bool OffersMinimizeToTray => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>Whether minimizing the window hides it into the tray; only while the app stays in the tray, whose icon brings it back.</summary>
    /// <remarks>Read at each minimize, so a change in Settings holds at the next one.</remarks>
    internal bool MinimizesToTray => OffersMinimizeToTray && StaysInTray && Current.MinimizeToTray;

    /// <summary>Whether the rail and the sidebar are drawn solid on macOS rather than over the system's vibrancy.</summary>
    internal bool ReduceTransparency => Current.ReduceTransparency;

    /// <summary>Raised after <see cref="Update"/>, so what a setting drives follows it at once.</summary>
    internal event EventHandler? Changed;

    /// <summary>Takes a change and writes it.</summary>
    /// <param name="settings">The new preferences.</param>
    /// <returns><see langword="false"/> when the file could not be written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
    /// <remarks>
    /// The in-memory copy moves whether or not the write landed: a preference that cannot reach the
    /// disk still holds for this run, and the caller says so rather than pretending it did not
    /// happen. The chosen vault and the local account's vaults are kept as the file has them, because the first unlock,
    /// each vault's unlock and <c>keypaste use</c> write them behind this copy, and the window's layout, the kinds New item made last, whether the tour was seen, whether Terminal's offer was answered and the updater's own records as this copy has them, since a
    /// screen may hold a copy older than it. The agreement to the terms of use is kept as the file has it too, since the CLI
    /// records it behind this copy. A file that does not read whole is replaced.
    /// </remarks>
    internal bool Update(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var read = AppSettings.TryLoad(_path, out var onDisk);

        Current = settings with
        {
            Vault = read ? onDisk.Vault : Current.Vault,
            AccountVaults = read ? onDisk.AccountVaults : Current.AccountVaults,
            TermsAgreed = read && onDisk.TermsAgreed is { } agreed ? agreed : Current.TermsAgreed,
            Window = Current.Window,
            KindsUsed = Current.KindsUsed,
            TourSeen = Current.TourSeen,
            TerminalLinkAnswered = Current.TerminalLinkAnswered,
            UpdateFound = Current.UpdateFound,
            UpdateInstalled = Current.UpdateInstalled,
        };
        var saved = AppSettings.Save(_path, Current);
        Changed?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    /// <summary>Keeps how the window was left, writing only when it changed.</summary>
    /// <param name="window">The window's layout.</param>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> is null.</exception>
    internal void KeepWindow(WindowLayout window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window != Current.Window)
        {
            Record(settings => settings with { Window = window });
        }
    }

    /// <summary>Keeps that New item made an item of <paramref name="kind"/> in <paramref name="vault"/>, for its menu's kinds used last.</summary>
    /// <param name="vault">The vault's full path.</param>
    /// <param name="kind">The kind, as the app names it.</param>
    internal void KeepKindUsed(string vault, string kind) => Record(settings => settings.WithKindUsed(vault, kind));

    /// <summary>Keeps that the tour has shown on its own on this computer, so only Help › Take the tour shows it again.</summary>
    internal void KeepTourSeen()
    {
        if (!Current.TourSeen)
        {
            Record(settings => settings with { TourSeen = true });
        }
    }

    /// <summary>Keeps that the person answered the offer to make <c>keypaste</c> a command in Terminal on this computer, so it never shows again.</summary>
    internal void KeepTerminalLinkAnswered()
    {
        if (!Current.TerminalLinkAnswered)
        {
            Record(settings => settings with { TerminalLinkAnswered = true });
        }
    }

    /// <summary>Keeps the release a check found and when this computer first found it, and the version an update installed; the updater's own records.</summary>
    /// <param name="found">The release found, or null once none is offered.</param>
    /// <param name="installed">The version an update is installing at this quit, or null once the first start on it said so.</param>
    internal void KeepUpdateRecords(FoundRelease? found, string? installed)
    {
        if (found != Current.UpdateFound || !string.Equals(installed, Current.UpdateInstalled, StringComparison.Ordinal))
        {
            Record(settings => settings with { UpdateFound = found, UpdateInstalled = installed });
        }
    }

    /// <summary>Takes the agreement to the terms of use as the file has it, which the CLI may have recorded since this copy was read.</summary>
    /// <returns>What this copy then holds.</returns>
    internal AppSettings ReadAgreement()
    {
        if (AppSettings.TryLoad(_path, out var onDisk) && onDisk.TermsAgreed is { } agreed && agreed != Current.TermsAgreed)
        {
            Current = Current with { TermsAgreed = agreed };
        }

        return Current;
    }

    /// <summary>Keeps what no form saved: the window's layout and the agreement to the terms of use.</summary>
    /// <param name="change">The change, applied to this copy and to the file's.</param>
    /// <remarks>
    /// Nobody pressed a save for this, so every other key stays as the file has it, hand edits made while the app runs
    /// included, and a file that does not read whole is left alone and the change lasts for the run.
    /// </remarks>
    /// <returns>Whether the file took it.</returns>
    internal bool Record(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        Current = change(Current);

        return AppSettings.TryLoad(_path, out var onDisk) && AppSettings.Save(_path, change(onDisk));
    }
}
