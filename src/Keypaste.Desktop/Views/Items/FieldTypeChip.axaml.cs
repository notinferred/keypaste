using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Views.Items;

/// <summary>The type chip of a field being written, drawn from an <see cref="ViewModels.Items.ITypedField"/>.</summary>
internal sealed partial class FieldTypeChip : UserControl
{
    /// <summary>What a screen reader hears for the chip, such as "Type of NODE_ENV: guessed Text", from its subject, its type and whether that is a guess.</summary>
    public static readonly IMultiValueConverter Spoken = new FuncMultiValueConverter<object?, string?>(parts =>
        parts.ToList() is [string subject, string type, bool guessed] ? UseText.TypeOf(subject, guessed ? UseText.Guessed(type) : type) : null);

    public FieldTypeChip() => AvaloniaXamlLoader.Load(this);
}
