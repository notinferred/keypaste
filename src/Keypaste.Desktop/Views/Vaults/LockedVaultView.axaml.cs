using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Vaults;

internal sealed partial class LockedVaultView : UserControl
{
    public LockedVaultView() => AvaloniaXamlLoader.Load(this);
}
