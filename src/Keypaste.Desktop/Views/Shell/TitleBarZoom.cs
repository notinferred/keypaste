using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Views.Search;

namespace Keypaste.Desktop.Views.Shell;

/// <summary>
/// Keeps a double-click on the title bar the bar's own. It resizes the window, which moves the search under a pointer that stayed where it was.
/// Until the pointer moves, a key is pressed, the window loses the keyboard or something else resizes it, presses there on the search still
/// belong to the bar: a double-click puts the window back and a single one does nothing. A button under the pointer takes its click as always.
/// </summary>
internal sealed class TitleBarZoom
{
    /// <summary>How far the pointer may drift and still be where the double-click left it, as a resting hand moves it.</summary>
    private const double _drift = 4;

    private const uint _titleBarDoubleClick = 0x00A3;
    private const nint _onCaption = 2;

    private readonly Window _window;

    // The last press on the bar while the pointer stays there, and whether the window has been resized since.
    private Press? _onBar;
    private bool _hasResized;

    // The one whose double-click resized the window, while presses there are still the bar's.
    private Press? _zoomed;

    // A double-click whose own resizes are still arriving.
    private bool _settles;

    // A press kept from the search, whose release is kept from it too, since a touch takes the keyboard only there.
    private IPointer? _kept;

    /// <param name="window">The window whose bar it is.</param>
    internal TitleBarZoom(Window window)
    {
        _window = window;
        window.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.KeyDownEvent, (_, _) => Leave(), RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Deactivated += (_, _) => Leave();
        window.PropertyChanged += (_, change) =>
        {
            // By its size, since macOS's Fill resizes a window that never says it is maximized.
            if (change.Property == TopLevel.ClientSizeProperty)
            {
                OnResized();
            }
        };

        // Windows handles a press on the bar itself, so no pointer event tells of it.
        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWndProcHookCallback(window, OnWindowsMessage);
        }
    }

    private void OnResized()
    {
        if (_onBar is not null)
        {
            _hasResized = true;
        }
        else if (!_settles)
        {
            Leave();
        }
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        var place = e.GetPosition(_window);
        var isLeft = e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed;
        var isSecond = e.ClickCount % 2 == 0;

        // On a Mac the second press of the double-click that resized the window comes only after it has, on whatever is there by then.
        if (_onBar is { } bar && _hasResized && isLeft && isSecond && IsAt(bar, place, e.Pointer))
        {
            Zoomed(bar);
            Keep(e);
            return;
        }

        if (_zoomed is { } zoomed && isLeft && IsOnSearch(e.Source) && IsAt(zoomed, place, e.Pointer))
        {
            Keep(e);

            if (isSecond)
            {
                Leave();
                PutBack(zoomed);
            }

            return;
        }

        Leave();
        _onBar = isLeft && !isSecond && IsOnBar(e.Source) ? PressAt(_window.PointToScreen(place), place) : null;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (ReferenceEquals(_kept, e.Pointer))
        {
            _kept = null;
            e.Handled = true;
        }
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if ((_zoomed ?? _onBar) is { } press && !IsAt(press, e.GetPosition(_window), e.Pointer))
        {
            Leave();
        }
    }

    private void Keep(PointerPressedEventArgs e)
    {
        _kept = e.Pointer;
        e.Handled = true;
    }

    private void Zoomed(Press press)
    {
        Leave();
        _zoomed = press;
        Settle();
    }

    private void Settle()
    {
        _settles = true;
        Dispatcher.UIThread.Post(() => _settles = false, DispatcherPriority.Background);
    }

    private static bool IsOnBar(object? source) =>
        source is Visual visual && WindowDecorationProperties.GetElementRole(visual) == WindowDecorationsElementRole.TitleBar;

    private static bool IsOnSearch(object? source) =>
        source is Visual visual && visual.FindAncestorOfType<SearchBarView>(includeSelf: true) is not null && visual.FindAncestorOfType<Button>(includeSelf: true) is null;

    private void PutBack(Press press)
    {
        if (press.State == WindowState.Maximized || _window.WindowState == WindowState.Maximized)
        {
            _window.WindowState = press.State;
        }
        else
        {
            _window.Position = press.Corner;
            (_window.Width, _window.Height) = (press.Size.Width, press.Size.Height);
        }
    }

    private Press PressAt(PixelPoint screen, Point place) => new(screen, place, _window.WindowState, _window.Position, _window.ClientSize);

    // On a Mac an event sent as the window resizes is still counted from its corner before.
    private bool IsAt(Press press, Point place, IPointer pointer)
    {
        // A finger lands a little off each time, by as much as the system still takes for a double tap.
        var near = pointer.Type == PointerType.Mouse ? _drift : Math.Max(_drift, (_window.GetPlatformSettings()?.GetDoubleTapSize(pointer.Type).Width ?? 0) / 2);
        var screen = _window.PointToScreen(place);
        var (moved, drift) = (screen - press.Screen, near * _window.DesktopScaling);
        return Math.Max(Math.Abs(moved.X), Math.Abs(moved.Y)) <= drift
            || Math.Max(Math.Abs(place.X - press.Place.X), Math.Abs(place.Y - press.Place.Y)) <= near;
    }

    private void Leave() => (_onBar, _hasResized, _zoomed) = (null, false, null);

    private nint OnWindowsMessage(nint window, uint message, nint word, nint place, ref bool handled)
    {
        if (message == _titleBarDoubleClick && word == _onCaption)
        {
            var screen = new PixelPoint((short)(place & 0xFFFF), (short)((place >> 16) & 0xFFFF));
            Leave();
            var press = PressAt(screen, _window.PointToClient(screen));
            _onBar = press;

            // Windows resizes the window before it takes another message, or its bar isn't set to.
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_onBar, press))
                {
                    if (_hasResized)
                    {
                        Zoomed(press);
                    }
                    else
                    {
                        Leave();
                    }
                }
            }, DispatcherPriority.Background);
        }

        return 0;
    }

    // Where a press was, on the screen and in the window, and the window's place as it came.
    private sealed record Press(PixelPoint Screen, Point Place, WindowState State, PixelPoint Corner, Size Size);
}
