using System.ComponentModel;
using Avalonia.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels.Generator;

namespace Keypaste.Desktop.Views.Generator;

/// <summary>Shows the one generator in a window of its own while it is open: over the app's window where the app asked and its window is in view, over the browser for a page, else alone.</summary>
internal sealed class GeneratorWindows : IDisposable
{
    private readonly Generators _generators;
    private readonly Func<Window?> _app;
    private readonly Action<GeneratorWindow>? _made;
    private readonly IWindowKeyboard? _keyboard;

    /// <param name="generators">What is open.</param>
    /// <param name="app">The app's window.</param>
    /// <param name="made">Told of each window before it shows.</param>
    /// <param name="keyboard">Gives a window over a browser the keyboard and hands it back.</param>
    internal GeneratorWindows(Generators generators, Func<Window?> app, Action<GeneratorWindow>? made = null, IWindowKeyboard? keyboard = null)
    {
        ArgumentNullException.ThrowIfNull(generators);
        ArgumentNullException.ThrowIfNull(app);

        (_generators, _app, _made, _keyboard) = (generators, app, made, keyboard);
        generators.PropertyChanged += OnShown;
        generators.CameForward += ComeForward;
    }

    /// <summary>The window while it is open.</summary>
    internal GeneratorWindow? Window { get; private set; }

    /// <summary>Whether it is open and has the keyboard.</summary>
    internal bool IsInFront => Window is { IsActive: true };

    public void Dispose()
    {
        _generators.PropertyChanged -= OnShown;
        _generators.CameForward -= ComeForward;
        Window?.Close();
        Window = null;
    }

    private void ComeForward() => Window?.Activate();

    private void OnShown(object? sender, PropertyChangedEventArgs e)
    {
        var before = Window;
        Window = null;
        before?.Close();

        if (_generators.Shown is not { } shown)
        {
            return;
        }

        if (shown.Page is not null && _keyboard is { } keyboard)
        {
            Window = keyboard.Create(() => new GeneratorWindow(shown));
            _made?.Invoke(Window);
            Window.OpenOverBrowser(keyboard);
            return;
        }

        Window = new GeneratorWindow(shown);
        _made?.Invoke(Window);
        Window.Open(shown.IsOverApp && _app() is { IsVisible: true, WindowState: not WindowState.Minimized } app ? app : null);
    }
}
