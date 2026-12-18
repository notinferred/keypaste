using Avalonia.Data.Converters;
using Keypaste.Core;
using Keypaste.Core.Online;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.ViewModels.Settings;

namespace Keypaste.Desktop.ViewModels;

/// <summary>How a share's status dot is drawn.</summary>
internal enum ShareStatusTone
{
    /// <summary>Gone, expired or not known.</summary>
    Muted = 0,

    /// <summary>Opened at least once and still opening: blue, since several links can be partly used and amber is one per view.</summary>
    Info = 1,

    /// <summary>Still opening and not opened yet.</summary>
    Ok = 2,
}

/// <summary>
/// One share link in the Sharing screen's list: names and limits, never a key or a value.
/// <c>Opens</c> is whether the link may still open, so revoking it means something.
/// </summary>
/// <param name="Id">The link's id, which a revoke names.</param>
/// <param name="What">The item shared, by path.</param>
/// <param name="Detail">The second line, who it went to and its limits in words: For sam@acme.dev · 1 view · 1 hour · needs a passphrase.</param>
/// <param name="Status">What the share server last said of it, or empty before anything was asked.</param>
/// <param name="StatusTone">How its status dot is drawn.</param>
/// <param name="Opens">Whether it may still open.</param>
internal sealed record SharingRow(string Id, string What, string Detail, string Status, ShareStatusTone StatusTone, bool Opens)
{
    internal bool IsOk => StatusTone == ShareStatusTone.Ok;

    internal bool IsInfo => StatusTone == ShareStatusTone.Info;

    /// <summary>A link that may still open is revoked; one that cannot is only forgotten.</summary>
    internal string RevokeLabel => Opens ? Strings.RevokeEllipsis : Strings.Remove;

    /// <summary>Whether the row is asking to confirm its revoke, which cannot be undone.</summary>
    internal bool IsConfirming { get; init; }

    internal string ConfirmText => $"Revoke the link to {What}? It stops working for good.";

    /// <summary>
    /// Who opened it and when, one open a line, as the share server attests it to the sender; empty before the server was
    /// asked, where it keeps no receipt, or where the line would only repeat <see cref="Status"/>.
    /// </summary>
    internal string Receipt { get; init; } = string.Empty;
}

/// <summary>One of an item's fields the Share sheet offers, checked to go in the link.</summary>
/// <param name="Name">The field's name as a share names it: <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's.</param>
/// <param name="Label">The field's name as a person reads it.</param>
internal sealed partial class ShareFieldChoice(string Name, string Label) : ObservableObject
{
    internal string Name { get; } = Name;

    internal string Label { get; } = Label;

    /// <summary>Whether the link carries it.</summary>
    [ObservableProperty]
    internal partial bool IsChecked { get; set; } = true;
}

/// <summary>
/// The Sharing screen: the links made from this vault, and the form that makes one.
/// </summary>
/// <remarks>
/// The link carries the key, which keypaste does not keep, so the sheet that made it shows it until Done, with Copy, and the
/// list of links can never show it again. It goes to the clipboard as every copied value does, cleared by the same countdown.
/// Everything read out of the vault goes on <see cref="Dispose"/>, which the shell calls on every lock. Nothing is asked of
/// the network because the screen opened: statuses and who opened each link are checked on request, and whether the share
/// server takes links is learned from its answer.
/// </remarks>
internal sealed partial class SharingViewModel : ObservableObject, IDisposable
{
    /// <summary>What <see cref="Ttl"/> offers.</summary>
    internal static readonly IReadOnlyList<string> TtlOptions = ["1h", "24h", "7d"];

    /// <summary>Says one of <see cref="TtlOptions"/> as the dialog offers it.</summary>
    public static readonly FuncValueConverter<string, string> TtlInWords = new(ttl => ttl switch
    {
        "1h" => "1 hour",
        "24h" => "24 hours",
        "7d" => "7 days",
        _ => ttl ?? string.Empty,
    });

    /// <summary>What <see cref="Views"/> offers.</summary>
    internal static readonly IReadOnlyList<int> ViewOptions = [1, 3, 10];

    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly ShareService _service;
    private readonly Action<string> _showToast;
    private readonly bool _misconfigured;
    private readonly TermsGate? _terms;
    private Dictionary<string, EntryName> _entries = new(StringComparer.Ordinal);
    private EntryName? _item;

    private string _recipient = string.Empty;
    private string _ttl = "24h";

    /// <param name="session">The open vault.</param>
    /// <param name="clipboard">Where the link goes, with its clear countdown.</param>
    /// <param name="service">The share server's client.</param>
    /// <param name="showToast">Says what a share or revocation did.</param>
    /// <param name="unavailable">Why no link can be made from here at all, such as an endpoint that did not resolve, or null.</param>
    /// <param name="what">The entry an item's Share… opened this for, fixed for the dialog; null for Settings' list of links.</param>
    /// <param name="cancel">What the dialog's Cancel and Done do.</param>
    /// <param name="account">Signs this computer in to the keypaste account links on keypaste.com need; null where links go elsewhere.</param>
    /// <param name="terms">Asks for the terms of use before a link on keypaste.com is made or signed in for; null asks nothing.</param>
    internal SharingViewModel(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        ShareService service,
        Action<string>? showToast = null,
        string? unavailable = null,
        EntryName? what = null,
        Action? cancel = null,
        AccountSignIn? account = null,
        TermsGate? terms = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(service);

        _session = session;
        _clipboard = clipboard;
        _service = service;
        _showToast = showToast ?? (_ => { });
        _misconfigured = unavailable is not null;
        Passphrase = new SecretField(clipboard);
        Passphrase.Generate(SecretRecipe.For(PassphraseRecipe.Default));
        MadePassphrase = new SecretField(clipboard);
        ShownPassphrase = new SecretFieldReveal(MadePassphrase);
        CancelCommand = new RelayCommand(() => cancel?.Invoke());
        DoneCommand = new RelayCommand(() => cancel?.Invoke());
        CopyLinkCommand = new AsyncRelayCommand(() => Link is { } link ? CopyLinkAsync(link) : Task.CompletedTask);
        CopyPassphraseCommand = new AsyncRelayCommand(() => MadePassphrase.HasValue ? CopyPassphraseAsync(MadePassphrase.Compose()) : Task.CompletedTask);
        RevokeLinkCommand = new AsyncRelayCommand(async () =>
        {
            if (_made is { } made && await RevokeMadeAsync(made).ConfigureAwait(true))
            {
                cancel?.Invoke();
            }
        });

        CreateCommand = new AsyncRelayCommand(CreateAsync, () => SelectedWhat is not null && Unavailable is null && !NeedsAccount && (_item is null || Field.Length > 0));
        RevokeCommand = new AsyncRelayCommand(RevokeAsync, () => Selected is not null);
        RevokeRowCommand = new RelayCommand<SharingRow>(row =>
        {
            if (row is { Opens: true })
            {
                Confirm(row.Id);
            }
            else
            {
                Act(row);
            }
        },
        row => row is not null);
        ConfirmRevokeCommand = new RelayCommand<SharingRow>(Act);
        CancelRevokeCommand = new RelayCommand(() => Confirm(null));
        RefreshCommand = new AsyncRelayCommand(() => LoadAsync(online: true));
        Unavailable = unavailable;
        _item = what;

        if (account is not null)
        {
            SignIn = new AccountSignInViewModel(account, session.Clock, terms);
            _terms = terms;
            SignIn.SignedIn += (_, _) => NeedsAccount = false;
            SignIn.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AccountSignInViewModel.IsWaiting))
                {
                    OnPropertyChanged(nameof(ConfirmCommand));
                }
            };
            NeedsAccount = account.Current is null;
        }

        SelectedWhat = what is null ? null : RecommendationsViewModel.Shown(what);

        _ = LoadAsync(online: false);
    }

    /// <summary>What the Expires control offers.</summary>
#pragma warning disable CA1822
    internal IReadOnlyList<string> TtlChoices => TtlOptions;

    /// <summary>What the Views control offers.</summary>
    internal IReadOnlyList<int> ViewChoices => ViewOptions;
#pragma warning restore CA1822

    /// <summary>The links made from this vault, soonest to expire first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasRows))]
    internal partial IReadOnlyList<SharingRow> Rows { get; private set; } = [];

    internal bool HasRows => Rows.Count > 0;

    /// <summary>Whether the vault remembers no link.</summary>
    internal bool IsEmpty => Rows.Count == 0 && !IsLoading;

    /// <summary>Whether the links have not been read yet, while the list shows its loading rows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    internal partial bool IsLoading { get; private set; } = true;

    /// <summary>When the share server was last asked, said once beside Check status; opening the screen asks nothing.</summary>
    [ObservableProperty]
    internal partial string CheckedText { get; private set; } = Strings.NotCheckedYet;

    /// <summary>The entries that can be shared, by path; keypaste's own records are not among them.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> Candidates { get; private set; } = [];

    /// <summary>The row <see cref="RevokeCommand"/> acts on.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RevokeCommand))]
    internal partial SharingRow? Selected { get; set; }

    /// <summary>The path of the entry to share, one of <see cref="Candidates"/>.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    internal partial string? SelectedWhat { get; set; }

    /// <summary>The title of the item an item's Share… opened this for, as its pane draws it.</summary>
    internal string ItemTitle => _item is { } item ? EntryNameSanitizer.Sanitize(item.Title).Text : SelectedWhat ?? string.Empty;

    /// <summary>The item's UUID as a <see cref="Guid"/>, which picks its tile's hue as everywhere else.</summary>
    internal Guid ItemHue => Guid.TryParseExact(_item?.Uuid, "N", out var id) ? id : Guid.Empty;

    /// <summary>The item's fields with a value, each checked to go in the link; all of them by default, the whole item.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<ShareFieldChoice> FieldChoices { get; private set; } = [];

    /// <summary>Whether every field is checked, which shares the whole item; unchecking it leaves the password alone.</summary>
    internal bool IsWholeItem
    {
        get => FieldChoices.Count > 0 && FieldChoices.All(choice => choice.IsChecked);
        set
        {
            foreach (var choice in FieldChoices)
            {
                choice.IsChecked = value || choice.Name == "password" && FieldChoices.Any(other => other.Name == "password");
            }
        }
    }

    /// <summary>
    /// What the link carries, as <see cref="ShareRequest.Field"/> says it: the whole item, one field or several. Setting it
    /// checks those fields; Settings' list, with no item, keeps what was set.
    /// </summary>
    internal string Field
    {
        get => FieldChoices.Count == 0 ? _unpicked
            : IsWholeItem ? ShareService.WholeItem
            : ShareService.Pick(FieldChoices.Where(choice => choice.IsChecked).Select(choice => choice.Name));
        set
        {
            _unpicked = value ?? ShareService.WholeItem;
            IReadOnlyList<string> named = _unpicked switch
            {
                ShareService.WholeItem => [.. FieldChoices.Select(choice => choice.Name)],
                "login" => ["username", "password", "url"],
                _ => ShareService.Picked(_unpicked) ?? [_unpicked],
            };

            foreach (var choice in FieldChoices)
            {
                choice.IsChecked = named.Contains(choice.Name, StringComparer.Ordinal);
            }
        }
    }

    private string _unpicked = ShareService.WholeItem;

    private void OnChoiceChanged()
    {
        OnPropertyChanged(nameof(Field));
        OnPropertyChanged(nameof(IsWholeItem));
        CreateCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The item's fields with a value, read from the vault the item is in, by name and never by value.</summary>
    private void LoadChoices(Vault vault, EntryName item)
    {
        List<ShareFieldChoice> choices = [];
        try
        {
            if (vault.Find(item) is { } entry)
            {
                foreach (var (name, label, held) in new[]
                         {
                             ("username", Resources.Strings.Username, entry.Username),
                             ("password", Resources.Strings.Password, entry.Password),
                             ("url", Resources.Strings.URL, entry.Url),
                             ("notes", Resources.Strings.Notes, entry.Notes),
                         })
                {
                    if (held.Length > 0)
                    {
                        choices.Add(new ShareFieldChoice(name, label));
                    }
                }
            }

            foreach (var custom in vault.Fields(item) ?? [])
            {
                if (ShareService.IsPickable(custom.Name))
                {
                    choices.Add(new ShareFieldChoice(custom.Name, EntryNameSanitizer.Sanitize(custom.Name).Text));
                }
            }
        }
        catch (VaultException)
        {
            // Two items share the name; the share itself says so.
        }

        foreach (var choice in choices)
        {
            choice.PropertyChanged += (_, _) => OnChoiceChanged();
        }

        FieldChoices = choices;
        var kept = _unpicked;
        Field = kept;
        OnChoiceChanged();
    }

    /// <summary>A label for the person's own list. Never sent.</summary>
    internal string Recipient
    {
        get => _recipient;
        set => SetProperty(ref _recipient, value ?? string.Empty);
    }

    /// <summary>One of <see cref="TtlOptions"/>.</summary>
    internal string Ttl
    {
        get => _ttl;
        set => SetProperty(ref _ttl, value ?? "24h");
    }

    /// <summary>One of <see cref="ViewOptions"/>.</summary>
    [ObservableProperty]
    internal partial int Views { get; set; } = 1;

    /// <summary>
    /// Whether the recipient must also type a passphrase, sent to them separately; on by default with six generated words,
    /// since the link alone then grants only its views, and the passphrase check comes only with a spent one (THREATS T-33).
    /// </summary>
    [ObservableProperty]
    internal partial bool RequirePassphrase { get; set; } = true;

    partial void OnRequirePassphraseChanged(bool value)
    {
        if (value && !Passphrase.HasValue)
        {
            Passphrase.Generate(SecretRecipe.For(PassphraseRecipe.Default));
        }
    }

    /// <summary>What Escape would lose, for the dialog: a recipient or a passphrase typed before a link was made, or null.</summary>
    internal Func<string?> Draft => () => !IsMade && (_recipient.Trim().Length > 0 || Passphrase.HasValue && !Passphrase.IsGenerated) ? "this share link" : null;

    /// <summary>The link Create made, shown until Done; keypaste keeps no key, so nothing can show it again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMade), nameof(ShowsForm), nameof(ConfirmCommand))]
    internal partial string? Link { get; private set; }

    /// <summary>Whether a link was made, so the sheet shows it in place of its form.</summary>
    internal bool IsMade => Link is not null;

    /// <summary>The made link's terms: "Opens once. Expires in 24 hours."</summary>
    [ObservableProperty]
    internal partial string MadeTerms { get; private set; } = string.Empty;

    /// <summary>Copies the made link again, as any value is copied.</summary>
    internal AsyncRelayCommand CopyLinkCommand { get; }

    /// <summary>The made link's passphrase, wiped at Done, empty for a link without one; shown masked beside the link until revealed, to send another way.</summary>
    internal SecretField MadePassphrase { get; }

    /// <summary>What the masked passphrase beside the link draws when revealed.</summary>
    internal IRevealSource ShownPassphrase { get; }

    /// <summary>Whether the made link has a passphrase to show.</summary>
    [ObservableProperty]
    internal partial bool HasMadePassphrase { get; private set; }

    /// <summary>Copies the made link's passphrase, as any value is copied.</summary>
    internal AsyncRelayCommand CopyPassphraseCommand { get; }

    /// <summary>Closes the sheet once the link is made; the link keeps working.</summary>
    internal RelayCommand DoneCommand { get; }

    /// <summary>Revokes the link just made, then closes the sheet.</summary>
    internal AsyncRelayCommand RevokeLinkCommand { get; }

    private string? _made;

    /// <summary>The passphrase, entered through the masked field.</summary>
    internal SecretField Passphrase { get; }

    /// <summary>A calm sentence when something did not work, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    internal partial string? Error { get; private set; }

    internal bool HasError => Error is not null;

    /// <summary>The sign-in the dialog shows in place of its form while <see cref="NeedsAccount"/>; null where links need no account.</summary>
    internal AccountSignInViewModel? SignIn { get; }

    /// <summary>Whether a link would go to keypaste.com and this computer is not signed in to a keypaste account.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsForm), nameof(ConfirmCommand))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    internal partial bool NeedsAccount { get; private set; }

    /// <summary>Whether the dialog shows its form: signed in, and before the link is made.</summary>
    internal bool ShowsForm => !NeedsAccount && !IsMade;

    /// <summary>What Return presses: Done once the link is made, Send sign-in link while signing in, Create and copy link otherwise.</summary>
    internal System.Windows.Input.ICommand? ConfirmCommand =>
        IsMade ? DoneCommand
        : !NeedsAccount ? CreateCommand
        : SignIn is { IsWaiting: false } signIn ? signIn.SendCommand
        : null;

    /// <summary>Why no link can be made right now, or null while sharing is thought to work.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnavailable), nameof(CanRetry))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    internal partial string? Unavailable { get; private set; }

    internal bool IsUnavailable => Unavailable is not null;

    /// <summary>Whether trying again could change the answer: the server's could, a bad endpoint's cannot.</summary>
    internal bool CanRetry => Unavailable is not null && !_misconfigured;

    /// <summary>Uploads the share and copies its link.</summary>
    internal AsyncRelayCommand CreateCommand { get; }

    /// <summary>Closes the Share… dialog: before Create it makes no link, and after it the link keeps working, as Done does.</summary>
    internal RelayCommand CancelCommand { get; }

    /// <summary>Revokes the selected link and forgets it.</summary>
    internal AsyncRelayCommand RevokeCommand { get; }

    /// <summary>Asks about the live link on the row it is pressed for, or forgets a link that no longer opens.</summary>
    internal RelayCommand<SharingRow> RevokeRowCommand { get; }

    /// <summary>Revokes the link whose row asked.</summary>
    internal RelayCommand<SharingRow> ConfirmRevokeCommand { get; }

    /// <summary>Takes the question back.</summary>
    internal RelayCommand CancelRevokeCommand { get; }

    /// <summary>Asks the share server how many views each link has left.</summary>
    internal AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Nothing read out of the vault outlives this.</summary>
    public void Dispose()
    {
        Rows = [];
        Candidates = [];
        FieldChoices = [];
        Link = null;
        HasMadePassphrase = false;
        MadePassphrase.Dispose();
        _made = null;
        _entries = new(StringComparer.Ordinal);
        _item = null;
        Selected = null;
        SelectedWhat = null;
        Error = null;
        Passphrase.Dispose();
        SignIn?.Dispose();
    }

    private async Task CreateAsync()
    {
        Error = null;

        if (_session.Unlocked is null)
        {
            Error = "The vault is locked. Unlock it, then try again.";
            return;
        }

        if (_item is not { } entry && (SelectedWhat is null || !_entries.TryGetValue(SelectedWhat, out entry)))
        {
            Error = "Choose what to share.";
            return;
        }

        if (RequirePassphrase && !Passphrase.HasValue)
        {
            Error = "Type the passphrase the recipient will need, or turn the passphrase off.";
            return;
        }

        // A link on keypaste.com is one of keypaste's online services; one made elsewhere is not keypaste's to ask terms for.
        if (_terms is not null && !await _terms.AgreedFirstAsync(Strings.AgreeingMakesTheShareLink).ConfigureAwait(true))
        {
            return;
        }

        // Borrowed after the terms are answered, so the link is made from the copy open then.
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Error = "The vault is locked. Unlock it, then try again.";
            return;
        }

        using var passphrase = RequirePassphrase ? Buffer(Passphrase) : null;
        var request = new ShareRequest(entry, Field, TtlOf(_ttl), Views, passphrase, _recipient.Length == 0 ? null : _recipient);
        var outcome = await _service.CreateAsync(vault, request, CancellationToken.None).ConfigureAwait(true);

        if (!outcome.Ok)
        {
            if (outcome.Failure == ShareFailure.AccountRequired && SignIn is not null)
            {
                NeedsAccount = true;
            }
            else if (outcome.Failure is ShareFailure.Unavailable or ShareFailure.Network)
            {
                Unavailable = Sentence(outcome.Message);
            }
            else
            {
                Error = Sentence(outcome.Message);
            }

            return;
        }

        // The link stays on screen, so one the clipboard would not take is still there to copy.
        var info = outcome.Info!;
        _made = info.Id;
        MadeTerms = UseText.ShareTerms(info.Views, info.Expires - info.Created);
        Link = outcome.Link;
        MadePassphrase.Clear();
        if (RequirePassphrase)
        {
            MadePassphrase.TakeFrom(Passphrase);
        }

        HasMadePassphrase = MadePassphrase.HasValue;
        Passphrase.Clear();

        // A link made next gets its own passphrase, never this one again.
        if (RequirePassphrase)
        {
            Passphrase.Generate(SecretRecipe.For(PassphraseRecipe.Default));
        }
        await CopyLinkAsync(outcome.Link!).ConfigureAwait(true);

        if (_item is null)
        {
            await LoadAsync(online: true).ConfigureAwait(true);
        }
    }

    private async Task CopyLinkAsync(string link)
    {
        await _clipboard.CopyAsync(link, Strings.ShareLink).ConfigureAwait(true);
        Error = _clipboard.Failure is null ? null : Strings.TheLinkCouldNotBeCopied;
    }

    private async Task CopyPassphraseAsync(string passphrase)
    {
        await _clipboard.CopyAsync(passphrase, Strings.Passphrase).ConfigureAwait(true);
        Error = _clipboard.Failure is null ? null : Strings.ThePassphraseCouldNotBeCopied;
    }

    private async Task<bool> RevokeMadeAsync(string id)
    {
        Error = null;
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Error = "The vault is locked. Unlock it, then try again.";
            return false;
        }

        var outcome = await _service.RevokeAsync(vault, id, CancellationToken.None).ConfigureAwait(true);
        if (!outcome.Ok)
        {
            Error = outcome.Failure == ShareFailure.None ? Sentence(outcome.Message) : $"{Sentence(outcome.Message)} The link still opens.";
            return false;
        }

        _showToast("Revoked. The link no longer opens.");
        return true;
    }

    /// <summary>Makes the link again after the share server said it was unavailable.</summary>
    [RelayCommand]
    private Task RetryAsync()
    {
        Unavailable = null;
        return CreateAsync();
    }

    private void Confirm(string? id) => Rows = [.. Rows.Select(row => row with { IsConfirming = row.Id == id })];

    private void Act(SharingRow? row)
    {
        Selected = row;
        RevokeCommand.Press();
    }

    private async Task RevokeAsync()
    {
        Error = null;

        if (Selected is not { } row)
        {
            return;
        }

        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Error = "The vault is locked. Unlock it, then try again.";
            return;
        }

        var outcome = await _service.RevokeAsync(vault, row.Id, CancellationToken.None).ConfigureAwait(true);
        if (outcome.Ok)
        {
            _showToast(row.Opens ? "Revoked. The link no longer opens." : "Removed from the list.");
        }
        else
        {
            Error = outcome.Failure == ShareFailure.None
                ? Sentence(outcome.Message)
                : $"{Sentence(outcome.Message)} The link still opens.";
        }

        await LoadAsync(online: false).ConfigureAwait(true);
    }

    private async Task LoadAsync(bool online)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            Rows = [];
            Candidates = [];
            IsLoading = false;
            return;
        }

        Dictionary<string, EntryName> entries = new(StringComparer.Ordinal);
        HashSet<string> ambiguous = new(StringComparer.Ordinal);
        var held = vault.ReadEntries();
        foreach (var entry in held)
        {
            if (!entries.TryAdd(entry.Path, EntryName.Of(entry)))
            {
                ambiguous.Add(entry.Path);
            }
        }

        // The dialog's one line has to say which of two items it shares.
        var tells = SameNameTells.Of(held);
        if (_item is { } item && tells.Of(item) is { } tell)
        {
            SelectedWhat = tell.Length > 0
                ? SameNameTells.WithTell(RecommendationsViewModel.Shown(item), tell)
                : $"{RecommendationsViewModel.Shown(item)} (the open item; another has this name)";
        }

        foreach (var path in ambiguous)
        {
            entries.Remove(path);
        }

        _entries = entries;
        Candidates = [.. entries.Keys.Order(StringComparer.OrdinalIgnoreCase)];
        if (_item is { } shared && FieldChoices.Count == 0)
        {
            LoadChoices(vault, shared);
        }

        var wanted = Selected?.Id;
        var listed = await _service.ListAsync(vault, online, CancellationToken.None).ConfigureAwait(true);
        List<SharingRow> rows = [];
        foreach (var share in listed)
        {
            var row = Row(share, online, tells);
            if (online && share.Status != "expired" && await _service.ReceiptAsync(vault, share.Info, CancellationToken.None).ConfigureAwait(true) is { } opens)
            {
                var receipt = string.Join("\n", UseText.ShareReceipt(opens));
                row = row with { Receipt = receipt == row.Status ? string.Empty : receipt };
            }

            rows.Add(row);
        }

        Rows = rows;
        IsLoading = false;
        Selected = wanted is null ? null : Rows.FirstOrDefault(row => row.Id == wanted);

        if (online)
        {
            CheckedText = $"Status checked {PersonTime.Moment(_session.Clock.GetLocalNow())}";
        }
    }

    private static SharingRow Row((ShareInfo Info, string Status, int? ViewsLeft) listed, bool online, SameNameTells tells)
    {
        var (info, status, left) = listed;

        // The server answers the same for a link opened to its last view and one revoked elsewhere.
        var (text, tone, opens) = (status, left) switch
        {
            ("gone", _) => ("Opened or revoked", ShareStatusTone.Muted, false),
            ("expired", _) => ("Expired", ShareStatusTone.Muted, false),
            (_, { } views) when views >= info.Views => ("Not opened yet", ShareStatusTone.Ok, true),
            (_, { } views) => (Invariant($"{info.Views - views} of {info.Views} views used"), ShareStatusTone.Info, true),
            _ => (online ? "Status unknown" : string.Empty, ShareStatusTone.Muted, true),
        };

        return new SharingRow(info.Id, Named(info, tells), Detail(info), text, tone, opens);
    }

    /// <summary>Who a link went to and its limits, in words.</summary>
    private static string Detail(ShareInfo info)
    {
        List<string> parts =
        [
            info.Recipient is { } to ? $"For {EntryNameSanitizer.SanitizeProse(to).Text}" : "Anyone with the link",
            info.Views == 1 ? "1 view" : Invariant($"{info.Views} views"),
            InWords(info.Expires - info.Created),
        ];

        if (info.Passphrase)
        {
            parts.Add("needs a passphrase");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>A link's lifetime as a person says it: 1 hour, 24 hours, 7 days.</summary>
    private static string InWords(TimeSpan ttl)
    {
        var minutes = (long)Math.Round(ttl.TotalMinutes);

        return minutes > 1440 && minutes % 1440 == 0 ? Counted(minutes / 1440, "day")
            : minutes > 0 && minutes % 60 == 0 ? Counted(minutes / 60, "hour")
            : Counted(minutes, "minute");

        static string Counted(long count, string unit) => Invariant($"{count} {unit}{(count == 1 ? string.Empty : "s")}");
    }

    /// <summary>What was shared: its path, and which item it is where another has that path, read from the UUID the link recorded.</summary>
    private static string Named(ShareInfo info, SameNameTells tells)
    {
        var path = EntryNameSanitizer.SanitizePath(info.What).Text;

        if (info.Item is not { } item || tells.OfUuid(item) is not { } tell)
        {
            return path;
        }

        return SameNameTells.WithTell(path, tell.Length > 0 ? tell : $"item {item[..8]}");
    }

    private static TimeSpan TtlOf(string ttl) => ttl switch
    {
        "1h" => TimeSpan.FromHours(1),
        "7d" => TimeSpan.FromDays(7),
        _ => TimeSpan.FromHours(24),
    };

    private static SecretBuffer Buffer(SecretField field)
    {
        var buffer = new SecretBuffer();
        buffer.Append(field.Compose());
        return buffer;
    }

    // The wordmark and the share service's host stay lowercase even at the start of a sentence.
    internal static string Sentence(string message) =>
        message.Length == 0 ? message
        : message.StartsWith("keypaste", StringComparison.Ordinal) || message.StartsWith(ShareEndpoint.Default.Host, StringComparison.Ordinal) ? message + "."
        : char.ToUpperInvariant(message[0]) + message[1..] + ".";
}

/// <summary>
/// A secret field read only while revealed, as the made link's passphrase is drawn; while the field is empty, the value it would keep,
/// read from the kept source only while revealed.
/// </summary>
/// <remarks>Says it changed at every key typed, so a value shown while it is typed shows what was typed.</remarks>
internal sealed class SecretFieldReveal : IRevealSource
{
    private readonly SecretField _secret;
    private readonly IRevealSource? _kept;

    internal SecretFieldReveal(SecretField secret, IRevealSource? kept = null)
    {
        ArgumentNullException.ThrowIfNull(secret);

        _secret = secret;
        _kept = kept;
        _secret.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SecretField.MaskedLength))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    /// <summary>Whether an empty field stands for a value it keeps, which its mask then shows.</summary>
    internal bool Keeps => _kept is not null;

    public int MaskedLength => _secret.HasValue || _kept is null ? _secret.MaskedLength : _kept.MaskedLength;

    public string? Reveal() => _secret.HasValue ? _secret.Compose() : _kept?.Reveal();

    public void Conceal() => _kept?.Conceal();

    public event EventHandler? Changed;
}
