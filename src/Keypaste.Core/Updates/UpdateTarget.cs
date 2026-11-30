using System.Runtime.InteropServices;
using Keypaste.Core.Linking;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Updates;

/// <summary>How this copy of the app was installed, which decides the package an update downloads and how it is put in place.</summary>
public enum UpdateKind
{
    /// <summary><c>keypaste.app</c> on a Mac with Apple silicon, updated from the release's DMG.</summary>
    MacBundle,

    /// <summary>The per-user MSI's install on 64-bit Windows, updated by the release's MSI.</summary>
    WindowsInstaller,

    /// <summary>An AppImage on 64-bit Linux, replaced by the release's AppImage.</summary>
    LinuxAppImage,
}

/// <summary>A copy of the app that can update itself, and the file an update replaces or restarts.</summary>
/// <param name="Kind">How it was installed.</param>
/// <param name="InstalledPath">The bundle on macOS, the program on Windows, the AppImage on Linux.</param>
public sealed record UpdateTarget(UpdateKind Kind, string InstalledPath)
{
    /// <summary>The release's runtime identifier for this kind, as <c>release-targets.json</c> names it.</summary>
    public string Rid => Kind switch
    {
        UpdateKind.MacBundle => "osx-arm64",
        UpdateKind.WindowsInstaller => "win-x64",
        _ => "linux-x64",
    };

    /// <summary>The package this kind installs from, as <c>release-targets.json</c>'s app patterns name it.</summary>
    /// <param name="version">The release.</param>
    /// <returns>Such as <c>keypaste-app-1.0.1-osx-arm64.dmg</c>.</returns>
    public string PackageName(SemanticVersion version) => Kind switch
    {
        UpdateKind.MacBundle => $"keypaste-app-{version}-{Rid}.dmg",
        UpdateKind.WindowsInstaller => $"keypaste-app-{version}-{Rid}.msi",
        _ => $"keypaste-app-{version}-{Rid}.AppImage",
    };

    /// <summary>The running copy, when it is one an update can replace.</summary>
    /// <returns>Null for a copy run from a disk image, a source build or an archive, which update the way they were installed.</returns>
    public static UpdateTarget? ForThisProcess() => Find(
        OperatingSystem.IsMacOS() ? UpdateKind.MacBundle : OperatingSystem.IsWindows() ? UpdateKind.WindowsInstaller : UpdateKind.LinuxAppImage,
        RuntimeInformation.ProcessArchitecture,
        Environment.ProcessPath,
        AppContext.BaseDirectory,
        Environment.GetEnvironmentVariable("APPIMAGE"),
        Environment.GetEnvironmentVariable("APPDIR"),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>Decides from what the process sees whether it is a copy an update can replace.</summary>
    /// <param name="platform">The kind this operating system's packages are.</param>
    /// <param name="architecture">The process's architecture; each kind has one published package.</param>
    /// <param name="processPath">This process's program.</param>
    /// <param name="appDirectory">The app's own directory.</param>
    /// <param name="appImage">The <c>APPIMAGE</c> variable an AppImage's runtime sets.</param>
    /// <param name="appDir">The <c>APPDIR</c> variable, the AppImage's mount.</param>
    /// <param name="localAppData">Windows's per-user application data folder, under which the MSI installs.</param>
    /// <returns>The target, or null.</returns>
    public static UpdateTarget? Find(UpdateKind platform, Architecture architecture, string? processPath, string appDirectory, string? appImage, string? appDir, string? localAppData)
    {
        switch (platform)
        {
            case UpdateKind.MacBundle when architecture == Architecture.Arm64 && processPath is { Length: > 0 }:
                var macOs = Path.GetDirectoryName(processPath);
                var contents = Path.GetDirectoryName(macOs);
                var bundle = Path.GetDirectoryName(contents);

                return bundle is not null
                    && string.Equals(Path.GetFileName(macOs), "MacOS", StringComparison.Ordinal)
                    && string.Equals(Path.GetFileName(contents), "Contents", StringComparison.Ordinal)
                    && bundle.EndsWith(".app", StringComparison.Ordinal)
                    && !bundle.StartsWith("/Volumes/", StringComparison.Ordinal)
                    && !MacCliLink.IsTranslocated(bundle)
                        ? new UpdateTarget(UpdateKind.MacBundle, bundle)
                        : null;

            case UpdateKind.WindowsInstaller when architecture == Architecture.X64 && processPath is { Length: > 0 } && localAppData is { Length: > 0 }:
                var installed = Path.GetFullPath(Path.Combine(localAppData, "Programs", "keypaste"));

                return string.Equals(Path.GetDirectoryName(Path.GetFullPath(processPath)), installed, StringComparison.OrdinalIgnoreCase)
                    ? new UpdateTarget(UpdateKind.WindowsInstaller, Path.GetFullPath(processPath))
                    : null;

            case UpdateKind.LinuxAppImage when architecture == Architecture.X64 && appImage is { Length: > 0 } && appDir is { Length: > 0 }:
                var mount = Path.GetFullPath(appDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

                return Path.GetFullPath(appDirectory).StartsWith(mount, StringComparison.Ordinal)
                    ? new UpdateTarget(UpdateKind.LinuxAppImage, Path.GetFullPath(appImage))
                    : null;

            default:
                return null;
        }
    }
}
