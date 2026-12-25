using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Security;

/// <summary>The open finding's header buttons: Ignore, or Review again once it is dismissed.</summary>
internal sealed partial class FindingActions : UserControl
{
    public FindingActions() => AvaloniaXamlLoader.Load(this);
}
