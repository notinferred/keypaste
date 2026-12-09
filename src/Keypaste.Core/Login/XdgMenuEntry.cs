using Keypaste.Core.Updates;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Login;

/// <summary>
/// Lists a bare AppImage in the Linux desktop's applications menu, as the .deb and .rpm list the app: the packages' desktop
/// entry, with Exec naming the AppImage, and their icons, under the person's data directory rather than <c>/usr/share</c>.
/// </summary>
/// <remarks>
/// <para>
/// An AppImage is never installed, so nothing else lists it, and it moves; every start of one rewrites the entry for the
/// AppImage that is running. A copy apt or dnf installed is listed by its package, so it writes nothing.
/// </para>
/// <para>
/// The entry and icons keep the packages' names, which the desktop finds under <c>$XDG_DATA_HOME</c> before
/// <c>/usr/share</c> (Desktop Entry Specification, "Desktop File ID"; Icon Theme Specification, "Installing Application Icons").
/// TryExec names the AppImage too, so a desktop hides the entry once the AppImage is deleted.
/// </para>
/// </remarks>
public sealed class XdgMenuEntry
{
    /// <summary>The entry's file name, the packages' own.</summary>
    public const string FileName = "com.keypaste.app.desktop";

    private const string _icon = "com.keypaste.app";

    // Where the AppImage carries each icon and where the person's icon theme takes it, both under share/icons/hicolor.
    private static readonly string[] _iconFiles = [Path.Combine("scalable", "apps", _icon + ".svg"), Path.Combine("256x256", "apps", _icon + ".png")];

    private readonly string _dataHome;
    private readonly string? _program;
    private readonly string? _appDir;

    /// <summary>Initializes the entry under one data directory.</summary>
    /// <param name="dataHome">The data directory, from <see cref="XdgLinkHandler.DataHomeFor"/>, whose <c>applications</c> and <c>icons</c> hold the entry and icons.</param>
    /// <param name="program">The AppImage the entry starts, or null for an entry only read and removed.</param>
    /// <param name="appDir">The AppImage's mount, <c>APPDIR</c>, which carries the icons; null with <paramref name="program"/>.</param>
    public XdgMenuEntry(string dataHome, string? program = null, string? appDir = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataHome);

        _dataHome = dataHome;
        _program = program;
        _appDir = appDir;
        EntryPath = Path.Combine(dataHome, "applications", FileName);
        IconPaths = [.. _iconFiles.Select(file => Path.Combine(dataHome, "icons", "hicolor", file))];
    }

    /// <summary>Gets where the entry is written.</summary>
    public string EntryPath { get; }

    /// <summary>Gets where the icons are written: the scalable one, then the 256-pixel one.</summary>
    public IReadOnlyList<string> IconPaths { get; }

    /// <summary>The entry for the running AppImage, or null where this copy is no AppImage, such as one apt or dnf installed.</summary>
    public static XdgMenuEntry? ForThisProcess()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPIMAGE")))
        {
            return null;
        }

        return For(InstallRoute.ForThisProcess(KeypasteProgram.App), Environment.GetEnvironmentVariable("APPDIR"), DataHome());
    }

    /// <summary>The entry to read and remove, whichever program wrote it; null where it is not Linux.</summary>
    public static XdgMenuEntry? ForRemoval() => OperatingSystem.IsLinux() ? new XdgMenuEntry(DataHome()) : null;

    /// <summary>The entry a copy installed by <paramref name="route"/> writes, or null for one that is no AppImage.</summary>
    internal static XdgMenuEntry? For(InstallRoute route, string? appDir, string dataHome) =>
        route.SelfUpdate is { Kind: UpdateKind.LinuxAppImage, InstalledPath: var appImage }
            && appDir is { Length: > 0 }
            && appImage.IndexOfAny(['\n', '\r']) < 0
            ? new XdgMenuEntry(dataHome, appImage, appDir)
            : null;

    /// <summary>The desktop entry keypaste writes for <paramref name="program"/>: the packages' fields, Exec and TryExec naming it.</summary>
    internal static string DocumentFor(string program) => string.Join(
        '\n',
        "[Desktop Entry]",
        "Type=Application",
        "Name=keypaste",
        "Comment=AI agents get your secrets only when you say yes",
        $"TryExec={program.Replace(@"\", @"\\", StringComparison.Ordinal)}",
        $"Exec={XdgAutostart.Quoted(program)} %f",
        $"Icon={_icon}",
        "Terminal=false",
        "Categories=Utility;Security;",
        "MimeType=application/x-keepass2;",
        string.Empty);

    /// <summary>Writes the icons and the entry for this AppImage; an entry keypaste did not write stays.</summary>
    /// <returns>Whether the entry names this AppImage and its icons are in place.</returns>
    public bool KeepCurrent()
    {
        if (_program is null || _appDir is null || EntryState() == LoginEntry.NotKeypaste)
        {
            return false;
        }

        // The icons come first, so the menu never shows the entry without them.
        for (var i = 0; i < _iconFiles.Length; i++)
        {
            if (!CopyIfChanged(Path.Combine(_appDir, "usr", "share", "icons", "hicolor", _iconFiles[i]), IconPaths[i]))
            {
                return false;
            }
        }

        var document = DocumentFor(_program);
        return string.Equals(LoginItems.ReadFile(EntryPath), document, StringComparison.Ordinal) || LoginItems.WriteFile(EntryPath, document);
    }

    /// <summary>Whose entry is there, as removing keypaste from this computer asks.</summary>
    /// <remarks>The entry is keypaste's only while it is exactly what keypaste writes for the AppImage it names; icons left without an entry are keypaste's too.</remarks>
    public LoginEntry Entry => EntryState() switch
    {
        LoginEntry.None when IconPaths.Any(File.Exists) => LoginEntry.Keypaste,
        var state => state,
    };

    /// <summary>Removes the entry and icons while the entry is keypaste's or gone; leaves all of them beside an entry the person wrote.</summary>
    /// <returns>Whether nothing of keypaste's is left.</returns>
    public bool Remove()
    {
        var entry = EntryState();

        if (entry == LoginEntry.NotKeypaste)
        {
            return true;
        }

        if (entry == LoginEntry.Keypaste && !LoginItems.DeleteFile(EntryPath))
        {
            return false;
        }

        return IconPaths.All(LoginItems.DeleteFile);
    }

    private static string DataHome() =>
        XdgLinkHandler.DataHomeFor(Environment.GetEnvironmentVariable("XDG_DATA_HOME"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    // An icon already as the AppImage carries it is not written again; one the AppImage lacks is no icon to list.
    private static bool CopyIfChanged(string source, string target)
    {
        try
        {
            var carried = File.ReadAllBytes(source);

            if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(carried))
            {
                return true;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            AtomicFile.Write(target, carried, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private LoginEntry EntryState() => LoginItems.ReadFile(EntryPath) switch
    {
        null => File.Exists(EntryPath) ? LoginEntry.NotKeypaste : LoginEntry.None,
        var written when XdgAutostart.ProgramOf(written, "%f") is { } named && string.Equals(written, DocumentFor(named), StringComparison.Ordinal) => LoginEntry.Keypaste,
        _ => LoginEntry.NotKeypaste,
    };
}
