using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Agents;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>Waiting for you. A line that goes while it holds the keyboard gives it to the one that takes its place, and the last one to <see cref="Instead"/>.</summary>
internal sealed partial class WaitingForYouView : UserControl
{
    private readonly KeyboardTurn _turn;
    private WaitingForYouViewModel? _list;
    private HeldKeyboard? _held;

    public WaitingForYouView()
    {
        AvaloniaXamlLoader.Load(this);
        _turn = new KeyboardTurn(this);
        AddHandler(GotFocusEvent, OnGotFocus);
        AddHandler(LostFocusEvent, OnLostFocus);
        DataContextChanged += (_, _) => Follow(DataContext as WaitingForYouViewModel);

        // The list outlives this view, which is made again each time Agents opens.
        AttachedToVisualTree += (_, _) => Follow(DataContext as WaitingForYouViewModel);
        DetachedFromVisualTree += (_, _) =>
        {
            Follow(null);
            _turn.Forget();
        };
    }

    /// <summary>What has the keyboard once the last line that held it is gone.</summary>
    internal Func<Control?>? Instead { get; set; }

    private void Follow(WaitingForYouViewModel? list)
    {
        _list?.Changing -= OnChanging;
        _list = list;
        _list?.Changing += OnChanging;
    }

    // The card an opened line brings up takes the keyboard to its own window, so what held it here is kept until it moves on in this one.
    private void OnGotFocus(object? sender, FocusChangedEventArgs e) => _held = HeldKeyboard.In(this) ?? _held;

    private void OnLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.NewFocusedElement is Visual next && HeldKeys.WindowOf(next) == HeldKeys.WindowOf(this) && !this.IsVisualAncestorOf(next))
        {
            _held = null;
        }
    }

    private void OnChanging()
    {
        if (_held is not { } held)
        {
            return;
        }

        var at = Math.Max(Stops().IndexOf(held.Control), 0);

        Dispatcher.UIThread.Post(
            () =>
            {
                var stops = Stops();

                if (stops.Count == 0)
                {
                    _held = null;
                    _turn.Take(() => held.GiveTo(Instead?.Invoke()));
                }
                else if (!stops.Contains(held.Control))
                {
                    _turn.Take(() => held.GiveTo(stops[Math.Min(at, stops.Count - 1)]));
                }
            },
            DispatcherPriority.Loaded);
    }

    private List<Control> Stops() => [.. this.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible)];
}
