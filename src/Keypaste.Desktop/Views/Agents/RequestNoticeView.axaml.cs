using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The request an agent's page was opened from. A button that goes with the keyboard on it hands the keyboard on.</summary>
internal sealed partial class RequestNoticeView : UserControl
{
    public RequestNoticeView()
    {
        AvaloniaXamlLoader.Load(this);
        var back = this.FindControl<Button>("BackToRequest")!;
        var dismiss = this.FindControl<Button>("DismissRequest")!;
        back.LostFocus += (_, _) =>
        {
            if (!back.IsVisible)
            {
                Dispatcher.UIThread.Post(() => dismiss.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
            }
        };
        dismiss.Click += (_, _) => this.FindAncestorOfType<AgentPageView>()?.GetVisualDescendants().OfType<TabStripItem>().FirstOrDefault(tab => tab.IsSelected)?.Focus(NavigationMethod.Tab);
    }
}
