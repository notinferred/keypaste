using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Keypaste.Core.Install;
using Keypaste.Core.Processes;
using Keypaste.Core.Updates;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Each platform's checks on a package whose checksum matched: on macOS the copied bundle's signature, team ID,
/// notarization and version; on Windows the MSI's Authenticode signer against the running program's; on Linux an
/// AppImage copied beside the installed one with its executable bit. Readying leaves the installed app as it was until the
/// app quits; a failed check removes what it staged (T-67).
/// </summary>
/// <remarks>
/// The mutation each must fail: a team ID, identifier, subject or identity usage not compared; Gatekeeper's verdict or
/// the bundle's version not read; an unsigned running copy taken as matching anything; the staged copy left beside the
/// app; the swap made before the app quits, or not undone when its second rename fails; the executable bit dropped; the
/// app opened after a quit that installed it.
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
        install.Finish(4242, reopen: true);

        Assert.True(install.IsReady);
        Assert.Equal("old", File.ReadAllText(Path.Combine(target.InstalledPath, "marker")));
        var (file, arguments) = Assert.Single(_launcher.Started);
        Assert.Equal("/bin/sh", file);
        Assert.Equal(["-c", MacBundleUpdate.FinishScript, "keypaste-update", "4242", target.InstalledPath], arguments.Take(5));
        Assert.Equal("new", File.ReadAllText(Path.Combine(arguments[5], "marker")));
        Assert.Equal(Path.GetDirectoryName(target.InstalledPath), Path.GetDirectoryName(arguments[5]));
        Assert.Equal(Path.GetDirectoryName(target.InstalledPath), Path.GetDirectoryName(arguments[6]));
        Assert.Equal("/usr/bin/open", arguments[7]);
        Assert.Equal("reopen", arguments[8]);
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
    public void A_mac_update_at_a_quit_leaves_the_new_version_closed()
    {
        var (target, tools) = MacFixture();

        new MacBundleUpdate(tools, _launcher).Prepare(Dmg(), Version.Parsed, target, Staging()).Finish(4242, reopen: false);

        Assert.Equal("stay", Assert.Single(_launcher.Started).Arguments[8]);
    }

    [Fact]
    public void The_mac_finish_opens_the_app_only_when_asked()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the finish runs under /bin/sh");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        var bundle = Bundle(applications, "keypaste.app", "old");
        var opened = Path.Combine(_directory, "opened");
        var opener = Path.Combine(_directory, "opener.sh");
        File.WriteAllText(opener, $"#!/bin/sh\necho \"$1\" > '{opened}'\n");
        File.SetUnixFileMode(opener, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Shell(MacBundleUpdate.FinishScript, Ended(), bundle, Bundle(applications, ".keypaste-update-1.app", "new"), Path.Combine(applications, ".keypaste-previous-1.app"), opener, "stay");
        Assert.False(File.Exists(opened));

        Shell(MacBundleUpdate.FinishScript, Ended(), bundle, Bundle(applications, ".keypaste-update-2.app", "newer"), Path.Combine(applications, ".keypaste-previous-2.app"), opener, "reopen");
        Assert.Equal(bundle, File.ReadAllText(opened).Trim());
        Assert.Equal("newer", File.ReadAllText(Path.Combine(bundle, "marker")));
    }

    [Fact]
    public void A_mac_bundle_readied_at_an_earlier_start_that_still_passes_every_check_is_not_copied_again()
    {
        var (target, tools) = MacFixture();
        var update = new MacBundleUpdate(tools, _launcher);
        update.Prepare(Dmg(), Version.Parsed, target, Staging()).Finish(1, reopen: false);
        tools.Calls.Clear();

        update.Prepare(Dmg(), Version.Parsed, target, Staging()).Finish(2, reopen: false);

        Assert.DoesNotContain(tools.Calls, call => call.StartsWith(MacAppLocation.Hdiutil, StringComparison.Ordinal) || call.StartsWith(MacBundleUpdate.Ditto, StringComparison.Ordinal));
        Assert.Contains(tools.Calls, call => call.StartsWith(MacBundleUpdate.Spctl, StringComparison.Ordinal));
        Assert.Equal(_launcher.Started[0].Arguments[5], _launcher.Started[1].Arguments[5]);
        Assert.Equal(2, Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(target.InstalledPath)!).Count());
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("bundle")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void A_mac_bundle_this_account_may_not_replace_needs_an_administrator_before_anything_downloads(string locked)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows");
        Assert.SkipWhen(Internal.UnixFileFacts.CurrentUser == 0, "the test runs as root, which may write anywhere");
        var (target, tools) = MacFixture();
        var update = new MacBundleUpdate(tools, _launcher);
        Assert.Null(update.RefusalBeforeDownload(target));
        Assert.False(Updater.NeedsAdministrator(target));

        File.SetUnixFileMode(locked == "folder" ? Path.GetDirectoryName(target.InstalledPath)! : target.InstalledPath, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        Assert.Equal(UpdateRefusal.NeedsAdministrator, update.RefusalBeforeDownload(target));
        Assert.True(Updater.NeedsAdministrator(target));
        Assert.False(Updater.NeedsAdministrator(target with { Kind = UpdateKind.LinuxAppImage }));
        Assert.Empty(tools.Calls);
    }

    [Fact]
    public void Removing_what_was_readied_on_a_mac_leaves_only_the_installed_bundle()
    {
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        var bundle = Bundle(applications, "keypaste.app", "old");
        Bundle(applications, ".keypaste-update-1.app", "new");
        Bundle(applications, ".keypaste-previous-1.app", "older");

        new MacBundleUpdate(new MacTools(bundle, ""), _launcher).RemovePrepared(new UpdateTarget(UpdateKind.MacBundle, Architecture.Arm64, bundle));

        Assert.Equal(["keypaste.app"], Directory.EnumerateFileSystemEntries(applications).Select(Path.GetFileName));
        Assert.Equal("old", File.ReadAllText(Path.Combine(bundle, "marker")));
    }

    [Fact]
    public void A_swap_cut_between_its_renames_puts_the_old_bundle_back_rather_than_deleting_it()
    {
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        var bundle = Path.Combine(applications, "keypaste.app");
        Bundle(applications, ".keypaste-previous-1.app", "old");
        Bundle(applications, ".keypaste-update-1.app", "new");

        new MacBundleUpdate(new MacTools(bundle, ""), _launcher).RemovePrepared(new UpdateTarget(UpdateKind.MacBundle, Architecture.Arm64, bundle));

        Assert.Equal(["keypaste.app"], Directory.EnumerateFileSystemEntries(applications).Select(Path.GetFileName));
        Assert.Equal("old", File.ReadAllText(Path.Combine(bundle, "marker")));
    }

    [Fact]
    public void The_mac_finish_ignores_the_termination_a_logout_sends_and_still_swaps()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the finish runs under /bin/sh");
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        var bundle = Bundle(applications, "keypaste.app", "old");
        var staged = Bundle(applications, ".keypaste-update-1.app", "new");
        using var app = Process.Start(new ProcessStartInfo("/bin/sleep", "30") { UseShellExecute = false })!;
        var info = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        foreach (var argument in (string[])["-c", MacBundleUpdate.FinishScript, "keypaste-update", app.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), bundle, staged, Path.Combine(applications, ".keypaste-previous-1.app"), "true", "stay"])
        {
            info.ArgumentList.Add(argument);
        }

        using var finish = Process.Start(info)!;
        // The wait loop's sleep runs only once the trap is set, so a termination sent earlier would end the finish unswapped.
        Eventually.Holds(() => HasChild(finish.Id), TimeSpan.FromSeconds(30), "the finish never reached its wait loop");
        using (var term = Process.Start("/bin/kill", ["-TERM", finish.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]))
        {
            term.WaitForExit();
        }

        app.Kill();
        Assert.True(finish.WaitForExit(TimeSpan.FromSeconds(30)));

        Assert.Equal("new", File.ReadAllText(Path.Combine(bundle, "marker")));
        Assert.Equal(["keypaste.app"], Directory.EnumerateFileSystemEntries(applications).Select(Path.GetFileName));
    }

    [Fact]
    public void Removing_what_was_readied_on_linux_leaves_only_the_installed_appimage()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_directory, "Apps")).FullName;
        var installed = Path.Combine(folder, "keypaste.AppImage");
        File.WriteAllBytes(installed, AppImage("old"));
        File.WriteAllBytes(Path.Combine(folder, ".keypaste.AppImage.0a1b2c3d4e5f.update"), AppImage("new"));
        File.WriteAllBytes(Path.Combine(folder, "notes.txt"), [1]);

        new LinuxAppImageUpdate(_launcher).RemovePrepared(new UpdateTarget(UpdateKind.LinuxAppImage, Architecture.X64, installed));

        Assert.Equal(["keypaste.AppImage", "notes.txt"], Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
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
    public void Move_to_applications_copies_the_running_app_unquarantined_and_checked_then_waits_for_it_to_quit()
    {
        var (running, applications, tools) = MoveFixture();

        var install = Move(running, applications, tools).Prepare();
        install.Finish(4242, reopen: true);

        Assert.True(install.IsReady);
        Assert.Contains(tools.Calls, call => call.StartsWith($"/usr/bin/ditto --noqtn {running} ", StringComparison.Ordinal));
        Assert.Contains(tools.Calls, call => call.StartsWith("/usr/sbin/spctl --assess", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(applications, "keypaste.app")));
        var (file, arguments) = Assert.Single(_launcher.Started);
        Assert.Equal("/bin/sh", file);
        Assert.Equal(["-c", MoveToApplications.MoveScript, "keypaste-move", "4242", Path.Combine(applications, "keypaste.app")], arguments.Take(5));
        Assert.Equal("running", File.ReadAllText(Path.Combine(arguments[5], "marker")));
        Assert.Equal(applications, Path.GetDirectoryName(arguments[5]));
        Assert.Equal(applications, Path.GetDirectoryName(arguments[6]));
        Assert.Equal(["/usr/bin/open", string.Empty, running], arguments[7..]);
    }

    [Theory]
    [InlineData("/Volumes/keypaste", "/Volumes/keypaste")]
    [InlineData("/Volumes/Other Image", "")]
    public void Move_to_applications_ejects_the_volume_only_when_hdiutil_lists_it_as_a_disk_image(string listed, string ejected)
    {
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        const string Running = "/Volumes/keypaste/keypaste.app";
        var tools = new MacTools(Running, string.Empty) { MountedImages = [listed] };

        var install = Move(Running, applications, tools).Prepare();
        install.Finish(4242, reopen: true);

        var (_, arguments) = Assert.Single(_launcher.Started);
        Assert.Equal(ejected, arguments[^2]);
    }

    [Fact]
    public void A_mounted_disk_image_is_read_from_hdiutils_listing_with_its_escapes()
    {
        var tools = new MacTools("/x", string.Empty) { MountedImages = ["/Volumes/A & B"] };

        Assert.True(MacAppLocation.IsMountedDiskImage("/Volumes/A & B", tools));
        Assert.False(MacAppLocation.IsMountedDiskImage("/Volumes/USB Stick", tools));
        Assert.False(MacAppLocation.IsMountedDiskImage("/Volumes/A & B", new MacTools("/x", "no-hdiutil")));
    }

    [Theory]
    [InlineData("newer-installed-foreign")]
    [InlineData("newer-installed-unnotarized")]
    [InlineData("older-installed")]
    public void Move_to_applications_replaces_a_keypaste_there_that_is_older_or_fails_the_checks(string fault)
    {
        var (running, applications, tools) = MoveFixture(fault);
        var installed = Bundle(applications, "keypaste.app", "there");

        var install = Move(running, applications, tools).Prepare();
        install.Finish(4242, reopen: true);

        Assert.True(install.IsReady);
        Assert.Contains(tools.Calls, call => call.StartsWith($"/usr/bin/ditto --noqtn {running} ", StringComparison.Ordinal));
        var (_, arguments) = Assert.Single(_launcher.Started);
        Assert.Equal(installed, arguments[4]);
        Assert.Equal("running", File.ReadAllText(Path.Combine(arguments[5], "marker")));
    }

    [Fact]
    public void A_readied_move_the_app_did_not_quit_into_removes_its_copy()
    {
        var (running, applications, tools) = MoveFixture();

        var install = Move(running, applications, tools).Prepare();
        Assert.Single(Directory.EnumerateDirectories(applications, ".keypaste-update-*.app"));

        install.Discard();

        Assert.Empty(Directory.EnumerateFileSystemEntries(applications));
    }

    [Fact]
    public void The_move_opens_the_original_again_when_nothing_reached_applications()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the move runs under /bin/sh");
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        var reopened = Path.Combine(_directory, "reopened");

        Shell(MoveToApplications.MoveScript, Ended(), Path.Combine(applications, "keypaste.app"), Path.Combine(applications, ".keypaste-update-gone.app"), Path.Combine(applications, ".keypaste-previous-1.app"), "/usr/bin/touch", "/Volumes/never-ejected", reopened);

        Assert.True(File.Exists(reopened));
        Assert.Empty(Directory.EnumerateFileSystemEntries(applications));
    }

    [Theory]
    [InlineData("tampered", UpdateRefusal.SignatureInvalid)]
    [InlineData("not-notarized", UpdateRefusal.NotNotarized)]
    [InlineData("unsigned-running", UpdateRefusal.UnsignedRunningCopy)]
    public void Move_to_applications_refuses_a_copy_failing_a_check_and_leaves_applications_as_it_was(string fault, UpdateRefusal expected)
    {
        var (running, applications, tools) = MoveFixture(fault);

        var install = Move(running, applications, tools).Prepare();

        Assert.Equal(expected, install.Refusal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(applications));
        Assert.Empty(_launcher.Started);
    }

    [Fact]
    public void Move_to_applications_opens_a_newer_keypaste_already_there_rather_than_replacing_it()
    {
        var (running, applications, tools) = MoveFixture("newer-installed");
        var installed = Bundle(applications, "keypaste.app", "newer");

        var install = Move(running, applications, tools).Prepare();
        install.Finish(4242, reopen: true);

        Assert.True(install.IsReady);
        Assert.DoesNotContain(tools.Calls, call => call.StartsWith("/usr/bin/ditto", StringComparison.Ordinal));
        var (_, arguments) = Assert.Single(_launcher.Started);
        Assert.Equal([installed, string.Empty, string.Empty, "/usr/bin/open", string.Empty, running], arguments[4..]);
        Assert.Contains(tools.Calls, call => call.StartsWith($"/usr/sbin/spctl --assess --type execute -vv {installed}", StringComparison.Ordinal));
    }

    [Fact]
    public void The_move_puts_the_copy_in_applications_after_the_app_ends_and_replaces_an_older_one()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the move runs under /bin/sh");
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        var installed = Path.Combine(applications, "keypaste.app");

        Assert.Equal(0, Shell(MoveToApplications.MoveScript, Ended(), installed, Bundle(applications, ".keypaste-update-1.app", "first"), Path.Combine(applications, ".keypaste-previous-1.app"), "true", string.Empty, "/nowhere"));
        Assert.Equal("first", File.ReadAllText(Path.Combine(installed, "marker")));

        Assert.Equal(0, Shell(MoveToApplications.MoveScript, Ended(), installed, Bundle(applications, ".keypaste-update-2.app", "second"), Path.Combine(applications, ".keypaste-previous-2.app"), "true", string.Empty, "/nowhere"));
        Assert.Equal("second", File.ReadAllText(Path.Combine(installed, "marker")));
        Assert.Equal(["keypaste.app"], Directory.EnumerateFileSystemEntries(applications).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("/Volumes/keypaste/keypaste.app", "/Volumes/keypaste")]
    [InlineData("/Volumes/keypaste 1.0.1/keypaste.app", "/Volumes/keypaste 1.0.1")]
    [InlineData("/private/var/folders/x/AppTranslocation/1/d/keypaste.app", null)]
    public void The_move_ejects_only_the_disk_image_the_app_runs_from(string bundle, string? volume) =>
        Assert.Equal(volume, MacAppLocation.VolumeOf(bundle));

    [Fact]
    public void A_windows_installer_signed_by_the_running_programs_publisher_is_installed_after_the_app_quits()
    {
        var tools = new WindowsTools();
        var update = new WindowsInstallerUpdate(tools, _launcher, @"C:\Windows");

        var install = update.Prepare(@"C:\Users\o'brien\.keypaste\updates\1.0.1\keypaste-app-1.0.1-win-x64.msi", Version.Parsed, WindowsTarget, Staging());
        install.Finish(77, reopen: true);
        install.Finish(78, reopen: false);

        Assert.True(install.IsReady);
        var (file, arguments) = _launcher.Started[0];
        Assert.Equal(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", file);
        Assert.Equal(
            "Wait-Process -Id 77 -ErrorAction SilentlyContinue; "
            + @"Start-Process -FilePath 'C:\Windows\System32\msiexec.exe' -ArgumentList @('/i', '""C:\Users\o''brien\.keypaste\updates\1.0.1\keypaste-app-1.0.1-win-x64.msi""', '/passive', '/norestart') -Wait; "
            + @"Start-Process -FilePath 'C:\Users\o''brien\AppData\Local\Programs\keypaste\keypaste-app.exe'",
            arguments[^1]);
        Assert.Equal(
            "Wait-Process -Id 78 -ErrorAction SilentlyContinue; "
            + @"Start-Process -FilePath 'C:\Windows\System32\msiexec.exe' -ArgumentList @('/i', '""C:\Users\o''brien\.keypaste\updates\1.0.1\keypaste-app-1.0.1-win-x64.msi""', '/passive', '/norestart') -Wait",
            _launcher.Started[1].Arguments[^1]);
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
    public void An_appimage_waits_beside_the_installed_one_with_its_executable_bit_until_the_app_quits()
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

        var install = new LinuxAppImageUpdate(_launcher).Prepare(package, Version.Parsed, new UpdateTarget(UpdateKind.LinuxAppImage, Architecture.X64, installed), Staging());
        install.Finish(9, reopen: true);

        Assert.True(install.IsReady);
        Assert.Equal(AppImage("old"), File.ReadAllBytes(installed));
        var (file, arguments) = Assert.Single(_launcher.Started);
        Assert.Equal("/bin/sh", file);
        Assert.Equal(["-c", LinuxAppImageUpdate.FinishScript, "keypaste-update", "9", installed], arguments.Take(5));
        Assert.Equal("reopen", arguments[6]);
        var staged = arguments[5];
        Assert.Equal(Path.GetDirectoryName(installed), Path.GetDirectoryName(staged));
        Assert.Equal(AppImage("new"), File.ReadAllBytes(staged));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, File.GetUnixFileMode(staged));

        Assert.Equal(0, Shell(LinuxAppImageUpdate.FinishScript, Ended(), installed, staged, "stay"));
        Assert.Equal(AppImage("new"), File.ReadAllBytes(installed));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, File.GetUnixFileMode(installed));
        Assert.Equal(["keypaste.AppImage"], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(installed)!).Select(Path.GetFileName));
    }

    [Fact]
    public void Readying_an_appimage_again_removes_the_copy_an_earlier_run_left()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "AppImages are Linux's");
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateDirectory(Path.Combine(_directory, "Apps")).FullName;
        var installed = Path.Combine(folder, "keypaste.AppImage");
        File.WriteAllBytes(installed, AppImage("old"));
        var package = Path.Combine(_directory, "keypaste-app-1.0.1-linux-x64.AppImage");
        File.WriteAllBytes(package, AppImage("new"));
        var target = new UpdateTarget(UpdateKind.LinuxAppImage, Architecture.X64, installed);

        new LinuxAppImageUpdate(_launcher).Prepare(package, Version.Parsed, target, Staging());
        new LinuxAppImageUpdate(_launcher).Prepare(package, Version.Parsed, target, Staging());

        Assert.Equal(2, Directory.EnumerateFileSystemEntries(folder).Count());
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

        var install = new LinuxAppImageUpdate(_launcher).Prepare(package, Version.Parsed, new UpdateTarget(UpdateKind.LinuxAppImage, Architecture.X64, installed), Staging());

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

        var install = new LinuxAppImageUpdate(_launcher).Prepare(package, Version.Parsed, new UpdateTarget(UpdateKind.LinuxAppImage, Architecture.X64, installed), Staging());

        Assert.Equal(UpdateRefusal.CannotReplace, install.Refusal);
        Assert.Equal(AppImage("old"), File.ReadAllBytes(installed));
        Assert.Equal(["keypaste.AppImage"], Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Each_package_the_release_definition_publishes_for_an_updatable_copy_is_the_one_that_copy_downloads()
    {
        using var definition = JsonDocument.Parse(File.ReadAllText(Path.Combine(VendoredWordList.RepoRoot(), "release-targets.json")));
        var published = definition.RootElement.GetProperty("components").GetProperty("app").GetProperty("targets").EnumerateArray()
            .SelectMany(target => target.TryGetProperty("packages", out var packages)
                ? packages.EnumerateArray()
                    .Where(package => package.GetProperty("kind").GetString() is "dmg" or "msi" or "appimage")
                    .Select(package => package.GetProperty("pattern").GetString()!.Replace("{version}", "1.0.1", StringComparison.Ordinal).Replace("{rid}", target.GetProperty("rid").GetString(), StringComparison.Ordinal))
                : [])
            .ToList();
        var downloaded = Enum.GetValues<UpdateKind>()
            .SelectMany(kind => new[] { Architecture.X64, Architecture.Arm64 }.Select(architecture => new UpdateTarget(kind, architecture, "/x").PackageName(Version.Parsed)))
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(published);
        Assert.All(published, name => Assert.Contains(name, downloaded));
    }

    [Theory]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/Applications/keypaste.app/Contents/MacOS/keypaste-app", "/Applications/keypaste.app")]
    [InlineData(UpdateKind.MacBundle, Architecture.X64, "/Applications/keypaste.app/Contents/MacOS/keypaste-app", "/Applications/keypaste.app")]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/Users/maya/Applications/keypaste.app/Contents/MacOS/keypaste-app", "/Users/maya/Applications/keypaste.app")]
    [InlineData(UpdateKind.MacBundle, Architecture.X86, "/Applications/keypaste.app/Contents/MacOS/keypaste-app", null)]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/Volumes/keypaste/keypaste.app/Contents/MacOS/keypaste-app", null)]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/private/var/folders/x/AppTranslocation/1/d/keypaste.app/Contents/MacOS/keypaste-app", null)]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "/Users/maya/src/keypaste/artifacts/bin/keypaste-app", null)]
    public void Only_an_installed_bundle_on_a_published_cpu_updates_itself(UpdateKind kind, Architecture architecture, string processPath, string? bundle)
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
    }

    [Theory]
    [InlineData(UpdateKind.MacBundle, Architecture.Arm64, "osx-arm64")]
    [InlineData(UpdateKind.MacBundle, Architecture.X64, "osx-x64")]
    [InlineData(UpdateKind.MacBundle, Architecture.X86, null)]
    [InlineData(UpdateKind.WindowsInstaller, Architecture.X64, "win-x64")]
    [InlineData(UpdateKind.WindowsInstaller, Architecture.Arm64, "win-arm64")]
    [InlineData(UpdateKind.WindowsInstaller, Architecture.X86, null)]
    [InlineData(UpdateKind.LinuxAppImage, Architecture.X64, "linux-x64")]
    [InlineData(UpdateKind.LinuxAppImage, Architecture.Arm64, "linux-arm64")]
    [InlineData(UpdateKind.LinuxAppImage, Architecture.Arm, null)]
    public void An_installed_copy_updates_from_its_own_cpus_package_and_a_cpu_with_none_does_not_update(UpdateKind kind, Architecture architecture, string? rid)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the paths are Unix paths");

        var found = kind switch
        {
            UpdateKind.MacBundle => UpdateTarget.Find(kind, architecture, "/Applications/keypaste.app/Contents/MacOS/keypaste-app", "/Applications/keypaste.app/Contents/MacOS", null, null, null),
            UpdateKind.WindowsInstaller => UpdateTarget.Find(kind, architecture, "/home/maya/AppData/Local/Programs/keypaste/keypaste-app.exe", "/home/maya/AppData/Local/Programs/keypaste", null, null, "/home/maya/AppData/Local"),
            _ => UpdateTarget.Find(kind, architecture, "/tmp/.mount_keyp1/usr/bin/keypaste-app", "/tmp/.mount_keyp1/usr/bin/", "/home/maya/Apps/keypaste.AppImage", "/tmp/.mount_keyp1", null),
        };

        Assert.Equal(rid, found?.Rid);
    }

    private static UpdateTarget WindowsTarget => new(UpdateKind.WindowsInstaller, Architecture.X64, @"C:\Users\o'brien\AppData\Local\Programs\keypaste\keypaste-app.exe");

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
        return (new UpdateTarget(UpdateKind.MacBundle, Architecture.Arm64, bundle), new MacTools(bundle, fault));
    }

    private (string Running, string Applications, MacTools Tools) MoveFixture(string fault = "")
    {
        var running = Bundle(Directory.CreateDirectory(Path.Combine(_directory, "Volume")).FullName, "keypaste.app", "running");
        var applications = Directory.CreateDirectory(Path.Combine(_directory, "Applications")).FullName;
        return (running, applications, new MacTools(running, fault));
    }

    private MoveToApplications Move(string running, string applications, MacTools tools) => new(tools, _launcher, running, applications, Version.Parsed);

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

    private static bool HasChild(int processId) =>
        Shell("pgrep -P \"$1\" > /dev/null", processId.ToString(System.Globalization.CultureInfo.InvariantCulture)) == 0;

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

        /// <summary>The volumes <c>hdiutil info</c> lists as mounted disk images.</summary>
        internal string[] MountedImages { get; init; } = [];

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            Calls.Add($"{fileName} {string.Join(' ', arguments)}");
            var path = arguments[^1];

            return (fileName, arguments[0]) switch
            {
                (MacAppLocation.Hdiutil, "info") when fault == "no-hdiutil" => new ProcessResult(false, -1, string.Empty, string.Empty),
                (MacAppLocation.Hdiutil, "info") => Exit(0, output: Listing()),
                (MacAppLocation.Hdiutil, "attach") when fault == "not-a-disk-image" => Exit(1, error: "hdiutil: attach failed - image not recognized"),
                (MacAppLocation.Hdiutil, "attach") => Mount(path),
                (MacAppLocation.Hdiutil, "detach") => Exit(0),
                (MacBundleUpdate.Ditto, _) => Copy(arguments[^2], arguments[^1]),
                (MacBundleUpdate.Codesign, "--verify") => fault == "tampered" ? Exit(1, error: $"{path}: a sealed resource is missing or invalid") : Exit(0),
                (MacBundleUpdate.Codesign, "-d") => Exit(0, error: Signature(path)),
                (MacBundleUpdate.Spctl, _) when fault == "newer-installed-unnotarized" && IsInstalled(path) => Exit(3, error: $"{path}: rejected\nsource=Unnotarized Developer ID"),
                (MacBundleUpdate.Spctl, _) => fault switch
                {
                    "not-notarized" => Exit(0, error: $"{path}: accepted\nsource=Developer ID\norigin=Developer ID Application: Someone ({_team})"),
                    "rejected" => Exit(3, error: $"{path}: rejected\nsource=Unnotarized Developer ID"),
                    _ => Exit(0, error: $"{path}: accepted\nsource=Notarized Developer ID\norigin=Developer ID Application: Dan Ochoa Barrios ({_team})"),
                },
                (MacBundleUpdate.Plutil, _) when fault.StartsWith("newer-installed", StringComparison.Ordinal) && IsInstalled(path) => Exit(0, output: "1.0.2\n"),
                (MacBundleUpdate.Plutil, _) when fault == "older-installed" && IsInstalled(path) => Exit(0, output: "1.0.0\n"),
                (MacBundleUpdate.Plutil, _) => Exit(0, output: fault == "older-bundle" ? "1.0.0\n" : "1.0.1\n"),
                _ => Exit(127, error: "unexpected tool"),
            };
        }

        private string Signature(string path)
        {
            var isRunning = string.Equals(path, running, StringComparison.Ordinal);
            var team = (isRunning, fault) switch
            {
                (false, "newer-installed-foreign") when IsInstalled(path) => "ZZZZZ99999",
                (true, "unsigned-running") => "not set",
                (false, "wrong-team") => "ZZZZZ99999",
                (false, "unsigned-update") => "not set",
                _ => _team,
            };
            var identifier = !isRunning && fault == "wrong-identifier" ? "com.example.other" : "com.keypaste.app";
            return $"Executable={path}/Contents/MacOS/keypaste-app\nIdentifier={identifier}\nFormat=app bundle with Mach-O thin (arm64)\nTeamIdentifier={team}\n";
        }

        private static bool IsInstalled(string path) => path.Contains($"Applications{Path.DirectorySeparatorChar}keypaste.app", StringComparison.Ordinal);

        private string Listing() =>
            "<plist><dict><key>images</key><array>"
            + string.Concat(MountedImages.Select(volume => $"<dict><key>system-entities</key><array><dict><key>mount-point</key>\n\t<string>{System.Security.SecurityElement.Escape(volume)}</string></dict></array></dict>"))
            + "</array></dict></plist>";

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
            // A running copy named by a path no test can create, such as one under /Volumes, copies as its marker alone.
            if (!Directory.Exists(source))
            {
                Bundle(Path.GetDirectoryName(destination)!, Path.GetFileName(destination), "running");
                return Exit(0);
            }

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
