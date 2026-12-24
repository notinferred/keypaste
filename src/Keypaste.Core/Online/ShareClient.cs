#pragma warning disable RS0030 // The share client: one of the three routes to the network.
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Keypaste.Core.Online;

/// <summary>Why the share server did not do what was asked.</summary>
public enum ShareFailure
{
    /// <summary>It did.</summary>
    None = 0,

    /// <summary>Sharing is switched off or has no store behind it.</summary>
    Unavailable = 1,

    /// <summary>The server refused the request as malformed, or keypaste refused it before asking.</summary>
    Refused = 2,

    /// <summary>What would be shared is over the size limit.</summary>
    TooLarge = 3,

    /// <summary>Too many requests from this address in the last minute.</summary>
    RateLimited = 4,

    /// <summary>The server could not be reached, or did not answer in time.</summary>
    Network = 5,

    /// <summary>The server answered something keypaste does not understand, including a redirect.</summary>
    Protocol = 6,

    /// <summary>keypaste.com makes links only for a signed-in keypaste account, and this computer has none, or one the service no longer takes.</summary>
    AccountRequired = 7,

    /// <summary>The share no longer opens: its views were spent, it expired or it was revoked, which the server tells apart for nobody.</summary>
    Gone = 8,

    /// <summary>Offline mode is on, so nothing was asked, or the request was ended as it was turned on.</summary>
    Offline = 9,
}

/// <summary>A share the server accepted.</summary>
/// <param name="Id">Its server-made id.</param>
/// <param name="ExpiresAt">When the server stops serving it.</param>
public sealed record ShareCreated(string Id, DateTimeOffset ExpiresAt);

/// <summary>
/// What the server says about a share without spending a view: whether it opens, how often and until when. For a share this
/// app made, nothing more, since who sent it and the passphrase check come with an open, so a held link cannot test
/// passphrase guesses for free (THREATS T-33); a share keypaste 1.0.0 made still carries its check here.
/// </summary>
/// <param name="Exists">Whether it still opens. False for opened, expired and revoked alike.</param>
/// <param name="ViewsLeft">Views left, when it exists.</param>
/// <param name="ExpiresAt">When it expires, when it exists.</param>
/// <param name="Check">
/// The envelope's key derivation and check without its ciphertext, which <see cref="ShareCrypto.TryCheck"/> tells a wrong
/// passphrase from before a view is spent, or null where the server sends none, as for a share this app made.
/// </param>
public sealed record ShareStatus(bool Exists, int ViewsLeft, DateTimeOffset? ExpiresAt, string? Check = null)
{
    /// <summary>Whether opening it needs a passphrase, as the check's key derivation says; false where there is no check.</summary>
    public bool NeedsPassphrase { get; init; }
}

/// <summary>What the server spent a view on: the envelope, who made the share as it attests, and how often it still opens.</summary>
/// <param name="Envelope">The envelope, which only the link's key decrypts, its passphrase check inside.</param>
/// <param name="SharedBy">The sender's keypaste account address, or null where the server does not say.</param>
/// <param name="ViewsLeft">How many more times it opens, or null where the server does not say.</param>
public sealed record ShareEnvelope(string Envelope, string? SharedBy, int? ViewsLeft = null);

/// <summary>One time a share was opened, as the server recorded it for its sender.</summary>
/// <param name="At">When it was opened.</param>
/// <param name="By">The keypaste account address the recipient opened it as, or null when they were not signed in.</param>
public sealed record ShareOpenReceipt(DateTimeOffset At, string? By);

/// <summary>Speaks <c>/v1/share</c> on one endpoint. It never sends a key or a plaintext byte, and opening a share asks only for its envelope.</summary>
/// <remarks>
/// The handler is the caller's, with redirects off: a redirect is answered as
/// <see cref="ShareFailure.Protocol"/> rather than followed, so an envelope and a revoke token
/// only ever reach the origin the person chose.
/// </remarks>
/// <param name="handler">The transport, owned by the caller.</param>
/// <param name="endpoint">The origin to speak to.</param>
public sealed class ShareClient(HttpMessageHandler handler, Uri endpoint)
{
    /// <summary>The largest response body read.</summary>
    internal const int MaximumResponseBytes = 64 * 1024;

    // The share service sets this on the 404 of a lookup that found no live share, and on no other answer.
    private const string _goneHeader = "x-keypaste-share";
    private const string _goneMark = "gone";

    // Tells the service this app asks for a passphrase after opening. A share made with it withholds its sender and check
    // until an open, and its passphrase share is refused unspent to an open without it, since keypaste 1.0.0 read the check
    // from the status and would open without asking; a share made without it, as 1.0.0 makes them, keeps its old answers.
    private const string _checkHeader = "x-keypaste-share-check";
    private const string _checksAfterOpen = "after-open";

    private readonly HttpMessageHandler _handler = handler ?? throw new ArgumentNullException(nameof(handler));

    private readonly Uri _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));

    /// <summary>Whether this client speaks to keypaste's own share service, the only one a keypaste account's token is sent to.</summary>
    public bool IsDefaultEndpoint => ShareEndpoint.IsDefault(_endpoint);

    /// <summary>The origin this client speaks to, as a share's record keeps it: scheme, host and any port.</summary>
    public string Origin => _endpoint.GetLeftPart(UriPartial.Authority);

    /// <summary>The link a recipient opens for a share made here.</summary>
    /// <param name="id">The share's ID.</param>
    /// <param name="key">The key that opens it, which the link carries after its fragment mark.</param>
    /// <returns>The link.</returns>
    public string LinkTo(string id, string key) => ShareLink.Format(_endpoint, id, key);

    /// <summary>How long one exchange may take, from sending the request to reading the last body byte.</summary>
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The clock <see cref="Timeout"/> runs on; the transport's own connect timeout runs on the system's.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The transport every front end speaks to a share server over, owned and disposed by the caller; a connection gets 10 seconds.</summary>
    /// <param name="internet">The program's way to the internet.</param>
    public static HttpMessageHandler CreateTransport(InternetAccess internet)
    {
        ArgumentNullException.ThrowIfNull(internet);
        return internet.Transport(TimeSpan.FromSeconds(10));
    }

    /// <summary>A client for another endpoint over the same transport.</summary>
    public ShareClient WithEndpoint(Uri other) => new(_handler, other) { Timeout = Timeout, Clock = Clock };

    /// <summary>Uploads an envelope.</summary>
    /// <param name="envelope">The sealed envelope.</param>
    /// <param name="views">How many times it may be opened.</param>
    /// <param name="ttlSeconds">How long it may be opened for.</param>
    /// <param name="revokeSha256Hex">The lowercase hex SHA-256 of the revoke token.</param>
    /// <param name="accountToken">The keypaste account's token, sent only to <see cref="ShareEndpoint.Default"/>; any other endpoint never sees it.</param>
    /// <param name="ct">Cancels the request.</param>
    public async Task<(ShareCreated? Created, ShareFailure Failure, string Message)> CreateAsync(
        string envelope, int views, int ttlSeconds, string revokeSha256Hex, string? accountToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(revokeSha256Hex);

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WritePropertyName("envelope");
            json.WriteRawValue(envelope);
            json.WriteNumber("views", views);
            json.WriteNumber("ttl_seconds", ttlSeconds);
            json.WriteString("revoke_sha256", revokeSha256Hex);
            json.WriteEndObject();
        }

        using var request = Request(HttpMethod.Post, "/v1/share");
        request.Content = new ByteArrayContent(buffer.ToArray());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add(_checkHeader, _checksAfterOpen);
        if (accountToken is not null && IsDefaultEndpoint)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accountToken);
        }

        var (status, body, failure, _) = await SendAsync(request, ct).ConfigureAwait(false);
        if (failure != ShareFailure.None)
        {
            return (null, failure, Describe(failure));
        }

        if (status == HttpStatusCode.Unauthorized && IsDefaultEndpoint)
        {
            return (null, ShareFailure.AccountRequired, Describe(ShareFailure.AccountRequired));
        }

        if (status != HttpStatusCode.Created)
        {
            var mapped = Map(status);
            return (null, mapped, mapped switch
            {
                ShareFailure.Refused => Refusal(body),
                ShareFailure.RateLimited when IsError(body, "quota") => QuotaReached,
                _ => Describe(mapped),
            });
        }

        if (!TryRead(body, out var root)
            || !TryString(root, "id", out var id) || !ShareLink.IsId(id)
            || !TryTime(root, "expires_at", out var expires))
        {
            return (null, ShareFailure.Protocol, Describe(ShareFailure.Protocol));
        }

        return (new ShareCreated(id, expires), ShareFailure.None, string.Empty);
    }

    /// <summary>Asks whether a share still opens. Spends no view.</summary>
    public async Task<(ShareStatus? Status, ShareFailure Failure)> StatusAsync(string id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(id);

        if (!ShareLink.IsId(id))
        {
            return (null, ShareFailure.Refused);
        }

        using var request = Request(HttpMethod.Get, "/v1/share/" + id);
        var (status, body, failure, gone) = await SendAsync(request, ct).ConfigureAwait(false);

        if (failure != ShareFailure.None)
        {
            return (null, failure);
        }

        if (gone)
        {
            return (new ShareStatus(false, 0, null), ShareFailure.None);
        }

        if (status != HttpStatusCode.OK)
        {
            return (null, Map(status));
        }

        if (!TryRead(body, out var root)
            || !root.TryGetProperty("views_left", out var views) || !views.TryGetInt32(out var left) || left < 0
            || !TryTime(root, "expires_at", out var expires))
        {
            return (null, ShareFailure.Protocol);
        }

        var check = CheckOf(root);
        return (new ShareStatus(true, left, expires, check)
        {
            NeedsPassphrase = check is not null && root.GetProperty("kdf").ValueKind == JsonValueKind.Object,
        }, ShareFailure.None);
    }

    /// <summary>Opens a share: the server spends one of its views and answers its envelope, which only the link's key decrypts.</summary>
    /// <param name="id">The share's id.</param>
    /// <param name="accountToken">The recipient's keypaste account token, which tells the sender who opened it; sent only to <see cref="ShareEndpoint.Default"/>.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>
    /// The envelope, or null with <see cref="ShareFailure.Gone"/> where the share no longer opens, or with
    /// <see cref="ShareFailure.AccountRequired"/> where the server refused the token and spent no view.
    /// </returns>
    public async Task<(ShareEnvelope? Opened, ShareFailure Failure)> OpenAsync(string id, string? accountToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(id);

        if (!ShareLink.IsId(id))
        {
            return (null, ShareFailure.Refused);
        }

        using var request = Request(HttpMethod.Post, "/v1/share/" + id + "/open");
        request.Headers.Add(_checkHeader, _checksAfterOpen);
        var sendsToken = accountToken is not null && IsDefaultEndpoint;
        if (sendsToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accountToken);
        }

        var (status, body, failure, gone) = await SendAsync(request, ct).ConfigureAwait(false);

        if (failure != ShareFailure.None)
        {
            return (null, failure);
        }

        if (gone)
        {
            return (null, ShareFailure.Gone);
        }

        if (status == HttpStatusCode.Unauthorized && sendsToken)
        {
            return (null, ShareFailure.AccountRequired);
        }

        if (status != HttpStatusCode.OK)
        {
            return (null, Map(status));
        }

        if (!TryRead(body, out var root) || !root.TryGetProperty("envelope", out var envelope) || envelope.ValueKind != JsonValueKind.Object)
        {
            return (null, ShareFailure.Protocol);
        }

        int? viewsLeft = root.TryGetProperty("views_left", out var views) && views.TryGetInt32(out var left) && left >= 0 ? left : null;
        return (new ShareEnvelope(envelope.GetRawText(), AddressOf(root, "shared_by"), viewsLeft), ShareFailure.None);
    }

    /// <summary>Asks when a share was opened and by whom, as the server keeps it for 30 days for whoever holds the revoke token.</summary>
    /// <param name="id">The share's id.</param>
    /// <param name="revokeToken">The token its sender holds to revoke it.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>Every open, oldest first, or null with the failure where the server has no receipt or does not keep them.</returns>
    public async Task<(IReadOnlyList<ShareOpenReceipt>? Opens, ShareFailure Failure)> ReceiptAsync(string id, string revokeToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(revokeToken);

        if (!ShareLink.IsId(id))
        {
            return (null, ShareFailure.Refused);
        }

        using var request = Request(HttpMethod.Get, "/v1/share/" + id + "/receipt");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", revokeToken);

        var (status, body, failure, _) = await SendAsync(request, ct).ConfigureAwait(false);

        if (failure != ShareFailure.None)
        {
            return (null, failure);
        }

        if (status != HttpStatusCode.OK)
        {
            return (null, Map(status));
        }

        if (!TryRead(body, out var root) || !root.TryGetProperty("opened", out var opened) || opened.ValueKind != JsonValueKind.Array)
        {
            return (null, ShareFailure.Protocol);
        }

        List<ShareOpenReceipt> opens = [];
        foreach (var open in opened.EnumerateArray())
        {
            // An address that does not read as one is not shown as "not signed in", which would say something the server did not.
            if (open.ValueKind != JsonValueKind.Object || !TryTime(open, "at", out var at)
                || (open.TryGetProperty("by", out var by) && by.ValueKind != JsonValueKind.Null && AddressOf(open, "by") is null))
            {
                return (null, ShareFailure.Protocol);
            }

            opens.Add(new ShareOpenReceipt(at, AddressOf(open, "by")));
        }

        return ([.. opens.OrderBy(open => open.At)], ShareFailure.None);
    }

    /// <summary>A keypaste account address the server named, or null where it named none or something that does not read as one whole.</summary>
    private static string? AddressOf(JsonElement root, string name) =>
        TryString(root, name, out var address) && AccountStore.IsEmail(address) && !EntryNameSanitizer.SanitizeProse(address, AccountStore.MaximumEmailLength).WasAltered
            ? address
            : null;

    /// <summary>The status answer's key derivation and check as an envelope without ciphertext, or null when it carries none whole.</summary>
    private static string? CheckOf(JsonElement root)
    {
        if (!root.TryGetProperty("kdf", out var kdf) || kdf.ValueKind is not (JsonValueKind.Null or JsonValueKind.Object)
            || !TryString(root, "check_iv", out var checkIv) || !TryString(root, "check", out var check))
        {
            return null;
        }

        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("v", 1);
            json.WriteString("alg", "A256GCM");
            json.WritePropertyName("kdf");
            kdf.WriteTo(json);
            json.WriteString("check_iv", checkIv);
            json.WriteString("check", check);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Revokes a share. A share the server says it no longer has counts as revoked; any other 404,
    /// such as a switched-off or misrouted API, does not, so the revoke token is kept.
    /// </summary>
    public async Task<ShareFailure> RevokeAsync(string id, string revokeToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(revokeToken);

        if (!ShareLink.IsId(id))
        {
            return ShareFailure.Refused;
        }

        using var request = Request(HttpMethod.Delete, "/v1/share/" + id);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", revokeToken);

        var (status, _, failure, gone) = await SendAsync(request, ct).ConfigureAwait(false);

        return failure != ShareFailure.None ? failure
            : status == HttpStatusCode.NoContent || gone ? ShareFailure.None
            : Map(status);
    }

    /// <summary>The sentence a front end shows for a failure.</summary>
    public string Describe(ShareFailure failure) => failure switch
    {
        ShareFailure.None => string.Empty,
        ShareFailure.Unavailable => $"{Server} is not accepting shares right now",
        ShareFailure.Refused => $"{Server} refused the request",
        ShareFailure.TooLarge => "what would be shared is too large",
        ShareFailure.RateLimited => "too many share requests from this address; try again in a minute",
        ShareFailure.Network => $"{Server} could not be reached",
        ShareFailure.AccountRequired => AccountRequiredMessage,
        ShareFailure.Gone => GoneMessage,
        ShareFailure.Offline => InternetAccess.OfflineMessage,
        _ => $"{Server} answered something keypaste does not understand",
    };

    /// <summary>What a front end says when a link on keypaste.com needs a keypaste account this computer is not signed in to.</summary>
    public const string AccountRequiredMessage = "sharing to keypaste.com needs a free keypaste account; run `keypaste account login`";

    /// <summary>What a front end says of a link that no longer opens.</summary>
    public const string GoneMessage = "this link no longer opens: it was opened as many times as it allows, it expired, or its sender revoked it";

    /// <summary>What a front end says once the account has made as many links as the service allows in a day.</summary>
    public const string QuotaReached = "this keypaste account has made as many share links as it may today; try again tomorrow";

    private string Server => IsDefaultEndpoint ? _endpoint.Host : _endpoint.Authority;

    private HttpRequestMessage Request(HttpMethod method, string path) => NewRequest(_endpoint, method, path);

    private Task<(HttpStatusCode Status, byte[] Body, ShareFailure Failure, bool Gone)> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        SendAsync(_handler, request, Timeout, Clock, ct);

    /// <summary>A request to <paramref name="endpoint"/> naming keypaste's version as its agent, and nothing else about this computer.</summary>
    internal static HttpRequestMessage NewRequest(Uri endpoint, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(endpoint, path));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("keypaste", UserAgentVersion()));
        return request;
    }

    /// <summary>What <see cref="ExchangeAsync"/> read of one answer.</summary>
    /// <param name="Status">The status.</param>
    /// <param name="Body">At most <see cref="MaximumResponseBytes"/> of the body, or none on a failure.</param>
    /// <param name="Failure">Why the answer could not be read, or <see cref="ShareFailure.None"/>.</param>
    /// <param name="Gone">Whether it is the share service's 404 for a share it no longer has.</param>
    /// <param name="RetryAfter">How long the server asked to be left alone for, as <c>Retry-After</c> said in seconds, or null.</param>
    /// <param name="ServerTime">The server's clock, as <c>Date</c> said it, or null.</param>
    internal sealed record Answer(HttpStatusCode Status, byte[] Body, ShareFailure Failure, bool Gone, TimeSpan? RetryAfter, DateTimeOffset? ServerTime);

    /// <summary>
    /// Sends one request and reads at most <see cref="MaximumResponseBytes"/> of its answer within <paramref name="timeout"/> on <paramref name="clock"/>.
    /// A redirect, or a longer body, is <see cref="ShareFailure.Protocol"/>; a lost connection or the timeout is <see cref="ShareFailure.Network"/>.
    /// </summary>
    internal static async Task<(HttpStatusCode Status, byte[] Body, ShareFailure Failure, bool Gone)> SendAsync(
        HttpMessageHandler handler, HttpRequestMessage request, TimeSpan timeout, TimeProvider clock, CancellationToken ct)
    {
        var answer = await ExchangeAsync(handler, request, timeout, clock, ct).ConfigureAwait(false);
        return (answer.Status, answer.Body, answer.Failure, answer.Gone);
    }

    /// <summary>As <see cref="SendAsync(HttpMessageHandler, HttpRequestMessage, TimeSpan, TimeProvider, CancellationToken)"/>, with the headers that say when to ask again and what time the server has.</summary>
    internal static async Task<Answer> ExchangeAsync(HttpMessageHandler handler, HttpRequestMessage request, TimeSpan timeout, TimeProvider clock, CancellationToken ct)
    {
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

        // HttpClient.Timeout stops at the headers under ResponseHeadersRead; this one also bounds the body.
        using var bound = new CancellationTokenSource(timeout, clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, bound.Token);
        var token = deadline.Token;

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

            var retryAfter = response.Headers.RetryAfter?.Delta is { } delta && delta >= TimeSpan.Zero ? delta : (TimeSpan?)null;
            var serverTime = response.Headers.Date;

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                return new Answer(response.StatusCode, [], ShareFailure.Protocol, false, null, null);
            }

            if (response.Content.Headers.ContentLength > MaximumResponseBytes)
            {
                return new Answer(response.StatusCode, [], ShareFailure.Protocol, false, null, null);
            }

            var gone = response.StatusCode == HttpStatusCode.NotFound
                && response.Headers.TryGetValues(_goneHeader, out var marks)
                && marks.Contains(_goneMark, StringComparer.Ordinal);

            var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var body = new byte[MaximumResponseBytes + 1];
                var read = 0;
                int last;
                while (read < body.Length && (last = await stream.ReadAsync(body.AsMemory(read), token).ConfigureAwait(false)) > 0)
                {
                    read += last;
                }

                return read > MaximumResponseBytes
                    ? new Answer(response.StatusCode, [], ShareFailure.Protocol, false, null, null)
                    : new Answer(response.StatusCode, body[..read], ShareFailure.None, gone, retryAfter, serverTime);
            }
        }
        catch (OfflineException)
        {
            return new Answer(default, [], ShareFailure.Offline, false, null, null);
        }
        // A transport closed meanwhile reaches nothing, so its request fails as one that found no network does.
        catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException
                                       || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new Answer(default, [], ShareFailure.Network, false, null, null);
        }
    }

    private static ShareFailure Map(HttpStatusCode status) => status switch
    {
        HttpStatusCode.BadRequest or HttpStatusCode.Forbidden => ShareFailure.Refused,
        HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable => ShareFailure.Unavailable,
        HttpStatusCode.RequestEntityTooLarge => ShareFailure.TooLarge,
        HttpStatusCode.TooManyRequests => ShareFailure.RateLimited,
        _ => ShareFailure.Protocol,
    };

    private string Refusal(byte[] body) =>
        TryRead(body, out var root) && TryString(root, "error", out var error)
            ? $"{Server} refused the request: " + EntryNameSanitizer.SanitizeProse(error, 200).Text
            : Describe(ShareFailure.Refused);

    /// <summary>Whether the body is a JSON object whose <c>error</c> is <paramref name="error"/>.</summary>
    internal static bool IsError(byte[] body, string error) =>
        TryRead(body, out var root) && TryString(root, "error", out var said) && string.Equals(said, error, StringComparison.Ordinal);

    internal static bool TryRead(byte[] body, out JsonElement root)
    {
        root = default;

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            root = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryString(JsonElement root, string name, out string value)
    {
        value = string.Empty;

        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString()!;
        return true;
    }

    internal static bool TryTime(JsonElement root, string name, out DateTimeOffset value)
    {
        value = default;

        return TryString(root, name, out var text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out value);
    }

    private static string UserAgentVersion()
    {
        var version = CoreInfo.Version;
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }
}
