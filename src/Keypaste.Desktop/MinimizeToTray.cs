using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop;

/// <summary>
/// Hides a minimized window into the tray, when the person asked for that, unless an agent's prompt or a request waiting to unlock is waiting.
/// </summary>
/// <remarks>
/// The setting and the waiting requests are read at each minimize, as <see cref="MinimizeLock"/> reads its own, so a change
/// in Settings holds at the next minimize. The hide runs after the minimize finishes, never inside the system's own resize.
/// </remarks>
internal sealed class MinimizeToTray : IDisposable
{
    private readonly Window _window;
    private readonly Func<bool> _enabled;
    private readonly Func<bool> _requestWaits;
    private readonly Action _hide;

    private bool _disposed;

    /// <param name="window">The window whose state to follow.</param>
    /// <param name="enabled">Whether minimizing goes to the tray, asked each time.</param>
    /// <param name="requestWaits">Whether a request waits for the person, which keeps the window where they can find it.</param>
    /// <param name="hide">What hiding the window into the tray is.</param>
    /// <exception cref="ArgumentNullException">Any argument is null.</exception>
    internal MinimizeToTray(Window window, Func<bool> enabled, Func<bool> requestWaits, Action hide)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(enabled);
        ArgumentNullException.ThrowIfNull(requestWaits);
        ArgumentNullException.ThrowIfNull(hide);

        _window = window;
        _enabled = enabled;
        _requestWaits = requestWaits;
        _hide = hide;

        _window.PropertyChanged += OnWindowPropertyChanged;
    }

    /// <summary>Stops watching. Doing it twice is not an error.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _window.PropertyChanged -= OnWindowPropertyChanged;
    }

    private bool Hides => !_disposed && _window.WindowState == WindowState.Minimized && _enabled() && !_requestWaits();

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty || e.GetNewValue<WindowState>() is not WindowState.Minimized || !Hides)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (Hides)
            {
                _hide();
            }
        });
    }
}
