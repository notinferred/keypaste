using Keypaste.App.ViewModels;
using Keypaste.Core.Clients;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Removal;
using Xunit;

namespace Keypaste.App.Tests.ViewModels;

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

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task Asking_lists_what_will_go_and_cancelling_removes_nothing()
    {
        using var screen = Screen(_link);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Confirming, screen.Stage);
        Assert.Equal([$"The keypaste command at {FakeCliLink.Location}", "Open at login"], screen.Listed);
        Assert.Equal($"Your vaults, their backups and {Kept} stay. Delete the app afterwards to finish.", screen.Kept);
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
    }

    [Fact]
    public async Task What_could_not_be_removed_is_said_and_keypaste_quits_only_when_asked()
    {
        var refusing = FakeCliLink.At(CliLinkState.ThisCopy, answer: new CliLinkResult(CliLinkOutcome.Cancelled));
        using var screen = Screen(refusing);
        await screen.AskCommand.ExecuteAsync(null);

        await screen.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Unfinished, screen.Stage);
        Assert.Equal([$"The keypaste command at {FakeCliLink.Location}: The administrator dialog was cancelled."], screen.NotRemoved);
        Assert.Equal(1, _login.Disables);
        Assert.Equal(["stopped setting up browsers"], _happened);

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
    public async Task With_nothing_added_it_says_so_and_offers_no_removal()
    {
        _login.Entry = LoginEntry.None;
        using var screen = Screen(link: null);

        await screen.AskCommand.ExecuteAsync(null);

        Assert.Equal(RemovalStage.Idle, screen.Stage);
        Assert.Equal("keypaste added nothing here that needs removing. Quit keypaste and delete the app to finish.", screen.Status);
        Assert.False(screen.RemoveCommand.CanExecute(null));
        Assert.True(screen.IsOpen);
        Assert.Empty(_happened);

        screen.CloseCommand.Execute(null);
        Assert.False(screen.IsOpen);
    }

    private McpClientMachine Machine => McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? _home : name is "APPDATA" ? Path.Combine(_home, "AppData", "Roaming") : name is "XDG_CONFIG_HOME" ? Path.Combine(_home, ".config") : null, McpClientMachine.CurrentPlatform);

    private string Kept => Path.Combine(_home, ".keypaste");

    private ComputerRemovalViewModel Screen(ICliLink? link) => new(
        () => new ComputerRemoval(Machine, new NothingRuns()) { TerminalLink = link, Login = _login },
        Kept,
        () => _happened.Add("stopped setting up browsers"),
        () => _happened.Add("started setting up browsers"),
        () => _happened.Add("quit"));
}
