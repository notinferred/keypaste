using System.Runtime.InteropServices;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Removal;
using Keypaste.Desktop.ViewModels.Sheets;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Sheets;

/// <summary>
/// Remove keypaste from this computer… lists what keypaste added, removes it only on the person's word, stops the app setting
/// browsers up again first, and quits, or says what it could not remove or check and starts that check again if the person
/// stays; under a temporary home, with a link and login entry that only record what they were asked.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ComputerRemovalViewModelTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-removal-screen-").FullName;
    private readonly FakeCliLink _link = FakeCliLink.At(CliLinkState.ThisCopy);
    private readonly RecordingLoginItem _login = new();
    private readonly List<string> _happened = [];
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero));
    private static readonly string _trash = OperatingSystem.IsWindows() ? "Move to Recycle Bin" : "Move to Trash";
    private static readonly RemovalRow[] _folderStays = [new("Settings and agent rules", "Stays"), new("Activity log", "Stays")];

    private readonly RecordedRemoval _launcher = new();
    private InstallRoute _route = new(InstalledBy.Archive, null, null);

    public ComputerRemovalViewModelTests()
    {
        Directory.CreateDirectory(Kept);
        File.WriteAllText(Path.Combine(Kept, KeypasteHome.SettingsFileName), string.Empty);
        File.WriteAllText(Path.Combine(Kept, KeypasteHome.AuditFileName), string.Empty);
    }

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task Asking_lists_what_will_go_and_cancelling_removes_nothing()
    {
        using var screen = Screen(_link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Confirming, screen.Stage);
        Assert.Equal([new RemovalRow("The app", "You delete the files you unpacked"), new RemovalRow("The keypaste command and Open at login", "Removed"), .. _folderStays], screen.Rows);
        Assert.Equal("Remove keypaste from this computer?", screen.Title);
        Assert.Equal("Your vaults and their backups stay where they are.", screen.VaultsStay);
        Assert.False(screen.AskCommand.CanExecute(null));

        screen.CancelCommand.Execute(null);

        Assert.Equal(RemovalStage.Idle, screen.Stage);
        Assert.Equal((0, 0), (_link.Unlinks, _login.Disables));
        Assert.Empty(_happened);
    }

    [Fact]
    public async Task A_registration_already_under_way_is_in_the_plan_before_the_person_agrees()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _login.Entry = LoginEntry.None;
        using var screen = Screen(null, loginReady: ready.Task);
        var looking = screen.AskCommand.ExecuteAsync(null);

        Assert.True(screen.IsLooking);
        _login.Entry = LoginEntry.Keypaste;
        ready.SetResult();
        await looking;

        Assert.Contains(screen.Rows, row => row.Text == "Open at login");
        await screen.RemoveCommand.ExecuteAsync(null);
        Assert.Equal(1, _login.Disables);
    }

    [Fact]
    public async Task Removing_stops_the_browser_check_first_then_removes_everything_and_quits()
    {
        using var screen = Screen(_link);
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(["stopped setting up browsers", "signed out and quit"], _happened);
        Assert.Equal((1, 1), (_link.Unlinks, _login.Disables));
        Assert.True(UninstalledMark.IsLeft(Kept), "a finished removal left no mark, so a request could start keypaste again");
        Assert.Equal("2026-03-04T05:06:07.0000000+00:00", File.ReadAllText(Path.Combine(Kept, KeypasteHome.UninstalledFileName)));
    }

    [Fact]
    public async Task What_could_not_be_removed_is_said_and_keypaste_quits_only_when_asked()
    {
        var refusing = FakeCliLink.At(CliLinkState.ThisCopy, answer: new CliLinkResult(CliLinkOutcome.Cancelled));
        using var screen = Screen(refusing);
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Unfinished, screen.Stage);
        Assert.Equal("keypaste couldn't remove all of it", screen.Title);
        Assert.Equal(
            [new RemovalRow($"The keypaste command at {FakeCliLink.Location}", "Still there", Typed: "keypaste", Reason: "The administrator dialog was cancelled."), new RemovalRow("The app", "You delete the files you unpacked"), .. _folderStays],
            screen.NotRemoved);
        Assert.Equal(1, _login.Disables);
        Assert.Equal(["stopped setting up browsers"], _happened);
        Assert.False(UninstalledMark.IsLeft(Kept), "an unfinished removal left the mark");

        screen.QuitCommand.Execute(null);
        Assert.Equal(["stopped setting up browsers", "quit"], _happened);
    }

    [Fact]
    public async Task Staying_after_an_unfinished_removal_starts_the_browser_check_again()
    {
        using var screen = Screen(FakeCliLink.At(CliLinkState.ThisCopy, answer: new CliLinkResult(CliLinkOutcome.Cancelled)));
        await screen.AskCommand.ExecuteAsync(null);
        await screen.RemoveCommand.ExecuteAsync(null);

        screen.CloseCommand.Execute(null);

        Assert.Equal((RemovalStage.Idle, false), (screen.Stage, screen.IsOpen));
        Assert.Equal(["stopped setting up browsers", "started setting up browsers"], _happened);

        // Settings or the unlock screen going away later starts nothing twice.
        screen.Dispose();
        Assert.Equal(["stopped setting up browsers", "started setting up browsers"], _happened);
    }

    /// <summary>Opening starts no AI tool; one that doesn't start is named with its file once the person removes, and the app goes all the same as they quit, keeping what they unticked.</summary>
    [Fact]
    public async Task An_AI_tool_that_does_not_start_is_named_with_its_file_and_the_app_still_goes()
    {
        var tools = new Agents.FakeTools(_home).ClaudeCode(connected: true);
        tools.Runner.DoesNotStart = "claude";
        using var screen = Whole(link: null, tools: tools);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Contains(new RemovalRow("Claude Code", "Disconnected"), screen.Rows);
        Assert.Empty(tools.Runner.Calls);
        screen.Rows[^2].Choice!.Goes = false;

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal((RemovalStage.ToolsLeft, true, false), (screen.Stage, screen.IsUnfinished, screen.CanStay));
        Assert.Equal([ClaudeLeft(tools, "Claude Code could not be started."), new RemovalRow("The app", "Removed once you quit")], screen.NotRemoved);
        Assert.Equal(["claude mcp remove --scope user keypaste"], tools.Runner.Calls);
        Assert.Equal(["stopped setting up browsers"], _happened);
        Assert.False(screen.CloseCommand.CanExecute(null));

        // A second quit, such as ⌘Q while the first signs out, starts no second removal.
        screen.QuitCommand.Execute(null);
        Assert.False(screen.FinishesAtQuit);

        Assert.Equal(["stopped setting up browsers", "quit to be removed"], _happened);
        Assert.True(UninstalledMark.IsLeft(Kept), "without the mark the removal would find keypaste opened again");
        Assert.DoesNotContain(KeypasteHome.SettingsFileName, screen.Taken(HomeContents.Read(Kept)).Entries.Select(entry => entry.Path));
    }

    /// <summary>A tool whose command is gone is said to stay before the person agrees, and where they remove the app themselves, the sign-in ends and keypaste quits.</summary>
    [Fact]
    public async Task An_AI_tool_whose_command_is_gone_is_said_to_stay_before_and_after()
    {
        var tools = new Agents.FakeTools(_home).ClaudeCode(connected: true);
        File.Delete(Path.Combine(tools.Bin, OperatingSystem.IsWindows() ? "claude.exe" : "claude"));
        _login.Entry = LoginEntry.None;
        using var screen = Screen(link: null, tools: tools);
        var left = ClaudeLeft(tools, "Its command, claude, was not found.");

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Confirming, screen.Stage);
        Assert.Equal([new RemovalRow("The app", "You delete the files you unpacked"), left, .. _folderStays], screen.Rows);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.ToolsLeft, screen.Stage);
        Assert.Equal([left, new RemovalRow("The app", "You delete the files you unpacked"), .. _folderStays], screen.NotRemoved);
        Assert.Empty(tools.Runner.Calls);

        screen.QuitCommand.Execute(null);

        Assert.Equal(["stopped setting up browsers", "signed out and quit"], _happened);
        Assert.True(UninstalledMark.IsLeft(Kept));
    }

    [Fact]
    public async Task An_AI_tool_left_is_named_beside_what_keeps_the_removal_unfinished()
    {
        var tools = new Agents.FakeTools(_home).ClaudeCode(connected: true);
        tools.Runner.DoesNotStart = "claude";
        using var screen = Whole(FakeCliLink.At(CliLinkState.ThisCopy, answer: new CliLinkResult(CliLinkOutcome.Cancelled)), tools: tools);
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal((RemovalStage.Unfinished, true), (screen.Stage, screen.CanStay));
        Assert.Equal(ClaudeLeft(tools, "Claude Code could not be started."), screen.NotRemoved[0]);
        Assert.Contains(new RemovalRow("The app", "Stays until the rest is removed"), screen.NotRemoved);
        Assert.False(UninstalledMark.IsLeft(Kept));
    }

    [Fact]
    public async Task Browser_fill_it_could_not_check_leaves_the_removal_unfinished()
    {
        using var screen = Screen(_link, browsersUnreadable: "no home folder");
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Unfinished, screen.Stage);
        Assert.Equal(["keypaste couldn't check browser fill, so it leaves it. No home folder."], screen.NotChecked.Select(line => line.Text));
        Assert.Equal(["stopped setting up browsers"], _happened);
    }

    [Fact]
    public async Task Leaving_an_unfinished_removal_unread_starts_the_browser_check_again()
    {
        using var screen = Screen(FakeCliLink.At(CliLinkState.ThisCopy, answer: new CliLinkResult(CliLinkOutcome.Cancelled)));
        await screen.AskCommand.ExecuteAsync(null);
        await screen.RemoveCommand.ExecuteAsync(null);

        screen.Dispose();

        Assert.Equal(["stopped setting up browsers", "started setting up browsers"], _happened);
    }

    [Fact]
    public async Task An_AI_tool_it_could_not_check_is_named_with_its_file_and_holds_nothing_back()
    {
        var vsCode = McpClientCatalog.Find("vscode")!.Configuration!.PathOn(Machine)!;
        Directory.CreateDirectory(Path.GetDirectoryName(vsCode)!);
        File.WriteAllText(vsCode, "{ not json");
        using var screen = Screen(_link);
        await screen.AskCommand.ExecuteAsync(null);
        var left = screen.Lines[^1];
        Assert.StartsWith($"keypaste couldn't check VS Code, so it leaves it. {HomeFolder.Shorten(vsCode)} ", left.Text, StringComparison.Ordinal);
        Assert.EndsWith(" If keypaste is there, delete \"keypaste\" under \"servers\" in that file.", left.Text, StringComparison.Ordinal);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.ToolsLeft, screen.Stage);
        Assert.Equal([left], screen.NotChecked);

        screen.QuitCommand.Execute(null);

        Assert.Equal(["stopped setting up browsers", "signed out and quit"], _happened);
    }

    [Fact]
    public async Task A_login_entry_the_person_wrote_is_said_as_left_alone()
    {
        _login.Entry = LoginEntry.NotKeypaste;
        using var screen = Screen(_link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal("The keypaste command", screen.Rows[1].Text);
        Assert.Equal($"keypaste leaves Open at login: {_login.Place} is not an entry keypaste wrote.", screen.Lines[^1].Text);
    }

    [Fact]
    public async Task Keypastes_Windows_Hello_key_is_listed_and_deleted_with_the_rest()
    {
        var key = new RecordingHelloKey();
        using var screen = Screen(link: null, key);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal("Open at login and keypaste's Windows Hello key", screen.Rows[1].Text);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal((1, 1), (_login.Disables, key.Deletes));
        Assert.Equal(["stopped setting up browsers", "signed out and quit"], _happened);
    }

    [Fact]
    public async Task A_key_keypaste_could_not_check_is_said_as_left_and_the_removal_still_finishes_and_quits_T44()
    {
        using var screen = Screen(link: null, new UncheckedHelloKey());

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal("Open at login", screen.Rows[1].Text);
        Assert.StartsWith("keypaste leaves Windows Hello key: Not checked (Windows Hello did not answer: busy)", screen.Lines[^1].Text, StringComparison.Ordinal);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(["stopped setting up browsers", "signed out and quit"], _happened);
        Assert.True(UninstalledMark.IsLeft(Kept), "a key keypaste couldn't check left the removal unfinished");
    }

    [Fact]
    public async Task A_bare_AppImages_menu_entry_and_Touch_ID_keys_are_listed_in_the_persons_words_and_removed()
    {
        var mount = Path.Combine(_home, "mount");
        foreach (var icon in new[] { Path.Combine("scalable", "apps", "com.keypaste.app.svg"), Path.Combine("256x256", "apps", "com.keypaste.app.png") })
        {
            var carried = Path.Combine(mount, "usr", "share", "icons", "hicolor", icon);
            Directory.CreateDirectory(Path.GetDirectoryName(carried)!);
            File.WriteAllText(carried, "icon");
        }

        Assert.True(new XdgMenuEntry(Path.Combine(_home, "data"), "/home/sam/keypaste.AppImage", mount).KeepCurrent());
        var menu = new XdgMenuEntry(Path.Combine(_home, "data"));
        var keys = new HeldTouchIdKeys();
        _login.Entry = LoginEntry.None;
        using var screen = new ComputerRemovalViewModel(
            () => new ComputerRemoval(Machine, new NothingRuns()) { Login = _login, MenuEntry = menu, TouchIdKeys = keys },
            Kept,
            _route,
            _clock,
            () => _happened.Add("stopped setting up browsers"),
            () => _happened.Add("started setting up browsers"),
            () => _happened.Add("quit"))
        {
            QuitThenRemove = _ => _happened.Add("signed out and quit"),
        };

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal("keypaste in the applications menu and keypaste's Touch ID keys", screen.Rows[1].Text);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.False(File.Exists(menu.EntryPath));
        Assert.Equal(1, keys.Deletes);
        Assert.Equal(["stopped setting up browsers", "signed out and quit"], _happened);
    }

    [Fact]
    public async Task With_nothing_added_it_says_so_and_offers_no_removal()
    {
        _login.Entry = LoginEntry.None;
        using var screen = Screen(link: null);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Idle, screen.Stage);
        Assert.Equal("keypaste added nothing here that needs removing. Quit keypaste. Then delete the files you unpacked from keypaste's archive.", screen.Status);
        Assert.False(screen.RemoveCommand.CanExecute(null));
        Assert.True(screen.IsOpen);
        Assert.Empty(_happened);

        screen.CloseCommand.Execute(null);
        Assert.False(screen.IsOpen);
    }

    [Theory]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, "brew uninstall --cask keypaste", "Then remove keypaste itself by running: brew uninstall --cask keypaste")]
    [InlineData(InstalledBy.Apt, null, "sudo apt purge keypaste", "Then remove keypaste itself by running: sudo apt purge keypaste")]
    [InlineData(InstalledBy.App, UpdateKind.WindowsInstaller, null, "Then remove keypaste in Settings › Apps.")]
    [InlineData(InstalledBy.App, UpdateKind.MacBundle, null, "Then drag keypaste from Applications to the Trash.")]
    [InlineData(InstalledBy.App, UpdateKind.LinuxAppImage, null, "Then delete the keypaste AppImage.")]
    [InlineData(InstalledBy.Unknown, null, null, "Then delete the app.")]
    public async Task With_nothing_added_it_says_last_how_keypaste_itself_is_removed_the_way_it_was_installed(InstalledBy by, UpdateKind? kind, string? command, string last)
    {
        _route = new InstallRoute(by, kind is { } updates ? new UpdateTarget(updates, Architecture.X64, "/installed") : null, null) { RemoveCommand = command };
        _login.Entry = LoginEntry.None;
        using var screen = Screen(link: null);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.EndsWith(" " + last, screen.Status, StringComparison.Ordinal);
    }

    /// <summary>However many there are, the AI tools and browsers are one row, each by its name, and the app and its command another.</summary>
    [Fact]
    public async Task The_AI_tools_share_one_row_and_what_is_keypastes_own_goes_with_the_app()
    {
        foreach (var (tool, servers) in new[] { ("cursor", "mcpServers"), ("vscode", "servers") })
        {
            var file = McpClientCatalog.Find(tool)!.Configuration!.PathOn(Machine)!;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"{{\"{servers}\": {{\"keypaste\": {{\"command\": \"k\"}}}}}}");
        }

        using var screen = Whole(_link, new RecordingHelloKey());

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal([("The app and its command", "Removed"), ("VS Code and Cursor", "Disconnected"), ("Settings and agent rules", _trash), ("Activity log", _trash)], screen.Rows.Select(row => (row.Text, row.Value)));

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal((1, 1), (_link.Unlinks, _login.Disables));
    }

    [Fact]
    public async Task One_vault_is_said_as_one()
    {
        using var screen = Screen(_link, vaults: [Path.Combine(_home, "Personal.kdbx")]);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal("Your vault and its backups stay where they are.", screen.VaultsStay);
    }

    /// <summary>Both parts of keypaste's folder are ticked at first; an unticked one is left out of what the removal is given, and nothing else is.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Each_tick_decides_whether_its_part_of_the_folder_goes(bool settingsGo, bool logGoes)
    {
        using var screen = Whole(_link);
        await screen.AskCommand.ExecuteAsync(null);
        var (settings, log) = (screen.Rows[^2].Choice!, screen.Rows[^1].Choice!);
        Assert.Equal((true, true), (settings.Goes, log.Goes));
        Assert.Equal(($"Settings and agent rules: {_trash}", $"Activity log: {_trash}"), (settings.Name, log.Name));

        (settings.Goes, log.Goes) = (settingsGo, logGoes);
        await screen.RemoveCommand.ExecuteAsync(null);

        var taken = screen.Taken(HomeContents.Read(Kept)).Entries.Select(entry => entry.Path).ToList();
        Assert.Equal((settingsGo, logGoes), (taken.Contains(KeypasteHome.SettingsFileName), taken.Contains(KeypasteHome.AuditFileName)));
        Assert.Contains(KeypasteHome.AccountFileName, taken);
        Assert.Equal("quit to be removed", _happened[^1]);
    }

    [Fact]
    public async Task A_part_that_is_not_there_has_no_row()
    {
        File.Delete(Path.Combine(Kept, KeypasteHome.AuditFileName));
        using var screen = Whole(_link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(["The app and its command", "Settings and agent rules"], screen.Rows.Select(row => row.Text));
    }

    [Fact]
    public async Task The_sign_in_is_left_to_the_quit_that_starts_the_apps_own_removal()
    {
        using var screen = Whole(_link);
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(["stopped setting up browsers", "quit to be removed"], _happened);
        Assert.True(UninstalledMark.IsLeft(Kept), "without the mark the removal would find keypaste opened again");
    }

    [Fact]
    public async Task Staying_when_quitting_asks_about_something_else_puts_the_removal_away_and_lets_requests_start_keypaste()
    {
        using var screen = Whole(_link, stays: true);
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal((RemovalStage.Idle, false), (screen.Stage, screen.IsOpen));
        Assert.False(UninstalledMark.IsLeft(Kept));
        Assert.Equal("started setting up browsers", _happened[^1]);
    }

    [Fact]
    public async Task With_nothing_added_the_app_and_its_folder_can_still_be_removed()
    {
        _login.Entry = LoginEntry.None;
        using var screen = Whole(link: null);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Confirming, screen.Stage);
        Assert.Equal(["The app", "Settings and agent rules", "Activity log"], screen.Rows.Select(row => row.Text));
    }

    [Fact]
    public async Task What_could_not_be_removed_keeps_the_app_and_its_folder_and_says_so()
    {
        using var screen = Whole(FakeCliLink.At(CliLinkState.ThisCopy, answer: new CliLinkResult(CliLinkOutcome.Cancelled)));
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal([new RemovalRow("The app", "Stays until the rest is removed"), .. _folderStays], screen.NotRemoved.Skip(1));
        Assert.Equal(["stopped setting up browsers"], _happened);
        Assert.False(UninstalledMark.IsLeft(Kept));
    }

    /// <summary>The app started again after its removal failed: what is left, the step that finishes it, and browsers set up again only once the person stays.</summary>
    [Fact]
    public void An_app_that_could_not_be_removed_says_what_is_left_and_how_to_finish()
    {
        _route = new InstallRoute(InstalledBy.Apt, null, null) { RemoveCommand = "sudo apt purge keypaste" };
        using var screen = Whole(_link);

        screen.ShowAppStayed();

        Assert.Equal(RemovalStage.Unfinished, screen.Stage);
        Assert.Equal([new RemovalRow("The app", "You run sudo apt purge keypaste", Typed: "sudo apt purge keypaste"), .. _folderStays], screen.NotRemoved);

        screen.CloseCommand.Execute(null);

        Assert.Equal(["started setting up browsers"], _happened);
    }

    [Fact]
    public async Task What_keypaste_did_not_put_in_its_folder_and_the_AI_tools_first_settings_are_named_as_staying()
    {
        var cursor = McpClientCatalog.Find("cursor")!.Configuration!.PathOn(Machine)!;
        Directory.CreateDirectory(Path.GetDirectoryName(cursor)!);
        File.WriteAllText(cursor + ".keypaste-backup", "{}");
        File.WriteAllText(Path.Combine(Kept, "Work.kdbx"), "vault");
        using var screen = Whole(link: null);

        await screen.AskCommand.ExecuteAsync(null);

        var folder = HomeFolder.Shorten(Kept);
        Assert.Equal([$"keypaste didn't put Work.kdbx in {folder}, so it stays.", "The original settings of Cursor stay, copied before keypaste's first change."], screen.Lines.Select(line => line.Text));
        Assert.EndsWith("mcp.json.keypaste-backup", screen.Lines[1].Rest, StringComparison.Ordinal);

        for (var extra = 0; extra < 3; extra++)
        {
            File.WriteAllText(Path.Combine(Kept, $"note{extra}.txt"), string.Empty);
        }

        using var many = Whole(link: null);
        await many.AskCommand.ExecuteAsync(null);
        Assert.Equal($"keypaste didn't put 4 files in {folder}, so they stay.", many.Lines[0].Text);
        Assert.Contains("Work.kdbx", many.Lines[0].Rest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_that_stays_whole_offers_no_tick_and_says_why()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a link needs a right most Windows accounts lack");
        var elsewhere = Path.Combine(_home, "elsewhere");
        Directory.Move(Kept, elsewhere);
        Directory.CreateSymbolicLink(Kept, elsewhere);
        using var screen = Whole(link: null);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(_folderStays, screen.Rows.Skip(1));
        Assert.Equal([$"{HomeFolder.Shorten(Kept)} stays: it is a link to another folder."], screen.Lines.Select(line => line.Text));
    }

    [Theory]
    [InlineData(true, "Your computer asks for an administrator's password.")]
    [InlineData(false, null)]
    public async Task A_package_says_who_must_allow_it_and_that_everyone_loses_keypaste(bool package, string? asks)
    {
        using var screen = Whole(link: null, app: _launcher.App(package, everyone: package));

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(package ? [asks!, "This removes keypaste for everyone who uses this computer."] : [], screen.Lines.Select(line => line.Text));
        Assert.Equal(package ? "The app and its command" : "The app", screen.Rows[0].Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_password_is_promised_only_where_removing_the_command_asks_for_one(bool asks)
    {
        var link = new FakeCliLink(FakeCliLink.At(CliLinkState.ThisCopy).Status) { RemovalAsksForAdministrator = asks };
        using var screen = Whole(link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(asks ? ["macOS asks for an administrator's password."] : [], screen.Lines.Select(line => line.Text));
    }

    [Fact]
    public async Task With_offline_mode_on_the_list_says_the_sign_in_is_not_ended_on_the_server()
    {
        using var screen = Whole(link: null, signInStays: true);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal("Offline mode is on, so your sign-in goes from this computer but isn't ended on the server.", Assert.Single(screen.Lines).Text);
    }

    private static RemovalRow ClaudeLeft(Agents.FakeTools tools, string reason) => new(
        "Claude Code",
        "Still connected",
        Reason: $"{reason} Delete \"keypaste\" under \"mcpServers\" in {HomeFolder.Shorten(Path.Combine(tools.Home, ".claude.json"))}.");

    private ComputerRemovalViewModel Whole(ICliLink? link, IWindowsHelloKey? helloKey = null, bool stays = false, AppRemoval? app = null, Agents.FakeTools? tools = null, bool signInStays = false) => new(
        () => new ComputerRemoval(tools?.Machine ?? Machine, tools is null ? new NothingRuns() : tools.Runner) { TerminalLink = link, Login = _login, WindowsHelloKey = helloKey },
        Kept,
        _route,
        _clock,
        () => _happened.Add("stopped setting up browsers"),
        () => _happened.Add("started setting up browsers"),
        () => _happened.Add("quit"))
    {
        SignInStaysOnServer = () => signInStays,
        App = app ?? _launcher.App(),
        QuitThenRemove = stayed =>
        {
            _happened.Add("quit to be removed");

            if (stays)
            {
                stayed();
            }
        },
    };

    private McpClientMachine Machine => McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? _home : name is "APPDATA" ? Path.Combine(_home, "AppData", "Roaming") : name is "XDG_CONFIG_HOME" ? Path.Combine(_home, ".config") : null, McpClientMachine.CurrentPlatform);

    private string Kept => Path.Combine(_home, ".keypaste");

    private ComputerRemovalViewModel Screen(ICliLink? link, IWindowsHelloKey? helloKey = null, IReadOnlyList<string>? vaults = null, Agents.FakeTools? tools = null, string? browsersUnreadable = null, Task? loginReady = null) => new(
        () => new ComputerRemoval(tools?.Machine ?? Machine, tools is null ? new NothingRuns() : tools.Runner) { TerminalLink = link, Login = _login, WindowsHelloKey = helloKey, BrowsersUnreadable = browsersUnreadable },
        Kept,
        _route,
        _clock,
        () => _happened.Add("stopped setting up browsers"),
        () => _happened.Add("started setting up browsers"),
        () => _happened.Add("quit"),
        vaults)
    {
        LoginReady = loginReady ?? Task.CompletedTask,
        QuitThenRemove = _ => _happened.Add("signed out and quit"),
    };

    /// <summary>A Windows Hello key Windows never answers for, which is never to be deleted.</summary>
    private sealed class UncheckedHelloKey : IWindowsHelloKey
    {
        public WindowsHelloKeyReading Read() => new(WindowsHelloKeyPresence.Unknown, "Windows Hello did not answer: busy");

        public string? Delete() => throw new InvalidOperationException("a key keypaste couldn't check was deleted");
    }

    /// <summary>Touch ID keys that are there until deleted, so no test reaches the keychain.</summary>
    private sealed class HeldTouchIdKeys : ITouchIdKeys
    {
        internal int Deletes { get; private set; }

        public bool Any(out string? reason)
        {
            reason = null;
            return Deletes == 0;
        }

        public string? DeleteAll()
        {
            Deletes++;
            return null;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
