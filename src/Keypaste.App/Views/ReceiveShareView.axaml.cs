using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

/// <summary>A share link opened in keypaste, over the screen it arrived on.</summary>
internal sealed partial class ReceiveShareView : UserControl
{
    public ReceiveShareView() => AvaloniaXamlLoader.Load(this);

    // The keyboard goes into the sheet as it opens, so that Return and Escape reach it.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is ReceiveShareViewModel)
        {
            Dispatcher.UIThread.Post(
                () => new Control?[] { this.FindControl<TextBox>("ReceiveLink"), this.FindControl<Button>("OpenReceived"), this.FindControl<Button>("CloseReceive") }
                    .FirstOrDefault(control => control is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })?.Focus(),
                DispatcherPriority.Loaded);
        }
    }
}
