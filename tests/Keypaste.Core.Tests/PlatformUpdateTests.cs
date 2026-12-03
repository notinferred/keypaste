using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Keypaste.Core.Processes;
using Keypaste.Core.Updates;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Each platform's checks on a package whose checksum matched: on macOS the copied bundle's signature, team ID,
/// notarization and version; on Windows the MSI's Authenticode signer against the running program's; on Linux an
/// AppImage put in place with its executable bit. A failed check removes what it staged and leaves the installed app (T-67).
/// </summary>
/// <remarks>
/// The mutation each must fail: a team ID, identifier, subject or identity usage not compared; Gatekeeper's verdict or
/// the bundle's version not read; an unsigned running copy taken as matching anything; the staged copy left beside the
/// app; the swap made before the app quits, or not undone when its second rename fails; the executable bit dropped.
/// </remarks>
[Trait("Level", "Process")]
public sealed class PlatformUpdateTests : IDisposable
{
    private const string _team = "ABCDE12345";
    private const string _subject = "CN=Dan Ochoa Barrios, O=Dan Ochoa Barrios, L=Example, S=Example, C=US";
    private const string _identity = "1.3.6.1.4.1.311.97.123456789.1.2";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-platform-update-").FullName;
    private readonly RecordingLauncher _launcher = new();

    public void Dispose()
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(_directory, "*", SearchOption.AllDirectories))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Directory.Delete(_directory, recursive: true);
    }

    private static FakeVersion Version => new("1.0.1");

    [Fact]
    public void A_mac_bundle_passing_every_check_waits_beside_the_app_for_it_to_quit()
    {
        var (target, tools) = MacFixture();

        var install = new MacBundleUpdate(tools, _launcher).Prepare(Dmg(), Version.Parsed, target, Staging());
        install.Relaunch(4242);

        Assert.True(install.IsReady);
        Assert.Equal("old", File.ReadAllText(Path.Combine(target.InstalledPath, "marker")));
        var (file, arguments) = Assert.Single(_launcher.Started);
        Assert.Equal("/bin/sh", file);
        Assert.Equal(["-c", MacBundleUpdate.FinishScript, "keypaste-update", "4242", target.InstalledPath], arguments.Take(5));
        Assert.Equal("new", File.ReadAllText(Path.Combine(arguments[5], "marker")));
        Assert.Equal(Path.GetDirectoryName(target.InstalledPath), Path.GetDirectoryName(arguments[5]));
        Assert.Equal(Path.GetDirectoryName(target.InstalledPath), Path.GetDirectoryName(arguments[6]));
        Assert.Equal("/usr/bin/open", arguments[7]);
        Assert.Contains(tools.Calls, call => call.StartsWith("/usr/bin/hdiutil detach", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("wrong-team", UpdateRefusal.WrongPublisher)]
    [InlineData("wrong-identifier", UpdateRefusal.WrongPublisher)]
    [InlineData("unsigned-update", UpdateRefusal.WrongPublisher)]
    [InlineData("tampered", UpdateRefusal.SignatureInvalid)]
    [InlineData("not-a-disk-image", UpdateRefusal.SignatureInvalid)]
    [InlineData("no-app-in-image", UpdateRefusal.SignatureInvalid)]
    [InlineData("unsigned-running", UpdateRefusal.UnsignedRunningCopy)]
    [InlineData("not-notarized", UpdateRefusal.NotNotarized)]
    [InlineData("rejected", UpdateRefusal.NotNotarized)]
    [InlineData("older-bundle", UpdateRefusal.NotNewer)]
    public void A_mac_bundle_failing_a_check_is_refused_and_removed(string fault, UpdateRefusal expected)
    {
        var (target, tools) = MacFixture(fault);

        var install = new MacBundleUpdate(tools, _launcher).Prepare(Dmg(), Version.Parsed, target, Staging());

        Assert.Equal(expected, install.Refusal);
        Assert.Equal("old", File.ReadAllText(Path.Combine(target.InstalledPath, "marker")));
        Assert.Equal(["keypaste.app"], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(target.InstalledPath)!).Select(Path.GetFileName));
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public void The_mac_finish_swaps_the_bundle_only_after_the_app_ends()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the finish runs under /bin/sh");
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        var bundle = Bundle(applications, "keypaste.app", "old");
        var staged = Bundle(applications, ".keypaste-update-1.app", "new");
        var previous = Path.Combine(applications, ".keypaste-previous-1.app");

        Assert.Equal(0, Shell(MacBundleUpdate.FinishScript, Ended(), bundle, staged, previous, "true"));

        Assert.Equal("new", File.ReadAllText(Path.Combine(bundle, "marker")));
        Assert.Equal(["keypaste.app"], Directory.EnumerateFileSystemEntries(applications).Select(Path.GetFileName));
    }

    [Fact]
    public void The_mac_finish_puts_the_old_bundle_back_when_the_new_one_cannot_move_in()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the finish runs under /bin/sh");
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        var bundle = Bundle(applications, "keypaste.app", "old");
        var previous = Path.Combine(applications, ".keypaste-previous-1.app");

        Shell(MacBundleUpdate.FinishScript, Ended(), bundle, Path.Combine(applications, ".keypaste-update-gone.app"), previous, "true");

        Assert.Equal("old", File.ReadAllText(Path.Combine(bundle, "marker")));
        Assert.Equal(["keypaste.app"], Directory.EnumerateFileSystemEntries(applications).Select(Path.GetFileName));
    }

    [Fact]
    public void A_windows_installer_signed_by_the_running_programs_publisher_is_installed_after_the_app_quits()
    {
        var tools = new WindowsTools();
        var update = new WindowsInstallerUpdate(tools, _launcher, @"C:\Windows");

        var install = update.Prepare(@"C:\Users\o'brien\.keypaste\updates\1.0.1\keypaste-app-1.0.1-win-x64.msi", Version.Parsed, WindowsTarget, Staging());
        install.Relaunch(77);

        Assert.True(install.IsReady);
        var (file, arguments) = Assert.Single(_launcher.Started);
        Assert.Equal(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", file);
        Assert.Equal(
            "Wait-Process -Id 77 -ErrorAction SilentlyContinue; "
            + @"Start-Process -FilePath 'C:\Windows\System32\msiexec.exe' -ArgumentList @('/i', '""C:\Users\o''brien\.keypaste\updates\1.0.1\keypaste-app-1.0.1-win-x64.msi""', '/passive', '/norestart') -Wait; "
            + @"Start-Process -FilePath 'C:\Users\o''brien\AppData\Local\Programs\keypaste\keypaste-app.exe'",
            arguments[^1]);
    }

    [Theory]
    [InlineData("wrong-subject", UpdateRefusal.WrongPublisher)]
    [InlineData("wrong-identity", UpdateRefusal.WrongPublisher)]
    [InlineData("no-identity", UpdateRefusal.WrongPublisher)]
    [InlineData("tampered", UpdateRefusal.SignatureInvalid)]
    [InlineData("unsigned-update", UpdateRefusal.SignatureInvalid)]
    [InlineData("unsigned-running", UpdateRefusal.UnsignedRunningCopy)]
    [InlineData("no-powershell", UpdateRefusal.UnsignedRunningCopy)]
    public void A_windows_installer_from_another_signer_is_refused(string fault, UpdateRefusal expected)
    {
        var install = new WindowsInstallerUpdate(new WindowsTools(fault), _launcher, @"C:\Windows")
            .Prepare(@"C:\staging\keypaste-app-1.0.1-win-x64.msi", Version.Parsed, WindowsTarget, Staging());

        Assert.Equal(expected, install.Refusal);
        Assert.Empty(_launcher.Started);
    }

    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("o'brien", "'o''brien'")]
    [InlineData("o\u2019brien", "'o\u2019\u2019brien'")]
    [InlineData("a\u2018b\u201Ac\u201Bd", "'a\u2018\u2018b\u201A\u201Ac\u201B\u201Bd'")]
    [InlineData("$(evil) `n \"x\"", "'$(evil) `n \"x\"'")]
    public void A_path_is_one_powershell_literal_whatever_it_holds(string text, string literal) =>
        Assert.Equal(literal, WindowsInstallerUpdate.Quoted(text));

    [Fact]
    public void An_appimage_replaces_the_installed_one_keeping_its_executable_bit()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "AppImages are Linux's");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var installed = Path.Combine(Directory.CreateDirectory(Path.Combine(_directory, "Apps")).FullName, "keypaste.AppImage");
        File.WriteAllBytes(installed, AppImage("old"));
        File.SetUnixFileMode(installed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        var package = Path.Combine(_directory, "keypaste-app-1.0.1-linux-x64.AppImage");
        File.WriteAllBytes(package, AppImage("new"));
        File.SetUnixFileMode(package, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var install = new LinuxAppImageUpdate(_launcher).Prepare(package, Version.Parsed, new UpdateTarget(UpdateKind.LinuxAppImage, installed), Staging());
        install.Relaunch(9);

        Assert.True(install.IsReady);
        Assert.Equal(AppImage("new"), File.ReadAllBytes(installed));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, File.GetUnixFileMode(installed));
        Assert.Equal(["keypaste.AppImage"], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(installed)!).Select(Path.GetFileName));
        var (file, arguments) = Assert.Single(_launcher.Started);
        Assert.Equal("/bin/sh", file);
        Assert.Equal(["-c", LinuxAppImageUpdate.FinishScript, "keypaste-update", "9", installed], arguments);
    }

    [Fact]
    public void A_file_that_is_not_an_appimage_is_refused_and_the_installed_one_kept()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "AppImages are Linux's");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var installed = Path.Combine(_directory, "keypaste.AppImage");
        File.WriteAllBytes(installed, AppImage("old"));
        var package = Path.Combine(_directory, "package");
        File.WriteAllBytes(package, Encoding.ASCII.GetBytes("#!/bin/sh\necho not an AppImage\n"));

        var install = new LinuxAppImageUpdate(_launcher).Prepare(package, Version.Parsed, new UpdateTarget(UpdateKind.LinuxAppImage, installed), Staging());

        Assert.Equal(UpdateRefusal.SignatureInvalid, install.Refusal);
        Assert.Equal(AppImage("old"), File.ReadAllBytes(installed));
    }

    [Fact]
    public void An_appimage_in_a_folder_keypaste_cannot_write_is_refused_and_kept()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.UserName == "root", "a folder root or Windows can always write");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateDirectory(Path.Combine(_directory, "opt")).FullName;
        var installed = Path.Combine(folder, "keypaste.AppImage");
        File.WriteAllBytes(installed, AppImage("old"));
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var package = Path.Combine(_directory, "keypaste-app-1.0.1-linux-x64.AppImage");
        File.WriteAllBytes(package, AppImage("new"));

        var install = new LinuxAppImageUpdate(_launcher).Prepare(package, Version.Parsed, new UpdateTarget(UpdateKind.LinuxAppImage, installed), Staging());

        Assert.Equal(UpdateRefusal.CannotReplace, install.Refusal);
        Assert.Equal(AppImage("old"), File.ReadAllBytes(installed));
        Assert.Equal(["keypaste.AppImage"], Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Each_package_name_is_the_one_the_release_definition_publishes()
    {
        using var definition = JsonDocument.Parse(File.ReadAllText(Path.Combine(VendoredWordList.RepoRoot(), "release-targets.json")));
        var patterns = definition.RootElement.GetProperty("components").GetProperty("app").GetProperty("targets").EnumerateArray()
            .SelectMany(target => target.TryGetProperty("packages", out var packages)
                ? packages.EnumerateArray().Select(package => package.GetProperty("pattern").GetString()!.Replace("{version}", "1.0.1", StringComparison.Ordinal).Replace("{rid}", target.GetProperty("rid").GetString(), StringComparison.Ordinal))
                : [])
            .ToHashSet(StringComparer.Ordinal);

        foreach (var kind in Enum.GetValues<UpdateKind>())
        {
            Assert.Contains(new UpdateTarget(kind, "/x").PackageName(Version.Parsed), patterns);
        }
    }

    [Theory]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/Applications/keypaste.app/Contents/MacOS/keypaste-app", "/Applications/keypaste.app")]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/Users/maya/Applications/keypaste.app/Contents/MacOS/keypaste-app", "/Users/maya/Applications/keypaste.app")]
    [InlineData(UpdateKind.MacBundle, Architecture.X64, "/Applications/keypaste.app/Contents/MacOS/keypaste-app", null)]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/Volumes/keypaste/keypaste.app/Contents/MacOS/keypaste-app", null)]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/private/var/folders/x/AppTranslocation/1/d/keypaste.app/Contents/MacOS/keypaste-app", null)]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/Users/maya/src/keypaste/artifacts/bin/keypaste-app", null)]
    public void Only_an_installed_bundle_on_apple_silicon_updates_itself(UpdateKind kind, Architecture architecture, string processPath, string? bundle)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");

        Assert.Equal(bundle, UpdateTarget.Find(kind, architecture, processPath, Path.GetDirectoryName(processPath)!, null, null, null)?.InstalledPath);
    }

    [Fact]
    public void Only_a_running_appimage_updates_itself_on_linux()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");

        Assert.Equal(
            "/home/maya/Apps/keypaste.AppImage",
            UpdateTarget.Find(UpdateKind.LinuxAppImage, Architecture.X64, "/tmp/.mount_keyp1/usr/bin/keypaste-app", "/tmp/.mount_keyp1/usr/bin/", "/home/maya/Apps/keypaste.AppImage", "/tmp/.mount_keyp1", null)?.InstalledPath);
        Assert.Null(UpdateTarget.Find(UpdateKind.LinuxAppImage, Architecture.X64, "/opt/keypaste/keypaste-app", "/opt/keypaste/", "/home/maya/Apps/keypaste.AppImage", "/tmp/.mount_keyp1", null));
        Assert.Null(UpdateTarget.Find(UpdateKind.LinuxAppImage, Architecture.X64, "/opt/keypaste/keypaste-app", "/opt/keypaste/", null, null, null));
        Assert.Null(UpdateTarget.Find(UpdateKind.LinuxAppImage, Architecture.Arm64, "/tmp/.mount_keyp1/usr/bin/keypaste-app", "/tmp/.mount_keyp1/usr/bin/", "/home/maya/Apps/keypaste.AppImage", "/tmp/.mount_keyp1", null));
    }

    private static UpdateTarget WindowsTarget => new(UpdateKind.WindowsInstaller, @"C:\Users\o'brien\AppData\Local\Programs\keypaste\keypaste-app.exe");

    private string Staging() => Directory.CreateDirectory(Path.Combine(_directory, "staging", Guid.NewGuid().ToString("N"))).FullName;

    private string Dmg()
    {
        var dmg = Path.Combine(_directory, "keypaste-app-1.0.1-osx-arm64.dmg");
        File.WriteAllText(dmg, "disk image");
        return dmg;
    }

    private (UpdateTarget Target, MacTools Tools) MacFixture(string fault = "")
    {
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        var bundle = Bundle(applications, "keypaste.app", "old");
        return (new UpdateTarget(UpdateKind.MacBundle, bundle), new MacTools(bundle, fault));
    }

    private static string Bundle(string parent, string name, string marker)
    {
        var bundle = Directory.CreateDirectory(Path.Combine(parent, name, "Contents")).Parent!.FullName;
        File.WriteAllText(Path.Combine(bundle, "marker"), marker);
        return bundle;
    }

    private static byte[] AppImage(string body) => [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, (byte)'A', (byte)'I', 2, .. Encoding.ASCII.GetBytes(body)];

    // A process id above every system's limit, so the finish finds the app already gone.
    private static string Ended() => "99999999";

    private static int Shell(string script, params string[] arguments)
    {
        var info = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        foreach (var argument in (string[])["-c", script, "keypaste-update", .. arguments])
        {
            info.ArgumentList.Add(argument);
        }

        using var shell = Process.Start(info)!;
        Assert.True(shell.WaitForExit(TimeSpan.FromSeconds(30)));
        return shell.ExitCode;
    }

    private sealed record FakeVersion(string Text)
    {
        internal Infrastructure.SemanticVersion Parsed => FakeDownloads.Parse(Text);
    }

    private sealed class RecordingLauncher : IUpdateLauncher
    {
        internal List<(string File, string[] Arguments)> Started { get; } = [];

        public void Start(string fileName, IReadOnlyList<string> arguments) => Started.Add((fileName, [.. arguments]));
    }

    /// <summary>hdiutil, ditto, codesign, spctl and plutil as a Mac answers for a release's DMG, with one fault.</summary>
    private sealed class MacTools(string running, string fault) : IProcessRunner
    {
        internal List<string> Calls { get; } = [];

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            Calls.Add($"{fileName} {string.Join(' ', arguments)}");
            var path = arguments[^1];

            return (fileName, arguments[0]) switch
            {
                (MacBundleUpdate.Hdiutil, "attach") when fault == "not-a-disk-image" => Exit(1, error: "hdiutil: attach failed - image not recognized"),
                (MacBundleUpdate.Hdiutil, "attach") => Mount(path),
                (MacBundleUpdate.Hdiutil, "detach") => Exit(0),
                (MacBundleUpdate.Ditto, _) => Copy(arguments[0], arguments[1]),
                (MacBundleUpdate.Codesign, "--verify") => fault == "tampered" ? Exit(1, error: $"{path}: a sealed resource is missing or invalid") : Exit(0),
                (MacBundleUpdate.Codesign, "-d") => Exit(0, error: Signature(path)),
                (MacBundleUpdate.Spctl, _) => fault switch
                {
                    "not-notarized" => Exit(0, error: $"{path}: accepted\nsource=Developer ID\norigin=Developer ID Application: Someone ({_team})"),
                    "rejected" => Exit(3, error: $"{path}: rejected\nsource=Unnotarized Developer ID"),
                    _ => Exit(0, error: $"{path}: accepted\nsource=Notarized Developer ID\norigin=Developer ID Application: Dan Ochoa Barrios ({_team})"),
                },
                (MacBundleUpdate.Plutil, _) => Exit(0, output: fault == "older-bundle" ? "1.0.0\n" : "1.0.1\n"),
                _ => Exit(127, error: "unexpected tool"),
            };
        }

        private string Signature(string path)
        {
            var isRunning = string.Equals(path, running, StringComparison.Ordinal);
            var team = (isRunning, fault) switch
            {
                (true, "unsigned-running") => "not set",
                (false, "wrong-team") => "ZZZZZ99999",
                (false, "unsigned-update") => "not set",
                _ => _team,
            };
            var identifier = !isRunning && fault == "wrong-identifier" ? "com.example.other" : "com.keypaste.app";
            return $"Executable={path}/Contents/MacOS/keypaste-app\nIdentifier={identifier}\nFormat=app bundle with Mach-O thin (arm64)\nTeamIdentifier={team}\n";
        }

        private ProcessResult Mount(string mountPoint)
        {
            if (fault != "no-app-in-image")
            {
                Bundle(mountPoint, "keypaste.app", "new");
            }

            return Exit(0, output: $"/dev/disk9s1\tApple_HFS\t{mountPoint}\n");
        }

        private static ProcessResult Copy(string source, string destination)
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(destination, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }

            Directory.CreateDirectory(Path.Combine(destination, "Contents"));
            return Exit(0);
        }

        private static ProcessResult Exit(int code, string output = "", string error = "") => new(true, code, output, error);
    }

    /// <summary>Windows PowerShell's Get-AuthenticodeSignature as it answers for the running program and an MSI, with one fault.</summary>
    private sealed class WindowsTools(string fault = "") : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            if (fault == "no-powershell")
            {
                return new ProcessResult(false, -1, string.Empty, string.Empty);
            }

            var script = arguments[^1];
            var isRunning = script.Contains("keypaste-app.exe", StringComparison.Ordinal);
            var status = (isRunning, fault) switch
            {
                (true, "unsigned-running") => "NotSigned",
                (false, "unsigned-update") => "NotSigned",
                (false, "tampered") => "HashMismatch",
                _ => "Valid",
            };
            var subject = !isRunning && fault == "wrong-subject" ? "CN=Someone Else, O=Someone Else, C=US" : _subject;
            var identity = (isRunning, fault) switch
            {
                (false, "wrong-identity") => ["usage=1.3.6.1.4.1.311.97.987654321.1.2"],
                (false, "no-identity") => [],
                _ => (string[])[$"usage={_identity}"],
            };
            string[] lines = status == "NotSigned"
                ? [$"status={status}"]
                : [$"status={status}", $"subject={subject}", "usage=1.3.6.1.5.5.7.3.3", .. identity];

            return new ProcessResult(true, 0, string.Join("\r\n", lines) + "\r\n", string.Empty);
        }
    }
}
