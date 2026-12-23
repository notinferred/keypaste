using Keypaste.Core;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Items;

/// <summary>
/// One <c>KEY=value</c> line pasted into a field being added, as its review lists it: the field it would become, its type changed on its chip.
/// Its value stays in memory that is wiped once the review ends.
/// </summary>
internal sealed partial class PastedLine : ObservableObject, ITypedField, IDisposable
{
    internal PastedLine(string name, string value, ClipboardCountdown clipboard)
    {
        Name = name;
        Guessed = FieldTypeChoice.KeepingLines(FieldTypeGuesser.Guess(name, value, isProtected: false), value);
        Type = Guessed;
        Value = new SecretField(clipboard);
        Value.Replace(value);
    }

    /// <summary>The line's key, which names the field.</summary>
    internal string Name { get; private set; }

    internal string DisplayName => EntryNameSanitizer.Sanitize(Name).Text;

    /// <summary>The name with its places to wrap, as the review of a .env has them.</summary>
    internal string NameToWrap => UseText.NameToWrap(DisplayName);

    internal SecretField Value { get; }

    /// <summary>The type its name and value read as, whatever the person chose since.</summary>
    internal FieldType Guessed { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TypeChooser), nameof(TypeName), nameof(TypeStartsHidden))]
    internal partial FieldType Type { get; private set; }

    /// <inheritdoc/>
    public FieldTypeMenu TypeChooser => new(Type, IsTypeGuessed, Choose, type => type is not (FieldType.Passkey or FieldType.File));

    /// <inheritdoc/>
    public string TypeName => FieldTypeWords.Name(Type);

    /// <inheritdoc/>
    public bool TypeStartsHidden => FieldTypes.Of(Type).StartsHidden;

    /// <inheritdoc/>
    public bool IsTypeGuessed { get; private set; } = true;

    /// <inheritdoc/>
    public string TypeSubject => DisplayName;

    /// <inheritdoc/>
    public bool OffersType => true;

    /// <inheritdoc/>
    public bool IsWritable => true;

    private void Choose(FieldType type)
    {
        IsTypeGuessed = false;
        Type = type;
        OnPropertyChanged(nameof(IsTypeGuessed));
        OnPropertyChanged(nameof(TypeChooser));
    }

    public void Dispose()
    {
        Value.Dispose();
        Name = string.Empty;
    }
}
