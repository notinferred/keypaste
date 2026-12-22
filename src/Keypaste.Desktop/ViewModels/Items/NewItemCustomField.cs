using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// A field the person named, added from the list, with its field type, or a template's own; a hidden one's value is masked and read
/// once, at Save. A named field's type follows its name until the person chooses one, so a name like a secret's starts hidden.
/// </summary>
internal sealed partial class NewItemCustomField : ObservableObject, IDisposable
{
    private readonly Action<NewItemCustomField> _remove;

    private readonly string _presetName;

    private readonly bool _presetProtected;

    private readonly string _presetExample = string.Empty;

    private bool _typeChosen;

    internal NewItemCustomField(bool isProtected, Action<NewItemCustomField> remove, ClipboardCountdown clipboard, string presetName = "")
    {
        _presetProtected = isProtected;
        _remove = remove;
        _presetName = presetName;
        Type = isProtected ? FieldType.Secret : FieldTypeGuesser.Guess(presetName, string.Empty, isProtected: false);
        _typeChosen = isProtected;
        Name = presetName;
        Secret = new SecretField(clipboard);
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
    internal NewItemCustomField(PresetField preset, bool trails, Action<NewItemCustomField> remove, ClipboardCountdown clipboard)
        : this(preset.IsProtected, remove, clipboard, preset.Name)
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
    /// A field of the person's own, of <paramref name="type"/>, carrying a template's field the next kind does not have: its name, its type and its
    /// value, a hidden one moved masked and never through text.
    /// </summary>
    internal static NewItemCustomField CarriedFrom(NewItemCustomField from, FieldType type, Action<NewItemCustomField> remove, ClipboardCountdown clipboard)
    {
        ArgumentNullException.ThrowIfNull(from);

        var carried = new NewItemCustomField(FieldTypeChoice.Masks(type), remove, clipboard) { IsCarried = true, Name = from.Name };
        carried.TypeChoice = FieldTypeChoice.Of(type);
        carried.Take(from);
        return carried;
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

    /// <summary>A named field's type, which its type menu chooses; a template's own field keeps its template's.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProtected), nameof(TakesText), nameof(TakesSecret), nameof(TakesLines), nameof(TakesDate), nameof(TakesCheckbox), nameof(Kind), nameof(Spoken), nameof(TypeChoice), nameof(TakesCell), nameof(TypeMenu))]
    internal partial FieldType Type { get; private set; }

    /// <summary>Whether its value is typed in the row's input cell, as text or a secret; a date, a checkbox and a built value draw their own.</summary>
    internal bool TakesCell => TakesSecret || TakesText;

    /// <summary>The field's menu's types, the one it has marked; only a field the person named offers them.</summary>
    internal IReadOnlyList<FieldTypeMenuItem> TypeMenu => [.. FieldTypeChoice.All.Select(choice => new FieldTypeMenuItem(choice, choice.Type == Type, ChooseTypeCommand))];

    /// <summary>Sets the field's type from its menu.</summary>
    internal RelayCommand<FieldTypeChoice> ChooseTypeCommand => _chooseType ??= new RelayCommand<FieldTypeChoice>(choice => TypeChoice = choice!, _ => !IsPreset);

    private RelayCommand<FieldTypeChoice>? _chooseType;

    /// <summary>The type menu's choice.</summary>
    internal FieldTypeChoice TypeChoice
    {
        get => FieldTypeChoice.Of(Type);
        set
        {
            if (value is not null && value.Type != Type)
            {
                _typeChosen = true;
                Type = value.Type;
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
    internal partial string Example { get; private set; } = string.Empty;

    /// <summary>Shows <paramref name="example"/> in its empty input, or its template's own when that is empty or null.</summary>
    internal void ShowExample(string? example) => Example = example is { Length: > 0 } ? example : _presetExample;

    /// <summary>Whether its input takes lines.</summary>
    internal bool IsMultiline { get; }

    /// <summary>Whether its value is built from the form's other fields, as a database's URL is, and shown rather than typed.</summary>
    internal bool IsBuilt { get; }

    /// <summary>Whether its row is drawn under the password rather than above the username.</summary>
    internal bool Trails { get; }

    /// <summary>Whether its input is a plain text box: a plain field whose value is typed as text.</summary>
    internal bool TakesText => !IsProtected && !IsBuilt && !TakesDate && !TakesCheckbox;

    /// <summary>Whether its input is masked: a protected field whose value is typed.</summary>
    internal bool TakesSecret => IsProtected && !IsBuilt;

    internal string Kind => IsProtected ? "Protected field" : "Custom field";

    /// <summary>What the name box and the remove button are called: the field's name, or its kind while it has none.</summary>
    internal string Spoken => Name.Trim().Length > 0 ? Name.Trim() : Kind;

    /// <summary>Whether a template named it, so its row shows the name as its label rather than a box to type one in.</summary>
    internal bool IsPreset => _presetName.Length > 0;

    /// <summary>Whether it is a template's field still as the template named it with nothing in it, which Save leaves out.</summary>
    internal bool IsUntouchedPreset => _presetName.Length > 0 && Name == _presetName && !HasValue;

    // A built value is the form's, not typed, so it never makes its row touched.
    private bool HasValue => !IsBuilt && (Secret.HasValue || Value.Length > 0);

    /// <summary>The value Save writes: the input of the type it has now first, then one typed under another type before the change, so changing type never drops what was typed.</summary>
    internal string ComposeValue() =>
        IsProtected
            ? Secret.HasValue ? Secret.Compose() : Value
            : Value.Length > 0 ? Value : Secret.HasValue ? Secret.Compose() : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameProblem), nameof(Spoken))]
    internal partial string Name { get; set; } = string.Empty;

    /// <summary>The value of a plain field.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Date), nameof(IsChecked))]
    internal partial string Value { get; set; } = string.Empty;

    /// <summary>What a built value's row shows of it: the fields it is built from, in words.</summary>
    [ObservableProperty]
    internal partial string Preview { get; private set; } = string.Empty;

    /// <summary>Fills a value the form builds: <paramref name="value"/> as Save writes it, and <paramref name="preview"/> as its row shows it.</summary>
    internal void ShowBuilt(string value, string preview)
    {
        Value = value;
        Preview = preview;
    }

    /// <summary>Fills its value as a pasted connection string or server does, masked when it is protected.</summary>
    internal void Fill(string value)
    {
        if (IsProtected)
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
    [NotifyPropertyChangedFor(nameof(HasNameProblem))]
    internal partial string? NameProblem { get; private set; }

    internal bool HasNameProblem => NameProblem is not null;

    /// <summary>Checks the name Save would write against KeePass's rules and the names <paramref name="taken"/>, adding it to them, and says whether it is refused.</summary>
    internal bool RefusesName(ISet<string> taken)
    {
        var name = Name.Trim();

        NameProblem =
            name.Length == 0 ? "Name this field." :
            !FieldNameRules.IsWritable(name, out var error) ? string.Concat(char.ToUpperInvariant(error[0]).ToString(), error.AsSpan(1), ".") :
            !taken.Add(name) ? $"The item already has a field named {EntryNameSanitizer.Sanitize(name).Text}." :
            null;

        return HasNameProblem;
    }

    internal RelayCommand RemoveCommand { get; }

    internal bool HoldsDraft => Name.Trim() != _presetName || (!IsBuilt && ((Secret.HasValue && !Secret.IsGenerated) || Value.Length > 0));

    partial void OnNameChanged(string value)
    {
        NameProblem = null;

        if (!IsPreset && !_typeChosen)
        {
            Type = FieldTypeGuesser.Guess(value.Trim(), string.Empty, isProtected: false);
        }
    }

    public void Dispose()
    {
        Secret.Dispose();
        Name = string.Empty;
        Value = string.Empty;
        Preview = string.Empty;
    }
}
