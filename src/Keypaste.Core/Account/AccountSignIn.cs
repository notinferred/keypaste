#pragma warning disable RS0030 // Signing in drives the account client.
using Keypaste.Core.Sharing;

namespace Keypaste.Core.Account;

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

/// <summary>What is known of this computer's sign-in.</summary>
/// <param name="Account">The sign-in, or null when this computer is signed out.</param>
/// <param name="Details">What the service said of the account, or null when it could not be asked.</param>
/// <param name="Message">Why the service could not be asked, or empty.</param>
public sealed record AccountStatus(SignedInAccount? Account, AccountDetails? Details, string Message);

/// <summary>What signing out or deleting did.</summary>
/// <param name="Ok">Whether it did what was asked.</param>
/// <param name="Message">What went wrong, or empty.</param>
public sealed record AccountChange(bool Ok, string Message);

/// <summary>
/// Signs this computer in to a keypaste account and out of it, and deletes the account: what the app and the CLI both do
/// with <see cref="AccountClient"/> and <see cref="AccountStore"/>.
/// </summary>
/// <remarks>
/// Signing in mails a link; the person opens it, checks it shows the code this computer shows, and confirms. Meanwhile this
/// computer polls every <see cref="PollInterval"/> with a secret only it holds, and the service hands it the token once.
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

    private readonly AccountClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly AccountStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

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
        return (started, message);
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

                    return new SignInOutcome(SignInEnd.SignedIn, poll.Account, string.Empty);

                case LoginPoll.Expired:
                    return new SignInOutcome(SignInEnd.Expired, null, string.Empty);

                case LoginPoll.Failed when !poll.Temporary:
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

            try
            {
                await Task.Delay(wait, _clock, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new SignInOutcome(SignInEnd.Cancelled, null, string.Empty);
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

    /// <summary>Deletes the account, its tokens and its live links on the service, then forgets the sign-in here.</summary>
    public async Task<AccountChange> DeleteAsync(CancellationToken ct)
    {
        if (_store.Read() is not { } account)
        {
            return new AccountChange(false, "this computer is not signed in to a keypaste account");
        }

        var failure = await _client.DeleteAsync(account.Token, ct).ConfigureAwait(false);

        if (failure == ShareFailure.AccountRequired)
        {
            _store.Forget(account.Token);
            return new AccountChange(false, "this computer's sign-in had ended, so nothing was deleted; sign in again to delete the account");
        }

        if (failure != ShareFailure.None)
        {
            return new AccountChange(false, $"{AccountClient.Describe(failure)}, so the account was not deleted");
        }

        return Forgotten(account);
    }

    /// <summary>Forgets the token the service ended; a sign-in made meanwhile holds another token and stays, and a file still there that could not be read or removed is said.</summary>
    private AccountChange Forgotten(SignedInAccount account) =>
        _store.Forget(account.Token) || !File.Exists(_store.Path) || _store.Read() is { } newer && newer.Token != account.Token
            ? new AccountChange(true, string.Empty)
            : new AccountChange(false, $"the service was told, but {_store.Path} could not be removed; delete it");

    private static TimeSpan Shortest(params TimeSpan[] spans) => spans.Min();
}
