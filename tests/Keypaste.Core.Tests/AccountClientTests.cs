using System.Net;
using Keypaste.Core.Account;
using Keypaste.Core.Sharing;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What <c>/v1/account</c> is sent and what each answer means, and that the account's token reaches keypaste's own
/// service only: never an <c>--endpoint</c>, a development server or an origin a redirect names.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AccountClientTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 9, 24, 14, 40, 0, TimeSpan.Zero);

    private readonly FakeShareServer _server = new() { Now = _now };

    private AccountClient Client => new(_server);

    public void Dispose() => _server.Dispose();

    private static string Envelope() => ShareCrypto.Seal(
        new SharePayload("t", [new ShareField("password", "the-value")], DateTimeOffset.UnixEpoch),
        ReadOnlySpan<char>.Empty).Envelope;

    private static HttpResponseMessage Redirect()
    {
        var redirect = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
        redirect.Headers.Location = new Uri("https://evil.example/v1/account");
        return redirect;
    }

    [Theory]
    [InlineData("https://share.example.org")]
    [InlineData("https://keypaste.com")]
    [InlineData("https://api.keypaste.com.evil.example")]
    [InlineData("http://127.0.0.1:8787")]
    [InlineData("http://localhost:8787")]
    public async Task TheToken_IsNeverSentToAnotherEndpoint(string endpoint)
    {
        var (created, failure, _) = await new ShareClient(_server, new Uri(endpoint))
            .CreateAsync(Envelope(), 1, 300, new string('a', 64), TestAccount.Token, CancellationToken.None);

        Assert.Equal(ShareFailure.None, failure);
        Assert.NotNull(created);
        Assert.DoesNotContain(TestAccount.Token, _server.Transcript, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", Assert.Single(_server.Requests).Headers, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheToken_GoesToTheDefaultEndpoint_AsABearer()
    {
        _server.AccountRequired = true;

        var (created, failure, _) = await new ShareClient(_server, ShareEndpoint.Default)
            .CreateAsync(Envelope(), 1, 300, new string('a', 64), TestAccount.Token, CancellationToken.None);

        Assert.Equal(ShareFailure.None, failure);
        Assert.Equal(TestAccount.Id, _server.Shares[created!.Id].Account);
        Assert.Contains($"Authorization: Bearer {TestAccount.Token}", Assert.Single(_server.Requests).Headers, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AShareWithAnEndpointOption_IsMadeWithoutTheToken_FromASignedInHome()
    {
        using var fixture = new ShareFixture();
        fixture.Server.AccountRequired = true;
        using var vault = fixture.Open();

        var outcome = await fixture.Service(new Uri("https://share.example.org")).CreateAsync(vault, ShareFixture.Request(), CancellationToken.None);

        Assert.True(outcome.Ok, outcome.Message);
        Assert.DoesNotContain(TestAccount.Token, fixture.Server.Transcript, StringComparison.Ordinal);
        Assert.DoesNotContain(TestAccount.Token, fixture.EverythingOnDisk(), StringComparison.Ordinal);
        Assert.DoesNotContain(TestAccount.Token, fixture.AuditText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnauthorizedShare_MeansAnAccountIsNeeded_OnlyOnTheDefaultEndpoint()
    {
        _server.AccountRequired = true;
        var hash = new string('a', 64);

        var (_, onDefault, message) = await new ShareClient(_server, ShareEndpoint.Default).CreateAsync(Envelope(), 1, 300, hash, null, CancellationToken.None);
        Assert.Equal(ShareFailure.AccountRequired, onDefault);
        Assert.Equal("sharing to keypaste.com needs a free keypaste account; run `keypaste account login`", message);

        _server.Answer = _ => FakeShareServer.Json(HttpStatusCode.Unauthorized, "{\"error\":\"account_required\"}");
        var (_, elsewhere, _) = await new ShareClient(_server, new Uri("https://share.example.org")).CreateAsync(Envelope(), 1, 300, hash, null, CancellationToken.None);
        Assert.Equal(ShareFailure.Protocol, elsewhere);
    }

    [Fact]
    public async Task AnAccountOverItsDailyLinks_IsToldSo()
    {
        _server.SharesLeftToday = 0;

        var (created, failure, message) = await new ShareClient(_server, ShareEndpoint.Default)
            .CreateAsync(Envelope(), 1, 300, new string('a', 64), TestAccount.Token, CancellationToken.None);

        Assert.Null(created);
        Assert.Equal(ShareFailure.RateLimited, failure);
        Assert.Equal(ShareClient.QuotaReached, message);
    }

    [Fact]
    public async Task EveryRoute_GoesToTheDefaultEndpoint()
    {
        var (started, _, _) = await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None);
        await Client.PollAsync(started!, _now, CancellationToken.None);
        await Client.ReadAsync(TestAccount.Token, CancellationToken.None);
        await Client.SignOutAsync(TestAccount.Token, everywhere: false, CancellationToken.None);
        await Client.DeleteAsync(TestAccount.Token, CancellationToken.None);

        Assert.Equal(5, _server.Requests.Count);
        Assert.All(_server.Requests, request => Assert.Equal("https://api.keypaste.com", request.Uri.GetLeftPart(UriPartial.Authority)));
    }

    [Fact]
    public async Task Login_PostsTheAddress_AndReadsThePollSecret_TheCodeStayingInTheEmail()
    {
        var (started, failure, _) = await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None);

        Assert.Equal(ShareFailure.None, failure);
        var login = _server.Logins[started!.Id];
        Assert.Equal(string.Empty, started.Code);
        Assert.Equal(login.Poll, started.Poll);
        Assert.Equal(_now.AddMinutes(15), started.ExpiresAt);
        Assert.DoesNotContain(started.Poll, started.ToString(), StringComparison.Ordinal);

        var request = Assert.Single(_server.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.keypaste.com/v1/account/login", request.Uri.ToString());
        Assert.Equal("{\"email\":\"sam@acme.dev\"}", request.Body);
        Assert.DoesNotContain("Authorization", request.Headers, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Poll_Waits_ThenTakesTheTokenOnce_ThenFindsItGone()
    {
        var (started, _, _) = await Client.LoginAsync("new@acme.dev", _now, CancellationToken.None);

        Assert.Equal(LoginPoll.Waiting, (await Client.PollAsync(started!, _now, CancellationToken.None)).State);

        _server.Confirm(started!.Id);
        var (state, account, _, _, _) = await Client.PollAsync(started, _now, CancellationToken.None);
        Assert.Equal(LoginPoll.SignedIn, state);
        Assert.Equal("new@acme.dev", account!.Email);
        Assert.True(AccountStore.IsToken(account.Token));
        Assert.Equal(_server.Tokens[account.Token], account.AccountId);
        Assert.Equal(_now, account.IssuedAt);
        Assert.DoesNotContain(account.Token, account.ToString(), StringComparison.Ordinal);

        Assert.Equal(LoginPoll.Expired, (await Client.PollAsync(started, _now, CancellationToken.None)).State);

        var poll = _server.Requests[1];
        Assert.Equal($"https://api.keypaste.com/v1/account/login/{started.Id}/poll", poll.Uri.ToString());
        Assert.Equal($"{{\"poll\":\"{started.Poll}\"}}", poll.Body);
    }

    [Fact]
    public async Task ALoginIdThatIsNotOneTheServerMakes_IsNeverPolled()
    {
        _server.Answer = _ => FakeShareServer.Json(HttpStatusCode.Accepted, "{\"id\":\"../../share\",\"poll\":\"p\",\"code\":\"1234\",\"expires_at\":\"2026-09-24T14:55:00Z\"}");
        var (started, failure, _) = await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None);
        Assert.Null(started);
        Assert.Equal(ShareFailure.Protocol, failure);

        var forged = new LoginStarted("../../share", "p", "1234", _now.AddMinutes(15));
        Assert.Equal(LoginPoll.Failed, (await Client.PollAsync(forged, _now, CancellationToken.None)).State);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task ATokenThatIsNotOneTheServerMakes_SignsNothingIn()
    {
        var (started, _, _) = await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None);
        _server.Answer = request => request.RequestUri!.AbsolutePath.EndsWith("/poll", StringComparison.Ordinal)
            ? FakeShareServer.Json(HttpStatusCode.OK, $"{{\"token\":\"not-a-token\",\"account\":\"{TestAccount.Id}\",\"email\":\"sam@acme.dev\"}}")
            : null;

        var (state, account, failure, _, _) = await Client.PollAsync(started!, _now, CancellationToken.None);

        Assert.Equal(LoginPoll.Failed, state);
        Assert.Null(account);
        Assert.Equal(ShareFailure.Protocol, failure);
    }

    [Fact]
    public async Task ARedirect_IsNotFollowed_OnAnyRoute()
    {
        _server.Answer = _ => Redirect();

        Assert.Equal(ShareFailure.Protocol, (await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None)).Failure);
        Assert.Equal(LoginPoll.Failed, (await Client.PollAsync(new LoginStarted("abc", "def", "1234", _now.AddMinutes(1)), _now, CancellationToken.None)).State);
        Assert.Equal(ShareFailure.Protocol, (await Client.ReadAsync(TestAccount.Token, CancellationToken.None)).Failure);
        Assert.Equal(ShareFailure.Protocol, await Client.SignOutAsync(TestAccount.Token, everywhere: true, CancellationToken.None));
        Assert.Equal(ShareFailure.Protocol, await Client.DeleteAsync(TestAccount.Token, CancellationToken.None));

        Assert.Equal(5, _server.Requests.Count);
        Assert.DoesNotContain(_server.Requests, request => request.Uri.Host == "evil.example");
    }

    [Fact]
    public void TheTransport_FollowsNoRedirect()
    {
        using var transport = ShareClient.CreateTransport();

        Assert.False(Assert.IsType<SocketsHttpHandler>(transport).AllowAutoRedirect);
    }

    [Fact]
    public async Task AnOversizedBody_IsRefused()
    {
        _server.Answer = _ => FakeShareServer.Json(HttpStatusCode.OK, "{\"email\":\"sam@acme.dev\",\"pad\":\"" + new string('x', ShareClient.MaximumResponseBytes) + "\"}");

        Assert.Equal(ShareFailure.Protocol, (await Client.ReadAsync(TestAccount.Token, CancellationToken.None)).Failure);
    }

    [Fact]
    public async Task Read_SaysWhatTheServiceHolds_OrThatTheTokenIsDead()
    {
        var (details, failure) = await Client.ReadAsync(TestAccount.Token, CancellationToken.None);
        Assert.Equal(ShareFailure.None, failure);
        Assert.Equal(TestAccount.Email, details!.Email);
        Assert.Contains($"Authorization: Bearer {TestAccount.Token}", _server.Requests[0].Headers, StringComparison.Ordinal);

        _server.Tokens.Clear();
        Assert.Equal(ShareFailure.AccountRequired, (await Client.ReadAsync(TestAccount.Token, CancellationToken.None)).Failure);
    }

    [Fact]
    public async Task SignOut_EndsThisToken_OrEveryToken_AndADeadTokenCountsAsDone()
    {
        const string other = "kpa_ICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA";
        _server.Tokens[other] = TestAccount.Id;

        Assert.Equal(ShareFailure.None, await Client.SignOutAsync(TestAccount.Token, everywhere: false, CancellationToken.None));
        Assert.Equal("https://api.keypaste.com/v1/account/token", _server.Requests[^1].Uri.ToString());
        Assert.Equal(other, Assert.Single(_server.Tokens).Key);

        Assert.Equal(ShareFailure.None, await Client.SignOutAsync(TestAccount.Token, everywhere: false, CancellationToken.None));

        Assert.Equal(ShareFailure.None, await Client.SignOutAsync(other, everywhere: true, CancellationToken.None));
        Assert.Equal("https://api.keypaste.com/v1/account/tokens", _server.Requests[^1].Uri.ToString());
        Assert.Equal(HttpMethod.Delete, _server.Requests[^1].Method);
        Assert.Empty(_server.Tokens);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, ShareFailure.Refused)]
    [InlineData(HttpStatusCode.TooManyRequests, ShareFailure.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ShareFailure.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, ShareFailure.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, ShareFailure.Protocol)]
    public async Task Login_MapsEachRefusal(HttpStatusCode status, ShareFailure expected)
    {
        _server.Answer = _ => FakeShareServer.Json(status, "{\"error\":\"that is not an address\"}");

        var (started, failure, message) = await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None);

        Assert.Null(started);
        Assert.Equal(expected, failure);
        Assert.Equal(
            status switch
            {
                HttpStatusCode.BadRequest => "api.keypaste.com refused the request: that is not an address",
                HttpStatusCode.TooManyRequests => AccountClient.TooManySignInEmails,
                _ => AccountClient.Describe(expected),
            },
            message);
    }

    /// <summary>A computer whose clock is hours off still gets the link's whole lifetime, counted from the service's own clock.</summary>
    [Fact]
    public async Task ALinksExpiry_IsCountedOnThisComputersClock()
    {
        _server.Now = _now - TimeSpan.FromHours(2);

        var (started, _, _) = await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None);

        Assert.Equal(_now.AddMinutes(15), started!.ExpiresAt);
    }

    private static HttpResponseMessage Started(string expiresAt, DateTimeOffset? date)
    {
        var answer = FakeShareServer.Json(HttpStatusCode.Accepted, $"{{\"id\":\"AAAAAAAAAAAAAAAAAAAAAA\",\"poll\":\"{new string('p', 43)}\",\"code\":\"1234\",\"expires_at\":\"{expiresAt}\"}}");
        answer.Headers.Date = date;
        return answer;
    }

    /// <summary>However wrong the service's clock or expiry, a link is waited on for at most 30 minutes, and one already past is not waited on.</summary>
    [Theory]
    [InlineData("9999-12-31T23:59:59Z", "2000-01-01T00:00:00Z", 30)]
    [InlineData("9999-12-31T23:59:59Z", null, 30)]
    [InlineData("0001-01-01T00:00:00Z", "9999-12-31T23:59:59Z", 0)]
    [InlineData("2000-01-01T00:00:00Z", null, 0)]
    [InlineData("2026-09-24T14:55:00Z", null, 15)]
    public async Task ALinksLifetime_IsCappedWhateverTheServiceSays(string expiresAt, string? date, int minutes)
    {
        _server.Answer = _ => Started(expiresAt, date is null ? null : DateTimeOffset.Parse(date, System.Globalization.CultureInfo.InvariantCulture));

        var (started, failure, _) = await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None);

        Assert.Equal(ShareFailure.None, failure);
        Assert.Equal(_now.AddMinutes(minutes), started!.ExpiresAt);
    }

    /// <summary>The service's per-minute limit and its mail caps answer 429 alike, and are told apart by what they say.</summary>
    [Theory]
    [InlineData("too many requests", AccountClient.TooManyRequests)]
    [InlineData("too many sign-in emails to this address", AccountClient.TooManySignInEmails)]
    [InlineData("too many sign-in emails from this connection today", AccountClient.TooManySignInEmails)]
    public async Task ALoginTurnedAway_SaysByWhichLimit(string error, string said)
    {
        _server.Answer = _ => FakeShareServer.Json(HttpStatusCode.TooManyRequests, $"{{\"error\":\"{error}\"}}");

        Assert.Equal(said, (await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None)).Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, ShareFailure.RateLimited, 60)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ShareFailure.Unavailable, null)]
    [InlineData(HttpStatusCode.InternalServerError, ShareFailure.Unavailable, null)]
    [InlineData(HttpStatusCode.BadGateway, ShareFailure.Unavailable, null)]
    [InlineData(HttpStatusCode.GatewayTimeout, ShareFailure.Unavailable, null)]
    public async Task APollTurnedAwayForNow_SaysWhyAndWhenToAskAgain(HttpStatusCode status, ShareFailure expected, int? seconds)
    {
        var (started, _, _) = await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None);
        _server.PollRefusals.Enqueue(status);

        var poll = await Client.PollAsync(started!, _now, CancellationToken.None);

        Assert.Equal(LoginPoll.Failed, poll.State);
        Assert.Equal(expected, poll.Failure);
        Assert.Equal(seconds is { } after ? TimeSpan.FromSeconds(after) : null, poll.RetryAfter);
        Assert.True(poll.Temporary);
    }

    [Fact]
    public async Task APollToARouteThatIsNotThere_IsFinal()
    {
        var (started, _, _) = await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None);
        _server.PollRefusals.Enqueue(HttpStatusCode.NotFound);

        var poll = await Client.PollAsync(started!, _now, CancellationToken.None);

        Assert.Equal(LoginPoll.Failed, poll.State);
        Assert.False(poll.Temporary);
    }

    [Fact]
    public void TooManyRequestsAnywhereButSigningIn_SaysSoWithoutNamingEmails()
    {
        Assert.Equal("api.keypaste.com has had too many requests from this address; try again in a minute", AccountClient.Describe(ShareFailure.RateLimited));
        Assert.DoesNotContain("email", AccountClient.Describe(ShareFailure.RateLimited), StringComparison.Ordinal);
    }

    /// <summary>The service keeps the address as it was first typed, and counts one account however it is cased.</summary>
    [Fact]
    public async Task TheAddress_KeepsTheCaseItWasFirstTypedIn()
    {
        _server.ConfirmAtOnce = true;

        var (first, _, _) = await Client.LoginAsync("New@Acme.Dev", _now, CancellationToken.None);
        var (_, signedIn, _, _, _) = await Client.PollAsync(first!, _now, CancellationToken.None);
        var (again, _, _) = await Client.LoginAsync("new@acme.dev", _now, CancellationToken.None);
        var (_, second, _, _, _) = await Client.PollAsync(again!, _now, CancellationToken.None);

        Assert.Equal("New@Acme.Dev", signedIn!.Email);
        Assert.Equal("New@Acme.Dev", second!.Email);
        Assert.Equal(signedIn.AccountId, second.AccountId);
    }

    [Fact]
    public void TheTransport_KeepsTheSystemsProxy()
    {
        using var transport = ShareClient.CreateTransport();

        Assert.True(Assert.IsType<SocketsHttpHandler>(transport).UseProxy);
    }

    [Fact]
    public async Task ANetworkFailure_IsNetwork()
    {
        _server.Unreachable = true;

        Assert.Equal(ShareFailure.Network, (await Client.LoginAsync("sam@acme.dev", _now, CancellationToken.None)).Failure);
        Assert.Equal("api.keypaste.com could not be reached", AccountClient.Describe(ShareFailure.Network));
    }
}
