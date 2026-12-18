using Keypaste.Core;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels;

/// <summary>The parts of an item that are edited in place, one at a time, as the key <see cref="EntryDetailViewModel.EditingPart"/> holds.</summary>
internal static class ItemParts
{
    internal const string Title = "title";
    internal const string Username = "username";
    internal const string Password = "password";
    internal const string Url = "url";
    internal const string Notes = "notes";
    internal const string Expires = "expires";
    internal const string Tags = "tags";

    /// <summary>A field the person adds with Add field.</summary>
    internal const string NewField = "field:";

    /// <summary>One of the item's own fields, by its name.</summary>
    internal static string Field(string name) => NewField + name;
}

/// <summary>
/// Editing one field in place: a click starts it, Return or clicking away keeps it, and Esc restores what the item holds, so the item never turns
/// into a form and nothing around the field moves.
/// </summary>
/// <remarks>
/// <para>
/// Each keep is one save. The desktop's vault takes one backup per unlock, so the saves of an editing stretch never push the five kept copies
/// out (<c>VaultBackups.Floor</c>); <see cref="KeepAsync"/> writes nothing at all when the field holds what it held.
/// </para>
/// <para>
/// A secret being edited holds its value in its <see cref="SecretField"/> alone, loaded from the vault when the edit starts and zeroed when it
/// ends, whether kept, restored or dropped by a lock; the view draws it through <c>SecretEditor</c>, which masks it whenever the window is not
/// in front, and nothing writes it anywhere until it is kept (SECURITY law 4).
/// </para>
/// </remarks>
internal sealed partial class EntryDetailViewModel
{
    // Whether the password's value was changed in the edit, decided when it is kept, since the value starts as the stored one.
    private bool _passwordEdited;

    /// <summary>Which part of the item is being edited in place, or null while the item only shows itself.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingTitle), nameof(IsEditingUsername), nameof(IsEditingPassword), nameof(IsEditingUrl), nameof(IsEditingNotes), nameof(IsEditingExpires), nameof(IsEditingTags), nameof(IsEditingPart), nameof(EditingName), nameof(ShowsNotesValue), nameof(ShowsAddNote), nameof(ShowsNotesRow), nameof(ShowsTagsRow), nameof(ShowsUsernameValue), nameof(ShowsAddUsername), nameof(ShowsPasswordValue), nameof(ShowsAddPassword), nameof(ShowsUrlValue), nameof(ShowsAddUrl))]
    internal partial string? EditingPart { get; private set; }

    /// <summary>The editor of the field being edited, one of the item's own or one Add field adds, or null for any other part.</summary>
    [ObservableProperty]
    internal partial EditedFieldRow? EditingRow { get; private set; }

    internal bool IsEditingPart => EditingPart is not null;

    /// <summary>The kind's icon, which the header's tile draws.</summary>
    internal string KindIcon => EntryKinds.Icon(Kind);

    /// <inheritdoc/>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPropertyChanged(e);

        if (e.PropertyName is nameof(Fields) or nameof(Kind) or nameof(Layout))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(EmptyTemplateRows)));
        }

        if (e.PropertyName is nameof(Tags) or nameof(HasChipTags) or nameof(HasRowTags))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsTagsRow)));
        }

        if (e.PropertyName is nameof(Notes))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsNotesValue)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsAddNote)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsNotesRow)));
        }

        if (e.PropertyName is nameof(Username) or nameof(PasswordLength) or nameof(Url) or nameof(Kind) or nameof(Layout))
        {
            foreach (var shown in new[] { nameof(ShowsUsernameRow), nameof(ShowsUsernameValue), nameof(ShowsAddUsername), nameof(ShowsPasswordValue), nameof(ShowsAddPassword), nameof(ShowsUrlValue), nameof(ShowsAddUrl) })
            {
                base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(shown));
            }

            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsPasswordRow)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsUrlRow)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(KindIcon)));
        }
    }

    /// <summary>Why the edit could not be kept, shown in one line under its row with the danger line, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditProblem))]
    internal partial string? EditProblem { get; private set; }

    internal bool HasEditProblem => EditProblem is not null;

    /// <summary>Why nothing here can be changed, said once across the item pane (DESIGN, Read-only), or null while the vault's file can be written.</summary>
    internal string? ReadOnlyReason => _session.VaultPath is { } path && File.Exists(path) && new FileInfo(path).IsReadOnly ? Resources.Strings.ReadOnlyTheVaultFileCantBeWritten : null;

    internal bool IsReadOnlyVault => ReadOnlyReason is not null;

    /// <summary>Whether the tags row shows: while the item has tags or they are being edited; the item menu's Add tag starts the first.</summary>
    internal bool ShowsTagsRow => HasRowTags || IsEditingTags;

    /// <summary>Whether the username row shows its value and its buttons: it holds one and is not being edited; an empty one offers nothing to copy.</summary>
    internal bool ShowsUsernameValue => HasUsername && !IsEditingUsername;

    /// <summary>Whether the empty username row says it takes one, quietly.</summary>
    internal bool ShowsAddUsername => !HasUsername && !IsEditingUsername;

    /// <summary>Whether the password row shows its dots and its buttons: it holds one and is not being edited.</summary>
    internal bool ShowsPasswordValue => HasPassword && !IsEditingPassword;

    /// <summary>Whether the empty password row says it takes one, quietly.</summary>
    internal bool ShowsAddPassword => !HasPassword && !IsEditingPassword;

    /// <summary>Whether the website row shows its address and its buttons: it holds one and is not being edited.</summary>
    internal bool ShowsUrlValue => HasUrl && !IsEditingUrl;

    /// <summary>Whether the empty website row says it takes one, quietly.</summary>
    internal bool ShowsAddUrl => !HasUrl && !IsEditingUrl;

    /// <summary>Whether the notes row shows its dots: it holds notes and is not being edited.</summary>
    internal bool ShowsNotesValue => ShowsNotes && !IsEditingNotes;

    /// <summary>Whether the empty notes row offers a note, quietly.</summary>
    internal bool ShowsAddNote => !ShowsNotes && !IsEditingNotes;

    /// <summary>Whether the Notes row shows: on every item but a project's variables, which hold none unless written elsewhere.</summary>
    internal bool ShowsNotesRow => IsLoose || ShowsNotes || IsEditingNotes;

    /// <summary>
    /// The item's kind's own fields it does not hold yet, each an empty row a click fills in place, such as a card's Number after its kind changed to
    /// a card; a value only a paste or New item writes is never offered.
    /// </summary>
    internal IReadOnlyList<EmptyTemplateRow> EmptyTemplateRows
    {
        get
        {
            var held = Fields.Select(row => row.Name).ToHashSet(StringComparer.Ordinal);
            var names = Layout.Lead.Concat(Layout.Trail).Where(preset => TemplateChoice.EditOffersEmpty(preset) && !held.Contains(preset.Name)).Select(preset => preset.Name).ToList();

            if (!names.SequenceEqual(_emptyTemplateRows.Select(row => row.Name), StringComparer.Ordinal))
            {
                _emptyTemplateRows = [.. names.Select(name => new EmptyTemplateRow(name))];
            }

            return _emptyTemplateRows;
        }
    }

    private IReadOnlyList<EmptyTemplateRow> _emptyTemplateRows = [];

    /// <summary>Whether the username row shows: it holds one, or the item's kind uses one, so a click can fill it in place.</summary>
    internal bool ShowsUsernameRow => HasUsername || Uses(NewItemField.Username);

    /// <summary>Whether the password row shows: it holds one, or the item's kind uses one.</summary>
    internal bool ShowsPasswordRow => HasPassword || Uses(NewItemField.Password);

    /// <summary>Whether the website row shows: it holds one, or the item's kind uses one.</summary>
    internal bool ShowsUrlRow => HasUrl || Uses(NewItemField.Url);

    internal bool IsEditingTitle => EditingPart == ItemParts.Title;

    internal bool IsEditingUsername => EditingPart == ItemParts.Username;

    internal bool IsEditingPassword => EditingPart == ItemParts.Password;

    internal bool IsEditingUrl => EditingPart == ItemParts.Url;

    internal bool IsEditingNotes => EditingPart == ItemParts.Notes;

    internal bool IsEditingExpires => EditingPart == ItemParts.Expires;

    internal bool IsEditingTags => EditingPart == ItemParts.Tags;

    /// <summary>Whether the field Add field added is being edited.</summary>
    internal bool IsAddingField => EditingRow is { IsNew: true, IsNamed: true };

    /// <summary>The part being edited as a person reads it, such as "Password" or a field's name; never a value.</summary>
    internal string? EditingName => EditingPart switch
    {
        null => null,
        ItemParts.Title => Resources.Strings.Title,
        ItemParts.Username => Resources.Strings.Username,
        ItemParts.Password => Resources.Strings.Password,
        ItemParts.Url => Resources.Strings.Website,
        ItemParts.Notes => Resources.Strings.Notes,
        ItemParts.Expires => Resources.Strings.Expires,
        ItemParts.Tags => Resources.Strings.Tags,
        _ => EditingRow?.DisplayName,
    };

    /// <summary>What one line says after the unlock about an edit a lock dropped, or null when nothing was being edited.</summary>
    internal string? EditDroppedByLock =>
        EditingName is { } part ? Resources.UseText.EditDiscardedAtLock(part, DisplayTitle) : null;

    /// <summary>Starts editing the part its parameter names, keeping first whatever else was being edited.</summary>
    internal AsyncRelayCommand<string> EditPartCommand => _editPart ??= new AsyncRelayCommand<string>(part => LeavingFieldFormAsync(() => EditPartAsync(part!)), part => part is not null && !IsSaving);

    private AsyncRelayCommand<string>? _editPart;

    /// <summary>Starts editing one of the item's own fields.</summary>
    internal AsyncRelayCommand<EntryFieldRow> EditFieldCommand => _editField ??= new AsyncRelayCommand<EntryFieldRow>(row => LeavingFieldFormAsync(() => EditPartAsync(ItemParts.Field(row!.Name))), row => row is { IsReadOnly: false } && !IsSaving);

    private AsyncRelayCommand<EntryFieldRow>? _editField;

    /// <summary>Return, or clicking away: keeps the edit, which saves it at once.</summary>
    internal AsyncRelayCommand KeepCommand => _keep ??= new AsyncRelayCommand(KeepAsync);

    private AsyncRelayCommand? _keep;

    /// <summary>Esc: ends the edit and shows what the item holds, writing nothing.</summary>
    internal RelayCommand RestoreCommand => _restore ??= new RelayCommand(Restore, () => IsEditingPart);

    private RelayCommand? _restore;

    /// <summary>Starts editing <paramref name="part"/>; another part being edited is kept first, and stays open if it could not be.</summary>
    /// <returns>Whether the part is being edited now.</returns>
    internal async Task<bool> EditPartAsync(string part)
    {
        ArgumentNullException.ThrowIfNull(part);

        if (ReadOnlyReason is { } why)
        {
            Report(why);
            return false;
        }

        if (EditingPart == part)
        {
            return true;
        }

        if (IsEditingPart && !await KeepAsync().ConfigureAwait(true))
        {
            return false;
        }

        if (_disposed || IsSaving || IsEditingPart)
        {
            return false;
        }

        BeginEdit();

        if (part.StartsWith(ItemParts.NewField, StringComparison.Ordinal))
        {
            var name = part[ItemParts.NewField.Length..];

            if (name.Length == 0)
            {
                AddEditedField();
                EditingRow = EditedFields[^1];
            }
            else if (AllEditedFields.FirstOrDefault(row => row.IsNew && row.IsTemplate && row.Preset!.Name == name) is { } empty
                && EmptyTemplateRows.FirstOrDefault(each => each.Name == name) is { } offered)
            {
                EditingRow = empty;
                offered.Editor = empty;
            }
            else if (AllEditedFields.FirstOrDefault(row => row.OpenedName == name) is { } row && Fields.FirstOrDefault(each => each.Name == name) is { } shown)
            {
                if (row.TakesSecret && ReadField(name) is { } stored)
                {
                    row.LoadStored(stored);
                }

                EditingRow = row;
                shown.Editor = row;
            }
            else
            {
                EndEdit();
                return false;
            }
        }
        else if (part == ItemParts.Password && Reveal() is { } password)
        {
            NewPassword.Load(password);
        }

        EditingPart = part;
        OnPropertyChanged(nameof(IsAddingField));
        RestoreCommand.NotifyCanExecuteChanged();
        return true;
    }

    /// <summary>Keeps the edit: writes what changed, at once, or nothing when nothing did.</summary>
    /// <returns>Whether the edit has ended.</returns>
    internal async Task<bool> KeepAsync()
    {
        // A click away and the click that starts another field's edit both keep; they share the one save.
        if (_keeping is { } pending)
        {
            return await pending.ConfigureAwait(true);
        }

        _keeping = KeepOnceAsync();

        try
        {
            return await _keeping.ConfigureAwait(true);
        }
        finally
        {
            _keeping = null;
        }
    }

    private Task<bool>? _keeping;

    private async Task<bool> KeepOnceAsync()
    {
        if (!IsEditingPart)
        {
            return true;
        }

        if (IsSaving)
        {
            return false;
        }

        if (IsEditingPassword)
        {
            _passwordEdited = Reveal() is not { } stored || !NewPassword.Holds(stored);
        }

        if (EditingRow is { ValueLoaded: true, OpenedName: { } name } row)
        {
            row.ValueEdited = ReadField(name) is not { } stored || !row.Value.Holds(stored);
        }

        // An added field left empty, or a part left as it was, ends without a save.
        if (!EditChanges() && !_passwordEdited && EditingRow is not { ValueEdited: true })
        {
            DiscardEdit();
            return true;
        }

        await SaveEditAsync().ConfigureAwait(true);
        return !IsEditing;
    }

    /// <summary>Keeps the edit, then does <paramref name="go"/> once it ended, so leaving the item or the screen keeps what was typed.</summary>
    internal async Task KeepThenAsync(Action go)
    {
        ArgumentNullException.ThrowIfNull(go);

        if (await KeepAsync().ConfigureAwait(true))
        {
            go();
        }
    }

    private void Restore()
    {
        if (IsEditingPart)
        {
            DiscardEdit();
        }
    }

    /// <summary>Ends the part's edit as <see cref="EndEdit"/> ends the drafts: its row shows its value again and its buffer is zeroed.</summary>
    private void EndPartEdit()
    {
        foreach (var row in Fields)
        {
            row.Editor = null;
        }

        foreach (var row in EmptyTemplateRows)
        {
            row.Editor = null;
        }

        _passwordEdited = false;
        EditProblem = null;
        EditingRow = null;
        EditingPart = null;
        OnPropertyChanged(nameof(IsAddingField));
        RestoreCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The Delete key on a field that is selected and not being edited: asks "Delete <i>field</i>?" first.</summary>
    internal void AskDeleteField(EntryFieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (!row.IsReadOnly && !IsEditingPart)
        {
            BeginRemoveField(row);
        }
    }

    /// <summary>The Delete key on a selected field: asks first, then deletes it with Undo.</summary>
    internal RelayCommand<EntryFieldRow> DeleteFieldCommand => _deleteField ??= new RelayCommand<EntryFieldRow>(row => AskDeleteField(row!), row => row is { IsReadOnly: false } && !IsEditingPart);

    private RelayCommand<EntryFieldRow>? _deleteField;

    /// <summary>How the screen offers Undo for a field this pane deleted: the notice's words, and the write that puts the item back as it was.</summary>
    internal Action<string, Func<Vault, bool>>? OfferUndo { get; init; }

    /// <summary>The write that undoes a field's deletion: the item's newest revision, the one the deletion kept, made current again.</summary>
    private static Func<Vault, bool> PutBackField(EntryName item) => vault =>
        vault.ReadHistory(item) is [var newest, ..] && vault.RestoreRevision(item, newest.Index);
}

/// <summary>One of the item's kind's own fields the item does not hold yet: an empty row that a click edits in place.</summary>
internal sealed partial class EmptyTemplateRow(string name) : ObservableObject
{
    /// <summary>The field's name, as its template names it.</summary>
    internal string Name { get; } = name;

    /// <summary>The key that edits it.</summary>
    internal string Part => ItemParts.Field(Name);

    /// <summary>Its editor while the person fills it in, or null while it shows empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEdited), nameof(IsShown))]
    internal partial EditedFieldRow? Editor { get; set; }

    internal bool IsEdited => Editor is not null;

    internal bool IsShown => Editor is null;
}
