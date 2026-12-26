using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Keypaste.Core.Install;
using Keypaste.Core.Removal;
using Keypaste.Core.Updates;
using Xunit;

namespace Keypaste.Core.Tests.Removal;

/// <summary>
/// How each install method's copy is removed, and the script that does it once keypaste has ended: the app first, then keypaste's home, by
/// name, to the Trash. Every script here runs on a temporary folder, with stand-ins for the system's Trash, Homebrew, the administrator's
/// prompt and the program that opens keypaste again.
/// </summary>
/// <remarks>
/// The mutation each must fail: the home removed while the app is still there; a removal that goes on after the person opened keypaste again;
/// a path read as code; a file moved through a link; settings lost when the Trash refuses them; or a method taken for one it is not.
/// </remarks>
[Trait("Level", "Process")]
public sealed class AppRemovalTests : IDisposable
{
    private const string _vault = "0123456789abcdef";

    private static readonly DateTimeOffset _now = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    // A folder whose name would run a command, end a quoted string or split in two if any script read it as code.
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(
        Directory.CreateTempSubdirectory("keypaste-app-removal-").FullName,
        OperatingSystem.IsWindows() ? "it's a $(home) folder" : "it's a \"home\" $(touch pwned) `touch pwned` folder; touch pwned")).FullName;

    private string Home => Path.Combine(_directory, ".keypaste");

    private string UserHome => Path.Combine(_directory, "person");

    private string Bin => Path.Combine(_directory, "bin");

    private string Msiexec => Path.Combine(Bin, "msiexec.cmd");

    private string Trash => _windows ? Path.Combine(_directory, "bin", "recycled") : Path.Combine(UserHome, "share", "Trash", "files");

    // Windows PowerShell on Windows, and elsewhere the PowerShell that runs the same script.
    private static readonly string? _powerShell = OperatingSystem.IsWindows()
        ? "powershell.exe"
        : (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator).Select(folder => Path.Combine(folder, "pwsh")).FirstOrDefault(File.Exists);

    private bool _windows;

    private string Asked => File.Exists(Path.Combine(Bin, "asked")) ? File.ReadAllText(Path.Combine(Bin, "asked")).ReplaceLineEndings("\n").Trim() : string.Empty;

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_directory)!, recursive: true);

    [Theory]
    [InlineData(InstalledBy.Archive)]
    [InlineData(InstalledBy.DiskImage)]
    [InlineData(InstalledBy.OtherVolume)]
    [InlineData(InstalledBy.Unknown)]
    public void A_copy_no_installer_put_there_is_the_persons_to_remove(InstalledBy by) =>
        Assert.Null(AppRemoval.Find(new InstallRoute(by, null, null), Place("/anywhere/keypaste-app")));

    [Fact]
    public void A_Macs_app_goes_unless_this_account_may_not_change_it()
    {
        var route = Mac("/Applications/keypaste.app");

        Assert.NotNull(AppRemoval.Find(route, Place("/Applications/keypaste.app/Contents/MacOS/keypaste-app")));
        Assert.Null(AppRemoval.Find(route, Place("/Applications/keypaste.app/Contents/MacOS/keypaste-app") with { Denied = _ => true }));
    }

    [Fact]
    public void Homebrews_cask_and_formula_are_removed_by_the_Homebrew_that_holds_them()
    {
        var cask = Mac("/Applications/keypaste.app") with { RemoveCommand = "brew uninstall --cask keypaste" };
        var held = Place("/Applications/keypaste.app/Contents/MacOS/keypaste-app") with { Exists = path => path is "/usr/local/Caskroom/keypaste" or "/usr/local/bin/brew" };
        var formula = new InstallRoute(InstalledBy.Homebrew, null, null);

        Assert.Equal(["/Applications/keypaste.app", "/usr/local/bin/brew", "--cask"], Given(AppRemoval.Find(cask, held)));
        Assert.Null(AppRemoval.Find(cask, held with { Exists = path => path == "/usr/local/Caskroom/keypaste" }));
        Assert.Equal(
            ["/opt/homebrew/Cellar/keypaste/1.2.3/libexec/keypaste", "/opt/homebrew/bin/brew", "--formula"],
            Given(AppRemoval.Find(formula, Place("/opt/homebrew/Cellar/keypaste/1.2.3/libexec/keypaste"))));
    }

    [Theory]
    [InlineData(InstalledBy.Apt, KeypasteProgram.App, AppRemoval.AskInAWindow, AppRemoval.AptScript)]
    [InlineData(InstalledBy.Apt, KeypasteProgram.Cli, AppRemoval.AskInTheTerminal, AppRemoval.AptScript)]
    [InlineData(InstalledBy.Dnf, KeypasteProgram.App, AppRemoval.AskInAWindow, AppRemoval.DnfScript)]
    public void A_Linux_package_asks_for_the_administrators_password_and_goes_for_everyone(InstalledBy by, KeypasteProgram program, string ask, string script)
    {
        var place = Place("/usr/lib/keypaste/keypaste-app") with { Program = program };
        var removal = AppRemoval.Find(new InstallRoute(by, null, null), place with { OtherPeople = () => true });

        Assert.Equal(["/usr/lib/keypaste/keypaste-app", ask, script], Given(removal));
        Assert.True(removal!.AsksForAdministrator);
        Assert.True(removal.ForEveryone);
        Assert.False(AppRemoval.Find(new InstallRoute(by, null, null), place)!.ForEveryone);
        Assert.Null(AppRemoval.Find(new InstallRoute(by, null, null), place with { Exists = path => path != ask }));
    }

    [Fact]
    public void Scoop_and_the_MSI_go_only_where_Windows_or_Scoop_has_their_record()
    {
        const string app = @"C:\Users\sam\scoop\apps\keypaste-app\current\keypaste-app.exe";
        var scoop = new InstallRoute(InstalledBy.Scoop, null, null);
        var msi = new InstallRoute(InstalledBy.App, new UpdateTarget(UpdateKind.WindowsInstaller, Architecture.X64, @"C:\Users\sam\AppData\Local\Programs\keypaste\keypaste-app.exe"), null);
        var windows = Place(app) with { WindowsFolder = @"C:\Windows" };

        Assert.NotNull(AppRemoval.Find(scoop, windows with { Exists = path => path == @"C:\Users\sam\scoop\apps\scoop\current\bin\scoop.ps1" }));
        Assert.Null(AppRemoval.Find(scoop, windows with { Exists = _ => false }));
        Assert.NotNull(AppRemoval.Find(msi, windows with { ProductCode = () => "{0}" }));
        Assert.Null(AppRemoval.Find(msi, windows));
        Assert.True(AppRemoval.Find(msi, windows with { ProductCode = () => "{0}" })!.WaitsForTheProgram);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Once_the_app_is_gone_keypastes_files_are_in_the_Trash_as_one_folder_and_its_home_is_gone(bool windows)
    {
        On(windows);
        var app = Installed();

        Assert.Equal(0, Run(app));

        Assert.False(Path.Exists(app.Path), "the app is still there");
        Assert.False(Directory.Exists(Home), "the home is still there");
        var trashed = Path.Combine(Trash, "keypaste settings and activity log");
        Assert.Equal("log", File.ReadAllText(Path.Combine(trashed, "audit.jsonl")));
        Assert.Equal("rules", File.ReadAllText(Path.Combine(trashed, "agents", _vault + ".toml")));
        Assert.False(Path.Exists(Path.Combine(trashed, "account.json")), "the sign-in is in the Trash");
        Assert.False(Path.Exists(Path.Combine(_directory, "pwned")) || Path.Exists("pwned"), "a path was read as code");
    }

    /// <summary>What the person keeps is never moved, so it is the same file after; the rest goes, and the sign-in and temporary files with it.</summary>
    [Theory]
    [InlineData(false, false, false, "keypaste settings and activity log")]
    [InlineData(false, true, false, "keypaste activity log")]
    [InlineData(false, false, true, "keypaste settings")]
    [InlineData(false, true, true, null)]
    [InlineData(true, false, false, "keypaste settings and activity log")]
    [InlineData(true, true, false, "keypaste activity log")]
    [InlineData(true, false, true, "keypaste settings")]
    [InlineData(true, true, true, null)]
    public void The_settings_and_the_log_each_stay_where_the_person_keeps_them(bool windows, bool settings, bool log, string? trashed)
    {
        On(windows);
        var app = Installed();
        var written = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        string[] kept = [.. settings ? new[] { "agents", $"agents/{_vault}.toml", "app.toml" } : [], .. log ? ["audit.jsonl"] : Array.Empty<string>()];
        foreach (var name in kept.Where(name => name != "agents"))
        {
            File.SetLastWriteTimeUtc(Path.Combine(Home, name), written);
        }

        using var helper = Start(app, 0, HomeContents.Read(Home).Keeping(settings, log));
        Assert.True(helper.WaitForExit(60_000));

        Assert.Equal(0, helper.ExitCode);
        Assert.False(Path.Exists(app.Path));
        Assert.Equal(kept.Length > 0, Directory.Exists(Home));
        Assert.Equal(kept, kept.Length > 0 ? Left() : []);
        Assert.All(kept.Where(name => name != "agents"), name => Assert.Equal(written, File.GetLastWriteTimeUtc(Path.Combine(Home, name))));
        string[] inTrash = Directory.Exists(Trash) ? [.. Directory.EnumerateDirectories(Trash).Select(path => Path.GetFileName(path)!).Where(name => name != "keypaste.app")] : [];
        Assert.Equal(trashed is null ? [] : [trashed], inTrash);

        if (trashed is not null)
        {
            Assert.Equal((!settings, !log), (File.Exists(Path.Combine(Trash, trashed, "app.toml")), File.Exists(Path.Combine(Trash, trashed, "audit.jsonl"))));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_home_that_is_a_link_stays_whole_and_the_app_still_goes(bool windows)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a link needs a right most Windows accounts lack");
        On(windows);
        var app = Installed();
        var elsewhere = Path.Combine(_directory, "elsewhere");
        Directory.Move(Home, elsewhere);
        Directory.CreateSymbolicLink(Home, elsewhere);
        var before = Left();

        Assert.Equal(0, Run(app));

        Assert.False(Path.Exists(app.Path), "the app is still there");
        Assert.Equal(before, Left());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_keypaste_did_not_write_stays_with_the_folder(bool windows)
    {
        On(windows);
        var app = Installed();
        Write("Personal.kdbx", "vault");
        Write("agents/Work.kdbx", "vault");

        Assert.Equal(0, Run(app));

        Assert.Equal(["Personal.kdbx", "agents", "agents/Work.kdbx"], Left());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_folder_the_person_named_stays_even_when_keypastes_files_were_all_it_held(bool windows)
    {
        On(windows);
        var documents = Path.Combine(_directory, "Documents");
        Installed();
        TestAccount.SignIn(Home);
        Directory.Move(Home, documents);

        Assert.Equal(0, Run(new Copy(Path.Combine(Bin, "keypaste.app"), documents)));

        Assert.True(Directory.Exists(documents));
        Assert.Empty(Directory.EnumerateFileSystemEntries(documents));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_app_that_could_not_be_removed_is_opened_again_and_its_home_is_untouched(bool windows)
    {
        On(windows);
        var app = Installed();
        var before = Left();
        File.WriteAllText(Path.Combine(Bin, "refuses"), string.Empty);

        Assert.Equal(AppRemoval.AppStayed, Run(app));

        Assert.True(Path.Exists(app.Path));
        Assert.Equal(before, Left());
        Assert.EndsWith(AppRemoval.NotRemovedFlag, Asked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_command_opens_nothing_when_keypaste_stays_and_a_request_may_start_keypaste_again(bool windows)
    {
        On(windows);
        var app = Installed();
        File.WriteAllText(Path.Combine(Bin, "refuses"), string.Empty);

        using var helper = Start(app, 0, program: KeypasteProgram.Cli);
        Assert.True(helper.WaitForExit(60_000));

        Assert.Equal(AppRemoval.AppStayed, helper.ExitCode);
        Assert.DoesNotContain(AppRemoval.NotRemovedFlag, Asked, StringComparison.Ordinal);
        Assert.Contains("audit.jsonl", Left());
        Assert.False(UninstalledMark.IsLeft(Home), "keypaste stayed with the mark that keeps requests from starting it");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Keypaste_opened_again_before_the_removal_began_stops_it(bool windows)
    {
        On(windows);
        var app = Installed();
        UninstalledMark.Clear(Home);

        Assert.Equal(AppRemoval.OpenedAgain, Run(app));

        Assert.True(Path.Exists(app.Path));
        Assert.Contains("audit.jsonl", Left());
        Assert.Empty(Asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void It_waits_for_the_app_to_end(bool windows)
    {
        On(windows);
        using var owner = Process.Start(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("powershell.exe", ["-NoProfile", "-Command", "Start-Sleep 600"]) { CreateNoWindow = true }
            : new ProcessStartInfo("/bin/sleep", ["600"]))!;
        var app = Installed();
        using var helper = Start(app, owner.Id);

        try
        {
            Assert.False(helper.WaitForExit(1500), "the removal did not wait for the app");
            Assert.True(Path.Exists(app.Path));
        }
        finally
        {
            owner.Kill();
        }

        Assert.True(helper.WaitForExit(30_000), "the removal went on waiting");
        Assert.Equal(0, helper.ExitCode);
        Assert.False(Path.Exists(app.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Settings_the_Trash_refuses_go_back_where_they_were(bool windows)
    {
        On(windows);
        var app = Installed();
        var before = Left();
        File.WriteAllText(Path.Combine(Bin, "keeps-home-out"), string.Empty);

        Assert.Equal(AppRemoval.HomeStayed, Run(app));

        Assert.Equal(before, Left());
        Assert.Equal("log", File.ReadAllText(Path.Combine(Home, "audit.jsonl")));
        Assert.Equal("rules", File.ReadAllText(Path.Combine(Home, "agents", _vault + ".toml")));
    }

    /// <summary>Whatever becomes a link after the home was read, a file, its folder or a folder above it, what it leads to is untouched and said to be left.</summary>
    [Theory]
    [InlineData(false, "agents")]
    [InlineData(false, "updates")]
    [InlineData(false, "app.toml")]
    [InlineData(false, "account.json")]
    [InlineData(true, "agents")]
    [InlineData(true, "updates")]
    [InlineData(true, "app.toml")]
    [InlineData(true, "account.json")]
    public void What_became_a_link_after_it_was_read_is_not_followed(bool windows, string linked)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a link needs a right most Windows accounts lack");
        On(windows);
        var app = Installed();
        Write("updates/1.2.3/keypaste-app-1.2.3-osx-arm64.dmg", "package");
        var home = HomeContents.Read(Home);
        var (place, elsewhere) = (Path.Combine(Home, linked), Path.Combine(_directory, "elsewhere"));
        Directory.Move(place, elsewhere);
        File.CreateSymbolicLink(place, elsewhere);
        string[] before = Directory.Exists(elsewhere) ? Directory.GetFiles(elsewhere, "*", SearchOption.AllDirectories) : [elsewhere];

        using var helper = Start(app, 0, home);
        Assert.True(helper.WaitForExit(60_000));

        Assert.All(before, file => Assert.True(File.Exists(file), $"{file} went through the link"));
        Assert.Equal(before.Length, Directory.Exists(elsewhere) ? Directory.GetFiles(elsewhere, "*", SearchOption.AllDirectories).Length : 1);
        Assert.NotNull(new FileInfo(place).LinkTarget);
        Assert.Equal(AppRemoval.HomeStayed, helper.ExitCode);
    }

    /// <summary>Opened again while the app was being removed, keypaste is in use, so its folder stays.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Keypaste_opened_again_while_the_app_was_being_removed_keeps_its_folder(bool windows)
    {
        On(windows);
        var app = Installed();
        File.WriteAllText(Path.Combine(Bin, "opens-again"), string.Empty);

        Assert.Equal(AppRemoval.OpenedAgain, Run(app));

        Assert.False(Path.Exists(app.Path));
        Assert.Equal("log", File.ReadAllText(Path.Combine(Home, "audit.jsonl")));
        Assert.Contains("account.json", Left());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_that_could_not_go_is_never_called_a_finished_removal(bool windows)
    {
        On(windows);
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "an administrator can move every file");
        var app = Installed();
        var rules = Path.Combine(Home, "agents", _vault + ".toml");
        using var held = OperatingSystem.IsWindows() ? new FileStream(rules, FileMode.Open, FileAccess.Read, FileShare.Read) : null;

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.GetDirectoryName(rules)!, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        try
        {
            Assert.Equal(AppRemoval.HomeStayed, Run(app));
        }
        finally
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Path.GetDirectoryName(rules)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        Assert.Equal(["agents", $"agents/{_vault}.toml"], Left());
        var trashed = Path.Combine(Trash, "keypaste settings and activity log");
        Assert.Equal(["app.toml", "audit.jsonl"], Directory.EnumerateFileSystemEntries(trashed).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal));
    }

    /// <summary>The folder a removal cut short left, or Put Back returned, goes with the rest instead of standing in its way.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_an_earlier_removal_gathered_goes_with_the_rest(bool windows)
    {
        On(windows);
        var app = Installed();
        const string earlier = "keypaste settings and activity log";
        Write($"{earlier}/audit.jsonl", "earlier log");
        Write($"{earlier}/agents/{_vault}.toml", "earlier rules");

        Assert.Equal(0, Run(app));

        Assert.False(Directory.Exists(Home), "the home is still there");
        var trashed = Path.Combine(Trash, earlier + " 2");
        Assert.Equal("log", File.ReadAllText(Path.Combine(trashed, "audit.jsonl")));
        Assert.Equal("earlier log", File.ReadAllText(Path.Combine(trashed, earlier, "audit.jsonl")));
        Assert.Equal("earlier rules", File.ReadAllText(Path.Combine(trashed, earlier, "agents", _vault + ".toml")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_persons_file_whose_name_differs_only_in_case_stays(bool windows)
    {
        On(windows);
        var app = Installed();
        File.Delete(Path.Combine(Home, "account.json"));
        Write("Account.json", "the person's");

        Assert.Equal(0, Run(app));

        Assert.Equal(["Account.json"], Left());
        Assert.Equal("the person's", File.ReadAllText(Path.Combine(Home, "Account.json")));
    }

    /// <summary>A copy readied for an update waits beside the app, hidden; it goes with the app, and stays with it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_update_readied_beside_a_Macs_app_goes_with_it(bool goes)
    {
        On(windows: false);
        var app = Installed();
        var readied = Path.Combine(Bin, ".keypaste-update-0123456789ab.app");
        Directory.CreateDirectory(Path.Combine(readied, "Contents"));
        Directory.CreateDirectory(Path.Combine(Bin, "another.app"));

        if (!goes)
        {
            File.WriteAllText(Path.Combine(Bin, "refuses"), string.Empty);
        }

        Assert.Equal(goes ? 0 : AppRemoval.AppStayed, Run(app));

        Assert.Equal(!goes, Directory.Exists(readied));
        Assert.True(Directory.Exists(Path.Combine(Bin, "another.app")));
    }

    [Fact]
    public void An_AppImage_and_the_settings_go_to_the_freedesktop_Trash_with_a_record_of_where_they_were()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a shell runs the script");
        var image = Path.Combine(Bin, "keypaste app.AppImage");
        Seed();
        File.WriteAllText(image, "image");
        var readied = Path.Combine(Bin, ".keypaste app.AppImage.0123456789ab.update");
        File.WriteAllText(readied, "update");
        var info = Path.Combine(UserHome, "share", "Trash", "info");
        Directory.CreateDirectory(info);
        File.WriteAllText(Path.Combine(info, "keypaste app.AppImage.trashinfo"), "another's");
        var removal = AppRemoval.Find(
            new InstallRoute(InstalledBy.App, new UpdateTarget(UpdateKind.LinuxAppImage, Architecture.X64, image), null),
            Place(image) with { DataHome = Path.Combine(UserHome, "share") })!;

        using var helper = Start(removal.Helper(0, HomeContents.Read(Home), _now));
        Assert.True(helper.WaitForExit(30_000));

        Assert.Equal(0, helper.ExitCode);
        Assert.Equal("image", File.ReadAllText(Path.Combine(Trash, "keypaste app.AppImage 2")));
        Assert.False(File.Exists(readied), "the update readied beside the AppImage is still there");
        Assert.Equal("another's", File.ReadAllText(Path.Combine(info, "keypaste app.AppImage.trashinfo")));
        var record = File.ReadAllLines(Path.Combine(info, "keypaste app.AppImage 2.trashinfo"));
        Assert.Equal(["[Trash Info]", "Path=" + string.Join('/', image.Split('/').Select(Uri.EscapeDataString)), "DeletionDate=" + _now.LocalDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)], record);
        Assert.True(File.Exists(Path.Combine(Trash, "keypaste settings and activity log", "audit.jsonl")));
        Assert.False(Directory.Exists(Home));
    }

    [Fact]
    public void A_password_that_was_cancelled_opens_the_app_again_and_one_given_runs_one_fixed_command()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a shell runs the script");
        var app = Path.Combine(Bin, "keypaste-app");
        Seed();
        Tool("keypaste-app", """printf '%s\n' "opened $*" >> "$0.said" """);
        Tool("pkexec", """
            printf '%s\n' "$*" >> "$(dirname "$0")/asked"
            [ ! -e "$(dirname "$0")/refuses" ] || exit 126
            rm "$(dirname "$0")/keypaste-app"
            """);
        var removal = AppRemoval.Find(new InstallRoute(InstalledBy.Apt, null, null), Place(app) with { DataHome = Path.Combine(UserHome, "share") })!;
        File.WriteAllText(Path.Combine(Bin, "refuses"), string.Empty);

        using (var cancelled = Start(removal.Helper(0, HomeContents.Read(Home), _now)))
        {
            Assert.True(cancelled.WaitForExit(30_000));
        }

        Assert.Equal("opened " + AppRemoval.NotRemovedFlag, File.ReadAllText(app + ".said").Trim());
        Assert.Contains("audit.jsonl", Left());

        File.Delete(Path.Combine(Bin, "refuses"));
        using (var given = Start(removal.Helper(0, HomeContents.Read(Home), _now)))
        {
            Assert.True(given.WaitForExit(30_000));
            Assert.Equal(0, given.ExitCode);
        }

        Assert.All(Asked.Split('\n'), line => Assert.Equal("/bin/sh -c " + AppRemoval.AptScript, line));
        Assert.False(Directory.Exists(Home));
    }

    [Fact]
    public void Homebrew_removes_its_own_app_and_record_alone()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a shell runs the script");
        var app = Path.Combine(_directory, "Cellar", "keypaste", "1.2.3", "libexec", "keypaste");
        Seed();
        Directory.CreateDirectory(Path.GetDirectoryName(app)!);
        File.WriteAllText(app, "program");
        Tool("trash", _trash);
        Tool("brew", """
            printf '%s\n' "$HOMEBREW_NO_AUTO_UPDATE$HOMEBREW_NO_AUTOREMOVE $*" >> "$(dirname "$0")/asked"
            rm -r "$(dirname "$0")/../Cellar/keypaste"
            """);
        var removal = AppRemoval.Find(new InstallRoute(InstalledBy.Homebrew, null, null), Place(app) with { DataHome = Path.Combine(UserHome, "share") })!;

        using var helper = Start(removal.Helper(0, HomeContents.Read(Home), _now));
        Assert.True(helper.WaitForExit(30_000));

        Assert.Equal((0, "11 uninstall --formula keypaste"), (helper.ExitCode, Asked));
        Assert.False(Directory.Exists(Home));
    }

    // Which system's script the test runs.
    private void On(bool windows)
    {
        Assert.SkipWhen(!windows && OperatingSystem.IsWindows(), "a shell runs the script");
        Assert.SkipWhen(windows && _powerShell is null, "no PowerShell here");
        _windows = windows;
    }

    private sealed record Copy(string Path, string Home);

    private const string _trash = """
        dir=$(dirname "$0")
        case $1 in *.app) [ ! -e "$dir/refuses" ] || exit 1 ;; *) [ ! -e "$dir/keeps-home-out" ] || exit 1 ;; esac
        [ ! -e "$dir/opens-again" ] || rm "$dir/../.keypaste/uninstalled"
        mkdir -p "$dir/../person/share/Trash/files"
        mv "$1" "$dir/../person/share/Trash/files/"
        """;

    // This system's own whole-app removal: a Mac's app moved to the Trash, or on Windows the MSI's removal.
    private Copy Installed()
    {
        Seed();
        var app = Path.Combine(Bin, "keypaste.app");

        if (_windows)
        {
            File.WriteAllText(app, "program");

            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(Msiexec, "@echo off\r\nif exist \"%~dp0refuses\" exit /b 1603\r\nif exist \"%~dp0opens-again\" del \"%~dp0..\\.keypaste\\uninstalled\"\r\ndel \"%~dp0keypaste.app\"\r\n");
            }
            else
            {
                Tool(Path.GetFileName(Msiexec), """[ ! -e "$(dirname "$0")/refuses" ] || exit 67; [ ! -e "$(dirname "$0")/opens-again" ] || rm "$(dirname "$0")/../.keypaste/uninstalled"; rm "$(dirname "$0")/keypaste.app" """);
            }
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(app, "Contents", "MacOS"));
            Tool("trash", _trash);
            Tool("open", """printf '%s\n' "$*" >> "$(dirname "$0")/asked" """);
        }

        return new Copy(app, Home);
    }

    private void Seed()
    {
        Directory.CreateDirectory(Bin);
        Write("audit.jsonl", "log");
        Write("app.toml", "settings");
        Write($"agents/{_vault}.toml", "rules");
        Write("account.json", "token");
        Write("sessions/app.lock", string.Empty);
        UninstalledMark.Leave(Home, _now);
    }

    private void Write(string name, string text)
    {
        var path = Path.Combine(Home, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void Tool(string name, string script)
    {
        var path = Path.Combine(Bin, name);
        File.WriteAllText(path, "#!/bin/sh\n" + script + "\n");

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private List<string> Left() => [.. Directory.EnumerateFileSystemEntries(Home, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(Home, path).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private int Run(Copy app)
    {
        using var helper = Start(app, 0);
        Assert.True(helper.WaitForExit(TimeSpan.FromMinutes(5)), "the removal did not end");
        return helper.ExitCode;
    }

    private Process Start(Copy app, int owner, HomeContents? home = null, KeypasteProgram program = KeypasteProgram.App)
    {
        var target = new UpdateTarget(_windows ? UpdateKind.WindowsInstaller : UpdateKind.MacBundle, Architecture.X64, app.Path);
        var place = Place(app.Path) with { Program = program, ProductCode = () => "{code}", WindowsFolder = @"C:\Windows" };
        return Start(AppRemoval.Find(new InstallRoute(InstalledBy.App, target, null), place)!.Helper(owner, home ?? HomeContents.Read(app.Home), _now));
    }

    /// <summary>Runs a helper with stand-ins for the system's own tools, and refuses one that names anything outside this test's folder.</summary>
    private Process Start(RemovalHelper helper)
    {
        List<string> arguments = [.. helper.Arguments.Select(argument => argument switch
        {
            AppRemoval.MacTrash => Path.Combine(Bin, "trash"),
            "/usr/bin/open" => Path.Combine(Bin, "open"),
            AppRemoval.AskInAWindow => Path.Combine(Bin, "pkexec"),
            _ => argument,
        })];

        if (_windows)
        {
            var script = arguments[^1];
            var bin = "[Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($moved, 'OnlyErrorDialogs', 'SendToRecycleBin')";
            Assert.Contains(bin, script, StringComparison.Ordinal);
            Assert.Contains(@"'C:\Windows\System32\msiexec.exe'", script, StringComparison.Ordinal);
            var here = Quoted(Bin);
            arguments[^1] = script
                .Replace(@"'C:\Windows\System32\msiexec.exe'", Quoted(Msiexec), StringComparison.Ordinal)
                .Replace(bin, $"if (-not (Test-Path -LiteralPath (Join-Path {here} 'keeps-home-out'))) {{ New-Item -ItemType Directory -Force -Path (Join-Path {here} 'recycled') | Out-Null; [IO.Directory]::Move($moved, (Join-Path (Join-Path {here} 'recycled') (Split-Path -Leaf $moved))) }}", StringComparison.Ordinal)
                .Replace("Start-Process -FilePath $app -ArgumentList", $"Add-Content -LiteralPath (Join-Path {here} 'asked') -Value", StringComparison.Ordinal);
        }
        else
        {
            Assert.All(arguments.Skip(3).Where(argument => argument.StartsWith('/')), path => Assert.StartsWith(_directory, path, StringComparison.Ordinal));
        }

        return Process.Start(new ProcessStartInfo(_windows ? _powerShell! : helper.FileName, _windows ? arguments.Where(argument => argument is not ("-WindowStyle" or "Hidden")) : arguments) { WorkingDirectory = _directory })!;

        static string Quoted(string text) => WindowsInstallerUpdate.Quoted(text);
    }

    private static InstallRoute Mac(string bundle) => new(InstalledBy.App, new UpdateTarget(UpdateKind.MacBundle, Architecture.Arm64, bundle), null);

    private static string[] Given(AppRemoval? removal)
    {
        Assert.NotNull(removal);
        return [.. removal.Helper(0, HomeContents.Read(Path.GetTempPath() + "keypaste-no-such-home"), _now).Arguments.Skip(5).Take(3)];
    }

    private RemovalPlace Place(string program) => new(KeypasteProgram.App, program, UserHome, null, @"C:\Windows", _ => true, _ => false, () => null, () => false);
}
