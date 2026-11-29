#pragma warning disable RS0030 // The account client: one of the three routes to the network.
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Keypaste.Core.Sharing;

namespace Keypaste.Core.Account;

/// <summary>A sign-in the service has mailed a link for, which this computer polls until it is confirmed.</summary>
/// <param name="Id">The sign-in's id, which the poll's path names.</param>
/// <param name="Poll">The secret only this computer holds, which proves the poll is its own.</param>
/// <param name="Code">The 4 digits the emailed page shows, which the person checks against this computer's.</param>
/// <param name="ExpiresAt">When the link stops working.</param>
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
public sealed partial class AccountClient(HttpMessageHandler handler)
{
    private readonly HttpMessageHandler _handler = handler ?? throw new ArgumentNullException(nameof(handler));

    /// <summary>The one origin this client speaks to.</summary>
    public static Uri Endpoint => ShareEndpoint.Default;

    /// <summary>How long one exchange may take, from sending the request to reading the last body byte.</summary>
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Asks the service to mail a sign-in link to <paramref name="email"/>.</summary>
    public async Task<(LoginStarted? Started, ShareFailure Failure, string Message)> LoginAsync(string email, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(email);

        using var request = Json(HttpMethod.Post, "/v1/account/login", json => json.WriteString("email", email));
        var (status, body, failure, _) = await SendAsync(request, ct).ConfigureAwait(false);

        if (failure != ShareFailure.None)
        {
            return (null, failure, Describe(failure));
        }

        if (status != HttpStatusCode.Accepted)
        {
            var mapped = Map(status);
            return (null, mapped, mapped == ShareFailure.Refused ? Refusal(body) : Describe(mapped));
        }

        if (!ShareClient.TryRead(body, out var root)
            || !ShareClient.TryString(root, "id", out var id) || !IsId(id)
            || !ShareClient.TryString(root, "poll", out var poll) || !IsId(poll)
            || !ShareClient.TryString(root, "code", out var code) || !IsCode(code)
            || !ShareClient.TryTime(root, "expires_at", out var expires))
        {
            return (null, ShareFailure.Protocol, Describe(ShareFailure.Protocol));
        }

        return (new LoginStarted(id, poll, code, expires), ShareFailure.None, string.Empty);
    }

    /// <summary>Asks once whether the link was confirmed; the service hands the token over on the first poll after it is, and never again.</summary>
    /// <param name="login">The sign-in <see cref="LoginAsync"/> started.</param>
    /// <param name="now">When this computer is signed in, should it be.</param>
    /// <param name="ct">Cancels the request.</param>
    public async Task<(LoginPoll State, SignedInAccount? Account, ShareFailure Failure)> PollAsync(LoginStarted login, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(login);

        if (!IsId(login.Id))
        {
            return (LoginPoll.Failed, null, ShareFailure.Refused);
        }

        using var request = Json(HttpMethod.Post, $"/v1/account/login/{login.Id}/poll", json => json.WriteString("poll", login.Poll));
        var (status, body, failure, _) = await SendAsync(request, ct).ConfigureAwait(false);

        if (failure != ShareFailure.None)
        {
            return (LoginPoll.Failed, null, failure);
        }

        switch (status)
        {
            case HttpStatusCode.Accepted:
                return (LoginPoll.Waiting, null, ShareFailure.None);

            case HttpStatusCode.Gone:
                return (LoginPoll.Expired, null, ShareFailure.None);

            case HttpStatusCode.OK:
                if (!ShareClient.TryRead(body, out var root)
                    || !ShareClient.TryString(root, "token", out var token) || !AccountStore.IsToken(token)
                    || !ShareClient.TryString(root, "account", out var account) || !Guid.TryParse(account, out _)
                    || !ShareClient.TryString(root, "email", out var email) || !AccountStore.IsEmail(email))
                {
                    return (LoginPoll.Failed, null, ShareFailure.Protocol);
                }

                return (LoginPoll.SignedIn, new SignedInAccount(account, email, token, now), ShareFailure.None);

            default:
                return (LoginPoll.Failed, null, Map(status));
        }
    }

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
        ShareFailure.RateLimited => "too many sign-in emails were asked for; try again later",
        ShareFailure.Network => $"{Endpoint.Host} could not be reached",
        ShareFailure.AccountRequired => "this computer's sign-in has ended; sign in again",
        _ => $"{Endpoint.Host} answered something keypaste does not understand",
    };

    /// <summary>Whether a value the service made may stand in a path or body: base64url or a UUID, at most 64 characters.</summary>
    internal static bool IsId(string value) => IdShape().IsMatch(value);

    private static bool IsCode(string value) => value.Length == 4 && value.All(char.IsAsciiDigit);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdShape();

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
        ShareClient.SendAsync(_handler, request, Timeout, ct);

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
