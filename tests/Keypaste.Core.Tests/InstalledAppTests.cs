using Keypaste.Core.Install;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The app a request starts is only the one installed beside the running <c>keypaste</c> (S-0008c, THREATS.md T-39): a Mac's bundle
/// through LaunchServices, Windows' and Linux's folder, or the AppImage the command runs from; a command installed alone starts nothing.
/// </summary>
[Trait("Level", "Unit")]
public sealed class InstalledAppTests
{
    private static Func<string, bool> Present(params string[] files) =>
        path => files.Any(file => string.Equals(Path.GetFullPath(file), Path.GetFullPath(path), StringComparison.Ordinal));

    [Fact]
    public void A_Macs_bundle_is_opened_through_LaunchServices_by_its_path_as_a_new_start_in_the_background()
    {
        var command = InstalledApp.Find(HostSystem.MacOS, "/Applications/keypaste.app/Contents/MacOS", null, null, Present("/Applications/keypaste.app/Contents/MacOS/keypaste-app"));

        Assert.NotNull(command);
        Assert.Equal(InstalledApp.MacOpener, command.Program);
        Assert.Equal(["-n", "-g", Path.GetFullPath("/Applications/keypaste.app"), "--args", InstalledApp.StartFlag], command.Arguments);
        Assert.False(command.BreaksAwayFromJob);
    }

    [Fact]
    public void A_command_outside_a_bundle_or_without_the_app_beside_it_starts_nothing()
    {
        Assert.Null(InstalledApp.Find(HostSystem.MacOS, "/opt/homebrew/bin", null, null, Present("/opt/homebrew/bin/keypaste-app")));
        Assert.Null(InstalledApp.Find(HostSystem.MacOS, "/Applications/keypaste.app/Contents/MacOS", null, null, Present()));
        Assert.Null(InstalledApp.Find(HostSystem.Linux, "/home/me/keypaste-1.0.2-linux-x64", null, null, Present("/home/me/keypaste-1.0.2-linux-x64/keypaste")));
        Assert.Null(InstalledApp.Find(HostSystem.Windows, @"C:\tools\keypaste", null, null, Present()));
    }

    [Fact]
    public void The_installers_folder_starts_the_app_beside_the_command_with_the_flag_alone()
    {
        var linux = InstalledApp.Find(HostSystem.Linux, "/usr/lib/keypaste", null, null, Present("/usr/lib/keypaste/keypaste-app"));
        Assert.Equal(new[] { InstalledApp.StartFlag }, linux?.Arguments);
        Assert.Equal(Path.GetFullPath("/usr/lib/keypaste/keypaste-app"), linux?.Program);
        Assert.False(linux?.BreaksAwayFromJob);

        var folder = Path.Combine(Path.GetTempPath(), "keypaste");
        var windows = InstalledApp.Find(HostSystem.Windows, folder, null, null, Present(Path.Combine(folder, "keypaste-app.exe")));
        Assert.Equal(Path.Combine(Path.GetFullPath(folder), "keypaste-app.exe"), windows?.Program);
        Assert.True(windows?.BreaksAwayFromJob, "Windows' app was not started out of the requester's job, which may end it");
    }

    [Fact]
    public void A_start_names_the_vault_after_the_flag_and_with_no_vault_yet_the_flag_alone()
    {
        var command = new AppStartCommand("/usr/lib/keypaste/keypaste-app", [InstalledApp.StartFlag], BreaksAwayFromJob: false);
        var vault = Path.Combine(Path.GetTempPath(), "My vault.kdbx");

        Assert.Equal([InstalledApp.StartFlag, vault], InstalledApp.Arguments(command, vault));
        Assert.Equal([InstalledApp.StartFlag], InstalledApp.Arguments(command, null));
    }

    [Fact]
    public void An_AppImages_command_starts_the_image_itself_only_where_both_variables_agree_with_where_it_runs()
    {
        const string mount = "/tmp/.mount_keypasXYZ";
        const string image = "/home/me/Applications/keypaste.AppImage";
        var files = Present(image, mount + "/usr/bin/keypaste-app");

        var command = InstalledApp.Find(HostSystem.Linux, mount + "/usr/bin", image, mount, files);
        Assert.Equal(Path.GetFullPath(image), command?.Program);
        Assert.Equal(new[] { InstalledApp.StartFlag }, command?.Arguments);

        // Variables naming a mount this does not run from are not believed: the app beside the command starts, never their image.
        var beside = InstalledApp.Find(HostSystem.Linux, "/usr/lib/keypaste", image, mount, Present(image, "/usr/lib/keypaste/keypaste-app"));
        Assert.Equal(Path.GetFullPath("/usr/lib/keypaste/keypaste-app"), beside?.Program);
        Assert.Null(InstalledApp.Find(HostSystem.Linux, mount + "/usr/bin", image, mount, Present(image)));
    }

    [Fact]
    public void Windows_starts_the_app_out_of_the_requesters_job_with_the_vault_after_the_flag_and_no_handle_of_its_own()
    {
        var windows = new FakeWindows();

        Assert.Null(WindowsAppStart.Start(@"C:\Users\me\AppData\Local\keypaste\keypaste-app.exe", [InstalledApp.StartFlag, @"C:\Users\me\My vault.kdbx"], breakAway: true, windows));

        var (program, line, breakAway) = Assert.Single(windows.Created);
        Assert.True(breakAway, "the start did not ask to leave the requester's job");
        Assert.Equal(@"C:\Users\me\AppData\Local\keypaste\keypaste-app.exe", program);
        Assert.Equal(@"""C:\Users\me\AppData\Local\keypaste\keypaste-app.exe"" ""--for-request"" ""C:\Users\me\My vault.kdbx""", line);
    }

    [Fact]
    public void A_job_that_lets_nothing_leave_and_would_end_the_app_fails_the_start_rather_than_leave_an_app_it_ends()
    {
        var windows = new FakeWindows { RefusesBreakaway = true, KillsOnClose = true };

        var failure = WindowsAppStart.Start(@"C:\k\keypaste-app.exe", [InstalledApp.StartFlag, @"C:\v.kdbx"], breakAway: true, windows);

        Assert.Contains("job", failure, StringComparison.Ordinal);
        Assert.Equal([true], windows.Created.Select(created => created.BreakAway));
    }

    [Fact]
    public void A_job_that_lets_nothing_leave_but_would_not_end_the_app_starts_it_there()
    {
        var windows = new FakeWindows { RefusesBreakaway = true, KillsOnClose = false };

        Assert.Null(WindowsAppStart.Start(@"C:\k\keypaste-app.exe", [InstalledApp.StartFlag, @"C:\v.kdbx"], breakAway: true, windows));
        Assert.Equal([true, false], windows.Created.Select(created => created.BreakAway));
    }

    private sealed class FakeWindows : IWindowsProcesses
    {
        internal bool RefusesBreakaway { get; init; }

        internal bool KillsOnClose { get; init; }

        internal List<(string Program, string CommandLine, bool BreakAway)> Created { get; } = [];

        public int Create(string program, string commandLine, string directory, bool breakAwayFromJob)
        {
            Created.Add((program, commandLine, breakAwayFromJob));
            return breakAwayFromJob && RefusesBreakaway ? 5 : 0;
        }

        public bool InJobThatKillsOnClose() => KillsOnClose;
    }
}
