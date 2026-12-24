using Keypaste.Core.Online;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.ViewModels.Security;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>
/// Signing this computer in to a keypaste account, as the Share sheet and Settings › Account both offer it: an email
/// address, then a wait while the emailed link, opened on this computer, hands itself to keypaste; where it opened on a
/// computer without keypaste, the code its page shows is typed here instead. The first send asks for the terms of use
/// unless they are agreed to, since a keypaste account is one of keypaste's online services.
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
    private readonly TermsGate? _terms;
    private CancellationTokenSource? _wait;
    private LoginStarted? _started;
    private bool _disposed;
    private int _sends;

    /// <param name="signIn">Signs this computer in.</param>
    /// <param name="clock">What time it is, for how long the link lasts.</param>
    /// <param name="terms">Asks for the terms of use before the first send; null sends without asking.</param>
    /// <param name="unavailable">Whether the sheet around the form already says why nothing can be sent, so Send can't be pressed.</param>
    internal AccountSignInViewModel(AccountSignIn signIn, TimeProvider clock, TermsGate? terms = null, bool unavailable = false)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        ArgumentNullException.ThrowIfNull(clock);

        _signIn = signIn;
        _clock = clock;
        _terms = terms;
        SendCommand = new AsyncRelayCommand(SendFirstAsync, () => !unavailable && !IsSending && !IsWaiting && Email.Trim().Length > 0);
        SendAgainCommand = new AsyncRelayCommand(() => SendAsync(SentTo), () => !IsSending && IsWaiting);
        StopCommand = new RelayCommand(Stop, () => IsWaiting);
        ConfirmCodeCommand = new AsyncRelayCommand(ConfirmCodeAsync, () => IsWaiting && TypedCode.Trim().Length > 0);
    }

    /// <summary>The code the emailed page shows, typed where the link opened on another computer.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCodeCommand))]
    internal partial string TypedCode { get; set; } = string.Empty;

    /// <summary>Confirms the sign-in with <see cref="TypedCode"/>; the wait then collects it.</summary>
    internal AsyncRelayCommand ConfirmCodeCommand { get; }

    /// <summary>The address to send the link to.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    internal partial string Email { get; set; } = string.Empty;

    /// <summary>Whether a link was sent and this computer is waiting for it to be confirmed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(SendAgainCommand), nameof(StopCommand), nameof(ConfirmCodeCommand))]
    internal partial bool IsWaiting { get; private set; }

    /// <summary>Whether an email is being asked for, during which neither send can be pressed again.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(SendAgainCommand))]
    internal partial bool IsSending { get; private set; }

    /// <summary>Whether the email form shows.</summary>
    internal bool IsAsking => !IsWaiting;

    /// <summary>What the waiting line says: open the link sent to the address on this computer.</summary>
    [ObservableProperty]
    internal partial string WaitingText { get; private set; } = string.Empty;

    /// <summary>The address the link went to, which <see cref="WaitingText"/> names.</summary>
    [ObservableProperty]
    internal partial string SentTo { get; private set; } = string.Empty;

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

        // Stopped on purpose, so a link opened for it afterwards is one this computer no longer asked for.
        if (_started is { } started)
        {
            _signIn.Abandon(started);
            _started = null;
        }

        StopWaiting();
        IsWaiting = false;
        Error = null;
    }

    private async Task SendFirstAsync()
    {
        if (_terms is not null && !await _terms.AgreedFirstAsync(Strings.AgreeingSendsYourSignInLink).ConfigureAwait(true))
        {
            return;
        }

        await SendAsync(Email).ConfigureAwait(true);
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
        SentTo = email.Trim();
        WaitingText = UseText.SignInWaiting(SentTo);
        TypedCode = string.Empty;
        if (_started is { } replaced)
        {
            _signIn.Abandon(replaced);
        }

        _started = started;
        ExpiresText = UseText.SignInExpiresIn(started.ExpiresAt - _clock.GetUtcNow());
        IsWaiting = true;

        var wait = new CancellationTokenSource();
        _wait = wait;
        Waiting = WaitAsync(started, wait);
    }

    private async Task ConfirmCodeAsync()
    {
        if (_started is not { } started)
        {
            return;
        }

        Error = null;
        var outcome = await _signIn.ConfirmCodeAsync(started, TypedCode, CancellationToken.None).ConfigureAwait(true);

        // The wait ends the sign-in and says so; a wrong code says why here and keeps the wait.
        if (outcome.End is SignInLinkEnd.WrongCode or SignInLinkEnd.Failed && ReferenceEquals(_started, started))
        {
            Error = SharingViewModel.Sentence(outcome.Message);
        }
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
        _started = null;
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
