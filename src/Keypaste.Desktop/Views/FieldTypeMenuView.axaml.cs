using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views;

/// <summary>The grouped type menu, drawn from a <see cref="ViewModels.FieldTypeMenu"/>; whoever opens it closes it once a type is chosen.</summary>
internal sealed partial class FieldTypeMenuView : UserControl
{
    public FieldTypeMenuView() => AvaloniaXamlLoader.Load(this);
}
