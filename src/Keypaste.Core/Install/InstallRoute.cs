using System.Runtime.InteropServices;
using Keypaste.Core.Processes;

namespace Keypaste.Core.Install;

/// <summary>How this copy of keypaste came to be on the computer, which decides who updates it.</summary>
public enum InstalledBy
{
    /// <summary>The installed desktop app, or the <c>keypaste</c> it carries: the app updates both.</summary>
    App,

    /// <summary>A Mac's <c>keypaste.app</c> run from its disk image or from the temporary copy macOS made of it.</summary>
    DiskImage,

    /// <summary>A Mac's <c>keypaste.app</c> run from another disk that is no disk image, such as a USB drive or a network share.</summary>
    OtherVolume,

    /// <summary>Unpacked from a release's archive, on a system with an installer or a <c>keypaste</c> archive of its own.</summary>
    Archive,

    /// <summary>Homebrew's formula of the command; its cask's app updates itself.</summary>
    Homebrew,

    /// <summary>A Scoop bucket's entry.</summary>
    Scoop,

    /// <summary>keypaste's apt repository.</summary>
    Apt,

    /// <summary>keypaste's dnf repository.</summary>
    Dnf,

    /// <summary>None of these, such as a source build or the app on a processor no package is published for.</summary>
    Unknown,
}

/// <summary>Which of keypaste's programs is asking.</summary>
public enum KeypasteProgram
{
    /// <summary>The desktop app.</summary>
    App,

    /// <summary>The <c>keypaste</c> command.</summary>
    Cli,
}

/// <summary>The system a copy runs on.</summary>
internal enum HostSystem
{
    MacOS,

    Windows,

    Linux,
}

/// <summary>What a process sees of where it runs from, which is all that decides its route.</summary>
/// <param name="System">The operating system.</param>
/// <param name="Architecture">The process's architecture; each package is published for one.</param>
/// <param name="ProcessPath">This process's program, its links followed.</param>
/// <param name="AppDirectory">The program's own directory.</param>
/// <param name="AppImage">The <c>APPIMAGE</c> variable an AppImage's runtime sets.</param>
/// <param name="AppDir">The <c>APPDIR</c> variable, the AppImage's mount.</param>
/// <param name="LocalAppData">Windows's per-user application data folder, under which the MSI installs.</param>
internal sealed record InstallPlace(
    HostSystem System,
    Architecture Architecture,
    string? ProcessPath,
    string AppDirectory,
    string? AppImage,
    string? AppDir,
    string? LocalAppData);

/// <summary>What removes a copy's own files once what keypaste added is gone, by how it was installed.</summary>
public enum LastRemovalStep
{
    /// <summary>Running the route's own command, <see cref="InstallRoute.RemoveCommand"/>.</summary>
    RunRemoveCommand,

    /// <summary>Removing keypaste in Windows's Settings › Apps, for the MSI's copy.</summary>
    WindowsSettingsApps,

    /// <summary>Dragging keypaste from Applications to the Trash, for a Mac's app.</summary>
    MacTrash,

    /// <summary>Deleting the AppImage.</summary>
    DeleteAppImage,

    /// <summary>Deleting the files unpacked from keypaste's archive.</summary>
    DeleteArchiveFiles,

    /// <summary>Deleting the app, when the route is not known.</summary>
    DeleteApp,
}

/// <summary>How this copy was installed, and how it gets a new version.</summary>
/// <param name="By">Who installed it.</param>
/// <param name="SelfUpdate">The installed app the app's own updater replaces, or null when something else updates this copy.</param>
/// <param name="UpdateCommand">The command that updates this copy, for a package manager's; null otherwise.</param>
public sealed record InstallRoute(InstalledBy By, UpdateTarget? SelfUpdate, string? UpdateCommand)
{
    /// <summary>The command that removes this copy, for a package manager's or Homebrew's cask; null otherwise.</summary>
    public string? RemoveCommand { get; init; }

    /// <summary>What removes this copy's own files once what keypaste added is gone, which each program says in its own words.</summary>
    /// <remarks>Each route removes its own files and records, such as the MSI's registry entries, so the person is pointed to it rather than to deleting by hand.</remarks>
    public LastRemovalStep LastRemovalStep => this switch
    {
        { RemoveCommand: not null } => LastRemovalStep.RunRemoveCommand,
        { By: InstalledBy.App, SelfUpdate.Kind: UpdateKind.WindowsInstaller } => LastRemovalStep.WindowsSettingsApps,
        { By: InstalledBy.App, SelfUpdate.Kind: UpdateKind.MacBundle } => LastRemovalStep.MacTrash,
        { By: InstalledBy.App, SelfUpdate.Kind: UpdateKind.LinuxAppImage } => LastRemovalStep.DeleteAppImage,
        { By: InstalledBy.Archive } => LastRemovalStep.DeleteArchiveFiles,
        _ => LastRemovalStep.DeleteApp,
    };

    /// <summary>Where a person downloads keypaste's installers and archives.</summary>
    public static Uri DownloadPage { get; } = new("https://keypaste.com/download/");

    /// <summary>
    /// The package managers keypaste can be installed by, first match first: where each puts keypaste, keypaste's own record
    /// in that manager, and the commands that update and remove it.
    /// </summary>
    /// <remarks>
    /// A copy counts as a package manager's only with both, so a copy unpacked into a similar folder still updates itself. A
    /// record starting <c>./</c> or <c>../</c> is beside the program. No package is published yet, so each row's names and
    /// folders are checked against its package once it is. Homebrew's cask and winget's MSI install the app, which updates
    /// itself as any installed copy, so only Homebrew's formula of the command alone is Homebrew's to update.
    /// </remarks>
    internal static IReadOnlyList<PackageSign> PackageSigns { get; } =
    [
        new(InstalledBy.Homebrew, [HostSystem.MacOS, HostSystem.Linux], "/Cellar/keypaste/", ["../INSTALL_RECEIPT.json"], null, "brew upgrade keypaste", "brew uninstall keypaste"),
        // Scoop 0.6.0 names its record scoop-install.json; earlier versions name it install.json.
        new(InstalledBy.Scoop, [HostSystem.Windows], "/scoop/apps/keypaste-app/", ["./scoop-install.json", "./install.json"], null, "scoop update keypaste-app", "scoop uninstall keypaste-app"),
        new(InstalledBy.Scoop, [HostSystem.Windows], "/scoop/apps/keypaste/", ["./scoop-install.json", "./install.json"], null, "scoop update keypaste", "scoop uninstall keypaste"),
        new(InstalledBy.Apt, [HostSystem.Linux], "/usr/lib/keypaste/", ["/var/lib/dpkg/info/keypaste.list"], null, "sudo apt update && sudo apt install --only-upgrade keypaste", "sudo apt purge keypaste"),
        new(InstalledBy.Dnf, [HostSystem.Linux], "/usr/lib/keypaste/", [], RpmOwner, "sudo dnf upgrade keypaste", "sudo dnf remove keypaste"),
    ];

    /// <summary>Homebrew's record of its keypaste cask, under each prefix Homebrew installs to by default.</summary>
    /// <remarks>
    /// The cask's app updates itself as any installed copy, so its record decides only the command that removes it, and only for the
    /// copy where the cask puts it: a copy elsewhere, beside the cask's, is not Homebrew's to remove.
    /// </remarks>
    internal static IReadOnlyList<string> CaskRecords { get; } = ["/opt/homebrew/Caskroom/keypaste", "/usr/local/Caskroom/keypaste"];

    private const string _caskApp = "/Applications/keypaste.app";
    private const string _caskRemoval = "brew uninstall --cask keypaste";

    /// <summary>The package database rpm keeps, asked which package owns the program.</summary>
    internal const string RpmOwner = "/usr/bin/rpm";

    private static readonly TimeSpan _ownerQueryTime = TimeSpan.FromSeconds(5);

    // What release-targets.json publishes: the command's archives, and the installers an app archive's copy can move to.
    private static readonly (HostSystem, Architecture)[] _commandArchives =
        [(HostSystem.MacOS, Architecture.Arm64), (HostSystem.MacOS, Architecture.X64), (HostSystem.Linux, Architecture.X64), (HostSystem.Linux, Architecture.Arm64), (HostSystem.Windows, Architecture.X64), (HostSystem.Windows, Architecture.Arm64)];

    private static readonly (HostSystem, Architecture)[] _appInstallers =
        [(HostSystem.Windows, Architecture.X64), (HostSystem.Windows, Architecture.Arm64), (HostSystem.Linux, Architecture.X64)];

    /// <summary>The running copy's route.</summary>
    /// <param name="program">Which program is asking: the app, or the <c>keypaste</c> command.</param>
    public static InstallRoute ForThisProcess(KeypasteProgram program)
    {
        var runner = new SystemProcessRunner();

        return Find(
            program,
            new InstallPlace(
                OperatingSystem.IsMacOS() ? HostSystem.MacOS : OperatingSystem.IsWindows() ? HostSystem.Windows : HostSystem.Linux,
                RuntimeInformation.ProcessArchitecture,
                Followed(Environment.ProcessPath),
                AppContext.BaseDirectory,
                Environment.GetEnvironmentVariable("APPIMAGE"),
                Environment.GetEnvironmentVariable("APPDIR"),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
            new InstallProbe(
                path => File.Exists(path) || Directory.Exists(path),
                (tool, path) => OwnerOf(runner, tool, path),
                volume => MacAppLocation.IsMountedDiskImage(volume, runner)));
    }

    /// <summary>Decides a copy's route from what its process sees.</summary>
    /// <param name="program">Which program is asking.</param>
    /// <param name="place">Where it runs from.</param>
    /// <param name="probe">What it asks of the computer: package managers' records and mounted disk images.</param>
    /// <returns>A package manager's route first, then the self-updating app's, a Mac's other disk's, an archive's, or unknown.</returns>
    internal static InstallRoute Find(KeypasteProgram program, InstallPlace place, InstallProbe probe)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(probe);

        if (place.ProcessPath is { Length: > 0 } running && PackagedBy(place.System, running, probe) is { } sign)
        {
            return new InstallRoute(sign.By, null, sign.UpdateCommand) { RemoveCommand = sign.RemoveCommand };
        }

        var platform = place.System switch
        {
            HostSystem.MacOS => UpdateKind.MacBundle,
            HostSystem.Windows => UpdateKind.WindowsInstaller,
            _ => UpdateKind.LinuxAppImage,
        };

        if (UpdateTarget.Find(platform, place.Architecture, place.ProcessPath, place.AppDirectory, place.AppImage, place.AppDir, place.LocalAppData) is { } target)
        {
            var cask = target.Kind == UpdateKind.MacBundle && target.InstalledPath.EndsWith(_caskApp, StringComparison.Ordinal) && CaskRecords.Any(probe.Exists);
            return new InstallRoute(InstalledBy.App, target, null) { RemoveCommand = cask ? _caskRemoval : null };
        }

        if (place.System == HostSystem.MacOS && place.ProcessPath is { Length: > 0 } path && path.Contains(".app/Contents/MacOS/", StringComparison.Ordinal))
        {
            if (MacAppLocation.IsTranslocated(path))
            {
                return new InstallRoute(InstalledBy.DiskImage, null, null);
            }

            if (MacAppLocation.VolumeOf(path) is { } volume)
            {
                return new InstallRoute(probe.IsMountedDiskImage(volume) ? InstalledBy.DiskImage : InstalledBy.OtherVolume, null, null);
            }
        }

        return new InstallRoute(HasPackage(program, place) ? InstalledBy.Archive : InstalledBy.Unknown, null, null);
    }

    private static bool HasPackage(KeypasteProgram program, InstallPlace place) =>
        (program == KeypasteProgram.Cli ? _commandArchives : _appInstallers).Contains((place.System, place.Architecture));

    private static PackageSign? PackagedBy(HostSystem system, string processPath, InstallProbe probe)
    {
        var windows = system == HostSystem.Windows;
        var path = windows ? processPath.Replace('\\', '/') : processPath;
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        return PackageSigns.FirstOrDefault(sign =>
            sign.Systems.Contains(system)
            && path.Contains(sign.PathContains, comparison)
            && HasRecord(sign, processPath, probe));
    }

    // A row with no record of either kind is told by its folder alone, which only that manager creates.
    private static bool HasRecord(PackageSign sign, string processPath, InstallProbe probe)
    {
        if (sign.OwnerTool is { } tool)
        {
            return string.Equals(probe.OwnerOf(tool, processPath), "keypaste", StringComparison.Ordinal);
        }

        return sign.Records.Count == 0 || sign.Records.Any(record => probe.Exists(Located(record, processPath)));
    }

    // Resolved by text, so a Windows path reads the same on any system that decides it.
    private static string Located(string record, string processPath)
    {
        var last = processPath.LastIndexOfAny(['/', '\\']);
        var separator = last >= 0 ? processPath[last] : '/';
        var folder = processPath[..Math.Max(last, 0)];
        var rest = record;

        while (true)
        {
            if (rest.StartsWith("./", StringComparison.Ordinal))
            {
                rest = rest[2..];
            }
            else if (rest.StartsWith("../", StringComparison.Ordinal))
            {
                folder = folder[..Math.Max(folder.LastIndexOf(separator, StringComparison.Ordinal), 0)];
                rest = rest[3..];
            }
            else
            {
                return ReferenceEquals(rest, record) ? record : folder + separator + rest.Replace('/', separator);
            }
        }
    }

    // rpm names the package that owns a file; anything else, a timeout included, is no owner.
    private static string? OwnerOf(SystemProcessRunner runner, string tool, string path)
    {
        if (!File.Exists(tool))
        {
            return null;
        }

        var answer = runner.Run(tool, ["-qf", "--queryformat", "%{NAME}", path], null, new UTF8Encoding(false), _ownerQueryTime);
        return answer.Succeeded ? answer.StandardOutput.Trim() : null;
    }

    /// <summary>The program a path names, its links followed, as Homebrew's <c>bin</c> links to it.</summary>
    /// <param name="path">The process's program.</param>
    /// <returns>The final target, or the path itself when it is no link or cannot be read.</returns>
    internal static string? Followed(string? path)
    {
        if (path is not { Length: > 0 })
        {
            return path;
        }

        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }
}

/// <summary>What deciding a route asks of the computer beyond where the process runs.</summary>
/// <param name="Exists">Whether a file or folder exists, for a package manager's record of keypaste.</param>
/// <param name="OwnerOf">The package a manager's tool says owns a file, or null.</param>
/// <param name="IsMountedDiskImage">Whether a volume under <c>/Volumes</c> is a mounted disk image, as <c>hdiutil info</c> lists.</param>
internal sealed record InstallProbe(Func<string, bool> Exists, Func<string, string, string?> OwnerOf, Func<string, bool> IsMountedDiskImage);

/// <summary>How a package manager's install is told apart.</summary>
/// <param name="By">The package manager.</param>
/// <param name="Systems">The systems it installs keypaste on.</param>
/// <param name="PathContains">A part of the program's path, with forward slashes, that only its install has.</param>
/// <param name="Records">keypaste's record in the manager, of which one must exist: absolute, or beside the program.</param>
/// <param name="OwnerTool">The manager's tool asked which package owns the program, which must answer <c>keypaste</c>; null for none.</param>
/// <param name="UpdateCommand">What updates its install.</param>
/// <param name="RemoveCommand">What removes its install.</param>
internal sealed record PackageSign(InstalledBy By, IReadOnlyList<HostSystem> Systems, string PathContains, IReadOnlyList<string> Records, string? OwnerTool, string UpdateCommand, string RemoveCommand);
