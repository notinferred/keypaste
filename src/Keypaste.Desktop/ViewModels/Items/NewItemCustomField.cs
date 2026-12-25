using System.Globalization;
using Keypaste.Core;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// A field the person named, added with Add field, with its field type, or a template's own; a hidden one's value is masked and read
/// once, at Save. A named field's type is guessed from its name and its value until the person chooses one, so a secret starts hidden, and a
/// guess never uncovers a value typed masked.
/// </summary>
internal sealed partial class NewItemCustomField : ObservableObject, ITypedField, IPastedField, IDisposable
{
    private readonly Action<NewItemCustomField> _remove;

    private readonly string _presetName;

    private readonly bool _presetProtected;

    private readonly string _presetExample = string.Empty;

    private bool _typeChosen;

    // Whether a value is moving to its type's input, which is no typing of its own.
    private bool _moving;

    internal NewItemCustomField(bool isProtected, Action<NewItemCustomField> remove, ClipboardCountdown clipboard, ShownSecrets secrets, Action<NewItemCustomField, IReadOnlyList<PastedLine>> addPasted, string presetName = "")
    {
        _presetProtected = isProtected;
        _remove = remove;
        _presetName = presetName;
        Type = isProtected ? FieldType.Secret : FieldTypeGuesser.Guess(presetName, string.Empty, isProtected: false);
        _typeChosen = isProtected;
        Secret = new SecretField(clipboard);
        NamePaste = new OneLinePaste(clipboard);
        Paste = new FieldPaste(this, Secret, clipboard, secrets, lines => addPasted(this, lines));
        TakeLinesOf(Type);
        Name = presetName;
        Revealed = new SecretFieldReveal(Secret);
        RemoveCommand = new RelayCommand(() => _remove(this));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Value))
            {
                ValueChanged?.Invoke();
            }
        };
        Secret.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SecretField.MaskedLength))
            {
                ValueChanged?.Invoke();
            }
        };
    }

    /// <summary>A row for a template's own field, where its template draws it.</summary>
    internal NewItemCustomField(PresetField preset, bool trails, Action<NewItemCustomField> remove, ClipboardCountdown clipboard, ShownSecrets secrets, Action<NewItemCustomField, IReadOnlyList<PastedLine>> addPasted)
        : this(preset.IsProtected, remove, clipboard, secrets, addPasted, preset.Name)
    {
        _presetExample = preset.Example;
        Example = preset.Example;
        IsMultiline = preset.IsMultiline;
        IsBuilt = preset.IsBuilt;
        Trails = trails;
    }

    /// <summary>Raised when its value changes, typed as text or masked.</summary>
    internal event Action? ValueChanged;

    /// <summary>Whether a change of kind brought it from the kind before, whose own field it was.</summary>
    internal bool IsCarried { get; init; }

    /// <summary>
    /// Carries a template's field the next kind does not have, as <paramref name="type"/>: its name, its type and its value, a hidden one moved
    /// masked and never through text.
    /// </summary>
    internal void Carry(NewItemCustomField from, FieldType type)
    {
        ArgumentNullException.ThrowIfNull(from);

        Name = from.Name;
        TypeChoice = FieldTypeChoice.Of(type);
        Take(from);
    }

    /// <summary>Takes <paramref name="from"/>'s value: a hidden one moved masked, a plain one as text, so a secret never lands in a plain input.</summary>
    internal void Take(NewItemCustomField from)
    {
        ArgumentNullException.ThrowIfNull(from);

        if (from.IsProtected)
        {
            Secret.TakeFrom(from.Secret);
        }
        else if (IsProtected)
        {
            Secret.Replace(from.Value);
        }
        else
        {
            Value = from.Value;
        }
    }

    /// <summary>Whether it holds a value typed or pasted, not one built from the other fields.</summary>
    internal bool IsFilled => HasValue;

    /// <summary>Whether it is protected once saved: a template's as its template says, a named one as its type says.</summary>
    internal bool IsProtected => IsPreset ? _presetProtected : FieldWrite.ProtectsNew(Type);

    /// <summary>A named field's type, which its type chip shows and changes; a template's own field keeps its template's.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProtected), nameof(TakesText), nameof(TakesSecret), nameof(TakesLines), nameof(HasLines), nameof(TakesDate), nameof(TakesCheckbox), nameof(Kind), nameof(Spoken), nameof(TypeChoice), nameof(TypeChooser), nameof(TypeName), nameof(TypeStartsHidden))]
    internal partial FieldType Type { get; private set; }

    /// <inheritdoc/>
    public FieldTypeMenu TypeChooser => new(Type, IsTypeGuessed, type => TypeChoice = FieldTypeChoice.Of(type));

    /// <inheritdoc/>
    public string TypeName => FieldTypeWords.Name(Type);

    /// <inheritdoc/>
    public bool TypeStartsHidden => FieldTypes.Of(Type).StartsHidden;

    /// <inheritdoc/>
    public bool IsTypeGuessed => !IsPreset && !_typeChosen;

    /// <inheritdoc/>
    public string TypeSubject => Spoken;

    /// <inheritdoc/>
    public bool OffersType => !IsPreset;

    /// <inheritdoc/>
    public bool IsWritable => true;

    /// <summary>The type menu's choice, which ends the guess even when it is the type guessed.</summary>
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
                OnPropertyChanged(nameof(TypeChooser));
            }
        }
    }

    /// <summary>Whether a template's own takes lines, or a named one is multi-line.</summary>
    internal bool TakesLines => IsPreset ? IsMultiline : Type == FieldType.Note;

    internal bool TakesDate => !IsPreset && Type == FieldType.Date;

    internal bool TakesCheckbox => !IsPreset && Type == FieldType.Checkbox;

    /// <summary>The date a date field holds, written as its value.</summary>
    internal DateTime? Date
    {
        get => FieldTypes.TryReadDate(Value, out var date) ? date.ToDateTime(TimeOnly.MinValue) : null;
        set => Value = value is { } day ? DateOnly.FromDateTime(day).ToString(FieldTypes.DateFormat, CultureInfo.InvariantCulture) : string.Empty;
    }

    /// <summary>Whether a checkbox field is checked, written as its value.</summary>
    internal bool IsChecked
    {
        get => FieldTypes.IsChecked(Value);
        set => Value = FieldTypes.Checkbox(value);
    }

    /// <summary>What its empty input shows as an example, or empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValuePlaceholder))]
    internal partial string Example { get; private set; } = string.Empty;

    /// <summary>Shows <paramref name="example"/> in its empty input, or its template's own when that is empty or null.</summary>
    internal void ShowExample(string? example) => Example = example is { Length: > 0 } ? example : _presetExample;

    /// <summary>What its empty input says: its template's example, or what to do in a field the person adds.</summary>
    internal string ValuePlaceholder => IsPreset ? Example : Resources.Strings.PasteOrTypeTheValue;

    /// <summary>Whether its input takes lines.</summary>
    internal bool IsMultiline { get; }

    /// <summary>Whether its value is built from the form's other fields, as a database's URL is, and shown rather than typed.</summary>
    internal bool IsBuilt { get; }

    /// <summary>Whether its row is drawn under the password rather than above the username.</summary>
    internal bool Trails { get; }

    /// <summary>Whether its input is a plain text box: a plain field whose value is typed as text, or a Note.</summary>
    internal bool TakesText => !TypesMasked && !IsBuilt && !TakesDate && !TakesCheckbox;

    /// <summary>Whether its input is masked: a protected field other than a Note, whose value is typed.</summary>
    internal bool TakesSecret => TypesMasked && !IsBuilt;

    /// <summary>Whether its value wraps to its lines, so its name sits level with the first.</summary>
    internal bool HasLines => TakesText || TakesSecret;

    private bool TypesMasked => IsPreset ? _presetProtected : MasksWhileTyped(Type);

    // A Note is protected in the file and shown on screen, so its lines are typed in the clear, as the item's own notes are.
    private static bool MasksWhileTyped(FieldType type) => FieldWrite.ProtectsNew(type) && type != FieldType.Note;

    internal string Kind => IsProtected ? "Protected field" : "Custom field";

    /// <summary>What the name box and the remove button are called: the field's name, or its kind while it has none.</summary>
    internal string Spoken => Name.Trim().Length > 0 ? Name.Trim() : Kind;

    /// <summary>Whether its name is a machine name, such as a variable's, which its row sets in the monospace as a saved item's row does.</summary>
    internal bool IsMachineName => EntryRow.IsMachineTitle(Name.Trim());

    /// <summary>Whether a template named it, so its row shows the name as its label rather than a box to type one in.</summary>
    internal bool IsPreset => _presetName.Length > 0;

    /// <summary>Whether it is still as it started, a template's field or an added row left empty, which Save leaves out.</summary>
    internal bool IsUntouched => Name.Trim() == _presetName && !HasValue;

    // A built value is the form's, not typed, so it never makes its row touched.
    private bool HasValue => !IsBuilt && (Secret.HasValue || Value.Length > 0);

    /// <summary>The value Save writes, from the input its type is typed in.</summary>
    internal string ComposeValue() => Secret.HasValue ? Secret.Compose() : Value;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(Spoken), nameof(TypeSubject), nameof(IsMachineName))]
    internal partial string Name { get; set; } = string.Empty;

    /// <summary>The value of a plain field.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Date), nameof(IsChecked))]
    internal partial string Value { get; set; } = string.Empty;

    /// <summary>Fills its value as a pasted connection string or server does, masked when it is typed masked.</summary>
    internal void Fill(string value)
    {
        if (TypesMasked)
        {
            Secret.Replace(value);
        }
        else
        {
            Value = value;
        }
    }

    internal SecretField Secret { get; }

    /// <summary>What its eye shows: what was typed.</summary>
    internal SecretFieldReveal Revealed { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    internal partial string? Problem { get; private set; }

    internal bool HasProblem => Problem is not null;

    /// <summary>Whether what is refused is its value rather than its name.</summary>
    internal bool IsValueRefused => Problem == TotpSetup.CodeRefusal;

    /// <summary>Checks the name Save would write against KeePass's rules and the names <paramref name="taken"/>, adding it to them, and that a one-time code holds its setup, and says whether the field is refused.</summary>
    internal bool Refuses(ISet<string> taken)
    {
        if (Paste.Refuses())
        {
            return true;
        }

        var name = Name.Trim();

        Problem =
            name.Length == 0 ? "Name this field." :
            !FieldNameRules.IsWritable(name, out var error) ? string.Concat(char.ToUpperInvariant(error[0]).ToString(), error.AsSpan(1), ".") :
            !taken.Add(name) ? $"The item already has a field named {EntryNameSanitizer.Sanitize(name).Text}." :
            !IsPreset && Type == FieldType.OneTimeCode && TotpSetup.LooksLikeACode(ComposeValue()) ? TotpSetup.CodeRefusal :
            null;

        return HasProblem;
    }

    internal RelayCommand RemoveCommand { get; }

    internal bool HoldsDraft => Name.Trim() != _presetName || (!IsBuilt && ((Secret.HasValue && !Secret.IsGenerated) || Value.Length > 0));

    partial void OnNameChanged(string value)
    {
        Problem = null;
        NamePaste.Forget();

        GuessType();
    }

    // A value that looks like a secret hides as it is typed, as Edit's does. Any other type waits until the value is complete.
    partial void OnValueChanged(string value)
    {
        if (_moving)
        {
            return;
        }

        // The plain box can write its text once more after the value moved behind the mask.
        if (!IsPreset && value.Length > 0 && TakesSecret && Secret.HasValue)
        {
            Value = string.Empty;
            return;
        }

        Secret.Say(string.Empty);
        GuessType(typing: true);
    }

    // The name and the value's shape guess the type until the person chooses one.
    private void GuessType(bool typing = false)
    {
        if (!IsPreset && !_typeChosen && !_moving)
        {
            Type = FieldTypeChoice.Guess(Name, Secret, Value, Type, typing, MasksWhileTyped);
        }
    }

    /// <summary>Guesses the type from a value that is complete: one left or saved.</summary>
    internal RelayCommand SettleTypeCommand => _settleType ??= new RelayCommand(() =>
    {
        if (!Paste.IsOffered)
        {
            GuessType();
        }
    });

    private RelayCommand? _settleType;

    /// <summary>What a paste into the field does, and its review while several lines wait.</summary>
    internal FieldPaste Paste { get; }

    /// <summary>What a paste into its name does.</summary>
    internal OneLinePaste NamePaste { get; }

    /// <inheritdoc/>
    public bool TakesEnvLines => !IsPreset && Name.Trim().Length == 0;

    /// <inheritdoc/>
    public bool FollowsValue => !IsPreset && !_typeChosen;

    /// <inheritdoc/>
    public FieldType Reads(string value) => FieldTypeGuesser.Guess(Name.Trim(), value, isProtected: false);

    void IPastedField.GuessType() => GuessType();

    /// <inheritdoc/>
    public void Hold(string value, FieldType type)
    {
        _moving = true;
        Value = string.Empty;
        Secret.Replace(value);
        Type = type;
        _moving = false;
    }

    /// <inheritdoc/>
    public void Keep(FieldType type) => TypeChoice = FieldTypeChoice.Of(type);

    /// <inheritdoc/>
    public void Take(PastedLine line, bool typing)
    {
        ArgumentNullException.ThrowIfNull(line);

        var type = typing && !MasksWhileTyped(line.Type) ? FieldType.Text : line.Type;
        _moving = true;
        Secret.Clear();
        Value = string.Empty;
        Name = line.Name;
        _typeChosen = !line.IsTypeGuessed;

        if (MasksWhileTyped(type) || TypesMasked)
        {
            // The value follows the type to its own input, so the one shown next holds it as it takes the keyboard.
            Secret.TakeFrom(line.Value);
            Type = type;
        }
        else
        {
            Type = type;
            Value = line.Value.Compose();
        }

        _moving = false;
        OnPropertyChanged(nameof(IsTypeGuessed));
        OnPropertyChanged(nameof(TypeChooser));
    }

    // Before the inputs hear of the type, so the one shown holds the value when it takes the keyboard.
    partial void OnTypeChanged(FieldType value)
    {
        if (Secret is not null)
        {
            Secret.CancelPaste();
            TakeLinesOf(value);
            MoveValue();
        }
    }

    private void TakeLinesOf(FieldType type)
    {
        Secret.TakesLines = type == FieldType.Note;
        Secret.TakesSecretLines = type != FieldType.OneTimeCode;
    }

    // A value follows its type to the input that type is typed in, as the item pane's Add field moves it.
    private void MoveValue()
    {
        var wasMoving = _moving;
        _moving = true;

        if (TypesMasked && Value.Length > 0)
        {
            Secret.Replace(Value);
            Value = string.Empty;
        }
        else if (!TypesMasked && Secret.HasValue)
        {
            Value = Secret.Compose();
            Secret.Clear();
        }

        _moving = wasMoving;
    }

    public void Dispose()
    {
        // Clearing the name and the value is no typing, so neither guesses a type.
        _moving = true;
        Paste.Dispose();
        NamePaste.Dispose();
        Secret.Dispose();
        Name = string.Empty;
        Value = string.Empty;
    }
}
