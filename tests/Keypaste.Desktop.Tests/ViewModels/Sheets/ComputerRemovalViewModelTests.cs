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
    private InstallRoute _route = new(InstalledBy.Archive, null, null);

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task Asking_lists_what_will_go_and_cancelling_removes_nothing()
    {
        using var screen = Screen(_link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Confirming, screen.Stage);
        Assert.Equal([$"The keypaste command at {FakeCliLink.Location}", "Open at login"], screen.Listed);
        Assert.Equal($"Your vaults, their backups and {Kept} stay. Then delete the files you unpacked from keypaste's archive.", screen.Kept);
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
        Assert.Equal("keypaste couldn't remove all of it. Remove what's left by hand as keypaste's guide says. Then delete the files you unpacked from keypaste's archive.", screen.Unfinished);
        Assert.Equal([$"The keypaste command at {FakeCliLink.Location}: The administrator dialog was cancelled."], screen.NotRemoved);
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
        Assert.StartsWith("keypaste couldn't check VS Code, so it leaves it. ", Assert.Single(screen.Unchecked), StringComparison.Ordinal);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Unfinished, screen.Stage);
        Assert.Equal(screen.Unchecked, screen.NotRemoved);
        Assert.Equal(["stopped setting up browsers"], _happened);
    }

    [Fact]
    public async Task A_login_entry_the_person_wrote_is_said_as_left_alone()
    {
        _login.Entry = LoginEntry.NotKeypaste;
        using var screen = Screen(_link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal([$"The keypaste command at {FakeCliLink.Location}"], screen.Listed);
        Assert.Equal([$"keypaste leaves Open at login: {_login.Place} is not an entry keypaste wrote."], screen.LeftAlone);
    }

    [Fact]
    public async Task Keypastes_Windows_Hello_key_is_listed_and_deleted_with_the_rest()
    {
        var key = new RecordingHelloKey();
        using var screen = Screen(link: null, key);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(["Open at login", "keypaste's Windows Hello key"], screen.Listed);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal((1, 1), (_login.Disables, key.Deletes));
        Assert.Equal(["stopped setting up browsers", "quit"], _happened);
    }

    [Fact]
    public async Task A_key_keypaste_could_not_check_is_said_as_left_and_the_removal_still_finishes_and_quits_T44()
    {
        using var screen = Screen(link: null, new UncheckedHelloKey());

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(["Open at login"], screen.Listed);
        Assert.Empty(screen.Unchecked);
        Assert.StartsWith("keypaste leaves Windows Hello key: Not checked (Windows Hello did not answer: busy)", Assert.Single(screen.LeftAlone), StringComparison.Ordinal);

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

        Assert.Equal(["keypaste in the applications menu", "keypaste's Touch ID keys"], screen.Listed);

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
    public async Task Each_says_last_how_keypaste_itself_is_removed_the_way_it_was_installed(InstalledBy by, UpdateKind? kind, string? command, string last)
    {
        _route = new InstallRoute(by, kind is { } updates ? new UpdateTarget(updates, Architecture.X64, "/installed") : null, null) { RemoveCommand = command };
        using var screen = Screen(FakeCliLink.At(CliLinkState.ThisCopy, answer: new CliLinkResult(CliLinkOutcome.Cancelled)));
        await screen.AskCommand.ExecuteAsync(null);

        Assert.EndsWith(" " + last, screen.Kept, StringComparison.Ordinal);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.EndsWith(" " + last, screen.Unfinished, StringComparison.Ordinal);
    }

    private McpClientMachine Machine => McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? _home : name is "APPDATA" ? Path.Combine(_home, "AppData", "Roaming") : name is "XDG_CONFIG_HOME" ? Path.Combine(_home, ".config") : null, McpClientMachine.CurrentPlatform);

    private string Kept => Path.Combine(_home, ".keypaste");

    private ComputerRemovalViewModel Screen(ICliLink? link, IWindowsHelloKey? helloKey = null) => new(
        () => new ComputerRemoval(Machine, new NothingRuns()) { TerminalLink = link, Login = _login, WindowsHelloKey = helloKey },
        Kept,
        _route,
        _clock,
        () => _happened.Add("stopped setting up browsers"),
        () => _happened.Add("started setting up browsers"),
        () => _happened.Add("quit"));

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
