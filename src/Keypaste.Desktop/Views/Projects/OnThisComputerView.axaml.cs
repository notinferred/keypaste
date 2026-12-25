using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The project's folders on this computer and the .env in each.</summary>
internal sealed partial class OnThisComputerView : UserControl
{
    public OnThisComputerView() => AvaloniaXamlLoader.Load(this);
}
