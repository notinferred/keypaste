using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.ViewModels;

/// <summary>
/// One custom field in the entry pane: its name, its field type, and for a hidden one a mask and a way to see or copy the
/// value briefly; a plain one shows its value in the clear, drawn as its type says.
/// </summary>
/// <remarks>
/// <para>
/// <b>A hidden value is not a property of this object.</b> <see cref="Reveal"/> reads it out of the open vault at the moment
/// it is revealed, as <see cref="EnvVariableRow"/> does, and the mask is a fixed width so nothing is read to draw it. Only a
/// field whose type shows it in the clear (<see cref="FieldTypes.ShownAs"/>) holds its value in <see cref="Value"/>: an
/// unprotected field with no type stays hidden unless <see cref="KnownPlainFields"/> names it, since KeePassXC protects a
/// new attribute only when asked and an imported plain field is as likely as a protected one to hold an API key.
/// </para>
/// <para>
/// A field keypaste does not write (<see cref="EntryField.IsReadOnly"/>), such as KeePassXC's
/// <c>otp</c>, is revealed and copied like any other and offers nothing that changes it.
/// </para>
/// </remarks>
internal sealed class EntryFieldRow : ObservableObject, IRevealSource, ICountsCopies
{
    /// <summary>How many dots every field's mask draws, whatever its length.</summary>
    internal const int MaskWidth = 12;

    private readonly EntryDetailViewModel _owner;

    /// <param name="owner">The pane.</param>
    /// <param name="field">The field.</param>
    /// <param name="preset">The item's template's own field of that name, or null for one the person added.</param>
    internal EntryFieldRow(EntryDetailViewModel owner, EntryField field, PresetField? preset = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(field);

        _owner = owner;
        Name = field.Name;
        IsProtected = field.IsProtected;
        IsReadOnly = field.IsReadOnly;
        StoredType = field.Type;
        var shownAs = FieldTypes.ShownAs(field, owner.Layout.Kind);
        Type = shownAs == FieldType.Text && preset is { IsMultiline: true } ? FieldType.Multiline : shownAs;
        ShowsInClear = !FieldTypes.IsSecret(Type);
        Value = ShowsInClear ? owner.ReadField(field.Name) ?? string.Empty : null;

        CopyValueCommand = new AsyncRelayCommand(CopyAsync);
        OpenCommand = new AsyncRelayCommand(() => _owner.OpenFieldAsync(this), () => Type == FieldType.Url);
        GenerateCommand = new RelayCommand(() => _owner.GenerateField(this), () => !IsReadOnly && IsProtected);
        ToggleProtectionCommand = new AsyncRelayCommand(() => _owner.ToggleProtectionAsync(this), () => !IsReadOnly);
        RemoveCommand = new RelayCommand(() => _owner.BeginRemoveField(this), () => !IsReadOnly);
    }

    /// <summary>The field's name, as the vault holds it. Addresses the field on every act.</summary>
    internal string Name { get; }

    /// <summary>The name as the pane draws it.</summary>
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;

    internal bool IsProtected { get; }

    /// <summary>The type keypaste keeps for the field, or null when it has none.</summary>
    internal FieldType? StoredType { get; }

    /// <summary>How the field shows: its stored type, or what its protection and name say when it has none.</summary>
    internal FieldType Type { get; }

    /// <summary>Whether its value shows in the clear, as its type says.</summary>
    internal bool ShowsInClear { get; }

    /// <summary>Whether it shows a mask, revealed only by its eye.</summary>
    internal bool IsMasked => !ShowsInClear;

    /// <summary>The value of a field that shows in the clear, as the vault holds it; null for every other field, whose value is read only at a reveal or a copy.</summary>
    internal string? Value { get; }

    /// <summary>Whether its value takes lines, as an Access or an Address does.</summary>
    internal bool IsMultiline => Type == FieldType.Multiline;

    /// <summary>Whether a ⌘-click on its value opens it: a web address.</summary>
    internal bool IsLink => Type == FieldType.Url;

    /// <summary>The value as the row draws it: a checkbox as Yes or No, a date in the person's own way of writing one.</summary>
    internal string DisplayValue => Value switch
    {
        null => string.Empty,
        _ when Type == FieldType.Checkbox => FieldTypes.IsChecked(Value) ? Resources.Strings.Yes : Resources.Strings.No,
        _ when Type == FieldType.Date && FieldTypes.TryReadDate(Value, out var date) =>
            date.ToString("D", CultureInfo.CurrentCulture),
        _ => DisplayTextSanitizer.Sanitize(Value, IsMultiline ? DisplayTextSanitizer.MaximumNotesLength : DisplayTextSanitizer.MaximumLength).Text,
    };

    /// <summary>Whether keypaste leaves the field to KeePassXC.</summary>
    internal bool IsReadOnly { get; }

    /// <summary>Whether the field can be changed from here.</summary>
    internal bool IsWritable => !IsReadOnly;

    /// <summary>Whether Generate is offered: on a protected field keypaste may write.</summary>
    internal bool CanGenerate => !IsReadOnly && IsProtected;

    /// <summary>What the row says about the field beside its name.</summary>
    internal string Kind => IsReadOnly ? "KeePassXC" : IsProtected ? "protected" : "plain";

    /// <inheritdoc/>
    public int MaskedLength => MaskWidth;

    internal AsyncRelayCommand CopyValueCommand { get; }

    /// <summary>Opens a web address in the browser, its placeholders filled in.</summary>
    internal AsyncRelayCommand OpenCommand { get; }

    /// <summary>Generate, on a protected field: Edit with a generated value for it.</summary>
    internal RelayCommand GenerateCommand { get; }

    internal AsyncRelayCommand ToggleProtectionCommand { get; }

    internal RelayCommand RemoveCommand { get; }

    /// <summary>What the row's menu says for its protection: it names no field, as a menu's words are written once.</summary>
    internal string ProtectionHeader => IsProtected ? "Stop protecting field" : "Protect field";

    /// <inheritdoc/>
    public string? Reveal() => Type == FieldType.OneTimeCode ? _owner.ReadFieldCode(this) : _owner.ReadField(Name);

    /// <inheritdoc/>
    /// <remarks>The value was only ever the control's; there is nothing here to give back.</remarks>
    public void Conceal()
    {
    }

    private async Task CopyAsync()
    {
        if ((Type == FieldType.OneTimeCode ? _owner.ReadFieldCode(this) : _owner.ReadFilledField(this)) is { } value)
        {
            await _owner.CopyCountedAsync(() => _owner.Clipboard.CopyAsync(value, DisplayName)).ConfigureAwait(true);
        }
    }

    /// <inheritdoc/>
    public Task CopyCountedAsync(ClipboardCountdown clipboard, Func<Task> copy) => _owner.CopyCountedAsync(clipboard, copy);
}
