using Keypaste.Core;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>One custom field while its item is in Edit: its name, its field type, a new value or none, and its place.</summary>
/// <remarks>
/// <para>
/// A hidden value opens in the zeroing buffer behind <see cref="Value"/>. A field already shown in the clear starts in
/// <see cref="Text"/>. Only a replacement that differs from the opening value is included in the edit.
/// </para>
/// <para>
/// Changing a field's type changes how it shows and whether it is protected, never its value unless one is typed: a hidden
/// field made plain keeps its value until a new one is typed, and is shown in the clear once saved.
/// </para>
/// </remarks>
internal sealed partial class EditedFieldRow : ObservableObject, ITypedField, IPastedField, IPicksFields, IDisposable
{
    private readonly bool _openedProtected;
    private readonly FieldType _openedType;
    private string? _openedText;
    private readonly bool _openedGuessed;
    private readonly bool _openedReadable;
    private readonly bool _confirmReads;
    private bool _typeChosen;
    private bool _opening = true;

    /// <summary>A row for a field the item has, or for a new one when <paramref name="field"/> is null.</summary>
    /// <param name="field">The field the item has, or null for one the edit adds.</param>
    /// <param name="clipboard">What its masked input pastes from.</param>
    /// <param name="changed">Called whenever the row changes.</param>
    /// <param name="remove">Removes the row.</param>
    /// <param name="generate">Opens the generator for its value.</param>
    /// <param name="move">Moves the row up (-1) or down (+1) among the person's own fields.</param>
    /// <param name="changeType">Opens the type menu on the row's chip.</param>
    /// <param name="secrets">What hides the edit's secrets together.</param>
    /// <param name="addPasted">Gives the pasted lines after the first a field each, after this one.</param>
    /// <param name="preset">The item's template's own field this row is, labelled by its name and drawn among the item's rows; null for one the person names.</param>
    /// <param name="text">The value of a field shown in the clear, which the row starts with; null for every other field.</param>
    /// <param name="kind">The item's kind, whose set may name the field plain.</param>
    internal EditedFieldRow(
        EntryField? field,
        ClipboardCountdown clipboard,
        Action changed,
        Action<EditedFieldRow> remove,
        Action<SecretField> generate,
        Action<EditedFieldRow, int> move,
        Action<EditedFieldRow> changeType,
        ShownSecrets secrets,
        Action<EditedFieldRow, IReadOnlyList<PastedLine>> addPasted,
        PresetField? preset = null,
        string? text = null,
        ItemKind kind = ItemKind.None)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentNullException.ThrowIfNull(generate);
        ArgumentNullException.ThrowIfNull(move);
        ArgumentNullException.ThrowIfNull(changeType);
        ArgumentNullException.ThrowIfNull(addPasted);

        NamePaste = new OneLinePaste(clipboard);
        OpenedName = field?.Name;
        Preset = preset;
        Name = field?.Name ?? preset?.Name ?? string.Empty;
        IsReadOnly = field?.IsReadOnly ?? false;
        var shownAs = field is not null ? FieldDisplay.ShownAs(field, kind)
            : preset is not null ? (preset.IsProtected ? FieldType.Secret : FieldType.Text)
            : FieldTypeGuesser.Guess(Name, string.Empty, isProtected: false);
        _openedType = shownAs == FieldType.Text && preset is { IsMultiline: true } ? FieldType.Note : shownAs;
        _openedReadable = _openedType == FieldType.Note && field is not null && !FieldDisplay.StartsHidden(field, kind);
        _confirmReads = _openedType == FieldType.Note && field is { IsTypeGuessed: true, IsMarkedHidden: false };
        _openedGuessed = field?.IsTypeGuessed ?? (preset is null);
        Type = _openedType;
        _openedProtected = field?.IsProtected ?? preset?.IsProtected ?? FieldWrite.ProtectsNew(_openedType);
        IsProtected = _openedProtected;
        _openedText = text ?? (field is null ? string.Empty : null);
        Text = text ?? string.Empty;
        Value = new SecretField(clipboard) { TakesLines = _openedType == FieldType.Note, TakesSecretLines = _openedType != FieldType.OneTimeCode };
        Paste = new FieldPaste(this, Value, clipboard, secrets, lines => addPasted(this, lines));
        Paste.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ShownNameProblem));
            OnPropertyChanged(nameof(HasNameProblem));
        };
        Value.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ShownNameProblem));
            OnPropertyChanged(nameof(HasNameProblem));
            OnPropertyChanged(nameof(StartsHiddenNote));
            OnPropertyChanged(nameof(SaysStartsHidden));
            OnPropertyChanged(nameof(IsTypeGuessed));
            OnPropertyChanged(nameof(IsChanged));
            changed();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(HasNameProblem) or nameof(SaveProblem))
            {
                OnPropertyChanged(nameof(Problem));
                OnPropertyChanged(nameof(HasProblem));
            }

            if (e.PropertyName is nameof(Name) or nameof(IsProtected) or nameof(Text) or nameof(Type))
            {
                OnPropertyChanged(nameof(IsChanged));
                changed();
            }
        };
        RemoveCommand = new RelayCommand(() => remove(this), () => !IsReadOnly);
        GenerateCommand = new RelayCommand(() => generate(Value), () => !IsReadOnly);
        ChangeTypeCommand = new RelayCommand(
            () =>
            {
                AsksType = true;
                changeType(this);
            },
            () => !IsReadOnly);
        MoveUpCommand = new RelayCommand(() => move(this, -1));
        MoveDownCommand = new RelayCommand(() => move(this, 1));
        _opening = false;
    }

    /// <summary>The type the field had when the edit opened, which a looser one chosen now is confirmed against, or against a stricter one held on this computer.</summary>
    internal FieldType OpenedType => _openedType;

    /// <summary>Only this row can use an approval for its current name and type.</summary>
    internal bool LooseningConfirmed { get; private set; }

    internal void ConfirmLoosening(string name, FieldType type) =>
        LooseningConfirmed = Name.Trim() == name && Type == type;

    /// <summary>The field's name as the item holds it, or null for a field the edit adds.</summary>
    internal string? OpenedName { get; }

    internal bool IsNew => OpenedName is null;

    /// <summary>The item's template's own field this row is, or null for one the person names.</summary>
    internal PresetField? Preset { get; }

    /// <summary>Whether it is one of the template's own rows, labelled by its name with no box to rename it.</summary>
    internal bool IsTemplate => Preset is not null;

    /// <summary>Whether its name is typed in its row: a field the person names, whose type and place the person chooses.</summary>
    internal bool IsNamed => Preset is null;

    /// <summary>The field's type: how it shows, and whether it is protected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTextBox), nameof(TakesSecret), nameof(TakesText), nameof(TakesLine), nameof(TakesLines), nameof(ReadsAtRest), nameof(HasLines), nameof(TakesDate), nameof(TakesCheckbox), nameof(CanGenerate), nameof(TypeChoice), nameof(ValuePlaceholder), nameof(TypeChooser), nameof(TypeName), nameof(TypeStartsHidden), nameof(IsTypeGuessed), nameof(StartsHiddenNote), nameof(SaysStartsHidden))]
    internal partial FieldType Type { get; set; }

    partial void OnTypeChanged(FieldType oldValue, FieldType newValue)
    {
        LooseningConfirmed = false;

        if (!_opening && IsNamed && !IsReadOnly)
        {
            IsProtected = FieldWrite.ProtectsNew(newValue);
        }

        if (!_opening)
        {
            Value.CancelPaste();
            Value.TakesLines = newValue == FieldType.Note;
            Value.TakesSecretLines = newValue != FieldType.OneTimeCode;
        }

        if (_opening || DrawsValue(oldValue) == DrawsValue(newValue))
        {
            return;
        }

        if (!IsNew)
        {
            // A replacement can move into the drawn editor. Never move an edited secret into a text control.
            if (DrawsValue(newValue))
            {
                if (_openedText is not null && !Value.ChangedSinceLoad)
                {
                    Value.Load(_openedText);
                }

                if (TextTyped)
                {
                    Value.Replace(Text);
                    Text = _openedText ?? string.Empty;
                }
            }

            return;
        }

        if (DrawsValue(newValue) && Text.Length > 0 && !Text.StartsWith('@', StringComparison.Ordinal))
        {
            Value.Replace(Text);
            Text = string.Empty;
        }
        else if (!DrawsValue(newValue) && Value.HasValue)
        {
            Text = Value.Compose();
            Value.Clear();
        }
    }

    // A new field's name and the value it holds, wherever that is typed, guess its type until the person chooses one.
    private void GuessType(bool typing = false)
    {
        if (!_opening && !_takingPaste && IsNew && IsNamed && !_typeChosen)
        {
            Type = FieldTypeChoice.Guess(Name, Value, Text, Type, typing, DrawsValue);
        }
    }

    /// <summary>Guesses the type from a value that is complete: one left or saved.</summary>
    internal RelayCommand SettleTypeCommand => _settleType ??= new RelayCommand(() =>
    {
        if (!Paste.IsOffered && !Text.StartsWith('@', StringComparison.Ordinal))
        {
            GuessType();
        }
    });

    private RelayCommand? _settleType;

    /// <summary>The type menu's choice, which sets <see cref="Type"/> as the person's own.</summary>
    internal FieldTypeChoice TypeChoice
    {
        get => FieldTypeChoice.Of(Type);
        set
        {
            if (value is not null && (value.Type != Type || !_typeChosen))
            {
                _typeChosen = true;
                Type = value.Type;
                OnPropertyChanged(nameof(IsTypeGuessed));
                OnPropertyChanged(nameof(ReadsAtRest));
                OnPropertyChanged(nameof(TypeChooser));
            }
        }
    }

    /// <summary>Whether Edit draws the value in the secret editor.</summary>
    internal bool TakesSecret => DrawsValue(Type);

    /// <summary>
    /// Whether a type's value is drawn by the secret editor in Edit rather than held in a text box: a masked type, and a Note, hidden or
    /// not, its lines drawn too; so no secret's value is a text control's text or reaches the accessibility layer.
    /// </summary>
    internal static bool DrawsValue(FieldType type) => FieldTypeChoice.Masks(type) || type == FieldType.Note;

    /// <summary>Whether its value is typed as text in a text box, on one line.</summary>
    internal bool TakesText => TakesLine;

    /// <summary>Whether its value is one line of text: text, a web address, an email address, or a value typed in the clear before it was typed hidden.</summary>
    internal bool TakesLine => Type is FieldType.Text or FieldType.Url or FieldType.Email or FieldType.Reference;

    /// <inheritdoc/>
    public FieldTypeMenu TypeChooser => new(Type, IsTypeGuessed, type => TypeChoice = FieldTypeChoice.Of(type), _ => IsNamed && !IsReadOnly);

    /// <inheritdoc/>
    public string TypeName => FieldTypeWords.Name(Type);

    /// <inheritdoc/>
    public bool TypeStartsHidden => FieldTypes.Of(Type).StartsHidden;

    /// <inheritdoc/>
    /// <remarks>A new field that holds no value yet shows the type it starts with, which nothing was guessed from.</remarks>
    public bool IsTypeGuessed => TypeIsGuess && !(IsNew && IsEmpty);

    private bool TypeIsGuess => IsNamed && !_typeChosen && _openedGuessed && (IsNew || Type == _openedType);

    private bool IsEmpty => !Value.HasValue && Text.Length == 0;

    /// <inheritdoc/>
    public string TypeSubject => DisplayName;

    /// <inheritdoc/>
    public bool OffersType => IsNamed && (IsNew || AsksType);

    // A field the item has shows its type only once its menu asked to change it.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersType))]
    private partial bool AsksType { get; set; }

    /// <summary>What the empty row the person is in says its type does with the value once saved, or null.</summary>
    internal string? StartsHiddenNote => HasKeyboard && IsNew && IsNamed && TypeStartsHidden && IsEmpty ? Resources.Strings.StartsHiddenOnceYouSave : null;

    internal bool SaysStartsHidden => StartsHiddenNote is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartsHiddenNote), nameof(SaysStartsHidden))]
    private partial bool HasKeyboard { get; set; }

    /// <summary>The keyboard reached the row.</summary>
    internal void Enter() => HasKeyboard = true;

    /// <summary>The keyboard went elsewhere, so a name still missing is said.</summary>
    internal void Leave()
    {
        HasKeyboard = false;
        NameIsDue();
    }

    /// <summary>Whether its value takes lines, as an Access or an Address does.</summary>
    internal bool TakesLines => Type == FieldType.Note;

    /// <summary>
    /// Whether it is a note the item's page shows with nothing pressed, so Edit never hides it either: one that did as the edit opened, or a new one
    /// the person or its kind's template made a Note. A guessed one hides until the person chooses Note, and a field of another type until it is saved as one.
    /// </summary>
    internal bool ReadsAtRest => TakesLines && (IsNew ? !TypeIsGuess : _openedReadable || (_typeChosen && _confirmReads));

    /// <summary>Whether its value wraps to its lines, so its name sits level with the first.</summary>
    internal bool HasLines => TakesText || TakesSecret;

    internal bool TakesDate => Type == FieldType.Date;

    internal bool TakesCheckbox => Type == FieldType.Checkbox;

    /// <summary>What its empty text box shows as an example, or null.</summary>
    internal string? Example => Preset?.Example is { Length: > 0 } example ? example : null;

    /// <summary>Whether Generate is offered: on a masked value keypaste may write.</summary>
    internal bool CanGenerate => TakesSecret && !IsReadOnly;

    /// <summary>Finds other items' fields for the picker typing <c>@</c> opens, by a query; null where no picker is offered.</summary>
    internal Func<string, IReadOnlyList<FieldPick>>? Picks { get; init; }

    /// <summary>The source a Reference points to, as "Item › Field", while the row is linked; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLinked), nameof(ShowsTextBox), nameof(IsPicking), nameof(PickOptions))]
    internal partial string? Linked { get; private set; }

    internal bool IsLinked => Linked is not null;

    /// <summary>Whether its value is typed in its text box: a value taking text, while it is not linked to another field.</summary>
    internal bool ShowsTextBox => TakesText && !IsLinked;

    /// <summary>What follows <c>@</c> in the value, which searches other items' fields; null while the value starts otherwise.</summary>
    private string? PickQuery => Picks is not null && IsNamed && !IsReadOnly && !IsLinked && Text.StartsWith('@', StringComparison.Ordinal) ? Text[1..].Trim() : null;

    /// <summary>Whether the picker of other items' fields is open.</summary>
    internal bool IsPicking => PickQuery is not null;

    /// <summary>The fields the picker offers for what was typed after <c>@</c>.</summary>
    public IReadOnlyList<FieldPick> PickOptions => PickQuery is { } query ? Picks!(query) : [];

    /// <summary>Links the field to the picked one: its value becomes a reference, and its type Reference.</summary>
    internal RelayCommand<FieldPick> ChoosePickCommand => _choosePick ??= new RelayCommand<FieldPick>(pick =>
    {
        _typeChosen = true;
        Text = FieldReferences.To(pick!.Item, pick.Field);
        Type = FieldType.Reference;
        Linked = pick.Shown;
        OnPropertyChanged(nameof(IsTypeGuessed));
    });

    System.Windows.Input.ICommand IPicksFields.ChoosePickCommand => ChoosePickCommand;

    private RelayCommand<FieldPick>? _choosePick;

    /// <summary>Ends the link, leaving an empty value to type in its place.</summary>
    internal RelayCommand UnlinkCommand => _unlink ??= new RelayCommand(() =>
    {
        Linked = null;
        _typeChosen = true;
        Type = FieldType.Text;
        Text = string.Empty;
    }, () => !IsReadOnly);

    private RelayCommand? _unlink;

    /// <summary>Shows a field that already holds a reference as its source, its value kept unless the person unlinks it.</summary>
    internal void ShowLinked(string shown) => Linked = shown;

    /// <summary>The name being typed; a new field's type follows it until the person chooses one, so a name like a secret's starts hidden.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownNameProblem), nameof(HasNameProblem), nameof(DisplayName), nameof(TypeSubject))]
    internal partial string Name { get; set; }

    partial void OnNameChanged(string value)
    {
        NamePaste.Forget();
        LooseningConfirmed = false;
        OnPropertyChanged(nameof(IsMachineName));

        GuessType();
    }

    // A new field's value that looks like a secret hides as it is typed. Any other type waits until the value is complete.
    partial void OnTextChanged(string value)
    {
        if (_opening || _takingPaste)
        {
            return;
        }

        Value.Say(string.Empty);

        if (!IsNew || !IsNamed)
        {
            return;
        }

        // The plain box can write its text once more after the value moved behind the mask.
        if (value.Length > 0 && TakesSecret && Value.HasValue)
        {
            Text = string.Empty;
            return;
        }

        if (!value.StartsWith('@', StringComparison.Ordinal))
        {
            GuessType(typing: true);
        }
    }

    /// <summary>What a paste into the field does, and its review while several lines wait.</summary>
    internal FieldPaste Paste { get; }

    /// <summary>What a paste into its name does.</summary>
    internal OneLinePaste NamePaste { get; }

    // Whether a pasted value is being put in place, so its name and value don't guess the type again.
    private bool _takingPaste;

    /// <inheritdoc/>
    public bool TakesEnvLines => IsNew && IsNamed && Name.Trim().Length == 0;

    /// <inheritdoc/>
    public bool FollowsValue => IsNew && IsNamed && !_typeChosen;

    /// <inheritdoc/>
    public FieldType Reads(string value) => FieldTypeGuesser.Guess(Name.Trim(), value, isProtected: false);

    void IPastedField.GuessType() => GuessType();

    /// <inheritdoc/>
    public void Hold(string value, FieldType type)
    {
        _takingPaste = true;
        Text = string.Empty;
        Value.Replace(value);
        Type = type;
        _takingPaste = false;
    }

    /// <inheritdoc/>
    public void Keep(FieldType type) => TypeChoice = FieldTypeChoice.Of(type);

    /// <inheritdoc/>
    public void Take(PastedLine line, bool typing)
    {
        ArgumentNullException.ThrowIfNull(line);

        var type = typing && !DrawsValue(line.Type) ? FieldType.Text : line.Type;
        _takingPaste = true;
        Value.Clear();
        Text = string.Empty;
        Name = line.Name;
        _typeChosen = !line.IsTypeGuessed;

        if (DrawsValue(type) || DrawsValue(Type))
        {
            // The value follows the type to its own editor, so the one shown next holds it as it takes the keyboard.
            Value.TakeFrom(line.Value);
            Type = type;
        }
        else
        {
            Type = type;
            Text = line.Value.Compose();
        }

        _takingPaste = false;
        OnPropertyChanged(nameof(IsTypeGuessed));
        OnPropertyChanged(nameof(ReadsAtRest));
        OnPropertyChanged(nameof(TypeChooser));
    }

    /// <summary>Whether the field is protected once saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LosesProtection), nameof(ProtectionNote))]
    internal partial bool IsProtected { get; set; }

    /// <summary>Whether Save would stop protecting a field the item protects, which its row and Save say first.</summary>
    internal bool LosesProtection => !IsNew && _openedProtected && !IsProtected;

    /// <summary>What the row announces while it loses protection, or null.</summary>
    internal string? ProtectionNote => LosesProtection ? Resources.Strings.FieldNoLongerProtected : null;

    /// <summary>The value of a field whose row takes text, a date or a checkbox; ignored on a masked row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownNameProblem), nameof(HasNameProblem), nameof(StartsHiddenNote), nameof(SaysStartsHidden), nameof(IsTypeGuessed), nameof(Date), nameof(IsChecked), nameof(IsPicking), nameof(PickOptions))]
    internal partial string Text { get; set; }

    /// <summary>The date a date field holds, or null; written as its text in <see cref="FieldTypes.DateFormat"/>.</summary>
    internal DateTime? Date
    {
        get => FieldTypes.TryReadDate(Text, out var date) ? date.ToDateTime(TimeOnly.MinValue) : null;
        set => Text = value is { } day ? DateOnly.FromDateTime(day).ToString(FieldTypes.DateFormat, System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
    }

    /// <summary>Whether a checkbox field is checked; written as its text.</summary>
    internal bool IsChecked
    {
        get => FieldTypes.IsChecked(Text);
        set => Text = FieldTypes.Checkbox(value);
    }

    /// <summary>Whether keypaste leaves the field to KeePassXC, so the row offers nothing that changes it.</summary>
    internal bool IsReadOnly { get; }

    /// <inheritdoc/>
    public bool IsWritable => !IsReadOnly;

    /// <summary>The editable value of a hidden field, including a replacement cleared to empty.</summary>
    internal SecretField Value { get; }

    /// <summary>Whether <paramref name="field"/> is this row's value, as the generator's target is named.</summary>
    internal bool Holds(SecretField? field) => ReferenceEquals(Value, field);

    /// <summary>What its empty editor says: what to do in a new field's, a template's example in a text box, and nothing in a hidden field's the item has.</summary>
    internal string? ValuePlaceholder =>
        IsNew && IsNamed ? Resources.Strings.PasteOrTypeTheValue
        : !TakesSecret && (IsNew || _openedText is not null) ? Example : null;

    /// <summary>Whether the name typed is a machine name, such as a variable's, which its box sets in the monospace as the row shows it.</summary>
    internal bool IsMachineName => EntryRow.IsMachineTitle(Name.Trim());

    /// <summary>The name as a screen reader and a menu say it.</summary>
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name.Trim().Length > 0 ? Name.Trim() : OpenedName ?? "new field").Text;

    /// <summary>Why the name typed cannot be used, or null; none for an added row left empty, which Save skips.</summary>
    internal string? NameProblem =>
        IsReadOnly || IsUntouched ? null
        : Name.Trim() is not { Length: > 0 } name ? "A field needs a name."
        : !FieldNameRules.IsWritable(name, out var error) ? string.Concat(char.ToUpperInvariant(error[0]).ToString(), error.AsSpan(1), ".")
        : null;

    /// <summary>
    /// <see cref="NameProblem"/> once it is the person's to fix, which it isn't while the lines of a paste wait to name the field, nor, for a name
    /// not typed yet, while the person is still in the row.
    /// </summary>
    internal string? ShownNameProblem => Paste.IsOffered || (!_nameDue && Name.Trim().Length == 0) ? null : NameProblem;

    private bool _nameDue;

    /// <summary>A name still missing is said from now on.</summary>
    internal void NameIsDue()
    {
        if (_nameDue || Paste.IsOffered)
        {
            return;
        }

        _nameDue = true;
        OnPropertyChanged(nameof(ShownNameProblem));
        OnPropertyChanged(nameof(HasNameProblem));
    }

    internal bool HasNameProblem => ShownNameProblem is not null;

    /// <summary>Why the last save of this field was refused, until the next one.</summary>
    [ObservableProperty]
    internal partial string? SaveProblem { get; set; }

    /// <summary>What stands under the row.</summary>
    internal string? Problem => ShownNameProblem ?? SaveProblem;

    internal bool HasProblem => Problem is not null;

    /// <summary>Reject an unseen replacement or a short-lived code supplied in place of a setup key.</summary>
    internal string? ValueProblem() =>
        HiddenReplacement ? $"Choose the previous type to keep the hidden edit to {DisplayName}, or enter a new value for this type."
        : Type == FieldType.OneTimeCode && Value.HasValue && TotpSetup.LooksLikeACode(Value.Compose()) ? TotpSetup.CodeRefusal : null;

    // A value the row did not open with counts as typed only once something is in it, so an unread value is kept.
    private bool TextTyped => _openedText is null ? Text.Length > 0 : Text != _openedText;

    private bool HiddenReplacement => !IsNew && !TakesSecret && !TextTyped && Value.ChangedSinceLoad;

    private bool WritesText => TextTyped && (!TakesSecret || !Value.ChangedSinceLoad);

    private bool HoldsValue => WritesText
        ? !Value.OpenedWith(Text)
        : Value.ChangedSinceLoad && (_openedText is null || !Value.Holds(_openedText));

    /// <summary>Whether Save gives the field the type drawn as the person's own: another one, or the one keypaste had guessed.</summary>
    internal bool TypeChanged => IsNamed && (Type != _openedType || (_typeChosen && _openedGuessed));

    // A template's row the item lacks is offered empty, and left so, Save skips it as it skips an added row left empty.
    private bool IsUntouched => IsNew && (IsTemplate || Name.Trim().Length == 0) && Name.Trim() == (Preset?.Name ?? string.Empty) && !HoldsValue;

    /// <summary>Whether saving would change the field, which marks its row.</summary>
    internal bool IsChanged => !IsUntouched && (IsNew || Name.Trim() != OpenedName || IsProtected != _openedProtected || HoldsValue || TypeChanged);

    /// <summary>Whether the row holds what a person typed, which leaving would lose.</summary>
    internal bool HoldsTyping => IsNew
        ? !IsUntouched && ((IsNamed && Name.Trim().Length > 0) || TextTyped || (Value.HasValue && !Value.IsGenerated))
        : IsChanged;

    /// <summary>Whether its text changed from the value it opened with.</summary>
    internal bool TextChanged => TakesText && TextTyped;

    internal RelayCommand RemoveCommand { get; }

    /// <summary>Generate, beside the value: the generator, whose Apply puts its value in this field.</summary>
    internal RelayCommand GenerateCommand { get; }

    /// <summary>Change type…, for a field the item has: shows its type chip and opens the type menu on it.</summary>
    internal RelayCommand ChangeTypeCommand { get; }

    internal RelayCommand MoveUpCommand { get; }

    internal RelayCommand MoveDownCommand { get; }

    /// <summary>What Save writes for this field, or null when it changes nothing.</summary>
    internal FieldEdit? ToEdit()
    {
        if (IsReadOnly || IsUntouched || !IsChanged)
        {
            return null;
        }

        var name = Name.Trim();
        var value = ComposeValue() ?? (IsNew ? string.Empty : null);
        var protect = IsNew || IsProtected != _openedProtected ? IsProtected : (bool?)null;

        return new FieldEdit(OpenedName, name, value, protect, IsNamed && (IsNew || TypeChanged) ? Type : null, TypeIsGuess);
    }

    private string? ComposeValue() => !HoldsValue || HiddenReplacement ? null : WritesText ? Text : Value.Compose();

    /// <inheritdoc/>
    public void Dispose()
    {
        // Clearing the text and the name isn't typing, so neither guesses a type again.
        _opening = true;
        Paste.Dispose();
        NamePaste.Dispose();
        Value.Dispose();
        _openedText = _openedText is null ? null : string.Empty;
        Text = string.Empty;
        Name = string.Empty;
        Linked = null;
    }
}
