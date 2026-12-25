using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>Uninstall keypaste…'s dialog on the modal backdrop, over the unlock screen or Settings › About › Diagnostics.</summary>
internal sealed partial class ComputerRemovalDialog : UserControl
{
    public ComputerRemovalDialog() => AvaloniaXamlLoader.Load(this);
}
