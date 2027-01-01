using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// Edit: the header's Edit, ⌘E or Return opens every field of the item at once, each secret shown while the person changes it; Save writes
/// the whole edit once and Cancel or Esc restores every field, writing nothing.
/// </summary>
/// <remarks>
/// <para>
/// Each Save is one <c>EditItem</c>, so one revision and one save; the desktop's vault takes one backup per unlock, so a Save never pushes the
/// kept copies out (<c>VaultBackups.Floor</c>), and a Save of an edit that changed nothing writes nothing at all.
/// </para>
/// <para>
/// Each secret holds its value in its <see cref="SecretField"/> alone, loaded from the vault when Edit opens and zeroed when it closes, whether
/// saved, cancelled or dropped by a lock; the view draws it through <c>SecretEditor</c>, which masks it whenever the window is not in front, a
/// menu opens or the edit has sat untouched for <see cref="Mask.HideRevealedAfter"/>. Only Save changes the item.
/// </para>
/// </remarks>
internal sealed partial class EntryDetailViewModel
{
    /// <summary>The kind's icon, which the header's tile draws.</summary>
    internal string KindIcon => EntryKinds.Icon(IsVariable ? EntryKind.Project : Kind, !IsVariable && ItemCertificate is not null);

    /// <inheritdoc/>
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPropertyChanged(e);

        if (IsEditing && e.PropertyName is (nameof(DraftTitle) or nameof(DraftUsername) or nameof(PasswordChanged) or nameof(DraftUrl) or nameof(NotesChanged) or nameof(DraftExpires) or nameof(DraftTags)))
        {
            ChangedLast(e.PropertyName);
        }

        if (e.PropertyName is nameof(Fields) or nameof(Kind) or nameof(Layout))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(EmptyTemplateRows)));
        }

        if (e.PropertyName is nameof(ListedFields) || (e.PropertyName is nameof(IsEditing) && !IsEditing))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(CustomRows)));
        }

        if (e.PropertyName is nameof(IsEditing) or nameof(Tags) or nameof(HasRowTags))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsTagsRow)));
        }

        if (e.PropertyName is nameof(IsEditing) or nameof(Notes))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsNotesRow)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsAddNote)));
        }

        if (e.PropertyName is nameof(IsEditing) or nameof(Username) or nameof(PasswordLength) or nameof(Url) or nameof(Kind) or nameof(Layout))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsUsernameRow)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsPasswordRow)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsUrlRow)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(KindIcon)));
        }

        if (e.PropertyName is nameof(IsEditing) or nameof(Username) or nameof(UsernameLabel) or nameof(UsernameHasAgentMark))
        {
            _usernameField?.Refresh();
        }

        if (e.PropertyName is nameof(IsEditing) or nameof(PasswordLength) or nameof(PasswordHasAgentMark))
        {
            _passwordField?.Refresh();
        }

        if (e.PropertyName is nameof(IsEditing) or nameof(Url) or nameof(UrlHasAgentMark))
        {
            _urlField?.Refresh();
        }

        if (e.PropertyName is nameof(IsEditing) or nameof(Notes) or nameof(NotesStartHidden) or nameof(NotesHasAgentMark))
        {
            _notesField?.Refresh();
        }

        if (e.PropertyName is nameof(Totp) or nameof(TotpProblem))
        {
            _codeField?.Refresh();
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowsCodeRow)));
        }
    }

    /// <summary>Why nothing here can be changed, said once across the item pane, or null while the vault's file can be written.</summary>
    internal string? ReadOnlyReason => Changes.ReadOnlyNote;

    internal bool IsReadOnlyVault => !CanChange;

    /// <summary>Whether the note across the pane says the vault is read-only, unless a refused save says so under its field.</summary>
    internal bool ShowsReadOnlyNote => IsReadOnlyVault && !HasSaveProblem;

    /// <summary>Why the last save was refused, where the title, the expiry or the tags are what it changed.</summary>
    [ObservableProperty]
    internal partial string? TitleSaveProblem { get; private set; }

    [ObservableProperty]
    internal partial string? ExpiresSaveProblem { get; private set; }

    [ObservableProperty]
    internal partial string? TagsSaveProblem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsReadOnlyNote))]
    internal partial bool HasSaveProblem { get; private set; }

    // What the edit changed, the last changed last: a row of the person's own, or the property an item's own field is typed into.
    private readonly List<object> _changedLast = [];

    private void ChangedLast(object field)
    {
        _changedLast.Remove(field);
        _changedLast.Add(field);
    }

    /// <summary>Each field the edit changed, in the order drawn, with how its line is said.</summary>
    private IEnumerable<(object Field, Action<string?> Say)> ChangedFields()
    {
        if (DraftTitle != _editOpenedWith.Title)
        {
            yield return (nameof(DraftTitle), said => TitleSaveProblem = said);
        }

        foreach (var row in ChangedRows(EditedLeadFields))
        {
            yield return row;
        }

        if (DraftUsername != _editOpenedWith.Username)
        {
            yield return (nameof(DraftUsername), said => UsernameField.SaveProblem = said);
        }

        if (PasswordChanged)
        {
            yield return (nameof(PasswordChanged), said => PasswordField.SaveProblem = said);
        }

        foreach (var row in ChangedRows(EditedTrailFields))
        {
            yield return row;
        }

        if (DraftUrl != _editOpenedWith.Url)
        {
            yield return (nameof(DraftUrl), said => UrlField.SaveProblem = said);
        }

        if (NotesChanged)
        {
            yield return (nameof(NotesChanged), said => NotesField.SaveProblem = said);
        }

        if (ComposeExpiry() is not null)
        {
            yield return (nameof(DraftExpires), said => ExpiresSaveProblem = said);
        }

        if (TagsChanged)
        {
            yield return (nameof(DraftTags), said => TagsSaveProblem = said);
        }

        foreach (var row in ChangedRows(EditedFields))
        {
            yield return row;
        }

        static IEnumerable<(object, Action<string?>)> ChangedRows(IEnumerable<EditedFieldRow> rows) =>
            rows.Where(row => row.IsChanged).Select(row => ((object)row, (Action<string?>)(said => row.SaveProblem = said)));
    }

    private Action<string?>? _saidSaveProblem;

    /// <summary>
    /// Says why a save was refused under the field it changed: the one changed last. False for an edit that
    /// only removed or moved fields, which has no row to say it under, and for a refusal no field can put right.
    /// </summary>
    private bool SaysUnderTheField<T>(WriteResult<T> write, string problem)
    {
        if (write.Outcome is not (WriteOutcome.Failed or WriteOutcome.ChangedOnDisk))
        {
            return false;
        }

        var changed = ChangedFields().ToList();

        if (changed.Count == 0)
        {
            return false;
        }

        var (_, say) = changed.MaxBy(field => _changedLast.IndexOf(field.Field));
        var said = write switch
        {
            { Outcome: WriteOutcome.ChangedOnDisk, Merged: false } when _session.ConflictedCopies.Found.Count > 0 && _session.VaultPath is { } path =>
                Resources.UseText.NotSavedReviewCopy(EntryNameSanitizer.Sanitize(Path.GetFileName(path)).Text),
            _ => problem,
        };

        _saidSaveProblem = say;
        say(said);
        HasSaveProblem = true;
        return true;
    }

    private void ForgetSaveProblem()
    {
        _saidSaveProblem?.Invoke(null);
        _saidSaveProblem = null;
        HasSaveProblem = false;
    }

    /// <summary>Whether the item's vault can be changed, and the commands here that change it.</summary>
    internal VaultChanges Changes => _session.Changes;

    private bool CanChange => Changes.Allowed;

    private void OnCanChange(object? sender, EventArgs e) => _post(() =>
    {
        if (_disposed)
        {
            return;
        }

        if (CanChange)
        {
            ForgetSaveProblem();
        }

        OnPropertyChanged(nameof(ReadOnlyReason));
        OnPropertyChanged(nameof(ShowsReadOnlyNote));
        OnPropertyChanged(nameof(IsReadOnlyVault));
        OnPropertyChanged(nameof(ChoosesBrowserFill));
    });

    /// <summary>Whether the tags row shows: while the item has tags, or once Add tag opened Edit for the first.</summary>
    internal bool ShowsTagsRow => HasRowTags || (IsEditing && _asksTags);

    // The empty rows an open edit shows because they were asked for.
    private bool _asksTags;
    private bool _asksNotes;

    /// <summary>Add a note: in Edit the empty notes row at once, otherwise as a click on an empty value, which asks before Edit opens.</summary>
    internal RelayCommand AddNoteCommand => _addNote ??= Changes.Command(
        () =>
        {
            if (IsEditing)
            {
                AskNotes();
            }
            else if (NotesField.RowCommand is { } ask && ask.CanExecute(null))
            {
                ask.Execute(null);
            }
        });

    private RelayCommand? _addNote;

    /// <summary>Raised when an edit already open shows a row it was asked for, which <see cref="EditStartsAt"/> names, so the view gives it the keyboard.</summary>
    internal event Action? EditRowAsked;

    private void AskNotes()
    {
        if (IsSaving)
        {
            return;
        }

        ShowAskedRow(NewItemField.Notes);
        OnPropertyChanged(nameof(ShowsNotesRow));
        OnPropertyChanged(nameof(ShowsAddNote));
        EditRowAsked?.Invoke();
    }

    private void ShowAskedRow(NewItemField? row)
    {
        EditStartsAt = row;
        _asksTags |= row == NewItemField.Tags;
        _asksNotes |= row == NewItemField.Notes;
    }

    private BuiltInField? _usernameField;
    private BuiltInField? _passwordField;
    private BuiltInField? _urlField;
    private BuiltInField? _notesField;
    private BuiltInField? _codeField;

    internal BuiltInField UsernameField => _usernameField ??= new(this, NewItemField.Username);
    internal BuiltInField PasswordField => _passwordField ??= new(this, NewItemField.Password);
    internal BuiltInField UrlField => _urlField ??= new(this, NewItemField.Url);
    internal BuiltInField NotesField => _notesField ??= new(this, NewItemField.Notes);
    internal BuiltInField CodeField => _codeField ??= new(this, NewItemField.OneTimeCode);

    internal bool ShowsCodeRow => ShowsTotp || ShowsTotpProblem;

    /// <summary>A Note has a body even while empty, unless it is only a certificate's item. On other items, offer to add the first note alongside Add field.</summary>
    internal bool ShowsNotesRow => (Kind == EntryKind.Note && ItemCertificate is null) || ShowsNotes || (IsEditing && _asksNotes);

    internal bool ShowsAddNote => !ShowsNotesRow;

    /// <summary>
    /// The item's kind's own fields it does not hold yet, each an empty row Edit fills, such as a card's Number after its kind changed to a card;
    /// a value only a paste or New item writes is never offered.
    /// </summary>
    internal IReadOnlyList<EmptyTemplateRow> EmptyTemplateRows
    {
        get
        {
            // Save reserves a name in every casing for new fields. Existing fields keep their exact names.
            var held = Fields.Select(row => row.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var names = Layout.Lead.Concat(Layout.Trail).Where(preset => TemplateChoice.EditOffersEmpty(preset) && !held.Contains(preset.Name) && !(IsDatabase && IsConnectionField(preset.Name))).Select(preset => preset.Name).ToList();

            if (!names.SequenceEqual(_emptyTemplateRows.Select(row => row.Name), StringComparer.Ordinal))
            {
                _emptyTemplateRows = [.. names.Select(name => new EmptyTemplateRow(name, this))];
            }

            return _emptyTemplateRows;
        }
    }

    private IReadOnlyList<EmptyTemplateRow> _emptyTemplateRows = [];

    /// <summary>Whether the username row shows: it holds one, or the item's kind uses one, so Edit can fill it.</summary>
    internal bool ShowsUsernameRow => ShowsRows && (HasUsername || AsksFor(NewItemField.Username));

    /// <summary>Whether the password row shows: it holds one, or the item's kind uses one.</summary>
    internal bool ShowsPasswordRow => ShowsRows && (HasPassword || Uses(NewItemField.Password));

    /// <summary>Whether the website row shows: it holds one, or the item's kind uses one.</summary>
    internal bool ShowsUrlRow => HasUrl || AsksFor(NewItemField.Url);

    // At rest an item of no kind, such as a password on its own, shows only what it holds; Edit offers it every standard field.
    private bool AsksFor(NewItemField field) => Uses(field) && (IsEditing || Layout.Template != ItemTemplate.Blank);

    /// <inheritdoc/>
    public AppVaultSession SavesIn => _session;

    /// <inheritdoc/>
    public string? UnsavedChanges => EditDraft();

    /// <inheritdoc/>
    public bool HoldsUnsaved => UnsavedDraft is not null || (IsEditing && !(IsSaving && SaveCommand.IsRunning) && AllEditedFields.Any(row => row.IsNew && row.Value.HasValue));

    /// <inheritdoc/>
    public string? ChangesBeingSaved => IsWriting ? _editName : null;

    private const string _editName = "your changes to this item";

    /// <inheritdoc/>
    public bool IsWriting => IsEditing && IsSaving && SaveCommand.IsRunning && !_written.Task.IsCompleted;

    /// <inheritdoc/>
    public Task WriteEnded => _written.Task.IsCompletedSuccessfully ? Task.CompletedTask : SaveCommand.ExecutionTask is { IsCompleted: false } saving ? Task.WhenAny(saving, _written.Task) : Task.CompletedTask;

    // Ends as the change is in the file, while the pane still waits for what the list reads of it.
    private TaskCompletionSource _written = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc/>
    public bool IsLockedOut => _unlock is not { IsLive: true };

    /// <inheritdoc/>
    public DroppedEdit? DraftIfClosed => !IsWriting && EditDraft() is not null ? EditIdentity : null;

    // Set while the edit waits off the screen for its save.
    private Action<bool>? _saveEnded;

    /// <inheritdoc/>
    public void WaitOffScreen(Action<string, ToastTone> say, Action<bool> saveEnded)
    {
        CloseGenerator();
        _saveEnded = saveEnded;
        Report = message =>
        {
            if (message is not null)
            {
                say(message, ToastTone.Warning);
            }
        };
    }

    /// <summary>Follows the pane to the screen that shows it now, whose clipboard and notices it uses from then on.</summary>
    internal void MoveTo(ClipboardCountdown clipboard, Action<string?> report, Action<EntryName> restored)
    {
        CloseGenerator();
        _clipboard = clipboard;
        _restored = restored;
        Report = report;
        _saveEnded = null;
        ReadGeneratedPasswords();
    }

    private DroppedEdit? EditIdentity => _vaultKey is not null && _uuid is not null
        ? new DroppedEdit(DisplayTitle, _uuid, _vaultKey)
        : null;

    /// <summary>Edit, ⌘E or Return in the item pane: opens every field of the item at once.</summary>
    internal RelayCommand<NewItemField?> EditCommand => _edit ??= Changes.Command<NewItemField?>(
        target => LeavingFieldForm(() => OpenEdit(target)), _ => !IsEditing && !IsSaving);

    private RelayCommand<NewItemField?>? _edit;

    /// <summary>A click can ask to edit one empty value. Only confirming the prompt opens the item and shows its secrets.</summary>
    internal event Action<object>? EmptyFieldClicked;

    internal RelayCommand OfferEditFor(object row) =>
        Changes.Command(() => EmptyFieldClicked?.Invoke(row), () => CanFill(row));

    /// <summary>Check the same field again after any other draft has been dealt with, before handing it the keyboard.</summary>
    internal void FillEmptyField(object row, EmptyEditText prompt, Func<bool> returnToRow) => LeavingFieldForm(() =>
    {
        if (CanFill(row) && returnToRow())
        {
            if (!prompt.RevealsValues && EditRevealsValues())
            {
                EmptyFieldClicked?.Invoke(row);
                return;
            }

            OpenEdit(row is BuiltInField { Part: NewItemField.Notes } ? NewItemField.Notes : null);
        }
    });

    internal EmptyEditText DescribeEmptyEdit(object field) => new(field switch
    {
        BuiltInField { Part: NewItemField.Notes } => Resources.Strings.AddANoteQuestion,
        ItemField item => Resources.UseText.EditFieldQuestion(item.DisplayName),
        EmptyTemplateRow template => Resources.UseText.EditFieldQuestion(template.Name),
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    }, EditRevealsValues());

    /// <summary>Only check the empty flags. The prompt must not load a hidden value.</summary>
    private bool EditRevealsValues()
    {
        if (ShowsNotes && NotesStartHidden)
        {
            return true;
        }

        using var read = _session.Read();
        try
        {
            return read.Vault is not { } vault || !vault.IsFieldEmpty(Name, "Password")
                || Fields.Any(row => row.IsWritable && !row.ShowsText && EditedFieldRow.DrawsValue(row.Type)
                    && !vault.IsFieldEmpty(Name, row.Name));
        }
        catch (VaultException)
        {
            return true;
        }
    }

    private bool CanFill(object row)
    {
        if (_disposed || _unlock is not { IsLive: true } || IsEditing || IsSaving || History.IsOpen || IsReadOnlyVault)
        {
            return false;
        }

        using var read = _session.Read();
        if (read.Vault is not { } vault || !ReferenceEquals(_session.Lifetime, _unlock))
        {
            return false;
        }

        try
        {
            return row switch
            {
                ItemField { FieldToCheck: { } name } field when field.Owner == this
                    && (field is not EntryFieldRow custom || Fields.Contains(custom)) => vault.IsFieldEmpty(Name, name),
                // A missing value is expected only for a row explicitly offered by the current template.
                EmptyTemplateRow template when EmptyTemplateRows.Contains(template) =>
                    vault.Fields(Name) is { } held && !held.Any(field => string.Equals(field.Name, template.Name, StringComparison.OrdinalIgnoreCase)),
                _ => false,
            };
        }
        catch (VaultException)
        {
            return false;
        }
    }

    /// <summary>The field a menu opened Edit for, or null to start in the row that had the keyboard.</summary>
    internal NewItemField? EditStartsAt { get; private set; }

    /// <summary>Cancel or Esc: closes the edit and shows what the item holds, writing nothing.</summary>
    internal RelayCommand CancelCommand => _cancel ??= new RelayCommand(DiscardEdit, () => IsEditing && !IsSaving);

    private RelayCommand? _cancel;

    /// <summary>Opens every field of the item for editing, each secret loaded from the vault so the person changes it rather than typing it again.</summary>
    /// <returns>Whether the item is in Edit now.</returns>
    internal bool OpenEdit(NewItemField? field = null)
    {
        // Asked again before anything is typed, since the last look may be a few seconds old.
        Changes.Look();

        if (ReadOnlyReason is { } why)
        {
            Report(why);
            return false;
        }

        if (IsEditing)
        {
            return true;
        }

        if (_disposed || IsSaving)
        {
            return false;
        }

        _asksTags = false;
        _asksNotes = false;
        ShowAskedRow(field);
        BeginEdit();

        // Loaded even when empty, so Save knows from the editor alone whether it was changed.
        NewPassword.Load(Reveal() ?? string.Empty);
        OpenDatabaseEdit();

        foreach (var shown in Fields.Where(row => !row.IsReadOnly))
        {
            if (AllEditedFields.FirstOrDefault(row => row.OpenedName == shown.Name) is not { } row)
            {
                continue;
            }

            if (row.TakesSecret && ReadField(shown.Name) is { } stored)
            {
                row.Value.Load(stored);
            }

            shown.Editor = row;
        }

        foreach (var offered in EmptyTemplateRows)
        {
            offered.Editor = AllEditedFields.FirstOrDefault(row => row.IsNew && row.IsTemplate && row.Preset!.Name == offered.Name);
        }

        EditSecrets.Start();
        return true;
    }

    /// <summary>
    /// Whether every secret of the open edit is masked: the window lost focus, minimized or hid, a menu opened, or the edit sat untouched for
    /// <see cref="Mask.HideRevealedAfter"/>. The edit stays open and unsaved.
    /// </summary>
    internal bool IsEditMasked => EditSecrets.IsMasked;

    /// <summary>Hides and shows the open edit's secrets together, those of a paste it reviews too.</summary>
    internal ShownSecrets EditSecrets => _editSecrets ??= WatchedSecrets();

    private ShownSecrets? _editSecrets;

    private ShownSecrets WatchedSecrets()
    {
        var secrets = new ShownSecrets(Clock, _post, CancelEditPastes);
        secrets.PropertyChanged += (_, _) => OnPropertyChanged(nameof(IsEditMasked));
        return secrets;
    }

    // An edit can change a field's type. A looser choice must not give Copy to a protected setup value.
    private ItemField? EditedPassword(SecretField? value)
    {
        if (_disposed || !IsEditing || IsSaving || IsEditMasked || _unlock is not { IsLive: true }
            || !ReferenceEquals(_session.Lifetime, _unlock) || value is not { HasValue: true })
        {
            return null;
        }

        if (ReferenceEquals(value, NewPassword))
        {
            return HasPassword ? PasswordField : null;
        }

        return Fields.FirstOrDefault(row => row is { Type: FieldType.Secret, Copies: true, Editor: { Type: FieldType.Secret } editor }
            && editor.Holds(value));
    }

    private bool CanCopyEditedPassword(SecretField? value) => EditedPassword(value) is not null;

    [RelayCommand(CanExecute = nameof(CanCopyEditedPassword))]
    private async Task CopyEditedPasswordAsync(SecretField? value)
    {
        if (value is null || EditedPassword(value) is not { } field)
        {
            return;
        }

        var name = field is EntryFieldRow custom ? custom.Name : "Password";
        if (Filled(vault => vault.FillDraftPlaceholders(Name, name, value.Compose()), field.DisplayName, "copied") is { } password)
        {
            await CopyCountedAsync(() => _clipboard.CopyAsync(password, field.DisplayName, field.CopySource)).ConfigureAwait(true);
        }
    }

    /// <summary>What times Hide a revealed value after.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    private void CancelEditPastes()
    {
        NewPassword.CancelPaste();
        NewNotes.CancelPaste();

        foreach (var row in AllEditedFields)
        {
            row.Value.CancelPaste();
        }
    }

    /// <summary>Ends the edit's rows as <see cref="EndEdit"/> ends the drafts: each row shows its value again.</summary>
    private void CloseEditedRows()
    {
        foreach (var row in Fields)
        {
            row.Editor = null;
            row.RemovedInEdit = false;
        }

        foreach (var row in EmptyTemplateRows)
        {
            row.Editor = null;
        }

        EditSecrets.Stop();
    }

    /// <summary>The Delete key on a selected field outside Edit: asks "Delete <i>field</i>?" first.</summary>
    internal void AskDeleteField(ItemField row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (!IsEditing)
        {
            row.RemoveCommand?.Press();
        }
    }

    /// <summary>The Delete key on a selected field: asks first, then deletes it with Undo.</summary>
    internal RelayCommand<ItemField> DeleteFieldCommand => _deleteField ??= Changes.Command<ItemField>(row => AskDeleteField(row!), row => row?.RemoveCommand?.CanExecute(null) == true && !IsEditing);

    private RelayCommand<ItemField>? _deleteField;

    /// <summary>How the screen offers Undo for a field this pane deleted or replaced: the notice's words, the field's name in them, the write that puts the field back as it was, or null when nothing can, and whether it was deleted.</summary>
    internal Action<string, string, Func<Vault, bool>?, bool>? OfferUndo { get; set; }

    /// <summary>Whether the undo offered with these words still is, with its notice up.</summary>
    internal Func<string, bool>? OffersUndo { get; set; }

    /// <summary>Makes a change to one field inside a write, and gives the write that undoes it, or null when the item's history doesn't keep the field as it was.</summary>
    private static bool ChangeField(Vault vault, EntryName item, string field, bool kept, Func<bool> change, out Func<Vault, bool>? undo)
    {
        var found = kept ? vault.ReadFieldState(item, field) : null;
        var changed = change();
        undo = changed && found is not null && vault.ReadFieldState(item, field) is { } left ? open => open.PutBackField(item, found, left) : null;
        return changed;
    }
}
