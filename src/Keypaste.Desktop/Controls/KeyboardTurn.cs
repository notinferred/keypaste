using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Moves the keyboard in a part of a window only while that window has it, and otherwise once it is in front again. Focus is one for the
/// whole app, so moving it from behind would take the keys typed into the window in front, such as an agent's card.
/// </summary>
/// <param name="part">The part, in the window whose turn it waits for.</param>
internal sealed class KeyboardTurn(Visual part)
{
    private Window? _window;
    private Action? _move;

    // A window in front may have nothing focused, as a card opens, so the focus alone doesn't say whose the keyboard is.
    private bool IsHere =>
        HeldKeys.WindowOf(part) is not { } window
        || (window.IsActive && (window.FocusManager?.GetFocusedElement() is not Visual focused || HeldKeys.WindowOf(focused) is not { } holder || holder == window));

    /// <summary>Runs <paramref name="move"/> now or in the window's turn, in place of a move still waiting for it.</summary>
    internal void Take(Action move)
    {
        Forget();

        if (IsHere)
        {
            move();
        }
        else if (HeldKeys.WindowOf(part) is { } window)
        {
            (_window, _move) = (window, move);
            window.Activated += OnActivated;
        }
    }

    /// <summary>Drops a move still waiting for its turn.</summary>
    internal void Forget()
    {
        if (_window is { } window)
        {
            window.Activated -= OnActivated;
        }

        (_window, _move) = (null, null);
    }

    // After the window gives back the focus it remembers.
    private void OnActivated(object? sender, EventArgs e) => Dispatcher.UIThread.Post(
        () =>
        {
            if (_move is { } move)
            {
                Take(move);
            }
        },
        DispatcherPriority.Input);
}
