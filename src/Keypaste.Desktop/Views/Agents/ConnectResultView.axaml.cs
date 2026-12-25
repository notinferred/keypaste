using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>What connecting one tool did, or why it could not and its entry to add by hand, in the Connect sheet.</summary>
internal sealed partial class ConnectResultView : UserControl
{
    public ConnectResultView() => AvaloniaXamlLoader.Load(this);
}
