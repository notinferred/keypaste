using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Mouse and keyboard delivered to a drawn window, which the platform routes to a control by
/// hit-testing and focus rather than a test raising events on the control it wants.
/// </summary>
internal static class WindowInput
{
    /// <summary>Runs the window's queued work, and waits for any save the window started, as a person waits for Saved.</summary>
    internal static void Drain()
    {
        HeadlessSession.AssertOnUIThread();
        Eventually.Holds(
            () =>
            {
                Dispatcher.UIThread.RunJobs();
                return AppVaultSession.WritingVaults.Count == 0;
            },
            TimeSpan.FromSeconds(30),
            () => $"a save the window started had not finished after 30 seconds: {string.Join(", ", AppVaultSession.WritingVaults)}");
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Draws until what asked for the window's next frame has run, which one drawing leaves waiting where the last is still on its way.</summary>
    internal static void NextFrame(TopLevel window)
    {
        var hasRun = false;
        window.RequestAnimationFrame(_ => hasRun = true);
        Eventually.Holds(
            () =>
            {
                DrawnFrame.AssertDrawn(window);
                Dispatcher.UIThread.RunJobs();
                return hasRun;
            },
            TimeSpan.FromSeconds(30),
            () => "the window drew no next frame");
    }

    /// <summary>Keeps the caret of <paramref name="field"/> from blinking, so a frame drawn late still has it. A text box is held before it has the keyboard.</summary>
    internal static void HoldCaret(Control field)
    {
        // The part that draws the caret, since keypaste's text box does not pass its own interval on to it.
        var drawn = field.GetSelfAndVisualDescendants().Single(part => part is TextPresenter or SecretEditor);
        drawn.SetValue(drawn is TextPresenter ? TextPresenter.CaretBlinkIntervalProperty : SecretEditor.CaretBlinkIntervalProperty, TimeSpan.Zero);
    }

    /// <summary>Scrolls <paramref name="control"/> into the window's view and draws, so it can be hit.</summary>
    internal static void Reveal(TopLevel window, Control control)
    {
        control.BringIntoView();
        Drain();
        DrawnFrame.AssertDrawn(window);
    }

    internal static void Hover(TopLevel window, Visual control)
    {
        DrawnFrame.AssertDrawn(window);
        window.MouseMove(Centre(window, control));
        Drain();
    }

    /// <summary>
    /// Moves the pointer onto <paramref name="control"/> where the window last drew it, running nothing queued first,
    /// so what is queued, such as a timeout, cannot take the control away before the pointer is on it.
    /// </summary>
    internal static void Rest(TopLevel window, Visual control) => window.MouseMove(Centre(window, control));

    internal static void Press(TopLevel window, Visual control) => Press(window, () => control);

    /// <summary>Presses what <paramref name="find"/> returns once the window has drawn, so queued work that replaced the control while it drew cannot leave the press where the old one was.</summary>
    internal static void Press(TopLevel window, Func<Visual> find)
    {
        DrawnFrame.AssertDrawn(window);
        window.MouseDown(Centre(window, find()), MouseButton.Left);
        Drain();
    }

    internal static void Release(TopLevel window, Visual control)
    {
        window.MouseUp(Centre(window, control), MouseButton.Left);
        Drain();
    }

    /// <summary>Moves the pointer off the window, so no control it rested on opens a tip on a timer.</summary>
    internal static void Leave(TopLevel window)
    {
        window.MouseMove(new Point(-1, -1));
        Drain();
    }

    /// <summary>A click the platform hit-tests: a press and a release at the centre of <paramref name="control"/>.</summary>
    internal static void Tap(TopLevel window, Visual control)
    {
        Press(window, control);
        Release(window, control);
    }

    /// <summary>A ⌘-click, or a Ctrl-click off macOS, at the centre of <paramref name="control"/>, as a person opens a link in the background.</summary>
    internal static void CommandTap(TopLevel window, Visual control)
    {
        var command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        DrawnFrame.AssertDrawn(window);
        window.MouseDown(Centre(window, control), MouseButton.Left, command);
        window.MouseUp(Centre(window, control), MouseButton.Left, command);
        Drain();
    }

    /// <summary>What the platform does when the window stops being the one in front.</summary>
    internal static void Deactivate(Window window)
    {
        Tell(window, "Deactivated");
        Drain();
    }

    /// <summary>What the platform does when a window comes to the front from another app: that window alone is told, since no other of keypaste's was in front.</summary>
    internal static void ActivateFromAnotherApp(Window window)
    {
        Tell(window, "Activated");
        Drain();
    }

    /// <summary>What the platform does when one of keypaste's windows comes in front of another, with a save perhaps still going.</summary>
    internal static void PutInFront(Window window, Window behind)
    {
        Tell(behind, "Deactivated");
        Tell(window, "Activated");
        Dispatcher.UIThread.RunJobs();
    }

    private static void Tell(Window window, string change)
    {
        var tell = (Action)typeof(Avalonia.Platform.IWindowBaseImpl)
            .GetProperty(change, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(window.PlatformImpl)!;
        tell();
    }

    /// <summary>Clicks <paramref name="field"/> to focus it.</summary>
    internal static void Click(TopLevel window, Control field)
    {
        Reveal(window, field);
        Press(window, field);
        Release(window, field);
        Assert.True(field.IsKeyboardFocusWithin, $"{field.Name} did not take focus from a click");
    }

    /// <summary>Types into whatever has focus, one keystroke per character.</summary>
    internal static void Type(TopLevel window, string text)
    {
        foreach (var c in text)
        {
            window.KeyTextInput(c.ToString());
        }

        Drain();
    }

    // A key whose press closed its window, as Return unlocking a card does, has no window left to release into. The release runs the window's
    // queued work before it delivers the key, so a close the press started on another thread can land there, after any check made first.
    internal static void ReleaseUnlessClosed(TopLevel window, PhysicalKey key)
    {
        try
        {
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
        }
        catch (ObjectDisposedException) when (window.PlatformImpl is null)
        {
        }
    }

    internal static void Enter(TopLevel window)
    {
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        ReleaseUnlessClosed(window, PhysicalKey.Enter);
        Drain();
    }

    internal static void Escape(TopLevel window)
    {
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        ReleaseUnlessClosed(window, PhysicalKey.Escape);
        Drain();
    }

    /// <summary>Presses Backspace <paramref name="times"/> times, which empties a field without the Escape its form would also take as Cancel.</summary>
    internal static void Backspace(TopLevel window, int times)
    {
        for (var press = 0; press < times; press++)
        {
            window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        }

        Drain();
    }

    private static Point Centre(TopLevel window, Visual control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("the control is not in the window");
}
