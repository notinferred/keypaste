using System.Text;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Processes;
using Xunit;

namespace Keypaste.Core.Tests.Linking;

/// <summary>
/// The macOS link is made by a fixed program run as root behind the administrator dialog, every path an argument, and it
/// replaces only what keypaste linked unless the person confirms.
/// </summary>
[Trait("Level", "Process")]
public sealed class MacCliLinkTests : IDisposable
{
    private const string _posix = "macOS link targets are POSIX paths.";
    private const string _macOS = "osascript exists on macOS only.";
    private const string _awkward = "/Applications/it's \"key\" $(touch pwned) `touch pwned` \\ é.app/Contents/MacOS/keypaste";

    private readonly string _root = Directory.CreateTempSubdirectory("keypaste-mac-link-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string LinkPath => Path.Combine(_root, "bin", "keypaste");

    private string BackupPath => LinkPath + ".keypaste-backup";

    private string LocalBin => Path.Combine(_root, "home", ".local", "bin", "keypaste");

    private string Homebrew => Path.Combine(_root, "homebrew", "bin", "keypaste");

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Every_path_reaches_osascript_as_an_argument_and_none_as_script_text(bool replace, bool administrator)
    {
        const string Link = "/usr/local/odd \"bin\" $(x)/keypaste";
        var directory = Path.GetDirectoryName(Link)!;

        var arguments = MacCliLink.Arguments(_awkward, Link, replace ? MacLinkChange.Replace : MacLinkChange.Link, administrator);

        Assert.Equal(12, arguments.Count);
        Assert.Equal(["-e", "on run argv", "-e"], arguments.Take(3));
        Assert.Equal(["-e", "end run"], arguments.Skip(4).Take(2));
        Assert.Equal(
            [MacCliLink.Program, directory, _awkward, Link, Link + ".keypaste-backup", replace ? "replace" : "link"],
            arguments.Skip(6));

        string[] scripts = [arguments[1], arguments[3], arguments[5]];
        Assert.All(scripts, script =>
        {
            Assert.DoesNotContain(_awkward, script, StringComparison.Ordinal);
            Assert.DoesNotContain(directory, script, StringComparison.Ordinal);
            Assert.DoesNotContain("touch", script, StringComparison.Ordinal);
        });

        Assert.StartsWith("do shell script \"/bin/sh -c \" & quoted form of (item 1 of argv)", arguments[3], StringComparison.Ordinal);
        Assert.Contains("quoted form of (item 6 of argv)", arguments[3], StringComparison.Ordinal);
        Assert.Equal(administrator, arguments[3].EndsWith(" with administrator privileges", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/private/var/folders/x/AppTranslocation/0A1B/d/keypaste.app/Contents/MacOS/keypaste")]
    [InlineData("/Volumes/keypaste/keypaste.app/Contents/MacOS/keypaste")]
    public void A_copy_translocated_or_on_a_disk_image_is_refused_without_asking(string target)
    {
        var runner = new Runner(Succeeds);
        var link = For(target, runner);

        Assert.False(MacAppLocation.IsTranslocated("/Applications/keypaste.app/Contents/MacOS/keypaste"));
        Assert.True(link.Read().Translocated);
        Assert.Equal(Refused(CliLinkRefusal.Translocated), link.Link());

        Foreign();
        Assert.Equal(Refused(CliLinkRefusal.Translocated), link.Replace());
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public void A_foreign_file_is_never_linked_over_and_a_backup_never_replaced_without_asking()
    {
        var runner = new Runner(Succeeds);
        var link = For(_awkward, runner);
        Foreign();

        Assert.Equal(Refused(CliLinkRefusal.NotKeypaste), link.Link());

        File.WriteAllText(BackupPath, "the person's original");
        Assert.Equal(Refused(CliLinkRefusal.BackupExists), link.Replace());
        Assert.Equal(0, runner.Calls);
    }

    [Theory]
    [InlineData("0:412: execution error: User canceled. (-128)", CliLinkOutcome.Cancelled, null)]
    [InlineData("0:412: execution error: The command exited with a non-zero status. (3)", CliLinkOutcome.Refused, CliLinkRefusal.BackupExists)]
    [InlineData("0:412: execution error: The command exited with a non-zero status. (4)", CliLinkOutcome.Refused, CliLinkRefusal.NotKeypaste)]
    [InlineData("0:412: execution error: mkdir: /usr/local/bin: Permission denied (1)\n", CliLinkOutcome.Failed, null)]
    public void What_the_dialog_and_the_program_answered_is_reported(string standardError, CliLinkOutcome outcome, CliLinkRefusal? refusal)
    {
        var runner = new Runner(() => new ProcessResult(ToolFound: true, ExitCode: 1, string.Empty, standardError));
        var result = For(_awkward, runner).Link();

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(refusal, result.Refusal);
        Assert.Equal("/usr/bin/osascript", runner.FileName);
        Assert.Equal(1, runner.Calls);

        if (outcome == CliLinkOutcome.Failed)
        {
            Assert.Equal("mkdir: /usr/local/bin: Permission denied", result.Reason);
        }
    }

    [Fact]
    public void A_dialog_that_made_no_link_or_could_not_start_failed()
    {
        Assert.Equal(new CliLinkResult(CliLinkOutcome.Failed, Reason: "the link was not made"), For(_awkward, new Runner(Succeeds)).Link());
        Assert.Equal(CliLinkOutcome.Failed, For(_awkward, new Runner(() => new ProcessResult(ToolFound: false, -1, string.Empty, string.Empty))).Link().Outcome);
        Assert.Equal(
            new CliLinkResult(CliLinkOutcome.Failed, Reason: "timed out"),
            For(_awkward, new Runner(() => new ProcessResult(ToolFound: true, -1, string.Empty, "timed out"))).Link());
    }

    [Fact]
    public void The_dialog_writes_nothing_to_osascripts_input()
    {
        var runner = new Runner(Succeeds);
        For(_awkward, runner).Link();

        // The input's preamble is written as the child starts, and that write fails the start once the child has closed its input.
        Assert.Null(runner.Stdin);
        Assert.Empty(runner.StdinEncoding!.GetPreamble());
    }

    [Fact]
    public void A_dialog_that_linked_or_replaced_says_so()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), _posix);

        var linking = For(_awkward, new Runner(() => Linked(_awkward)));
        Assert.Equal(new CliLinkResult(CliLinkOutcome.Linked), linking.Link());
        Assert.Equal(CliLinkState.ThisCopy, linking.Read().State);
        Assert.Equal(new CliLinkResult(CliLinkOutcome.Linked), linking.Link());

        File.Delete(LinkPath);
        Foreign();
        var replacing = For(_awkward, new Runner(() =>
        {
            File.Move(LinkPath, BackupPath);
            return Linked(_awkward);
        }));
        Assert.Equal(new CliLinkResult(CliLinkOutcome.Replaced), replacing.Replace());
    }

    [Fact]
    public void Reading_names_this_copy_another_copy_and_anything_else()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), _posix);

        var link = For(_awkward, new Runner(Succeeds));
        Assert.Equal(new CliLinkStatus(CliLinkState.Absent, LinkPath, null, BackupPath, BackupExists: false, DirectoryOnPath: true, Translocated: false), link.Read());

        Directory.CreateDirectory(Path.GetDirectoryName(LinkPath)!);
        File.CreateSymbolicLink(LinkPath, _awkward);
        Assert.Equal(CliLinkState.ThisCopy, link.Read().State);

        Relink("/Applications/Old keypaste.app/Contents/MacOS/keypaste");
        Assert.Equal((CliLinkState.OtherCopy, "/Applications/Old keypaste.app/Contents/MacOS/keypaste"), StateOf(link));

        Relink("/opt/homebrew/bin/keypaste");
        Assert.Equal((CliLinkState.Foreign, "/opt/homebrew/bin/keypaste"), StateOf(link));

        File.Delete(LinkPath);
        Foreign();
        Assert.Equal((CliLinkState.Foreign, null), StateOf(link));

        File.Delete(LinkPath);
        Directory.CreateDirectory(LinkPath);
        Assert.Equal((CliLinkState.Foreign, null), StateOf(link));

        File.CreateSymbolicLink(BackupPath, Path.Combine(_root, "nowhere"));
        Assert.True(link.Read().BackupExists);
    }

    [Fact]
    public void Reading_names_a_keypaste_a_terminal_may_find_first_unless_it_starts_this_copy()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), _posix);

        Assert.Equal(["/Users/person/.local/bin/keypaste", "/opt/homebrew/bin/keypaste"], MacCliLink.EarlierPlaces("/Users/person"));

        var target = Bundle("keypaste.app");
        var link = For(target, new Runner(Succeeds));
        Directory.CreateDirectory(Path.GetDirectoryName(LocalBin)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Homebrew)!);
        Directory.CreateDirectory(Path.GetDirectoryName(LinkPath)!);
        Assert.Null(link.Read().EarlierCopy);

        File.WriteAllText(Homebrew, "#!/bin/sh\necho a Homebrew keypaste\n");
        Assert.Equal(Homebrew, link.Read().EarlierCopy);

        File.WriteAllText(LocalBin, "#!/bin/sh\necho the README's keypaste\n");
        Assert.Equal(LocalBin, link.Read().EarlierCopy);

        File.Delete(LocalBin);
        File.CreateSymbolicLink(LocalBin, Bundle("Old keypaste.app"));
        Assert.Equal(LocalBin, link.Read().EarlierCopy);

        // A link reaching this bundle through the one Settings made, a folder and a dangling link start no other keypaste.
        File.Delete(LocalBin);
        File.Delete(Homebrew);
        File.CreateSymbolicLink(LinkPath, target);
        File.CreateSymbolicLink(LocalBin, LinkPath);
        Directory.CreateDirectory(Homebrew);
        Assert.Equal(
            new CliLinkStatus(CliLinkState.ThisCopy, LinkPath, null, BackupPath, BackupExists: false, DirectoryOnPath: true, Translocated: false) { ThisCopyAt = LocalBin },
            link.Read());

        Directory.Delete(Homebrew);
        File.CreateSymbolicLink(Homebrew, Path.Combine(_root, "nowhere"));
        Assert.Null(link.Read().EarlierCopy);
    }

    [Fact]
    public void A_terminal_that_already_runs_this_copy_from_Homebrews_link_is_told_apart()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), _posix);

        var target = Bundle("keypaste.app");
        var link = For(target, new Runner(Succeeds));
        Directory.CreateDirectory(Path.GetDirectoryName(Homebrew)!);

        // Homebrew's cask links the app's own keypaste into its bin.
        File.CreateSymbolicLink(Homebrew, target);
        var status = link.Read();

        Assert.Equal(CliLinkState.Absent, status.State);
        Assert.Equal(Homebrew, status.ThisCopyAt);
        Assert.Null(status.EarlierCopy);
    }

    [Fact]
    public void The_bundled_keypaste_is_found_only_in_a_bundles_Contents_MacOS()
    {
        var macOS = Path.Combine(_root, "keypaste.app", "Contents", "MacOS");
        var plain = Path.Combine(_root, "bin");
        Directory.CreateDirectory(macOS);
        Directory.CreateDirectory(plain);

        Assert.Null(CliLinks.BundledProgram(macOS));

        File.WriteAllText(Path.Combine(macOS, "keypaste"), string.Empty);
        File.WriteAllText(Path.Combine(plain, "keypaste"), string.Empty);

        Assert.Equal(Path.Combine(macOS, "keypaste"), CliLinks.BundledProgram(macOS));
        Assert.Equal(Path.Combine(macOS, "keypaste"), CliLinks.BundledProgram(macOS + Path.DirectorySeparatorChar));
        Assert.Null(CliLinks.BundledProgram(plain));
    }

    [Fact]
    public void The_real_osascript_links_an_awkward_path_exactly_and_evaluates_none_of_it()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), _macOS);

        var (target, linkPath) = AwkwardBundle();
        var link = new MacCliLink(target, linkPath, [], Real(), administrator: false);

        Assert.Equal(new CliLinkResult(CliLinkOutcome.Linked), link.Link());
        Assert.Equal(target, new FileInfo(linkPath).LinkTarget);
        Assert.Equal(CliLinkState.ThisCopy, link.Read().State);
        AssertNothingEvaluated();
    }

    [Fact]
    public void The_real_osascript_replaces_a_foreign_file_and_keeps_it_byte_for_byte()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), _macOS);

        var (target, linkPath) = AwkwardBundle();
        byte[] original = [0xCA, 0xFE, 0xBA, 0xBE, 0, 1, 2];
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        File.WriteAllBytes(linkPath, original);
        var link = new MacCliLink(target, linkPath, [], Real(), administrator: false);

        Assert.Equal(new CliLinkResult(CliLinkOutcome.Replaced), link.Replace());
        Assert.Equal(original, File.ReadAllBytes(link.BackupPath));
        Assert.Equal(target, new FileInfo(linkPath).LinkTarget);
        AssertNothingEvaluated();
    }

    [Fact]
    public void The_real_program_keeps_a_backup_that_appeared_after_keypaste_looked()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), _macOS);

        var (target, linkPath) = AwkwardBundle();
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        File.WriteAllText(linkPath, "foreign");
        var backupPath = linkPath + ".keypaste-backup";
        var link = new MacCliLink(target, linkPath, [], Real(() => File.WriteAllText(backupPath, "the person's original")), administrator: false);

        Assert.Equal(Refused(CliLinkRefusal.BackupExists), link.Replace());
        Assert.Equal("foreign", File.ReadAllText(linkPath));
        Assert.Equal("the person's original", File.ReadAllText(backupPath));
        AssertNothingEvaluated();
    }

    [Fact]
    public void The_real_program_leaves_a_file_that_appeared_after_keypaste_looked()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), _macOS);

        var (target, linkPath) = AwkwardBundle();
        var link = new MacCliLink(
            target,
            linkPath,
            [],
            Real(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
                File.WriteAllText(linkPath, "foreign");
            }),
            administrator: false);

        Assert.Equal(Refused(CliLinkRefusal.NotKeypaste), link.Link());
        Assert.Equal("foreign", File.ReadAllText(linkPath));
        Assert.Null(new FileInfo(linkPath).LinkTarget);
        AssertNothingEvaluated();
    }

    [Fact]
    public void Removing_asks_with_its_own_words_and_passes_every_path_as_an_argument()
    {
        var arguments = MacCliLink.Arguments(_awkward, "/usr/local/bin/keypaste", MacLinkChange.Remove, administrator: true);

        Assert.Equal("remove", arguments[^1]);
        Assert.Contains(MacCliLink.RemovalPrompt, arguments[3], StringComparison.Ordinal);
        Assert.DoesNotContain(MacCliLink.Prompt, arguments[3], StringComparison.Ordinal);
        Assert.DoesNotContain(_awkward, arguments[3], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Removing_asks_for_an_administrator_only_where_the_person_cannot_write(bool writable)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), _posix);

        var target = Bundle("keypaste.app");
        Directory.CreateDirectory(Path.GetDirectoryName(LinkPath)!);
        File.CreateSymbolicLink(LinkPath, target);
        var runner = new Folder(writable, () => File.Delete(LinkPath));

        Assert.Equal(
            new CliLinkResult(CliLinkOutcome.Removed),
            new MacCliLink(target, LinkPath, [], runner, administrator: true).Unlink());
        Assert.Equal(["-w", Path.GetDirectoryName(LinkPath)!, "-a", "!", "-k", Path.GetDirectoryName(LinkPath)!], runner.Tested);
        Assert.Equal(MacCliLink.Arguments(target, LinkPath, MacLinkChange.Remove, administrator: !writable), runner.Changed);
    }

    [Fact]
    public void A_folder_where_only_a_files_owner_removes_it_still_asks()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip(_posix);
            return;
        }

        var directory = Path.GetDirectoryName(LinkPath)!;
        Directory.CreateDirectory(directory);
        var link = new MacCliLink(_awkward, LinkPath, [], Real(), administrator: true);
        Assert.False(link.RemovalAsksForAdministrator);

        File.SetUnixFileMode(directory, File.GetUnixFileMode(directory) | UnixFileMode.StickyBit);
        Assert.True(link.RemovalAsksForAdministrator);

        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Assert.True(link.RemovalAsksForAdministrator);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public void Linking_asks_for_an_administrator_as_Settings_says()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), _posix);

        var target = Bundle("keypaste.app");
        var runner = new Folder(writable: true, () => Linked(target));

        Assert.Equal(new CliLinkResult(CliLinkOutcome.Linked), new MacCliLink(target, LinkPath, [], runner, administrator: true).Link());
        Assert.Null(runner.Tested);
        Assert.Equal(MacCliLink.Arguments(target, LinkPath, MacLinkChange.Link, administrator: true), runner.Changed);
    }

    [Fact]
    public void The_real_removal_needs_no_dialog_in_a_folder_the_person_can_write()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), _macOS);

        var (target, linkPath) = AwkwardBundle();
        Assert.Equal(CliLinkOutcome.Linked, new MacCliLink(target, linkPath, [], Real(), administrator: false).Link().Outcome);

        Assert.Equal(
            new CliLinkResult(CliLinkOutcome.Removed),
            new MacCliLink(target, linkPath, [], new NoDialog(), administrator: true).Unlink());
        Assert.False(CliLinks.Occupied(linkPath));
        AssertNothingEvaluated();
    }

    [Fact]
    public void The_real_program_removes_a_link_to_any_bundle_and_leaves_a_file_keypaste_did_not_link()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), _macOS);

        var (target, linkPath) = AwkwardBundle();
        var link = new MacCliLink(target, linkPath, [], Real(), administrator: false);
        Assert.Equal(new CliLinkResult(CliLinkOutcome.Linked), link.Link());

        var another = new MacCliLink(Bundle("another.app"), linkPath, [], Real(), administrator: false);
        Assert.Equal(CliLinkState.OtherCopy, another.Read().State);
        Assert.Equal(new CliLinkResult(CliLinkOutcome.Removed), another.Unlink());
        Assert.False(CliLinks.Occupied(linkPath));
        Assert.Equal(new CliLinkResult(CliLinkOutcome.Removed), link.Unlink());

        File.WriteAllText(linkPath, "foreign");
        Assert.Equal(Refused(CliLinkRefusal.NotKeypaste), link.Unlink());
        Assert.Equal("foreign", File.ReadAllText(linkPath));
        AssertNothingEvaluated();
    }

    [Fact]
    public void The_real_program_leaves_a_file_that_replaced_the_link_after_keypaste_looked()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), _macOS);

        var (target, linkPath) = AwkwardBundle();
        Assert.Equal(CliLinkOutcome.Linked, new MacCliLink(target, linkPath, [], Real(), administrator: false).Link().Outcome);
        var link = new MacCliLink(
            target,
            linkPath,
            [],
            Real(() =>
            {
                File.Delete(linkPath);
                File.WriteAllText(linkPath, "foreign");
            }),
            administrator: false);

        Assert.Equal(Refused(CliLinkRefusal.NotKeypaste), link.Unlink());
        Assert.Equal("foreign", File.ReadAllText(linkPath));
        AssertNothingEvaluated();
    }

    [Fact]
    public void The_real_program_puts_back_what_a_replacement_kept_once_it_removes_the_link()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), _macOS);

        var (target, linkPath) = AwkwardBundle();
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        File.WriteAllText(linkPath, "the person's original");
        var link = new MacCliLink(target, linkPath, [], Real(), administrator: false);
        Assert.Equal(CliLinkOutcome.Replaced, link.Replace().Outcome);

        Assert.Equal(new CliLinkResult(CliLinkOutcome.Removed) { Restored = true }, link.Unlink());
        Assert.Equal("the person's original", File.ReadAllText(linkPath));
        Assert.False(CliLinks.Occupied(linkPath + ".keypaste-backup"));
        AssertNothingEvaluated();
    }

    [Fact]
    public void A_link_to_a_keypaste_outside_an_app_bundle_is_not_keypastes_to_remove()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), _macOS);

        var (target, linkPath) = AwkwardBundle();
        var loose = Path.Combine(_root, "tools", "Contents", "MacOS", "keypaste");
        Directory.CreateDirectory(Path.GetDirectoryName(loose)!);
        File.WriteAllText(loose, "#!/bin/sh\n");
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        File.CreateSymbolicLink(linkPath, loose);
        var link = new MacCliLink(target, linkPath, [], Real(), administrator: false);

        Assert.Equal(CliLinkState.Foreign, link.Read().State);
        Assert.Equal(Refused(CliLinkRefusal.NotKeypaste), link.Unlink());
        Assert.Equal(loose, new FileInfo(linkPath).LinkTarget);
    }

    [Fact]
    public void The_root_program_removes_only_a_link_naming_an_app_bundles_keypaste()
    {
        Assert.Contains("*.app/Contents/MacOS/keypaste) /bin/rm -f", MacCliLink.Program, StringComparison.Ordinal);
        Assert.DoesNotContain("in */Contents/MacOS/keypaste)", MacCliLink.Program, StringComparison.Ordinal);
    }

    private static ProcessResult Succeeds() => new(ToolFound: true, ExitCode: 0, string.Empty, string.Empty);

    private static CliLinkResult Refused(CliLinkRefusal refusal) => new(CliLinkOutcome.Refused, refusal);

    private static (CliLinkState, string?) StateOf(MacCliLink link)
    {
        var status = link.Read();
        return (status.State, status.LinkedTo);
    }

    private static After Real(Action? before = null) => new(before ?? (() => { }));

    private MacCliLink For(string target, Runner runner) => new(target, LinkPath, [LocalBin, Homebrew], runner, administrator: true);

    private void Foreign()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LinkPath)!);
        File.WriteAllText(LinkPath, "#!/bin/sh\necho another keypaste\n");
    }

    private string Bundle(string name)
    {
        var macOS = Path.Combine(_root, name, "Contents", "MacOS");
        Directory.CreateDirectory(macOS);

        var program = Path.Combine(macOS, "keypaste");
        File.WriteAllText(program, "#!/bin/sh\n");
        return program;
    }

    private void Relink(string target)
    {
        File.Delete(LinkPath);
        File.CreateSymbolicLink(LinkPath, target);
    }

    private ProcessResult Linked(string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LinkPath)!);
        File.CreateSymbolicLink(LinkPath, target);
        return Succeeds();
    }

    // Every awkward character, and a command substitution that would create a file in this directory were any shell to evaluate the path.
    private (string Target, string LinkPath) AwkwardBundle()
    {
        var awkward = Path.Combine(_root, $"it's \"key\" \\ é $(touch {_root}/pwned) `touch {_root}/pwned-too`");
        var macOS = Path.Combine(awkward, "keypaste.app", "Contents", "MacOS");
        Directory.CreateDirectory(macOS);

        var target = Path.Combine(macOS, "keypaste");
        File.WriteAllText(target, "#!/bin/sh\n");

        return (target, Path.Combine(awkward, "usr local bin", "keypaste"));
    }

    private void AssertNothingEvaluated()
    {
        Assert.False(File.Exists(Path.Combine(_root, "pwned")));
        Assert.False(File.Exists(Path.Combine(_root, "pwned-too")));
    }

    private sealed class Runner(Func<ProcessResult> answer) : IProcessRunner
    {
        internal int Calls { get; private set; }

        internal string? FileName { get; private set; }

        internal string? Stdin { get; private set; }

        internal Encoding? StdinEncoding { get; private set; }

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            Calls++;
            FileName = fileName;
            Stdin = stdin;
            StdinEncoding = stdinEncoding;
            return answer();
        }
    }

    // Answers whether the folder can be written to, and keeps what osascript was given.
    private sealed class Folder(bool writable, Action change) : IProcessRunner
    {
        internal IReadOnlyList<string>? Tested { get; private set; }

        internal IReadOnlyList<string>? Changed { get; private set; }

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            if (fileName == "/bin/test")
            {
                Tested = arguments;
                return new ProcessResult(ToolFound: true, ExitCode: writable ? 0 : 1, string.Empty, string.Empty);
            }

            Changed = arguments;
            change();
            return Succeeds();
        }
    }

    // The system's runner, which fails the test rather than show the administrator dialog.
    private sealed class NoDialog : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            Assert.DoesNotContain(arguments, argument => argument.Contains("administrator privileges", StringComparison.Ordinal));
            return new SystemProcessRunner().Run(fileName, arguments, stdin, stdinEncoding, timeout);
        }
    }

    // The system's runner, given exactly what the link passes, once something else has happened first.
    private sealed class After(Action before) : IProcessRunner
    {
        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            before();
            return new SystemProcessRunner().Run(fileName, arguments, stdin, stdinEncoding, timeout);
        }
    }
}
