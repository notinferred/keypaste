using Keypaste.App.Clipboard;
using Keypaste.Core;

namespace Keypaste.App.ViewModels;

/// <summary>One custom field while its item is edited: its name, a new value or none, and its protection.</summary>
/// <remarks>
/// The value the field holds is never read into the row: an empty <see cref="Value"/> keeps it, as the edit's
/// password does, so a protected value stays masked and out of every view model while the item is edited.
/// </remarks>
internal sealed partial class EditedFieldRow : ObservableObject, IDisposable
{
    private readonly bool _openedProtected;

    /// <summary>A row for a field the item has, or for a new one when <paramref name="field"/> is null.</summary>
    internal EditedFieldRow(EntryField? field, ClipboardCountdown clipboard, Action changed, Action<EditedFieldRow> remove, Action<SecretField> generate)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(remove);
        ArgumentNullException.ThrowIfNull(generate);

        OpenedName = field?.Name;
        Name = field?.Name ?? string.Empty;
        _openedProtected = field?.IsProtected ?? true;
        IsProtected = _openedProtected;
        IsReadOnly = field?.IsReadOnly ?? false;
        Value = new SecretField(clipboard);
        Value.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(NameProblem));
            OnPropertyChanged(nameof(HasNameProblem));
            changed();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Name) or nameof(IsProtected))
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

    /// <summary>The name being typed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameProblem), nameof(HasNameProblem))]
    internal partial string Name { get; set; }

    /// <summary>Whether the field is protected once saved.</summary>
    [ObservableProperty]
    internal partial bool IsProtected { get; set; }

    /// <summary>Whether keypaste leaves the field to KeePassXC, so the row offers nothing that changes it.</summary>
    internal bool IsReadOnly { get; }

    internal bool IsWritable => !IsReadOnly;

    /// <summary>The new value; empty keeps the one the field has.</summary>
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

    private bool IsUntouched => IsNew && Name.Trim().Length == 0 && !Value.HasValue;

    /// <summary>Whether saving would change the field.</summary>
    internal bool IsChanged => IsNew || Name.Trim() != OpenedName || IsProtected != _openedProtected || Value.HasValue;

    /// <summary>Whether the row holds what a person typed, which leaving would lose.</summary>
    internal bool HoldsTyping => IsNew ? Name.Trim().Length > 0 || (Value.HasValue && !Value.IsGenerated) : IsChanged;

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

        return new FieldEdit(
            OpenedName,
            name,
            Value.HasValue || IsNew ? Value.Compose() : null,
            IsNew || IsProtected != _openedProtected ? IsProtected : null);
    }

    /// <inheritdoc/>
    public void Dispose() => Value.Dispose();
}
