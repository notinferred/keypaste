using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Windows.Tests;

/// <summary>Checks which requests Windows accepts and which display affinity it stores.</summary>
[Trait("Level", "Integration")]
public sealed class CaptureExclusionTests
{
    private const uint _shown = 0x00;
    private const uint _leftOut = 0x11;
    private const uint _wsExLayered = 0x00080000;
    private const uint _wsChild = 0x40000000;

    [Fact]
    public void Windows_stores_the_affinity_on_a_layered_window_and_refuses_a_child_window()
    {
        Assert.SkipUnless(CaptureExclusion.IsOffered, "Display affinity 0x11 requires Windows 10 version 2004 or later.");

        // GetWindowDisplayAffinity requires a layered window and desktop composition.
        var window = CreateWindowExW(_wsExLayered, "STATIC", "keypaste capture test", 0, 0, 0, 100, 100, 0, 0, 0, 0);
        Assert.NotEqual(0, window);

        try
        {
            var child = CreateWindowExW(0, "STATIC", string.Empty, _wsChild, 0, 0, 20, 20, window, 0, 0, 0);
            Assert.NotEqual(0, child);
            Assert.False(CaptureExclusion.SetAffinity(child, leftOut: true));

            Assert.True(CaptureExclusion.SetAffinity(window, leftOut: true), LastError());
            Assert.True(GetWindowDisplayAffinity(window, out var leftOut), LastError());
            Assert.Equal(_leftOut, leftOut);

            Assert.True(CaptureExclusion.SetAffinity(window, leftOut: false), LastError());
            Assert.True(GetWindowDisplayAffinity(window, out var shown), LastError());
            Assert.Equal(_shown, shown);
        }
        finally
        {
            DestroyWindow(window);
        }
    }

    [Fact]
    public async Task Windows_accepts_requests_for_the_app_window_and_a_separate_popup()
    {
        Assert.SkipUnless(CaptureExclusion.IsOffered, "Display affinity 0x11 requires Windows 10 version 2004 or later.");

        // Avalonia's Windows platform starts on an STA thread, once per process.
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ui = new Thread(() =>
        {
            try
            {
                CheckAppWindows();
                finished.SetResult();
            }
            catch (Exception failure)
            {
                finished.SetException(failure);
            }
        })
        {
            IsBackground = true,
        };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private static void CheckAppWindows()
    {
        Keypaste.Desktop.Program.BuildAvaloniaApp().SetupWithoutStarting();
        using var app = Assert.IsType<App>(Application.Current);
        var home = Directory.CreateTempSubdirectory();
        try
        {
            var preferences = new DesktopPreferences(home.FullName);
            Assert.Null(preferences.Update(settings => settings with { HideFromCapture = true }));
            var accepted = new Dictionary<TopLevel, bool>();
            using var exclusion = new CaptureExclusion(preferences, (root, hide) =>
            {
                var applied = CaptureExclusion.OnWindows(root, hide);
                Assert.True(applied, "Windows refused a request for " + root.GetType().Name);
                accepted[root] = hide;
                return applied;
            }, refused => Assert.Null(refused));
            var window = new MainWindow
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(-32000, -32000),
            };
            var popup = new Popup { Child = new Border { Width = 40, Height = 40 }, PlacementTarget = window };
            window.FindControl<ContentControl>("Root")!.Content = popup;
            try
            {
                window.Show();
                popup.IsOpen = true;
                Dispatcher.UIThread.RunJobs();
                Assert.False(popup.IsUsingOverlayLayer);
                var root = Assert.IsType<PopupRoot>(TopLevel.GetTopLevel(popup.Child));
                Assert.NotEqual(window.TryGetPlatformHandle()!.Handle, root.TryGetPlatformHandle()!.Handle);
                Assert.True(accepted[window]);
                Assert.True(accepted[root]);

                Assert.Null(preferences.Update(settings => settings with { HideFromCapture = false }));
                Assert.False(accepted[window]);
                Assert.False(accepted[root]);
            }
            finally
            {
                popup.IsOpen = false;
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Empty(exclusion.Windows);
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    private static string LastError() => FormattableString.Invariant($"Windows error {Marshal.GetLastPInvokeError()}");

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
}
