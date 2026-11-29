using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.App.Session;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Keypaste.Core;
using Keypaste.Core.Account;
using Keypaste.Core.Tests;
using Xunit;
using static Keypaste.App.Tests.Session.JourneyDriver;

namespace Keypaste.App.Tests.Session;

/// <summary>
/// A person's path through keypaste accounts, pressed where the window draws it, against a fake account service: signing in
/// from the Share sheet to make a link, signing out and in again, signing out every computer, deleting the account, and a
/// sign-in that expires or is cancelled and is sent again.
/// </summary>
public sealed class AccountJourneyTests : IDisposable
{
    private static readonly EntryName _example = new(string.Empty, "example");

    private readonly TempVault _fixture = new();
    private readonly ManualClock _clock = new(AppClock.Start);
    private readonly FakeShareServer _server;
    private readonly AppVaultSession _session;

    public AccountJourneyTests()
    {
        _server = new FakeShareServer { Now = _clock.GetUtcNow(), AccountRequired = true };
        _session = new AppVaultSession(_clock, home: _fixture.Home);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_fixture.Path_, master.Value));
    }

    private AccountStore Store => new(_fixture.Home);

    public void Dispose()
    {
        _session.Dispose();
        _server.Dispose();
        _fixture.Dispose();
    }

    private (ShellViewModel Shell, Window Window) Open()
    {
        var shell = new ShellViewModel(_session, _fixture.Home, authority: null, clipboard: new Clipboard.FakeClipboard(), clock: _clock) { ShareTransport = _server };
        var window = new Window { Width = 1280, Height = 800, Content = new ShellView { DataContext = shell } };
        window.Show();
        WindowInput.Drain();
        return (shell, window);
    }

    private static string Text(Window window, string name) => Named<TextBlock>(window, name) switch
    {
        { Inlines: { Count: > 0 } inlines } => string.Concat(inlines.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)),
        var block => block.Text ?? string.Empty,
    };

    private static bool Shows(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(control => control.Name == name && control.IsEffectivelyVisible);

    private static void TypeInto(Window window, string field, string text)
    {
        Press(window, Named<TextBox>(window, field));
        WindowInput.Type(window, text);
    }

    private void Poll() => _clock.Advance(AccountSignIn.PollInterval);

    private static void OpenAccountSettings(ShellViewModel shell)
    {
        shell.OpenSettings(SettingsSectionChoice.Account);
        WindowInput.Drain();
    }

    [Fact]
    public Task Signed_out_Share_signs_in_by_an_emailed_link_showing_its_code_then_makes_the_link() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;

        shell.ShareCommand.Press(_example);
        WindowInput.Drain();

        Assert.True(Shows(window, "ShareSignIn"));
        Assert.False(Shows(window, "CreateLink"));
        Assert.Contains("Share links need a free keypaste account", window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text));

        TypeInto(window, "SignInEmail", "new@acme.dev");
        Press(window, Named<Button>(window, "SendSignInLink"));
        await Until(() => Shows(window, "SignInWaiting"));

        var login = Assert.Single(_server.Logins);
        Assert.Equal($"Open the link we sent to new@acme.dev and check it shows {login.Value.Code}.", Text(window, "SignInWaiting"));
        Assert.Equal("Waiting… (expires in 15 minutes)", Text(window, "SignInExpires"));
        Assert.True(Shows(window, "SendSignInAgain"));
        Assert.False(Shows(window, "SendSignInLink"));

        _server.Confirm(login.Key);
        Poll();
        await Until(() => Shows(window, "CreateLink"));

        Assert.Equal("new@acme.dev", Store.Read()!.Email);
        Press(window, Named<Button>(window, "CreateLink"));
        await Until(() => !shell.HasShare);
        Assert.NotNull(Assert.Single(_server.Shares).Value.Account);
        window.Close();
    });

    [Fact]
    public Task Signing_out_in_Settings_makes_Share_ask_again_and_signing_in_there_lets_it_share() => HeadlessSession.On(async () =>
    {
        TestAccount.SignIn(_fixture.Home);
        var (shell, window) = Open();
        using var _ = shell;
        OpenAccountSettings(shell);

        Assert.StartsWith("Signed in as sam@acme.dev · since ", Text(window, "AccountSignedIn"), StringComparison.Ordinal);
        Press(window, Named<Button>(window, "AccountSignOut"));
        await Until(() => Shows(window, "AccountSendSignInLink"));

        Assert.Equal("Signed out.", Text(window, "AccountMessage"));
        Assert.Empty(_server.Tokens);
        Assert.Null(Store.Read());

        shell.ShareCommand.Press(_example);
        WindowInput.Drain();
        Assert.True(Shows(window, "ShareSignIn"));
        Press(window, Named<Button>(window, "CancelSignIn"));
        Assert.False(shell.HasShare);

        _server.ConfirmAtOnce = true;
        OpenAccountSettings(shell);
        TypeInto(window, "SignInEmail", "sam@acme.dev");
        Press(window, Named<Button>(window, "AccountSendSignInLink"));
        await Until(() => Shows(window, "AccountSignedIn"));

        shell.ShareCommand.Press(_example);
        WindowInput.Drain();
        Assert.True(Shows(window, "CreateLink"));
        window.Close();
    });

    [Fact]
    public Task Sign_out_of_every_computer_asks_first_then_ends_every_token() => HeadlessSession.On(async () =>
    {
        TestAccount.SignIn(_fixture.Home);
        _server.Tokens["kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA"] = TestAccount.Id;
        var (shell, window) = Open();
        using var _ = shell;
        OpenAccountSettings(shell);

        Press(window, Named<Button>(window, "AccountSignOutEverywhere"));
        Assert.True(Shows(window, "SignOutEverywhereForm"));
        Press(window, Named<Button>(window, "CancelSignOutEverywhere"));
        Assert.False(Shows(window, "SignOutEverywhereForm"));
        Assert.Equal(2, _server.Tokens.Count);

        Press(window, Named<Button>(window, "AccountSignOutEverywhere"));
        Press(window, Named<Button>(window, "ConfirmSignOutEverywhere"));
        await Until(() => Shows(window, "AccountSendSignInLink"));

        Assert.Equal("Signed out of every computer.", Text(window, "AccountMessage"));
        Assert.Empty(_server.Tokens);
        window.Close();
    });

    [Fact]
    public Task Deleting_the_account_asks_first_then_signs_out_and_its_links_stop_opening() => HeadlessSession.On(async () =>
    {
        TestAccount.SignIn(_fixture.Home);
        var (shell, window) = Open();
        using var _ = shell;
        shell.ShareCommand.Press(_example);
        WindowInput.Drain();
        Press(window, Named<Button>(window, "CreateLink"));
        await Until(() => !shell.HasShare);
        Assert.Single(_server.Shares);

        OpenAccountSettings(shell);
        Press(window, Named<Button>(window, "AccountDelete"));
        Assert.True(Shows(window, "DeleteAccountForm"));
        Assert.Contains(
            "Delete your keypaste account? Your share links stop opening. Your vaults aren't affected.",
            window.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible).Select(block => block.Text));
        Press(window, Named<Button>(window, "CancelDeleteAccount"));
        Assert.False(Shows(window, "DeleteAccountForm"));
        Assert.Single(_server.Accounts);

        Press(window, Named<Button>(window, "AccountDelete"));
        Press(window, Named<Button>(window, "ConfirmDeleteAccount"));
        await Until(() => Shows(window, "AccountSendSignInLink"));

        Assert.Equal("Your keypaste account was deleted.", Text(window, "AccountMessage"));
        Assert.Empty(_server.Accounts);
        Assert.Empty(_server.Shares);
        Assert.Null(Store.Read());
        window.Close();
    });

    [Fact]
    public Task A_sign_in_that_expires_says_so_and_is_sent_again() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        OpenAccountSettings(shell);

        TypeInto(window, "SignInEmail", "new@acme.dev");
        Press(window, Named<Button>(window, "AccountSendSignInLink"));
        await Until(() => Shows(window, "SignInWaiting"));

        _server.Now += TimeSpan.FromMinutes(16);
        Poll();
        await Until(() => Shows(window, "SignInError"));

        Assert.Equal("The link expired before it was confirmed. Send another.", Text(window, "SignInError"));
        Assert.True(Shows(window, "AccountSendSignInLink"));

        _server.Now = _clock.GetUtcNow();
        _server.ConfirmAtOnce = true;
        Press(window, Named<Button>(window, "AccountSendSignInLink"));
        await Until(() => Shows(window, "AccountSignedIn"));

        Assert.Equal(2, _server.Mailed.Count);
        Assert.Equal("new@acme.dev", Store.Read()!.Email);
        window.Close();
    });

    [Fact]
    public Task A_waiting_sign_in_cancelled_signs_nothing_in_and_is_sent_again() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        OpenAccountSettings(shell);

        TypeInto(window, "SignInEmail", "new@acme.dev");
        Press(window, Named<Button>(window, "AccountSendSignInLink"));
        await Until(() => Shows(window, "SignInWaiting"));

        Press(window, Named<Button>(window, "AccountCancelSignIn"));
        Assert.True(Shows(window, "AccountSendSignInLink"));
        Assert.Equal("new@acme.dev", Named<TextBox>(window, "SignInEmail").Text);

        var polls = _server.Requests.Count;
        _server.Confirm(_server.Logins.Keys.Single());
        Poll();
        WindowInput.Drain();
        Assert.Equal(polls, _server.Requests.Count);
        Assert.Null(Store.Read());

        Press(window, Named<Button>(window, "AccountSendSignInLink"));
        await Until(() => Shows(window, "SignInWaiting"));
        _server.Confirm(_server.Logins.Keys.Last());
        Poll();
        await Until(() => Shows(window, "AccountSignedIn"));
        Assert.Equal("new@acme.dev", Store.Read()!.Email);
        window.Close();
    });

    [Fact]
    public Task Closing_the_Share_sheet_while_waiting_stops_the_sign_in() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        shell.ShareCommand.Press(_example);
        WindowInput.Drain();

        TypeInto(window, "SignInEmail", "new@acme.dev");
        Press(window, Named<Button>(window, "SendSignInLink"));
        await Until(() => Shows(window, "SignInWaiting"));
        Press(window, Named<Button>(window, "CancelSignIn"));
        Assert.False(shell.HasShare);

        var polls = _server.Requests.Count;
        _server.Confirm(_server.Logins.Keys.Single());
        Poll();
        WindowInput.Drain();
        Assert.Equal(polls, _server.Requests.Count);
        Assert.Null(Store.Read());

        shell.ShareCommand.Press(_example);
        WindowInput.Drain();
        Assert.True(Shows(window, "SendSignInLink"));
        window.Close();
    });
}
