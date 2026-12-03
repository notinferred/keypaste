using Keypaste.Core.Account;
using Keypaste.Core.Audit;
using Keypaste.Core.Settings;
using Keypaste.Core.Terms;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary><c>keypaste account</c> against a fake account service: signing in by an emailed link, saying which account, signing out and deleting.</summary>
[Trait("Level", "Integration")]
public sealed class AccountVerbTests : IDisposable
{
    private readonly CliHarness _cli = new();
    private readonly FakeShareServer _server = new();

    public AccountVerbTests()
    {
        _cli.Environment[KeypasteHome.EnvironmentVariable] = Home;
        TestAccount.AgreeToTerms(Home);
        _server.Now = _cli.Clock.Now;
        _cli.Clock.Zone = TimeZoneInfo.Utc;
    }

    private string Home => Path.Combine(_cli.Directory, "home");

    private AccountStore Store => new(Home);

    public void Dispose()
    {
        _server.Dispose();
        _cli.Dispose();
    }

    private int Account(params string[] args) => CliApp.Run(["account", .. args], _cli.NewContext(shareTransport: _server));

    private static string Lines(params string[] lines) => string.Concat(lines.Select(line => line + Environment.NewLine));

    [Fact]
    public void Login_SaysToOpenTheLinkHere_ThenSignsIn()
    {
        _server.ConfirmAtOnce = true;

        _cli.AssertExit(CliApp.ExitSuccess, Account("login", "new@acme.dev"));

        var code = Assert.Single(_server.Requests, request => request.Uri.AbsolutePath == "/v1/account/login").Body;
        Assert.Contains("new@acme.dev", code, StringComparison.Ordinal);
        var signedIn = Store.Read();
        Assert.Equal("new@acme.dev", signedIn!.Email);
        Assert.Equal(_cli.Clock.Now, signedIn.IssuedAt);
        Assert.Matches(@"^  open the link we sent to new@acme\.dev on this computer, and keypaste finishes signing in\r?\n  waiting… \(expires in 15 minutes\)\r?\n  ✓ signed in as new@acme\.dev\r?\n$", _cli.Err);
        Assert.DoesNotContain(signedIn.Token, _cli.Err + _cli.Out, StringComparison.Ordinal);
        Assert.Empty(_cli.Out);
    }

    private string SettingsPath => KeypasteHome.SettingsPath(Home);

    private static string TermsLine => $"  keypaste's online services have terms of use, version {TermsOfUse.Carried.Version}: https://keypaste.com/terms";

    [Fact]
    public void Login_WithoutTheTerms_ShowsWhereTheyAre_AsksOnce_AndRecordsTheAgreementTheAppReads()
    {
        File.Delete(SettingsPath);
        _server.ConfirmAtOnce = true;
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue("y");

        _cli.AssertExit(CliApp.ExitSuccess, Account("login", "new@acme.dev"));

        Assert.Equal("Agree to them? [y/N] ", _cli.Prompt.PromptsSeen[0]);
        Assert.StartsWith(TermsLine, _cli.Err, StringComparison.Ordinal);
        Assert.True(TermsOfUse.Carried.AreAgreedIn(AppSettings.Load(SettingsPath)));
        Assert.Equal("new@acme.dev", Store.Read()!.Email);
    }

    [Fact]
    public void Login_DecliningTheTerms_AsksForNoAddress_AndSendsNothing()
    {
        File.Delete(SettingsPath);
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue("n");

        _cli.AssertExit(CliApp.ExitUsageError, Account("login"));

        Assert.Equal(["Agree to them? [y/N] "], _cli.Prompt.PromptsSeen);
        Assert.EndsWith(Lines("keypaste account: the terms of use were not agreed to, so nothing was sent"), _cli.Err, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public void Login_Piped_WithoutTheTerms_IsRefused_AndSaysWhereToAgree()
    {
        File.Delete(SettingsPath);

        _cli.AssertExit(CliApp.ExitUsageError, Account("login", "new@acme.dev"));

        Assert.Equal(Lines(TermsLine, "keypaste account: agree to the terms of use first, in a terminal or in the keypaste app"), _cli.Err);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Login_CtrlC_StopsWaiting_AndSignsNothingIn()
    {
        _server.OnRequest = seen =>
        {
            if (seen.Uri.AbsolutePath.EndsWith("/poll", StringComparison.Ordinal))
            {
                _cli.Interrupt!();
            }
        };

        _cli.AssertExit(CliApp.ExitInterrupted, Account("login", "new@acme.dev"));

        Assert.EndsWith(Lines("keypaste account: stopped waiting; nothing was signed in"), _cli.Err, StringComparison.Ordinal);
        Assert.Null(Store.Read());
    }

    [Fact]
    public void Login_AsksForTheAddress_WhenNoneIsGiven()
    {
        _server.ConfirmAtOnce = true;
        _cli.Prompt.Enqueue("new@acme.dev");

        _cli.AssertExit(CliApp.ExitSuccess, Account("login"));

        Assert.Equal(["Email: "], _cli.Prompt.PromptsSeen);
        Assert.Equal("new@acme.dev", Store.Read()!.Email);
    }

    [Fact]
    public void Login_RefusesAnAddressThatIsNotOne_BeforeSendingAnything()
    {
        _cli.AssertExit(CliApp.ExitUsageError, Account("login", "sam"));

        Assert.Equal(Lines("keypaste account: give the email address to sign in with, such as sam@example.com"), _cli.Err);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Login_WhileSignedIn_SaysSo()
    {
        TestAccount.SignIn(Home);

        _cli.AssertExit(CliApp.ExitUsageError, Account("login", "new@acme.dev"));

        Assert.Equal(Lines("keypaste account: this computer is signed in as sam@acme.dev; run `keypaste account logout` first"), _cli.Err);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Login_ALinkThatExpires_SignsNothingIn()
    {
        _server.OnRequest = seen =>
        {
            if (seen.Uri.AbsolutePath.EndsWith("/poll", StringComparison.Ordinal))
            {
                _server.Now += TimeSpan.FromMinutes(16);
            }
        };

        _cli.AssertExit(CliApp.ExitInternalError, Account("login", "new@acme.dev"));

        Assert.EndsWith(Lines("keypaste account: the link expired, or too many wrong codes were typed, before it was confirmed; run `keypaste account login` again"), _cli.Err, StringComparison.Ordinal);
        Assert.Null(Store.Read());
    }

    [Fact]
    public void Login_TheServiceTurningItDown_IsSaid()
    {
        _server.Unreachable = true;

        _cli.AssertExit(CliApp.ExitInternalError, Account("login", "new@acme.dev"));

        Assert.Equal(Lines("keypaste account: api.keypaste.com could not be reached"), _cli.Err);
    }

    [Fact]
    public void Status_SaysTheAccountAndSinceWhen()
    {
        TestAccount.SignIn(Home);

        _cli.AssertExit(CliApp.ExitSuccess, Account("status"));

        Assert.Equal(Lines("  ✓ signed in as sam@acme.dev · since 2026-09-01"), _cli.Err);
        Assert.Contains($"Authorization: Bearer {TestAccount.Token}", Assert.Single(_server.Requests).Headers, StringComparison.Ordinal);
    }

    [Fact]
    public void Status_IsWhatAccountAloneSays()
    {
        TestAccount.SignIn(Home);

        _cli.AssertExit(CliApp.ExitSuccess, Account());

        Assert.Equal(Lines("  ✓ signed in as sam@acme.dev · since 2026-09-01"), _cli.Err);
    }

    [Fact]
    public void Status_SignedOut_SaysHowToSignIn()
    {
        _cli.AssertExit(CliApp.ExitSuccess, Account("status"));

        Assert.Equal(Lines("  not signed in · share links on keypaste.com need `keypaste account login`"), _cli.Err);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Status_ATokenTheServiceNoLongerTakes_IsForgotten()
    {
        TestAccount.SignIn(Home);
        _server.Tokens.Clear();

        _cli.AssertExit(CliApp.ExitSuccess, Account("status"));

        Assert.Equal(Lines("  not signed in · this computer's sign-in has ended; sign in again · share links on keypaste.com need `keypaste account login`"), _cli.Err);
        Assert.Null(Store.Read());
    }

    [Fact]
    public void Status_Offline_SaysWhatThisComputerLastKnew()
    {
        TestAccount.SignIn(Home);
        _server.Unreachable = true;

        _cli.AssertExit(CliApp.ExitSuccess, Account("status"));

        Assert.Equal(Lines(
            "  ✓ signed in as sam@acme.dev · since 2026-09-01",
            "  api.keypaste.com could not be reached, so this is what this computer last knew"), _cli.Err);
    }

    [Fact]
    public void Logout_EndsThisComputersToken()
    {
        TestAccount.SignIn(Home);

        _cli.AssertExit(CliApp.ExitSuccess, Account("logout"));

        Assert.Equal(Lines("  ✓ signed out"), _cli.Err);
        Assert.Equal("/v1/account/token", Assert.Single(_server.Requests).Uri.AbsolutePath);
        Assert.Empty(_server.Tokens);
        Assert.Null(Store.Read());
    }

    [Fact]
    public void Logout_Everywhere_EndsEveryToken()
    {
        TestAccount.SignIn(Home);
        _server.Tokens["kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA"] = TestAccount.Id;

        _cli.AssertExit(CliApp.ExitSuccess, Account("logout", "--everywhere"));

        Assert.Equal(Lines("  ✓ signed out of every computer"), _cli.Err);
        Assert.Equal("/v1/account/tokens", Assert.Single(_server.Requests).Uri.AbsolutePath);
        Assert.Empty(_server.Tokens);
        Assert.Null(Store.Read());
    }

    [Fact]
    public void Logout_Offline_LeavesThisComputerSignedIn()
    {
        TestAccount.SignIn(Home);
        _server.Unreachable = true;

        _cli.AssertExit(CliApp.ExitInternalError, Account("logout"));

        Assert.Equal(Lines("keypaste account: api.keypaste.com could not be reached, so this computer is still signed in"), _cli.Err);
        Assert.NotNull(Store.Read());
    }

    [Fact]
    public void Logout_SignedOut_HasNothingToDo()
    {
        _cli.AssertExit(CliApp.ExitSuccess, Account("logout"));

        Assert.Equal(Lines("  not signed in"), _cli.Err);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Delete_AsksFirst_ThenDeletesTheAccount()
    {
        TestAccount.SignIn(Home);
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue("y");

        _cli.AssertExit(CliApp.ExitSuccess, Account("delete"));

        Assert.Equal(["Delete the keypaste account sam@acme.dev? Your share links stop opening. Your vaults aren't affected. [y/N] "], _cli.Prompt.PromptsSeen);
        Assert.Equal(Lines("  ✓ deleted the keypaste account sam@acme.dev"), _cli.Err);
        Assert.Empty(_server.Accounts);
        Assert.Null(Store.Read());
    }

    [Fact]
    public void Delete_AnythingButYes_KeepsTheAccount()
    {
        TestAccount.SignIn(Home);
        _cli.Prompt.Interactive = true;
        _cli.Prompt.Enqueue("n");

        _cli.AssertExit(CliApp.ExitUsageError, Account("delete"));

        Assert.Empty(_server.Requests);
        Assert.NotNull(Store.Read());
    }

    [Fact]
    public void Delete_Piped_NeedsYes()
    {
        TestAccount.SignIn(Home);

        _cli.AssertExit(CliApp.ExitUsageError, Account("delete"));
        Assert.Equal(Lines("keypaste account: --yes is required when stdin is not a terminal"), _cli.Err);
        Assert.Empty(_server.Requests);

        _cli.AssertExit(CliApp.ExitSuccess, Account("delete", "--yes"));
        Assert.Empty(_server.Accounts);
    }

    [Fact]
    public void Delete_SignedOut_IsRefused()
    {
        _cli.AssertExit(CliApp.ExitUsageError, Account("delete", "--yes"));

        Assert.Equal(Lines("keypaste account: this computer is not signed in to a keypaste account"), _cli.Err);
        Assert.Empty(_server.Requests);
    }
}
