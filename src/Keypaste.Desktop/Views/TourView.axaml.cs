using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

/// <summary>The tour's cards, which take the keyboard as they open, on Next, so Escape skips and Return goes on, and give it back when they close.</summary>
internal sealed partial class TourView : UserControl
{
    private IInputElement? _returnTo;
    private TourViewModel? _tour;

    public TourView() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_tour is not null)
        {
            _tour.PropertyChanged -= OnPaged;
        }

        _tour = DataContext as TourViewModel;

        if (_tour is not null)
        {
            _tour.PropertyChanged += OnPaged;
            _returnTo ??= TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(FocusNext, DispatcherPriority.Loaded);
            return;
        }

        if (_returnTo is InputElement { IsEffectivelyVisible: true } returnTo)
        {
            returnTo.Focus(NavigationMethod.Tab);
        }

        _returnTo = null;
    }

    // Back is hidden on the first card, so the keyboard it held moves to Next rather than out of the dialog.
    private void OnPaged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TourViewModel.Index))
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (_tour is not null && !IsKeyboardFocusWithin)
                    {
                        FocusNext();
                    }
                },
                DispatcherPriority.Loaded);
        }
    }

    private void FocusNext() => this.FindControl<Button>("TourNext")?.Focus(NavigationMethod.Tab);
}
