using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;

namespace Keypaste.Desktop;

/// <summary>
/// The window's chords, read from <see cref="AppCommands"/>: a chord runs the command whose key it is, with exactly
/// its modifiers, while that command can run.
/// </summary>
/// <remarks>
/// Handled at the window, on the tunnelling pass, so a focused list or text field cannot eat them first; a text
/// field's own Copy, Paste and Undo are left to it. Exact modifiers matter: Windows reports AltGr as Ctrl+Alt, so a
/// chord with an extra modifier is a character being typed. <c>Ctrl/Cmd+L</c> is the honest counterweight to a
/// five-minute idle timeout: a default that short is only defensible when locking now is one keystroke.
/// </remarks>
internal sealed class Shortcuts : IDisposable
{
    private readonly Window _window;
    private readonly AppCommands _commands;
    private KeyGesture? _spent;
    private bool _disposed;

    /// <summary>Binds the chords of <paramref name="commands"/> to a window.</summary>
    internal Shortcuts(Window window, AppCommands commands)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(commands);

        _window = window;
        _commands = commands;
        _window.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        _window.AddHandler(InputElement.KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        _window.Deactivated += OnDeactivated;
    }

    /// <summary>Binds the chords of the commands that reach the session, the unlock screen and the shell alone.</summary>
    /// <param name="window">The window a person types into.</param>
    /// <param name="session">The session <c>Ctrl/Cmd+L</c> locks.</param>
    /// <param name="unlock">The unlock screen, while it is showing.</param>
    /// <param name="shell">The unlocked shell, while it is showing.</param>
    /// <param name="isInGenerator">Whether the generator's window has the keyboard.</param>
    internal Shortcuts(
        Window window,
        AppVaultSession session,
        Func<UnlockViewModel?> unlock,
        Func<ShellViewModel?> shell,
        Func<bool>? isInGenerator = null)
        : this(window, new AppCommands(new AppCommandHost { Session = session, Unlock = unlock, Shell = shell, Window = () => window, IsInGenerator = isInGenerator }))
    {
    }

    /// <summary>The commands whose chords these are.</summary>
    internal AppCommands Commands => _commands;

    /// <summary>Unbinds. Doing it twice is not an error.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _window.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        _window.RemoveHandler(InputElement.KeyUpEvent, OnKeyUp);
        _window.Deactivated -= OnDeactivated;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Handled too, so what has the keyboard doesn't take the repeat.
        if (_spent is { } spent && spent.Key == e.Key && spent.KeyModifiers == e.KeyModifiers)
        {
            e.Handled = true;
            return;
        }

        if (_commands.ForChord(e.Key, e.KeyModifiers) is { } command)
        {
            _spent = command.OncePerPress ? new KeyGesture(e.Key, e.KeyModifiers) : null;
            command.Run();
            e.Handled = true;
        }
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (_spent?.Key == e.Key)
        {
            _spent = null;
        }
    }

    // The release of a key held as the window lost the keyboard goes elsewhere.
    private void OnDeactivated(object? sender, EventArgs e) => _spent = null;
}
