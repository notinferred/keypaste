using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Shell;

/// <summary>The same capture warning before and after unlock.</summary>
internal sealed partial class CaptureWarningView : UserControl
{
    public CaptureWarningView() => AvaloniaXamlLoader.Load(this);
}
