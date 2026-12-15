using System.Runtime.InteropServices;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Install;

/// <summary>How this copy of the app was installed, which decides the package an update downloads and how it is put in place.</summary>
public enum UpdateKind
{
    /// <summary><c>keypaste.app</c> on a Mac, updated from the release's DMG.</summary>
    MacBundle,

    /// <summary>The per-user MSI's install on Windows, updated by the release's MSI.</summary>
    WindowsInstaller,

    /// <summary>An AppImage on Linux, replaced by the release's AppImage.</summary>
    LinuxAppImage,
}

/// <summary>A copy of the app that can update itself, and the file an update replaces or restarts.</summary>
/// <param name="Kind">How it was installed.</param>
/// <param name="Architecture">The process's architecture, so an update keeps to the package built for this CPU.</param>
/// <param name="InstalledPath">The bundle on macOS, the program on Windows, the AppImage on Linux.</param>
public sealed record UpdateTarget(UpdateKind Kind, Architecture Architecture, string InstalledPath)
{
    /// <summary>The release's runtime identifier for this kind and architecture, as <c>release-targets.json</c> names it.</summary>
    public string Rid => (Kind, Architecture) switch
    {
        (UpdateKind.MacBundle, Architecture.Arm64) => "osx-arm64",
        (UpdateKind.MacBundle, Architecture.X64) => "osx-x64",
        (UpdateKind.WindowsInstaller, Architecture.X64) => "win-x64",
        (UpdateKind.WindowsInstaller, Architecture.Arm64) => "win-arm64",
        (UpdateKind.LinuxAppImage, Architecture.X64) => "linux-x64",
        (UpdateKind.LinuxAppImage, Architecture.Arm64) => "linux-arm64",
        _ => throw new InvalidOperationException($"release-targets.json publishes no {Kind} package for {Architecture}"),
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

    /// <summary>The running app, when it is one an update can replace.</summary>
    /// <returns>Null for a copy a package manager installed, or one run from a disk image, a source build or an archive, which <see cref="InstallRoute"/> names.</returns>
    public static UpdateTarget? ForThisProcess() => InstallRoute.ForThisProcess(KeypasteProgram.App).SelfUpdate;

    /// <summary>Decides from what the process sees whether it is a copy an update can replace.</summary>
    /// <param name="platform">The kind this operating system's packages are.</param>
    /// <param name="architecture">The process's architecture; each kind publishes a package for x64 and for Arm64 alone.</param>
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
            case UpdateKind.MacBundle when IsPublished(architecture) && processPath is { Length: > 0 }:
                var macOs = Path.GetDirectoryName(processPath);
                var contents = Path.GetDirectoryName(macOs);
                var bundle = Path.GetDirectoryName(contents);

                return bundle is not null
                    && string.Equals(Path.GetFileName(macOs), "MacOS", StringComparison.Ordinal)
                    && string.Equals(Path.GetFileName(contents), "Contents", StringComparison.Ordinal)
                    && bundle.EndsWith(".app", StringComparison.Ordinal)
                    && !bundle.StartsWith("/Volumes/", StringComparison.Ordinal)
                    && !MacAppLocation.IsTranslocated(bundle)
                        ? new UpdateTarget(UpdateKind.MacBundle, architecture, bundle)
                        : null;

            case UpdateKind.WindowsInstaller when IsPublished(architecture) && processPath is { Length: > 0 } && localAppData is { Length: > 0 }:
                var installed = Path.GetFullPath(Path.Combine(localAppData, "Programs", "keypaste"));

                return string.Equals(Path.GetDirectoryName(Path.GetFullPath(processPath)), installed, StringComparison.OrdinalIgnoreCase)
                    ? new UpdateTarget(UpdateKind.WindowsInstaller, architecture, Path.GetFullPath(processPath))
                    : null;

            case UpdateKind.LinuxAppImage when IsPublished(architecture) && appImage is { Length: > 0 } && appDir is { Length: > 0 }:
                var mount = Path.GetFullPath(appDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

                return Path.GetFullPath(appDirectory).StartsWith(mount, StringComparison.Ordinal)
                    ? new UpdateTarget(UpdateKind.LinuxAppImage, architecture, Path.GetFullPath(appImage))
                    : null;

            default:
                return null;
        }
    }

    private static bool IsPublished(Architecture architecture) => architecture is Architecture.X64 or Architecture.Arm64;

}
