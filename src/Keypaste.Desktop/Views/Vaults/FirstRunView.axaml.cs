using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Vaults;

/// <summary>The vault screen's KeePass files found on this computer, then Create a vault.</summary>
internal sealed partial class FirstRunView : UserControl
{
    public FirstRunView() => AvaloniaXamlLoader.Load(this);
}
