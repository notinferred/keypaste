using Keypaste.App.Clipboard;
using Keypaste.App.Session;
using Keypaste.Core;
using Keypaste.Core.Sharing;

namespace Keypaste.App.ViewModels;

/// <summary>One field a share link held, as the receive sheet lists it: copied by a press, a protected one masked until revealed.</summary>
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
        IsProtected = field.Protected;
        _standard = field.IsStandard;
        Shown = field.Protected ? string.Empty : DisplayTextSanitizer.Sanitize(field.Value).Text;
        CopyCommand = new AsyncRelayCommand(() => _field is { } held ? _clipboard.CopyAsync(held.Value, Label) : Task.CompletedTask);
    }

    /// <summary>The field's name in the share: <c>username</c>, <c>password</c>, <c>url</c>, <c>notes</c> or a custom field's.</summary>
    internal string Name { get; }

    /// <summary>The field's name as a person reads it.</summary>
    internal string Label { get; }

    /// <summary>The field's name inside a sentence: a standard one in lower case, a custom one as it is.</summary>
    internal string Spoken => _standard ? Label.ToLower(System.Globalization.CultureInfo.CurrentCulture) : Label;

    /// <summary>Whether the sender's item kept it protected, so it is masked here and kept protected when added.</summary>
    internal bool IsProtected { get; }

    /// <summary>A plain value as drawn, its control characters made visible; empty for a protected one, which <see cref="Reveal"/> draws.</summary>
    internal string Shown { get; private set; }

    /// <summary>Copies the value, which the clipboard clears as every copy does.</summary>
    internal AsyncRelayCommand CopyCommand { get; }

    /// <summary>The field, while the sheet holds it.</summary>
    internal ShareField? Field => _field;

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

/// <summary>
/// The sheet a share link opens in: keypaste asks the link's service whether it still opens, asks for its passphrase if it
/// needs one, then spends a view, decrypts it here and shows its fields, each copied by a press. Add to vault makes them a
/// new item; Add to an item's field writes one of them into an item already there; each says what it did and offers Undo.
/// </summary>
/// <remarks>
/// A link made on a host other than keypaste's own asks first, naming the host, since any page could hand keypaste a link
/// to anywhere. Closing the sheet or locking drops everything it read; the share itself is spent as the service counts it.
/// </remarks>
internal sealed partial class ReceiveShareViewModel : ObservableObject, IDisposable
{
    private ShareAddress? _address;
    private readonly ShareOpener _opener;
    private readonly ClipboardCountdown _clipboard;
    private readonly Func<IReadOnlyList<SaveInChoice>> _places;
    private readonly Action<string, ToastAction?> _done;
    private readonly Action _close;
    private SharePayload? _payload;
    private bool _disposed;

    /// <param name="address">The link, or null to ask for one to be pasted, as File › Open share link… does.</param>
    /// <param name="opener">Opens it on its own service.</param>
    /// <param name="clipboard">Where a copied value goes, with its clear countdown.</param>
    /// <param name="places">The unlocked vaults an item can be added to.</param>
    /// <param name="done">Says what an add did, with its Undo.</param>
    /// <param name="close">Closes the sheet.</param>
    internal ReceiveShareViewModel(
        ShareAddress? address,
        ShareOpener opener,
        ClipboardCountdown clipboard,
        Func<IReadOnlyList<SaveInChoice>> places,
        Action<string, ToastAction?> done,
        Action close)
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
        Passphrase = new SecretField(clipboard);
        OpenCommand = new AsyncRelayCommand(OpenPressedAsync, () => (AsksLink && LinkText.Trim().Length > 0 || AsksHost || NeedsPassphrase && Passphrase.HasValue) && !IsBusy);
        Passphrase.PropertyChanged += (_, _) => OpenCommand.NotifyCanExecuteChanged();
        CloseCommand = new RelayCommand(close);
        AddToVaultCommand = new RelayCommand(AddToVault, () => IsOpened && SaveIn is not null && Title.Trim().Length > 0);
        BeginAddToItemCommand = new RelayCommand(BeginAddToItem, () => IsOpened && SaveIn is not null);
        AddToItemCommand = new RelayCommand(AddToItem, () => IsAddingToItem && TargetItem is not null && TargetField is not null);
        CancelAddToItemCommand = new RelayCommand(() => IsAddingToItem = false);
        AsksLink = address is null;
        Status = AsksLink ? Resources.Strings.ShareLinkPasteHint : Resources.Strings.OpeningTheLink;
        if (address is not null)
        {
            Address(address);
        }
    }

    /// <summary>Asks the service and opens the link, unless it was made elsewhere, or is yet to be pasted, and the person has not said to.</summary>
    internal Task StartAsync() => AsksHost || AsksLink ? Task.CompletedTask : OpenAsync();

    /// <summary>Whether the sheet asks for a link to be pasted.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    internal partial bool AsksLink { get; private set; }

    /// <summary>The link pasted, while <see cref="AsksLink"/>.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    internal partial string LinkText { get; set; } = string.Empty;

    /// <summary>The host a link made elsewhere names.</summary>
    [ObservableProperty]
    internal partial string Host { get; private set; } = string.Empty;

    /// <summary>Whether the link was made on a host other than keypaste's, which the person agrees to before anything is fetched.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    internal partial bool AsksHost { get; private set; }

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

    /// <summary>Whether the share opened and its fields are listed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsStatus))]
    [NotifyCanExecuteChangedFor(nameof(AddToVaultCommand), nameof(BeginAddToItemCommand))]
    internal partial bool IsOpened { get; private set; }

    /// <summary>Whether the status line shows, before the share opened.</summary>
    internal bool ShowsStatus => !IsOpened;

    /// <summary>What the sheet is doing, or why the link did not open.</summary>
    [ObservableProperty]
    internal partial string Status { get; private set; } = string.Empty;

    /// <summary>Whether <see cref="Status"/> says something went wrong.</summary>
    [ObservableProperty]
    internal partial bool IsError { get; private set; }

    /// <summary>The share's title, sanitized.</summary>
    [ObservableProperty]
    internal partial string SharedTitle { get; private set; } = string.Empty;

    /// <summary>How many more times the link opens, in words, or empty.</summary>
    [ObservableProperty]
    internal partial string ViewsLeftText { get; private set; } = string.Empty;

    /// <summary>The fields it held.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<ReceivedFieldRow> Fields { get; private set; } = [];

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
        Title = value?.Session.Unlocked is { } vault && _payload is { } payload ? ShareReceipt.FreeTitle(vault, payload.Title) : Title;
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
    internal string ReplaceNote =>
        TargetField?.Field is { } shared && Target() is { } item && SaveIn?.Session.Unlocked is { } vault && ShareReceipt.Replaces(vault, item, shared)
            ? UseText.ShareReplaces(TargetField.Spoken)
            : string.Empty;

    /// <summary>A calm sentence when an add did not work, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    internal partial string? Error { get; private set; }

    internal bool HasError => Error is not null;

    /// <summary>Opens the link: after agreeing to its host, or with the passphrase typed.</summary>
    internal AsyncRelayCommand OpenCommand { get; }

    /// <summary>Closes the sheet, dropping what it read.</summary>
    internal RelayCommand CloseCommand { get; }

    /// <summary>Adds the share as a new item.</summary>
    internal RelayCommand AddToVaultCommand { get; }

    /// <summary>Shows the form that adds one field to an item.</summary>
    internal RelayCommand BeginAddToItemCommand { get; }

    /// <summary>Adds the chosen field to the chosen item.</summary>
    internal RelayCommand AddToItemCommand { get; }

    /// <summary>Hides that form.</summary>
    internal RelayCommand CancelAddToItemCommand { get; }

    /// <summary>What Return presses: Open while asking, Add to item in its form, Add to vault once open.</summary>
    internal System.Windows.Input.ICommand? ConfirmCommand => IsOpened ? (IsAddingToItem ? AddToItemCommand : AddToVaultCommand) : OpenCommand;

    partial void OnIsOpenedChanged(bool value) => OnPropertyChanged(nameof(ConfirmCommand));

    partial void OnIsAddingToItemChanged(bool value) => OnPropertyChanged(nameof(ConfirmCommand));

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
        TargetField = null;
        Passphrase.Dispose();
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
        if (!AsksLink)
        {
            return OpenAsync();
        }

        if (!ShareAddress.TryRead(LinkText, out var address))
        {
            IsError = true;
            Status = Resources.Strings.ThatIsNotAShareLink;
            return Task.CompletedTask;
        }

        LinkText = string.Empty;
        AsksLink = false;
        Status = Resources.Strings.OpeningTheLink;
        IsError = false;
        Address(address);
        return StartAsync();
    }

    private async Task OpenAsync()
    {
        if (_address is not { } address)
        {
            return;
        }

        AsksHost = false;
        IsBusy = true;
        IsError = false;
        Status = Resources.Strings.OpeningTheLink;
        var typed = NeedsPassphrase ? Passphrase.Compose().ToCharArray() : [];
        ShareOpened opened;
        try
        {
            opened = await _opener.OpenAsync(address, typed, CancellationToken.None).ConfigureAwait(true);
        }
        finally
        {
            Array.Clear(typed);
            IsBusy = false;
        }

        if (_disposed)
        {
            return;
        }

        switch (opened.End)
        {
            case ShareOpenEnd.Opened:
                Show(opened);
                return;

            case ShareOpenEnd.NeedsPassphrase:
                NeedsPassphrase = true;
                Status = Resources.Strings.ThisLinkNeedsItsPassphrase;
                return;

            case ShareOpenEnd.WrongPassphrase:
                Passphrase.Clear();
                IsError = true;
                Status = SharingViewModel.Sentence(opened.Message);
                return;

            default:
                NeedsPassphrase = false;
                IsError = true;
                Status = SharingViewModel.Sentence(opened.Message);
                return;
        }
    }

    private void Show(ShareOpened opened)
    {
        _payload = opened.Payload!;
        Passphrase.Clear();
        NeedsPassphrase = false;
        SharedTitle = EntryNameSanitizer.Sanitize(_payload.Title).Text;
        ViewsLeftText = opened.ViewsLeft is { } left ? UseText.ShareViewsLeft(left) : string.Empty;
        Fields = [.. _payload.Fields.Select(field => new ReceivedFieldRow(field, _clipboard))];
        Places = _places();
        OnPropertyChanged(nameof(ChoosesPlace));
        SaveIn = Places.Count > 0 ? Places[0] : null;
        TargetField = Fields.Count > 0 ? Fields[0] : null;
        IsOpened = true;
    }

    private void AddToVault()
    {
        if (_payload is not { } payload || SaveIn is not { } place)
        {
            return;
        }

        var title = Title.Trim();
        var write = place.Session.Write(vault => ShareReceipt.AddItem(vault, payload, title), _ => true);
        if (write.Problem("add it again") is { } problem)
        {
            Error = problem;
            return;
        }

        var made = write.Value!.Name;
        var skipped = write.Value.Skipped;
        _done(
            UseText.ShareAddedItem(EntryNameSanitizer.Sanitize(made.Title).Text, place.Vault, skipped.Count),
            new ToastAction(Resources.Strings.Undo, () => place.Session.Write(vault => vault.RemoveEntry(made) != DeletionOutcome.NothingMatched, removed => removed)));
        _close();
    }

    private void BeginAddToItem()
    {
        Items = ListItems(SaveIn);
        IsAddingToItem = true;
    }

    private void AddToItem()
    {
        if (TargetField?.Field is not { } field || Target() is not { } item || SaveIn is not { } place)
        {
            return;
        }

        var label = TargetField.Spoken;
        var write = place.Session.Write(vault => ShareReceipt.AddToField(vault, item, field), written => written);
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
        _done(
            UseText.ShareAddedField(label, EntryNameSanitizer.Sanitize(item.Title).Text),
            new ToastAction(Resources.Strings.Undo, () => place.Session.Write(vault => vault.RestoreRevision(item, 0), restored => restored)));
        _close();
    }

    private EntryName? Target()
    {
        if (TargetItem is not { } path || SaveIn?.Session.Unlocked is not { } vault)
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

    private static List<string> ListItems(SaveInChoice? place) =>
        place?.Session.Unlocked is { } vault
            ? [.. vault.ReadEntries().Select(entry => entry.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase)]
            : [];
}
