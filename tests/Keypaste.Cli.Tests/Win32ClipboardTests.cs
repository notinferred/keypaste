using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Keypaste.Cli.Clipboard;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>What Windows itself answers about a copy. It replaces what is on the clipboard, so it runs only on a CI runner.</summary>
[Trait("Level", "Integration")]
[SupportedOSPlatform("windows")]
public sealed class Win32ClipboardTests
{
    private const uint _cfDib = 8;
    private const uint _cfUnicodeText = 13;
    private const string _secret = "sk_live_the_secret";

    [Fact]
    public void A_copy_is_ours_until_it_is_cleared_and_pasting_it_changes_nothing()
    {
        var clipboard = Copied();
        Assert.True(clipboard.IsStillOurs());

        // Another process pastes it, once as the text keypaste wrote and once as text Windows converts on demand.
        Assert.Equal(_secret, PowerShell("[Console]::Out.Write((Get-Clipboard -Raw))"));
        Assert.Equal(_secret, PowerShell("Add-Type -AssemblyName System.Windows.Forms; [Console]::Out.Write([Windows.Forms.Clipboard]::GetText([Windows.Forms.TextDataFormat]::Text))"));
        Assert.True(clipboard.IsStillOurs());

        Assert.Equal(ClipboardStatus.Ok, clipboard.TryClear(out _));
        Assert.False(clipboard.IsStillOurs());
        Assert.Equal(string.Empty, PowerShell("[Console]::Out.Write((Get-Clipboard -Raw))"));
    }

    [Fact]
    public void An_image_other_text_or_the_same_text_copied_since_is_not_ours()
    {
        // A one-pixel bitmap: its 40-byte header, then the pixel.
        byte[] image = [40, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 32, 0, .. new byte[24], 1, 2, 3, 4];

        foreach (var (format, data) in new[]
        {
            (_cfDib, image),
            (_cfUnicodeText, Encoding.Unicode.GetBytes("something else\0")),
            (_cfUnicodeText, Encoding.Unicode.GetBytes(_secret + '\0')),
        })
        {
            var clipboard = Copied();
            var other = Win32();
            Assert.True(other.Open());
            Assert.True(other.Empty());
            Assert.True(other.SetData(format, data));
            other.Close();

            Assert.False(clipboard.IsStillOurs());
        }
    }

    [Fact]
    public void Of_two_copies_only_the_later_is_ours()
    {
        var first = Copied();
        var second = Copied();

        Assert.False(first.IsStillOurs());
        Assert.True(second.IsStillOurs());
    }

    private static WindowsClipboard Copied()
    {
        var clipboard = new WindowsClipboard(Win32());
        Assert.Equal(ClipboardStatus.Ok, clipboard.TrySet(_secret, clearedLater: true, out _));
        return clipboard;
    }

    private static Win32Clipboard Win32()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Assert.Skip("It replaces what is on the Windows clipboard, so only a CI runner's is used.");
        }

        return new Win32Clipboard();
    }

    private static string PowerShell(string script)
    {
        using var process = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-STA", "-Command", script])
        {
            RedirectStandardOutput = true,
        })!;
        var said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return said;
    }
}
