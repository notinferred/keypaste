using Keypaste.Core;
using Keypaste.Core.Online;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One field a share link held, as the receive sheet lists it: copied by a press, one of a type a person is not shown masked until revealed.</summary>
/// <remarks>
/// Unlike an item's row it holds its value, since nothing else does: the share is spent and no vault has it. The sheet's
/// <see cref="ReceiveShareViewModel.Dispose"/> drops every row, so the value lives as long as the sheet is open.
/// </remarks>
internal sealed class ReceivedFieldRow : ObservableObject, IRevealSource
{
    private readonly ClipboardCountdown _clipboard;
    private readonly bool _standard;
    private ShareField? _field;

    internal ReceivedFieldRow(ShareField field, ClipboardCountdown clipboard)
    {
        _field = field;
        _clipboard = clipboard;
        Name = field.Name;
        Label = field.Name switch
        {
            "username" => Resources.Strings.Username,
            "password" => Resources.Strings.Password,
            "url" => Resources.Strings.URL,
            "notes" => Resources.Strings.Notes,
            _ => EntryNameSanitizer.Sanitize(field.Name).Text,
        };
        IsMasked = field.Masked;
        _standard = field.IsStandard;
        Shown = field.Masked ? string.Empty : DisplayTextSanitizer.Sanitize(field.Value).Text;
        CopyCommand = new AsyncRelayCommand(() => _field is { } held ? _clipboard.CopyAsync(held.Value, Label) : Task.CompletedTask);
    }

    /// <summary>The field's name in the share: <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's.</summary>
    internal string Name { get; }

    /// <summary>The field's name as a person reads it.</summary>
    internal string Label { get; }

    /// <summary>The field's name inside a sentence: a standard one in lower case, a custom one as it is.</summary>
    internal string Spoken => _standard ? Label.ToLower(System.Globalization.CultureInfo.CurrentCulture) : Label;

    /// <summary>Whether it is masked until revealed: every type but Text, URL, Email, Date and Checkbox.</summary>
    internal bool IsMasked { get; }

    /// <summary>A value shown in the clear as drawn, its control characters made visible; empty for a masked one, which <see cref="Reveal"/> draws.</summary>
    internal string Shown { get; private set; }

    /// <summary>Copies the value, which the clipboard clears as every copy does.</summary>
    internal AsyncRelayCommand CopyCommand { get; }

    /// <summary>Whether the field is still held, so it can be added to an item.</summary>
    internal bool IsHeld => _field is not null;

    /// <summary>Whether adding the field to <paramref name="item"/> would replace a value the item holds; false once dropped.</summary>
    internal bool Replaces(Vault vault, EntryName item) => _field is { } held && ShareReceipt.Replaces(vault, item, held);

    /// <summary>The write that adds the field to <paramref name="item"/>, or null once dropped.</summary>
    internal Func<Vault, bool>? AddingTo(EntryName item) => _field is { } held ? vault => ShareReceipt.AddToField(vault, item, held) : null;

    /// <inheritdoc/>
    public int MaskedLength => 12;

    /// <inheritdoc/>
    public string? Reveal() => _field?.Value;

    /// <inheritdoc/>
    public void Conceal()
    {
    }

    /// <summary>Drops the value.</summary>
    internal void Forget()
    {
        _field = null;
        Shown = string.Empty;
    }
}

/// <summary>What would drop a received share that no longer opens, which the receive sheet asks about first.</summary>
internal enum ShareLeave
{
    /// <summary>Close, Escape or the ✕.</summary>
    Close = 0,

    /// <summary>A lock the person asked for.</summary>
    Lock = 1,

    /// <summary>Quitting keypaste.</summary>
    Quit = 2,
}

/// <summary>
/// The sheet a share link opens in: keypaste asks the link's service whether it still opens, spending nothing, and says how
/// often and until when it opens before Open spends a view; then it decrypts it here and shows its fields, each copied by a
/// press. Add to vault makes them a new item; Add to an item's field writes one of them into an item already there; each
/// says what it did and offers Undo.
/// </summary>
/// <remarks>
/// Before Open it says what opening tells the sender: who opened it, where this computer is signed in to a keypaste
/// account, which the open then carries. The service names the sender, as it attests them, and sends the passphrase check
/// only with the open (THREATS T-33), so the sheet names the sender once it opened, asks for the passphrase of a link this
/// app made after the view is spent, and takes a mistyped one again from the envelope it holds without spending another;
/// a link keypaste 1.0.0 made still has its check in the free check, so its passphrase is asked for and checked first. Where the server no longer takes that
/// sign-in nothing opens, and the sheet offers to sign in again rather than opening without it.
/// A link made on a host other than keypaste's own asks first, naming the host, since any page could hand keypaste a link
/// to anywhere. What it shows stays until it is added or the person closes it; while the link would not open again, closing,
/// a lock or a quit the person asked for asks first. A lock that must happen drops it, and the shell says so.
/// </remarks>
internal sealed partial class ReceiveShareViewModel : ObservableObject, IDisposable
{
    private ShareAddress? _address;
    private readonly ShareOpener _opener;
    private readonly ClipboardCountdown _clipboard;
    private readonly Func<IReadOnlyList<SaveInChoice>> _places;
    private readonly Action<string, ToastAction?> _done;
    private readonly Action _close;
    private readonly TimeProvider _clock;
    private readonly HashSet<string> _kept = new(StringComparer.Ordinal);
    private readonly AccountSignIn? _account;
    private readonly TermsGate? _terms;
    private SharePayload? _payload;
    private ShareHeld? _held;
    private string? _sharedBy;
    private SignedInAccount? _opensAs;
    private Action? _afterLeave;
    private Action? _afterStay;
    private bool _letGo;
    private bool _disposed;

    /// <param name="address">The link, or null to ask for one to be pasted, as File › Open share link… does.</param>
    /// <param name="opener">Opens it on its own service.</param>
    /// <param name="clipboard">Where a copied value goes, with its clear countdown.</param>
    /// <param name="places">The unlocked vaults an item can be added to.</param>
    /// <param name="done">Says what an add did, with its Undo.</param>
    /// <param name="close">Closes the sheet.</param>
    /// <param name="clock">Says how long the link has left.</param>
    /// <param name="account">Signs this computer in again where the server no longer takes its sign-in; null offers no sign-in.</param>
    /// <param name="terms">Asks for the terms of use before that sign-in; null asks nothing.</param>
    internal ReceiveShareViewModel(
        ShareAddress? address,
        ShareOpener opener,
        ClipboardCountdown clipboard,
        Func<IReadOnlyList<SaveInChoice>> places,
        Action<string, ToastAction?> done,
        Action close,
        TimeProvider? clock = null,
        AccountSignIn? account = null,
        TermsGate? terms = null)
    {
        ArgumentNullException.ThrowIfNull(opener);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(places);
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(close);

        _address = address;
        _opener = opener;
        _clipboard = clipboard;
        _places = places;
        _done = done;
        _close = close;
        _clock = clock ?? TimeProvider.System;
        _account = account;
        _terms = terms;
        Passphrase = new SecretField(clipboard);
        OpenCommand = new AsyncRelayCommand(OpenPressedAsync, () => !IsBusy && (AsksLink ? LinkText.Trim().Length > 0 : AsksHost || CanRetry || IsReady && (!NeedsPassphrase || Passphrase.HasValue)));
        Passphrase.PropertyChanged += (_, _) => OpenCommand.NotifyCanExecuteChanged();
        CloseCommand = new RelayCommand(() =>
        {
            if (!AskBeforeLeaving(ShareLeave.Close, _close))
            {
                _close();
            }
        }, () => !IsOpening);
        ConfirmLeaveCommand = new RelayCommand(() =>
        {
            var then = _afterLeave;
            _letGo = true;
            _afterStay = null;
            CancelLeave();
            then?.Invoke();
        });
        CancelLeaveCommand = new RelayCommand(() =>
        {
            var stayed = _afterStay;
            CancelLeave();
            stayed?.Invoke();
        });
        AddToVaultCommand = new AsyncRelayCommand(AddToVaultAsync, () => IsOpened && SaveIn is not null && Title.Trim().Length > 0);
        BeginAddToItemCommand = new RelayCommand(BeginAddToItem, () => IsOpened && SaveIn is not null);
        AddToItemCommand = new AsyncRelayCommand(AddToItemAsync, () => IsAddingToItem && TargetItem is not null && TargetField is not null);
        CancelAddToItemCommand = new RelayCommand(() => IsAddingToItem = false);
        AsksLink = address is null;
        Status = AsksLink ? Resources.Strings.ShareLinkPasteHint : Resources.Strings.CheckingTheLink;
        if (address is not null)
        {
            Address(address);
        }
    }

    /// <summary>Asks the service whether the link opens, spending nothing, unless it was made elsewhere, or is yet to be pasted, and the person has not said to.</summary>
    internal Task StartAsync() => AsksHost || AsksLink ? Task.CompletedTask : PeekAsync();

    /// <summary>Whether the sheet asks for a link to be pasted.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    internal partial bool AsksLink { get; private set; }

    /// <summary>The link pasted, while <see cref="AsksLink"/>; a whole link is read at once, which spends nothing.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    internal partial string LinkText { get; set; } = string.Empty;

    partial void OnLinkTextChanged(string value)
    {
        if (AsksLink && ShareAddress.TryRead(value, out _))
        {
            Peeking = OpenPressedAsync();
        }
    }

    /// <summary>The read a pasted link started, for a test to wait on.</summary>
    internal Task Peeking { get; private set; } = Task.CompletedTask;

    /// <summary>The host a link made elsewhere names.</summary>
    [ObservableProperty]
    internal partial string Host { get; private set; } = string.Empty;

    /// <summary>Whether the link was made on a host other than keypaste's, which the person agrees to before anything is fetched.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    internal partial bool AsksHost { get; private set; }

    /// <summary>Whether the service said the link opens, so the sheet says how often and until when before Open spends a view.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    internal partial bool IsReady { get; private set; }

    /// <summary>Before anything is spent: how many times the link still opens, and that opening it here uses one.</summary>
    [ObservableProperty]
    internal partial string OpensWarning { get; private set; } = string.Empty;

    /// <summary>How long the link still opens, in words, or empty where the service did not say.</summary>
    [ObservableProperty]
    internal partial string ExpiresText { get; private set; } = string.Empty;

    /// <summary>"From alice@example.com", as keypaste's server attests the sender, or empty where it does not say.</summary>
    [ObservableProperty]
    internal partial string SenderText { get; private set; } = string.Empty;

    /// <summary>What opening tells the sender: who opened it where this computer's keypaste sign-in goes with the open, else only that it was.</summary>
    [ObservableProperty]
    internal partial string PrivacyText { get; private set; } = string.Empty;

    /// <summary>Whether the server no longer takes this computer's sign-in, so the sheet asks for it again in place of Open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmCommand))]
    internal partial bool NeedsSignIn { get; private set; }

    /// <summary>The sign-in the sheet shows while <see cref="NeedsSignIn"/>, or null where it offers none.</summary>
    [ObservableProperty]
    internal partial AccountSignInViewModel? SignIn { get; private set; }

    /// <summary>The sign-in again that started, for a test to wait on.</summary>
    internal Task SigningIn { get; private set; } = Task.CompletedTask;

    /// <summary>Whether the link needs its passphrase.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    internal partial bool NeedsPassphrase { get; private set; }

    /// <summary>The passphrase its sender gave.</summary>
    internal SecretField Passphrase { get; }

    /// <summary>Whether the service is being asked.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    internal partial bool IsBusy { get; private set; }

    /// <summary>Whether a view is being spent, which Close waits for, since closing then would lose what it fetched.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    internal partial bool IsOpening { get; private set; }

    /// <summary>Whether the share opened and its fields are listed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsStatus), nameof(ShowsOpenedActions))]
    [NotifyCanExecuteChangedFor(nameof(AddToVaultCommand), nameof(BeginAddToItemCommand))]
    internal partial bool IsOpened { get; private set; }

    /// <summary>Whether Add to vault and Close show: once open, and not while asking to leave.</summary>
    internal bool ShowsOpenedActions => IsOpened && !IsAskingToLeave;

    /// <summary>Whether the status line shows, before the share opened.</summary>
    internal bool ShowsStatus => !IsOpened;

    /// <summary>What the sheet is doing, or why the link did not open, and whether a view was used.</summary>
    [ObservableProperty]
    internal partial string Status { get; private set; } = string.Empty;

    /// <summary>Whether <see cref="Status"/> says something went wrong.</summary>
    [ObservableProperty]
    internal partial bool IsError { get; private set; }

    /// <summary>Whether asking again could help: the service could not be reached or answered oddly. A link that is gone cannot.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    [NotifyPropertyChangedFor(nameof(OpenLabel))]
    internal partial bool CanRetry { get; private set; }

    /// <summary>Whether the sheet offers Open, or Try again: never for a link that is gone.</summary>
    [ObservableProperty]
    internal partial bool OffersOpen { get; private set; } = true;

    /// <summary>What the primary says: Try again after a failure, Open otherwise.</summary>
    internal string OpenLabel => CanRetry ? Resources.Strings.TryAgain : Resources.Strings.Open;

    /// <summary>The share's title, sanitized.</summary>
    [ObservableProperty]
    internal partial string SharedTitle { get; private set; } = string.Empty;

    /// <summary>Once open: whether the link opens again, and what to do before closing.</summary>
    [ObservableProperty]
    internal partial string ViewsLeftText { get; private set; } = string.Empty;

    /// <summary>How many more times the link opens, as the service said when it opened, or null.</summary>
    internal int? ViewsLeft { get; private set; }

    /// <summary>The fields it held.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<ReceivedFieldRow> Fields { get; private set; } = [];

    /// <summary>
    /// Whether closing would lose what it shows for good: it opened, not every field went into a vault, the link will not
    /// open again, and the person has not already agreed to let it go.
    /// </summary>
    internal bool LosesOnClose => !_disposed && !_letGo && ViewsLeft is null or <= 0 && (IsOpened && Fields.Any(row => !_kept.Contains(row.Name)) || _held is not null);

    /// <summary>Whether the sheet holds something another link must not replace: a share on screen not yet kept, one waiting for its passphrase, or a view being spent.</summary>
    internal bool IsHolding => IsOpening || _held is not null || IsOpened && Fields.Any(row => !_kept.Contains(row.Name));

    /// <summary>What the sheet asks before dropping a share that will not open again, or null while it asks nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAskingToLeave), nameof(LeaveQuestion), nameof(LeaveLabel), nameof(ConfirmCommand), nameof(CancelKeyCommand), nameof(ShowsOpenedActions))]
    internal partial ShareLeave? Leaving { get; private set; }

    internal bool IsAskingToLeave => Leaving is not null;

    /// <summary>The question, which says the link will not open again.</summary>
    internal string LeaveQuestion => Leaving switch
    {
        ShareLeave.Lock => Resources.Strings.ThisLinkWontOpenAgainLockAnyway,
        ShareLeave.Quit => Resources.Strings.ThisLinkWontOpenAgainQuitAnyway,
        _ => Resources.Strings.ThisLinkWontOpenAgainCloseAnyway,
    };

    /// <summary>The action, named by its result.</summary>
    internal string LeaveLabel => Leaving switch
    {
        ShareLeave.Lock => Resources.Strings.LockLabel,
        ShareLeave.Quit => Resources.Strings.Quit,
        _ => Resources.Strings.Close,
    };

    /// <summary>The title the new item takes; Add to vault starts it as the share's, made free in the chosen vault.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddToVaultCommand))]
    internal partial string Title { get; set; } = string.Empty;

    /// <summary>The unlocked vaults to add to.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<SaveInChoice> Places { get; private set; } = [];

    /// <summary>Whether there is more than one vault to choose from.</summary>
    internal bool ChoosesPlace => Places.Count > 1;

    /// <summary>The vault an add writes to.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddToVaultCommand), nameof(BeginAddToItemCommand))]
    internal partial SaveInChoice? SaveIn { get; set; }

    partial void OnSaveInChanged(SaveInChoice? value)
    {
        using (var read = value?.Session.Read() ?? VaultRead.Locked)
        {
            Title = read.Vault is { } vault && _payload is { } payload ? ShareReceipt.FreeTitle(vault, payload.Title) : Title;
        }

        Items = ListItems(value);
        TargetItem = null;
    }

    /// <summary>Whether Add to an item's field shows its form.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddToItemCommand))]
    internal partial bool IsAddingToItem { get; private set; }

    /// <summary>The items of the chosen vault, by path.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Items { get; private set; } = [];

    /// <summary>The item a field is added to, one of <see cref="Items"/>.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddToItemCommand))]
    [NotifyPropertyChangedFor(nameof(ReplaceNote))]
    internal partial string? TargetItem { get; set; }

    /// <summary>The shared field to add.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddToItemCommand))]
    [NotifyPropertyChangedFor(nameof(ReplaceNote))]
    internal partial ReceivedFieldRow? TargetField { get; set; }

    /// <summary>What adding the field to the item replaces, or empty.</summary>
    internal string ReplaceNote
    {
        get
        {
            using var read = SaveIn?.Session.Read() ?? VaultRead.Locked;

            return TargetField is { IsHeld: true } shared && Target() is { } item && read.Vault is { } vault && shared.Replaces(vault, item)
                ? UseText.ShareReplaces(shared.Spoken)
                : string.Empty;
        }
    }

    /// <summary>A calm sentence when an add did not work, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    internal partial string? Error { get; private set; }

    internal bool HasError => Error is not null;

    /// <summary>Opens the link: reads a pasted one, agrees to its host, spends a view once it is ready, or asks again after a failure.</summary>
    internal AsyncRelayCommand OpenCommand { get; }

    /// <summary>Closes the sheet, first asking where that loses a share that will not open again.</summary>
    internal RelayCommand CloseCommand { get; }

    /// <summary>Does what <see cref="Leaving"/> asked about.</summary>
    internal RelayCommand ConfirmLeaveCommand { get; }

    /// <summary>Takes the question back, keeping the share.</summary>
    internal RelayCommand CancelLeaveCommand { get; }

    /// <summary>Adds the share as a new item.</summary>
    internal AsyncRelayCommand AddToVaultCommand { get; }

    /// <summary>Shows the form that adds one field to an item.</summary>
    internal RelayCommand BeginAddToItemCommand { get; }

    /// <summary>Adds the chosen field to the chosen item.</summary>
    internal AsyncRelayCommand AddToItemCommand { get; }

    /// <summary>Hides that form.</summary>
    internal RelayCommand CancelAddToItemCommand { get; }

    /// <summary>What Return presses: Open before it opens, Add to item in its form, Add to vault once open; nothing while asking to leave, since leaving loses the share.</summary>
    internal System.Windows.Input.ICommand? ConfirmCommand =>
        IsAskingToLeave ? null
        : IsOpened ? (IsAddingToItem ? AddToItemCommand : AddToVaultCommand)
        : NeedsSignIn ? (SignIn is { IsWaiting: false } signIn ? signIn.SendCommand : null)
        : OpenCommand;

    /// <summary>What Escape presses: it takes back a question to leave, and otherwise closes as Close does.</summary>
    internal System.Windows.Input.ICommand CancelKeyCommand => IsAskingToLeave ? CancelLeaveCommand : CloseCommand;

    partial void OnIsOpenedChanged(bool value) => OnPropertyChanged(nameof(ConfirmCommand));

    partial void OnIsAddingToItemChanged(bool value) => OnPropertyChanged(nameof(ConfirmCommand));

    /// <summary>
    /// Asks before <paramref name="leave"/> drops a share that will not open again, running <paramref name="then"/> once the
    /// person agrees; false where nothing would be lost, and the caller goes ahead.
    /// </summary>
    /// <param name="leave">What leaving would do.</param>
    /// <param name="then">Runs once the person confirms.</param>
    /// <param name="stayed">Runs if the person stays instead, or the share closes with the question unanswered.</param>
    internal bool AskBeforeLeaving(ShareLeave leave, Action then, Action? stayed = null)
    {
        ArgumentNullException.ThrowIfNull(then);

        if (!LosesOnClose)
        {
            return false;
        }

        var earlier = _afterStay;
        _afterLeave = then;
        _afterStay = stayed;
        earlier?.Invoke();
        IsAddingToItem = false;
        Leaving = leave;
        return true;
    }

    /// <summary>Says that a newer link was not opened over this share, and that nothing of it was used.</summary>
    internal void SayAnotherLinkWaits() => Error = Resources.Strings.CloseTheOpenShareFirst;

    private void CancelLeave()
    {
        _afterLeave = null;
        _afterStay = null;
        Leaving = null;
    }

    /// <summary>Drops every value the share held.</summary>
    public void Dispose()
    {
        _disposed = true;
        foreach (var row in Fields)
        {
            row.Forget();
        }

        Fields = [];
        _payload = null;
        _held = null;
        _opensAs = null;
        _afterLeave = null;
        var stayed = _afterStay;
        _afterStay = null;
        stayed?.Invoke();
        TargetField = null;
        Passphrase.Dispose();
        SignIn?.Dispose();
    }

    private void Address(ShareAddress address)
    {
        _address = address;
        Host = address.Endpoint.Authority;
        AsksHost = address.IsElsewhere;
        if (AsksHost)
        {
            Status = UseText.ShareFromHost(Host);
        }
    }

    private Task OpenPressedAsync()
    {
        if (AsksLink)
        {
            if (!ShareAddress.TryRead(LinkText, out var address))
            {
                IsError = true;
                Status = Resources.Strings.ThatIsNotAShareLink;
                return Task.CompletedTask;
            }

            LinkText = string.Empty;
            AsksLink = false;
            IsError = false;
            Status = Resources.Strings.CheckingTheLink;
            Address(address);
            return StartAsync();
        }

        return AsksHost || CanRetry || !IsReady ? PeekAsync() : OpenAsync();
    }

    /// <summary>Asks whether the link opens, how often and until when; this spends no view.</summary>
    private async Task PeekAsync()
    {
        if (_address is not { } address)
        {
            return;
        }

        AsksHost = false;
        CanRetry = false;
        IsBusy = true;
        IsError = false;
        Status = Resources.Strings.CheckingTheLink;
        ShareOpened peeked;
        try
        {
            peeked = await _opener.PeekAsync(address, CancellationToken.None).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }

        if (_disposed)
        {
            return;
        }

        switch (peeked.End)
        {
            case ShareOpenEnd.Opened or ShareOpenEnd.NeedsPassphrase:
                NeedsPassphrase = peeked.End == ShareOpenEnd.NeedsPassphrase;
                OpensWarning = UseText.ShareOpensWarning(peeked.ViewsLeft ?? 1);
                ExpiresText = peeked.ExpiresAt is { } expires ? UseText.ShareExpiresIn(expires - _clock.GetUtcNow()) : string.Empty;
                Sender(null);
                _opensAs = peeked.OpensAs;
                PrivacyText = UseText.ShareOpeningTells(_opensAs is { } account ? EntryNameSanitizer.SanitizeProse(account.Email).Text : null);
                Status = NeedsPassphrase ? Resources.Strings.ThisLinkNeedsItsPassphrase : string.Empty;
                OffersOpen = true;
                IsReady = true;
                return;

            case ShareOpenEnd.Gone:
                Fail(peeked.Message, retry: false);
                return;

            default:
                Fail(peeked.Message, retry: true);
                return;
        }
    }

    /// <summary>Spends a view, then decrypts what the service sent here; once it holds an envelope waiting for its passphrase, decrypts that, spending nothing.</summary>
    private async Task OpenAsync()
    {
        if (_address is not { } address)
        {
            return;
        }

        // A passphrase typed before Open is checked against the check a link 1.0.0 made still sends, before its view is spent.
        var typed = NeedsPassphrase ? Passphrase.Compose().ToCharArray() : [];
        if (_held is { } held)
        {
            // Deriving a passphrase's key takes a moment, so it is off the UI thread.
            IsBusy = true;
            ShareOpened unsealed;
            try
            {
                unsealed = await Task.Run(() => ShareOpener.Unseal(held, typed)).ConfigureAwait(true);
            }
            finally
            {
                Array.Clear(typed);
                IsBusy = false;
            }

            if (!_disposed)
            {
                Opened(unsealed);
            }

            return;
        }

        IsBusy = true;
        IsOpening = true;
        IsError = false;
        Status = Resources.Strings.OpeningTheLink;
        ShareOpened opened;
        try
        {
            opened = await _opener.OpenAsync(address, typed, _opensAs, CancellationToken.None).ConfigureAwait(true);
        }
        finally
        {
            Array.Clear(typed);
            IsBusy = false;
            IsOpening = false;
        }

        if (!_disposed)
        {
            Opened(opened);
        }
    }

    private void Opened(ShareOpened opened)
    {
        ViewsLeft = opened.ViewsLeft;
        switch (opened.End)
        {
            case ShareOpenEnd.Opened:
                _held = null;
                Show(opened);
                return;

            case ShareOpenEnd.NeedsPassphrase:
                _held = opened.Held;
                NeedsPassphrase = true;
                IsError = false;
                Status = _held is null ? Resources.Strings.ThisLinkNeedsItsPassphrase : Resources.Strings.ThisLinkNeedsItsPassphraseAfterOpen;
                return;

            case ShareOpenEnd.WrongPassphrase:
                _held = opened.Held;
                Passphrase.Clear();
                IsError = true;
                Status = SharingViewModel.Sentence(opened.Message);
                return;

            case ShareOpenEnd.Gone:
                Fail(opened.Message, retry: false);
                return;

            case ShareOpenEnd.SignInExpired:
                AskToSignInAgain();
                return;

            default:
                // A view that was used cannot be asked for again; one that may have been can, and the service says which.
                Fail(opened.Message, retry: opened.Spent != ShareViewSpent.Yes || opened.ViewsLeft > 0);
                return;
        }
    }

    private void Fail(string message, bool retry)
    {
        _held = null;
        IsReady = false;
        NeedsPassphrase = false;
        Passphrase.Clear();
        IsError = true;
        CanRetry = retry;
        OffersOpen = retry;
        Status = SharingViewModel.Sentence(message) + (retry ? string.Empty : " " + Resources.Strings.AskWhoeverSentItForANewLink);
    }

    /// <summary>
    /// Puts the sign-in in place of Open: the sign-in this computer had is gone, and the person was told the link opens as
    /// it, so it does not open without one. Once signed in, the sheet asks the service again and says who it opens as.
    /// </summary>
    private void AskToSignInAgain()
    {
        var expired = _opensAs;
        _opensAs = null;
        IsReady = false;
        NeedsPassphrase = false;
        Passphrase.Clear();
        IsError = true;
        CanRetry = false;
        OffersOpen = false;
        Status = Resources.Strings.ShareSignInExpired;

        if (_account is null || SignIn is not null)
        {
            NeedsSignIn = SignIn is not null;
            return;
        }

        var signIn = new AccountSignInViewModel(_account, _clock, _terms) { Email = expired?.Email ?? string.Empty };
        signIn.SignedIn += (_, _) =>
        {
            NeedsSignIn = false;
            SigningIn = PeekAsync();
        };
        signIn.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AccountSignInViewModel.IsWaiting))
            {
                OnPropertyChanged(nameof(ConfirmCommand));
            }
        };
        SignIn = signIn;
        NeedsSignIn = true;
    }

    private void Sender(string? sharedBy)
    {
        _sharedBy = sharedBy;
        SenderText = sharedBy is null ? string.Empty : UseText.ShareFrom(EntryNameSanitizer.SanitizeProse(sharedBy).Text);
    }

    private void Show(ShareOpened opened)
    {
        _payload = opened.Payload!;
        Sender(opened.SharedBy ?? _sharedBy);
        Passphrase.Clear();
        NeedsPassphrase = false;
        IsReady = false;
        SharedTitle = EntryNameSanitizer.Sanitize(_payload.Title).Text;
        ViewsLeft = opened.ViewsLeft;
        ViewsLeftText = UseText.ShareOpenedNote(opened.ViewsLeft ?? 0);
        Fields = [.. _payload.Fields.Select(field => new ReceivedFieldRow(field, _clipboard))];
        Places = _places();
        OnPropertyChanged(nameof(ChoosesPlace));
        SaveIn = Places.Count > 0 ? Places[0] : null;
        TargetField = Fields.Count > 0 ? Fields[0] : null;
        IsOpened = true;
    }

    private async Task AddToVaultAsync()
    {
        if (_payload is not { } payload || SaveIn is not { } place)
        {
            return;
        }

        var title = Title.Trim();
        var sharedBy = _sharedBy;
        var write = await place.Session.WriteAsync(vault => ShareReceipt.AddItem(vault, payload, title, sharedBy), _ => true).ConfigureAwait(true);
        if (write.Problem("add it again") is { } problem)
        {
            Error = problem;
            return;
        }

        var made = write.Value!.Name;
        var skipped = write.Value.Skipped;
        _kept.UnionWith(Fields.Select(field => field.Name));
        _done(
            UseText.ShareAddedItem(EntryNameSanitizer.Sanitize(made.Title).Text, place.Vault, skipped.Count),
            new ToastAction(Resources.Strings.Undo, () => _ = UndoAsync(place.Session, vault => vault.RemoveEntry(made) != DeletionOutcome.NothingMatched)));
        _close();
    }

    /// <summary>Says when a toast's Undo, which runs after the sheet may have closed, could not put things back.</summary>
    internal Action<string>? UndoRefused { get; init; }

    private async Task UndoAsync(AppVaultSession session, Func<Vault, bool> undo)
    {
        var write = await session.WriteAsync(undo, changed => changed).ConfigureAwait(true);
        var refused = write.Outcome == WriteOutcome.NothingToSave
            ? "That could not be undone, because the vault has changed since. Nothing was changed. Make the change by hand."
            : write.Problem("undo it again");

        if (refused is not null)
        {
            UndoRefused?.Invoke(refused);
        }
    }

    private void BeginAddToItem()
    {
        Items = ListItems(SaveIn);
        IsAddingToItem = true;
    }

    private async Task AddToItemAsync()
    {
        if (TargetField is not { IsHeld: true } field || Target() is not { } item || SaveIn is not { } place || field.AddingTo(item) is not { } adding)
        {
            return;
        }

        var label = field.Spoken;
        var write = await place.Session.WriteAsync(adding, written => written).ConfigureAwait(true);
        if (write.Problem("add it again") is { } problem)
        {
            Error = problem;
            return;
        }

        if (write.Outcome == WriteOutcome.NothingToSave)
        {
            Error = Resources.Strings.ThatItemIsNotInThisVaultAnyMore;
            return;
        }

        // The item's history keeps what it held, newest first, so Undo puts back the revision the add replaced.
        _kept.Add(field.Name);
        Error = null;
        _done(
            UseText.ShareAddedField(label, EntryNameSanitizer.Sanitize(item.Title).Text),
            new ToastAction(Resources.Strings.Undo, () => _ = UndoAsync(place.Session, vault => vault.RestoreRevision(item, 0))));

        // The sheet stays while a field it shows has gone nowhere yet, so adding one does not lose the others.
        if (Fields.All(shown => _kept.Contains(shown.Name)))
        {
            _close();
            return;
        }

        IsAddingToItem = false;
        TargetField = Fields.FirstOrDefault(shown => !_kept.Contains(shown.Name));
    }

    private EntryName? Target()
    {
        using var read = SaveIn?.Session.Read() ?? VaultRead.Locked;

        if (TargetItem is not { } path || read.Vault is not { } vault)
        {
            return null;
        }

        try
        {
            return vault.Find(path) is { } found ? EntryName.Of(found) : null;
        }
        catch (VaultException)
        {
            // Two items share the path, so the list offers it once and neither is picked by it.
            return null;
        }
    }

    private static List<string> ListItems(SaveInChoice? place)
    {
        using var read = place?.Session.Read() ?? VaultRead.Locked;

        return read.Vault is { } vault
            ? [.. vault.ReadEntries().Select(entry => entry.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase)]
            : [];
    }
}
