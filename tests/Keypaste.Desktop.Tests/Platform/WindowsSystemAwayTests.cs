using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>Windows's suspend and session lock, as the messages Windows sends keypaste's window.</summary>
[Trait("Level", "Unit")]
public sealed class WindowsSystemAwayTests
{
    [Theory]
    [InlineData(0x0218, 0x4, 1, 0)]
    [InlineData(0x0218, 0x12, 1, 0)]
    [InlineData(0x0218, 0xA, 0, 0)]
    [InlineData(0x02B1, 0x7, 0, 1)]
    [InlineData(0x02B1, 0x8, 0, 0)]
    public void Each_message_means_what_Windows_says(uint message, int what, int slept, int locked)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("The messages are Windows's.");
            return;
        }

        var sleeps = 0;
        var locks = 0;
        using var away = new WindowsSystemAway();
        away.Sleeping += () =>
        {
            sleeps++;
            return Task.CompletedTask;
        };
        away.ScreenLocked += () => locks++;
        away.Start();
        Assert.Equal((true, true), (away.TellsSleep, away.TellsScreenLock));

        _ = SendMessage(away.Window, message, what, 0);

        Assert.Equal((slept, locked), (sleeps, locks));
    }

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendMessage(IntPtr window, uint message, nint wParam, nint lParam);
}
