using System.Runtime.InteropServices;
using Keypaste.Core.Install;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// One answer to how a copy was installed serves the app's Settings, its updater and <c>keypaste update</c>: a package
/// manager's copy names its command and never updates itself, a Mac copy on its disk image or another disk is told to move,
/// an archive's copy is pointed to the installer, and only an installed app updates itself.
/// </summary>
/// <remarks>
/// The mutation each must fail: a package manager matched without keypaste's own record in it, or by a generic database; the
/// updater turned off for Homebrew's cask or winget's MSI; a USB drive called a disk image; Gatekeeper's temporary copy
/// taken for an installed app; an archive offered an installer its system has none of; a link not followed to where its
/// package manager put keypaste; Windows paths compared with case or the wrong slashes.
/// </remarks>
[Trait("Level", "Unit")]
public sealed class InstallRouteTests
{
    private const string _onImage = "/Volumes/keypaste/keypaste.app/Contents/MacOS/keypaste-app";

    [Theory]
    [InlineData("/Applications/keypaste.app/Contents/MacOS/keypaste-app", InstalledBy.App)]
    [InlineData("/private/var/folders/x/AppTranslocation/1/d/keypaste.app/Contents/MacOS/keypaste-app", InstalledBy.DiskImage)]
    [InlineData("/Users/maya/src/keypaste/artifacts/bin/keypaste-app", InstalledBy.Unknown)]
    public void A_mac_app_updates_itself_only_once_installed(string program, InstalledBy expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        var route = Route(KeypasteProgram.App, Mac(program));

        Assert.Equal(expected, route.By);
        Assert.Equal(expected == InstalledBy.App, route.SelfUpdate is not null);
        Assert.Null(route.UpdateCommand);
    }

    [Fact]
    public void A_volume_is_the_disk_image_only_when_hdiutil_lists_it_as_one()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");

        Assert.Equal(InstalledBy.DiskImage, RouteWith(KeypasteProgram.App, Mac(_onImage), images: ["/Volumes/keypaste"]).By);
        Assert.Equal(InstalledBy.OtherVolume, Route(KeypasteProgram.App, Mac(_onImage)).By);
        Assert.Equal(InstalledBy.OtherVolume, RouteWith(KeypasteProgram.App, Mac("/Volumes/USB Stick/keypaste.app/Contents/MacOS/keypaste-app"), images: ["/Volumes/keypaste"]).By);
    }

    [Fact]
    public void Homebrews_cask_app_updates_itself()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");

        var route = Route(KeypasteProgram.App, Mac("/Applications/keypaste.app/Contents/MacOS/keypaste-app"), "/opt/homebrew/Caskroom/keypaste", "/opt/homebrew/Caskroom/keypaste/1.0.2");

        Assert.Equal(InstalledBy.App, route.By);
        Assert.NotNull(route.SelfUpdate);
    }

    [Theory]
    [InlineData(InstalledBy.Homebrew, null, "brew uninstall keypaste", LastRemovalStep.RunRemoveCommand)]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, "brew uninstall --cask keypaste", LastRemovalStep.RunRemoveCommand)]
    [InlineData(InstalledBy.App, UpdateKind.WindowsInstaller, null, LastRemovalStep.WindowsSettingsApps)]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, null, LastRemovalStep.MacTrash)]
    [InlineData(InstalledBy.App, UpdateKind.LinuxAppImage, null, LastRemovalStep.DeleteAppImage)]
    [InlineData(InstalledBy.Archive, null, null, LastRemovalStep.DeleteArchiveFiles)]
    [InlineData(InstalledBy.DiskImage, null, null, LastRemovalStep.DeleteApp)]
    [InlineData(InstalledBy.Unknown, null, null, LastRemovalStep.DeleteApp)]
    public void Each_route_names_what_removes_keypaste_itself_last(InstalledBy by, UpdateKind? kind, string? command, LastRemovalStep last) =>
        Assert.Equal(last, new InstallRoute(by, kind is { } updates ? new UpdateTarget(updates, Architecture.X64, "/installed") : null, null) { RemoveCommand = command }.LastRemovalStep);

    [Theory]
    [InlineData("/opt/homebrew/Caskroom/keypaste")]
    [InlineData("/usr/local/Caskroom/keypaste")]
    public void Homebrews_cask_names_its_removal_once_its_record_is_there_for_the_app_and_its_command(string record)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");

        Assert.Equal("brew uninstall --cask keypaste", Route(KeypasteProgram.App, Mac("/Applications/keypaste.app/Contents/MacOS/keypaste-app"), record).RemoveCommand);
        Assert.Equal("brew uninstall --cask keypaste", Route(KeypasteProgram.Cli, Mac("/Applications/keypaste.app/Contents/MacOS/keypaste"), record).RemoveCommand);
        Assert.Null(Route(KeypasteProgram.App, Mac("/Applications/keypaste.app/Contents/MacOS/keypaste-app")).RemoveCommand);

        // A copy put elsewhere is not the one Homebrew would remove.
        Assert.Null(Route(KeypasteProgram.App, Mac("/Users/maya/Downloads/keypaste.app/Contents/MacOS/keypaste-app"), record).RemoveCommand);
    }

    [Theory]
    [InlineData("/opt/homebrew/Cellar/keypaste/1.0.2/bin/keypaste", "/opt/homebrew/Cellar/keypaste/1.0.2/INSTALL_RECEIPT.json")]
    [InlineData("/usr/local/Cellar/keypaste/1.0.2/bin/keypaste", "/usr/local/Cellar/keypaste/1.0.2/INSTALL_RECEIPT.json")]
    public void Homebrews_formula_names_its_upgrade_once_its_receipt_is_there(string program, string receipt)
    {
        Assert.Equal(new InstallRoute(InstalledBy.Homebrew, null, "brew upgrade keypaste") { RemoveCommand = "brew uninstall keypaste" }, Route(KeypasteProgram.Cli, Mac(program), receipt));
        Assert.Equal(InstalledBy.Archive, Route(KeypasteProgram.Cli, Mac(program)).By);
    }

    [Fact]
    public void Homebrews_formula_on_linux_names_its_upgrade() =>
        Assert.Equal(
            new InstallRoute(InstalledBy.Homebrew, null, "brew upgrade keypaste") { RemoveCommand = "brew uninstall keypaste" },
            Route(KeypasteProgram.Cli, Linux("/home/linuxbrew/.linuxbrew/Cellar/keypaste/1.0.2/bin/keypaste"), "/home/linuxbrew/.linuxbrew/Cellar/keypaste/1.0.2/INSTALL_RECEIPT.json"));

    [Theory]
    [InlineData(@"C:\Users\maya\scoop\apps\keypaste\current\keypaste.exe", KeypasteProgram.Cli, "scoop update keypaste", "scoop uninstall keypaste", "scoop-install.json")]
    [InlineData(@"C:\Users\maya\Scoop\Apps\keypaste\1.0.2\keypaste.exe", KeypasteProgram.Cli, "scoop update keypaste", "scoop uninstall keypaste", "scoop-install.json")]
    [InlineData(@"C:\Users\maya\scoop\apps\keypaste-app\current\keypaste-app.exe", KeypasteProgram.App, "scoop update keypaste-app", "scoop uninstall keypaste-app", "scoop-install.json")]
    [InlineData(@"C:\Users\maya\scoop\apps\keypaste-app\current\keypaste.exe", KeypasteProgram.Cli, "scoop update keypaste-app", "scoop uninstall keypaste-app", "scoop-install.json")]
    [InlineData(@"C:\Users\maya\scoop\apps\keypaste\current\keypaste.exe", KeypasteProgram.Cli, "scoop update keypaste", "scoop uninstall keypaste", "install.json")]
    [InlineData(@"C:\Users\maya\scoop\apps\keypaste-app\current\keypaste-app.exe", KeypasteProgram.App, "scoop update keypaste-app", "scoop uninstall keypaste-app", "install.json")]
    public void Scoop_names_its_update_and_removal_whatever_the_case_once_its_install_record_is_there(string program, KeypasteProgram which, string command, string removal, string recordName)
    {
        var record = program[..(program.LastIndexOf('\\') + 1)] + recordName;

        Assert.Equal(new InstallRoute(InstalledBy.Scoop, null, command) { RemoveCommand = removal }, Route(which, Windows(program), record));
        Assert.NotEqual(InstalledBy.Scoop, Route(which, Windows(program)).By);
    }

    [Fact]
    public void The_msi_updates_itself_however_it_was_started()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the paths are Windows paths");
        var route = Route(KeypasteProgram.App, Windows(@"C:\Users\maya\AppData\Local\Programs\keypaste\keypaste-app.exe"));

        Assert.Equal(InstalledBy.App, route.By);
        Assert.Equal(UpdateKind.WindowsInstaller, route.SelfUpdate?.Kind);
    }

    [Fact]
    public void The_command_inside_an_installed_app_is_the_apps_to_update() => Assert.Equal(
        InstalledBy.App,
        OperatingSystem.IsWindows()
            ? Route(KeypasteProgram.Cli, Windows(@"C:\Users\maya\AppData\Local\Programs\keypaste\keypaste.exe")).By
            : Route(KeypasteProgram.Cli, Mac("/Applications/keypaste.app/Contents/MacOS/keypaste")).By);

    [Fact]
    public void Apt_is_told_by_keypastes_own_package_list() =>
        Assert.Equal(
            new InstallRoute(InstalledBy.Apt, null, "sudo apt update && sudo apt install --only-upgrade keypaste") { RemoveCommand = "sudo apt purge keypaste" },
            Route(KeypasteProgram.App, Linux("/usr/lib/keypaste/keypaste-app"), "/var/lib/dpkg/info/keypaste.list"));

    [Fact]
    public void Dnf_is_told_by_rpm_naming_keypaste_as_the_programs_owner()
    {
        var program = Linux("/usr/lib/keypaste/keypaste-app");

        Assert.Equal(new InstallRoute(InstalledBy.Dnf, null, "sudo dnf upgrade keypaste") { RemoveCommand = "sudo dnf remove keypaste" }, RouteWith(KeypasteProgram.App, program, owner: "keypaste"));
        Assert.Equal(InstalledBy.Archive, RouteWith(KeypasteProgram.App, program, owner: "keypaste-lookalike").By);
    }

    [Fact]
    public void A_package_database_without_keypastes_record_is_no_package_manager() =>
        Assert.Equal(InstalledBy.Archive, Route(KeypasteProgram.App, Linux("/usr/lib/keypaste/keypaste-app"), "/var/lib/rpm", "/usr/lib/sysimage/rpm", "/var/lib/dpkg/info/other.list").By);

    [Theory]
    [InlineData(KeypasteProgram.App, Architecture.X64, InstalledBy.Archive)]
    [InlineData(KeypasteProgram.App, Architecture.Arm64, InstalledBy.Unknown)]
    [InlineData(KeypasteProgram.Cli, Architecture.Arm64, InstalledBy.Archive)]
    public void An_unpacked_copy_is_pointed_to_an_installer_only_where_its_system_has_one(KeypasteProgram program, Architecture architecture, InstalledBy expected) =>
        Assert.Equal(expected, Route(program, Linux("/home/maya/keypaste/keypaste-app") with { Architecture = architecture }).By);

    [Theory]
    [InlineData(Architecture.Arm64, InstalledBy.Archive)]
    [InlineData(Architecture.X64, InstalledBy.Archive)]
    [InlineData(Architecture.X86, InstalledBy.Unknown)]
    public void An_unpacked_mac_command_is_an_archive_on_each_cpu_its_archive_is_published_for(Architecture architecture, InstalledBy expected) =>
        Assert.Equal(expected, Route(KeypasteProgram.Cli, Mac("/Users/maya/.local/bin/keypaste") with { Architecture = architecture }).By);

    [Theory]
    [InlineData(KeypasteProgram.App, Architecture.X64, InstalledBy.Archive)]
    [InlineData(KeypasteProgram.App, Architecture.Arm64, InstalledBy.Archive)]
    [InlineData(KeypasteProgram.App, Architecture.X86, InstalledBy.Unknown)]
    [InlineData(KeypasteProgram.Cli, Architecture.Arm64, InstalledBy.Archive)]
    [InlineData(KeypasteProgram.Cli, Architecture.X86, InstalledBy.Unknown)]
    public void An_unpacked_windows_copy_is_an_archive_on_each_cpu_its_package_is_published_for(KeypasteProgram program, Architecture architecture, InstalledBy expected) =>
        Assert.Equal(expected, Route(program, Windows(@"C:\Users\maya\Downloads\keypaste\keypaste-app.exe") with { Architecture = architecture }).By);

    [Fact]
    public void An_unpacked_windows_copy_is_an_archive() =>
        Assert.Equal(
            new InstallRoute(InstalledBy.Archive, null, null),
            Route(KeypasteProgram.App, Windows(@"C:\Users\maya\Downloads\keypaste-app-1.0.1-win-x64\keypaste-app.exe")));

    [Fact]
    public void A_running_appimage_is_the_app()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");
        var place = Linux("/tmp/.mount_keyp1/usr/bin/keypaste-app") with { AppDirectory = "/tmp/.mount_keyp1/usr/bin/", AppImage = "/home/maya/Apps/keypaste.AppImage", AppDir = "/tmp/.mount_keyp1" };

        Assert.Equal(UpdateKind.LinuxAppImage, Route(KeypasteProgram.App, place).SelfUpdate?.Kind);
    }

    [Fact]
    public void Homebrews_bin_link_is_followed_to_the_formulas_keg()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a link needs no privilege only on Unix");
        using var root = new LinkRoot();
        var keg = root.File("homebrew/Cellar/keypaste/1.0.2/bin/keypaste");
        root.File("homebrew/Cellar/keypaste/1.0.2/INSTALL_RECEIPT.json");
        var link = root.Link("homebrew/bin/keypaste", "../Cellar/keypaste/1.0.2/bin/keypaste");

        var followed = InstallRoute.Followed(link);

        Assert.Equal(keg, followed);
        Assert.Equal(InstalledBy.Homebrew, InstallRoute.Find(KeypasteProgram.Cli, Mac(followed!), Real()).By);
    }

    [Fact]
    public void A_program_that_is_no_link_is_its_own_path()
    {
        using var root = new LinkRoot();
        var program = root.File("keypaste");

        Assert.Equal(program, InstallRoute.Followed(program));
    }

    private static InstallRoute Route(KeypasteProgram program, InstallPlace place, params string[] existing) =>
        RouteWith(program, place, existing);

    private static InstallRoute RouteWith(KeypasteProgram program, InstallPlace place, string[]? existing = null, string? owner = null, string[]? images = null) =>
        InstallRoute.Find(program, place, new InstallProbe(
            path => (existing ?? []).Contains(path, StringComparer.Ordinal),
            (_, _) => owner,
            volume => (images ?? []).Contains(volume, StringComparer.Ordinal)));

    private static InstallProbe Real() => new(path => File.Exists(path) || System.IO.Directory.Exists(path), (_, _) => null, _ => false);

    private static InstallPlace Mac(string program) =>
        new(HostSystem.MacOS, Architecture.Arm64, program, Directory(program, '/'), null, null, null);

    private static InstallPlace Linux(string program) =>
        new(HostSystem.Linux, Architecture.X64, program, Directory(program, '/'), null, null, null);

    private static InstallPlace Windows(string program) =>
        new(HostSystem.Windows, Architecture.X64, program, Directory(program, program.Contains('\\', StringComparison.Ordinal) ? '\\' : '/'), null, null, @"C:\Users\maya\AppData\Local");

    private static string Directory(string program, char separator) => program[..(program.LastIndexOf(separator) + 1)];

    /// <summary>A folder of files and links that is removed afterwards.</summary>
    private sealed class LinkRoot : IDisposable
    {
        private readonly string _root = System.IO.Directory.CreateTempSubdirectory("keypaste-route-").FullName;

        public void Dispose() => System.IO.Directory.Delete(_root, recursive: true);

        internal string File(string relative)
        {
            var path = Path.Combine(_root, relative);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, "keypaste");
            return path;
        }

        internal string Link(string relative, string target)
        {
            var path = Path.Combine(_root, relative);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.CreateSymbolicLink(path, target);
            return path;
        }
    }
}
