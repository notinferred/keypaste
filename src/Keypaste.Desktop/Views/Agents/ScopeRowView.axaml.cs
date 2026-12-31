using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>One row of what an agent can find, with its switch and its list, or the button that removes it.</summary>
internal sealed partial class ScopeRowView : UserControl
{
    public ScopeRowView() => AvaloniaXamlLoader.Load(this);
}
