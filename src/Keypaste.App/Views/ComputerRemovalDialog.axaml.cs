using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.App.Views;

/// <summary>Uninstall keypaste…'s dialog on the modal backdrop, over the unlock screen or Settings › Diagnostics.</summary>
internal sealed partial class ComputerRemovalDialog : UserControl
{
    public ComputerRemovalDialog() => AvaloniaXamlLoader.Load(this);
}
