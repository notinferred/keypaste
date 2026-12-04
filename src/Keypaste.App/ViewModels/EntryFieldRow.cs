using Keypaste.Core;

namespace Keypaste.App.ViewModels;

/// <summary>
/// One custom field in the entry pane: its name, whether it is protected, a mask, and a way to see
/// or copy the value briefly; or, for a known plain field such as a database's Host, its value in the clear.
/// </summary>
/// <remarks>
/// <para>
/// <b>The value is not a property of this object</b>, whether or not the field is protected, unless
/// <see cref="KnownPlainFields"/> names it and it is unprotected, when <see cref="Value"/> holds it.
/// <see cref="Reveal"/> reads it out of the open vault at the moment it is revealed, as
/// <see cref="EnvVariableRow"/> does, and the mask is a fixed width so nothing is read to draw it.
/// KeePassXC protects a new attribute only when asked, so any other plain field is as likely as a protected
/// one to hold an API key.
/// </para>
/// <para>
/// A field keypaste does not write (<see cref="EntryField.IsReadOnly"/>), such as KeePassXC's
/// <c>otp</c>, is revealed and copied like any other and offers nothing that changes it.
/// </para>
/// </remarks>
internal sealed class EntryFieldRow : ObservableObject, IRevealSource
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
        ShowsInClear = KnownPlainFields.IsPlain(field.Name, field.IsProtected);
        IsMultiline = preset?.IsMultiline ?? false;
        Value = ShowsInClear ? owner.ReadField(field.Name) ?? string.Empty : null;

        CopyValueCommand = new AsyncRelayCommand(CopyAsync);
        GenerateCommand = new RelayCommand(() => _owner.GenerateField(this), () => !IsReadOnly && IsProtected);
        ToggleProtectionCommand = new RelayCommand(() => _owner.ToggleProtection(this), () => !IsReadOnly);
        RemoveCommand = new RelayCommand(() => _owner.BeginRemoveField(this), () => !IsReadOnly);
    }

    /// <summary>The field's name, as the vault holds it. Addresses the field on every act.</summary>
    internal string Name { get; }

    /// <summary>The name as the pane draws it.</summary>
    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;

    internal bool IsProtected { get; }

    /// <summary>Whether its value shows in the clear: a known plain field, unprotected.</summary>
    internal bool ShowsInClear { get; }

    /// <summary>Whether it shows a mask, revealed only while pointed at.</summary>
    internal bool IsMasked => !ShowsInClear;

    /// <summary>The value of a field that shows in the clear, as the vault holds it; null for every other field, whose value is read only at a reveal or a copy.</summary>
    internal string? Value { get; }

    /// <summary>Whether its value takes lines, as an Access or an Address does.</summary>
    internal bool IsMultiline { get; }

    /// <summary>The value as the row draws it.</summary>
    internal string DisplayValue => Value is null
        ? string.Empty
        : DisplayTextSanitizer.Sanitize(Value, IsMultiline ? DisplayTextSanitizer.MaximumNotesLength : DisplayTextSanitizer.MaximumLength).Text;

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

    /// <summary>Generate, on a protected field: Edit with a generated value for it.</summary>
    internal RelayCommand GenerateCommand { get; }

    internal RelayCommand ToggleProtectionCommand { get; }

    internal RelayCommand RemoveCommand { get; }

    /// <summary>What the row's menu says for its protection: it names no field, as a menu's words are written once.</summary>
    internal string ProtectionHeader => IsProtected ? "Stop protecting field" : "Protect field";

    /// <inheritdoc/>
    public string? Reveal() => _owner.ReadField(Name);

    /// <inheritdoc/>
    /// <remarks>The value was only ever the control's; there is nothing here to give back.</remarks>
    public void Conceal()
    {
    }

    private async Task CopyAsync()
    {
        if (_owner.ReadFilledField(this) is { } value)
        {
            await _owner.Clipboard.CopyAsync(value, DisplayName).ConfigureAwait(true);
        }
    }
}
