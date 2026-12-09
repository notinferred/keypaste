using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Account;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// A person's path through keypaste accounts, pressed where the window draws it, against a fake account service: signing in
/// from the Share sheet to make a link, signing out and in again, signing out every computer, deleting the account, and a
/// sign-in that expires or is cancelled and is sent again.
/// </summary>
[Trait("Level", "UI")]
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
        _session = new AppVaultSession(CheapKeyDerivation.Policy, _clock, home: _fixture.Home);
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
        Assert.Equal("Open the link we sent to new@acme.dev on this computer, and keypaste finishes signing in.", Text(window, "SignInWaiting"));
        Assert.Equal("Waiting… (expires in 15 minutes)", Text(window, "SignInExpires"));
        Assert.True(Shows(window, "SendSignInAgain"));
        Assert.False(Shows(window, "SendSignInLink"));

        // The emailed link, opened on this computer, reaches keypaste through its scheme and needs nothing more.
        Assert.True(Core.Ownership.HandedLink.TryParse($"keypaste://account/confirm?l={login.Key}&c={_server.LinkSecrets[login.Key]}", out var link));
        shell.TakeLink(link);
        await shell.SignInConfirming;
        await Until(() => Shows(window, "CreateLink"));

        Assert.Equal("new@acme.dev", Store.Read()!.Email);
        Press(window, Named<Button>(window, "CreateLink"));
        await Until(() => Shows(window, "SharedLink"));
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
        await Until(() => Shows(window, "SharedLink"));
        Press(window, Named<Button>(window, "DoneShare"));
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

    /// <summary>Send again that the service turns away keeps the link sent before, which still signs in.</summary>
    [Fact]
    public Task A_refused_Send_again_keeps_waiting_on_the_link_before() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        OpenAccountSettings(shell);

        TypeInto(window, "SignInEmail", "new@acme.dev");
        Press(window, Named<Button>(window, "AccountSendSignInLink"));
        await Until(() => Shows(window, "SignInWaiting"));
        var first = _server.Logins.Keys.Single();

        _server.Answer = request => request.RequestUri!.AbsolutePath == "/v1/account/login"
            ? FakeShareServer.Json(System.Net.HttpStatusCode.TooManyRequests, "{\"error\":\"too many sign-in emails to this address\"}")
            : null;
        Press(window, Named<Button>(window, "AccountSendSignInAgain"));
        await Until(() => Shows(window, "SignInError"));

        Assert.Equal("No new link was sent: Too many sign-in emails were asked for; try again later. The link sent before still works.", Text(window, "SignInError"));
        Assert.True(Shows(window, "SignInWaiting"));

        _server.Answer = null;
        _server.Confirm(first);
        Poll();
        await Until(() => Shows(window, "AccountSignedIn"));
        Assert.Equal("new@acme.dev", Store.Read()!.Email);
        window.Close();
    });

    /// <summary>
    /// The link before signing in while Send again is still being sent ends that sign-in: signing out afterwards, then
    /// confirming the resent link, leaves the person signed out.
    /// </summary>
    [Fact]
    public Task A_resend_answered_after_the_old_link_signed_in_never_signs_in_again_after_sign_out() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        OpenAccountSettings(shell);

        TypeInto(window, "SignInEmail", "new@acme.dev");
        Press(window, Named<Button>(window, "AccountSendSignInLink"));
        await Until(() => Shows(window, "SignInWaiting"));
        var first = _server.Logins.Keys.Single();

        var resend = new TaskCompletionSource();
        _server.LoginsHeld = resend.Task;
        Press(window, Named<Button>(window, "AccountSendSignInAgain"));
        _server.Confirm(first);
        Poll();
        await Until(() => Shows(window, "AccountSignedIn"));

        Press(window, Named<Button>(window, "AccountSignOut"));
        await Until(() => Shows(window, "AccountSendSignInLink"));
        Assert.Null(Store.Read());

        _server.LoginsHeld = null;
        resend.SetResult();
        await Until(() => _server.Logins.Count == 1);
        var signIn = Assert.IsType<SettingsViewModel>(shell.Content).Account!.SignIn;
        await Until(() => !signIn.IsSending);
        _server.Confirm(_server.Logins.Keys.Single());
        Poll();
        WindowInput.Drain();
        await signIn.Waiting;

        Assert.Null(Store.Read());
        Assert.False(signIn.IsWaiting);
        Assert.True(Shows(window, "AccountSendSignInLink"));
        window.Close();
    });

    /// <summary>Closing the sheet while its email is still being asked for starts no wait, so nothing signs in unseen.</summary>
    [Fact]
    public Task Closing_the_Share_sheet_while_a_send_is_in_flight_signs_nothing_in() => HeadlessSession.On(async () =>
    {
        _server.ConfirmAtOnce = true;
        var (shell, window) = Open();
        using var _ = shell;
        shell.ShareCommand.Press(_example);
        WindowInput.Drain();

        TypeInto(window, "SignInEmail", "new@acme.dev");
        var held = new TaskCompletionSource();
        _server.Held = held.Task;
        var signIn = shell.Share!.SignIn!;
        Press(window, Named<Button>(window, "SendSignInLink"));
        Assert.True(signIn.IsSending);
        Press(window, Named<Button>(window, "CancelSignIn"));
        Assert.False(shell.HasShare);

        _server.Held = null;
        held.SetResult();
        await Until(() => !signIn.IsSending);
        await signIn.Waiting;
        Poll();
        WindowInput.Drain();

        Assert.Single(_server.Requests);
        Assert.Null(Store.Read());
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

    [Fact]
    public Task Return_in_the_email_field_sends_the_link_and_the_pages_code_typed_in_the_sheet_signs_in() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        OpenAccountSettings(shell);

        TypeInto(window, "SignInEmail", "new@acme.dev");
        Key(window, Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.None);
        await Until(() => Shows(window, "SignInCode"));

        var login = Assert.Single(_server.Logins);
        TypeInto(window, "SignInCode", login.Value.Code == "000000" ? "111111" : "000000");
        Key(window, Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.None);
        await Until(() => Shows(window, "SignInError"));
        Assert.Contains("tries left", Text(window, "SignInError"), StringComparison.Ordinal);

        Named<TextBox>(window, "SignInCode").Text = string.Empty;
        TypeInto(window, "SignInCode", login.Value.Code);
        Press(window, Named<Button>(window, "ConfirmSignInCode"));
        await Until(() => Store.Read() is not null);
        await Until(() => Shows(window, "AccountSignedIn"));

        Assert.Equal("new@acme.dev", Store.Read()!.Email);
        window.Close();
    });

    /// <summary>T-62: a sign-in somebody else started was mailed to you, and you opened its link here: nothing is confirmed, and the window says why.</summary>
    [Fact]
    public Task A_sign_in_link_this_computer_did_not_ask_for_is_refused_and_says_so() => HeadlessSession.On(async () =>
    {
        var (shell, window) = Open();
        using var _ = shell;
        var elsewhere = new AccountSignIn(new AccountClient(_server), new AccountStore(Path.Combine(_fixture.Home, "..", "elsewhere")), _clock);
        var (started, _) = await elsewhere.StartAsync("sam@acme.dev", CancellationToken.None);

        shell.TakeLink(new Core.Ownership.HandedLink(Core.Ownership.HandedLinkKind.SignIn, started!.Id, _server.LinkSecrets[started.Id]));
        await shell.SignInConfirming;
        WindowInput.Drain();

        Assert.False(_server.Logins[started.Id].Confirmed);
        Assert.Null(Store.Read());
        Assert.Contains(shell.Toasts.Shown, toast => toast.Message.Contains("asked for on another computer", StringComparison.Ordinal));
        window.Close();
    });
}
