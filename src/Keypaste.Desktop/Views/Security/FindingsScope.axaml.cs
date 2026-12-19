using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Security;

/// <summary>The vault menu over Security's list while several vaults are open: All vaults, or one.</summary>
internal sealed partial class FindingsScope : UserControl
{
    public FindingsScope() => AvaloniaXamlLoader.Load(this);
}
