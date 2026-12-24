using System.Globalization;
using Keypaste.Core;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// One field of the item open in Trash, read-only: a value its type shows in the clear, or dots its eye reveals.
/// </summary>
/// <remarks>
/// A hidden value is not a property of this object: <see cref="Reveal"/> reads it out of the open vault when it is asked for, and the
/// mask has a fixed width, so nothing is read to draw it. A one-time code's setup key and a stored file stay dots with no eye, and a private
/// key, a certificate, a passkey and a reference show what identifies them, as in the item pane.
/// </remarks>
internal sealed partial class RecycledFieldRow : ObservableObject, IRevealSource
{
    private readonly RecycledItemViewModel _owner;
    private readonly string _field;

    /// <param name="owner">The open item.</param>
    /// <param name="field">The field's name, as the vault holds it.</param>
    /// <param name="type">How it shows.</param>
    /// <param name="label">What its row is called.</param>
    /// <param name="startsHidden">Whether a Note's lines stay dots until shown; other types decide it themselves.</param>
    /// <param name="isMachineName">Whether the label is a machine name, drawn with its value in the monospace.</param>
    internal RecycledFieldRow(RecycledItemViewModel owner, string field, FieldType type, string label, bool startsHidden, bool isMachineName = false)
    {
        _owner = owner;
        _field = field;
        DisplayName = label;
        IsMachineName = isMachineName;
        IsMultiline = type == FieldType.Note;
        IsRevealable = type == FieldType.Secret || (IsMultiline && startsHidden);
        IsPlain = IsMultiline ? !startsHidden : FieldTypes.Of(type).Group == FieldMenuGroup.CanBeShown && type != FieldType.Checkbox;
        DisplayValue = type switch
        {
            _ when IsPlain => Drawn(type, owner.Read(field)),
            FieldType.Checkbox => FieldTypes.IsChecked(owner.Read(field) ?? string.Empty) ? Strings.Yes : Strings.No,
            FieldType.Reference => EntryFieldRow.SourceWords(owner.Follow(field)),
            FieldType.PrivateKey => EntryFieldRow.KeyWords(FieldFacts.TryReadPrivateKey(owner.Read(field), out var key) ? key : null),
            FieldType.Certificate => EntryFieldRow.CertificateWords(FieldFacts.TryReadCertificate(owner.Read(field), out var certificate) ? certificate : null),
            FieldType.Passkey => owner.PasskeyWords,
            _ => null,
        };
        CopyCommand = new AsyncRelayCommand(CopyAsync, () => IsRevealable || IsPlain);
    }

    internal string DisplayName { get; }

    internal bool IsMachineName { get; }

    /// <summary>Whether it is a note, whose lines read as words once revealed.</summary>
    internal bool IsMultiline { get; }

    /// <summary>Whether its value shows in the clear, selected and copied as any text.</summary>
    internal bool IsPlain { get; }

    /// <summary>Whether its eye shows the value the dots stand for.</summary>
    internal bool IsRevealable { get; }

    /// <summary>Whether its value folds when it is long, so its label sits level with the first line.</summary>
    internal bool HasLines => IsPlain || IsRevealable;

    /// <summary>What the row says in the clear, or null when it draws dots.</summary>
    internal string? DisplayValue { get; }

    /// <summary>Whether it says something in the clear that is not a value to copy, such as a key's fingerprint.</summary>
    internal bool IsFact => !IsPlain && DisplayValue is not null;

    /// <summary>Whether it stays dots, with no eye and no copy.</summary>
    internal bool IsSealed => !IsRevealable && DisplayValue is null;

    /// <inheritdoc/>
    public int MaskedLength => Mask.StoredDots;

    internal AsyncRelayCommand CopyCommand { get; }

    /// <inheritdoc/>
    public string? Reveal() => IsRevealable ? _owner.Read(_field) : null;

    /// <inheritdoc/>
    public void Conceal()
    {
    }

    /// <summary>The row's name for a screen reader: its label, never its value.</summary>
    public override string ToString() => DisplayName;

    private Task CopyAsync() => _owner.Read(_field) is { Length: > 0 } value ? _owner.Clipboard.CopyAsync(value, DisplayName) : Task.CompletedTask;

    private static string Drawn(FieldType type, string? value) => value switch
    {
        null => string.Empty,
        _ when type == FieldType.Date && FieldTypes.TryReadDate(value, out var date) => date.ToString("d MMM yyyy", CultureInfo.CurrentCulture),
        _ => DisplayTextSanitizer.SanitizeWhole(value),
    };
}
