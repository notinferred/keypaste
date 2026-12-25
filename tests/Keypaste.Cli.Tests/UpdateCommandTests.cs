using System.Runtime.InteropServices;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Updates;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste update</c> asks the feed only when run, prints the installed and latest versions and how this copy was
/// installed, names the command that updates it, and installs nothing.
/// </summary>
/// <remarks>
/// The mutation each must fail: the feed asked by another verb; a package manager's command dropped or a self-update
/// offered in its place; an up-to-date copy told to update; an unanswered feed reported as success.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class UpdateCommandTests
{
    [Fact]
    public void A_package_managers_copy_is_told_its_command_when_a_later_release_exists()
    {
        using var harness = new CliHarness
        {
            Route = new InstallRoute(InstalledBy.Homebrew, null, "brew upgrade keypaste"),
            LatestRelease = Feed("99.0.0"),
        };

        harness.AssertExit(ExitCode.Success, harness.Run("update"));

        Assert.Equal(
            [
                $"keypaste {CoreInfo.Version}",
                "  latest    99.0.0",
                "  installed by Homebrew",
                "› run `brew upgrade keypaste` to update",
            ],
            Lines(harness.Out));
    }

    [Fact]
    public void Offline_mode_asks_no_feed_and_says_why()
    {
        using var harness = new CliHarness { LatestRelease = Feed("99.0.0") };
        var home = Path.Combine(harness.Directory, "home");
        harness.Environment[KeypasteHome.EnvironmentVariable] = home;
        Directory.CreateDirectory(home);
        File.WriteAllText(KeypasteHome.SettingsPath(home), "[[internet]]\noffline_mode = 1\n");

        harness.AssertExit(ExitCode.Refused, harness.Run("update"));

        Assert.Equal("keypaste update: Offline mode is on; turn it off in keypaste's Settings" + Environment.NewLine, harness.Err);
        Assert.DoesNotContain("99.0.0", harness.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(InstalledBy.App, "update the keypaste app in Settings › About; it updates this command too")]
    [InlineData(InstalledBy.DiskImage, "move keypaste to Applications and open it there; it then updates itself")]
    [InlineData(InstalledBy.OtherVolume, "move keypaste to Applications and open it there; it then updates itself")]
    [InlineData(InstalledBy.Archive, "download the new version from https://keypaste.com/download/ and replace this copy")]
    public void A_copy_no_package_manager_installed_is_told_where_its_updates_come_from(InstalledBy by, string step)
    {
        using var harness = new CliHarness { Route = new InstallRoute(by, null, null), LatestRelease = Feed("99.0.0") };

        harness.AssertExit(ExitCode.Success, harness.Run("update"));

        Assert.Equal($"› {step}", Lines(harness.Out)[^1]);
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void A_mac_app_this_account_may_not_replace_is_told_that_updating_needs_an_administrator()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes do not exist on Windows");
        Assert.SkipWhen(string.Equals(Environment.UserName, "root", StringComparison.Ordinal), "the test runs as root, which may write anywhere");
        var applications = Directory.CreateTempSubdirectory("keypaste-update-command-").FullName;
        var bundle = Directory.CreateDirectory(Path.Combine(applications, "keypaste.app")).FullName;
        using var harness = new CliHarness
        {
            Route = new InstallRoute(InstalledBy.App, new UpdateTarget(UpdateKind.MacBundle, Architecture.Arm64, bundle), null),
            LatestRelease = Feed("99.0.0"),
        };

        try
        {
            harness.AssertExit(ExitCode.Success, harness.Run("update"));
            Assert.Equal("› update the keypaste app in Settings › About; it updates this command too", Lines(harness.Out)[^1]);

            File.SetUnixFileMode(applications, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            harness.ResetOutput();
            harness.AssertExit(ExitCode.Success, harness.Run("update"));

            Assert.Equal(
                "› this account can't change the keypaste app where it's installed, so updating needs an administrator: ask one to update keypaste, or download it from https://keypaste.com/download/ and drag it to Applications with an administrator's name and password",
                Lines(harness.Out)[^1]);
        }
        finally
        {
            File.SetUnixFileMode(applications, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(applications, recursive: true);
        }
    }

    [Fact]
    public void An_up_to_date_copy_says_so_and_still_names_its_route()
    {
        using var harness = new CliHarness
        {
            Route = new InstallRoute(InstalledBy.Scoop, null, "scoop update keypaste"),
            LatestRelease = Feed(CoreInfo.Version),
        };

        harness.AssertExit(ExitCode.Success, harness.Run("update"));

        Assert.Equal(["  installed by Scoop", "› this copy is up to date; `scoop update keypaste` updates it when a new version is out"], Lines(harness.Out)[^2..]);
    }

    [Fact]
    public void A_feed_that_does_not_answer_is_an_error_that_still_says_how_to_update()
    {
        using var harness = new CliHarness { Route = new InstallRoute(InstalledBy.Apt, null, "sudo apt update && sudo apt install --only-upgrade keypaste") };

        harness.AssertExit(ExitCode.InternalError, harness.Run("update"));

        Assert.Contains("  latest    unknown", Lines(harness.Out));
        Assert.Equal("› run `sudo apt update && sudo apt install --only-upgrade keypaste` to update", Lines(harness.Out)[^1]);
        Assert.Equal("keypaste update: dl.keypaste.com did not answer; check your connection and try again", harness.Err.Trim());
    }

    [Fact]
    public void A_running_version_keypaste_cannot_read_is_unknown_and_never_up_to_date()
    {
        using var harness = new CliHarness
        {
            RunningVersion = "dev-build",
            Route = new InstallRoute(InstalledBy.Homebrew, null, "brew upgrade keypaste"),
            LatestRelease = Feed("1.0.0"),
        };

        harness.AssertExit(ExitCode.Success, harness.Run("update"));

        Assert.Equal("keypaste version unknown", Lines(harness.Out)[0]);
        Assert.Equal("› run `brew upgrade keypaste` to update", Lines(harness.Out)[^1]);

        harness.ResetOutput();
        harness.AssertExit(ExitCode.Success, harness.Run("update", "--json"));
        Assert.Contains("\"installed\":null", harness.Out, StringComparison.Ordinal);
        Assert.Contains("\"update_available\":false", harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_carries_both_versions_the_route_and_its_command()
    {
        using var harness = new CliHarness
        {
            Route = new InstallRoute(InstalledBy.Scoop, null, "scoop update keypaste"),
            LatestRelease = Feed("99.0.0"),
        };

        harness.AssertExit(ExitCode.Success, harness.Run("update", "--json"));

        Assert.Equal(
            $$"""{"installed":"{{CoreInfo.Version}}","latest":"99.0.0","update_available":true,"installed_by":"scoop","update_command":"scoop update keypaste"}""",
            harness.Out.Trim());
    }

    [Fact]
    public void No_other_verb_asks_the_feed()
    {
        var asked = 0;
        using var harness = new CliHarness();
        var context = harness.NewContext();
        var counting = new CliContext
        {
            Stdout = context.Stdout,
            Stderr = context.Stderr,
            Prompt = context.Prompt,
            Clipboard = context.Clipboard,
            ClipboardClear = context.ClipboardClear,
            Environment = context.Environment,
            ProcessLauncher = context.ProcessLauncher,
            ProcessRunner = context.ProcessRunner,
            ConsoleStyle = context.ConsoleStyle,
            KeyDerivation = context.KeyDerivation,
            InstallRoute = context.InstallRoute,
            AskLatestRelease = (_, _, _) =>
            {
                asked++;
                return Task.FromResult<UpdateFeed?>(null);
            },
        };

        CliApp.Run([], counting);
        CliApp.Run(["version"], counting);
        CliApp.Run(["--help"], counting);
        CliApp.Run(["update", "--help"], counting);

        Assert.Equal(0, asked);
    }

    private static UpdateFeed Feed(string version) =>
        new(SemanticVersion.TryParse(version, out var parsed) ? parsed : throw new ArgumentException(version, nameof(version)), null);

    private static string[] Lines(string output) => output.TrimEnd().Split(Environment.NewLine);
}
