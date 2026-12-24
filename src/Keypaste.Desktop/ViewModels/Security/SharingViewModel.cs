using Keypaste.Core;
using Keypaste.Core.Online;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Settings;

namespace Keypaste.Desktop.ViewModels.Security;

/// <summary>
/// The Sharing screen: the links made from this vault, and the form that makes one.
/// </summary>
/// <remarks>
/// The link carries the key, which keypaste does not keep, so the sheet that made it shows it until it closes, with Copy link, and the
/// list of links can never show it again. It goes to the clipboard as every copied value does, cleared by the same countdown.
/// Everything read out of the vault goes on <see cref="Dispose"/>, which the shell calls on every lock. Nothing is asked of
/// the network because the screen opened: statuses and who opened each link are checked on request, and whether the share
/// server takes links is learned from its answer.
/// </remarks>
internal sealed partial class SharingViewModel : ObservableObject, IDisposable
{
    /// <summary>What <see cref="Ttl"/> offers.</summary>
    internal static readonly IReadOnlyList<string> TtlOptions = ["1h", "24h", "7d"];

    /// <summary>What <see cref="Views"/> offers.</summary>
    internal static readonly IReadOnlyList<int> ViewOptions = [1, 3, 10];

    private readonly AppVaultSession _session;
    private readonly ClipboardCountdown _clipboard;
    private readonly ShareService _service;
    private readonly Action<string> _showToast;
    private readonly Action<Action> _post;
    private readonly bool _cannotShare;
    private readonly TermsGate? _terms;
    private Dictionary<string, EntryName> _entries = new(StringComparer.Ordinal);
    private EntryName? _item;

    // What the last check learned of each link by its id, so a reload that asks nothing says what is known; an ended link stays ended.
    private Dictionary<string, (string Status, int? ViewsLeft, string Receipt)> _answers = new(StringComparer.Ordinal);
    private DateTimeOffset? _checkedAt;
    private ITimer? _dayTurns;
    private bool _closed;

    private string _ttl = "24h";

    /// <param name="session">The open vault.</param>
    /// <param name="clipboard">Where the link goes, with its clear countdown.</param>
    /// <param name="service">The share server's client.</param>
    /// <param name="showToast">Says what a share or revocation did.</param>
    /// <param name="unavailable">Why no link can be made from here at all, such as an endpoint that did not resolve, or null.</param>
    /// <param name="what">The entry an item's Share… opened this for, fixed for the dialog; null for Settings' list of links.</param>
    /// <param name="cancel">What the dialog's Cancel and Close do.</param>
    /// <param name="account">Signs this computer in to the keypaste account links on keypaste.com need; null where links go elsewhere.</param>
    /// <param name="terms">Asks for the terms of use before a link on keypaste.com is made or signed in for; null asks nothing.</param>
    /// <param name="post">Runs work on the window's thread; null runs it where it is.</param>
    internal SharingViewModel(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        ShareService service,
        Action<string>? showToast = null,
        string? unavailable = null,
        EntryName? what = null,
        Action? cancel = null,
        AccountSignIn? account = null,
        TermsGate? terms = null,
        Action<Action>? post = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(service);

        _session = session;
        _clipboard = clipboard;
        _service = service;
        _showToast = showToast ?? (_ => { });
        _post = post ?? (action => action());
        unavailable ??= session.Internet.IsOffline ? Sentence(InternetAccess.OfflineMessage) : null;
        _cannotShare = unavailable is not null;
        Passphrase = new SecretField(clipboard);
        ChosenPassphrase = new SecretFieldReveal(Passphrase);
        MadePassphrase = new SecretField(clipboard);
        ShownPassphrase = new SecretFieldReveal(MadePassphrase);
        CancelCommand = new RelayCommand(() => cancel?.Invoke());
        CopyLinkCommand = new AsyncRelayCommand(() => Link is { } link ? CopyLinkAsync(link) : Task.CompletedTask);
        CopyPassphraseCommand = new AsyncRelayCommand(() => MadePassphrase.HasValue ? CopyPassphraseAsync(MadePassphrase.Compose()) : Task.CompletedTask);

        CreateCommand = new AsyncRelayCommand(CreateAsync, () => SelectedWhat is not null && PassphraseFits && Unavailable is null && !NeedsAccount && (_item is null || Contents is not null));
        Passphrase.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SecretField.MaskedLength))
            {
                OnPropertyChanged(nameof(PassphraseRule));
                CreateCommand.NotifyCanExecuteChanged();
                RetryCommand.NotifyCanExecuteChanged();
            }
        };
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
            SignIn = new AccountSignInViewModel(account, session.Clock, terms, unavailable: _cannotShare);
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

    /// <summary>What the Passphrase control offers.</summary>
    internal IReadOnlyList<SharePassphraseChoice> PassphraseChoices => SharePassphraseChoice.All;
#pragma warning restore CA1822

    /// <summary>The links made from this vault, the newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(HasRows))]
    internal partial IReadOnlyList<SharingRow> Rows { get; private set; } = [];

    internal bool HasRows => Rows.Count > 0;

    /// <summary>The line under the page's title: how many links there are and, where one server holds them all, on which.</summary>
    [ObservableProperty]
    internal partial string Subheading { get; private set; } = Strings.LinksMadeFromThisVaultOnKeypasteCom;

    private static string Counted(IReadOnlyList<string?> sites, int links) => sites switch
    {
        [] => Strings.LinksMadeFromThisVaultOnKeypasteCom,
        [{ } one] => $"{UseText.Links(links)} on {one}",
        _ => UseText.Links(links),
    };

    /// <summary>
    /// The site a link is on as a person knows it: keypaste.com for every address of keypaste's own, another server's host, or null where
    /// the record names no server, since anyone who can edit the vault could have written it.
    /// </summary>
    private static string? Site(string endpoint) =>
        !ShareEndpoint.TryParseRecorded(endpoint, out var at) ? null
            : at.Host.EndsWith(".keypaste.com", StringComparison.OrdinalIgnoreCase) ? "keypaste.com" : at.IdnHost;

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
    /// What the link carries: the whole item, one field or several, or null while no field is checked. Setting it
    /// checks those fields; Settings' list, with no item, keeps what was set.
    /// </summary>
    internal ShareContents? Contents
    {
        get => FieldChoices.Count == 0 ? _unpicked
            : IsWholeItem ? ShareContents.Whole
            : FieldChoices.Where(choice => choice.IsChecked).Select(choice => choice.Name).ToList() is { Count: > 0 } named ? ShareContents.Of(named)
            : null;
        set
        {
            if (value is null)
            {
                return;
            }

            _unpicked = value;

            foreach (var choice in FieldChoices)
            {
                choice.IsChecked = value.IsWhole || value.Fields.Contains(choice.Name, StringComparer.Ordinal);
            }
        }
    }

    private ShareContents _unpicked = ShareContents.Whole;

    /// <summary>Whether the link carries one field rather than the whole item (201): the field <see cref="OneField"/> names, the password first.</summary>
    internal bool IsOneField
    {
        get => !IsWholeItem;
        set
        {
            if (value)
            {
                Contents = (OneField ?? FieldChoices.FirstOrDefault(choice => choice.Name == "password") ?? (FieldChoices.Count > 0 ? FieldChoices[0] : null)) is { } one ? ShareContents.Of(one.Name) : Contents;
            }
            else
            {
                IsWholeItem = true;
            }
        }
    }

    /// <summary>The one field the link carries, or the one it would carry: the first checked while not the whole item, else the last chosen.</summary>
    internal ShareFieldChoice? OneField
    {
        get => IsWholeItem ? _oneField : FieldChoices.FirstOrDefault(choice => choice.IsChecked);
        set
        {
            _oneField = value;

            if (value is not null)
            {
                Contents = ShareContents.Of(value.Name);
            }
        }
    }

    private ShareFieldChoice? _oneField;

    /// <summary>How many fields Whole item carries, as its row says it.</summary>
    internal string WholeItemCount => UseText.FieldsCount(FieldChoices.Count);

    private void OnChoiceChanged()
    {
        OnPropertyChanged(nameof(Contents));
        OnPropertyChanged(nameof(IsWholeItem));
        OnPropertyChanged(nameof(IsOneField));
        OnPropertyChanged(nameof(OneField));
        OnPropertyChanged(nameof(WholeItemCount));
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
        Contents = kept;
        OnChoiceChanged();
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

    /// <summary>Whether the link needs a passphrase too, and whose; none each time the sheet opens. Another choice starts from an empty one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GeneratesPassphrase), nameof(TypesPassphrase), nameof(PassphraseRule), nameof(WhoOpensIt))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand), nameof(RetryCommand))]
    internal partial SharePassphraseChoice PassphraseChoice { get; set; } = SharePassphraseChoice.None;

    internal bool GeneratesPassphrase => PassphraseChoice == SharePassphraseChoice.Generated;

    internal bool TypesPassphrase => PassphraseChoice == SharePassphraseChoice.Typed;

    private bool NeedsPassphrase => GeneratesPassphrase || TypesPassphrase;

    partial void OnPassphraseChoiceChanged(SharePassphraseChoice value)
    {
        Passphrase.Clear();

        if (GeneratesPassphrase)
        {
            Passphrase.Generate(SecretRecipe.For(PassphraseRecipe.Default));
        }
    }

    /// <summary>What the passphrase being typed still needs, or null when it can seal a link.</summary>
    internal string? PassphraseRule =>
        !TypesPassphrase ? null
        : !Passphrase.Meets(ShareCrypto.AcceptsPassphrase) ? Strings.SharePassphraseCharacters
        : !Passphrase.Meets(ShareService.IsValidPassphrase) ? UseText.SharePassphraseLength(ShareService.MinimumPassphraseLength)
        : null;

    // Asked of a generated one too: a sheet closed while its link waits on the terms has wiped it, and an empty one would seal nothing.
    private bool PassphraseFits => !NeedsPassphrase || Passphrase.Meets(ShareService.IsValidPassphrase);

    /// <summary>Who can open the link as chosen and, once it is made, that nothing can show it again.</summary>
    internal string WhoOpensIt => (IsMade, IsMade ? MadePassphrase.HasValue : NeedsPassphrase) switch
    {
        (false, false) => Strings.ShareOpensWithLink,
        (false, true) => Strings.ShareOpensWithLinkAndPassphrase,
        (true, false) => Strings.ShareMadeWithLink,
        (true, true) => Strings.ShareMadeWithLinkAndPassphrase,
    };

    /// <summary>The link Create made, shown until the sheet closes; keypaste keeps no key, so nothing can show it again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMade), nameof(ShowsForm), nameof(ConfirmCommand), nameof(HasMadePassphrase), nameof(WhoOpensIt), nameof(ShownLink))]
    internal partial string? Link { get; private set; }

    /// <summary>What draws the made link, as a secret is drawn: a link without a passphrase opens the item by itself.</summary>
    internal IRevealSource? ShownLink => Link is { } link ? new MadeLink(link) : null;

    /// <summary>Whether a link was made, so the sheet shows it in place of its form.</summary>
    internal bool IsMade => Link is not null;

    /// <summary>What the made link carries: "Whole item · 6 fields", or its one field.</summary>
    [ObservableProperty]
    internal partial string MadeWhat { get; private set; } = string.Empty;

    /// <summary>How long the made link opens for.</summary>
    [ObservableProperty]
    internal partial string MadeExpires { get; private set; } = string.Empty;

    /// <summary>How many times the made link opens.</summary>
    [ObservableProperty]
    internal partial string MadeViews { get; private set; } = string.Empty;

    /// <summary>Copies the made link again, as any value is copied.</summary>
    internal AsyncRelayCommand CopyLinkCommand { get; }

    /// <summary>The made link's passphrase, empty where it has none and wiped as the sheet closes; shown masked beside the link until revealed, to send another way.</summary>
    internal SecretField MadePassphrase { get; }

    internal bool HasMadePassphrase => MadePassphrase.HasValue;

    /// <summary>What the masked passphrase beside the link draws when revealed.</summary>
    internal IRevealSource ShownPassphrase { get; }

    /// <summary>Copies the made link's passphrase, as any value is copied.</summary>
    internal AsyncRelayCommand CopyPassphraseCommand { get; }

    /// <summary>
    /// The passphrase the next link is sealed with, generated or typed, sent to the recipient separately; empty for a link that opens
    /// alone. With one, the link alone grants only its views, and the passphrase check comes only with a spent one (THREATS T-33).
    /// </summary>
    internal SecretField Passphrase { get; }

    /// <summary>What the masked passphrase on the form draws when revealed.</summary>
    internal IRevealSource ChosenPassphrase { get; }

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

    /// <summary>What Return presses: Copy link once the link is made, Send sign-in link while signing in, Create and copy link otherwise.</summary>
    internal System.Windows.Input.ICommand? ConfirmCommand =>
        IsMade ? CopyLinkCommand
        : !NeedsAccount ? CreateCommand
        : SignIn is { IsWaiting: false } signIn ? signIn.SendCommand
        : null;

    /// <summary>Why no link can be made right now, or null while sharing is thought to work.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnavailable), nameof(CanRetry))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    internal partial string? Unavailable { get; private set; }

    internal bool IsUnavailable => Unavailable is not null;

    /// <summary>Whether trying again could change the answer: the server's could, a bad endpoint's or Offline mode's cannot.</summary>
    internal bool CanRetry => Unavailable is not null && !_cannotShare;

    /// <summary>Uploads the share and copies its link.</summary>
    internal AsyncRelayCommand CreateCommand { get; }

    /// <summary>Closes the Share… dialog: before Create it makes no link, and after it the link keeps working.</summary>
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
        _closed = true;
        _dayTurns?.Dispose();
        _answers = new(StringComparer.Ordinal);
        Rows = [];
        Candidates = [];
        FieldChoices = [];
        Link = null;
        MadePassphrase.Dispose();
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

        if ((_item is not { } entry && (SelectedWhat is null || !_entries.TryGetValue(SelectedWhat, out entry))) || Contents is not { } contents)
        {
            Error = "Choose what to share.";
            return;
        }

        // A link on keypaste.com is one of keypaste's online services; one made elsewhere is not keypaste's to ask terms for.
        if (_terms is not null && !await _terms.AgreedFirstAsync(Strings.AgreeingMakesTheShareLink).ConfigureAwait(true))
        {
            return;
        }

        // The passphrase can change while the terms are asked, and Try again comes here too. One wiped since would leave the link without any.
        if (!PassphraseFits)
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

        var unlock = _session.Lifetime;
        using var passphrase = NeedsPassphrase ? Buffer(Passphrase) : null;
        var what = IsWholeItem ? UseText.SharedWhole(FieldChoices.Count) : OneField?.Label ?? string.Empty;
        var request = new ShareRequest(entry, contents, TtlOf(_ttl), Views, passphrase, null);
        var outcome = await _service.CreateAsync(vault, request, CancellationToken.None).ConfigureAwait(true);

        // A lock closed this sheet and the clipboard while the link was saved; Shared links lists it after the unlock.
        if (unlock is not { IsLive: true })
        {
            return;
        }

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
        MadeWhat = what;
        MadeExpires = UseText.ShareTimeLeft(info.Expires - info.Created);
        MadeViews = UseText.Count(info.Views);
        MadePassphrase.Clear();

        // The one that sealed the link, whatever the form was changed to while it was made.
        if (passphrase is not null)
        {
            MadePassphrase.TakeGenerated(passphrase);
        }

        // A link made next starts from none, never this one again.
        Passphrase.Clear();
        PassphraseChoice = SharePassphraseChoice.None;
        Link = outcome.Link;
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

    /// <summary>Makes the link again after the share server said it was unavailable, by Create itself, so the two never run at once.</summary>
    [RelayCommand(CanExecute = nameof(PassphraseFits))]
    private Task RetryAsync()
    {
        Unavailable = null;
        return CreateCommand.ExecuteAsync(null);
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
        if (_closed)
        {
            return;
        }

        if (outcome is { Failure: ShareFailure.None, Info: { } revoked })
        {
            _answers[revoked.Id] = ("gone", null, string.Empty);
        }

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
        if (online && _session.Internet.IsOffline)
        {
            Learn(new(StringComparer.Ordinal));
            _checkedAt = null;
            CheckedText = Sentence(InternetAccess.OfflineMessage);
            online = false;
        }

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

        if (online && !await AskAsync(vault).ConfigureAwait(true))
        {
            return;
        }

        // The vault as it is now: while the server was asked, a link may have been revoked or the vault locked.
        using var after = _session.Read();
        if (after.Vault is not { } current)
        {
            return;
        }

        var wanted = Selected?.Id;
        var listed = await _service.ListAsync(current, online: false, CancellationToken.None).ConfigureAwait(true);
        Rows = [.. listed.OrderByDescending(share => share.Info.Created).Select(share => Row(share.Info, share.Status, tells))];
        Subheading = Counted([.. listed.Select(share => Site(share.Info.Endpoint)).Distinct(StringComparer.Ordinal)], Rows.Count);
        IsLoading = false;
        Selected = wanted is null ? null : Rows.FirstOrDefault(row => row.Id == wanted);
    }

    /// <summary>Asks the server about every link that has not expired; false when the page closed meanwhile, which then keeps nothing.</summary>
    private async Task<bool> AskAsync(Vault vault)
    {
        Dictionary<string, (string Status, int? ViewsLeft, string Receipt)> answers = new(StringComparer.Ordinal);
        foreach (var (info, status, left) in await _service.ListAsync(vault, online: true, CancellationToken.None).ConfigureAwait(true))
        {
            if (_closed)
            {
                return false;
            }

            if (status == "expired")
            {
                continue;
            }

            // An open link nobody opened says so in its views.
            var opens = await _service.ReceiptAsync(vault, info, CancellationToken.None).ConfigureAwait(true);
            answers[info.Id] = (status, left, opens is null || (opens.Count == 0 && status != "gone") ? string.Empty : string.Join("\n", UseText.ShareReceipt(opens)));
        }

        if (_closed)
        {
            return false;
        }

        _checkedAt = answers.Count > 0 && answers.Values.All(answer => answer.Status == "unknown") ? null : _session.Clock.GetLocalNow();
        Learn(answers);
        SayWhenChecked();
        return true;
    }

    /// <summary>Takes a check's answers for what is known, keeping that a link has ended, which no later answer changes.</summary>
    private void Learn(Dictionary<string, (string Status, int? ViewsLeft, string Receipt)> answers)
    {
        foreach (var (id, known) in _answers)
        {
            if (known.Status == "gone" && (!answers.TryGetValue(id, out var answer) || answer.Status != "gone"))
            {
                answers[id] = known;
            }
        }

        _answers = answers;
    }

    /// <summary>Says when the server last answered, by its time today and with its day once that is over, or that it didn't.</summary>
    private void SayWhenChecked()
    {
        if (_closed)
        {
            return;
        }

        _dayTurns?.Dispose();
        _dayTurns = null;
        if (_checkedAt is not { } at)
        {
            CheckedText = "Couldn't check the links";
            return;
        }

        var now = _session.Clock.GetLocalNow();
        if (at.Date != now.Date)
        {
            CheckedText = $"Checked {UseText.DayAndClock(PersonTime.DayMonth(at.DateTime), PersonTime.Clock(at))}";
            return;
        }

        CheckedText = $"Checked {PersonTime.Clock(at)}";
        _dayTurns = _session.Clock.CreateTimer(_ => _post(SayWhenChecked), null, now.Date.AddDays(1) - now.DateTime, Timeout.InfiniteTimeSpan);
    }

    private SharingRow Row(ShareInfo info, string recorded, SameNameTells tells)
    {
        // Past its expiry a link has ended whatever the server said before.
        var asked = _answers.TryGetValue(info.Id, out var answer) && recorded != "expired";
        var (status, left) = asked ? (answer.Status, answer.ViewsLeft) : (recorded, null);
        var expires = UseText.ShareExpiresIn(info.Expires - _session.Clock.GetUtcNow()).TrimEnd('.');

        // The server answers the same for a link opened to its last view and one revoked elsewhere, and before it is asked only the
        // link's own limits are known, so nothing then reads as its state.
        var (state, when, opens) = (status, left) switch
        {
            ("gone", _) => ("Opened or revoked", string.Empty, false),
            ("expired", _) => ("Expired", $"Expired {Day(info.Expires)}", false),
            (_, { } views) => ($"Active · {UseText.Count(info.Views - views)} of {UseText.Count(info.Views)} views", expires, true),
            _ => (asked ? "Status unknown" : $"{UseText.Views(info.Views)} allowed", expires, true),
        };

        var item = Named(info, tells);
        var field = FieldCarried(info);

        return new SharingRow(info.Id, item, field ?? item, Detail(info, item, field), state, when, opens) { Receipt = asked ? answer.Receipt : string.Empty };
    }

    /// <summary>The day a link ended, with the year when it isn't this one.</summary>
    private string Day(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        return local.Year == _session.Clock.GetLocalNow().Year ? PersonTime.DayMonth(local.DateTime) : PersonTime.DayMonthYear(local);
    }

    /// <summary>What part of the item a link carries, who it was made for, and that it has no passphrase where it has none.</summary>
    private static string Detail(ShareInfo info, string item, string? field)
    {
        List<string> parts =
        [
            info.Field == ShareContents.WholeWord ? Strings.WholeItem
                : field is not null ? $"Field of {item}"
                : EntryNameSanitizer.Sanitize(info.Field).Text,
        ];

        if (info.Recipient is { } to)
        {
            parts.Add($"For {EntryNameSanitizer.SanitizeProse(to).Text}");
        }

        if (!info.Passphrase)
        {
            parts.Add("No passphrase");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>The one field a link carries, as the item shows its name, or null for the whole item or several fields.</summary>
    private static string? FieldCarried(ShareInfo info) =>
        ShareContents.Recorded(info.Field) is { Fields: [var one] }
            ? one switch
            {
                "username" => Strings.Username,
                "password" => Strings.Password,
                "url" => Strings.URL,
                "notes" => Strings.Notes,
                _ => EntryNameSanitizer.Sanitize(one).Text,
            }
            : null;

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
