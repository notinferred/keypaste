using Keypaste.App.Resources;
using Keypaste.Core.Account;

namespace Keypaste.App.ViewModels;

/// <summary>
/// Signing this computer in to a keypaste account, as the Share sheet and Settings › Account both offer it: an email
/// address, then the code the emailed page must show while this computer waits for the link to be confirmed.
/// </summary>
/// <remarks>
/// The wait stops on <see cref="Dispose"/>, which closing the sheet or leaving Settings calls, and a link whose email was
/// still being asked for then starts no wait. One send runs at a time; Send again keeps the link before waiting until the
/// new one is sent, so a refused resend leaves a link that still works.
/// </remarks>
internal sealed partial class AccountSignInViewModel : ObservableObject, IDisposable
{
    private readonly AccountSignIn _signIn;
    private readonly TimeProvider _clock;
    private CancellationTokenSource? _wait;
    private string _sentTo = string.Empty;
    private bool _disposed;
    private int _sends;

    /// <param name="signIn">Signs this computer in.</param>
    /// <param name="clock">What time it is, for how long the link lasts.</param>
    internal AccountSignInViewModel(AccountSignIn signIn, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        ArgumentNullException.ThrowIfNull(clock);

        _signIn = signIn;
        _clock = clock;
        SendCommand = new AsyncRelayCommand(() => SendAsync(Email), () => !IsSending && !IsWaiting && Email.Trim().Length > 0);
        SendAgainCommand = new AsyncRelayCommand(() => SendAsync(_sentTo), () => !IsSending && IsWaiting);
        StopCommand = new RelayCommand(Stop, () => IsWaiting);
    }

    /// <summary>The address to send the link to.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    internal partial string Email { get; set; } = string.Empty;

    /// <summary>Whether a link was sent and this computer is waiting for it to be confirmed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(SendAgainCommand), nameof(StopCommand))]
    internal partial bool IsWaiting { get; private set; }

    /// <summary>Whether an email is being asked for, during which neither send can be pressed again.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(SendAgainCommand))]
    internal partial bool IsSending { get; private set; }

    /// <summary>Whether the email form shows.</summary>
    internal bool IsAsking => !IsWaiting;

    /// <summary>What the waiting line says before the code.</summary>
    [ObservableProperty]
    internal partial string WaitingLead { get; private set; } = string.Empty;

    /// <summary>The code the emailed page must show, drawn bold.</summary>
    [ObservableProperty]
    internal partial string Code { get; private set; } = string.Empty;

    /// <summary>What the waiting line says after the code.</summary>
    [ObservableProperty]
    internal partial string WaitingTail { get; private set; } = string.Empty;

    /// <summary>Waiting…, and how long the link lasts.</summary>
    [ObservableProperty]
    internal partial string ExpiresText { get; private set; } = string.Empty;

    /// <summary>A calm sentence when something did not work, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    internal partial string? Error { get; private set; }

    internal bool HasError => Error is not null;

    /// <summary>Mails the sign-in link.</summary>
    internal AsyncRelayCommand SendCommand { get; }

    /// <summary>Mails a new link, with a new code, in place of the one this computer waits on.</summary>
    internal AsyncRelayCommand SendAgainCommand { get; }

    /// <summary>Stops waiting and asks for the address again, which keeps what was typed.</summary>
    internal RelayCommand StopCommand { get; }

    /// <summary>Raised on the UI thread once this computer is signed in.</summary>
    internal event EventHandler<SignedInAccount>? SignedIn;

    /// <summary>Stops waiting, and starts no wait for a send still in flight; a link confirmed afterwards signs nothing in here.</summary>
    public void Dispose()
    {
        _disposed = true;
        StopWaiting();
    }

    private void StopWaiting()
    {
        _wait?.Cancel();
        _wait?.Dispose();
        _wait = null;
    }

    private void Stop()
    {
        _sends++;
        StopWaiting();
        IsWaiting = false;
        Error = null;
    }

    private async Task SendAsync(string email)
    {
        Error = null;
        IsSending = true;
        var again = IsWaiting;
        var send = ++_sends;
        (LoginStarted? Started, string Message) sent;
        try
        {
            sent = await _signIn.StartAsync(email, CancellationToken.None).ConfigureAwait(true);
        }
        finally
        {
            IsSending = false;
        }

        // Closed, or Cancel pressed, while the email was being asked for: this send starts no wait.
        if (_disposed || send != _sends)
        {
            return;
        }

        if (sent.Started is not { } started)
        {
            Error = again && IsWaiting
                ? UseText.NoNewLink(SharingViewModel.Sentence(sent.Message))
                : SharingViewModel.Sentence(sent.Message);
            return;
        }

        StopWaiting();
        Error = null;
        _sentTo = email.Trim();
        (WaitingLead, WaitingTail) = UseText.SignInCheck(_sentTo);
        Code = started.Code;
        ExpiresText = UseText.SignInExpiresIn(started.ExpiresAt - _clock.GetUtcNow());
        IsWaiting = true;

        var wait = new CancellationTokenSource();
        _wait = wait;
        Waiting = WaitAsync(started, wait);
    }

    /// <summary>The wait for the link the last send mailed, which the send does not hold its button busy for.</summary>
    internal Task Waiting { get; private set; } = Task.CompletedTask;

    private async Task WaitAsync(LoginStarted started, CancellationTokenSource wait)
    {
        var outcome = await _signIn.WaitAsync(started, wait.Token).ConfigureAwait(true);

        // A newer link, or the sheet closing, took over this wait.
        if (!ReferenceEquals(_wait, wait))
        {
            return;
        }

        // The wait has ended, so a Send again still in flight is answered by nothing: it would start a wait no screen shows.
        _sends++;
        _wait = null;
        wait.Dispose();
        IsWaiting = false;
        switch (outcome.End)
        {
            case SignInEnd.SignedIn:
                SignedIn?.Invoke(this, outcome.Account!);
                break;

            case SignInEnd.Expired:
                Error = Strings.TheSignInLinkExpiredSendAnother;
                break;

            case SignInEnd.Failed:
                Error = SharingViewModel.Sentence(outcome.Message);
                break;
        }
    }
}
