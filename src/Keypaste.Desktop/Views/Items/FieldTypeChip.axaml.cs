using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Items;

/// <summary>The type chip of a field being written, drawn from an <see cref="ViewModels.Items.ITypedField"/>.</summary>
internal sealed partial class FieldTypeChip : UserControl
{
    public FieldTypeChip() => AvaloniaXamlLoader.Load(this);
}
