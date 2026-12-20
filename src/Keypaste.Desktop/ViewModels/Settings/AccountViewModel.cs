using Keypaste.Core;
using Keypaste.Core.Online;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>
/// Settings › Account: the keypaste account this computer is signed in to, signing out of it here or everywhere, and
/// deleting it; signed out, the sign-in the Share sheet offers.
/// </summary>
/// <remarks>Opening it asks the service nothing: it shows the sign-in this computer keeps.</remarks>
internal sealed partial class AccountViewModel : ObservableObject, IDisposable
{
    private readonly AccountSignIn _signIn;
    private readonly TimeProvider _clock;

    /// <param name="signIn">Signs this computer in and out.</param>
    /// <param name="clock">What time it is, for the date signed in.</param>
    /// <param name="terms">Asks for the terms of use before the first sign-in; null signs in without asking.</param>
    internal AccountViewModel(AccountSignIn signIn, TimeProvider clock, TermsGate? terms = null)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        ArgumentNullException.ThrowIfNull(clock);

        _signIn = signIn;
        _clock = clock;
        SignIn = new AccountSignInViewModel(signIn, clock, terms);
        SignIn.SignedIn += (_, account) =>
        {
            Show(account);
            Toast?.Invoke(UseText.SignedInAs(Shown(account.Email)), ToastTone.Success);
        };

        SignOutCommand = new AsyncRelayCommand(() => SignOutAsync(everywhere: false), () => IsSignedIn && !IsBusy);
        AskSignOutEverywhereCommand = new RelayCommand(() => Ask(everywhere: true), () => IsSignedIn && !IsBusy);
        SignOutEverywhereCommand = new AsyncRelayCommand(() => SignOutAsync(everywhere: true), () => IsConfirmingSignOutEverywhere && !IsBusy);
        AskDeleteCommand = new RelayCommand(() => Ask(everywhere: false), () => IsSignedIn && !IsBusy);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => IsConfirmingDelete && !IsBusy);
        CancelCommand = new RelayCommand(() => Ask(null));

        Show(signIn.Current);
    }

    /// <summary>The sign-in offered while this computer is signed out.</summary>
    internal AccountSignInViewModel SignIn { get; }

    /// <summary>Whether this computer is signed in.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignedOut))]
    [NotifyCanExecuteChangedFor(nameof(SignOutCommand), nameof(AskSignOutEverywhereCommand), nameof(AskDeleteCommand))]
    internal partial bool IsSignedIn { get; private set; }

    internal bool IsSignedOut => !IsSignedIn;

    /// <summary>The account's address, as Settings › Account's table shows it.</summary>
    [ObservableProperty]
    internal partial string Email { get; private set; } = string.Empty;

    /// <summary>The day this computer signed in, as Settings › Account's table shows it.</summary>
    [ObservableProperty]
    internal partial string SignedInOn { get; private set; } = string.Empty;

    /// <summary>Whether Sign out of every computer… asks to confirm.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignOutEverywhereCommand))]
    internal partial bool IsConfirmingSignOutEverywhere { get; private set; }

    /// <summary>The question Sign out of every computer… asks.</summary>
    [ObservableProperty]
    internal partial string SignOutEverywhereQuestion { get; private set; } = string.Empty;

    /// <summary>Whether Delete account… asks to confirm.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    internal partial bool IsConfirmingDelete { get; private set; }

    /// <summary>Whether the service is being asked.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignOutCommand), nameof(AskSignOutEverywhereCommand), nameof(SignOutEverywhereCommand), nameof(AskDeleteCommand), nameof(DeleteCommand))]
    internal partial bool IsBusy { get; private set; }

    /// <summary>Where what an action did, or why it did not, is said: the window's floating notice.</summary>
    internal Action<string, ToastTone>? Toast { get; init; }

    /// <summary>Signs this computer out.</summary>
    internal AsyncRelayCommand SignOutCommand { get; }

    /// <summary>Asks before signing out every computer.</summary>
    internal RelayCommand AskSignOutEverywhereCommand { get; }

    /// <summary>Signs out every computer signed in to the account.</summary>
    internal AsyncRelayCommand SignOutEverywhereCommand { get; }

    /// <summary>Asks before deleting the account.</summary>
    internal RelayCommand AskDeleteCommand { get; }

    /// <summary>Deletes the account.</summary>
    internal AsyncRelayCommand DeleteCommand { get; }

    /// <summary>Takes a question back.</summary>
    internal RelayCommand CancelCommand { get; }

    /// <summary>Shows the sign-in this computer keeps now, as one a sign-in link finished elsewhere in the app.</summary>
    internal void Refresh() => Show(_signIn.Current);

    /// <summary>Stops a sign-in waiting on its link.</summary>
    public void Dispose() => SignIn.Dispose();

    private void Show(SignedInAccount? account)
    {
        IsSignedIn = account is not null;
        Email = account is null ? string.Empty : Shown(account.Email);
        SignedInOn = account is null ? string.Empty : PersonTime.Date(TimeZoneInfo.ConvertTime(account.IssuedAt, _clock.LocalTimeZone));
        SignOutEverywhereQuestion = account is null
            ? string.Empty
            : UseText.SignOutEveryComputer(Shown(account.Email));
        Ask(null);
    }

    private void Ask(bool? everywhere)
    {
        IsConfirmingSignOutEverywhere = everywhere == true;
        IsConfirmingDelete = everywhere == false;
    }

    private async Task SignOutAsync(bool everywhere)
    {
        IsBusy = true;
        var change = await _signIn.SignOutAsync(everywhere, CancellationToken.None).ConfigureAwait(true);
        IsBusy = false;

        Finish(change, everywhere ? Strings.SignedOutOfEveryComputer : Strings.SignedOut);
    }

    private async Task DeleteAsync()
    {
        IsBusy = true;
        var change = await _signIn.DeleteAsync(CancellationToken.None).ConfigureAwait(true);
        IsBusy = false;

        Finish(change, Strings.YourKeypasteAccountWasDeleted);
    }

    private void Finish(AccountChange change, string done)
    {
        Show(_signIn.Current);
        Toast?.Invoke(change.Ok ? done : SharingViewModel.Sentence(change.Message), change.Ok ? ToastTone.Success : ToastTone.Warning);
    }

    private static string Shown(string email) => EntryNameSanitizer.SanitizeProse(email).Text;
}
