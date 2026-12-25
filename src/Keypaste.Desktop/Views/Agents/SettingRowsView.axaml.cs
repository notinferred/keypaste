using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>A table of an agent's settings.</summary>
internal sealed partial class SettingRowsView : UserControl
{
    public SettingRowsView() => AvaloniaXamlLoader.Load(this);
}
