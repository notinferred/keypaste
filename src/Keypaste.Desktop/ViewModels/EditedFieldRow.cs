using System.Windows.Input;
using Keypaste.Core;
using Keypaste.Core.Totp;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Items;

namespace Keypaste.Desktop.ViewModels;

/// <summary>One custom field while its item is edited in place: its name, its field type, a new value or none, and its place.</summary>
/// <remarks>
/// <para>
/// A hidden value is never read into the row: an empty <see cref="Value"/> keeps it, as the edit's password does, so it stays
/// masked and out of every view model while the item is edited. A field whose type shows it in the clear is shown in the
/// item's pane already, so its row starts with its value in <see cref="Text"/> and it changes without being typed again.
/// </para>
/// <para>
/// Changing a field's type changes how it shows and whether it is protected, never its value unless one is typed: a hidden
/// field made plain keeps its value until a new one is typed, and is shown in the clear once saved.
/// </para>
/// </remarks>
internal sealed partial class EditedFieldRow : ObservableObject, IDisposable
{
    private readonly bool _openedProtected;
    private readonly FieldType _openedType;
    private readonly string? _openedText;
    private readonly bool _openedGuessed;
    private bool _typeChosen;
    private readonly bool _opening = true;

    /// <summary>A row for a field the item has, or for a new one when <paramref name="field"/> is null.</summary>
    /// <param name="field">The field the item has, or null for one the edit adds.</param>
    /// <param name="clipboard">What its masked input pastes from.</param>
    /// <param name="changed">Called whenever the row changes.</param>
    /// <param name="remove">Removes the row.</param>
    /// <param name="generate">Opens the generator for its value.</param>
    /// <param name="move">Moves the row up (-1) or down (+1) among the person's own fields.</param>
    /// <param name="preset">The item's template's own field this row is, labelled by its name and drawn among the item's rows; null for one the person names.</param>
    /// <param name="text">The value of a field shown in the clear, which the row starts with; null for every other field.</param>
    /// <param name="kind">The item's kind, whose set may name the field plain.</param>
    /// <param name="kept">The field's own value as the pane reads it, which its eye shows while nothing is typed over it; null for a field with none hidden.</param>
    internal EditedFieldRow(
        EntryField? field,
        ClipboardCountdown clipboard,
        Action changed,
        Action<EditedFieldRow> remove,
        Action<SecretField> generate,
        Action<EditedFieldRow, int> move,
        PresetField? preset = null,
        string? text = null,
        ItemKind kind = ItemKind.None,
        IRevealSource? kept = null)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentNullException.ThrowIfNull(generate);
        ArgumentNullException.ThrowIfNull(move);

        OpenedName = field?.Name;
        Preset = preset;
        Name = field?.Name ?? preset?.Name ?? string.Empty;
        IsReadOnly = field?.IsReadOnly ?? false;
        var shownAs = field is not null ? FieldTypes.ShownAs(field, kind)
            : preset is not null ? (preset.IsProtected ? FieldType.Secret : FieldType.Text)
            : FieldTypeGuesser.Guess(Name, string.Empty, isProtected: false);
        _openedType = shownAs == FieldType.Text && preset is { IsMultiline: true } ? FieldType.Note : shownAs;
        _openedGuessed = field?.IsTypeGuessed ?? (preset is null);
        Type = _openedType;
        _openedProtected = field?.IsProtected ?? preset?.IsProtected ?? FieldWrite.ProtectsNew(_openedType);
        IsProtected = _openedProtected;
        _openedText = text ?? (field is null ? string.Empty : null);
        Text = text ?? string.Empty;
        Value = new SecretField(clipboard);
        Revealed = new SecretFieldReveal(Value, kept);
        Value.Pasted += (_, _) => GuessFromPaste();
        Value.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(NameProblem));
            OnPropertyChanged(nameof(HasNameProblem));
            OnPropertyChanged(nameof(IsChanged));
            changed();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Name) or nameof(IsProtected) or nameof(Text) or nameof(Type))
            {
                OnPropertyChanged(nameof(IsChanged));
                changed();
            }
        };
        RemoveCommand = new RelayCommand(() => remove(this), () => !IsReadOnly);
        GenerateCommand = new RelayCommand(() => generate(Value), () => !IsReadOnly);
        MoveUpCommand = new RelayCommand(() => move(this, -1));
        MoveDownCommand = new RelayCommand(() => move(this, 1));
        _opening = false;
    }

    /// <summary>The type the field had when the edit opened, which a looser one chosen now is confirmed against.</summary>
    internal FieldType OpenedType => _openedType;

    /// <summary>The field's name as the item holds it, or null for a field the edit adds.</summary>
    internal string? OpenedName { get; }

    internal bool IsNew => OpenedName is null;

    /// <summary>The item's template's own field this row is, or null for one the person names.</summary>
    internal PresetField? Preset { get; }

    /// <summary>Whether it is one of the template's own rows, labelled by its name with no box to rename it.</summary>
    internal bool IsTemplate => Preset is not null;

    /// <summary>Whether its name is typed in its row: a field the person names, whose type and place the person chooses.</summary>
    internal bool IsNamed => Preset is null;

    /// <summary>The types a person's own field can take, for its type menu.</summary>
    public static IReadOnlyList<FieldTypeChoice> TypeChoices => FieldTypeChoice.All;

    /// <summary>The field's type: how it shows, and whether it is protected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTextBox), nameof(TakesSecret), nameof(TakesText), nameof(TakesLine), nameof(TakesLines), nameof(TakesDate), nameof(TakesCheckbox), nameof(CanGenerate), nameof(TypeChoice), nameof(ValuePlaceholder), nameof(TakesCell), nameof(TypeMenu), nameof(TypeChooser), nameof(TypeName), nameof(TypeStartsHidden), nameof(IsTypeGuessed), nameof(TakesPaste))]
    internal partial FieldType Type { get; set; }

    partial void OnTypeChanged(FieldType oldValue, FieldType newValue)
    {
        if (!_opening && IsNamed && !IsReadOnly)
        {
            IsProtected = FieldWrite.ProtectsNew(newValue);
        }

        // A new field's value moves with its type, into the drawn editor when the type masks and out to the text box when it does not.
        if (_opening || !IsNew || FieldTypeChoice.Masks(oldValue) == FieldTypeChoice.Masks(newValue))
        {
            return;
        }

        if (FieldTypeChoice.Masks(newValue) && Text.Length > 0 && !Text.StartsWith('@'))
        {
            Value.Load(Text);
            Text = string.Empty;
        }
        else if (!FieldTypeChoice.Masks(newValue) && Value.HasValue)
        {
            Text = Value.Compose();
            Value.Clear();
        }
    }

    // A pasted value guesses the new field's type from its shape, as typing a value in the clear does; the guesser keeps a secret-looking value hidden.
    private void GuessFromPaste()
    {
        if (!IsNew || !IsNamed || _typeChosen || !Value.HasValue)
        {
            return;
        }

        Type = FieldTypeGuesser.Guess(Name.Trim(), Value.Compose(), isProtected: false);
    }

    /// <summary>Starts the editor from the value the field holds, so the person edits it in place rather than typing it whole again.</summary>
    internal void LoadStored(string stored)
    {
        Value.Load(stored);
        ValueLoaded = true;
    }

    /// <summary>Whether the editor started from the stored value, so an untouched one writes nothing.</summary>
    internal bool ValueLoaded { get; private set; }

    /// <summary>Whether the loaded value was changed, decided when the edit is kept.</summary>
    internal bool ValueEdited { get; set; }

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
                OnPropertyChanged(nameof(TypeChooser));
            }
        }
    }

    /// <summary>
    /// Whether its value is a masked input that keeps the value unless typed over; a new field's value is typed or pasted in the clear and
    /// shows while it is edited (DESIGN, DX-034, Add field), whatever type it is then guessed or given.
    /// </summary>
    internal bool TakesSecret => FieldTypeChoice.Masks(Type);

    /// <summary>Whether its value is typed as text, on one line or on several.</summary>
    internal bool TakesText => TakesLine || TakesLines;

    /// <summary>Whether its value is one line of text: text, a web address, an email address, or a value typed in the clear before it was typed hidden.</summary>
    internal bool TakesLine => Type is FieldType.Text or FieldType.Url or FieldType.Email or FieldType.Reference;

    /// <summary>The grouped type menu its chip opens, on its type, marked "guessed" while it is keypaste's guess (DESIGN, Add field; DX-039).</summary>
    internal FieldTypeMenu TypeChooser => new(Type, IsTypeGuessed, type => TypeChoice = FieldTypeChoice.Of(type), type => IsNamed && !IsReadOnly && type is not (FieldType.Passkey or FieldType.File));

    /// <summary>The type's name on its chip.</summary>
    internal string TypeName => FieldTypeWords.Name(Type);

    /// <summary>Whether its type starts hidden, which its chip marks with the eye-off icon.</summary>
    internal bool TypeStartsHidden => FieldTypes.Of(Type).StartsHidden;

    /// <summary>Whether its type is keypaste's guess, from its name and value, until the person chooses one.</summary>
    internal bool IsTypeGuessed => IsNamed && !_typeChosen && _openedGuessed && (IsNew || Type == _openedType);

    /// <summary>Whether its value takes lines, as an Access or an Address does.</summary>
    internal bool TakesLines => Type == FieldType.Note;

    internal bool TakesDate => Type == FieldType.Date;

    /// <summary>Whether its value is typed in the row's input cell, as text or a secret; a date and a checkbox draw their own control.</summary>
    internal bool TakesCell => TakesSecret || TakesText;

    /// <summary>The field's menu's types, the one it has marked; choosing one sets <see cref="TypeChoice"/>.</summary>
    internal IReadOnlyList<FieldTypeMenuItem> TypeMenu => [.. TypeChoices.Select(choice => new FieldTypeMenuItem(choice, choice.Type == Type, ChooseTypeCommand))];

    /// <summary>Sets the field's type from its menu.</summary>
    internal RelayCommand<FieldTypeChoice> ChooseTypeCommand => _chooseType ??= new RelayCommand<FieldTypeChoice>(choice => TypeChoice = choice!, _ => IsNamed && !IsReadOnly);

    private RelayCommand<FieldTypeChoice>? _chooseType;

    internal bool TakesCheckbox => Type == FieldType.Checkbox;

    /// <summary>Whether its text box takes lines.</summary>
    internal bool IsMultiline => TakesLines;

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

    /// <summary>Whether the picker of other items' fields is open (DESIGN, DX-038).</summary>
    internal bool IsPicking => PickQuery is not null;

    /// <summary>The fields the picker offers for what was typed after <c>@</c>.</summary>
    internal IReadOnlyList<FieldPick> PickOptions => PickQuery is { } query ? Picks!(query) : [];

    /// <summary>Links the field to the picked one: its value becomes a reference, and its type Reference.</summary>
    internal RelayCommand<FieldPick> ChoosePickCommand => _choosePick ??= new RelayCommand<FieldPick>(pick =>
    {
        _typeChosen = true;
        Text = FieldReferences.To(pick!.Item, pick.Field);
        Type = FieldType.Reference;
        Linked = pick.Shown;
        OnPropertyChanged(nameof(IsTypeGuessed));
    });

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
    [NotifyPropertyChangedFor(nameof(NameProblem), nameof(HasNameProblem), nameof(DisplayName))]
    internal partial string Name { get; set; }

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(TakesPaste));
        OnPropertyChanged(nameof(IsMachineName));

        if (!_opening && !_takingPaste && IsNew && IsNamed && !_typeChosen)
        {
            Type = FieldTypeGuesser.Guess(value.Trim(), Text, isProtected: false);
        }
    }

    // A new field's value typed or pasted in the clear guesses its type from its name and its shape, as a pasted value does (DX-039).
    partial void OnTextChanged(string value)
    {
        if (_opening || _takingPaste || !IsNew || !IsNamed)
        {
            return;
        }

        if (ReadPastedLines(value) is { } lines)
        {
            if (lines.Count == 1)
            {
                TakeLine(lines[0]);
            }
            else
            {
                PastedLines = lines;
            }

            return;
        }

        PastedLines = [];

        if (!_typeChosen && !value.StartsWith('@', StringComparison.Ordinal))
        {
            Type = FieldTypeGuesser.Guess(Name.Trim(), value, isProtected: false);
        }
    }

    /// <summary>
    /// The <c>KEY=value</c> lines pasted into this new field while it has no name, each to become a field of its own with Add N fields, or the
    /// whole paste kept as one value; empty while the field holds no such paste (founder, 2026-12-17: "add field should recognize when envs are
    /// just pasted").
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersPastedLines), nameof(PastedSummary), nameof(AddPastedLabel), nameof(TakesPaste))]
    internal partial IReadOnlyList<PastedLine> PastedLines { get; private set; } = [];

    /// <summary>Whether the paste's review shows: more than one line, which Add N fields splits.</summary>
    internal bool OffersPastedLines => PastedLines.Count > 1;

    /// <summary>"3 lines pasted".</summary>
    internal string PastedSummary => Resources.UseText.LinesPasted(PastedLines.Count);

    /// <summary>"Add 3 fields".</summary>
    internal string AddPastedLabel => Resources.UseText.AddFields(PastedLines.Count);

    /// <summary>Whether the value's box takes the lines of a paste: a Note's, and a new field's until it is named, so a pasted .env arrives whole.</summary>
    internal bool TakesPaste => TakesLines || (IsNew && IsNamed && Name.Trim().Length == 0) || OffersPastedLines;

    // Whether the person kept a paste as one value, after which it is never read as lines again.
    private bool _keptWhole;

    /// <summary>What Add N fields does: gives each pasted line after the first a field of its own and this field the first, then keeps the edit.</summary>
    internal Func<EditedFieldRow, Task>? AddsPastedLines { get; init; }

    /// <summary>Add N fields, from the paste's review.</summary>
    internal AsyncRelayCommand AddPastedLinesCommand => _addPasted ??= new AsyncRelayCommand(() => AddsPastedLines?.Invoke(this) ?? Task.CompletedTask);

    private AsyncRelayCommand? _addPasted;

    /// <summary>Keep as one value, from the paste's review.</summary>
    internal RelayCommand KeepPasteWholeCommand => _keepWhole ??= new RelayCommand(KeepPasteWhole);

    private RelayCommand? _keepWhole;

    /// <summary>Keep as one value: the paste stays this field's value, as a Note, for the person to name.</summary>
    internal void KeepPasteWhole()
    {
        _keptWhole = true;
        PastedLines = [];
        TypeChoice = FieldTypeChoice.Of(FieldType.Note);
    }

    /// <summary>Takes the first pasted line as this field's name and value, after Add N fields gave the rest fields of their own.</summary>
    internal void TakeFirstPastedLine()
    {
        var first = PastedLines[0];
        PastedLines = [];
        TakeLine(first);
    }

    // Whether a pasted line is being taken, so its name and value don't guess the type again or read the paste once more.
    private bool _takingPaste;

    /// <summary>Takes one pasted line as this field: its key the name, its guessed type, and its value where the type keeps it, a hidden one in the drawn editor.</summary>
    internal void TakeLine(PastedLine line)
    {
        ArgumentNullException.ThrowIfNull(line);

        _takingPaste = true;
        Text = string.Empty;
        Name = line.Name;
        Type = line.Type;
        _takingPaste = false;

        if (FieldTypeChoice.Masks(Type))
        {
            Value.Load(line.Value);
        }
        else
        {
            Text = line.Value;
        }
    }

    // The KEY=value lines a paste holds, when the whole text is such lines and the field has no name yet; null otherwise.
    private IReadOnlyList<PastedLine>? ReadPastedLines(string text)
    {
        if (_keptWhole || Name.Trim().Length > 0 || !text.Contains('=', StringComparison.Ordinal) || !DotEnv.TryParse(text, out var document) || document.Variables.Count == 0)
        {
            return null;
        }

        return [.. document.Variables.Select(variable => new PastedLine(variable.Key, variable.Value))];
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
    [NotifyPropertyChangedFor(nameof(NameProblem), nameof(HasNameProblem), nameof(Date), nameof(IsChecked), nameof(IsPicking), nameof(PickOptions))]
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

    internal bool IsWritable => !IsReadOnly;

    /// <summary>The new value of a masked row; empty keeps the one the field has.</summary>
    internal SecretField Value { get; }

    /// <summary>Whether <paramref name="field"/> is this row's value, as the generator's target is named.</summary>
    internal bool Holds(SecretField? field) => ReferenceEquals(Value, field);

    /// <summary>What its eye shows: what was typed, or while nothing is, the value the field keeps.</summary>
    internal SecretFieldReveal Revealed { get; }

    /// <summary>Whether its empty value box stands for a hidden value the field keeps, so it shows the mask a held value shows.</summary>
    internal bool KeepsMask => Revealed.Keeps;

    /// <summary>What an empty text box says, an example; a secret's box says nothing (DESIGN Interaction 5), and an empty one that keeps a value shows its mask.</summary>
    internal string? ValuePlaceholder => !TakesSecret && (IsNew || _openedText is not null) ? Example : null;

    /// <summary>Whether the name typed is a machine name, such as a variable's, which its box sets in the monospace as the row shows it (DX-022).</summary>
    internal bool IsMachineName => EntryRow.IsMachineTitle(Name.Trim());

    /// <summary>The name as a screen reader and a menu say it.</summary>
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name.Trim().Length > 0 ? Name.Trim() : OpenedName ?? "new field").Text;

    /// <summary>Why the name typed cannot be used, or null; none for an added row left empty, which Save skips.</summary>
    internal string? NameProblem =>
        IsReadOnly || IsUntouched ? null
        : Name.Trim() is not { Length: > 0 } name ? "A field needs a name."
        : !FieldNameRules.IsWritable(name, out var error) ? string.Concat(char.ToUpperInvariant(error[0]).ToString(), error.AsSpan(1), ".")
        : null;

    internal bool HasNameProblem => NameProblem is not null;

    /// <summary>Why the value typed cannot be kept, or null: a one-time code typed where its setup key belongs, which would stop working in 30 seconds.</summary>
    internal string? ValueProblem() =>
        Type == FieldType.OneTimeCode && Value.HasValue && TotpSetup.LooksLikeACode(Value.Compose()) ? TotpSetup.CodeRefusal : null;

    // A value the row did not open with counts as typed only once something is in it, so an unread value is kept.
    private bool TextTyped => _openedText is null ? Text.Length > 0 : Text != _openedText;

    private bool HoldsValue => TextTyped || (ValueLoaded ? ValueEdited : Value.HasValue);

    private bool TypeChanged => IsNamed && (Type != _openedType || (_typeChosen && _openedGuessed));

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

        return new FieldEdit(OpenedName, name, value, protect, IsNamed && (IsNew || TypeChanged || (_typeChosen && _openedGuessed)) ? Type : null, IsTypeGuessed);
    }

    // The input of the type it has now speaks first; a value typed under another type before the change still counts.
    private string? ComposeValue() =>
        TakesSecret
            ? ValueLoaded ? ValueEdited ? Value.Compose() : null : Value.HasValue ? Value.Compose() : TextTyped ? Text : null
            : TextTyped ? Text : Value.HasValue ? Value.Compose() : null;

    /// <inheritdoc/>
    public void Dispose() => Value.Dispose();
}

/// <summary>One type in a field's menu: its words, whether the field has it, and what chooses it.</summary>
internal sealed record FieldTypeMenuItem(FieldTypeChoice Choice, bool IsChosen, ICommand Command)
{
    internal string Label => Choice.Label;

    internal string Mark => IsChosen ? "check" : string.Empty;
}

/// <summary>One field type as the type menu offers it: the type and its words.</summary>
/// <remarks>The words are read when asked, not when the list is first made, so the list never keeps the words of the language it was first read in.</remarks>
internal sealed record FieldTypeChoice(FieldType Type)
{
    internal static IReadOnlyList<FieldTypeChoice> All { get; } =
    [
        new(FieldType.Text),
        new(FieldType.Secret),
        new(FieldType.Url),
        new(FieldType.Email),
        new(FieldType.Date),
        new(FieldType.Note),
        new(FieldType.OneTimeCode),
        new(FieldType.Checkbox),
    ];

    internal string Label => Type switch
    {
        FieldType.Text => Resources.Strings.FieldTypeText,
        FieldType.Secret => Resources.Strings.FieldTypeSecret,
        FieldType.Url => Resources.Strings.FieldTypeUrl,
        FieldType.Email => Resources.Strings.FieldTypeEmail,
        FieldType.Date => Resources.Strings.FieldTypeDate,
        FieldType.Note => Resources.Strings.FieldTypeNote,
        FieldType.OneTimeCode => Resources.Strings.FieldTypeOneTimeCode,
        FieldType.Checkbox => Resources.Strings.FieldTypeCheckbox,
        _ => Type.ToString(),
    };

    internal static FieldTypeChoice Of(FieldType type) => All.FirstOrDefault(choice => choice.Type == type) ?? new(type);

    /// <summary>Whether a field of this type is drawn masked and kept protected: one that starts hidden, or a special one, which never shows its stored value as is.</summary>
    /// <remarks>A Note's row shows its lines while edited (DX-034), since the masked input takes one line; a Reference shows where it leads.</remarks>
    internal static bool Masks(FieldType type) =>
        type is not (FieldType.Note or FieldType.Reference) && FieldTypes.Of(type) is { StartsHidden: true } or { Group: FieldMenuGroup.Special };

    /// <inheritdoc/>
    public override string ToString() => Label;
}

/// <summary>One field of another item the <c>@</c> picker offers: the item, the field, its type, and how a link to it reads.</summary>
/// <param name="Item">The item, with its UUID, which the reference names.</param>
/// <param name="Field">The field as a reference names it: <c>username</c>, <c>password</c>, <c>url</c> or a custom field's name.</param>
/// <param name="Shown">"Item › Field", as the row shows the link.</param>
/// <param name="Type">The field's type.</param>
internal sealed record FieldPick(EntryName Item, string Field, string Shown, FieldType Type)
{
    internal string Icon => FieldTypeWords.Icon(Type);

    internal string TypeName => FieldTypeWords.Name(Type);
}
