using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Desktop.ViewModels.Generator;

namespace Keypaste.Desktop.Views.Generator;

/// <summary>Generate ▾ › History…: the vault's generator history, which takes the keyboard as it opens, so Escape closes it, and gives it back when it closes.</summary>
internal sealed partial class GeneratorHistoryView : UserControl
{
    private IInputElement? _returnTo;

    public GeneratorHistoryView() => AvaloniaXamlLoader.Load(this);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // Tab cycles to Close itself in an empty history. Refocusing the same button leaves its pointer focus unchanged.
        if (!e.Handled && e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
            DataContext is GeneratorHistoryViewModel { IsEmpty: true } &&
            e.Source is Button { Name: "CloseGeneratorHistory" } close && !close.Classes.Contains(":focus-visible"))
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            e.Handled = close.Focus(NavigationMethod.Tab, e.KeyModifiers);
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not null)
        {
            _returnTo ??= TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            // The keyboard's ring follows onto Close only when the keyboard was in use, as A17 draws the sheet with none.
            var byKeyboard = _returnTo is StyledElement { Classes: var classes } && classes.Contains(":focus-visible");
            Dispatcher.UIThread.Post(() => this.FindControl<Button>("CloseGeneratorHistory")?.Focus(byKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer), DispatcherPriority.Loaded);
            return;
        }

        if (_returnTo is InputElement { IsEffectivelyVisible: true } returnTo)
        {
            returnTo.Focus(NavigationMethod.Tab);
        }

        _returnTo = null;
    }
}
