using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>A cell's value in use and another copy's, in a popover at it, each with its date, its own eye and what chooses it.</summary>
internal sealed partial class OtherValueBox : UserControl
{
    public OtherValueBox() => AvaloniaXamlLoader.Load(this);
}
