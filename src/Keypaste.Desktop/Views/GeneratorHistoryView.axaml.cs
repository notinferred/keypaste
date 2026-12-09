using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Keypaste.Desktop.Views;

/// <summary>Generate ▾ › History…: the vault's generator history, which takes the keyboard as it opens, so Escape closes it, and gives it back when it closes.</summary>
internal sealed partial class GeneratorHistoryView : UserControl
{
    private IInputElement? _returnTo;

    public GeneratorHistoryView() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not null)
        {
            _returnTo ??= TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() => this.FindControl<Button>("CloseGeneratorHistory")?.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
            return;
        }

        if (_returnTo is InputElement { IsEffectivelyVisible: true } returnTo)
        {
            returnTo.Focus(NavigationMethod.Tab);
        }

        _returnTo = null;
    }
}
