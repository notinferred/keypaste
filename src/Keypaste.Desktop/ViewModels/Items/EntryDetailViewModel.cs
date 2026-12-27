using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Agents;
using Keypaste.Core.Ownership;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Security;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// The one entry somebody selected: its fields, its copy buttons, its inline edit, and its custom
/// fields and tags.
/// </summary>
/// <remarks>
/// <para>
/// <b>The password is not a property of this object, in any state.</b> Title, group, username, URL
/// and notes are read once on selection and held, which is a deliberate widening bounded to one
/// entry a person chose — <c>keypaste get</c>'s scope minus the password. The password is read out
/// of the open vault at the moment Copy is pressed or its cell is held, and handed straight
/// to the clipboard or to the <see cref="Controls.RevealedValue"/> that draws it, so it is never in a
/// view model and never in a binding.
/// </para>
/// <para>
/// Custom fields are listed by name and protection only, and each value, plain or protected, is read
/// the same way as the password. Every change to a field or a tag is one core call and one
/// save, so it is one revision in the entry's history.
/// </para>
/// <para>
/// A copy or an open hands on a value as it leaves keypaste, its KeePass placeholders filled in from
/// the item's own fields, and refuses one it cannot fill; a reveal, a mask and the edit form
/// keep the stored text.
/// </para>
/// <para>
/// An item with a TOTP gets <see cref="Totp"/>, whose code is computed the same way, at the press
///; one keypaste cannot compute says why in <see cref="TotpProblem"/> instead. A one-time code is added, replaced
/// or removed through core's own TOTP write, its setup entered into a <see cref="SecretField"/> as a password is.
/// </para>
/// </remarks>
internal sealed partial class EntryDetailViewModel : ObservableObject, IRevealSource, IItemForm, ICountsCopies
{
    private SecretField? _generatedInto;

    // The settings the popover last made the new password by, which Save remembers on the item whatever another field was given since.
    private SecretRecipe? _passwordRecipe;

    // Whether a Use in this edit moved the generator's settings on from those the item remembers.
    private bool _usedInEdit;

    // Set by Dispose, so a save that ends after the pane closed changes nothing on it.
    private bool _disposed;
    private GeneratorPopoverViewModel? _generatorPopover;
    private readonly AppVaultSession _session;
    private readonly string? _vaultKey;
    private readonly SessionLifetime? _unlock;
    private UsernameSuggestions _usernames = new(null);
    private ClipboardCountdown _clipboard;
    private Action<EntryName> _restored;
    private readonly IWebLauncher? _web;
    private readonly Action<Action> _post;
    private readonly IVaultFilePicker? _picker;

    private EntryTotpRow? _totp;
    private string _entryPath;
    private string _title;
    private string _groupPath;
    private (string Title, string Username, string Url) _editOpenedWith = (string.Empty, string.Empty, string.Empty);
    private IReadOnlyList<string> _editOpenedTags = [];
    private List<string> _editRemovedFields = [];
    private bool _editOrderChanged;

    private string? _uuid;
    private RecommendationsViewModel? _securityCheck;

    internal EntryDetailViewModel(
        AppVaultSession session,
        ClipboardCountdown clipboard,
        VaultEntry entry,
        Action<string?> report,
        Action<EntryName> restored,
        IWebLauncher? web = null,
        Action<Action>? post = null,
        IVaultFilePicker? picker = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(restored);

        _session = session;
        _vaultKey = session.Identity?.Key;
        _unlock = session.Lifetime;
        _clipboard = clipboard;
        _entryPath = entry.Path;
        _web = web;
        _post = post ?? (run => run());
        Report = report;

        CopyPasswordCommand = new AsyncRelayCommand(CopyPasswordAsync, () => PasswordLength > 0);
        CopyUsernameCommand = new AsyncRelayCommand(CopyUsernameAsync, () => Username.Length > 0);
        CopyReferenceCommand = new AsyncRelayCommand(CopyReferenceAsync, () => Reference is not null);
        CopyUrlCommand = new AsyncRelayCommand(CopyUrlAsync, () => Url.Length > 0);
        SaveCommand = new AsyncRelayCommand(SaveEditAsync, () => IsEditing && !IsSaving);
        RotateCommand = Changes.Command(() => IsConfirmingRotate = true, () => HasPassword && !IsConfirmingRotate && !IsEditing);
        ConfirmRotateCommand = new AsyncRelayCommand(ConfirmRotateAsync, () => IsConfirmingRotate);
        CancelRotateCommand = new RelayCommand(() => IsConfirmingRotate = false, () => IsConfirmingRotate);
        BeginAddFieldCommand = Changes.Command(() => LeavingFieldForm(() =>
        {
            if (OpenEdit())
            {
                AddEditedField();
            }
        }));
        GenerateIntoCommand = new RelayCommand<SecretField>(GenerateInto);
        OpenGeneratorCommand = new RelayCommand(() => OpenGeneratorFor(NewPassword), () => IsEditing);
        OpenFieldGeneratorCommand = new RelayCommand<SecretField>(field => OpenGeneratorFor(field));
        CloseGeneratorCommand = new RelayCommand(CloseGenerator);
        GeneratePasswordCommand = Changes.Command(GeneratePassword, () => HasPassword);
        // While the panel is open, its Apply is what changes these choices, and the value it hands over is the one shown.
        Generator.PropertyChanged += (_, _) =>
        {
            if (_generatorPopover is null && _generatedInto is { IsGenerated: true } field)
            {
                GenerateInto(field);
            }
        };
        ConfirmRemoveFieldCommand = new AsyncRelayCommand(ConfirmRemoveFieldAsync, () => RemovingField is not null);
        CancelRemoveFieldCommand = new RelayCommand(() => RemovingField = null, () => RemovingField is not null && !IsDeletingField);
        ConfirmRemoveFieldCommand.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AsyncRelayCommand.IsRunning))
            {
                OnPropertyChanged(nameof(IsDeletingField));
                CancelRemoveFieldCommand.NotifyCanExecuteChanged();
            }
        };
        EditedFields.CollectionChanged += (_, _) =>
        {
            if (IsEditing)
            {
                OnPropertyChanged(nameof(CustomRows));
            }
        };

        AddEditedFieldCommand = new RelayCommand(AddEditedField, () => IsEditing);
        RemoveLastTagCommand = new RelayCommand(() => RemoveDraftTag(DraftTags[^1]), () => DraftTags.Count > 0);
        RestoreTagCommand = new RelayCommand(RestoreDraftTag, () => _removedTags.Any(removed => !HasDraftTag(removed.Chip.Tag)));
        AddTagCommand = new RelayCommand(() => AddDraftTag(DraftTag.Trim()), () => DraftTag.Trim().Length > 0);
        BeginSetTotpCommand = Changes.Command(() => LeavingFieldForm(OpenSetTotp), () => !IsSettingTotp && !IsEditing);
        ConfirmSetTotpCommand = new AsyncRelayCommand(ConfirmSetTotpAsync, () => IsSettingTotp);
        CancelSetTotpCommand = new RelayCommand(CancelSetTotp, () => IsSettingTotp && !IsSaving);
        BeginRemoveTotpCommand = Changes.Command(() => LeavingFieldForm(OpenRemoveTotp), () => !IsRemovingTotp && CanRemoveTotp);
        ConfirmRemoveTotpCommand = new AsyncRelayCommand(ConfirmRemoveTotpAsync, () => IsRemovingTotp);
        CancelRemoveTotpCommand = new RelayCommand(() => IsRemovingTotp = false, () => IsRemovingTotp);
        ChangeKindCommand = Changes.Command<TemplateChoice>(ChangeKindAsync, choice => choice is not null && !IsEditing);
        ConfirmKindChangeCommand = new AsyncRelayCommand(ConfirmKindChangeAsync, () => PendingKindChange is not null);
        CancelKindChangeCommand = new RelayCommand(() => PendingKindChange = null, () => PendingKindChange is not null);

        _title = entry.Title;
        _groupPath = entry.GroupPath;
        _uuid = entry.Uuid;
        Username = entry.Username;
        Url = entry.Url;
        Notes = entry.Notes;
        PasswordLength = entry.Password.Length;
        Kind = EntryKinds.Of(entry);

        // A reference names a path, and one two items answer to resolves to neither.
        using (var read = session.Read())
        {
            ReadNotesStartHidden(read.Vault);
            Reference = read.Vault?.NameIsShared(Name) == true ? null : KpReferences.ForEntry(Name);
        }

        TitlePaste = new OneLinePaste(clipboard);
        UsernamePaste = new OneLinePaste(clipboard);
        UrlPaste = new OneLinePaste(clipboard);
        NewPassword = new SecretField(clipboard);
        NewNotes = new SecretField(clipboard) { TakesLines = true };
        NewNotes.PropertyChanged += (_, _) => OnPropertyChanged(nameof(NotesChanged));
        NewPassword.PropertyChanged += (_, _) => OnPropertyChanged(nameof(PasswordChanged));
        NewTotp = new SecretField(clipboard);
        NewTotp.PropertyChanged += (_, _) => SetupChanged();
        _restored = restored;
        History = new EntryHistoryViewModel(session, this, Restored);

        Attachments = new EntryAttachmentsViewModel(session, Name, picker, message => Report(message), (said, saved) => Tell?.Invoke(said, saved), History.Refresh);
        _picker = picker;
        ReadGeneratedPasswords();
        Changes.Follow(ToggleFavoriteCommand);
        Changes.Follow(ToggleChecksCommand);
        Changes.Follow(ToggleBrowserFillCommand);
        Changes.Follow(AddUserCommand);
        Changes.Follow(ImportVariablesCommand);
        Changes.Follow(ReplaceCertificateCommand);
        Changes.Changed += OnCanChange;

        CertificatesCountedAt = Now;
        ReadTimes();
        ReadFieldsAndTags();
        ReadDotEnv();
    }

    /// <summary>The countdown every copy on this pane goes through.</summary>
    internal ClipboardCountdown Clipboard => _clipboard;

    // Search has its own detail. EntryName equality alone ignores UUIDs, and separate vaults can contain the same UUID.
    internal void MatchCopyFeedback(EntryDetailViewModel? visible)
    {
        var item = visible is not null && ReferenceEquals(_session, visible._session)
            && !string.IsNullOrEmpty(_uuid) && string.Equals(_uuid, visible._uuid, StringComparison.Ordinal) && Name == visible.Name
            ? visible
            : null;
        PasswordField.CopySource = item?.PasswordField.CopySource ?? new();
        UsernameField.CopySource = item?.UsernameField.CopySource ?? new();
        CodeField.CopySource = item?.CodeField.CopySource ?? new();
    }

    /// <summary>Copies one of the item's values as <paramref name="copy"/> does, and counts it as the person's use of the item once it reached the clipboard.</summary>
    /// <param name="copy">The copy, through <see cref="Clipboard"/>.</param>
    /// <returns>Completes once the copy was attempted and any use counted.</returns>
    internal Task CopyCountedAsync(Func<Task> copy) => CopyCountedAsync(_clipboard, copy);

    /// <inheritdoc/>
    public async Task CopyCountedAsync(ClipboardCountdown clipboard, Func<Task> copy)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(copy);

        var landed = clipboard.Landings;
        await copy().ConfigureAwait(true);

        if (clipboard.Landings > landed)
        {
            _session.CountUse(Name);
        }
    }

    /// <summary>The entry's custom fields, by name, in ordinal order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListedFields), nameof(HasListedFields), nameof(LeadFields), nameof(TrailFields), nameof(FieldsSummary), nameof(CanRemoveTotp), nameof(HasPublicKey), nameof(OffersReplaceCertificate), nameof(DotsInMonospace))]
    [NotifyCanExecuteChangedFor(nameof(BeginRemoveTotpCommand))]
    internal partial IReadOnlyList<EntryFieldRow> Fields { get; private set; } = [];

    // A one-time code row's countdown runs on a timer, which the rows read before stop.
    partial void OnFieldsChanged(IReadOnlyList<EntryFieldRow> oldValue, IReadOnlyList<EntryFieldRow> newValue)
    {
        foreach (var row in oldValue.Except(newValue))
        {
            row.Dispose();
        }
    }

    /// <summary>
    /// The custom fields the Custom fields card lists: <see cref="Fields"/> without the ones the one-time code row already shows a
    /// code from, and without the template's own, which the item's card draws in the template's order.
    /// </summary>
    internal IReadOnlyList<EntryFieldRow> ListedFields => [.. Shown.Where(row => PlaceOf(row) is null)];

    /// <summary>Whether its hidden values' dots are the monospace's width: one item's dots are all one width, and the monospace's only where a machine name names every hidden value, as in an item of variables.</summary>
    internal bool DotsInMonospace => !HasPassword && !(Notes.Length > 0 && NotesStartHidden) && Fields.All(row => row.IsMachineName || !row.StartsHidden);

    internal bool HasListedFields => ListedFields.Count > 0;

    /// <summary>The item's TOTP, when keypaste can compute one; null otherwise.</summary>
    internal EntryTotpRow? Totp
    {
        get => _totp;
        private set
        {
            var previous = _totp;

            if (SetProperty(ref _totp, value))
            {
                OnPropertyChanged(nameof(ShowsTotp));
                OnPropertyChanged(nameof(ListedFields));
                OnPropertyChanged(nameof(HasListedFields));
                OnPropertyChanged(nameof(CanAddTotp));
                previous?.Dispose();
            }
        }
    }

    internal bool ShowsTotp => _totp is not null;

    /// <summary>Why the item's TOTP cannot be computed, naming a field and never a value; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTotpProblem), nameof(CanAddTotp))]
    internal partial string? TotpProblem { get; private set; }

    internal bool ShowsTotpProblem => TotpProblem is not null;

    /// <summary>Whether Add one-time code is offered: the item has no TOTP, readable or refused.</summary>
    internal bool CanAddTotp => !IsEditing && _totp is null && TotpProblem is null;

    /// <summary>Whether Remove one-time code is offered: the item has the <c>otp</c>, <c>TOTP Seed</c> or <c>TOTP Settings</c> it removes, not only KeePass 2's <c>TimeOtp-*</c>.</summary>
    internal bool CanRemoveTotp => !IsEditing && Fields.Any(row => TotpSetup.Removes(row.Name));

    /// <summary>A one-time code's setup key or <c>otpauth://totp/</c> link, while the form that adds or replaces it is open.</summary>
    internal SecretField NewTotp { get; }

    /// <summary>Whether the form that adds or replaces the one-time code is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwnPrimary))]
    [NotifyCanExecuteChangedFor(nameof(BeginSetTotpCommand), nameof(ConfirmSetTotpCommand), nameof(CancelSetTotpCommand))]
    internal partial bool IsSettingTotp { get; private set; }

    /// <summary>Why core refused the setup entered, naming no value; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTotpSetupProblem))]
    internal partial string? TotpSetupProblem { get; private set; }

    internal bool HasTotpSetupProblem => TotpSetupProblem is not null;

    /// <summary>Whether removing the one-time code waits on the person's confirmation.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginRemoveTotpCommand), nameof(ConfirmRemoveTotpCommand), nameof(CancelRemoveTotpCommand))]
    internal partial bool IsRemovingTotp { get; private set; }

    /// <summary>Opens the form that adds a one-time code, or replaces the one the item has.</summary>
    internal RelayCommand BeginSetTotpCommand { get; }

    internal AsyncRelayCommand ConfirmSetTotpCommand { get; }

    internal RelayCommand CancelSetTotpCommand { get; }

    /// <summary>Asks whether to remove the item's one-time code.</summary>
    internal RelayCommand BeginRemoveTotpCommand { get; }

    /// <summary>Changes what the item is for, kept as its icon; its fields are untouched.</summary>
    internal AsyncRelayCommand<TemplateChoice> ChangeKindCommand { get; }

    internal AsyncRelayCommand ConfirmRemoveTotpCommand { get; }

    internal RelayCommand CancelRemoveTotpCommand { get; }

    // The star as pressed while its save runs, so it changes at once; null once the save is done and the tags say.
    private bool? _favoriteShown;

    /// <summary>Whether the item carries the favorite tag, in any case, which lists it in Favorites; while the star's save runs, what it was pressed to.</summary>
    internal bool IsFavorite => _favoriteShown ?? Favorites.AreFavorite(Tags.Select(chip => chip.Tag));

    /// <summary>What the star does: add the item to Favorites or take it out.</summary>
    internal string FavoriteLabel => IsFavorite ? Resources.Strings.RemoveFromFavorites : Resources.Strings.AddToFavorites;

    /// <summary>The star on the item's header and in its menu: the favorite tag added or removed, as a tag is.</summary>
    /// <remarks>Taking it out removes the tag in whatever case it was written, since another app may have written <c>Favorite</c>.</remarks>
    /// <remarks>
    /// The star shows the new state at once and the save runs behind it, every save still read back before it lands (SECURITY law 12); a save
    /// that fails puts the star back as the item's tags say, with the save's own error.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task ToggleFavoriteAsync()
    {
        var adding = !IsFavorite;
        string[] favorites = [.. Tags.Select(chip => chip.Tag).Where(Favorites.IsFavoriteTag)];
        ShowFavorite(adding);

        try
        {
            _ = adding
                ? await WriteAsync((vault, name) => vault.AddTag(name, Favorites.Tag), "This item already has that tag.").ConfigureAwait(true)
                : await WriteAsync((vault, name) => vault.RemoveTags(name, favorites), "That tag is no longer on this item.").ConfigureAwait(true);
        }
        finally
        {
            ShowFavorite(null);
        }
    }

    private void ShowFavorite(bool? shown)
    {
        _favoriteShown = shown;
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(FavoriteLabel));
    }

    /// <summary>A quick toggle of the item's marks: shown at once while its save runs, and put back as it was if the save fails, with its error.</summary>
    /// <remarks>
    /// After a failed save the marks are read again from the open vault, which another change may have reached meanwhile, rather than put back as they
    /// were; and both choices are raised whatever the marks are, since a choice in place that set its own value hears no change when the
    /// marks end where they started.
    /// </remarks>
    private async Task ToggleExclusionAsync(ItemExclusions shown, Func<Vault, EntryName, bool> change)
    {
        var before = Exclusions;
        Exclusions = shown;

        if (!await WriteAsync(change, null).ConfigureAwait(true) && !_disposed)
        {
            Exclusions = HeldExclusions() ?? before;
        }

        OnPropertyChanged(nameof(ChecksChoice));
        OnPropertyChanged(nameof(BrowserFillChoice));
    }

    // The item's marks as the open vault holds them, or null when it can't be read.
    private ItemExclusions? HeldExclusions()
    {
        using var read = _session.Read();

        try
        {
            return read.Vault?.ReadExclusions(Name);
        }
        catch (VaultException)
        {
            return null;
        }
    }

    /// <summary>What the item's own marks leave it out of: Security's checks, and browser fill.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChecksChoice), nameof(BrowserFillChoice), nameof(ChoosesBrowserFill), nameof(BrowserFillTip))]
    [NotifyCanExecuteChangedFor(nameof(ToggleBrowserFillCommand))]
    internal partial ItemExclusions Exclusions { get; private set; } = new(false, false);

    /// <summary>Details' Security's checks: Checked, or Left out with the Security place's icon.</summary>
    internal IReadOnlyList<ItemMarkChoice> ChecksChoices { get; } =
    [
        new(false, Resources.Strings.Checked, Resources.Strings.Checked, null),
        new(true, Resources.Strings.LeftOutOfSecurityChecks, Resources.Strings.LeftOut, Destinations.Of(DestinationKind.Recommendations).Icon),
    ];

    /// <summary>The Security's checks value in force; choosing the other one writes the item's mark.</summary>
    internal ItemMarkChoice ChecksChoice
    {
        get => ChecksChoices[Exclusions.LeftOutOfChecks ? 1 : 0];
        set
        {
            if (value is { } chosen && chosen.Marked != Exclusions.LeftOutOfChecks)
            {
                _ = ToggleChecksCommand.ExecuteAsync(null);
            }
        }
    }

    /// <summary>Details' Browser fill: Offered, or Hidden with the eye-off icon.</summary>
    internal IReadOnlyList<ItemMarkChoice> BrowserFillChoices { get; } =
    [
        new(false, Resources.Strings.Offered, Resources.Strings.Offered, null),
        new(true, Resources.Strings.HiddenFromBrowserFill, Resources.Strings.Hidden, "eye-off"),
    ];

    /// <summary>The Browser fill value in force, Hidden while a folder above hides the item; choosing the other one writes the item's mark.</summary>
    internal ItemMarkChoice BrowserFillChoice
    {
        get => BrowserFillChoices[Exclusions.HiddenFromBrowsers || Exclusions.HiddenByFolder ? 1 : 0];
        set
        {
            if (value is { } chosen && chosen.Marked != Exclusions.HiddenFromBrowsers && ChoosesBrowserFill)
            {
                _ = ToggleBrowserFillCommand.ExecuteAsync(null);
            }
        }
    }

    /// <summary>Whether Browser fill can be chosen: not in a read-only vault, nor while a folder hides the item, since its own mark would change nothing a browser sees.</summary>
    internal bool ChoosesBrowserFill => CanToggleBrowserFill;

    /// <summary>Why Browser fill can't be chosen, or null.</summary>
    internal string? BrowserFillTip => Exclusions.HiddenByFolder ? Resources.Strings.HiddenFromBrowserFillByItsFolder : null;

    private bool CanToggleBrowserFill => CanChange && !Exclusions.HiddenByFolder;

    /// <summary>Leaves the item out of Security's checks, as KDBX 4.1's <c>QualityCheck</c> that KeePassXC's reports read too, or puts it back.</summary>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task ToggleChecksAsync()
    {
        var leftOut = !Exclusions.LeftOutOfChecks;
        await ToggleExclusionAsync(Exclusions with { LeftOutOfChecks = leftOut }, (vault, name) => vault.SetLeftOutOfChecks(name, leftOut)).ConfigureAwait(true);
    }

    /// <summary>Hides the item from browser fill, as KeePassXC's <c>BrowserHideEntry</c>, or offers it again.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleBrowserFill))]
    private async Task ToggleBrowserFillAsync()
    {
        var hidden = !Exclusions.HiddenFromBrowsers;
        await ToggleExclusionAsync(Exclusions with { HiddenFromBrowsers = hidden }, (vault, name) => vault.SetHiddenFromBrowsers(name, hidden)).ConfigureAwait(true);
    }

    /// <summary>The entry's own tags, never its group's.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagsSummary), nameof(IsFavorite), nameof(FavoriteLabel), nameof(RowTags), nameof(HasRowTags), nameof(OffersAddTag), nameof(Subtitle), nameof(LocationLine), nameof(LocationName))]
    internal partial IReadOnlyList<EntryTagChip> Tags { get; private set; } = [];

    /// <summary>
    /// The tags the Tags row draws: all but those shown elsewhere (<see cref="IsShownElsewhere"/>).
    /// </summary>
    internal IReadOnlyList<EntryTagChip> RowTags => [.. Tags.Where(chip => !IsShownElsewhere(chip.Tag))];

    internal bool HasRowTags => RowTags.Count > 0;

    /// <summary>Whether ⋯ offers Add tag: only while the item shows no Tags row, which Edit adds one in.</summary>
    internal bool OffersAddTag => !IsProjectItem && !HasRowTags;

    /// <summary>
    /// Whether a tag is said elsewhere than the Tags row, so neither the row nor Edit draws it and Save keeps it: a project's in Details' Projects, a
    /// card's or an identity's by its kind. A malformed project tag puts the item in no project and nothing else would show it, so it is not.
    /// </summary>
    private static bool IsShownElsewhere(string tag) => IsKindTag(tag) || ProjectTag.Read(tag).Kind == ProjectTagKind.Member;

    /// <summary>What leaving would lose: the first form here holding what was typed; null when none does, or while a change here is being saved, which lands whether or not the pane stays.</summary>
    internal string? UnsavedDraft =>
        IsSaving && (!IsEditing || SaveCommand.IsRunning) ? null : EditDraft() ?? SetTotpDraft();

    internal Func<string?> EditDraft => () =>
    {
        if (!IsEditing || (IsSaving && SaveCommand.IsRunning))
        {
            return null;
        }

        return ChangesOutsideFieldRows() || AllEditedFields.Any(row => row.HoldsTyping) ? "your changes to this item" : null;
    };

    /// <summary>Changes shared by the leave prompt and Save. The prompt checks typing in each row, while Save also keeps generated values.</summary>
    private bool ChangesOutsideFieldRows() =>
        DraftTitle != _editOpenedWith.Title || DraftUsername != _editOpenedWith.Username || DraftUrl != _editOpenedWith.Url
        || NotesChanged || PasswordChanged || DraftTag.Trim().Length > 0
        || _editRemovedFields.Count > 0 || _editOrderChanged || ComposeExpiry() is not null
        || TagsChanged;

    private bool TagsChanged => !DraftTags.Select(chip => chip.Tag).SequenceEqual(_editOpenedTags.Where(tag => !IsShownElsewhere(tag)), StringComparer.Ordinal);

    internal Func<string?> SetTotpDraft => () => IsSettingTotp && NewTotp.HasValue ? "this one-time code" : null;

    /// <summary>Whether a form in the pane shows its own primary button: an edit, a rotate, or adding a one-time code.</summary>
    internal bool HasOwnPrimary => IsEditing || IsConfirmingRotate || IsSettingTotp;

    /// <summary>The field the remove confirmation is for, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemovingField), nameof(RemoveFieldPrompt))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRemoveFieldCommand), nameof(CancelRemoveFieldCommand))]
    internal partial ItemField? RemovingField { get; private set; }

    internal bool IsRemovingField => RemovingField is not null;

    /// <summary>Whether the deletion the person confirmed is being saved, when it can no longer be called off and its question waits for it.</summary>
    internal bool IsDeletingField => ConfirmRemoveFieldCommand.IsRunning;

    internal string RemoveFieldPrompt => UseText.DeleteField(RemovingField?.DisplayName);

    /// <summary>Whether the item's history will keep the value a deletion takes, which the vault's limits may not let it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemovedFieldFate), nameof(RemoveTotpPrompt))]
    internal partial bool KeepsRemovedField { get; private set; } = true;

    /// <summary>What becomes of the value, under the question.</summary>
    internal string RemovedFieldFate => KeepsRemovedField ? Strings.ItStaysInTheItemsHistory : Strings.ItIsGoneForGood;

    /// <summary>What removing the one-time code asks, and what becomes of its setup.</summary>
    internal string RemoveTotpPrompt => KeepsRemovedField ? Strings.RemoveTheOneTimeCodeFromThisItem : Strings.RemoveTheOneTimeCodeForGood;

    /// <summary>The stages of projects that read the field, which its deletion leaves without a value; empty for none.</summary>
    [ObservableProperty]
    internal partial string RemovedFieldReadBy { get; private set; } = string.Empty;

    /// <summary>The title being typed while the item is edited.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitleProblem), nameof(HasTitleProblem), nameof(RenameAgentNote))]
    internal partial string DraftTitle { get; set; } = string.Empty;

    internal bool PasswordChanged => IsEditing && NewPassword.ChangedSinceLoad;

    internal bool NotesChanged => IsEditing && NewNotes.ChangedSinceLoad;

    /// <summary>Why the title typed cannot be used, or null.</summary>
    /// <remarks>
    /// The rejected text is not echoed back unless the sanitizer offers a name it will create. A title nobody changed is never refused, since
    /// another app may have written one keypaste would not create, and the item's other fields must still save.
    /// </remarks>
    internal string? TitleProblem =>
        !IsEditing || !TitleChanged ? null
        : DraftTitle.Trim().Length == 0 ? "An item needs a name."
        : EntryNameSanitizer.Sanitize(DraftTitle.Trim()) is { WasAltered: true } sanitized ? $"That is not a name keypaste will create. Try '{sanitized.Text}'."
        : null;

    internal bool HasTitleProblem => TitleProblem is not null;

    private bool TitleChanged => DraftTitle != _editOpenedWith.Title && DraftTitle.Trim() != _editOpenedWith.Title;

    /// <summary>What a paste into each box of one line does.</summary>
    internal OneLinePaste TitlePaste { get; }

    internal OneLinePaste UsernamePaste { get; }

    internal OneLinePaste UrlPaste { get; }

    /// <summary>The attached agents the title typed takes the item from, or null when it takes it from none.</summary>
    /// <remarks>
    /// Only a pattern kept from an earlier keypaste matches an item's title; THREATS.md T-13 records that keypaste does not prevent a rename
    /// that takes the item out of it, so it is a line on the form, never a refusal.
    /// </remarks>
    internal string? RenameAgentNote =>
        IsEditing && TitleChanged && HiddenByTitle() is { Count: > 0 } agents
            ? $"{string.Join(", ", agents)} sees {UnnamedItem.Shown(Title, Url, Username)} by its title; renaming it can hide it from {string.Join(", ", agents)}."
            : null;

    /// <summary>The person's own custom fields while the item is edited, in the order the item lists them and then the ones the edit adds.</summary>
    internal System.Collections.ObjectModel.ObservableCollection<EditedFieldRow> EditedFields { get; } = [];

    /// <summary>The custom fields added to this draft.</summary>
    internal IReadOnlyList<EditedFieldRow> AddedFields => [.. EditedFields.Where(row => row.IsNew)];

    /// <summary>Stored rows keep their editor and read-only rows keep their value. New fields can move between them.</summary>
    internal IReadOnlyList<object> CustomRows
    {
        get
        {
            var shown = ListedFields;

            if (!IsEditing || _disposed)
            {
                return shown;
            }

            var byName = shown.ToDictionary(item => item.Name, StringComparer.Ordinal);
            return [.. EditedFields.Select(row =>
                row.OpenedName is { } name && byName.TryGetValue(name, out var original) && (row.IsReadOnly || original.Editor == row)
                    ? (object)original
                    : row)];
        }
    }

    /// <summary>Adds an empty field to the edit.</summary>
    internal RelayCommand AddEditedFieldCommand { get; }

    /// <summary>Raised with the row a field added to the edit, so the view hands it the keyboard.</summary>
    internal event Action<EditedFieldRow>? EditedFieldAdded;

    /// <summary>The tags Edit draws: the item's own but those shown elsewhere, which Save keeps, and each one typed, a project's among them.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<EntryTagChip> DraftTags { get; private set; } = [];

    /// <summary>
    /// What saving the edit reaches beyond the item, shown before it is written: each project a tag change puts the item in or
    /// takes it out of, and what a field's new name breaks. Names only, never a value; empty until Save needs asking about.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingSave))]
    internal partial IReadOnlyList<string> SaveLines { get; private set; } = [];

    /// <summary>Whether Save waits on the person having read <see cref="SaveLines"/>; Save again writes the edit.</summary>
    internal bool IsConfirmingSave => SaveLines.Count > 0;

    /// <summary>The custom fields by name and protection, for the history's comparison; never a value.</summary>
    internal string FieldsSummary => EntryRevisionRow.Describe(Fields.Select(row => (row.Name, row.IsProtected)));

    /// <summary>The item's own tags, for the history's comparison.</summary>
    internal string TagsSummary => EntryRevisionRow.Describe(Tags.Select(chip => chip.Tag));

    /// <summary>The project environments the item's own tags put it in, for the Environments card.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsEnvironments), nameof(ProjectLines))]
    internal partial IReadOnlyList<EnvironmentRow> Environments { get; private set; } = [];

    /// <summary>Details' Projects row: the one stage's <see cref="EnvironmentRow"/>, or a <see cref="StageGroup"/> for each project of several stages.</summary>
    internal IReadOnlyList<object> ProjectLines => Environments.Count < 2 ? Environments
        : [.. Environments.GroupBy(stage => stage.Project, StringComparer.Ordinal).Select(project => new StageGroup(project.Key, [.. project]))];

    /// <summary>Whether the Environments card shows: the item's own tags put it in a project.</summary>
    internal bool ShowsEnvironments => Environments.Count > 0 && (IsVariable || !IsProjectItem);

    /// <summary>
    /// Each field whose value an agent supplied, while it is still that value: "STRIPE_KEY: Supplied by claude-code on 6 Dec 2026;
    /// rotate it". Names and dates, never a value.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsOrigins))]
    internal partial IReadOnlyList<string> Origins { get; private set; } = [];

    /// <summary>Whether a field's origin is shown.</summary>
    internal bool ShowsOrigins => Origins.Count > 0;

    /// <summary>A tag being typed, added on Return or Save.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddTagCommand))]
    internal partial string DraftTag { get; set; } = string.Empty;

    partial void OnDraftTagChanged(string value)
    {
        if (value.Trim().Length == 0)
        {
            FormClosed?.Invoke();
        }
    }

    /// <summary>Every tag but a project's that the vault's items carry and this item does not, which the tag box offers as a tag is typed; choosing one only fills <see cref="DraftTag"/>.</summary>
    [ObservableProperty]
    internal partial IReadOnlyList<string> TagSuggestions { get; private set; } = [];

    /// <summary>Add field…: Edit, opened when it is not, with a new empty field.</summary>
    /// <summary>Add field: opens Edit, if it is not open, with an empty field to name.</summary>
    internal RelayCommand BeginAddFieldCommand { get; }

    internal AsyncRelayCommand ConfirmRemoveFieldCommand { get; }

    internal RelayCommand CancelRemoveFieldCommand { get; }

    internal RelayCommand AddTagCommand { get; }

    /// <summary>Removes the edit's last tag.</summary>
    internal RelayCommand RemoveLastTagCommand { get; }

    /// <summary>Brings back the tag this edit removed last, in its old place; each run goes back one more.</summary>
    internal RelayCommand RestoreTagCommand { get; }

    /// <summary>The tag Edit just removed or brought back, in words for a screen reader; null once the tags change another way.</summary>
    [ObservableProperty]
    internal partial string? TagChange { get; private set; }

    private readonly Stack<(EntryTagChip Chip, int Place)> _removedTags = [];

    /// <summary>A kind change held until the person confirms the fields it gives agents more freely, with what it says about them; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingKindChange), nameof(KindChangeLines))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmKindChangeCommand), nameof(CancelKindChangeCommand))]
    internal partial (TemplateChoice Choice, IReadOnlyList<string> Lines)? PendingKindChange { get; private set; }

    internal bool IsConfirmingKindChange => PendingKindChange is not null;

    /// <summary>What the pending kind change gives agents more freely: the fields moved and the rules that release them, never a value.</summary>
    internal IReadOnlyList<string> KindChangeLines => PendingKindChange?.Lines ?? [];

    /// <summary>Writes the pending kind change.</summary>
    internal AsyncRelayCommand ConfirmKindChangeCommand { get; }

    /// <summary>Drops the pending kind change, writing nothing.</summary>
    internal RelayCommand CancelKindChangeCommand { get; }

    /// <summary>Reads one custom field out of the open vault as it holds it, for a reveal.</summary>
    internal string? ReadField(string field)
    {
        try
        {
            using var read = _session.Read();
            return read.Vault?.ReadField(Name, field);
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return null;
        }
    }

    /// <summary>The item's current TOTP code, computed from the open vault for a reveal or a copy; the seed is zeroed before this returns.</summary>
    /// <returns>The code, or null once what went wrong was reported.</returns>
    internal string? ReadTotpCode()
    {
        try
        {
            string? refusal = null;
            using var read = _session.Read();
            using var spec = read.Vault?.ReadTotp(Name, out refusal);

            if (spec is null)
            {
                Report(refusal is null
                    ? "This item's one-time code could not be read. The vault may have locked: unlock it, then try again."
                    : TotpRefusal(refusal));
                return null;
            }

            return spec.Code(_session.Clock).Value;
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return null;
        }
    }

    /// <summary>The current code of a field typed as a one-time code, computed from the open vault for a reveal or a copy; the seed is zeroed before this returns.</summary>
    /// <returns>The code, or null once what went wrong was reported.</returns>
    internal string? ReadFieldCode(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        try
        {
            string? refusal = null;
            using var read = _session.Read();
            using var spec = read.Vault?.ReadFieldTotp(Name, row.Name, out refusal);

            if (spec is null)
            {
                Report(FieldCodeProblem(row, refusal));
                return null;
            }

            return spec.Code(_session.Clock).Value;
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return null;
        }
    }

    /// <summary>Whether the header offers Copy as .env: a project's variables, which a .env holds as they are.</summary>
    internal bool OffersCopyAsDotEnv => IsProjectItem;

    /// <summary>
    /// Copies the item's variables as <c>.env</c> text, each field a <c>KEY=value</c> line in the order shown, through the clipboard that clears
    /// itself, as copying each value would, and counted as one use of the item; a field no <c>.env</c> holds, a one-time code, a passkey, a
    /// private key, a certificate, a checkbox or a reference, is left out. An empty variable is written <c>KEY=</c>, as the item holds it and a
    /// <c>.env</c> reads it; a value that can't be read stops the copy and says why, so nothing partial reaches the clipboard.
    /// </summary>
    [RelayCommand]
    private async Task CopyAsDotEnvAsync()
    {
        List<EnvVariable> variables = [];

        foreach (var row in Shown.Where(row => row.Copies && row.Type != FieldType.OneTimeCode))
        {
            var stored = ReadField(row.Name);

            if (stored is null)
            {
                Report($"{row.DisplayName} could not be read. The vault may have locked: unlock it, then try again.");
                return;
            }

            if (stored.Length == 0)
            {
                variables.Add(new EnvVariable(row.Name, string.Empty));
                continue;
            }

            if (Filled(vault => vault.FillPlaceholders(Name, stored), row.DisplayName, "copied") is not { } value)
            {
                return;
            }

            variables.Add(new EnvVariable(row.Name, value));
        }

        if (!DotEnvWriter.TryFormat(variables, out var file, out var error))
        {
            Report(error);
            return;
        }

        await CopyCountedAsync(() => _clipboard.CopyAsync(file.Text, Strings.CopyAsDotEnv)).ConfigureAwait(true);
    }

    /// <summary>Reads one custom field out of the open vault as it leaves keypaste, for a copy: its placeholders filled in, or why it cannot leave reported.</summary>
    /// <returns>The value, or null once what went wrong was reported.</returns>
    internal string? ReadFilledField(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (ReadField(row.Name) is not { Length: > 0 } value)
        {
            Report($"{row.DisplayName} is empty, or could not be read. The vault may have locked: unlock it, then try again.");
            return null;
        }

        return Filled(vault => vault.FillPlaceholders(Name, value), row.DisplayName, "copied");
    }

    /// <summary>A value of this item as it leaves keypaste, its placeholders filled in from the item's own fields.</summary>
    /// <param name="fill">Fills the value in from the open vault.</param>
    /// <param name="what">What the value is, as a sentence about it starts, such as <c>The password</c>.</param>
    /// <param name="refused">What does not happen to it when it cannot leave, such as <c>copied</c>.</param>
    /// <returns>The filled value, never empty, or null once why it cannot leave was reported.</returns>
    internal string? Filled(Func<Vault, PlaceholderFill?> fill, string what, string refused)
    {
        ArgumentNullException.ThrowIfNull(fill);

        PlaceholderFill? filled;
        try
        {
            using var read = _session.Read();
            filled = read.Vault is { } vault ? fill(vault) : null;
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return null;
        }

        if (filled is null)
        {
            Report("That item could not be read. The vault may have locked: unlock it, then try again.");
            return null;
        }

        return Leaving(filled, what, refused);
    }

    /// <summary>A value of this item filled in as it leaves keypaste, or null once why it cannot leave was reported.</summary>
    /// <param name="filled">The value with its placeholders filled in, or why it cannot leave.</param>
    /// <param name="what">What the value is, as a sentence about it starts, such as <c>The password</c>.</param>
    /// <param name="refused">What does not happen to it when it cannot leave, such as <c>copied</c>.</param>
    /// <returns>The filled value, never empty, or null.</returns>
    internal string? Leaving(PlaceholderFill filled, string what, string refused)
    {
        ArgumentNullException.ThrowIfNull(filled);

        if (filled.Value is { Length: > 0 } value)
        {
            return value;
        }

        Report(filled.Refusal is { } refusal
            ? DisplayTextSanitizer.Sanitize($"{what} {refusal}, so it was not {refused}.").Text + " Edit the item so keypaste can fill it in."
            : $"{what} fills in as empty, so it was not {refused}.");
        return null;
    }

    internal DesktopPreferences? GeneratorPreferences { get; init; }

    /// <summary>What a value generated in the pane's forms is made of.</summary>
    internal GeneratorViewModel Generator { get; } = new();

    /// <summary>Generate, beside a form's secret field: a generated value in place of what the field holds.</summary>
    internal RelayCommand<SecretField> GenerateIntoCommand { get; }

    /// <summary>Generate, on the saved password: Edit fields with the generator open, whose Apply fills the new password that Save writes and history keeps the old one of.</summary>
    internal RelayCommand GeneratePasswordCommand { get; }

    /// <summary>Generate, on a protected field: Edit with the generator open for that field, whose Apply fills the value Save writes and history keeps the old one of.</summary>
    internal void GenerateField(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        LeavingFieldForm(() => GenerateIntoField(row));
    }

    private void GenerateIntoField(EntryFieldRow row)
    {
        if (OpenEdit() && row.Editor is { } field)
        {
            OpenGeneratorFor(field.Value);
        }
    }

    private void GeneratePassword() => LeavingFieldForm(() =>
    {
        if (OpenEdit())
        {
            OpenGeneratorFor(NewPassword);
        }
    });

    /// <summary>Generate, beside the new password: the generator, whose Apply puts its value in the field.</summary>
    internal RelayCommand OpenGeneratorCommand { get; }

    /// <summary>Generate, beside a field form's value: the generator, whose Apply puts its value in that field.</summary>
    internal RelayCommand<SecretField> OpenFieldGeneratorCommand { get; }

    /// <summary>The generator while it is open for the new password, else null.</summary>
    internal GeneratorPopoverViewModel? NewPasswordGenerator => GeneratorFor(NewPassword);

    private GeneratorPopoverViewModel? GeneratorFor(SecretField field) =>
        _generatorPopover is { } panel && ReferenceEquals(panel.Target, field) ? panel : null;

    internal RelayCommand CloseGeneratorCommand { get; }

    /// <summary>The generator open for one of the pane's fields, or null while it is closed.</summary>
    internal GeneratorPopoverViewModel? GeneratorPopover
    {
        get => _generatorPopover;
        private set
        {
            if (SetProperty(ref _generatorPopover, value))
            {
                OnPropertyChanged(nameof(HasGeneratorPopover));
                OnPropertyChanged(nameof(NewPasswordGenerator));
            }
        }
    }

    internal bool HasGeneratorPopover
    {
        get => _generatorPopover is not null;
        set
        {
            if (!value)
            {
                CloseGenerator();
            }
        }
    }

    private void OpenGeneratorFor(SecretField? field)
    {
        if (field is null || GeneratorFor(field) is not null)
        {
            return;
        }

        CloseGenerator();

        // The item's settings are its password's, which starts from them whatever another field was given in this edit.
        // Another field's generated value keeps its own settings until replaced.
        var forPassword = ReferenceEquals(field, NewPassword);
        var remembered = ReadGeneratorSettings();
        var saved = forPassword ? _passwordRecipe ?? remembered
            : field.IsGenerated ? null
            : _usedInEdit ? Generator.Recipe
            : remembered;
        GeneratorPopover = new GeneratorPopoverViewModel(_clipboard, Generator, field, value => KeepGeneratedAsync(field, value),
            value => UseGenerated(field, value), CloseGenerator, GeneratorPreferences, saved, database: Kind == EntryKind.Database, replaced: forPassword ? remembered : null);
    }

    // A custom field's value is kept under the field's name, so Details never offers it as the password.
    private async Task<string?> KeepGeneratedAsync(SecretField field, SecretField value)
    {
        var forField = ReferenceEquals(field, NewPassword) ? null : AllEditedFields.FirstOrDefault(row => row.Holds(field))?.Name;
        var problem = await GeneratorHistoryViewModel.KeepAsync(_session, value, _uuid, forField).ConfigureAwait(true);

        if (!_disposed)
        {
            ReadGeneratedPasswords();
        }

        return problem;
    }

    private void UseGenerated(SecretField field, SecretField value)
    {
        field.TakeFrom(value);
        _generatedInto = field;
        _usedInEdit = true;

        if (ReferenceEquals(field, NewPassword))
        {
            _passwordRecipe = Generator.Recipe;
        }

        Report(null);
    }

    private void CloseGeneratorFor(SecretField field)
    {
        if (GeneratorFor(field) is not null)
        {
            CloseGenerator();
        }
    }

    private void CloseGenerator()
    {
        var panel = GeneratorPopover;
        GeneratorPopover = null;
        panel?.Dispose();
    }

    private SecretRecipe? ReadGeneratorSettings()
    {
        using var read = _session.Read();
        return read.Vault?.ReadGeneratorSettings(Name);
    }

    partial void OnIsEditingChanged(bool value)
    {
        if (!value && _generatorPopover is { } panel && (ReferenceEquals(panel.Target, NewPassword) || AllEditedFields.Any(row => row.Holds(panel.Target))))
        {
            CloseGenerator();
        }

        OnPropertyChanged(nameof(ShowsServer));
        OnPropertyChanged(nameof(OffersServerUpdate));
        OnPropertyChanged(nameof(TitleProblem));
        OnPropertyChanged(nameof(HasTitleProblem));
        OnPropertyChanged(nameof(RenameAgentNote));
        AddEditedFieldCommand.NotifyCanExecuteChanged();
    }

    private void GenerateInto(SecretField? field)
    {
        if (field is null)
        {
            return;
        }

        var wasWithdrawn = IsWithdrawn(field);
        _generatedInto = field;

        if (Generator.Recipe is { } recipe)
        {
            field.Generate(recipe);

            if (_passwordRecipe is not null && ReferenceEquals(field, NewPassword))
            {
                _passwordRecipe = recipe;
            }

            if (wasWithdrawn)
            {
                Report(null);
            }
        }
        else
        {
            field.Withdraw();
            Report(Generator.Error);
        }
    }

    private static bool IsWithdrawn(SecretField field) => field.IsGenerated && !field.HasValue;

    // A form whose generated value the generator's choices no longer make writes nothing until they make one again.
    private bool RefusesWithdrawn(SecretField field)
    {
        if (!IsWithdrawn(field))
        {
            return false;
        }

        Report(Generator.Error);
        return true;
    }

    /// <summary>Asks whether to remove one field.</summary>
    internal void BeginRemoveField(ItemField row) =>
        LeavingFieldForm(() =>
        {
            CloseTotpForms();
            ReadWhatRemovingTakes(row);
            RemovingField = row;
            Report(null);
        });

    private void ReadWhetherHistoryKeeps()
    {
        using var read = _session.Read();

        try
        {
            KeepsRemovedField = read.Vault?.KeepsNextRevision(Name) ?? true;
        }
        catch (VaultException e)
        {
            Report(e.Message);
        }
    }

    private void ReadWhatRemovingTakes(ItemField row)
    {
        RemovedFieldReadBy = string.Empty;
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return;
        }

        try
        {
            KeepsRemovedField = vault.KeepsNextRevision(Name);

            // The query names every stage the item is in, so for a field that is no variable those are left out, even one that fills in from it.
            var own = row.IsVariable ? [] : (_session.ReadEnvironments(vault, Name) ?? []).Select(environment => new ProjectMembership(environment.Project, environment.Environment)).ToHashSet();
            RemovedFieldReadBy = UseText.StagesReadIt([.. row.ReadNames.SelectMany(field => EnvResolution.StagesReading(vault, Name with { Uuid = _uuid }, field)).Distinct().Where(stage => !own.Contains(stage))]);
        }
        catch (VaultException e)
        {
            Report(e.Message);
        }
    }

    /// <summary>Opens another of the pane's field forms, first asking when the one open holds what was typed.</summary>
    private void LeavingFieldForm(Action open)
    {
        if (SetTotpDraft() is { } draft && AskDiscard is { } ask)
        {
            ask(draft, open, null);
        }
        else
        {
            open();
        }
    }

    /// <summary>Raised with a field's name when its row was replaced under the keyboard.</summary>
    internal event Action<string>? FieldRebuilt;

    /// <summary>How leaving a form holding what was typed is asked about, or null to leave without asking.</summary>
    internal Action<string, Action, Action?>? AskDiscard { get; set; }

    /// <summary>Called last when a form here closes, which may replace this pane.</summary>
    internal Action? FormClosed { get; set; }

    /// <summary>Replaces the password with a generated one, after asking.</summary>
    internal RelayCommand RotateCommand { get; }

    internal AsyncRelayCommand ConfirmRotateCommand { get; }

    internal RelayCommand CancelRotateCommand { get; }

    /// <summary>Whether the pane is asking whether to rotate.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwnPrimary))]
    [NotifyCanExecuteChangedFor(nameof(RotateCommand), nameof(ConfirmRotateCommand), nameof(CancelRotateCommand))]
    internal partial bool IsConfirmingRotate { get; private set; }

    /// <summary>What the confirm row asks: whose password, and where else it must change.</summary>
    internal string RotatePrompt => UseText.RotatePassword(DisplayTitle, WebAddress.TryOpenable(Url, out var address) ? address.Host : null);

    /// <summary>When the entry was created, as the metadata row shows it.</summary>
    [ObservableProperty]
    internal partial string Created { get; private set; } = string.Empty;

    /// <summary>Details' Created: the day the item was made, "12 Aug 2025".</summary>
    [ObservableProperty]
    internal partial string CreatedDay { get; private set; } = string.Empty;

    // When the item changed last as the vault now says, the time its save stamped on it; null when it can't be read.
    private DateTimeOffset? ModifiedNow()
    {
        using var read = _session.Read();

        try
        {
            return read.Vault?.ReadTimes(Name)?.Modified;
        }
        catch (VaultException)
        {
            return null;
        }
    }

    // When the item last changed, as Details' Changed row reads it.
    private DateTimeOffset? _modified;

    /// <summary>
    /// Details' Changed: how long since the item last changed, and by whom where that is known: an agent, a terminal or a merge the audit log
    /// records at that moment, or the person, who changed it in this pane this run; with neither, no one is named.
    /// </summary>
    private void ShowChanged()
    {
        if (_modified is not { } modified)
        {
            ChangedLine = string.Empty;
            return;
        }

        var now = _session.Clock.GetUtcNow();
        var logged = _activity?.LastChange(Name) is { } change && (change.At - modified).Duration() <= TimeSpan.FromSeconds(2) ? change : null;
        var byYou = logged is null && _uuid is { } uuid && _session.PersonChanged(uuid, modified);
        ChangedLine = UseText.ChangedAgo(modified, now, logged, byYou);
    }

    /// <summary>Details' Changed: how long since the item last changed, and by whom where known, "1 hour ago, by you".</summary>
    [ObservableProperty]
    internal partial string ChangedLine { get; private set; } = string.Empty;

    /// <summary>When the entry last changed, as the metadata row shows it.</summary>
    [ObservableProperty]
    internal partial string Modified { get; private set; } = string.Empty;

    /// <summary>When its current password was set, as the metadata row shows it.</summary>
    [ObservableProperty]
    internal partial string Rotated { get; private set; } = string.Empty;

    /// <summary>The footer line's tooltip: when the item was created, changed and its password set.</summary>
    internal string TimesTip => string.Join(Environment.NewLine, new[] { (Strings.Created, Created), (Strings.Modified, Modified), (Strings.Rotated, Rotated) }.Where(time => time.Item2.Length > 0).Select(time => $"{time.Item1} {time.Item2}"));

    /// <summary>When the item expires or expired, its local date and time as the metadata row shows it; empty when it never expires.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExpiry))]
    internal partial string Expiry { get; private set; } = string.Empty;

    /// <summary>Whether the item has an expiry, so its metadata row shows.</summary>
    internal bool HasExpiry => Expiry.Length > 0;

    /// <summary>Whether its expiry has passed by the session's clock, as a run judges it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpiryLabel))]
    internal partial bool IsExpired { get; private set; }

    internal string ExpiryLabel => IsExpired ? "Expired" : "Expires";

    /// <summary>
    /// Whether the Agents card shows: an agent attached here whose settings reach this entry
    /// can name it, or it has left the vault or is being asked for. False until the first reading,
    /// and always when nothing answers agents.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAgentsRow))]
    internal partial bool ShowsAgentAccess { get; private set; }

    /// <summary>What agents did with this entry, or null before the first reading.</summary>
    [ObservableProperty]
    internal partial EntryAgentAccess? AgentAccess { get; private set; }

    /// <summary>The Agents card's one line, when <see cref="AgentLines"/> does not list the same agents.</summary>
    [ObservableProperty]
    internal partial string AgentAccessSummary { get; private set; } = "None active";

    internal bool ShowsAgentAccessSummary => AgentLines.Count == 0;

    /// <summary>Whether an agent was released the username within the recent window, which its row marks.</summary>
    [ObservableProperty]
    internal partial bool UsernameHasAgentMark { get; private set; }

    /// <summary>Whether an agent was released the password within the recent window.</summary>
    [ObservableProperty]
    internal partial bool PasswordHasAgentMark { get; private set; }

    /// <summary>Whether an agent was released the website within the recent window.</summary>
    [ObservableProperty]
    internal partial bool UrlHasAgentMark { get; private set; }

    /// <summary>Whether an agent was released the notes within the recent window.</summary>
    [ObservableProperty]
    internal partial bool NotesHasAgentMark { get; private set; }

    /// <summary>Whether Details' Agents row shows: an agent was released the item, or one that can name it is attached.</summary>
    internal bool ShowsAgentsRow => ShowsAgentAccess || AgentLines.Count > 0;

    /// <summary>Takes the latest picture of what agents did, never a value.</summary>
    /// <param name="activity">The picture.</param>
    internal void Apply(EntryActivity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);

        if (_entryPath.Length == 0)
        {
            return;
        }

        _activity = activity;

        // Of an item another shares its name with, only what names this item's UUID is its own.
        var now = _session.Clock.GetUtcNow();
        var access = activity.Access(Name, byItem: SharesItsName);
        IReadOnlyList<string> tags = [.. Tags.Select(chip => chip.Tag)];
        ShowsAgentAccess = activity.AgentsCanSee(Name, tags, byItem: SharesItsName);
        AgentAccess = access;
        AgentAccessSummary = UseText.Summary(access, activity.Seeing(Name, tags));
        AgentLines = UseText.Lines(access, now);
        ShowChanged();

        // Of an item another shares its name with, no field is marked, as its name alone can't say which item's field an agent received.
        var recent = SharesItsName ? [] : activity.RecentFields(Name);

        foreach (var row in Fields)
        {
            row.HasAgentMark = recent.Contains(row.Name, StringComparer.Ordinal);
        }

        // The item's own rows, by the names an agent asks for them by: KeePass's, or the lower-case ones requests use.
        bool Asked(params string[] names) => recent.Any(field => names.Contains(field, StringComparer.OrdinalIgnoreCase));
        UsernameHasAgentMark = Asked("UserName", "username");
        PasswordHasAgentMark = Asked("Password");
        UrlHasAgentMark = Asked("URL", "website");
        NotesHasAgentMark = Asked("Notes");
    }

    private IReadOnlyList<string> HiddenByTitle() =>
        [.. _activity?.SeeingOnce(Name, new NewPlace(new EntryName(GroupPath, DraftTitle.Trim()), IsMove: false), [.. Tags.Select(chip => chip.Tag)]).Agents.Where(change => !change.Widens).Select(change => change.Agent) ?? []];

    /// <summary>The Agents card's detail: each client that received this entry.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAgentAccessSummary), nameof(ShowsAgentsRow))]
    internal partial IReadOnlyList<string> AgentLines { get; private set; } = [];

    /// <summary>What sort of entry this is, by Core's one rule.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KindLabel), nameof(IsProjectItem), nameof(OffersCopyAsDotEnv), nameof(ShowsNotesRow), nameof(ShowsAddNote), nameof(Subtitle), nameof(LocationLine), nameof(LocationLead), nameof(LocationName), nameof(RowTags), nameof(HasRowTags), nameof(OffersAddTag), nameof(ShowsEnvironments))]
    internal partial EntryKind Kind { get; private set; }

    internal string KindLabel => IsVariable ? Strings.Variable : EntryKinds.Label(Kind, ItemCertificate?.IsForTls);

    /// <summary>The name of the project variable the item is of its own (<see cref="VariableItem"/>), or null for any other item.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVariable), nameof(DisplayTitle), nameof(KindLabel), nameof(KindIcon), nameof(IsMachineTitle), nameof(Subtitle), nameof(HasLocationLine), nameof(ShowsEnvironments))]
    internal partial string? Variable { get; private set; }

    /// <summary>Where a project variable is, as its row in a list says it; empty for any other item.</summary>
    [ObservableProperty]
    internal partial string StageLine { get; private set; } = string.Empty;

    /// <summary>Opens the one stage a variable is in, or null when it is in several, which Details links.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinksStage))]
    internal partial RelayCommand? OpenOnlyStageCommand { get; private set; }

    internal bool LinksStage => OpenOnlyStageCommand is not null;

    /// <summary>Whether the item is a project variable of its own, whose stages stand under its title and in Details in its folder's place.</summary>
    internal bool IsVariable => Variable is not null;

    /// <summary>Opens one of the item's stages in Projects; the shell's.</summary>
    internal Action<ProjectMembership>? OpenStage { get; set; }

    /// <summary>Whether the item is a project's variables, whose pane holds its variables and Details alone, as the main window draws it.</summary>
    internal bool IsProjectItem => Kind == EntryKind.Project;

    /// <summary>The projects the item's own tags put it in, by name.</summary>
    private IEnumerable<string> ProjectNames => Tags.Select(chip => ProjectTag.Read(chip.Tag)).Where(read => read.Project is { Length: > 0 }).Select(read => read.Project!).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The line under the title: a project's variables name their project, any other item its kind and the folder it is in,
    /// "Login · Folders › Host".
    /// </summary>
    internal string Subtitle => IsProjectItem && ProjectNames.FirstOrDefault() is { } project ? EntryNameSanitizer.Sanitize(project).Text
        : VaultName is { } vault ? (Location.Length > 0 ? $"{vault} › {Location}" : $"{KindLabel}{UseText.DetailSeparator}{vault}")
        : Location.Length > 0 ? $"{KindLabel}{UseText.DetailSeparator}{Strings.Folders} › {Location}"
        : KindLabel;

    /// <summary>
    /// The vault named under the title and in Location while the list shows items from several vaults. Null with one vault in view.
    /// </summary>
    internal string? VaultName { get; init; }

    /// <summary>
    /// Details shows the project, the folder or No folder, keeping the vault name across vaults.
    /// </summary>
    internal string LocationLine => LocationLead + LocationName;

    /// <summary>The heading before the location, including the vault name while several vaults are in view.</summary>
    internal string LocationLead => IsProjectItem ? $"{Strings.Projects} › " : VaultName is { } vault ? $"{vault} › "
        : Location.Length == 0 ? string.Empty : $"{Strings.Folders} › ";

    /// <summary>The project's name, the folder's path or No folder.</summary>
    internal string LocationName => IsProjectItem && ProjectNames.FirstOrDefault() is { } project ? EntryNameSanitizer.Sanitize(project).Text
        : Location.Length > 0 ? Location
        : Strings.NoFolder;

    internal bool HasLocationLine => !IsVariable && LocationLine.Length > 0;

    /// <summary>Each group down to this entry.</summary>
    internal string Location => string.Join(" › ", _groupPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(group => EntryNameSanitizer.Sanitize(group).Text));

    /// <summary>Whether the item holds <c>.env</c> text in its notes or a <c>.env</c> attachment, which Import as variables previews in a project.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportVariablesCommand))]
    internal partial bool HoldsDotEnv { get; private set; }

    /// <summary>What Import as variables does with this item: previews its <c>.env</c> text in a project's stage; null offers nothing.</summary>
    internal Action<EntryName>? ImportAsVariables { get; set; }

    /// <summary>Import as variables, from the item's menu.</summary>
    [RelayCommand(CanExecute = nameof(CanImportVariables))]
    private void ImportVariables() => ImportAsVariables?.Invoke(Name);

    private bool CanImportVariables => CanChange && HoldsDotEnv && ImportAsVariables is not null;

    private void ReadDotEnv()
    {
        using var read = _session.Read();

        try
        {
            HoldsDotEnv = read.Vault is { } vault && EnvImport.OffersImport(vault, Name);
        }
        catch (VaultException)
        {
            HoldsDotEnv = false;
        }
    }

    /// <summary>Whether the item's KeePass UUID is known, which Copy KeePass ID copies.</summary>
    internal bool HasKeePassId => _uuid is { Length: > 0 };

    /// <summary>Whether the URL is a link that opens in the browser: http or https, or a bare address as https.</summary>
    internal bool OpensUrl => WebAddress.TryOpenable(Url, out _);

    /// <summary>Whether the URL is shown as text, with a line saying why it opens nothing.</summary>
    internal bool ShowsUrlNote => Url.Length > 0 && !OpensUrl;

    /// <summary>Copies the URL, which is not a secret, with the countdown only once it filled in another field.</summary>
    internal AsyncRelayCommand CopyUrlCommand { get; }

    internal bool ShowsNotes => Notes.Length > 0;

    internal bool HasReference => Reference is not null;

    /// <summary>The ⋯ menu's last row: Move to Trash where the vault keeps a Trash, else Delete, which asks first since it is for good.</summary>
    internal string DeleteLabel
    {
        get
        {
            using var read = _session.Read();
            return read.Vault?.RecyclesDeletedEntries == true ? Strings.MoveToTrash : Strings.Delete;
        }
    }

    /// <summary>Copies <see cref="Reference"/>, which names the entry and holds no value.</summary>
    internal AsyncRelayCommand CopyReferenceCommand { get; }

    /// <summary>Where a failure goes. Owned by the entries screen, which draws the banner.</summary>
    internal Action<string?> Report { get; private set; }

    /// <summary>Where what happened goes that the person should know, such as where a saved copy is: the window's floating notice.</summary>
    internal Action<string, bool>? Tell { get; set; }

    /// <summary>The entry's title, which Edit changes.</summary>
    internal string Title => _title;

    internal string GroupPath => _groupPath;

    /// <summary>
    /// The item this pane is looking at, reached by its UUID.
    /// </summary>
    /// <remarks>Two entries can share a path, so every vault access below goes through this, never the path.</remarks>
    internal EntryName Name => new(_groupPath, _title) { Uuid = _uuid };

    /// <summary>Follows the item to another folder, keeping everything open here.</summary>
    internal void FollowTo(EntryName name)
    {
        _groupPath = name.GroupPath;
        _entryPath = name.GroupPath.Length == 0 ? name.Title : $"{name.GroupPath}/{name.Title}";
        OnPropertyChanged(nameof(GroupPath));
        OnPropertyChanged(nameof(Location));
        OnPropertyChanged(nameof(LocationLine));
        OnPropertyChanged(nameof(LocationLead));
        OnPropertyChanged(nameof(LocationName));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(DisplayPath));
    }

    private EntryActivity? _activity;

    /// <summary>Whether another item has this name now, so the card reads only what is recorded of this item by its UUID.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AgentAccessTip))]
    internal partial bool SharesItsName { get; private set; }

    /// <summary>The Agents row's tooltip: why it shows only this item's use while another has its title.</summary>
    internal string? AgentAccessTip => SharesItsName ? Strings.SharedNameActivity : null;

    /// <summary>Whether another item has this name and neither its username nor its URL tells them apart, which only a rename can then do.</summary>
    [ObservableProperty]
    internal partial bool NothingTellsItApart { get; private set; }

    /// <summary>Takes what the list knows of this item's name, as another item arriving or leaving changes it.</summary>
    /// <param name="shared">Whether another item has the name.</param>
    /// <param name="nothingTells">Whether nothing the list draws tells them apart.</param>
    internal void ShowSharedName(bool shared, bool nothingTells)
    {
        var changed = SharesItsName != shared;
        SharesItsName = shared;

        if (changed && _activity is { } activity)
        {
            Apply(activity);
        }

        NothingTellsItApart = nothingTells;
        Reference = shared ? null : KpReferences.ForEntry(Name);
        OnPropertyChanged(nameof(Reference));
        OnPropertyChanged(nameof(HasReference));
        CopyReferenceCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The <c>kp://</c> reference that names this entry, or null for one no reference resolves.</summary>
    internal string? Reference { get; private set; }

    /// <summary>The title as the pane draws it; a variable's name, or an unnamed item's site, else its username, until the person names it.</summary>
    internal string DisplayTitle => UnnamedItem.Shown(Variable ?? _title, Url, Username);

    /// <summary>Whether the item has no title, so the header shows its site or username in the title's place, muted.</summary>
    internal bool IsUnnamed => UnnamedItem.IsUnnamed(_title);

    /// <summary>Whether the title is a machine name, which the header draws in the monospace as the list does.</summary>
    internal bool IsMachineTitle => IsVariable || EntryRow.IsMachineTitle(DisplayTitle);

    /// <summary>The path as the pane draws it.</summary>
    internal string DisplayPath => EntryNameSanitizer.SanitizePath(_entryPath).Text;

    /// <summary>The username as the pane draws it.</summary>
    /// <remarks>
    /// <para>
    /// <b>Separate from <see cref="Username"/> on purpose.</b> That one seeds
    /// <c>DraftUsername</c> when editing begins and is what the Copy button puts on the clipboard,
    /// so scrubbing it in place would write scrubbed text back into the vault, or paste it. Only
    /// the <c>TextBlock</c> reads this.
    /// </para>
    /// <para>
    /// <b><see cref="DisplayTextSanitizer"/> and not <see cref="EntryNameSanitizer"/>.</b> These
    /// three are read by a person and address nothing — <see cref="Name"/> addresses the entry — so
    /// the name rule's structural set has no argument here and cost a great deal: a URL lost its
    /// slashes, a note its brackets and line breaks, and this field the backslash in a Windows
    /// login. What still goes is everything that can make text misrepresent itself, which
    /// <c>HostileNameRenderingTests</c> holds and <c>FaithfulFieldRenderingTests</c> holds the other
    /// side of. <see cref="DisplayTitle"/> and <see cref="DisplayPath"/> stay on the name rule,
    /// because they are names.
    /// </para>
    /// </remarks>
    internal string DisplayUsername =>
        DisplayTextSanitizer.SanitizeWhole(Username);

    /// <summary>The URL as the pane draws it. Separate from <see cref="Url"/> for the same reason.</summary>
    internal string DisplayUrl =>
        DisplayTextSanitizer.SanitizeWhole(Url);

    /// <summary>The notes as the pane draws it. Separate from <see cref="Notes"/> likewise.</summary>
    internal string DisplayNotes =>
        DisplayTextSanitizer.SanitizeWhole(Notes);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayUsername), nameof(HasUsername), nameof(DisplayTitle))]
    [NotifyCanExecuteChangedFor(nameof(CopyUsernameCommand))]
    internal partial string Username { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpensUrl), nameof(ShowsUrlNote), nameof(DisplayUrl), nameof(HasUrl), nameof(RotatePrompt), nameof(DisplayTitle), nameof(SetupFinish))]
    [NotifyCanExecuteChangedFor(nameof(CopyUrlCommand), nameof(OpenUrlCommand))]
    internal partial string Url { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNotes), nameof(DisplayNotes), nameof(DotsInMonospace))]
    internal partial string Notes { get; private set; }

    /// <summary>
    /// How long the password is, which is all this object knows about it.
    /// </summary>
    /// <remarks>
    /// A length rather than a value, for the mask — the same trade
    /// <see cref="Controls.MaskedInput.MaskedLength"/> makes. It is a disclosure, and a small one:
    /// it is visible to anyone who can already see that an entry exists.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaskedLength), nameof(HasPassword), nameof(DotsInMonospace))]
    [NotifyCanExecuteChangedFor(nameof(CopyPasswordCommand), nameof(RotateCommand), nameof(GeneratePasswordCommand))]
    internal partial int PasswordLength { get; private set; }

    internal bool HasUsername => Username.Length > 0;

    internal bool HasUrl => Url.Length > 0;

    internal bool HasPassword => PasswordLength > 0;

    /// <inheritdoc/>
    public int MaskedLength => PasswordLength;

    /// <summary>A replacement password, while editing. Empty means "leave it alone".</summary>
    /// <remarks>
    /// Empty rather than a separate "change the password" switch: the field is the switch. Somebody
    /// editing a username should not have to say they are not touching the password, and a
    /// replacement nobody typed is exactly what an empty buffer already means.
    /// </remarks>
    internal SecretField NewPassword { get; }

    /// <summary>The entry's earlier values, and the way back to one of them.</summary>
    /// <remarks>
    /// Always here and never null, so the section can bind whether or not it has been opened; it
    /// reads nothing out of the vault until somebody asks for it.
    /// </remarks>
    internal EntryHistoryViewModel History { get; }

    /// <summary>The item's attachments by name and size, and the way to add, replace, remove and save them.</summary>
    internal EntryAttachmentsViewModel Attachments { get; }

    /// <summary>Details' Generated passwords: the values the generator history keeps for this item, newest first, each masked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGeneratedPasswords))]
    internal partial IReadOnlyList<GeneratedPasswordRow> GeneratedPasswords { get; private set; } = [];

    internal bool HasGeneratedPasswords => GeneratedPasswords.Count > 0;

    private void ReadGeneratedPasswords()
    {
        if (_uuid is not { Length: > 0 } uuid)
        {
            GeneratedPasswords = [];
            return;
        }

        using var read = _session.Read();
        GeneratedPasswords = [.. GeneratorHistoryViewModel.For(read.Vault, uuid)
            .Select(kept => new GeneratedPasswordRow(_session, _clipboard, kept, Title) { Now = _session.Clock.GetUtcNow() })];
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTotp), nameof(ShowsTotpProblem), nameof(CanAddTotp), nameof(CanRemoveTotp), nameof(HasOwnPrimary), nameof(ShowsEnvironments), nameof(ShowsOrigins), nameof(IsViewing))]
    [NotifyPropertyChangedFor(nameof(PasswordChanged), nameof(NotesChanged))]
    [NotifyCanExecuteChangedFor(nameof(EditCommand), nameof(CancelCommand), nameof(SaveCommand), nameof(RotateCommand), nameof(GeneratePasswordCommand), nameof(OpenGeneratorCommand), nameof(BeginSetTotpCommand), nameof(BeginRemoveTotpCommand))]
    internal partial bool IsEditing { get; private set; }

    /// <summary>Whether the pane shows the item rather than its in-place editor.</summary>
    internal bool IsViewing => !IsEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SuggestedUsernames), nameof(SuggestedUsernamesSpoken))]
    internal partial string DraftUsername { get; set; } = string.Empty;

    /// <summary>The usernames this vault already uses that hold what is typed, which Edit's username box offers; choosing one fills it.</summary>
    internal IReadOnlyList<string> SuggestedUsernames => SuggestedFor(DraftUsername);

    /// <summary>Edit's username box's filter, by the same rule as <see cref="SuggestedUsernames"/>.</summary>
    internal Func<string, IReadOnlyList<string>> SuggestUsernames => SuggestedFor;

    private IReadOnlyList<string> SuggestedFor(string typed) => IsEditing && typed != _editOpenedWith.Username ? _usernames.Matching(typed) : [];

    internal string? SuggestedUsernamesSpoken => UsernameSuggestions.Spoken(DraftUsername, SuggestedUsernames);

    /// <summary>Every username this vault uses, Edit's username box's items, which it narrows as one is typed.</summary>
    internal IReadOnlyList<string> UsedUsernames => _usernames.Used;

    [ObservableProperty]
    internal partial string DraftUrl { get; set; } = string.Empty;

    /// <summary>The notes in Edit, held as a secret is whether they start hidden or not: drawn by the editor and never in a text control.</summary>
    internal SecretField NewNotes { get; }

    /// <summary>Copies the password, with the auto-clearing countdown.</summary>
    internal AsyncRelayCommand CopyPasswordCommand { get; }

    /// <summary>Copies the username, which is not a secret, with the countdown only once it filled in another field.</summary>
    internal AsyncRelayCommand CopyUsernameCommand { get; }

    internal AsyncRelayCommand SaveCommand { get; }

    /// <summary>Refreshes from the vault after a save.</summary>
    internal void Reload()
    {
        VaultEntry? found;
        try
        {
            using var read = _session.Read();
            found = read.Vault?.Find(Name);

            if (found is not null)
            {
                ReadNotesStartHidden(read.Vault);
            }
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return;
        }

        if (found is not { } entry)
        {
            return;
        }

        Username = entry.Username;
        Url = entry.Url;
        Notes = entry.Notes;
        PasswordLength = entry.Password.Length;
        Changed?.Invoke(this, EventArgs.Empty);
        Kind = EntryKinds.Of(entry);
        ReadFieldsAndTags();
        Attachments.Read();
        ReadDotEnv();
        ReadGeneratedPasswords();
    }

    /// <summary>Whether the item's long fields show every line, all of them together, until it closes.</summary>
    [ObservableProperty]
    internal partial bool ShowsAllLines { get; set; }

    /// <summary>Reads again what a change this pane did not make can reach: its values, its times and an open history.</summary>
    internal void ReadAgain()
    {
        Reload();
        ReadTimes();
        History.Refresh();
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public string? Reveal()
    {
        try
        {
            using var read = _session.Read();
            return read.Vault?.Find(Name)?.Password;
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return null;
        }
    }

    /// <inheritdoc/>
    /// <remarks>The pane has one current password, so there is no slot to give back.</remarks>
    public void Conceal()
    {
    }

    /// <summary>What Security's last check says of this item's password, or null while it has said nothing, as for an item with no password.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSecurity))]
    internal partial ItemSecurity? Security { get; private set; }

    internal bool HasSecurity => Security is not null;

    /// <summary>Reads <see cref="Security"/> from <paramref name="check"/>, the item's vault's, and again whenever its findings move on.</summary>
    internal void FollowSecurity(RecommendationsViewModel? check)
    {
        if (_securityCheck is not null)
        {
            _securityCheck.PropertyChanged -= OnSecurityCheckChanged;
        }

        _securityCheck = check;

        if (check is not null)
        {
            check.PropertyChanged += OnSecurityCheckChanged;
        }

        ReadSecurity();
    }

    private void OnSecurityCheckChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RecommendationsViewModel.Passwords))
        {
            ReadSecurity();
        }
    }

    private void ReadSecurity() => Security = HasPassword ? _securityCheck?.SecurityOf(_uuid) : null;

    /// <summary>
    /// Lets go of everything read out of the vault.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Called when the selection changes and when the shell is disposed, which is what a lock does.
    /// Without it this object goes on holding a username, a URL and a notes field after the vault
    /// that produced them is gone — and it can be referenced by an in-flight continuation long
    /// after the shell has stopped pointing at it.
    /// </para>
    /// <para>
    /// <b>What this is and is not.</b> A <c>string</c> cannot be wiped, so the characters may
    /// survive in the heap until a collection; T-18 and <see cref="SecretBuffer"/>'s own remarks say
    /// so. What this buys is that no live object exposes them, which is exactly the claim
    /// <c>SecretHygieneTests.Nothing_built_while_unlocked_survives_the_lock</c> makes.
    /// </para>
    /// </remarks>
    public void Dispose()
    {
        _disposed = true;
        _saveEnded = null;
        Changes.Changed -= OnCanChange;
        _editSecrets?.Dispose();
        FollowSecurity(null);
        CloseGenerator();
        FormClosed = null;
        _editOpenedWith = (string.Empty, string.Empty, string.Empty);
        _editOpenedTags = [];
        _usernames = new UsernameSuggestions(null);
        OnPropertyChanged(nameof(UsedUsernames));
        _entryPath = string.Empty;
        _title = string.Empty;
        _groupPath = string.Empty;
        Username = string.Empty;
        Url = string.Empty;
        Notes = string.Empty;
        DraftUsername = string.Empty;
        DraftUrl = string.Empty;
        NewNotes.Dispose();
        PasswordLength = 0;
        _uuid = null;
        Reference = null;
        AgentLines = [];
        Fields = [];
        Totp = null;
        TotpProblem = null;
        Tags = [];
        TagSuggestions = [];
        RemovingField = null;
        DisposeEditedFields();
        SaveLines = [];
        DraftTags = [];
        ForgetRemovedTags();
        DraftTitle = string.Empty;
        CloseTotpForms();
        NewTotp.Dispose();
        ForgetSetup();
        _setupSecrets?.Dispose();
        TypePopover = null;
        Loosening = null;
        Environments = [];
        Variable = null;
        DraftTag = string.Empty;
        NewPassword.Dispose();
        TitlePaste.Dispose();
        UsernamePaste.Dispose();
        UrlPaste.Dispose();
        History.Dispose();
        Attachments.Dispose();

        OnPropertyChanged(nameof(Reference));
        OnPropertyChanged(nameof(HasKeePassId));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(GroupPath));
        OnPropertyChanged(nameof(Location));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(LocationLine));
        OnPropertyChanged(nameof(LocationName));
        OnPropertyChanged(nameof(HasLocationLine));
        OnPropertyChanged(nameof(HasReference));
    }

    /// <summary>Picks up what a restore left, and tells the screen which entry it left it on.</summary>
    /// <remarks>
    /// A restored revision can carry an older title, and then this pane addresses an entry that no
    /// longer exists — so the pane refreshes itself only when the identity survived, and the screen
    /// rebuilds it either way.
    /// </remarks>
    private void Restored(EntryName name)
    {
        if (name == Name)
        {
            Reload();
            History.Refresh();
        }

        _restored(name);
    }

    private async Task CopyPasswordAsync()
    {
        // Read at the moment of the press, from the open vault, and handed straight on. The value
        // is a local for the length of this method and is in no field of this object.
        string? found;
        try
        {
            using var read = _session.Read();
            found = read.Vault?.Find(Name)?.Password;
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return;
        }

        if (found is not { Length: > 0 } stored)
        {
            Report("That item could not be read. The vault may have locked: unlock it, then try again.");
            return;
        }

        if (Filled(vault => vault.FillPlaceholders(Name, stored), "The password", "copied") is { } password)
        {
            await CopyCountedAsync(() => _clipboard.CopyAsync(password, Strings.Password, PasswordField.CopySource)).ConfigureAwait(true);
        }
    }

    /// <summary>Copies the notes, cleared after the countdown as a copied password is.</summary>
    [RelayCommand]
    private Task CopyNotesAsync() => CopyCountedAsync(() => _clipboard.CopyAsync(Notes, Strings.Notes, NotesField.CopySource));

    private async Task CopyUsernameAsync() =>
        await CopyFilledAsync(Username, "The username", UsernameField).ConfigureAwait(true);

    /// <summary>Opens the URL in the default browser, its placeholders filled in.</summary>
    [RelayCommand(CanExecute = nameof(OpensUrl))]
    private async Task OpenUrlAsync() => await OpenAddressAsync(Url, "The URL").ConfigureAwait(true);

    /// <summary>Opens a web-address field in the default browser, its placeholders filled in, as the URL opens.</summary>
    internal async Task OpenFieldAsync(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (row.Value is { } stored)
        {
            await OpenAddressAsync(stored, row.DisplayName).ConfigureAwait(true);
        }
    }

    private async Task OpenAddressAsync(string stored, string what)
    {
        if (Filled(vault => vault.FillPlaceholders(Name, stored), what, "opened") is not { } url)
        {
            return;
        }

        if (!WebAddress.TryOpenable(url, out var address))
        {
            Report($"Filled in, {what} is not a web address keypaste opens, so it was not opened. Copy it to use it.");
            return;
        }

        if (!await LaunchAsync(address).ConfigureAwait(true))
        {
            Report($"Your system didn't open {DisplayTextSanitizer.Sanitize(stored).Text}. Copy it and paste it into your browser.");
        }
    }

    /// <summary>Has the platform open an address the person asked to open: a web address, or an email address to write to.</summary>
    /// <returns>Whether the platform said it opened it.</returns>
    private async Task<bool> LaunchAsync(Uri address)
    {
#pragma warning disable RS0030 // An address the person asked to open.
        return _web is not null && await _web.OpenAsync(address).ConfigureAwait(true);
#pragma warning restore RS0030
    }

    private async Task CopyUrlAsync() =>
        await CopyFilledAsync(Url, "The URL", UrlField).ConfigureAwait(true);

    /// <summary>Copies a field that is not a secret as it leaves keypaste; once it filled in another field it may carry one, so it gets the countdown.</summary>
    private async Task CopyFilledAsync(string stored, string what, BuiltInField field)
    {
        if (Filled(vault => vault.FillPlaceholders(Name, stored), what, "copied") is not { } value)
        {
            return;
        }

        await CopyCountedAsync(() => string.Equals(value, stored, StringComparison.Ordinal)
            ? _clipboard.CopyPlainAsync(value, field.DisplayName, field.CopySource)
            : _clipboard.CopyAsync(value, field.DisplayName, field.CopySource)).ConfigureAwait(true);
    }

    private async Task CopyReferenceAsync()
    {
        if (Reference is { } reference)
        {
            await _clipboard.CopyPlainAsync(reference, Strings.Reference).ConfigureAwait(true);
        }
    }

    private void ReadTimes()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return;
        }

        try
        {
            var now = _session.Clock.GetUtcNow();
            var times = vault.ReadTimes(Name);
            Created = UseText.Dated(times?.Created, now);
            CreatedDay = UseText.Day(times?.Created);
            _modified = times?.Modified;
            ShowChanged();
            Modified = UseText.Dated(times?.Modified, now);
            Expiry = UseText.LocalMinute(times?.Expires);
            IsExpired = times?.Expires <= now;
            _expires = times?.Expires;
            OnPropertyChanged(nameof(ShowsExpiryEdit));
            Rotated = UseText.Dated(EntryRotation.LastRotated(vault, Name), now);
            OnPropertyChanged(nameof(TimesTip));
            _uuid = vault.EntryUuid(Name);
            OnPropertyChanged(nameof(HasKeePassId));
        }
        catch (VaultException e)
        {
            Report(e.Message);
        }
    }

    private async Task ConfirmRotateAsync()
    {
        IsConfirmingRotate = false;

        var name = Name;
        var path = _entryPath;
        ReplacedVersions? replaced = null;
        var write = await SavingAsync(WriteInThisUnlockAsync(
            vault =>
            {
                replaced = ReplacedVersions.Of(vault, name);
                return EntryRotation.Rotate(vault, name, SecretRecipe.Default);
            },
            outcome => outcome == RotateOutcome.Rotated)).ConfigureAwait(true);
        var problem = write.Outcome == WriteOutcome.NothingToSave
            ? $"'{path}' could not be rotated here. Generate a new password in its edit form instead."
            : write.Problem("make your change again");

        // Said even when the pane closed meanwhile, since the change was not made; only the pane's refresh is skipped.
        if (problem is not null)
        {
            Report(problem);
            return;
        }

        if (_session.HasLost(replaced))
        {
            TellHistoryLost();
        }

        if (_disposed)
        {
            return;
        }

        Reload();
        ReadTimes();
        History.Refresh();
        Report(null);
    }

    private void ReadFieldsAndTags()
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return;
        }

        try
        {
            Tags = [.. (vault.Tags(Name) ?? []).Select(tag => new EntryTagChip(tag))];
            Kind = vault.Find(Name) is { } entry ? EntryKinds.Of(entry) : Kind;
            var certificate = vault.ReadCertificateItem(Name);
            _certificateField = certificate?.Field;
            ItemCertificate = certificate?.Facts;
            Exclusions = vault.ReadExclusions(Name) ?? Exclusions;
            ReadNotesStartHidden(vault);
            Fields = [.. (vault.Fields(Name) ?? []).Select(field => new EntryFieldRow(this, field, Layout.Preset(field.Name)))];
            TagSuggestions = [.. TagsInUse.Of(vault).Except(Tags.Select(chip => chip.Tag), StringComparer.Ordinal)];
            var variable = vault.ReadVariableItem(Name);
            var stages = (variable?.Stages ?? []).ToList();
            Variable = variable?.Variable;
            StageLine = variable is null ? string.Empty : UseText.StageLine(variable.Where);
            OpenOnlyStageCommand = stages is [var only] ? new RelayCommand(() => OpenStage?.Invoke(only)) : null;
            Environments = [.. (_session.ReadEnvironments(vault, Name) ?? [])
                .Select(environment => (Read: environment, Stage: new ProjectMembership(environment.Project, environment.Environment)))
                .OrderBy(environment => stages.IndexOf(environment.Stage))
                .Select(environment => new EnvironmentRow(environment.Read, Tags) { OpenCommand = new RelayCommand(() => OpenStage?.Invoke(environment.Stage)) })];
            Origins = [.. vault.FieldOrigins(Name).Where(origin => origin.Kind == FieldOrigin.Supplied)
                .Select(origin => $"{EntryNameSanitizer.Sanitize(origin.Field, CredentialFields.MaximumFieldLength).Text}: {origin.Shown}")];
            ReadTotp(vault);
            ReadServer(vault);
            LayoutChanged();
        }
        catch (VaultException e)
        {
            Report(e.Message);
        }
    }

    /// <summary>Takes the TOTP's shape, never its seed: the spec is zeroed here, and each code is computed again at its press.</summary>
    private void ReadTotp(Vault vault)
    {
        using var spec = vault.ReadTotp(Name, out var refusal);

        Totp = spec is null ? null : new EntryTotpRow(this, _session.Clock, _post, spec.Digits, spec.Period);
        TotpProblem = refusal is null ? null : TotpRefusal(refusal);
    }

    /// <summary>What the pane says of a TOTP keypaste refuses, from the refusal, which names a field and never a value.</summary>
    private static string TotpRefusal(string refusal) =>
        DisplayTextSanitizer.Sanitize($"keypaste can't show this item's one-time code. {refusal} Correct that field to see the code here.").Text;

    /// <summary>Makes one change to this entry through core and saves it, as one revision.</summary>
    /// <param name="change">The change; false when it found nothing to change.</param>
    /// <param name="unchanged">What to say when it found nothing, or null to say the entry is gone.</param>
    /// <returns>Whether the change was saved.</returns>
    /// <remarks>The item's name is read here, on the window's thread, and handed to <paramref name="change"/>, which runs off it while the pane may close.</remarks>
    private Task<bool> WriteAsync(Func<Vault, EntryName, bool> change, string? unchanged) => WriteOrSayAsync(change, () => unchanged);

    /// <summary>As <see cref="WriteAsync"/>, for a change whose reason to do nothing is known only once it ran.</summary>
    private async Task<bool> WriteOrSayAsync(Func<Vault, EntryName, bool> change, Func<string?> unchanged)
    {
        var name = Name;
        var path = _entryPath;
        var write = await SavingAsync(WriteInThisUnlockAsync(vault => change(vault, name), changed => changed)).ConfigureAwait(true);
        var problem = write.Outcome == WriteOutcome.NothingToSave
            ? unchanged() ?? $"'{path}' is no longer in this vault. Choose another item."
            : write.Problem("make your change again");

        // Said even when the pane closed meanwhile, since the change was not made; only the pane's refresh is skipped.
        if (problem is not null)
        {
            Report(problem);
            return false;
        }

        if (_disposed)
        {
            return true;
        }

        // A Details choice writes immediately. Refreshing the fields would detach an open edit from its draft.
        if (IsEditing)
        {
            Exclusions = HeldExclusions() ?? Exclusions;
        }
        else
        {
            ReadFieldsAndTags();
            ReadTimes();
        }

        // The change is a revision now, and a list read before it would name the wrong one at every index.
        History.Refresh();
        Report(null);
        return true;
    }

    /// <summary>Says once, in the floating notice, that an edit left no earlier version, even when the pane closed meanwhile.</summary>
    internal void TellHistoryLost(int items = 1) => Tell?.Invoke(HistoryWords.NotKeptBy(items), false);

    private Task<WriteResult<T>> WriteInThisUnlockAsync<T>(Func<Vault, T> edit, Func<T, bool> changed)
    {
        var about = EditIdentity;
        return _unlock is { } lifetime
            ? _session.WritingAsync(() => _session.WriteFor(lifetime, edit, changed, lockApart: false, about))
            : Task.FromResult(new WriteResult<T>(WriteOutcome.Locked));
    }

    /// <summary>Holds the pane still while <paramref name="write"/> saves, so nothing typed meanwhile is lost to the end of the save.</summary>
    private async Task<WriteResult<T>> SavingAsync<T>(Task<WriteResult<T>> write)
    {
        IsSaving = true;
        SaveWords = Strings.Saving;
        var saved = false;

        try
        {
            var result = await write.ConfigureAwait(true);
            saved = result.Outcome == WriteOutcome.Saved;

            // Who changed it is known only here, as the vault records no actor: the item's Changed row says "by you" from now on.
            if (saved && _uuid is { } uuid)
            {
                _session.NotePersonChanged(uuid, ModifiedNow());
            }

            return result;
        }
        finally
        {
            IsSaving = false;
            SaveWords = saved ? Strings.Saved : string.Empty;

            if (saved)
            {
                _ = ForgetSavedAsync();
            }
        }
    }

    /// <summary>Takes "Saved" from the header once it has been seen, unless another save has begun.</summary>
    private async Task ForgetSavedAsync()
    {
        await Task.Delay(SavedShowsFor).ConfigureAwait(false);
        _post(() =>
        {
            if (!IsSaving && SaveWords == Strings.Saved)
            {
                SaveWords = string.Empty;
            }
        });
    }

    /// <summary>How long the header says "Saved" after a save.</summary>
    internal static TimeSpan SavedShowsFor { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The header shows “Saving…” with the spinner while a save runs, then “Saved” for a moment.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveWords), nameof(IsSavedShown))]
    internal partial string SaveWords { get; private set; } = string.Empty;

    internal bool HasSaveWords => SaveWords.Length > 0;

    internal bool IsSavedShown => SaveWords == Strings.Saved;

    /// <summary>Whether a change made here is being saved, while the edit takes no more input and Cancel waits for it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditCommand), nameof(SaveCommand), nameof(CancelCommand), nameof(CancelSetTotpCommand))]
    internal partial bool IsSaving { get; private set; }

    /// <summary>Raised before a save turns the pane off and before its fields are drawn again, either of which would leave the keyboard on nothing.</summary>
    internal event Action? Redrawing;

    partial void OnIsSavingChanging(bool value) => Redrawing?.Invoke();

    partial void OnFieldsChanging(IReadOnlyList<EntryFieldRow> value) => Redrawing?.Invoke();

    /// <summary>What renaming a field breaks, in sentences, or nothing when it needs no question: the project variable it is, the <c>kp://</c> references that name it and the item's fields whose <c>{S:…}</c> names it.</summary>
    private List<string> Breaks(Vault vault, string field, string newName)
    {
        var change = FieldRenameChange.Preview(vault, Name, field);
        var stagesGivingField = Tags
            .Select(chip => ProjectTag.Read(chip.Tag))
            .Where(tag => tag.Kind == ProjectTagKind.Member && EnvConvention.IsVariableField(field, Name.Title))
            .ToList();

        if (change is null || (stagesGivingField.Count == 0 && change.References.Count == 0 && change.Placeholders.Count == 0))
        {
            return [];
        }

        var old = EntryNameSanitizer.Sanitize(field).Text;
        var renamed = EntryNameSanitizer.Sanitize(newName).Text;
        List<string> lines = [];

        var byRenamedStillVariable = stagesGivingField
            .GroupBy(tag => EnvConvention.IsVariableField(newName, Name.Title))
            .OrderByDescending(group => group.Key);

        foreach (var stillVariable in byRenamedStillVariable)
        {
            var where = string.Join(", ", stillVariable
                .Select(tag => EntryNameSanitizer.SanitizePath($"{tag.Project}/{tag.Environment}").Text)
                .Distinct(StringComparer.Ordinal));
            lines.Add(stillVariable.Key
                ? $"{old} is a variable of {where}. Renamed, those stages give {renamed} instead, and nothing there gives {old}."
                : $"{old} is a variable of {where}. {renamed} is not a variable here, since a lower-case variable is the one its item's title names, so those stages stop giving {old}.");
        }

        if (change.References.Count > 0)
        {
            lines.Add($"These references name {old} and will find nothing: {string.Join(", ", change.References)}.");
        }

        if (change.Placeholders.Count > 0)
        {
            var fields = string.Join(", ", change.Placeholders.Select(field => EntryNameSanitizer.Sanitize(field).Text));
            lines.Add($"{{S:{old}}} in {fields} will fill in nothing.");
        }

        return [.. lines.Select(line => DisplayTextSanitizer.Sanitize(line).Text)];
    }

    private async Task ConfirmRemoveFieldAsync()
    {
        if (RemovingField is not { } row)
        {
            return;
        }

        var shown = row.DisplayName;
        var saidKept = KeepsRemovedField;
        var kept = true;
        ReplacedVersions? replaced = null;
        Func<Vault, bool>? undo = null;

        var removed = await WriteAsync(
            (vault, name) =>
            {
                kept = vault.KeepsNextRevision(name);
                replaced = ReplacedVersions.Of(vault, name);
                return (kept || !saidKept) && ChangeField(vault, name, row.StoredName!, kept, () => row.RemoveFrom(vault, name), out undo);
            },
            $"{shown} is no longer on this item.").ConfigureAwait(true);

        if (removed)
        {
            RemovingField = null;

            OfferUndo?.Invoke(UseText.FieldDeleted(shown, !_session.HasLost(replaced)), shown, undo, true);
        }
        else if (saidKept && !kept)
        {
            // The item grew past the limits after the question said its history keeps the value, so it asks again with what is true now.
            KeepsRemovedField = false;
            Report(null);
        }
    }

    private void OpenSetTotp()
    {
        RemovingField = null;
        IsRemovingTotp = false;
        NewTotp.Clear();
        TotpSetupProblem = null;
        IsSettingTotp = true;
        Report(null);
    }

    private void OpenRemoveTotp()
    {
        RemovingField = null;
        CloseTotpForms();
        ReadWhetherHistoryKeeps();
        IsRemovingTotp = true;
        Report(null);
    }

    private void CloseTotpForms()
    {
        IsSettingTotp = false;
        IsRemovingTotp = false;
        NewTotp.Clear();
        TotpSetupProblem = null;
    }

    private void CancelSetTotp()
    {
        CloseTotpForms();
        Report(null);
        FormClosed?.Invoke();
    }

    /// <summary>Writes the setup entered as the item's TOTP through core, which refuses one it cannot compute, naming no value.</summary>
    private async Task ConfirmSetTotpAsync()
    {
        var setup = NewTotp.Compose();

        if (!TotpSetup.IsAccepted(setup, out var refusal))
        {
            TotpSetupProblem = DisplayTextSanitizer.Sanitize(refusal).Text;
            return;
        }

        if (await WriteAsync((vault, name) => vault.SetTotp(name, setup), null).ConfigureAwait(true))
        {
            CloseTotpForms();
            FormClosed?.Invoke();
        }
    }

    /// <summary>Changes the item's kind, first holding it for the person to confirm when it moves fields to a category agents' rules release more freely.</summary>
    private async Task ChangeKindAsync(TemplateChoice? choice)
    {
        using var read = _session.Read();

        if (choice is null || read.Vault is not { } vault)
        {
            return;
        }

        IReadOnlyList<string> lines;

        try
        {
            lines = _uuid is { } item && _session.ReadAccess(vault) is { } access
                ?
                [
                    .. TypeMove.Of(vault, Name, choice.Kind)
                        .SelectMany(move => move.Fields.SelectMany(field => AgentGain.ByType(access, item, field, move.From, move.To, _session.Clock.GetUtcNow()).Distinct().Select(gain => UseText.NowGet(gain, field)))),
                ]
                : [];
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return;
        }

        if (lines.Count > 0)
        {
            PendingKindChange = (choice, [$"Changing this item to {choice.Label} gives agents more:", .. lines]);
            Report(null);
            return;
        }

        await WriteKindAsync(choice, confirmed: false).ConfigureAwait(true);
    }

    private async Task ConfirmKindChangeAsync()
    {
        if (PendingKindChange is not { } pending)
        {
            return;
        }

        PendingKindChange = null;
        await WriteKindAsync(pending.Choice, confirmed: true).ConfigureAwait(true);
    }

    private async Task WriteKindAsync(TemplateChoice choice, bool confirmed)
    {
        IReadOnlyList<TypeMove> moves = [];

        var kind = choice.Kind;

        if (await WriteAsync(
            (vault, name) =>
            {
                moves = TypeMove.Of(vault, name, kind);
                return vault.SetKind(name, kind);
            },
            $"This item is already a {choice.Label}.").ConfigureAwait(true))
        {
            // The kind is read again, so its rows follow the new template at once.
            Reload();
            ListedFactsChanged?.Invoke(Name);

            // A change that moved fields from one fixed type to another is recorded, naming the fields and never a value.
            if (moves.Count > 0 && !_session.RecordKindChange(Name, choice.Kind, moves, confirmed))
            {
                Report("The kind changed, but keypaste couldn't record it in its audit log.");
            }
        }
    }

    /// <summary>Raised once this pane has changed what the list shows of its item: its kind, or the certificate whose last days it counts.</summary>
    internal event Action<EntryName>? ListedFactsChanged;

    private async Task ConfirmRemoveTotpAsync()
    {
        var saidKept = KeepsRemovedField;
        ReplacedVersions? replaced = null;

        if (await WriteAsync(
            (vault, name) =>
            {
                replaced = ReplacedVersions.Of(vault, name);
                return vault.RemoveTotp(name);
            },
            "This item has no one-time code keypaste can remove.").ConfigureAwait(true))
        {
            IsRemovingTotp = false;
        }

        if (saidKept && _session.HasLost(replaced))
        {
            TellHistoryLost();
        }
    }

    // Enter and Save both take the pending tag through the same validation and project confirmation.
    private bool AddDraftTag(string tag)
    {
        if (!TagRules.IsValid(tag, out var error))
        {
            Report(DisplayTextSanitizer.Sanitize(string.Concat(char.ToUpperInvariant(error[0]).ToString(), error.AsSpan(1), ".")).Text);
            return false;
        }

        // One the item already has and shows elsewhere is not added again.
        if (!HasDraftTag(tag) && !(IsShownElsewhere(tag) && _editOpenedTags.Contains(tag, StringComparer.Ordinal)))
        {
            DraftTags = [.. DraftTags, new EntryTagChip(tag, RemoveDraftTag)];
            TagChange = null;
            SaveLines = [];
        }

        DraftTag = string.Empty;
        Report(null);
        return true;
    }

    private void BeginEdit()
    {
        // One form at a time: Edit holds every field, so the pane's smaller forms close, a draft in them already asked about.
        RemovingField = null;
        PendingKindChange = null;
        IsConfirmingRotate = false;
        CloseTotpForms();

        _editOpenedWith = (Title, Username, Url);
        _editOpenedTags = [.. Tags.Select(chip => chip.Tag)];
        using (var read = _session.Read())
        {
            _usernames = new UsernameSuggestions(read.Vault);
        }

        OnPropertyChanged(nameof(UsedUsernames));
        DraftTitle = Title;
        DraftUsername = Username;
        DraftUrl = Url;
        NewNotes.Load(Notes);
        NewPassword.Clear();
        OpenEditedRows();
        DraftTags = [.. _editOpenedTags.Where(tag => !IsShownElsewhere(tag)).Select(tag => new EntryTagChip(tag, RemoveDraftTag))];
        DraftTag = string.Empty;
        SaveLines = [];
        IsEditing = true;
        Report(null);
    }

    private EditedFieldRow NewEditedField(EntryField? field, PresetField? preset = null, string? text = null)
    {
        var made = new EditedFieldRow(field, _clipboard, EditedRowChanged, RemoveEditedField, OpenGeneratorFor, MoveEditedField, row => EditedFieldAsksType?.Invoke(row), EditSecrets, AddPastedFields, preset, text, Layout.Kind) { Picks = PickFields };
        made.PropertyChanged += (_, e) =>
        {
            if (IsEditing && e.PropertyName is nameof(EditedFieldRow.IsChanged))
            {
                ChangedLast(made);
            }
        };
        return made;
    }

    /// <summary>
    /// Add N fields: each <c>KEY=value</c> line pasted into a new field after the first becomes a field of its own under it, named by its key, with
    /// the type on its chip; Save writes them all at once.
    /// </summary>
    private void AddPastedFields(EditedFieldRow pasted, IReadOnlyList<PastedLine> lines)
    {
        var at = EditedFields.IndexOf(pasted);

        foreach (var line in lines)
        {
            EditedFields.Add(NewEditedField(null));
            EditedFields.Move(EditedFields.Count - 1, ++at);
            EditedFields[at].Take(line, typing: false);
        }
    }

    /// <summary>Moves one of the person's own fields up or down among them, which Save writes as the item's field order.</summary>
    private void MoveEditedField(EditedFieldRow row, int step)
    {
        var from = EditedFields.IndexOf(row);
        var to = from + step;

        if (from < 0 || to < 0 || to >= EditedFields.Count)
        {
            return;
        }

        EditedFields.Move(from, to);
        _editOrderChanged = true;
        EditedRowChanged();
        EditedFieldMoved?.Invoke(row);
    }

    /// <summary>Raised with a row the person moved, so the view keeps the keyboard on it.</summary>
    internal event Action<EditedFieldRow>? EditedFieldMoved;

    /// <summary>Raised once with the row whose type the person asked to change, so the view opens the type menu on it.</summary>
    internal event Action<EditedFieldRow>? EditedFieldAsksType;

    /// <summary>Raised with the row Save refused for its name, so the view gives the name the keyboard.</summary>
    internal event Action<EditedFieldRow>? EditedFieldRefused;

    private void AddEditedField()
    {
        var row = NewEditedField(null);
        EditedFields.Add(row);
        EditedFieldAdded?.Invoke(row);
    }

    private void RemoveEditedField(EditedFieldRow row)
    {
        CloseGeneratorFor(row.Value);
        EditedFields.Remove(row);
        if (Fields.FirstOrDefault(shown => shown.Editor == row) is { } field)
        {
            field.RemovedInEdit = true;
            field.Editor = null;
        }

        if (EmptyTemplateRows.FirstOrDefault(offered => offered.Editor == row) is { } empty)
        {
            empty.Editor = null;
        }

        EditedLeadFields.Remove(row);
        EditedTrailFields.Remove(row);

        if (row.OpenedName is { } name)
        {
            _editRemovedFields.Add(name);
        }

        row.Dispose();
        EditedRowChanged();
    }

    private void RemoveDraftTag(EntryTagChip chip)
    {
        _removedTags.Push((chip, DraftTags.ToList().IndexOf(chip)));
        DraftTags = [.. DraftTags.Where(other => !ReferenceEquals(other, chip))];
        TagChange = chip.RemovedSpoken;
        SaveLines = [];
    }

    private void RestoreDraftTag()
    {
        while (_removedTags.TryPop(out var removed))
        {
            // Typed again since, it is already here.
            if (HasDraftTag(removed.Chip.Tag))
            {
                continue;
            }

            var tags = DraftTags.ToList();
            tags.Insert(Math.Min(removed.Place, tags.Count), removed.Chip);
            DraftTags = tags;
            TagChange = removed.Chip.RestoredSpoken;
            SaveLines = [];
            return;
        }
    }

    private bool HasDraftTag(string tag) => DraftTags.Any(chip => string.Equals(chip.Tag, tag, StringComparison.Ordinal));

    private void ForgetRemovedTags()
    {
        _removedTags.Clear();
        TagChange = null;
    }

    private void DisposeEditedFields()
    {
        foreach (var row in AllEditedFields)
        {
            row.Dispose();
        }

        EditedFields.Clear();
        EditedLeadFields.Clear();
        EditedTrailFields.Clear();
        _editRemovedFields = [];
        _editOrderChanged = false;
    }

    /// <summary>Takes a notice back once it no longer holds, unless another has replaced it.</summary>
    internal Action<string>? Withdraw { get; set; }

    // What Save last refused the draft for, until that is put right.
    private string? _refusedDraft;

    private string? DraftProblem() => TitleProblem
        ?? AllEditedFields.Select(row => row.NameProblem).FirstOrDefault(problem => problem is not null)
        ?? AllEditedFields.Select(row => row.ValueProblem()).FirstOrDefault(problem => problem is not null);

    partial void OnDraftTitleChanged(string value)
    {
        TitlePaste.Forget();
        ForgetSolvedProblem();
    }

    partial void OnDraftUsernameChanged(string value) => UsernamePaste.Forget();

    partial void OnDraftUrlChanged(string value) => UrlPaste.Forget();

    // The notice goes once what it asks for is done.
    private void ForgetSolvedProblem()
    {
        if (_refusedDraft is { } refused && DraftProblem() != refused)
        {
            _refusedDraft = null;
            Withdraw?.Invoke(refused);
        }
    }

    private void DiscardEdit()
    {
        EndEdit();
        Report(null);
        FormClosed?.Invoke();
    }

    private void EndEdit()
    {
        ForgetSaveProblem();
        _changedLast.Clear();
        CloseEditedRows();
        IsEditing = false;
        Loosening = null;
        _usedInEdit = false;
        _passwordRecipe = null;
        TitlePaste.Forget();
        UsernamePaste.Forget();
        UrlPaste.Forget();
        NewPassword.EndEdit();
        NewNotes.EndEdit();
        DisposeEditedFields();
        _editOpenedWith = (string.Empty, string.Empty, string.Empty);
        DraftTitle = string.Empty;
        DraftUsername = string.Empty;
        DraftUrl = string.Empty;
        _usernames = new UsernameSuggestions(null);
        OnPropertyChanged(nameof(UsedUsernames));
        DraftTags = [];
        ForgetRemovedTags();
        DraftTag = string.Empty;
        SaveLines = [];
    }

    /// <summary>
    /// Writes the whole edit as one core change, so it is one revision in the item's history and one save, merged
    /// as any write is when another program saved the vault meanwhile; first it says what the edit reaches beyond the
    /// item, and Save again writes it.
    /// </summary>
    /// <remarks>
    /// Only what the person changed is written, so a merge since the form opened keeps the rest: an untouched
    /// password is carried across rather than read and written back, and a field's value only where one was typed.
    /// </remarks>
    private async Task SaveEditAsync()
    {
        if (DraftTag.Trim() is { Length: > 0 } tag && !AddDraftTag(tag))
        {
            return;
        }

        foreach (var row in AllEditedFields)
        {
            row.SettleTypeCommand.Execute(null);
        }

        ForgetSaveProblem();

        // An edit that changed nothing closes without a save.
        if (!ChangesOutsideFieldRows() && !AllEditedFields.Any(row => row.IsChanged))
        {
            DiscardEdit();
            return;
        }

        // The review says it under its lines, in the field's place.
        if (AllEditedFields.Any(row => row.Paste.Refuses()))
        {
            Report(null);
            return;
        }

        // A name is refused in its own row, which takes the keyboard.
        if (TitleProblem is null && AllEditedFields.FirstOrDefault(row => row.NameProblem is not null) is { } unnamed)
        {
            Report(null);

            foreach (var row in AllEditedFields)
            {
                row.NameIsDue();
            }

            EditedFieldRefused?.Invoke(unnamed);
            return;
        }

        if (DraftProblem() is { } refused)
        {
            Report(refused);
            _refusedDraft = refused;
            return;
        }

        if (RefusesWithdrawn(NewPassword) || AllEditedFields.Any(row => RefusesWithdrawn(row.Value)))
        {
            return;
        }

        // Bind approval to the row and the exact change shown, even if the edit changes while the question is open.
        var looser = AllEditedFields.Where(row => !row.IsNew && row.TypeChanged && !row.LooseningConfirmed)
            .Select(row => (Row: row, Name: row.Name.Trim(), row.Type, Looser: TypeLoosening.Of(_session, _uuid, row.OpenedName!, row.OpenedType, row.Type)))
            .Where(change => change.Looser is not null).ToList();

        if (looser.Count > 0)
        {
            AskLoosening([.. looser.Select(change => change.Looser! with { Field = change.Name })], () =>
            {
                if (_disposed || !SaveCommand.CanExecute(null) || looser.Any(change => !AllEditedFields.Contains(change.Row)))
                {
                    return;
                }

                foreach (var change in looser)
                {
                    change.Row.ConfirmLoosening(change.Name, change.Type);
                }

                SaveCommand.Execute(null);
            });
            return;
        }

        var edit = ComposeEdit();

        if (EditReaches(edit) is { Count: > 0 } lines && !lines.SequenceEqual(SaveLines, StringComparer.Ordinal))
        {
            SaveLines = lines;
            Report(null);
            return;
        }

        var others = OtherUserChanges();
        // Only a password the popover made, and nobody typed over, says which settings the item last used.
        var usedRecipe = NewPassword.IsGenerated ? _passwordRecipe : null;
        var name = Name;
        var path = _entryPath;
        var groupPath = GroupPath;
        var title = Title;

        var lifetime = _unlock;
        string? typesUnrecorded = null;
        ReplacedVersions? replaced = null;

        ItemEditResult Apply(Vault vault)
        {
            replaced = ReplacedVersions.Of(vault, [name, .. others.Select(other => other.Name)]);
            var result = vault.EditItem(name, edit);

            // The other users on the server follow in the same save, each its own revision.
            if (result.Outcome == ItemEditOutcome.Edited)
            {
                if (usedRecipe is { } recipe)
                {
                    vault.RememberGeneratorSettings(result.Name ?? name, recipe, keepRevision: false);
                }

                foreach (var (other, values) in others)
                {
                    WriteOtherUser(vault, other, values);
                }
            }

            return result;
        }

        CancelEditPastes();
        var about = EditIdentity;

        // Keep the draft still and the write queue occupied through the matching type confirmations.
        var write = await SavingAsync(_session.WritingAsync(() =>
        {
            if (lifetime is null)
            {
                return new WriteResult<ItemEditResult>(WriteOutcome.Locked);
            }

            var written = _session.WriteFor(lifetime, Apply, result => result.Outcome == ItemEditOutcome.Edited, lockApart: false, about);

            if (written.Outcome == WriteOutcome.Saved || written is { Outcome: WriteOutcome.NothingToSave, Value.Outcome: ItemEditOutcome.Unchanged })
            {
                List<(string Field, FieldType Type)> typed = [.. edit.Fields.Where(field => field.To is not null && field.Type is not null && !field.TypeGuessed).Select(field => (field.To!, field.Type!.Value))];
                typesUnrecorded = _session.ConfirmTypes(written.Value?.Name ?? name, typed, lifetime);
            }

            return written;
        })).ConfigureAwait(true);
        var problem = write.Outcome == WriteOutcome.NothingToSave
            ? write.Value?.Outcome switch
            {
                ItemEditOutcome.Unchanged => null,
                ItemEditOutcome.TitleRefused => EntriesViewModel.Refusal(write.Value.TitleRefusal!.Value, new EntryName(groupPath, edit.Title ?? title)),
                _ => $"'{path}' is no longer in this vault. Choose another item.",
            }
            : write.Problem("make your change again");

        var leftMeanwhile = _saveEnded is not null;
        _saveEnded?.Invoke(problem is null);

        // Said even when the pane closed meanwhile, since the edit was not saved; only the pane's refresh is skipped.
        if (problem is not null)
        {
            // A pane the person left while it saved is off the screen, so the line under its field alone would be missed.
            if (_disposed || !SaysUnderTheField(write, problem) || leftMeanwhile)
            {
                Report(problem);
            }

            if (!_disposed)
            {
                SaveLines = [];
            }

            return;
        }

        if (write.Outcome == WriteOutcome.Saved && _session.HasLost(replaced))
        {
            TellHistoryLost(1 + others.Count);
        }

        if (_disposed)
        {
            return;
        }

        var renamed = write.Value?.Name is { } after && after.Title != Title ? after : null;
        EndEdit();

        if (renamed is not null)
        {
            _title = renamed.Title;
            _entryPath = renamed.GroupPath.Length == 0 ? renamed.Title : $"{renamed.GroupPath}/{renamed.Title}";
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(DisplayTitle));
            OnPropertyChanged(nameof(IsUnnamed));
            OnPropertyChanged(nameof(IsMachineTitle));
            OnPropertyChanged(nameof(DisplayPath));
        }

        Reload();
        ReadTimes();

        // The edit it just made is a revision now, and a list read before it would name the wrong
        // one at every index.
        History.Refresh();
        Report(typesUnrecorded);

        // The list shows the title, the username and the URL too, so it reads them again, holding a renamed item where the person is.
        if (renamed is not null)
        {
            Renamed?.Invoke(Name);
        }
        else
        {
            _restored(Name);
        }
    }

    /// <summary>Raised with the item's new name once an edit gave it another title, which the list follows.</summary>
    internal event Action<EntryName>? Renamed;

    // Rows Save writes: a new one left empty is not saved.
    private IEnumerable<EditedFieldRow> SavedRows => AllEditedFields.Where(row => !row.IsNew || row.IsChanged);

    /// <summary>The field order Save writes: the rows' once the person moved one; the item's own with added fields after it, since an item that keeps no order would sort them by name; null when neither happened.</summary>
    private IReadOnlyList<string>? ComposeOrder()
    {
        if (_editOrderChanged)
        {
            return [.. SavedRows.Select(row => row.Name.Trim())];
        }

        if (!EditedFields.Any(row => row.IsNew && row.IsChanged))
        {
            return null;
        }

        // Fields the form doesn't offer, such as a one-time code, keep their place too.
        return
        [
            .. Fields.Select(field => field.Name).Except(_editRemovedFields, StringComparer.Ordinal).Select(name => AllEditedFields.FirstOrDefault(row => row.OpenedName == name)?.Name.Trim() ?? name),
            .. SavedRows.Where(row => row.IsNew).Select(row => row.Name.Trim()),
        ];
    }

    /// <summary>The core change the edit's inputs make: only what differs from what the form opened with.</summary>
    private ItemEdit ComposeEdit()
    {
        var opened = new HashSet<string>(_editOpenedTags, StringComparer.Ordinal);
        var drafted = DraftTags.Select(chip => chip.Tag).ToList();

        return new ItemEdit
        {
            Title = TitleChanged ? DraftTitle.Trim() : null,
            Username = DraftUsername != _editOpenedWith.Username ? DraftUsername : null,
            Url = DraftUrl != _editOpenedWith.Url ? DraftUrl : null,
            Notes = NotesChanged ? NewNotes.Compose() : null,
            Password = PasswordChanged ? NewPassword.Compose() : null,
            Fields = [.. _editRemovedFields.Select(name => new FieldEdit(name, null)), .. AllEditedFields.Select(row => row.ToEdit()).OfType<FieldEdit>()],
            Order = ComposeOrder(),
            AddedTags = [.. drafted.Where(tag => !opened.Contains(tag))],
            RemovedTags = [.. _editOpenedTags.Where(tag => !IsShownElsewhere(tag) && !drafted.Contains(tag, StringComparer.Ordinal))],
            Expires = ComposeExpiry(),
        };
    }

    /// <summary>What the edit reaches beyond the item, in sentences: each project tag change, and what each field's new name breaks.</summary>
    private List<string> EditReaches(ItemEdit edit)
    {
        using var read = _session.Read();

        if (read.Vault is not { } vault)
        {
            return [];
        }

        try
        {
            List<string> lines = [];

            foreach (var (tags, adding) in new[] { (edit.AddedTags, true), (edit.RemovedTags, false) })
            {
                foreach (var tag in tags)
                {
                    lines.AddRange(ProjectTagChange.Preview(vault, Name, [tag], adding)?.Describe() ?? []);
                }
            }

            foreach (var field in edit.Fields.Where(field => field.From is not null && field.To is not null && field.From != field.To))
            {
                lines.AddRange(Breaks(vault, field.From!, field.To!));
            }

            lines.AddRange(AllEditedFields.Where(row => row.LosesProtection).Select(row => $"{row.DisplayName} will no longer be protected."));

            return lines;
        }
        catch (VaultException e)
        {
            Report(e.Message);
            return [];
        }
    }
}
