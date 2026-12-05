using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keypaste.Core.Account;
using Keypaste.Core.Sharing;

namespace Keypaste.Core.Tests;

/// <summary>
/// <c>/v1/share</c> and <c>/v1/account</c> in memory, answering as the share service does, and recording every
/// request whole so a test can search them for a key or a value.
/// </summary>
internal sealed class FakeShareServer : HttpMessageHandler
{
    internal sealed record Seen(HttpMethod Method, Uri Uri, string Headers, string Body);

    /// <summary>A stored share; <paramref name="ChecksAfterOpen"/> marks one made by an app that said it checks the passphrase after opening, false for one 1.0.0 made.</summary>
    internal sealed record Share(string Envelope, int ViewsLeft, DateTimeOffset ExpiresAt, string RevokeSha256, string? Account = null, bool ChecksAfterOpen = false);

    /// <summary>A keypaste account: its address and when it was made.</summary>
    internal sealed record Account(string Email, DateTimeOffset CreatedAt);

    /// <summary>A sign-in mailed and not yet taken: who it is for, the poll secret, its code and whether the link was confirmed.</summary>
    internal sealed record Login(string Email, string Poll, string Code, DateTimeOffset ExpiresAt, bool Confirmed);

    internal List<Seen> Requests { get; } = [];

    internal Dictionary<string, Share> Shares { get; } = new(StringComparer.Ordinal);

    /// <summary>The server's clock.</summary>
    internal DateTimeOffset Now { get; set; } = new(2026, 9, 24, 14, 40, 0, TimeSpan.Zero);

    /// <summary>The ids the next shares get, in order, before random ones as the service makes.</summary>
    internal Queue<string> NextIds { get; } = new();

    /// <summary>Every request fails as a network failure would.</summary>
    internal bool Unreachable { get; set; }

    /// <summary>Answers instead of the store when it returns a response.</summary>
    internal Func<HttpRequestMessage, HttpResponseMessage?>? Answer { get; set; }

    /// <summary>What a request waits on before it is answered, to hold a wait on the screen.</summary>
    internal Task? Held { get; set; }

    /// <summary>What a sign-in email's request alone waits on, so a resend can be held while polls are answered.</summary>
    internal Task? LoginsHeld { get; set; }

    /// <summary>Runs as each request arrives, before it is answered.</summary>
    internal Action<Seen>? OnRequest { get; set; }

    /// <summary>Accounts by id; <see cref="TestAccount"/>'s is there from the start.</summary>
    internal Dictionary<string, Account> Accounts { get; } = new(StringComparer.Ordinal)
    {
        [TestAccount.Id] = new(TestAccount.Email, new DateTimeOffset(2026, 8, 30, 12, 0, 0, TimeSpan.Zero)),
    };

    /// <summary>Live tokens and the account each signs in to; <see cref="TestAccount.Token"/> is there from the start.</summary>
    internal Dictionary<string, string> Tokens { get; } = new(StringComparer.Ordinal) { [TestAccount.Token] = TestAccount.Id };

    /// <summary>Sign-ins mailed and not yet taken, by id.</summary>
    internal Dictionary<string, Login> Logins { get; } = new(StringComparer.Ordinal);

    /// <summary>What <c>SHARE_ACCOUNT_REQUIRED</c> says: whether a share on keypaste's own service needs a live token; another host never asks for one.</summary>
    internal bool AccountRequired { get; set; }

    /// <summary>How many more shares an account may make today, or null for no limit.</summary>
    internal int? SharesLeftToday { get; set; }

    /// <summary>Whether a mailed link is confirmed as soon as it is sent, as a person quick with their mail would.</summary>
    internal bool ConfirmAtOnce { get; set; }

    /// <summary>What the next polls answer before the sign-in is looked at: 429 as the rate limiter sends it, or 503 as a database the service cannot reach does.</summary>
    internal Queue<HttpStatusCode> PollRefusals { get; } = new();

    /// <summary>The address every mailed sign-in went to, in order, as typed.</summary>
    internal List<string> Mailed { get; } = [];

    /// <summary>Confirms a mailed link as its page's Confirm once did; keypaste now confirms through <see cref="LinkSecrets"/>.</summary>
    internal void Confirm(string id) => Logins[id] = Logins[id] with { Confirmed = true };

    /// <summary>The secret each mailed link carries, by sign-in id, as the email holds it.</summary>
    internal Dictionary<string, string> LinkSecrets { get; } = new(StringComparer.Ordinal);

    /// <summary>Wrong codes typed for each sign-in, of the 5 the service allows.</summary>
    internal Dictionary<string, int> WrongCodes { get; } = new(StringComparer.Ordinal);

    /// <summary>How many times each share was opened, by id.</summary>
    internal Dictionary<string, int> Opened { get; } = new(StringComparer.Ordinal);

    /// <summary>Each share's opens, by id, as its receipt answers them: when, and the account it was opened as or null.</summary>
    internal Dictionary<string, List<(DateTimeOffset At, string? By)>> Opens { get; } = new(StringComparer.Ordinal);

    /// <summary>Answers as a server from before identities: no <c>shared_by</c>, no receipts, and a bearer on an open ignored.</summary>
    internal bool BeforeIdentities { get; set; }

    /// <summary>Every status answer's body, in order, for a scan of what the free check says.</summary>
    internal List<string> StatusAnswers { get; } = [];

    // A receipt outlives its share, as the service keeps it for 30 days.
    private readonly Dictionary<string, string> _revokeHashes = new(StringComparer.Ordinal);

    /// <summary>The text of every request, for a scan.</summary>
    internal string Transcript => string.Join("\n", Requests.Select(r => $"{r.Method} {r.Uri}\n{r.Headers}\n{r.Body}"));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var headers = request.Headers.ToString() + (request.Content?.Headers.ToString() ?? string.Empty);
        var seen = new Seen(request.Method, request.RequestUri!, headers, body);
        Requests.Add(seen);
        OnRequest?.Invoke(seen);

        if (Held is { } held)
        {
            await held.ConfigureAwait(false);
        }

        if (LoginsHeld is { } loginsHeld && request.RequestUri!.AbsolutePath == "/v1/account/login")
        {
            await loginsHeld.ConfigureAwait(false);
        }

        if (Unreachable)
        {
            throw new HttpRequestException("connection refused");
        }

        if (Answer?.Invoke(request) is { } answer)
        {
            return answer;
        }

        var path = request.RequestUri!.AbsolutePath;
        var bearer = request.Headers.Authorization is { Scheme: "Bearer" } authorization ? authorization.Parameter : null;
        if (path.StartsWith("/v1/account", StringComparison.Ordinal))
        {
            return AccountRoute(request.Method, path, body, bearer);
        }

        if (path == "/v1/share" && request.Method == HttpMethod.Post)
        {
            var account = bearer is not null && Tokens.TryGetValue(bearer, out var holder) ? holder : null;
            if (AccountRequired && account is null && request.RequestUri.Host == ShareEndpoint.Default.Host)
            {
                return AccountRequiredAnswer();
            }

            if (account is not null && SharesLeftToday is { } left)
            {
                if (left <= 0)
                {
                    return Json(HttpStatusCode.TooManyRequests, "{\"error\":\"quota\"}");
                }

                SharesLeftToday = left - 1;
            }

            return Create(body, account, ChecksAfterOpen(request));
        }

        var parts = path["/v1/share/".Length..].Split('/');
        var id = parts[0];
        var live = Shares.TryGetValue(id, out var share) && share.ViewsLeft > 0 && share.ExpiresAt > Now;

        if (request.Method == HttpMethod.Get && parts is [_, "receipt"])
        {
            var hash = _revokeHashes.GetValueOrDefault(id) ?? share?.RevokeSha256;
            if (BeforeIdentities || hash is null || hash != Sha256(bearer ?? string.Empty))
            {
                return NotFound();
            }

            var opened = string.Join(",", Opens.GetValueOrDefault(id, []).Select(open => string.Create(
                CultureInfo.InvariantCulture,
                $"{{\"at\":\"{open.At.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}\",\"by\":{(open.By is null ? "null" : $"\"{open.By}\"")}}}")));
            return Json(HttpStatusCode.OK, $"{{\"opened\":[{opened}]}}");
        }

        if (request.Method == HttpMethod.Get)
        {
            if (!live)
            {
                return Gone();
            }

            // As the service answers: whether it opens, how often and until when; for a share made by an app that checks after
            // opening, nothing more, and for one 1.0.0 made, the check and the sender too.
            var status = string.Create(CultureInfo.InvariantCulture, $"{{\"views_left\":{share!.ViewsLeft},\"expires_at\":\"{share.ExpiresAt:O}\"");
            if (!share.ChecksAfterOpen)
            {
                using var envelope = JsonDocument.Parse(share.Envelope);
                var root = envelope.RootElement;
                status += $",\"kdf\":{Raw(root, "kdf", "null")},\"check_iv\":{Raw(root, "check_iv", "\"x\"")},\"check\":{Raw(root, "check", "\"y\"")}{SharedBy(share)}";
            }

            StatusAnswers.Add(status + "}");
            return Json(HttpStatusCode.OK, status + "}");
        }

        if (request.Method == HttpMethod.Post && parts is [_, "open"])
        {
            if (!live)
            {
                return Gone();
            }

            // As the service refuses an app that would open a passphrase share without asking for the passphrase, as 1.0.0 did.
            if (share!.ChecksAfterOpen && NeedsPassphrase(share.Envelope) && !ChecksAfterOpen(request))
            {
                return Json(HttpStatusCode.BadRequest, "{\"error\":\"update keypaste to open this link\"}");
            }

            // As the service answers a token it does not take: nothing opened and no view spent, never an anonymous open in its place.
            string? openedBy = null;
            if (bearer is not null && !BeforeIdentities)
            {
                if (!Tokens.TryGetValue(bearer, out var opener))
                {
                    return Json(HttpStatusCode.Unauthorized, "{\"error\":\"sign in again\"}");
                }

                openedBy = Accounts[opener].Email;
            }

            var left = share!.ViewsLeft - 1;
            Opened[id] = Opened.GetValueOrDefault(id) + 1;
            _revokeHashes.TryAdd(id, share.RevokeSha256);
            if (!BeforeIdentities)
            {
                Opens.TryAdd(id, []);
                Opens[id].Add((Now, openedBy));
            }

            if (left == 0)
            {
                Shares.Remove(id);
            }
            else
            {
                Shares[id] = share with { ViewsLeft = left };
            }

            return Json(HttpStatusCode.OK, $"{{\"envelope\":{share.Envelope},\"views_left\":{left}{SharedBy(share)}}}");
        }

        if (request.Method == HttpMethod.Delete)
        {
            var token = request.Headers.Authorization?.Parameter ?? string.Empty;
            if (share is null || share.RevokeSha256 != Sha256(token))
            {
                return Gone();
            }

            Shares.Remove(id);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        return NotFound();
    }

    /// <summary>The <c>shared_by</c> member a status or open answer ends with: the account's address, null for a share made without one, nothing before identities.</summary>
    private string SharedBy(Share share) =>
        BeforeIdentities ? string.Empty
        : share.Account is { } account && Accounts.TryGetValue(account, out var holder) ? $",\"shared_by\":\"{holder.Email}\""
        : ",\"shared_by\":null";

    private static bool NeedsPassphrase(string envelope)
    {
        try
        {
            using var parsed = JsonDocument.Parse(envelope);
            return parsed.RootElement.ValueKind == JsonValueKind.Object && parsed.RootElement.TryGetProperty("kdf", out var kdf) && kdf.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // A test that plants a share by hand may give an envelope of any shape; the status then answers as for a share with no passphrase.
    private static string Raw(JsonElement root, string name, string otherwise) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) ? value.GetRawText() : otherwise;

    /// <summary>Spends every view of a share, as its recipient opening it would.</summary>
    internal void OpenAll(string id) => Shares.Remove(id);

    internal static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private HttpResponseMessage AccountRoute(HttpMethod method, string path, string body, string? bearer)
    {
        var account = bearer is not null && Tokens.TryGetValue(bearer, out var holder) ? holder : null;

        if (path == "/v1/account/login" && method == HttpMethod.Post)
        {
            using var document = JsonDocument.Parse(body);
            var email = document.RootElement.TryGetProperty("email", out var given) && given.ValueKind == JsonValueKind.String
                ? given.GetString()!.Trim().Normalize(NormalizationForm.FormC)
                : string.Empty;
            if (!AccountStore.IsEmail(email))
            {
                return Json(HttpStatusCode.BadRequest, "{\"error\":\"that is not an email address\"}");
            }

            var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
            var poll = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            var expires = Now.AddMinutes(15);
            Logins[id] = new Login(email, poll, code, expires, ConfirmAtOnce);
            LinkSecrets[id] = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            Mailed.Add(email);

            // The code is only in the email and on the link's page, never in this answer.
            var started = Json(HttpStatusCode.Accepted, string.Create(
                CultureInfo.InvariantCulture,
                $"{{\"id\":\"{id}\",\"poll\":\"{poll}\",\"expires_at\":\"{expires.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}\"}}"));
            started.Headers.Date = Now;
            return started;
        }

        if (path == "/v1/account/confirm" && method == HttpMethod.Post)
        {
            using var document = JsonDocument.Parse(body);
            var l = document.RootElement.TryGetProperty("l", out var given) ? given.GetString() : null;
            var c = document.RootElement.TryGetProperty("c", out var secret) ? secret.GetString() : null;
            if (l is null || c is null)
            {
                return Json(HttpStatusCode.BadRequest, "{\"error\":\"bad body\"}");
            }

            if (!Logins.TryGetValue(l, out var login) || LinkSecrets.GetValueOrDefault(l) != c || login.ExpiresAt <= Now)
            {
                return Json(HttpStatusCode.Gone, "{\"error\":\"expired\"}");
            }

            Logins[l] = login with { Confirmed = true };
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (path.StartsWith("/v1/account/login/", StringComparison.Ordinal) && path.EndsWith("/code", StringComparison.Ordinal) && method == HttpMethod.Post)
        {
            var id = path["/v1/account/login/".Length..^"/code".Length];
            using var document = JsonDocument.Parse(body);
            var poll = document.RootElement.GetProperty("poll").GetString();
            var code = document.RootElement.GetProperty("code").GetString()!;
            if (code.Length != 6 || !code.All(char.IsAsciiDigit))
            {
                return Json(HttpStatusCode.BadRequest, "{\"error\":\"code must be 6 digits\"}");
            }

            if (!Logins.TryGetValue(id, out var login) || login.Poll != poll || login.ExpiresAt <= Now)
            {
                return Json(HttpStatusCode.Gone, "{\"error\":\"expired\"}");
            }

            if (login.Code == code)
            {
                Logins[id] = login with { Confirmed = true };
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            var wrong = WrongCodes[id] = WrongCodes.GetValueOrDefault(id) + 1;
            if (wrong >= 5)
            {
                Logins.Remove(id);
                return Json(HttpStatusCode.Gone, "{\"error\":\"expired\"}");
            }

            return Json((HttpStatusCode)422, $"{{\"error\":\"wrong_code\",\"attempts_left\":{5 - wrong}}}");
        }

        if (path.StartsWith("/v1/account/login/", StringComparison.Ordinal) && path.EndsWith("/poll", StringComparison.Ordinal) && method == HttpMethod.Post)
        {
            var id = path["/v1/account/login/".Length..^"/poll".Length];
            if (PollRefusals.TryDequeue(out var refusal))
            {
                return refusal switch
                {
                    HttpStatusCode.TooManyRequests => TooManyRequests(),
                    HttpStatusCode.NotFound => NotFound(),
                    _ => Json(refusal, "{\"error\":\"accounts are not available\"}"),
                };
            }

            using var document = JsonDocument.Parse(body);
            var poll = document.RootElement.TryGetProperty("poll", out var sent) && sent.ValueKind == JsonValueKind.String ? sent.GetString()! : string.Empty;
            if (poll.Length != 43)
            {
                return Json(HttpStatusCode.BadRequest, "{\"error\":\"poll must be the secret the sign-in returned\"}");
            }

            if (!Logins.TryGetValue(id, out var login) || login.Poll != poll || login.ExpiresAt <= Now)
            {
                return Json(HttpStatusCode.Gone, "{\"error\":\"expired\"}");
            }

            if (!login.Confirmed)
            {
                return Json(HttpStatusCode.Accepted, $"{{\"expires_at\":\"{login.ExpiresAt.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.fff'Z'}\"}}");
            }

            Logins.Remove(id);
            var made = Accounts.FirstOrDefault(pair => Canonical(pair.Value.Email) == Canonical(login.Email)).Key;
            if (made is null)
            {
                made = Guid.NewGuid().ToString();
                Accounts[made] = new Account(login.Email, Now);
            }

            var token = AccountStore.TokenPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            Tokens[token] = made;
            return Json(HttpStatusCode.OK, $"{{\"token\":\"{token}\",\"account\":\"{made}\",\"email\":\"{Accounts[made].Email}\"}}");
        }

        if (account is null)
        {
            return AccountRequiredAnswer();
        }

        if (path == "/v1/account" && method == HttpMethod.Get)
        {
            var details = Accounts[account];
            return Json(HttpStatusCode.OK, $"{{\"email\":\"{details.Email}\",\"created_at\":\"{details.CreatedAt.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}\"}}");
        }

        if (path == "/v1/account/token" && method == HttpMethod.Delete)
        {
            Tokens.Remove(bearer!);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (path == "/v1/account/tokens" && method == HttpMethod.Delete)
        {
            foreach (var token in Tokens.Where(pair => pair.Value == account).Select(pair => pair.Key).ToList())
            {
                Tokens.Remove(token);
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (path == "/v1/account" && method == HttpMethod.Delete)
        {
            foreach (var token in Tokens.Where(pair => pair.Value == account).Select(pair => pair.Key).ToList())
            {
                Tokens.Remove(token);
            }

            foreach (var id in Shares.Where(pair => pair.Value.Account == account).Select(pair => pair.Key).ToList())
            {
                Shares.Remove(id);
            }

            Accounts.Remove(account);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        return NotFound();
    }

    /// <summary>The service's rate limiter's answer, which asks to be left alone for a minute.</summary>
    internal static HttpResponseMessage TooManyRequests()
    {
        var response = Json(HttpStatusCode.TooManyRequests, "{\"error\":\"too many requests\"}");
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
        return response;
    }

    /// <summary>One account per address as the service counts it: the local part and domain lowercased; it also folds +tags and Gmail's dots, which no test needs.</summary>
    private static string Canonical(string email) => email.ToLowerInvariant();

    /// <summary>The service's 401 for a missing, malformed, unknown or idle token.</summary>
    internal static HttpResponseMessage AccountRequiredAnswer()
    {
        var response = Json(HttpStatusCode.Unauthorized, "{\"error\":\"account_required\"}");
        response.Headers.WwwAuthenticate.Add(new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer"));
        return response;
    }

    private static bool ChecksAfterOpen(HttpRequestMessage request) =>
        request.Headers.TryGetValues("x-keypaste-share-check", out var check) && check.Contains("after-open");

    private HttpResponseMessage Create(string body, string? account, bool checksAfterOpen)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var id = NextIds.TryDequeue(out var next) ? next : Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        var expires = Now.AddSeconds(root.GetProperty("ttl_seconds").GetInt32());

        _revokeHashes[id] = root.GetProperty("revoke_sha256").GetString()!;
        Shares[id] = new Share(
            root.GetProperty("envelope").GetRawText(),
            root.GetProperty("views").GetInt32(),
            expires,
            root.GetProperty("revoke_sha256").GetString()!,
            account,
            checksAfterOpen);

        return Json(HttpStatusCode.Created, string.Create(CultureInfo.InvariantCulture, $"{{\"id\":\"{id}\",\"expires_at\":\"{expires.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.fff'Z'}\"}}"));
    }

    private static HttpResponseMessage NotFound() => Json(HttpStatusCode.NotFound, "{\"error\":\"not found\"}");

    /// <summary>The Worker's answer for a share it no longer has, the only 404 a client forgets a share on.</summary>
    internal static HttpResponseMessage Gone()
    {
        var response = NotFound();
        response.Headers.Add("x-keypaste-share", "gone");
        return response;
    }
}
