using Avalonia.Controls;
using Avalonia.Threading;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>Minimizing into the tray: only when chosen, after the minimize, and never while a request waits for the person.</summary>
/// <remarks>A real headless window whose state really changes, for the reason <see cref="MinimizeLockTests"/> gives.</remarks>
[Trait("Level", "UI")]
public sealed class MinimizeToTrayTests
{
    [Fact]
    public Task Minimizing_hides_the_window_when_the_setting_is_on() => HeadlessSession.On(() =>
    {
        var window = Shown();
        using var watch = new MinimizeToTray(window, () => true, () => false, window.Hide);

        Minimize(window);

        Assert.False(window.IsVisible);
        window.Close();
    });

    [Fact]
    public Task Minimizing_leaves_the_window_in_the_taskbar_when_the_setting_is_off() => HeadlessSession.On(() =>
    {
        var window = Shown();
        var enabled = false;
        using var watch = new MinimizeToTray(window, () => enabled, () => false, window.Hide);

        Minimize(window);

        Assert.True(window.IsVisible);
        Assert.Equal(WindowState.Minimized, window.WindowState);

        // Read at each minimize: the setting turned on holds at the next one.
        window.WindowState = WindowState.Normal;
        enabled = true;
        Minimize(window);

        Assert.False(window.IsVisible);
        window.Close();
    });

    [Fact]
    public Task A_waiting_request_keeps_the_window_where_the_person_can_find_it() => HeadlessSession.On(() =>
    {
        var window = Shown();
        var waits = true;
        using var watch = new MinimizeToTray(window, () => true, () => waits, window.Hide);

        Minimize(window);

        Assert.True(window.IsVisible);

        window.WindowState = WindowState.Normal;
        waits = false;
        Minimize(window);

        Assert.False(window.IsVisible);
        window.Close();
    });

    [Fact]
    public Task A_request_that_arrives_before_the_hide_runs_keeps_the_window() => HeadlessSession.On(() =>
    {
        var window = Shown();
        var waits = false;
        using var watch = new MinimizeToTray(window, () => true, () => waits, window.Hide);

        window.WindowState = WindowState.Minimized;
        waits = true;
        Dispatcher.UIThread.RunJobs();

        Assert.True(window.IsVisible);
        window.Close();
    });

    [Fact]
    public Task Nothing_hides_once_disposed() => HeadlessSession.On(() =>
    {
        var window = Shown();
        var watch = new MinimizeToTray(window, () => true, () => false, window.Hide);
        watch.Dispose();
        watch.Dispose();

        Minimize(window);

        Assert.True(window.IsVisible);
        window.Close();
    });

    private static Window Shown()
    {
        var window = new Window();
        window.Show();
        return window;
    }

    private static void Minimize(Window window)
    {
        window.WindowState = WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();
    }
}
