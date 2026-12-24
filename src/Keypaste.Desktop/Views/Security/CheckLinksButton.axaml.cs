using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Security;

/// <summary>Shared links' header button: Check status.</summary>
internal sealed partial class CheckLinksButton : UserControl
{
    public CheckLinksButton() => AvaloniaXamlLoader.Load(this);
}
