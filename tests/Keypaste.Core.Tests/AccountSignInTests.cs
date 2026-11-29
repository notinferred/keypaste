using System.Net;
using Keypaste.Core.Account;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Signing in polls until the link is confirmed and keeps the token it brings; signing out and deleting tell the service
/// before this computer forgets, and a service that cannot be told leaves it signed in.
/// </summary>
public sealed class AccountSignInTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-signin-tests-").FullName;
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 9, 24, 14, 40, 0, TimeSpan.Zero));
    private readonly FakeShareServer _server = new();

    public AccountSignInTests() => _server.Now = _clock.GetUtcNow();

    private AccountStore Store => new(Path.Combine(_directory, "home"));

    private AccountSignIn SignIn => new(new AccountClient(_server), Store, _clock);

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>Waits for the sign-in to be waiting on its next poll, which a poll's own awaits may reach on another thread.</summary>
    private async Task Polled(int requests)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_server.Requests.Count < requests || _clock.PendingTimers == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, $"{_server.Requests.Count} requests and {_clock.PendingTimers} timers");
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task Waiting_PollsEveryTwoSeconds_UntilTheLinkIsConfirmed_AndKeepsTheToken()
    {
        var (started, _) = await SignIn.StartAsync("  new@acme.dev ", CancellationToken.None);
        Assert.Equal("new@acme.dev", Assert.Single(_server.Mailed));

        var waiting = SignIn.WaitAsync(started!, CancellationToken.None);
        await Polled(2);
        Assert.False(waiting.IsCompleted);

        _clock.Advance(AccountSignIn.PollInterval);
        await Polled(3);

        _server.Confirm(started!.Id);
        _clock.Advance(AccountSignIn.PollInterval);
        var outcome = await waiting;

        Assert.Equal(SignInEnd.SignedIn, outcome.End);
        Assert.Equal(outcome.Account, Store.Read());
        Assert.Equal("new@acme.dev", Store.Read()!.Email);
        Assert.Equal(0, _clock.PendingTimers);
    }

    [Fact]
    public async Task AnAddressThatIsNotOne_IsRefusedBeforeAnythingIsSent()
    {
        var (started, message) = await SignIn.StartAsync("sam", CancellationToken.None);

        Assert.Null(started);
        Assert.Contains("email address", message, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task ALinkThatExpires_SignsNothingIn()
    {
        var (started, _) = await SignIn.StartAsync("new@acme.dev", CancellationToken.None);
        var waiting = SignIn.WaitAsync(started!, CancellationToken.None);
        await Polled(2);

        _server.Now += TimeSpan.FromMinutes(16);
        _clock.Advance(AccountSignIn.PollInterval);

        Assert.Equal(SignInEnd.Expired, (await waiting).End);
        Assert.Null(Store.Read());
    }

    [Fact]
    public async Task Cancelling_StopsThePolls_AndSignsNothingIn()
    {
        var (started, _) = await SignIn.StartAsync("new@acme.dev", CancellationToken.None);
        using var stop = new CancellationTokenSource();
        var waiting = SignIn.WaitAsync(started!, stop.Token);
        await Polled(2);

        await stop.CancelAsync();
        _server.Confirm(started!.Id);
        _clock.Advance(AccountSignIn.PollInterval);

        Assert.Equal(SignInEnd.Cancelled, (await waiting).End);
        Assert.Equal(2, _server.Requests.Count);
        Assert.Null(Store.Read());
    }

    [Fact]
    public async Task APollThatDoesNotReachTheService_IsTriedAgain()
    {
        var (started, _) = await SignIn.StartAsync("new@acme.dev", CancellationToken.None);
        _server.Unreachable = true;
        var waiting = SignIn.WaitAsync(started!, CancellationToken.None);
        await Polled(2);

        _server.Unreachable = false;
        _server.Confirm(started!.Id);
        _clock.Advance(AccountSignIn.PollInterval);

        Assert.Equal(SignInEnd.SignedIn, (await waiting).End);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, 60)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 2)]
    public async Task APollTurnedAwayForNow_IsAskedAgainWhenTheServiceSays(HttpStatusCode refusal, int seconds)
    {
        var (started, _) = await SignIn.StartAsync("new@acme.dev", CancellationToken.None);
        _server.PollRefusals.Enqueue(refusal);
        var waiting = SignIn.WaitAsync(started!, CancellationToken.None);
        await Polled(2);

        _server.Confirm(started!.Id);
        _clock.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, _server.Requests.Count);
        _clock.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(SignInEnd.SignedIn, (await waiting).End);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task AServiceFailingForAMoment_IsPolledAgain(HttpStatusCode refusal)
    {
        var (started, _) = await SignIn.StartAsync("new@acme.dev", CancellationToken.None);
        _server.PollRefusals.Enqueue(refusal);
        var waiting = SignIn.WaitAsync(started!, CancellationToken.None);
        await Polled(2);

        _server.Confirm(started!.Id);
        _clock.Advance(AccountSignIn.PollInterval);

        Assert.Equal(SignInEnd.SignedIn, (await waiting).End);
    }

    [Fact]
    public async Task APollToARouteThatIsNotThere_EndsTheWait()
    {
        var (started, _) = await SignIn.StartAsync("new@acme.dev", CancellationToken.None);
        _server.PollRefusals.Enqueue(HttpStatusCode.NotFound);

        var outcome = await SignIn.WaitAsync(started!, CancellationToken.None);

        Assert.Equal(SignInEnd.Failed, outcome.End);
        Assert.Equal(2, _server.Requests.Count);
    }

    /// <summary>A Retry-After of years is a wait of two minutes at most.</summary>
    [Fact]
    public async Task AHugeRetryAfter_WaitsTwoMinutesAtMost()
    {
        var (started, _) = await SignIn.StartAsync("new@acme.dev", CancellationToken.None);
        var refused = false;
        _server.Answer = request =>
        {
            if (refused || !request.RequestUri!.AbsolutePath.EndsWith("/poll", StringComparison.Ordinal))
            {
                return null;
            }

            refused = true;
            var answer = FakeShareServer.Json(HttpStatusCode.TooManyRequests, "{\"error\":\"too many requests\"}");
            answer.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromDays(3650));
            return answer;
        };
        var waiting = SignIn.WaitAsync(started!, CancellationToken.None);
        await Polled(2);

        _server.Confirm(started!.Id);
        _clock.Advance(AccountSignIn.LongestWait);

        Assert.Equal(SignInEnd.SignedIn, (await waiting).End);
    }

    /// <summary>A sign-out the service heard, whose file is still there and cannot be read or removed, says so.</summary>
    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task ASignOutWhoseFileCannotBeRemoved_SaysSo()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var home = Path.Combine(_directory, "home");
        TestAccount.SignIn(home);
        _server.OnRequest = _ =>
        {
            File.WriteAllText(Store.Path, "{");
            File.SetUnixFileMode(home, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        };

        try
        {
            var change = await SignIn.SignOutAsync(everywhere: false, CancellationToken.None);

            Assert.False(change.Ok);
            Assert.Contains("could not be removed", change.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>A clock hours ahead of the service's still polls; only the service's 410 ends the wait.</summary>
    [Fact]
    public async Task AClockAheadOfTheServices_StillWaitsForTheLink()
    {
        _server.Now = _clock.GetUtcNow() - TimeSpan.FromHours(2);
        var (started, _) = await SignIn.StartAsync("new@acme.dev", CancellationToken.None);
        var waiting = SignIn.WaitAsync(started!, CancellationToken.None);
        await Polled(2);

        _server.Confirm(started!.Id);
        _clock.Advance(AccountSignIn.PollInterval);

        Assert.Equal(SignInEnd.SignedIn, (await waiting).End);
    }

    /// <summary>Signing out ends the token this computer had; a sign-in saved meanwhile is a newer one, and the sign-out still succeeded.</summary>
    [Fact]
    public async Task ASignOutRacedByANewerSignIn_Succeeds_AndKeepsTheNewer()
    {
        TestAccount.SignIn(Path.Combine(_directory, "home"));
        var newer = new SignedInAccount(TestAccount.Id, TestAccount.Email, "kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA", TestAccount.IssuedAt);
        _server.OnRequest = _ => Store.Save(newer);

        var change = await SignIn.SignOutAsync(everywhere: false, CancellationToken.None);

        Assert.True(change.Ok, change.Message);
        Assert.Equal(newer, Store.Read());
    }

    [Fact]
    public async Task SignOut_EndsTheTokenOnTheService_ThenHere()
    {
        TestAccount.SignIn(Path.Combine(_directory, "home"));

        Assert.True((await SignIn.SignOutAsync(everywhere: false, CancellationToken.None)).Ok);

        Assert.Empty(_server.Tokens);
        Assert.Null(Store.Read());
    }

    [Fact]
    public async Task ASignOutTheServiceCannotHear_LeavesThisComputerSignedIn()
    {
        TestAccount.SignIn(Path.Combine(_directory, "home"));
        _server.Unreachable = true;

        var change = await SignIn.SignOutAsync(everywhere: true, CancellationToken.None);

        Assert.False(change.Ok);
        Assert.Equal("api.keypaste.com could not be reached, so this computer is still signed in", change.Message);
        Assert.NotNull(Store.Read());
    }

    [Fact]
    public async Task Status_ForgetsATokenTheServiceNoLongerTakes()
    {
        TestAccount.SignIn(Path.Combine(_directory, "home"));

        var live = await SignIn.StatusAsync(CancellationToken.None);
        Assert.Equal(TestAccount.Email, live.Details!.Email);

        _server.Tokens.Clear();
        var ended = await SignIn.StatusAsync(CancellationToken.None);
        Assert.Null(ended.Account);
        Assert.Null(Store.Read());
    }

    [Fact]
    public async Task Status_Offline_SaysWhatThisComputerKnows()
    {
        TestAccount.SignIn(Path.Combine(_directory, "home"));
        _server.Unreachable = true;

        var status = await SignIn.StatusAsync(CancellationToken.None);

        Assert.Equal(TestAccount.Email, status.Account!.Email);
        Assert.Null(status.Details);
        Assert.NotNull(Store.Read());
    }

    [Fact]
    public async Task Delete_EndsTheAccountAndItsLinks_ThenSignsOut()
    {
        TestAccount.SignIn(Path.Combine(_directory, "home"));
        _server.Shares["abc"] = new FakeShareServer.Share("{}", 1, _clock.GetUtcNow().AddDays(1), "h", TestAccount.Id);

        Assert.True((await SignIn.DeleteAsync(CancellationToken.None)).Ok);

        Assert.Empty(_server.Accounts);
        Assert.Empty(_server.Shares);
        Assert.Null(Store.Read());
    }
}
