using Keypaste.App.Clipboard;
using Keypaste.Core;

namespace Keypaste.App.ViewModels;

/// <summary>One custom field while its item is edited: its name, a new value or none, and its protection.</summary>
/// <remarks>
/// A protected value, and a plain one <see cref="KnownPlainFields"/> does not name, is never read into the row: an empty
/// <see cref="Value"/> keeps it, as the edit's password does, so it stays masked and out of every view model while the item
/// is edited. A known plain field, unprotected, is shown in the clear in the item's pane already, so its row starts with its
/// value in <see cref="Text"/> and it changes without being typed again.
/// </remarks>
internal sealed partial class EditedFieldRow : ObservableObject, IDisposable
{
    private readonly bool _openedProtected;
    private readonly string _openedText;

    /// <summary>A row for a field the item has, or for a new one when <paramref name="field"/> is null.</summary>
    /// <param name="field">The field the item has, or null for one the edit adds.</param>
    /// <param name="clipboard">What its masked input pastes from.</param>
    /// <param name="changed">Called whenever the row changes.</param>
    /// <param name="remove">Removes the row.</param>
    /// <param name="generate">Opens the generator for its value.</param>
    /// <param name="preset">The item's template's own field this row is, labelled by its name and drawn among the item's rows; null for one the person names.</param>
    /// <param name="text">The value of a known plain field, unprotected, which the row starts with; null for every other field.</param>
    internal EditedFieldRow(
        EntryField? field,
        ClipboardCountdown clipboard,
        Action changed,
        Action<EditedFieldRow> remove,
        Action<SecretField> generate,
        PresetField? preset = null,
        string? text = null)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentNullException.ThrowIfNull(generate);

        OpenedName = field?.Name;
        Name = field?.Name ?? preset?.Name ?? string.Empty;
        _openedProtected = field?.IsProtected ?? preset?.IsProtected ?? true;
        IsProtected = _openedProtected;
        IsReadOnly = field?.IsReadOnly ?? false;
        Preset = preset;
        TakesText = text is not null || (field is null && preset is { IsProtected: false });
        _openedText = text ?? string.Empty;
        Text = _openedText;
        Value = new SecretField(clipboard);
        Value.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(NameProblem));
            OnPropertyChanged(nameof(HasNameProblem));
            changed();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Name) or nameof(IsProtected) or nameof(Text))
            {
                changed();
            }
        };
        RemoveCommand = new RelayCommand(() => remove(this), () => !IsReadOnly);
        GenerateCommand = new RelayCommand(() => generate(Value), () => !IsReadOnly);
    }

    /// <summary>The field's name as the item holds it, or null for a field the edit adds.</summary>
    internal string? OpenedName { get; }

    internal bool IsNew => OpenedName is null;

    /// <summary>The item's template's own field this row is, or null for one the person names.</summary>
    internal PresetField? Preset { get; }

    /// <summary>Whether it is one of the template's own rows, labelled by its name with no box to rename it.</summary>
    internal bool IsTemplate => Preset is not null;

    /// <summary>Whether its name is typed in its row: a field the person names.</summary>
    internal bool IsNamed => Preset is null;

    /// <summary>Whether its value is a plain text box holding it, rather than a masked input that keeps it unless typed over.</summary>
    internal bool TakesText { get; }

    /// <summary>Whether its value is a masked input.</summary>
    internal bool TakesSecret => !TakesText;

    /// <summary>Whether its text box takes lines, as an Access or an Address does.</summary>
    internal bool IsMultiline => Preset?.IsMultiline ?? false;

    /// <summary>What its empty text box shows as an example, or null.</summary>
    internal string? Example => Preset?.Example is { Length: > 0 } example ? example : null;

    /// <summary>Whether Generate is offered: on a masked value keypaste may write.</summary>
    internal bool CanGenerate => TakesSecret && !IsReadOnly;

    /// <summary>The name being typed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameProblem), nameof(HasNameProblem))]
    internal partial string Name { get; set; }

    /// <summary>Whether the field is protected once saved.</summary>
    [ObservableProperty]
    internal partial bool IsProtected { get; set; }

    /// <summary>The value of a field whose row takes text; ignored on a masked row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameProblem), nameof(HasNameProblem))]
    internal partial string Text { get; set; }

    /// <summary>Whether keypaste leaves the field to KeePassXC, so the row offers nothing that changes it.</summary>
    internal bool IsReadOnly { get; }

    internal bool IsWritable => !IsReadOnly;

    /// <summary>The new value of a masked row; empty keeps the one the field has.</summary>
    internal SecretField Value { get; }

    /// <summary>What the value box says while it is empty: that an existing field keeps its value.</summary>
    internal string? ValuePlaceholder => IsNew ? null : Resources.Strings.Unchanged;

    /// <summary>The name as a screen reader and a menu say it.</summary>
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name.Trim().Length > 0 ? Name.Trim() : OpenedName ?? "new field").Text;

    /// <summary>Why the name typed cannot be used, or null; none for an added row left empty, which Save skips.</summary>
    internal string? NameProblem =>
        IsReadOnly || IsUntouched ? null
        : Name.Trim() is not { Length: > 0 } name ? "A field needs a name."
        : !FieldNameRules.IsWritable(name, out var error) ? string.Concat(char.ToUpperInvariant(error[0]).ToString(), error.AsSpan(1), ".")
        : null;

    internal bool HasNameProblem => NameProblem is not null;

    private bool HoldsValue => TakesText ? Text != _openedText : Value.HasValue;

    // A template's row the item lacks is offered empty, and left so, Save skips it as it skips an added row left empty.
    private bool IsUntouched => IsNew && (IsTemplate || Name.Trim().Length == 0) && Name.Trim() == (Preset?.Name ?? string.Empty) && !HoldsValue;

    /// <summary>Whether saving would change the field.</summary>
    internal bool IsChanged => IsNew || Name.Trim() != OpenedName || IsProtected != _openedProtected || HoldsValue;

    /// <summary>Whether the row holds what a person typed, which leaving would lose.</summary>
    internal bool HoldsTyping => IsNew
        ? !IsUntouched && ((IsNamed && Name.Trim().Length > 0) || (TakesText ? Text.Length > 0 : Value.HasValue && !Value.IsGenerated))
        : IsChanged;

    /// <summary>Whether its text changed from the value it opened with.</summary>
    internal bool TextChanged => TakesText && Text != _openedText;

    internal RelayCommand RemoveCommand { get; }

    /// <summary>Generate, beside the value: the generator, whose Apply puts its value in this field.</summary>
    internal RelayCommand GenerateCommand { get; }

    /// <summary>What Save writes for this field, or null when it changes nothing.</summary>
    internal FieldEdit? ToEdit()
    {
        if (IsReadOnly || IsUntouched || !IsChanged)
        {
            return null;
        }

        var name = Name.Trim();
        var value = TakesText ? (HoldsValue || IsNew ? Text : null) : (Value.HasValue || IsNew ? Value.Compose() : null);

        return new FieldEdit(OpenedName, name, value, IsNew || IsProtected != _openedProtected ? IsProtected : null);
    }

    /// <inheritdoc/>
    public void Dispose() => Value.Dispose();
}
