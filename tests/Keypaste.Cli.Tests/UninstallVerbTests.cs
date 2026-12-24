using System.Runtime.InteropServices;
using System.Text;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Processes;
using Keypaste.Core.Removal;
using Keypaste.Core.Tests;
using Microsoft.Win32;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste uninstall</c> lists what keypaste added to this computer and removes it on the person's word, under the
/// harness's folders, its own registry branch on Windows, and a link and login entry that only record what they were asked.
/// </summary>
[Trait("Level", "Integration")]
public sealed class UninstallVerbTests : IDisposable
{
    private const string _holdingKeypaste = """{"mcpServers": {"keypaste": {"command": "k"}}}""";

    private readonly CliHarness _harness = new();
    private readonly HostPlaces _places;
    private readonly BrowserHosts _hosts;
    private readonly RecordingLink _link;
    private readonly RecordingLogin _login = new();
    private readonly FakeShareServer _server = new();
    private readonly XdgLinkHandler _links;

    public UninstallVerbTests()
    {
        _harness.Environment["PATH"] = Path.Combine(_harness.Directory, "bin");
        _harness.Environment["XDG_CONFIG_HOME"] = Path.Combine(_harness.Directory, "config");
        _harness.Environment["LOCALAPPDATA"] = Path.Combine(_harness.Directory, "local");
        _harness.ProcessPath = Path.Combine(_harness.Directory, "app", CliProgram.ExecutableName);
        Directory.CreateDirectory(Path.GetDirectoryName(_harness.ProcessPath)!);
        File.WriteAllText(_harness.ProcessPath, string.Empty);

        _places = HostPlaces.From(name => _harness.Environment.GetValueOrDefault(name), McpClientMachine.CurrentPlatform, _harness.HostRegistryRoot);
        Assert.True(HostProgram.TryForTheCli(_harness.ProcessPath, appImage: null, out var program, out var error), error);
        _hosts = new BrowserHosts(_places, OperatingSystem.IsWindows() ? new RegistryHostKeys() : null, program, KeypasteHome.BrowserHostsPath(Home));

        _link = new RecordingLink(Path.Combine(_harness.Directory, ".local", "bin", "keypaste"));
        _harness.TerminalLink = _link;
        _harness.LoginItem = _login;
        _links = new XdgLinkHandler(Path.Combine(_harness.Directory, "data"), Path.Combine(_harness.Directory, "config"), _harness.ProcessPath);
        _harness.LinkHandler = _links;
    }

    private string Home => _harness.Environment[KeypasteHome.EnvironmentVariable];

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_harness.HostRegistryRoot, throwOnMissingSubKey: false);
        }

        _harness.Dispose();
        _server.Dispose();
    }

    [Fact]
    public void It_lists_what_keypaste_added_asks_once_and_removes_it_keeping_the_vault_and_keypastes_folder()
    {
        var cursor = SetUpEverything();
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue("y");

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall"));

        Assert.Equal(
            [
                "  the app                   you delete the files you unpacked from keypaste's archive",
                $"  {_link.LinkPath}, Open at login and keypaste: links opening in keypaste  removed",
                $"  {Connected.PadRight(24)}  disconnected",
                "  settings and agent rules  stays",
                "",
                "Your vaults and their backups stay where they are.",
                "",
                "",
                "Delete the files you unpacked from keypaste's archive to finish.",
            ],
            Lines(_harness.Out));
        Assert.Equal(["Remove keypaste from this computer? [y/N] "], _harness.Prompt.PromptsSeen);
        Assert.Contains("✓ removed keypaste in Cursor", _harness.Err, StringComparison.Ordinal);
        Assert.Contains($"✓ removed {_link.LinkPath}", _harness.Err, StringComparison.Ordinal);

        Assert.DoesNotContain("keypaste", File.ReadAllText(cursor), StringComparison.Ordinal);
        Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.Equal((1, 1), (_link.Unlinks, _login.Disables));
        Assert.False(File.Exists(_links.EntryPath));
        Assert.True(File.Exists(_harness.VaultPath));
        Assert.True(Directory.Exists(Home));
    }

    [Fact]
    public void Where_keypaste_can_remove_itself_it_shows_the_windows_rows_and_removes_itself_and_its_folder()
    {
        SetUpEverything();
        File.WriteAllText(Path.Combine(Home, "notes.txt"), "the person's");
        File.WriteAllText(Path.Combine(Home, KeypasteHome.AuditFileName), "log");
        var removal = Removes(exitCode: 0, everyone: true);

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall"));

        Assert.Equal(
            [
                "  the app and its command   removed",
                $"  {Connected.PadRight(24)}  disconnected",
                $"  settings and agent rules  {Trashed}",
                $"  activity log              {Trashed}",
                "",
                "Your vaults and their backups stay where they are.",
                "Your computer asks for an administrator's password.",
                "This removes keypaste for everyone who uses this computer.",
                $"{Path.Combine(Home, "notes.txt")} stays: keypaste didn't put it there.",
                "",
                "",
                "keypaste is removed from this computer.",
            ],
            Lines(_harness.Out));
        Assert.Equal(["Remove keypaste from this computer? [y/N] "], _harness.Prompt.PromptsSeen);
        Assert.Equal("0", Assert.Single(removal.Runs)[4]);
        Assert.Contains(Home, removal.Runs[0]);
        Assert.True(removal.MarkedBefore, "the removal ran without the mark that lets it go on");
    }

    /// <summary>Each flag leaves its part out of what the removal is given and says that it stays; the sign-in and temporary files go all the same.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Each_keep_flag_leaves_its_part_of_the_folder(bool keepSettings, bool keepLog)
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Path.Combine(Home, KeypasteHome.SettingsFileName), "settings");
        File.WriteAllText(Path.Combine(Home, KeypasteHome.AuditFileName), "log");
        var removal = Removes(exitCode: 0);

        _harness.AssertExit(ExitCode.Success, _harness.Run(["uninstall", .. keepSettings ? ["--keep-settings"] : Array.Empty<string>(), .. keepLog ? ["--keep-log"] : Array.Empty<string>()]));

        Assert.Contains($"  settings and agent rules  {(keepSettings ? "stays" : Trashed)}", Lines(_harness.Out));
        Assert.Contains($"  activity log              {(keepLog ? "stays" : Trashed)}", Lines(_harness.Out));
        var given = Assert.Single(removal.Runs);
        Assert.Equal((!keepSettings, !keepLog), (given.Contains("trash:" + KeypasteHome.SettingsFileName), given.Contains("trash:" + KeypasteHome.AuditFileName)));
        Assert.Contains("delete:" + KeypasteHome.AccountFileName, given);
    }

    [Theory]
    [InlineData(4, "Not finished: keypaste could not remove itself, so {0} stays too. Run `sudo apt purge keypaste`.")]
    [InlineData(1, "Not finished: keypaste could not remove itself, so {0} stays too. Run `sudo apt purge keypaste`.")]
    [InlineData(3, "Not finished: keypaste was opened again meanwhile, so {0} stays. If keypaste is still here, run `sudo apt purge keypaste`.")]
    public void What_the_removal_of_itself_left_is_said(int exitCode, string expected)
    {
        Removes(exitCode);
        _harness.Route = new InstallRoute(InstalledBy.Apt, null, null) { RemoveCommand = "sudo apt purge keypaste" };

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("uninstall"));

        Assert.Equal(string.Format(System.Globalization.CultureInfo.InvariantCulture, expected, Home), Lines(_harness.Out)[^1]);
    }

    [Fact]
    public void Files_still_there_once_keypaste_is_gone_are_named_and_a_part_the_person_kept_is_not()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Path.Combine(Home, KeypasteHome.SettingsFileName), "settings");
        File.WriteAllText(Path.Combine(Home, KeypasteHome.AuditFileName), "log");
        File.WriteAllText(Path.Combine(Home, "notes.txt"), "the person's");
        Removes(exitCode: 5);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("uninstall", "--keep-log"));

        var lines = Lines(_harness.Out);
        var left = lines[(lines.IndexOf("Not finished: keypaste is removed, but these are still there. Delete them by hand:") + 1)..];
        Assert.Contains($"  {Path.Combine(Home, KeypasteHome.SettingsFileName)}", left);
        Assert.DoesNotContain(left, line => line.EndsWith(KeypasteHome.AuditFileName, StringComparison.Ordinal) || line.EndsWith("notes.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void An_administrators_password_is_said_before_anything_asks_for_it()
    {
        Removes(exitCode: 0);

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall"));

        Assert.Contains("Your computer asks for an administrator's password.", Lines(_harness.Out));
    }

    [Fact]
    public void A_removal_that_could_not_start_says_so_and_changes_neither_the_sign_in_nor_what_requests_may_start()
    {
        TestAccount.SignIn(Home);
        Removes(exitCode: 0).Missing = true;
        _harness.Route = new InstallRoute(InstalledBy.Apt, null, null) { RemoveCommand = "sudo apt purge keypaste" };

        _harness.AssertExit(ExitCode.InternalError, CliApp.Run(["uninstall"], _harness.NewContext(shareTransport: _server)));

        Assert.Equal($"Not finished: the system could not start the removal, so keypaste and {Home} stay. Run `sudo apt purge keypaste`.", Lines(_harness.Out)[^1]);
        Assert.False(UninstalledMark.IsLeft(Home), "keypaste stayed with the mark that keeps requests from starting it");
        Assert.NotNull(new AccountStore(Home).Read());
        Assert.Empty(_server.Requests);
    }

    /// <summary>The sign-in ends whatever becomes of the folder, once keypaste is gone; with no network it still goes from this computer.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(5, false)]
    [InlineData(0, true)]
    [InlineData(5, true)]
    public void Once_keypaste_is_gone_the_sign_in_is_ended_and_deleted(int exitCode, bool offline)
    {
        TestAccount.SignIn(Home);
        _server.Unreachable = offline;
        Removes(exitCode);

        _ = CliApp.Run(["uninstall", "--keep-settings", "--keep-log"], _harness.NewContext(shareTransport: _server));

        Assert.Equal("/v1/account/token", Assert.Single(_server.Requests).Uri.AbsolutePath);
        Assert.Equal(offline, _server.Tokens.ContainsKey(TestAccount.Token));
        Assert.Equal(offline, _harness.Err.Contains("keypaste's server couldn't be reached, so your sign-in is gone from this computer but wasn't ended on the server", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(Home, KeypasteHome.AccountFileName)));
    }

    [Fact]
    public void In_offline_mode_it_says_the_sign_in_was_not_ended_on_the_server()
    {
        TestAccount.SignIn(Home);
        File.WriteAllText(KeypasteHome.SettingsPath(Home), "[[internet]]\noffline_mode = 1\n");
        Removes(exitCode: 0);

        _ = CliApp.Run(["uninstall", "--keep-settings", "--keep-log"], _harness.NewContext(shareTransport: _server));

        Assert.Empty(_server.Requests);
        Assert.Contains("Offline mode is on, so your sign-in is gone from this computer but wasn't ended on the server", _harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Home, KeypasteHome.AccountFileName)));
    }

    [Fact]
    public void A_folder_that_is_a_link_stays_and_the_sign_in_in_it_is_ended_all_the_same()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a link needs a right most Windows accounts lack");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_harness.Directory, "elsewhere")).FullName;
        Directory.CreateSymbolicLink(Home, elsewhere);
        TestAccount.SignIn(Home);
        Removes(exitCode: 0);

        _ = CliApp.Run(["uninstall"], _harness.NewContext(shareTransport: _server));

        Assert.Single(_server.Requests);
        Assert.False(File.Exists(Path.Combine(elsewhere, KeypasteHome.AccountFileName)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_the_person_removes_the_app_the_sign_in_ends_on_their_word_and_never_for_an_installer(bool assumeYes)
    {
        SetUpEverything();
        TestAccount.SignIn(Home);
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue("y");

        _harness.AssertExit(ExitCode.Success, CliApp.Run(["uninstall", .. assumeYes ? ["--yes"] : Array.Empty<string>()], _harness.NewContext(shareTransport: _server)));

        Assert.Equal(assumeYes ? 0 : 1, _server.Requests.Count);
        Assert.Equal(assumeYes, new AccountStore(Home).Read() is not null);
    }

    [Fact]
    public void A_keypaste_that_stayed_stays_signed_in()
    {
        TestAccount.SignIn(Home);
        Removes(exitCode: 4);

        _harness.AssertExit(ExitCode.InternalError, CliApp.Run(["uninstall"], _harness.NewContext(shareTransport: _server)));

        Assert.Empty(_server.Requests);
        Assert.NotNull(new AccountStore(Home).Read());
    }

    /// <summary>Without its mark a removal stops at once, so none is started, and a file of the person's under that name is left as it is.</summary>
    [Fact]
    public void The_persons_file_named_like_keypastes_mark_stays_and_so_does_keypaste()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Path.Combine(Home, "Uninstalled"), "the person's");
        Assert.SkipUnless(File.Exists(Path.Combine(Home, "uninstalled")), "this disk tells case apart");
        var removal = Removes(exitCode: 0);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("uninstall"));

        Assert.Empty(removal.Runs);
        Assert.Equal(["Uninstalled"], Directory.EnumerateFiles(Home).Select(Path.GetFileName));
        Assert.Equal("the person's", File.ReadAllText(Path.Combine(Home, "Uninstalled")));
    }

    [Fact]
    public void With_yes_keypaste_and_its_folder_stay_since_the_installers_that_run_it_remove_keypaste_themselves()
    {
        SetUpEverything();
        var removal = Removes(exitCode: 0);

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.Empty(removal.Runs);
        Assert.Contains($"  keeps            your vaults, their backups and {Home}", Lines(_harness.Out));
        Assert.EndsWith("Delete the files you unpacked from keypaste's archive to finish.", _harness.Out.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void Itself_stays_while_anything_else_could_not_be_removed()
    {
        SetUpEverything();
        _link.Answer = new CliLinkResult(CliLinkOutcome.Cancelled);
        var removal = Removes(exitCode: 0);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("uninstall"));

        Assert.Empty(removal.Runs);
        Assert.False(UninstalledMark.IsLeft(Home), "an unfinished removal left the mark");
    }

    [Fact]
    public void No_to_the_question_changes_nothing()
    {
        var cursor = SetUpEverything();
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue("n");

        _harness.AssertExit(ExitCode.Refused, _harness.Run("uninstall"));

        Assert.Contains("Cancelled. Nothing was changed.", _harness.Err, StringComparison.Ordinal);
        Assert.Contains("keypaste", File.ReadAllText(cursor), StringComparison.Ordinal);
        Assert.True(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.Equal((0, 0), (_link.Unlinks, _login.Disables));
    }

    [Fact]
    public void Without_a_terminal_it_needs_yes_and_changes_nothing()
    {
        SetUpEverything();

        _harness.AssertExit(ExitCode.UsageError, _harness.Run("uninstall"));

        Assert.Contains("keypaste uninstall: --yes is required when stdin is not a terminal; nothing was changed", _harness.Err, StringComparison.Ordinal);
        Assert.True(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
    }

    [Fact]
    public void While_the_app_runs_it_refuses_since_the_app_would_set_the_browsers_up_again()
    {
        SetUpEverything();
        Assert.True(AppClaim.TryAcquire(Home, out var app));

        using (app)
        {
            _harness.AssertExit(ExitCode.UsageError, _harness.Run("uninstall", "--yes"));
        }

        Assert.Contains("keypaste uninstall: the keypaste app is running; quit it, or use Help › Uninstall keypaste… there. Nothing was changed.", _harness.Err, StringComparison.Ordinal);
        Assert.True(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.Equal((0, 0), (_link.Unlinks, _login.Disables));
    }

    /// <summary>A claim it may not write can't say whether an app runs, and one that does would set the browsers up again and lose its folder under it.</summary>
    [Fact]
    public void When_it_cannot_tell_whether_the_app_runs_it_stops_with_the_reason_and_changes_nothing()
    {
        SetUpEverything();
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess, "a file's mode refuses root nothing");
        Assert.True(AppClaim.TryAcquire(Home, out var earlier));
        earlier.Dispose();
        var folder = Path.Combine(Home, VaultClaim.DirectoryName);
        var claim = new FileInfo(Path.Combine(folder, AppClaim.FileName)) { IsReadOnly = true };

        try
        {
            _harness.AssertExit(ExitCode.InternalError, _harness.Run("uninstall", "--yes"));
        }
        finally
        {
            claim.IsReadOnly = false;
        }

        Assert.Contains($"keypaste uninstall: can't tell whether the keypaste app is running, since {folder} can't be written. Give yourself write access to it, then run this again. Nothing was changed.", _harness.Err, StringComparison.Ordinal);
        Assert.True(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.Equal((0, 0), (_link.Unlinks, _login.Disables));
    }

    [Fact]
    public void What_it_could_not_remove_is_said_with_the_next_step_and_the_rest_is_removed()
    {
        SetUpEverything();
        _link.Answer = new CliLinkResult(CliLinkOutcome.Cancelled);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("uninstall", "--yes"));

        Assert.Contains($"keypaste uninstall: {_link.LinkPath}: the administrator dialog was cancelled; remove it by hand as keypaste's docs say, or run keypaste uninstall again", _harness.Err, StringComparison.Ordinal);
        Assert.EndsWith("Not finished: remove what's left by hand as keypaste's docs say, then delete the files you unpacked from keypaste's archive.", _harness.Out.TrimEnd(), StringComparison.Ordinal);
        Assert.False(File.Exists(_places.ManifestFile(HostBrowser.Chrome)));
        Assert.Equal(1, _login.Disables);
    }

    [Fact]
    public void With_nothing_added_it_asks_nothing_and_says_so()
    {
        _harness.Prompt.Interactive = true;

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall"));

        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.EndsWith("keypaste added nothing here that needs removing. Delete the files you unpacked from keypaste's archive to finish.", _harness.Out.TrimEnd(), StringComparison.Ordinal);
    }

    /// <summary>A tool that can't be checked holds nothing back: everything else goes, and it is named last with its file and what to look for.</summary>
    [Fact]
    public void An_AI_tool_it_could_not_check_is_named_with_its_file_and_holds_nothing_back()
    {
        var vsCode = SeedTool("vscode", "{ not json");
        _login.Entry = LoginEntry.Keypaste;

        _harness.AssertExit(ExitCode.ToolsLeft, _harness.Run("uninstall", "--yes"));

        Assert.Contains("  AI tool          VS Code: couldn't be checked", Lines(_harness.Out));
        Assert.StartsWith($"keypaste uninstall: could not check VS Code: {vsCode} ", Lines(_harness.Err)[^1], StringComparison.Ordinal);
        Assert.EndsWith(". If keypaste is there, delete \"keypaste\" under \"servers\" in that file.", Lines(_harness.Err)[^1], StringComparison.Ordinal);
        Assert.Equal("Delete the files you unpacked from keypaste's archive to finish.", Lines(_harness.Out)[^1]);
        Assert.Equal(1, _login.Disables);
        Assert.Equal("{ not json", File.ReadAllText(vsCode));
    }

    /// <summary>A tool that still holds keypaste has a code of its own, so an installer goes on past it, and the last thing said is where keypaste is.</summary>
    [Theory]
    [InlineData(true, "Claude Code could not be started")]
    [InlineData(false, "its command, claude, was not found")]
    public void An_AI_tool_keypaste_cannot_be_taken_out_of_is_named_with_its_file_and_holds_nothing_back(bool there, string reason)
    {
        var settings = SeedTool("claude-code", _holdingKeypaste);

        if (there)
        {
            Plant("claude");
        }
        else
        {
            // Where a real one is installed, the uninstall finds it and the harness's runner doesn't start it.
            var machine = McpClientMachine.From(name => _harness.Environment.GetValueOrDefault(name), McpClientMachine.CurrentPlatform).ForARemoval();
            Assert.SkipWhen(McpClientSetup.Locate(McpClientCatalog.Find("claude-code")!, machine).Found, "this computer has Claude Code in an install folder");
        }

        _login.Entry = LoginEntry.Keypaste;

        _harness.AssertExit(ExitCode.ToolsLeft, _harness.Run("uninstall", "--yes"));

        Assert.Contains(there ? "  AI tool          keypaste in Claude Code" : "  AI tool          Claude Code: still connected", Lines(_harness.Out));
        Assert.Equal($"keypaste uninstall: Claude Code still holds keypaste: {reason}. Delete \"keypaste\" under \"mcpServers\" in {settings}.", Lines(_harness.Err)[^1]);
        Assert.DoesNotContain("again", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("Not finished", _harness.Out, StringComparison.Ordinal);
        Assert.Equal(there ? 1 : 0, _harness.ProcessRunner.Calls.Count);
        Assert.Equal(1, _login.Disables);
        Assert.Equal(_holdingKeypaste, File.ReadAllText(settings));
        Assert.True(UninstalledMark.IsLeft(Home), "without the mark a request could start keypaste while its installer removes it");
    }

    [Fact]
    public void In_a_terminal_keypaste_removes_itself_and_signs_out_with_an_AI_tool_left_and_names_it_last()
    {
        SetUpEverything();
        var settings = SeedTool("claude-code", _holdingKeypaste);
        Plant("claude");
        var removal = Removes(exitCode: 0);

        _harness.AssertExit(ExitCode.ToolsLeft, _harness.Run("uninstall"));

        Assert.Single(removal.Runs);
        Assert.Equal("keypaste is removed from this computer.", Lines(_harness.Out)[^1]);
        Assert.Equal($"keypaste uninstall: Claude Code still holds keypaste: Claude Code could not be started. Delete \"keypaste\" under \"mcpServers\" in {settings}.", Lines(_harness.Err)[^1]);
    }

    [Fact]
    public void An_AI_tool_left_does_not_hide_that_something_else_was()
    {
        SetUpEverything();
        SeedTool("claude-code", _holdingKeypaste);
        Plant("claude");
        _link.Answer = new CliLinkResult(CliLinkOutcome.Cancelled);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("uninstall", "--yes"));

        Assert.Contains("Claude Code still holds keypaste", _harness.Err, StringComparison.Ordinal);
        Assert.StartsWith("Not finished: ", Lines(_harness.Out)[^1], StringComparison.Ordinal);
        Assert.False(UninstalledMark.IsLeft(Home));
    }

    [Fact]
    public void An_AI_tool_without_keypaste_is_not_mentioned_when_its_command_does_not_start()
    {
        SeedTool("claude-code", """{"mcpServers": {}}""");
        Plant("claude");

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.DoesNotContain("Claude Code", _harness.Out + _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.ProcessRunner.Calls);
    }

    [Fact]
    public void A_login_entry_the_person_wrote_is_said_as_left_and_never_removed()
    {
        _login.Entry = LoginEntry.NotKeypaste;
        _harness.Prompt.Interactive = true;

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall"));

        Assert.Contains($"Open at login stays: {_login.Place} is not an entry keypaste wrote.", _harness.Out, StringComparison.Ordinal);
        Assert.Empty(_harness.Prompt.PromptsSeen);
        Assert.Equal(0, _login.Disables);
    }

    [Fact]
    public void Removing_the_link_says_what_it_puts_back()
    {
        _link.State = CliLinkState.ThisCopy;
        _link.BackupExists = true;
        _link.Answer = new CliLinkResult(CliLinkOutcome.Removed) { Restored = true };

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.Contains($"  terminal link    {_link.LinkPath}, putting back what was there before from {_link.BackupPath}", _harness.Out, StringComparison.Ordinal);
        Assert.Contains($"✓ removed {_link.LinkPath} and put back what was there before, from {_link.BackupPath}", _harness.Err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(InstalledBy.Homebrew, null, "brew uninstall keypaste", "Run `brew uninstall keypaste` to finish.")]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, "brew uninstall --cask keypaste", "Run `brew uninstall --cask keypaste` to finish.")]
    [InlineData(InstalledBy.Scoop, null, "scoop uninstall keypaste-app", "Run `scoop uninstall keypaste-app` to finish.")]
    [InlineData(InstalledBy.Apt, null, "sudo apt purge keypaste", "Run `sudo apt purge keypaste` to finish.")]
    [InlineData(InstalledBy.Dnf, null, "sudo dnf remove keypaste", "Run `sudo dnf remove keypaste` to finish.")]
    [InlineData(InstalledBy.App, UpdateKind.WindowsInstaller, null, "Remove keypaste in Settings › Apps to finish.")]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, null, "Drag keypaste from Applications to the Trash to finish.")]
    [InlineData(InstalledBy.App, UpdateKind.LinuxAppImage, null, "Delete the keypaste AppImage to finish.")]
    [InlineData(InstalledBy.Archive, null, null, "Delete the files you unpacked from keypaste's archive to finish.")]
    [InlineData(InstalledBy.DiskImage, null, null, "Delete the keypaste app to finish.")]
    [InlineData(InstalledBy.Unknown, null, null, "Delete the keypaste app to finish.")]
    public void Its_last_line_names_the_removal_of_the_way_keypaste_was_installed(InstalledBy by, UpdateKind? kind, string? command, string expected)
    {
        SetUpEverything();
        _harness.Route = new InstallRoute(by, kind is { } updates ? new UpdateTarget(updates, Architecture.X64, "/installed") : null, null) { RemoveCommand = command };

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.Equal(expected, Lines(_harness.Out)[^1]);
        Assert.True(Directory.Exists(Home));
    }

    [Fact]
    public void Unfinished_it_still_names_the_removal_of_the_way_keypaste_was_installed()
    {
        SetUpEverything();
        _link.Answer = new CliLinkResult(CliLinkOutcome.Cancelled);
        _harness.Route = new InstallRoute(InstalledBy.Apt, null, null) { RemoveCommand = "sudo apt purge keypaste" };

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("uninstall", "--yes"));

        Assert.Equal("Not finished: remove what's left by hand as keypaste's docs say, then run `sudo apt purge keypaste`.", Lines(_harness.Out)[^1]);
    }

    [Fact]
    public void Keypastes_Windows_Hello_key_is_listed_and_deleted_through_the_app_beside_the_command()
    {
        var app = new KeyHoldingApp(WindowsHelloKeyThroughApp.Flag, KeyThroughApp.PresentOrGone);
        _harness.WindowsHelloKey = new WindowsHelloKeyThroughApp("keypaste-app.exe", app);

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.Contains("  windows hello    keypaste's Windows Hello key", Lines(_harness.Out));
        Assert.Contains("✓ removed keypaste's Windows Hello key", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(["read", "delete"], app.Actions);
    }

    [Fact]
    public void A_Windows_Hello_key_the_app_could_not_check_is_said_as_left_finishes_the_removal_and_is_never_deleted()
    {
        var app = new KeyHoldingApp(WindowsHelloKeyThroughApp.Flag, KeyThroughApp.Failed, "Windows Hello answered UnknownError");
        _harness.WindowsHelloKey = new WindowsHelloKeyThroughApp("keypaste-app.exe", app);

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.Contains("  leaves           Windows Hello key: not checked (Windows Hello answered UnknownError); a key left there opens nothing", Lines(_harness.Out));
        Assert.DoesNotContain("Not finished", _harness.Out, StringComparison.Ordinal);
        Assert.Equal(["read"], app.Actions);
    }

    [Fact]
    public void A_bare_AppImages_menu_entry_is_listed_and_removed_with_its_icons()
    {
        var mount = Path.Combine(_harness.Directory, "mount");
        foreach (var icon in new[] { Path.Combine("scalable", "apps", "com.keypaste.app.svg"), Path.Combine("256x256", "apps", "com.keypaste.app.png") })
        {
            var carried = Path.Combine(mount, "usr", "share", "icons", "hicolor", icon);
            Directory.CreateDirectory(Path.GetDirectoryName(carried)!);
            File.WriteAllText(carried, "icon");
        }

        Assert.True(new XdgMenuEntry(Path.Combine(_harness.Directory, "data"), "/home/sam/keypaste.AppImage", mount).KeepCurrent());
        var menu = new XdgMenuEntry(Path.Combine(_harness.Directory, "data"));
        _harness.MenuEntry = menu;

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.Contains("  menu             keypaste in the applications menu", Lines(_harness.Out));
        Assert.Contains("✓ removed keypaste in the applications menu", _harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(menu.EntryPath));
        Assert.DoesNotContain(menu.IconPaths, File.Exists);
    }

    [Fact]
    public void Touch_ID_keys_a_crash_left_are_listed_and_deleted_through_the_app_the_command_is_inside()
    {
        var app = new KeyHoldingApp(TouchIdKeysThroughApp.Flag, KeyThroughApp.PresentOrGone);
        _harness.TouchIdKeys = new TouchIdKeysThroughApp("/Applications/keypaste.app/Contents/MacOS/keypaste-app", app);

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.Contains("  touch id         keypaste's Touch ID keys", Lines(_harness.Out));
        Assert.Contains("✓ removed keypaste's Touch ID keys", _harness.Err, StringComparison.Ordinal);
        Assert.Equal(["read", "delete"], app.Actions);
    }

    [Fact]
    public void Touch_ID_keys_the_app_could_not_check_are_said_as_left_and_finish_the_removal()
    {
        var app = new KeyHoldingApp(TouchIdKeysThroughApp.Flag, KeyThroughApp.Failed, "the keychain refused, status -25291");
        _harness.TouchIdKeys = new TouchIdKeysThroughApp("/Applications/keypaste.app/Contents/MacOS/keypaste-app", app);

        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.Contains("  leaves           Touch ID keys: not checked (the keychain refused, status -25291); a key left there opens nothing", Lines(_harness.Out));
        Assert.Equal(["read"], app.Actions);
    }

    [Fact]
    public void A_finished_removal_leaves_the_uninstalled_mark_so_no_request_starts_keypaste_T81()
    {
        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--yes"));

        Assert.True(UninstalledMark.IsLeft(Home), "a finished removal left no mark");
    }

    [Fact]
    public void An_unfinished_removal_leaves_no_uninstalled_mark()
    {
        _link.State = CliLinkState.ThisCopy;
        _link.Answer = new CliLinkResult(CliLinkOutcome.Cancelled);

        _harness.AssertExit(ExitCode.InternalError, _harness.Run("uninstall", "--yes"));

        Assert.False(UninstalledMark.IsLeft(Home), "an unfinished removal left the mark");
    }

    [Fact]
    public void Its_help_says_browser_fill_is_removed_so_a_later_install_sets_it_up_again()
    {
        _harness.AssertExit(ExitCode.Success, _harness.Run("uninstall", "--help"));

        Assert.Contains("browser fill is removed rather than turned off, so installing keypaste again", _harness.Out.ReplaceLineEndings(" ").Replace("  ", " ", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static string Connected => OperatingSystem.IsLinux() ? "Cursor and Chrome" : "Cursor, Chrome and Brave";

    private static string Trashed => OperatingSystem.IsWindows() ? "moved to the Recycle Bin" : "moved to the Trash";

    private static string Chrome => OperatingSystem.IsLinux() ? "Chrome" : "Chrome and Brave";

    private static List<string> Lines(string text) => [.. text.TrimEnd('\n').Split('\n').Select(line => line.TrimEnd('\r'))];

    private string SeedTool(string id, string settings)
    {
        var path = McpClientCatalog.Find(id)!.Configuration!.PathOn(McpClientMachine.From(name => _harness.Environment.GetValueOrDefault(name), McpClientMachine.CurrentPlatform))!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, settings);
        return path;
    }

    // A command the harness's runner finds nowhere, so it is there and doesn't start.
    private void Plant(string command)
    {
        var path = Path.Combine(_harness.Environment["PATH"], OperatingSystem.IsWindows() ? command + ".exe" : command);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\n");

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private string SetUpEverything()
    {
        var cursor = McpClientCatalog.Find("cursor")!.Configuration!.PathOn(McpClientMachine.From(name => _harness.Environment.GetValueOrDefault(name), McpClientMachine.CurrentPlatform))!;
        Directory.CreateDirectory(Path.GetDirectoryName(cursor)!);
        File.WriteAllText(cursor, _holdingKeypaste);
        File.WriteAllText(_harness.VaultPath, "a vault");
        Assert.Equal(HostOutcome.On, _hosts.TurnOn(HostBrowser.Chrome).Outcome);
        _link.State = CliLinkState.ThisCopy;
        _login.Entry = LoginEntry.Keypaste;
        Assert.True(_links.KeepCurrent());
        return cursor;
    }

    // A package's way, whose helper every system can be asked for; nothing runs it.
    private RecordedHelper Removes(int exitCode, bool everyone = false)
    {
        var helper = new RecordedHelper(exitCode, Home);
        var nowhere = Path.Combine(_harness.Directory, "nowhere");
        _harness.AppRemoval = AppRemoval.Find(
            new InstallRoute(InstalledBy.Apt, null, null),
            new RemovalPlace(KeypasteProgram.Cli, Path.Combine(nowhere, "keypaste"), nowhere, null, string.Empty, _ => true, _ => false, () => null, () => everyone));
        _harness.Runner = helper;
        _harness.Prompt.Interactive = true;
        _harness.Prompt.Enqueue("y");
        return helper;
    }

    /// <summary>Records what would remove keypaste and answers with one exit code; every other program is missing.</summary>
    private sealed class RecordedHelper(int exitCode, string home) : IProcessRunner
    {
        internal List<string[]> Runs { get; } = [];

        internal bool MarkedBefore { get; private set; }

        /// <summary>Whether the system has no shell to start it with.</summary>
        internal bool Missing { get; set; }

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            if (fileName != "/bin/sh" || Missing)
            {
                return new ProcessResult(ToolFound: false, ExitCode: -1, string.Empty, string.Empty);
            }

            Runs.Add([fileName, .. arguments]);
            MarkedBefore = UninstalledMark.IsLeft(home);
            return new ProcessResult(ToolFound: true, exitCode, string.Empty, string.Empty);
        }
    }

    /// <summary>The app beside the command, answering every question about one kind of key with one exit code, and recording each action.</summary>
    private sealed class KeyHoldingApp(string flag, int exitCode, string said = "") : IProcessRunner
    {
        internal List<string> Actions { get; } = [];

        public ProcessResult Run(string fileName, IReadOnlyList<string> arguments, string? stdin, Encoding stdinEncoding, TimeSpan timeout)
        {
            Assert.Equal(flag, arguments[0]);
            Actions.Add(arguments[1]);
            return new ProcessResult(ToolFound: true, exitCode, string.Empty, said);
        }
    }

    /// <summary>A link that answers as the test decided and counts its removals, so nothing is unlinked on the machine running the tests.</summary>
    private sealed class RecordingLink(string linkPath) : ICliLink
    {
        public string LinkPath => linkPath;

        public string BackupPath => linkPath + ".keypaste-backup";

        internal CliLinkState State { get; set; } = CliLinkState.Absent;

        internal CliLinkResult? Answer { get; set; }

        internal bool BackupExists { get; set; }

        internal int Unlinks { get; private set; }

        public CliLinkStatus Read() => new(State, LinkPath, LinkedTo: null, BackupPath, BackupExists, DirectoryOnPath: true, Translocated: false);

        public CliLinkResult Link() => throw new InvalidOperationException("uninstall never links");

        public CliLinkResult Replace() => throw new InvalidOperationException("uninstall never replaces");

        public CliLinkResult Unlink()
        {
            Unlinks++;

            if (Answer is { } answer)
            {
                return answer;
            }

            State = CliLinkState.Absent;
            return new CliLinkResult(CliLinkOutcome.Removed);
        }

        public bool KeepCurrent() => false;
    }

    /// <summary>A login entry that only records what it was asked.</summary>
    private sealed class RecordingLogin : ILoginItem
    {
        internal int Disables { get; private set; }

        public bool IsEnabled => false;

        public LoginEntry Entry { get; set; }

        public string Place => "~/Library/LaunchAgents/com.keypaste.app.plist";

        public bool Enable() => throw new InvalidOperationException("uninstall never turns Open at login on");

        public bool Disable()
        {
            Disables++;
            Entry = LoginEntry.None;
            return true;
        }
    }
}
