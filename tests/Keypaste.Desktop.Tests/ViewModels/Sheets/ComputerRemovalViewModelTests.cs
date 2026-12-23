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
    private static readonly RemovalRow _folder = new("folder", "Your settings, agent rules and activity log");

    private readonly RecordedRemoval _launcher = new();
    private InstallRoute _route = new(InstalledBy.Archive, null, null);

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task Asking_lists_what_will_go_and_cancelling_removes_nothing()
    {
        using var screen = Screen(_link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Confirming, screen.Stage);
        Assert.Equal([new RemovalRow("terminal", "The keypaste command", FakeCliLink.Location, Typed: "keypaste"), new RemovalRow("play", "Open at login")], screen.Removed);
        Assert.Equal("Remove keypaste from this computer?", screen.Title);
        Assert.Equal("Your vault files stay.", screen.VaultsStay);
        Assert.Equal([new RemovalRow("file", "Your vaults and their backups"), _folder with { Place = HomeFolder.Shorten(Kept) }], screen.Stays);
        Assert.Equal("Then delete the files you unpacked from keypaste's archive.", screen.Finish);
        Assert.False(screen.AskCommand.CanExecute(null));

        screen.CancelCommand.Execute(null);

        Assert.Equal(RemovalStage.Idle, screen.Stage);
        Assert.Equal((0, 0), (_link.Unlinks, _login.Disables));
        Assert.Empty(_happened);
    }

    [Fact]
    public async Task Removing_stops_the_browser_check_first_then_removes_everything_and_quits()
    {
        using var screen = Screen(_link);
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(["stopped setting up browsers", "quit"], _happened);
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
        Assert.Equal([new RemovalRow("terminal", $"The keypaste command at {FakeCliLink.Location}", Reason: "The administrator dialog was cancelled.", Typed: "keypaste")], screen.NotRemoved);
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
    public async Task Something_it_could_not_check_leaves_the_removal_unfinished_even_when_the_rest_is_gone()
    {
        var vsCode = McpClientCatalog.Find("vscode")!.Configuration!.PathOn(Machine)!;
        Directory.CreateDirectory(Path.GetDirectoryName(vsCode)!);
        File.WriteAllText(vsCode, "{ not json");
        using var screen = Screen(_link);
        await screen.AskCommand.ExecuteAsync(null);
        var left = screen.Stays[^1];
        Assert.StartsWith("keypaste couldn't check VS Code, so it leaves it. ", left.Text, StringComparison.Ordinal);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Unfinished, screen.Stage);
        Assert.Equal([left], screen.NotRemoved);
        Assert.Equal(["stopped setting up browsers"], _happened);
    }

    [Fact]
    public async Task A_login_entry_the_person_wrote_is_said_as_left_alone()
    {
        _login.Entry = LoginEntry.NotKeypaste;
        using var screen = Screen(_link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(["The keypaste command"], screen.Removed.Select(row => row.Text));
        Assert.Equal($"keypaste leaves Open at login: {_login.Place} is not an entry keypaste wrote.", screen.Stays[^1].Text);
    }

    [Fact]
    public async Task Keypastes_Windows_Hello_key_is_listed_and_deleted_with_the_rest()
    {
        var key = new RecordingHelloKey();
        using var screen = Screen(link: null, key);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(["Open at login", "keypaste's Windows Hello key"], screen.Removed.Select(row => row.Text));

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal((1, 1), (_login.Disables, key.Deletes));
        Assert.Equal(["stopped setting up browsers", "quit"], _happened);
    }

    [Fact]
    public async Task A_key_keypaste_could_not_check_is_said_as_left_and_the_removal_still_finishes_and_quits_T44()
    {
        using var screen = Screen(link: null, new UncheckedHelloKey());

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(["Open at login"], screen.Removed.Select(row => row.Text));
        Assert.StartsWith("keypaste leaves Windows Hello key: Not checked (Windows Hello did not answer: busy)", screen.Stays[^1].Text, StringComparison.Ordinal);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(["stopped setting up browsers", "quit"], _happened);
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
            () => _happened.Add("quit"));

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(["keypaste in the applications menu", "keypaste's Touch ID keys"], screen.Removed.Select(row => row.Text));

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.False(File.Exists(menu.EntryPath));
        Assert.Equal(1, keys.Deletes);
        Assert.Equal(["stopped setting up browsers", "quit"], _happened);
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

    /// <summary>144: the AI tools are one line and the browsers one, three lines show and the rest are counted, each still named to a pointer and a screen reader.</summary>
    [Fact]
    public async Task Past_three_lines_the_rest_are_counted_and_still_named()
    {
        foreach (var (tool, servers) in new[] { ("cursor", "mcpServers"), ("vscode", "servers") })
        {
            var file = McpClientCatalog.Find(tool)!.Configuration!.PathOn(Machine)!;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"{{\"{servers}\": {{\"keypaste\": {{\"command\": \"k\"}}}}}}");
        }

        using var screen = Screen(_link, new RecordingHelloKey());

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(["plug", "terminal", "play", "ellipsis"], screen.Removed.Select(row => row.Icon));
        Assert.StartsWith("keypaste in ", screen.Removed[0].Text, StringComparison.Ordinal);
        Assert.Contains(" and ", screen.Removed[0].Text, StringComparison.Ordinal);
        Assert.Equal(("and 1 more", "keypaste's Windows Hello key"), (screen.Removed[3].Text, screen.Removed[3].Rest));

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal((1, 1), (_link.Unlinks, _login.Disables));
    }

    /// <summary>144: one vault is named with its path, and the account only where this computer is signed in to one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_stays_names_the_one_vault_and_the_account(bool signedIn)
    {
        var vault = Path.Combine(_home, "Personal.kdbx");
        using var screen = Screen(_link, vaults: [vault], signedIn: signedIn);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal("Your vault file stays.", screen.VaultsStay);
        RemovalRow[] stays = [new("file", "Personal and its backups", HomeFolder.Shorten(vault)), new("user", "Your keypaste account"), _folder with { Place = HomeFolder.Shorten(Kept) }];
        Assert.Equal(signedIn ? stays : [stays[0], stays[2]], screen.Stays);
    }

    /// <summary>Where keypaste can remove the app, its folder goes on a line of its own, never counted with the rest, and nothing is left to do by hand.</summary>
    [Fact]
    public async Task The_settings_rules_and_activity_log_are_named_on_their_own_line_whatever_else_goes()
    {
        var cursor = McpClientCatalog.Find("cursor")!.Configuration!.PathOn(Machine)!;
        Directory.CreateDirectory(Path.GetDirectoryName(cursor)!);
        File.WriteAllText(cursor, """{"mcpServers": {"keypaste": {"command": "k"}}}""");
        using var screen = Whole(_link, new RecordingHelloKey());

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(["plug", "terminal", "play", "folder", "ellipsis"], screen.Removed.Select(row => row.Icon));
        Assert.Equal(_folder with { Place = HomeFolder.Shorten(Kept) }, screen.Removed[3]);
        Assert.Equal("keypaste's Windows Hello key", screen.Removed[4].Rest);
        Assert.Equal(["Your vaults and their backups"], screen.Stays.Select(row => row.Text));
        Assert.Null(screen.Finish);
    }

    [Fact]
    public async Task The_sign_in_is_ended_before_the_app_quits_into_its_own_removal()
    {
        using var screen = Whole(_link);
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(["stopped setting up browsers", "signed out", "quit to be removed"], _happened);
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
        Assert.Equal(["folder"], screen.Removed.Select(row => row.Icon));
    }

    [Fact]
    public async Task What_could_not_be_removed_keeps_the_app_and_its_folder_and_says_so()
    {
        using var screen = Whole(FakeCliLink.At(CliLinkState.ThisCopy, answer: new CliLinkResult(CliLinkOutcome.Cancelled)));
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(["terminal", "app-window", "folder"], screen.NotRemoved.Select(row => row.Icon));
        Assert.Equal("It stays until the rest is removed.", screen.NotRemoved[1].Reason);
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
        Assert.Equal([new RemovalRow("app-window", "The keypaste app", Reason: "It couldn't be removed."), _folder with { Place = HomeFolder.Shorten(Kept) }], screen.NotRemoved);
        Assert.Equal("Then remove keypaste itself by running: sudo apt purge keypaste", screen.Finish);

        screen.CloseCommand.Execute(null);

        Assert.Equal(["started setting up browsers"], _happened);
        Assert.Null(screen.Finish);
    }

    [Fact]
    public async Task What_keypaste_did_not_put_in_its_folder_and_the_AI_tools_first_settings_are_named_as_staying()
    {
        var cursor = McpClientCatalog.Find("cursor")!.Configuration!.PathOn(Machine)!;
        Directory.CreateDirectory(Path.GetDirectoryName(cursor)!);
        File.WriteAllText(cursor + ".keypaste-backup", "{}");
        Directory.CreateDirectory(Kept);
        File.WriteAllText(Path.Combine(Kept, "Work.kdbx"), "vault");
        using var screen = Whole(_link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(
            [
                new RemovalRow("file", "Work.kdbx", HomeFolder.Shorten(Kept), "keypaste didn't put it there."),
                new RemovalRow("file", "The original settings of Cursor", screen.Stays[2].Place, "Copied before keypaste's first change."),
            ],
            screen.Stays.Skip(1));
        Assert.EndsWith("mcp.json.keypaste-backup", screen.Stays[2].Place, StringComparison.Ordinal);

        for (var extra = 0; extra < 3; extra++)
        {
            File.WriteAllText(Path.Combine(Kept, $"note{extra}.txt"), string.Empty);
        }

        using var many = Whole(_link);
        await many.AskCommand.ExecuteAsync(null);
        Assert.Equal(("4 other files", "keypaste didn't put them there."), (many.Stays[1].Text, many.Stays[1].Reason));
        Assert.Contains("Work.kdbx", many.Stays[1].Rest, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "Your computer asks for an administrator's password.")]
    [InlineData(false, null)]
    public async Task A_package_says_who_must_allow_it_and_that_everyone_loses_keypaste(bool package, string? asks)
    {
        using var screen = Whole(link: null, app: _launcher.App(package, everyone: package));

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal((asks, package), (screen.AsksForAdministrator, screen.RemovesForEveryone));
    }

    private ComputerRemovalViewModel Whole(ICliLink? link, IWindowsHelloKey? helloKey = null, bool stays = false, AppRemoval? app = null) => new(
        () => new ComputerRemoval(Machine, new NothingRuns()) { TerminalLink = link, Login = _login, WindowsHelloKey = helloKey },
        Kept,
        _route,
        _clock,
        () => _happened.Add("stopped setting up browsers"),
        () => _happened.Add("started setting up browsers"),
        () => _happened.Add("quit"))
    {
        App = app ?? _launcher.App(),
        SignOut = () =>
        {
            _happened.Add("signed out");
            return Task.CompletedTask;
        },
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

    private ComputerRemovalViewModel Screen(ICliLink? link, IWindowsHelloKey? helloKey = null, IReadOnlyList<string>? vaults = null, bool signedIn = false) => new(
        () => new ComputerRemoval(Machine, new NothingRuns()) { TerminalLink = link, Login = _login, WindowsHelloKey = helloKey },
        Kept,
        _route,
        _clock,
        () => _happened.Add("stopped setting up browsers"),
        () => _happened.Add("started setting up browsers"),
        () => _happened.Add("quit"),
        vaults,
        signedIn);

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
