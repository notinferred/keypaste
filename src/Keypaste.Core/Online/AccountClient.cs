#pragma warning disable RS0030 // The account client: one of the three routes to the network.
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Keypaste.Core.Online;

/// <summary>A sign-in the service has mailed a link for, which this computer polls until it is confirmed.</summary>
/// <param name="Id">The sign-in's id, which the poll's path names.</param>
/// <param name="Poll">The secret only this computer holds, which proves the poll is its own.</param>
/// <param name="Code">The 4 digits an older emailed page showed beside its Confirm, or empty where the service sends none; nothing here relies on it.</param>
/// <param name="ExpiresAt">When the link stops working, on this computer's clock: the lifetime the service gave, counted from when its answer arrived.</param>
public sealed record LoginStarted(string Id, string Poll, string Code, DateTimeOffset ExpiresAt)
{
    /// <inheritdoc/>
    public override string ToString() => $"LoginStarted {{ Id = {Id}, Poll = (redacted), Code = {Code}, ExpiresAt = {ExpiresAt:O} }}";
}

/// <summary>What a poll found.</summary>
public enum LoginPoll
{
    /// <summary>The link has not been confirmed yet.</summary>
    Waiting = 0,

    /// <summary>The link was confirmed, and the token came back, once.</summary>
    SignedIn = 1,

    /// <summary>The link expired, or its token was already taken.</summary>
    Expired = 2,

    /// <summary>The service could not be asked, or answered something else.</summary>
    Failed = 3,
}

/// <summary>What one poll found.</summary>
/// <param name="State">Waiting, signed in, expired or failed.</param>
/// <param name="Account">The account, when signed in.</param>
/// <param name="Failure">Why it failed, or <see cref="ShareFailure.None"/>.</param>
/// <param name="RetryAfter">How long the service asked to be left alone for, or null.</param>
/// <param name="Temporary">Whether asking again could get another answer: the service unreached, rate-limited or failing for a moment (5xx).</param>
public sealed record LoginPollAnswer(LoginPoll State, SignedInAccount? Account, ShareFailure Failure, TimeSpan? RetryAfter = null, bool Temporary = false);

/// <summary>What confirming a sign-in found.</summary>
public enum SignInConfirm
{
    /// <summary>Confirmed: the next poll collects the token.</summary>
    Confirmed = 0,

    /// <summary>The sign-in expired, was already collected, or the service never made it.</summary>
    Expired = 1,

    /// <summary>The code typed is not the one the emailed page shows.</summary>
    WrongCode = 2,

    /// <summary>The service could not be asked, or answered something else.</summary>
    Failed = 3,
}

/// <summary>What the service holds about the signed-in account.</summary>
/// <param name="Email">The address it signs in with.</param>
/// <param name="CreatedAt">When it was made.</param>
public sealed record AccountDetails(string Email, DateTimeOffset CreatedAt);

/// <summary>
/// Speaks <c>/v1/account</c> on keypaste's own service, and nowhere else: the token it carries is never sent to another origin.
/// </summary>
/// <remarks>
/// It sends what <see cref="ShareClient"/> sends, over the same kind of transport: no redirect is followed, so the token
/// reaches no origin a redirect names, and every answer is read to at most <see cref="ShareClient.MaximumResponseBytes"/>
/// within its timeout.
/// </remarks>
/// <param name="handler">The transport, owned by the caller, from <see cref="ShareClient.CreateTransport"/>.</param>
public sealed class AccountClient(HttpMessageHandler handler)
{
    private readonly HttpMessageHandler _handler = handler ?? throw new ArgumentNullException(nameof(handler));

    /// <summary>The one origin this client speaks to.</summary>
    public static Uri Endpoint => ShareEndpoint.Default;

    /// <summary>How long one exchange may take, from sending the request to reading the last body byte.</summary>
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>What a refused login says when the service has sent this address, or this computer, all the sign-in emails it may for now.</summary>
    public const string TooManySignInEmails = "too many sign-in emails were asked for; try again later";

    /// <summary>What a refused login says when the service's per-minute limit, not a mail cap, turned it away.</summary>
    public const string TooManyRequests = "too many requests; try again in a minute";

    /// <summary>The longest a sign-in link is waited on, whatever the service's clock and expiry say; the service gives 15 minutes.</summary>
    public static readonly TimeSpan LongestLink = TimeSpan.FromMinutes(30);

    // The body the service's per-minute limiter answers with; its mail caps name emails instead.
    private const string _limiterError = "too many requests";

    /// <summary>Asks the service to mail a sign-in link to <paramref name="email"/>.</summary>
    /// <param name="email">The address.</param>
    /// <param name="now">This computer's time, which the link's expiry is counted on, so a clock set wrong does not end the wait early.</param>
    /// <param name="ct">Cancels the request.</param>
    public async Task<(LoginStarted? Started, ShareFailure Failure, string Message)> LoginAsync(string email, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(email);

        using var request = Json(HttpMethod.Post, "/v1/account/login", json => json.WriteString("email", email));
        var answer = await ExchangeAsync(request, ct).ConfigureAwait(false);
        var (status, body, failure) = (answer.Status, answer.Body, answer.Failure);

        if (failure != ShareFailure.None)
        {
            return (null, failure, Describe(failure));
        }

        if (status != HttpStatusCode.Accepted)
        {
            var mapped = Map(status);
            return (null, mapped, mapped switch
            {
                ShareFailure.Refused => Refusal(body),
                ShareFailure.RateLimited => ShareClient.IsError(body, _limiterError) ? TooManyRequests : TooManySignInEmails,
                _ => Describe(mapped),
            });
        }

        var code = string.Empty;
        if (!ShareClient.TryRead(body, out var root)
            || !ShareClient.TryString(root, "id", out var id) || !IsId(id)
            || !ShareClient.TryString(root, "poll", out var poll) || !IsId(poll)
            || (root.TryGetProperty("code", out _) && (!ShareClient.TryString(root, "code", out code) || !IsCode(code)))
            || !ShareClient.TryTime(root, "expires_at", out var expires))
        {
            return (null, ShareFailure.Protocol, Describe(ShareFailure.Protocol));
        }

        // Counted on the service's own clock where it says what time it is, and never past LongestLink, so neither a clock set
        // wrong nor a bogus answer can keep this computer polling.
        var lifetime = expires - (answer.ServerTime ?? now);
        lifetime = lifetime < TimeSpan.Zero ? TimeSpan.Zero : lifetime > LongestLink ? LongestLink : lifetime;
        return (new LoginStarted(id, poll, code, now + lifetime), ShareFailure.None, string.Empty);
    }

    /// <summary>Asks once whether the link was confirmed; the service hands the token over on the first poll after it is, and never again.</summary>
    /// <param name="login">The sign-in <see cref="LoginAsync"/> started.</param>
    /// <param name="now">When this computer is signed in, should it be.</param>
    /// <param name="ct">Cancels the request.</param>
    public async Task<LoginPollAnswer> PollAsync(LoginStarted login, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(login);

        if (!IsId(login.Id))
        {
            return new LoginPollAnswer(LoginPoll.Failed, null, ShareFailure.Refused);
        }

        using var request = Json(HttpMethod.Post, $"/v1/account/login/{login.Id}/poll", json => json.WriteString("poll", login.Poll));
        var answer = await ExchangeAsync(request, ct).ConfigureAwait(false);
        var (status, body, failure) = (answer.Status, answer.Body, answer.Failure);

        if (failure != ShareFailure.None)
        {
            return new LoginPollAnswer(LoginPoll.Failed, null, failure, Temporary: failure == ShareFailure.Network);
        }

        switch (status)
        {
            case HttpStatusCode.Accepted:
                return new LoginPollAnswer(LoginPoll.Waiting, null, ShareFailure.None);

            case HttpStatusCode.Gone:
                return new LoginPollAnswer(LoginPoll.Expired, null, ShareFailure.None);

            case HttpStatusCode.OK:
                if (!ShareClient.TryRead(body, out var root)
                    || !ShareClient.TryString(root, "token", out var token) || !AccountStore.IsToken(token)
                    || !ShareClient.TryString(root, "account", out var account) || !Guid.TryParse(account, out _)
                    || !ShareClient.TryString(root, "email", out var email) || !AccountStore.IsEmail(email))
                {
                    return new LoginPollAnswer(LoginPoll.Failed, null, ShareFailure.Protocol);
                }

                return new LoginPollAnswer(LoginPoll.SignedIn, new SignedInAccount(account, email, token, now), ShareFailure.None);

            case HttpStatusCode.TooManyRequests:
            case HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout:
                return new LoginPollAnswer(
                    LoginPoll.Failed,
                    null,
                    status == HttpStatusCode.TooManyRequests ? ShareFailure.RateLimited : ShareFailure.Unavailable,
                    answer.RetryAfter,
                    Temporary: true);

            default:
                return new LoginPollAnswer(LoginPoll.Failed, null, Map(status));
        }
    }

    /// <summary>
    /// Confirms a sign-in with the emailed link keypaste was handed, so the next poll collects the token. Only the computer
    /// that asked for the sign-in calls this: its caller matches the link's id to a sign-in it keeps first.
    /// </summary>
    /// <param name="id">The link's <c>l</c>.</param>
    /// <param name="secret">The link's <c>c</c>.</param>
    /// <param name="ct">Cancels the request.</param>
    public async Task<(SignInConfirm Answer, ShareFailure Failure)> ConfirmLinkAsync(string id, string secret, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(secret);

        if (!IsId(id) || !IsId(secret))
        {
            return (SignInConfirm.Expired, ShareFailure.None);
        }

        using var request = Json(HttpMethod.Post, "/v1/account/confirm", json =>
        {
            json.WriteString("l", id);
            json.WriteString("c", secret);
        });
        var (status, _, failure, _) = await SendAsync(request, ct).ConfigureAwait(false);

        return failure != ShareFailure.None ? (SignInConfirm.Failed, failure)
            : status switch
            {
                HttpStatusCode.NoContent or HttpStatusCode.OK => (SignInConfirm.Confirmed, ShareFailure.None),
                HttpStatusCode.Gone => (SignInConfirm.Expired, ShareFailure.None),
                _ => (SignInConfirm.Failed, Map(status)),
            };
    }

    /// <summary>Confirms a sign-in this computer started with the code the emailed page shows, typed here; the poll secret proves it is this computer's.</summary>
    /// <param name="login">The sign-in <see cref="LoginAsync"/> started on this computer.</param>
    /// <param name="code">The code, <see cref="AccountSignIn.CodeLength"/> digits.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The answer, the failure, and how many more codes may be tried after a wrong one, or null.</returns>
    public async Task<(SignInConfirm Answer, ShareFailure Failure, int? AttemptsLeft)> ConfirmCodeAsync(LoginStarted login, string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(login);
        ArgumentNullException.ThrowIfNull(code);

        if (!IsId(login.Id))
        {
            return (SignInConfirm.Failed, ShareFailure.Refused, null);
        }

        using var request = Json(HttpMethod.Post, $"/v1/account/login/{login.Id}/code", json =>
        {
            json.WriteString("poll", login.Poll);
            json.WriteString("code", code);
        });
        var (status, body, failure, _) = await SendAsync(request, ct).ConfigureAwait(false);

        if (failure != ShareFailure.None)
        {
            return (SignInConfirm.Failed, failure, null);
        }

        switch (status)
        {
            case HttpStatusCode.NoContent or HttpStatusCode.OK:
                return (SignInConfirm.Confirmed, ShareFailure.None, null);
            case HttpStatusCode.Gone:
                return (SignInConfirm.Expired, ShareFailure.None, null);
            case HttpStatusCode.UnprocessableEntity when ShareClient.IsError(body, WrongCodeError):
                int? left = ShareClient.TryRead(body, out var root) && root.TryGetProperty("attempts_left", out var attempts) && attempts.TryGetInt32(out var n) && n >= 0 ? n : null;
                return (SignInConfirm.WrongCode, ShareFailure.None, left);
            default:
                return (SignInConfirm.Failed, Map(status), null);
        }
    }

    /// <summary>The <c>error</c> the service answers a typed code with when it is not the page's.</summary>
    internal const string WrongCodeError = "wrong_code";

    /// <summary>What the service holds about the account <paramref name="token"/> signs in to; <see cref="ShareFailure.AccountRequired"/> when it no longer takes the token.</summary>
    public async Task<(AccountDetails? Details, ShareFailure Failure)> ReadAsync(string token, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(token);

        using var request = Bearer(HttpMethod.Get, "/v1/account", token);
        var (status, body, failure, _) = await SendAsync(request, ct).ConfigureAwait(false);

        if (failure != ShareFailure.None)
        {
            return (null, failure);
        }

        if (status != HttpStatusCode.OK)
        {
            return (null, Map(status));
        }

        if (!ShareClient.TryRead(body, out var root)
            || !ShareClient.TryString(root, "email", out var email) || !AccountStore.IsEmail(email)
            || !ShareClient.TryTime(root, "created_at", out var created))
        {
            return (null, ShareFailure.Protocol);
        }

        return (new AccountDetails(email, created), ShareFailure.None);
    }

    /// <summary>Ends <paramref name="token"/>, or with <paramref name="everywhere"/> every token of its account; a token already ended counts as done.</summary>
    public async Task<ShareFailure> SignOutAsync(string token, bool everywhere, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(token);

        using var request = Bearer(HttpMethod.Delete, everywhere ? "/v1/account/tokens" : "/v1/account/token", token);
        var (status, _, failure, _) = await SendAsync(request, ct).ConfigureAwait(false);

        return failure != ShareFailure.None ? failure
            : status is HttpStatusCode.NoContent or HttpStatusCode.Unauthorized ? ShareFailure.None
            : Map(status);
    }

    /// <summary>Deletes the account, its tokens and its live links; <see cref="ShareFailure.AccountRequired"/> when the service no longer takes the token.</summary>
    public async Task<ShareFailure> DeleteAsync(string token, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(token);

        using var request = Bearer(HttpMethod.Delete, "/v1/account", token);
        var (status, _, failure, _) = await SendAsync(request, ct).ConfigureAwait(false);

        return failure != ShareFailure.None ? failure
            : status == HttpStatusCode.NoContent ? ShareFailure.None
            : Map(status);
    }

    /// <summary>The sentence a front end shows for a failure.</summary>
    public static string Describe(ShareFailure failure) => failure switch
    {
        ShareFailure.None => string.Empty,
        ShareFailure.Unavailable => $"{Endpoint.Host} is not taking sign-ins right now",
        ShareFailure.Refused => $"{Endpoint.Host} refused the request",
        ShareFailure.RateLimited => $"{Endpoint.Host} has had too many requests from this address; try again in a minute",
        ShareFailure.Network => $"{Endpoint.Host} could not be reached",
        ShareFailure.AccountRequired => "this computer's sign-in has ended; sign in again",
        _ => $"{Endpoint.Host} answered something keypaste does not understand",
    };

    /// <summary>Whether a value the service made may stand in a path or body: base64url or a UUID, at most 64 characters.</summary>
    internal static bool IsId(string value) => AccountStore.IsServiceValue(value);

    private static bool IsCode(string value) => value.Length == 4 && value.All(char.IsAsciiDigit);

    private static HttpRequestMessage Json(HttpMethod method, string path, Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            write(json);
            json.WriteEndObject();
        }

        var request = ShareClient.NewRequest(Endpoint, method, path);
        request.Content = new ByteArrayContent(buffer.ToArray());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return request;
    }

    private static HttpRequestMessage Bearer(HttpMethod method, string path, string token)
    {
        var request = ShareClient.NewRequest(Endpoint, method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private Task<(HttpStatusCode Status, byte[] Body, ShareFailure Failure, bool Gone)> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        ShareClient.SendAsync(_handler, request, Timeout, TimeProvider.System, ct);

    private Task<ShareClient.Answer> ExchangeAsync(HttpRequestMessage request, CancellationToken ct) =>
        ShareClient.ExchangeAsync(_handler, request, Timeout, TimeProvider.System, ct);

    private static ShareFailure Map(HttpStatusCode status) => status switch
    {
        HttpStatusCode.BadRequest or HttpStatusCode.Forbidden => ShareFailure.Refused,
        HttpStatusCode.Unauthorized => ShareFailure.AccountRequired,
        HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable => ShareFailure.Unavailable,
        HttpStatusCode.TooManyRequests => ShareFailure.RateLimited,
        _ => ShareFailure.Protocol,
    };

    private static string Refusal(byte[] body) =>
        ShareClient.TryRead(body, out var root) && ShareClient.TryString(root, "error", out var error)
            ? $"{Endpoint.Host} refused the request: " + EntryNameSanitizer.SanitizeProse(error, 200).Text
            : Describe(ShareFailure.Refused);
}
