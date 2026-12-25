#pragma warning disable RS0030 // Signing in drives the account client.
using System.Collections.Concurrent;

namespace Keypaste.Core.Online;

/// <summary>How waiting for a sign-in ended.</summary>
public enum SignInEnd
{
    /// <summary>The link was confirmed and this computer is signed in.</summary>
    SignedIn = 0,

    /// <summary>The link expired, or was used, before this computer took its token.</summary>
    Expired = 1,

    /// <summary>The person stopped waiting.</summary>
    Cancelled = 2,

    /// <summary>The service answered something that ends the sign-in.</summary>
    Failed = 3,
}

/// <summary>How waiting for a sign-in ended, and the account when it was signed in.</summary>
/// <param name="End">How it ended.</param>
/// <param name="Account">The account, when signed in.</param>
/// <param name="Message">Why it failed, or empty.</param>
public sealed record SignInOutcome(SignInEnd End, SignedInAccount? Account, string Message);

/// <summary>What opening a sign-in link, or typing the emailed page's code, did.</summary>
public enum SignInLinkEnd
{
    /// <summary>This computer is signed in.</summary>
    SignedIn = 0,

    /// <summary>Confirmed; the wait this computer has open on it collects the token.</summary>
    Confirmed = 1,

    /// <summary>This computer asked for no sign-in with that link, so it was started on another computer, and nothing was done.</summary>
    NotAskedHere = 2,

    /// <summary>The link expired, or was used, before it was confirmed.</summary>
    Expired = 3,

    /// <summary>The code typed is not the one the page shows.</summary>
    WrongCode = 4,

    /// <summary>The service could not be asked, or answered something that ends it.</summary>
    Failed = 5,
}

/// <summary>What opening a sign-in link, or typing the emailed page's code, did.</summary>
/// <param name="End">How it ended.</param>
/// <param name="Account">The account, when this computer is signed in.</param>
/// <param name="Message">Why it failed, or empty.</param>
public sealed record SignInLinkOutcome(SignInLinkEnd End, SignedInAccount? Account, string Message);

/// <summary>What is known of this computer's sign-in.</summary>
/// <param name="Account">The sign-in, or null when this computer is signed out.</param>
/// <param name="Details">What the service said of the account, or null when it could not be asked.</param>
/// <param name="Message">Why the service could not be asked, or empty.</param>
public sealed record AccountStatus(SignedInAccount? Account, AccountDetails? Details, string Message);

/// <summary>What signing out did.</summary>
/// <param name="Ok">Whether it did what was asked.</param>
/// <param name="Message">What went wrong, or empty.</param>
public sealed record AccountChange(bool Ok, string Message);

/// <summary>
/// Signs this computer in to a keypaste account and out of it: what the app and the CLI both do with
/// <see cref="AccountClient"/> and <see cref="AccountStore"/>.
/// </summary>
/// <remarks>
/// Signing in mails a link, and this computer keeps the sign-in in <see cref="PendingSignIns"/>. The link opens keypaste
/// through its <c>keypaste:</c> scheme, and keypaste confirms it only when its id is one this computer asked for, so a link
/// somebody else asked to be mailed to you confirms nothing (THREATS T-62); where the link opens on a computer without
/// keypaste, its page shows a code the person types here instead. Meanwhile this computer polls every
/// <see cref="PollInterval"/> with a secret only it holds, and the service hands it the token once.
/// Signing out ends the token on the service before this computer forgets it, so a copy of the file stops working too;
/// a service that cannot be reached leaves this computer signed in and says so.
/// </remarks>
/// <param name="client">The service.</param>
/// <param name="store">Where the sign-in is kept.</param>
/// <param name="clock">What time it is, and what the poll waits on.</param>
public sealed class AccountSignIn(AccountClient client, AccountStore store, TimeProvider clock)
{
    /// <summary>How long a poll waits after one that found the link not yet confirmed.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    /// <summary>The longest one wait between polls lasts, whatever <c>Retry-After</c> asks.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(2);

    // The service still hands over a token confirmed in a link's last moments for this long after it expires.
    private static readonly TimeSpan _collectGrace = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan _removalWait = TimeSpan.FromSeconds(5);

    // The waits open in this process, by sign-in id, each with what cuts its delay short once its link is confirmed here.
    private static readonly ConcurrentDictionary<string, Action> _waiting = new(StringComparer.Ordinal);

    private readonly AccountClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly AccountStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly PendingSignIns _pending = new(System.IO.Path.GetDirectoryName(store.Path)!, clock);

    /// <summary>This computer's sign-in, or null when it is signed out.</summary>
    public SignedInAccount? Current => _store.Read();

    /// <summary>Mails a sign-in link to <paramref name="email"/>.</summary>
    public async Task<(LoginStarted? Started, string Message)> StartAsync(string email, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(email);

        var address = email.Trim();
        if (!AccountStore.IsEmail(address))
        {
            return (null, "give the email address to sign in with, such as sam@example.com");
        }

        var (started, _, message) = await _client.LoginAsync(address, _clock.GetUtcNow(), ct).ConfigureAwait(false);
        if (started is not null)
        {
            _pending.Add(started);
        }

        return (started, message);
    }

    /// <summary>
    /// Acts on a sign-in link opened on this computer: confirms it only when this computer asked for that sign-in, then
    /// collects the token, unless a wait open in this process collects it.
    /// </summary>
    /// <param name="id">The link's <c>l</c>, the sign-in's id.</param>
    /// <param name="secret">The link's <c>c</c>, which proves the email was read.</param>
    /// <param name="ct">Cancels the requests.</param>
    public async Task<SignInLinkOutcome> ConfirmLinkAsync(string id, string secret, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(secret);

        if (_pending.Find(id) is not { } login)
        {
            return new SignInLinkOutcome(SignInLinkEnd.NotAskedHere, null, string.Empty);
        }

        var (answer, failure) = await _client.ConfirmLinkAsync(id, secret, ct).ConfigureAwait(false);
        return await AfterConfirmAsync(login, answer, failure, null, ct).ConfigureAwait(false);
    }

    /// <summary>Confirms the sign-in <paramref name="login"/> with the code the emailed page shows, typed on this computer.</summary>
    /// <param name="login">The sign-in this computer waits on.</param>
    /// <param name="code">The code as typed; spaces are dropped.</param>
    /// <param name="ct">Cancels the requests.</param>
    public async Task<SignInLinkOutcome> ConfirmCodeAsync(LoginStarted login, string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(login);
        ArgumentNullException.ThrowIfNull(code);

        if (TypedCode(code) is not { } typed)
        {
            return new SignInLinkOutcome(SignInLinkEnd.WrongCode, null, CodeRule);
        }

        var (answer, failure, left) = await _client.ConfirmCodeAsync(login, typed, ct).ConfigureAwait(false);
        return await AfterConfirmAsync(login, answer, failure, left, ct).ConfigureAwait(false);
    }

    /// <summary>How many digits the emailed page's code has.</summary>
    public const int CodeLength = 6;

    /// <summary>What a code that cannot be the page's is told.</summary>
    public static readonly string CodeRule = Invariant($"type the {CodeLength} digits the sign-in page shows");

    /// <summary>The code as the service compares it, or null for text that cannot be one: <see cref="CodeLength"/> digits once spaces go.</summary>
    internal static string? TypedCode(string code)
    {
        var kept = string.Concat(code.Where(c => c is not (' ' or '-')));
        return kept.Length == CodeLength && kept.All(char.IsAsciiDigit) ? kept : null;
    }

    /// <summary>Stops a sign-in for good: a link opened for it afterwards is one this computer no longer asked for.</summary>
    public void Abandon(LoginStarted login)
    {
        ArgumentNullException.ThrowIfNull(login);

        _pending.Remove(login.Id);
    }

    private async Task<SignInLinkOutcome> AfterConfirmAsync(LoginStarted login, SignInConfirm answer, ShareFailure failure, int? attemptsLeft, CancellationToken ct)
    {
        switch (answer)
        {
            case SignInConfirm.Expired:
                _pending.Remove(login.Id);
                return new SignInLinkOutcome(SignInLinkEnd.Expired, null, string.Empty);

            case SignInConfirm.WrongCode:
                return new SignInLinkOutcome(SignInLinkEnd.WrongCode, null, attemptsLeft is { } left
                    ? Invariant($"that is not the code the sign-in page shows; {left} {(left == 1 ? "try" : "tries")} left")
                    : "that is not the code the sign-in page shows");

            case SignInConfirm.Failed:
                return new SignInLinkOutcome(SignInLinkEnd.Failed, null, AccountClient.Describe(failure));
        }

        // A wait open here collects the token now rather than at its next poll; with none, this collects it.
        if (_waiting.TryGetValue(login.Id, out var pollNow))
        {
            pollNow();
            return new SignInLinkOutcome(SignInLinkEnd.Confirmed, null, string.Empty);
        }

        var outcome = await WaitAsync(login, ct).ConfigureAwait(false);
        return outcome.End switch
        {
            SignInEnd.SignedIn => new SignInLinkOutcome(SignInLinkEnd.SignedIn, outcome.Account, string.Empty),
            SignInEnd.Expired => new SignInLinkOutcome(SignInLinkEnd.Expired, null, string.Empty),
            SignInEnd.Cancelled => new SignInLinkOutcome(SignInLinkEnd.Failed, null, "the sign-in was stopped"),
            _ => new SignInLinkOutcome(SignInLinkEnd.Failed, null, outcome.Message),
        };
    }

    /// <summary>Polls until the link is confirmed, expires or <paramref name="ct"/> stops the wait, and keeps the token it brings.</summary>
    /// <remarks>
    /// The service says when the link has expired, so this computer's clock ends the wait only after polls that did not get
    /// an answer: one that does not reach the service, or that the service turns away for now and says when to ask again,
    /// is tried again until a minute past the link's expiry, since a sign-in outlives a moment offline.
    /// </remarks>
    public async Task<SignInOutcome> WaitAsync(LoginStarted login, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(login);

        var longest = _clock.GetUtcNow() + AccountClient.LongestLink;
        var giveUp = (login.ExpiresAt < longest ? login.ExpiresAt : longest) + _collectGrace;
        CancellationTokenSource? delay = null;
        Action pollNow = () =>
        {
            try
            {
                Volatile.Read(ref delay)?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Between two polls' delays: the next poll comes at its interval.
            }
        };
        _waiting[login.Id] = pollNow;

        try
        {
            return await PollUntilEndAsync(login, giveUp, () => delay = CancellationTokenSource.CreateLinkedTokenSource(ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _waiting.TryRemove(new KeyValuePair<string, Action>(login.Id, pollNow));
            Volatile.Read(ref delay)?.Dispose();
        }
    }

    private async Task<SignInOutcome> PollUntilEndAsync(LoginStarted login, DateTimeOffset giveUp, Func<CancellationTokenSource> nextDelay, CancellationToken ct)
    {
        while (true)
        {
            if (ct.IsCancellationRequested)
            {
                return new SignInOutcome(SignInEnd.Cancelled, null, string.Empty);
            }

            LoginPollAnswer poll;
            try
            {
                poll = await _client.PollAsync(login, _clock.GetUtcNow(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new SignInOutcome(SignInEnd.Cancelled, null, string.Empty);
            }

            switch (poll.State)
            {
                case LoginPoll.SignedIn:
                    try
                    {
                        _store.Save(poll.Account!);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return new SignInOutcome(SignInEnd.Failed, null, $"the sign-in could not be kept ({ex.Message})");
                    }

                    _pending.Remove(login.Id);
                    return new SignInOutcome(SignInEnd.SignedIn, poll.Account, string.Empty);

                case LoginPoll.Expired:
                    // Another process on this computer, the app or the CLI, may have collected the token first.
                    if (_pending.Find(login.Id) is null && _store.Read() is { } collected && collected.IssuedAt > login.ExpiresAt - AccountClient.LongestLink)
                    {
                        return new SignInOutcome(SignInEnd.SignedIn, collected, string.Empty);
                    }

                    _pending.Remove(login.Id);
                    return new SignInOutcome(SignInEnd.Expired, null, string.Empty);

                case LoginPoll.Failed when !poll.Temporary:
                    _pending.Remove(login.Id);
                    return new SignInOutcome(SignInEnd.Failed, null, AccountClient.Describe(poll.Failure));
            }

            var wait = PollInterval;
            if (poll.State == LoginPoll.Failed)
            {
                var left = giveUp - _clock.GetUtcNow();
                if (left <= TimeSpan.Zero)
                {
                    return new SignInOutcome(SignInEnd.Expired, null, string.Empty);
                }

                wait = poll.RetryAfter is { } asked && asked > wait ? asked : wait;
                wait = Shortest(wait, left, LongestWait);
            }

            using var delay = nextDelay();
            try
            {
                await Task.Delay(wait, _clock, delay.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new SignInOutcome(SignInEnd.Cancelled, null, string.Empty);
            }
            catch (OperationCanceledException)
            {
                // The link was confirmed here, so the token is collected now.
            }
        }
    }

    /// <summary>This computer's sign-in and what the service says of its account; a token the service no longer takes is forgotten.</summary>
    public async Task<AccountStatus> StatusAsync(CancellationToken ct)
    {
        if (_store.Read() is not { } account)
        {
            return new AccountStatus(null, null, string.Empty);
        }

        var (details, failure) = await _client.ReadAsync(account.Token, ct).ConfigureAwait(false);

        if (failure == ShareFailure.AccountRequired)
        {
            _store.Forget(account.Token);
            return new AccountStatus(null, null, AccountClient.Describe(failure));
        }

        return new AccountStatus(account, details, AccountClient.Describe(failure));
    }

    /// <summary>Ends this computer's token on the service, or with <paramref name="everywhere"/> every token of the account, then forgets it here.</summary>
    public async Task<AccountChange> SignOutAsync(bool everywhere, CancellationToken ct)
    {
        if (_store.Read() is not { } account)
        {
            return new AccountChange(true, string.Empty);
        }

        var failure = await _client.SignOutAsync(account.Token, everywhere, ct).ConfigureAwait(false);
        if (failure != ShareFailure.None)
        {
            return new AccountChange(false, $"{AccountClient.Describe(failure)}, so this computer is still signed in");
        }

        return Forgotten(account);
    }

    /// <summary>
    /// Ends a sign-in as keypaste is uninstalled: on the service, waiting <see cref="_removalWait"/> at most, then on this computer whatever the
    /// service answered, since offline it can't be told.
    /// </summary>
    /// <param name="account">The sign-in read before the removal began, whose file may be gone by now.</param>
    /// <returns>Whether no sign-in is left on the service.</returns>
    public async Task<bool> EndForRemovalAsync(SignedInAccount? account)
    {
        if (account is null)
        {
            return true;
        }

        var ended = false;
        using var limit = new CancellationTokenSource(_removalWait);

        try
        {
            ended = await _client.SignOutAsync(account.Token, everywhere: false, limit.Token).ConfigureAwait(false) is ShareFailure.None or ShareFailure.AccountRequired;
        }
        catch (OperationCanceledException)
        {
            // The service did not answer in time.
        }

        _store.Forget(account.Token);
        return ended;
    }

    /// <summary>Forgets the token the service ended; a sign-in made meanwhile holds another token and stays, and a file still there that could not be read or removed is said.</summary>
    private AccountChange Forgotten(SignedInAccount account) =>
        _store.Forget(account.Token) || !File.Exists(_store.Path) || _store.Read() is { } newer && newer.Token != account.Token
            ? new AccountChange(true, string.Empty)
            : new AccountChange(false, $"the service was told, but {_store.Path} could not be removed; delete it");

    private static TimeSpan Shortest(params TimeSpan[] spans) => spans.Min();
}
