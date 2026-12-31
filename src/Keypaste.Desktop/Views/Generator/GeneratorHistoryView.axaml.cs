using System.ComponentModel;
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
    private GeneratorHistoryViewModel? _history;

    public GeneratorHistoryView() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_history is not null)
        {
            _history.PropertyChanged -= OnHistoryChanged;
        }

        _history = DataContext as GeneratorHistoryViewModel;
        if (_history is not null)
        {
            _history.PropertyChanged += OnHistoryChanged;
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

    private void OnHistoryChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The question goes away before the save removes Clear history.
        if (e.PropertyName == nameof(GeneratorHistoryViewModel.IsConfirmingClear)
            || (e.PropertyName == nameof(GeneratorHistoryViewModel.IsEmpty) && _history is { IsEmpty: true }))
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_history is { } history && history == sender)
                {
                    var button = this.FindControl<Button>(history.IsConfirmingClear ? "CancelClearHistory" : "ClearGeneratorHistory");
                    if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
                    {
                        button = this.FindControl<Button>("CloseGeneratorHistory");
                    }

                    button?.Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        }
    }
}
