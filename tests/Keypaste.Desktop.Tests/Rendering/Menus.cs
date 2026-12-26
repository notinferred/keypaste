using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>A button's menu, which is drawn in a window of its own beside the one that holds the button.</summary>
internal static class Menus
{
    /// <summary>Opens the button's menu as pressing it does, and gives back the menu and the window it is drawn in.</summary>
    internal static (MenuFlyout Menu, TopLevel Drawn) Open(Button button)
    {
        var menu = (MenuFlyout)button.Flyout!;
        menu.ShowAt(button);
        WindowInput.Drain();
        return (menu, Drawn(menu));
    }

    /// <summary>The open menu's rows as drawn, whether written out or made from a list.</summary>
    internal static IEnumerable<MenuItem> Rows(MenuFlyout menu) => Drawn(menu).GetVisualDescendants().OfType<MenuItem>();

    internal static MenuItem Item(MenuFlyout menu, string name) => menu.Items.OfType<MenuItem>().Single(item => item.Name == name);

    /// <summary>Chooses a row as a click does, which closes the menu.</summary>
    internal static void Choose(MenuFlyout menu, MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        WindowInput.Drain();
        WaitOutTheExit(menu);
    }

    /// <summary>Lets a menu that fades as it leaves finish: its fade starts at a render tick and runs on the clock's real time.</summary>
    internal static void WaitOutTheExit(MenuFlyout menu)
    {
        for (var tick = 0; tick < 20 && menu.IsOpen; tick++)
        {
            Tick(Keypaste.Desktop.Controls.MenuMotion.Leaving / 2);
        }
    }

    /// <summary>Lets a menu that grows in finish: its entrance starts at a render tick and runs on the clock's real time.</summary>
    internal static void WaitOutTheEntrance()
    {
        Tick(TimeSpan.Zero);
        Tick(Keypaste.Desktop.Controls.MenuMotion.Entering * 2);
    }

    private static void Tick(TimeSpan after)
    {
        Thread.Sleep(after);
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        WindowInput.Drain();
    }

    /// <summary>What the open menu draws, for where it sits.</summary>
    internal static Control Presenter(PopupFlyoutBase menu) => Popup(menu).Child!;

    // Avalonia keeps a flyout's popup to itself; the rows a list makes are reached only through it.
    internal static TopLevel Drawn(MenuFlyout menu) => TopLevel.GetTopLevel(Popup(menu).Child)!;

    private static Popup Popup(PopupFlyoutBase menu) =>
        (Popup)typeof(PopupFlyoutBase).GetProperty("Popup", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(menu)!;
}

/// <summary>Menus' motion on frames the test hands out, and with Reduce motion as the test says, whatever the runner's clock or its system setting.</summary>
internal sealed class DrivenMenuMotion : IDisposable
{
    private readonly List<Action<TimeSpan>> _waiting = [];
    private TimeSpan _now;

    internal DrivenMenuMotion(bool reduced)
    {
        Keypaste.Desktop.Controls.MenuMotion.RequestFrame = (_, frame) => _waiting.Add(frame);
        Keypaste.Desktop.Controls.MenuMotion.ReducesMotion = () => reduced;
    }

    /// <summary>Has each menu's motion end ahead of all else that waits, as on a computer too slow to draw it.</summary>
    internal static DrivenMenuMotion OverAtOnce()
    {
        var driven = new DrivenMenuMotion(reduced: false);
        Keypaste.Desktop.Controls.MenuMotion.RequestFrame = (_, frame) => Dispatcher.UIThread.Post(() => frame(driven._now += Keypaste.Desktop.Controls.MenuMotion.Entering), DispatcherPriority.Send);
        return driven;
    }

    /// <summary>Draws a frame now, which starts what began since the last one, then another <paramref name="by"/> later.</summary>
    internal void Advance(TimeSpan by)
    {
        Frame();
        _now += by;
        Frame();
        WindowInput.Drain();
    }

    public void Dispose()
    {
        Keypaste.Desktop.Controls.MenuMotion.RequestFrame = (window, frame) => window.RequestAnimationFrame(frame);
        Keypaste.Desktop.Controls.MenuMotion.ReducesMotion = () => ReducedMotion.IsAsked;
    }

    private void Frame()
    {
        var due = _waiting.ToList();
        _waiting.Clear();
        due.ForEach(frame => frame(_now));
    }
}
