using Keypaste.Core.Online;
using Keypaste.Core.Tests;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>Settings › Account against a fake account service: which account, signing out here or everywhere, deleting, and signing in.</summary>
[Trait("Level", "Integration")]
public sealed class AccountViewModelTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-account-settings-").FullName;
    private readonly ManualClock _clock = new(AppClock.Start) { Zone = TimeZoneInfo.Utc };
    private readonly FakeShareServer _server = new();
    private readonly SaidNotices _said = new();

    public AccountViewModelTests() => _server.Now = _clock.GetUtcNow();

    private AccountStore Store => new(_home);

    private AccountViewModel Screen() => new(new AccountSignIn(new AccountClient(_server), Store, _clock), _clock) { Toast = _said.Tell };

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_home, recursive: true);
    }

    [Fact]
    public void SignedIn_SaysWhichAccount_AndAsksTheServiceNothing()
    {
        TestAccount.SignIn(_home);
        using var screen = Screen();

        Assert.True(screen.IsSignedIn);
        Assert.Equal("sam@acme.dev", screen.Email);
        Assert.NotEmpty(screen.SignedInOn);
        Assert.True(screen.SignOutCommand.CanExecute(null));
        Assert.False(screen.SignOutEverywhereCommand.CanExecute(null));
        Assert.False(screen.DeleteCommand.CanExecute(null));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task SignOut_EndsTheTokenAndSaysSo()
    {
        TestAccount.SignIn(_home);
        using var screen = Screen();

        await screen.SignOutCommand.ExecuteAsync(null);

        Assert.False(screen.IsSignedIn);
        Assert.True(screen.SignIn.IsAsking);
        Assert.Equal("Signed out.", _said.Last);
        Assert.Empty(_server.Tokens);
        Assert.Null(Store.Read());
    }

    [Fact]
    public async Task SignOutOfEveryComputer_AsksFirst()
    {
        TestAccount.SignIn(_home);
        _server.Tokens["kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA"] = TestAccount.Id;
        using var screen = Screen();

        screen.AskSignOutEverywhereCommand.Execute(null);
        Assert.True(screen.IsConfirmingSignOutEverywhere);
        Assert.Equal("Sign out every computer signed in as sam@acme.dev? Each one needs a new sign-in link to make share links.", screen.SignOutEverywhereQuestion);
        Assert.Empty(_server.Requests);

        screen.CancelCommand.Execute(null);
        Assert.False(screen.IsConfirmingSignOutEverywhere);

        screen.AskSignOutEverywhereCommand.Execute(null);
        await screen.SignOutEverywhereCommand.ExecuteAsync(null);

        Assert.Equal("Signed out of every computer.", _said.Last);
        Assert.Empty(_server.Tokens);
        Assert.False(screen.IsSignedIn);
    }

    [Fact]
    public async Task ASignOutTheServiceCannotHear_SaysSo_AndStaysSignedIn()
    {
        TestAccount.SignIn(_home);
        _server.Unreachable = true;
        using var screen = Screen();

        await screen.SignOutCommand.ExecuteAsync(null);

        Assert.True(screen.IsSignedIn);
        Assert.Equal("api.keypaste.com could not be reached, so this computer is still signed in.", _said.Last);
    }

    [Fact]
    public async Task DeleteAccount_AsksFirst_ThenDeletesIt()
    {
        TestAccount.SignIn(_home);
        using var screen = Screen();

        Assert.False(screen.DeleteCommand.CanExecute(null));
        screen.AskDeleteCommand.Execute(null);
        Assert.True(screen.IsConfirmingDelete);
        Assert.False(screen.IsConfirmingSignOutEverywhere);
        Assert.Empty(_server.Requests);

        await screen.DeleteCommand.ExecuteAsync(null);

        Assert.Equal("Your keypaste account was deleted.", _said.Last);
        Assert.Empty(_server.Accounts);
        Assert.False(screen.IsSignedIn);
        Assert.False(screen.IsConfirmingDelete);
    }

    [Fact]
    public async Task SignedOut_SignsInByAnEmailedLink()
    {
        _server.ConfirmAtOnce = true;
        using var screen = Screen();
        Assert.True(screen.IsSignedOut);
        Assert.False(screen.SignOutCommand.CanExecute(null));

        screen.SignIn.Email = "new@acme.dev";
        await screen.SignIn.SendCommand.ExecuteAsync(null);
        await screen.SignIn.Waiting;

        Assert.True(screen.IsSignedIn);
        Assert.Equal("new@acme.dev", screen.Email);
        Assert.NotEmpty(screen.SignedInOn);
        Assert.Equal("Signed in as new@acme.dev.", _said.Last);
    }

    /// <summary>Leaving Settings while the email is still being asked for starts no wait, so nothing signs in unseen.</summary>
    [Fact]
    public async Task LeavingWhileASendIsInFlight_StartsNoWait()
    {
        _server.ConfirmAtOnce = true;
        var held = new TaskCompletionSource();
        _server.Held = held.Task;
        var screen = Screen();
        screen.SignIn.Email = "new@acme.dev";

        var sending = screen.SignIn.SendCommand.ExecuteAsync(null);
        Assert.True(screen.SignIn.IsSending);
        Assert.False(screen.SignIn.SendCommand.CanExecute(null));
        Assert.False(screen.SignIn.SendAgainCommand.CanExecute(null));
        screen.Dispose();
        _server.Held = null;
        held.SetResult();
        await sending;
        await screen.SignIn.Waiting;

        Assert.Single(_server.Requests);
        Assert.Null(Store.Read());
    }

    /// <summary>Cancel pressed while Send again is being asked for stops the wait, and the new link starts none.</summary>
    [Fact]
    public async Task CancelDuringSendAgain_StartsNoWait()
    {
        using var screen = Screen();
        screen.SignIn.Email = "new@acme.dev";
        await screen.SignIn.SendCommand.ExecuteAsync(null);
        Assert.True(screen.SignIn.IsWaiting);

        var held = new TaskCompletionSource();
        _server.Held = held.Task;
        var again = screen.SignIn.SendAgainCommand.ExecuteAsync(null);
        screen.SignIn.StopCommand.Execute(null);
        _server.Held = null;
        held.SetResult();
        await again;
        await screen.SignIn.Waiting;

        Assert.False(screen.SignIn.IsWaiting);
        Assert.True(screen.SignIn.IsAsking);
        Assert.Equal(2, _server.Mailed.Count);
        Assert.Null(Store.Read());
    }

    [Fact]
    public async Task AnAddressThatIsNotOne_IsSaidUnderTheField()
    {
        using var screen = Screen();

        screen.SignIn.Email = "sam";
        await screen.SignIn.SendCommand.ExecuteAsync(null);

        Assert.Equal("Give the email address to sign in with, such as sam@example.com.", screen.SignIn.Error);
        Assert.Empty(_server.Requests);
    }
}
