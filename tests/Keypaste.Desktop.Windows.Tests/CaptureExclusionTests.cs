using System.Runtime.InteropServices;
using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Windows.Tests;

/// <summary>Hide keypaste from screen capture's call to Windows, on a real window, read back as Windows holds it.</summary>
[Trait("Level", "Unit")]
public sealed class CaptureExclusionTests
{
    private const uint _shown = 0x00;
    private const uint _leftOut = 0x11;

    [Fact]
    public void A_real_window_is_left_out_of_captures_and_let_back_in()
    {
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041), "Windows leaves a window out of captures from Windows 10 version 2004.");

        var window = CreateWindowExW(0, "STATIC", "keypaste capture test", 0, 0, 0, 100, 100, 0, 0, 0, 0);
        Assert.NotEqual(0, window);

        try
        {
            Assert.True(CaptureExclusion.SetAffinity(window, leftOut: true));
            Assert.True(GetWindowDisplayAffinity(window, out var leftOut));
            Assert.Equal(_leftOut, leftOut);

            Assert.True(CaptureExclusion.SetAffinity(window, leftOut: false));
            Assert.True(GetWindowDisplayAffinity(window, out var shown));
            Assert.Equal(_shown, shown);
        }
        finally
        {
            DestroyWindow(window);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
}
