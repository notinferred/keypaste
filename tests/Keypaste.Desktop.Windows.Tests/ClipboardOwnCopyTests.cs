using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Keypaste.Desktop.Clipboard;
using Xunit;

namespace Keypaste.Desktop.Windows.Tests;

/// <summary>Whether Windows says that the clipboard still holds keypaste's copy, asked of the real clipboard.</summary>
[Trait("Level", "Integration")]
public sealed class ClipboardOwnCopyTests
{
    private const string _secret = "SENTINEL-WINDOWS-COPY-6e20d9";
    private const uint _unicodeText = 13;
    private const uint _deviceIndependentBitmap = 8;
    private const uint _movable = 0x0002;

    [Fact]
    public Task A_paste_elsewhere_leaves_the_copy_keypastes() => OnClipboardAsync(async clipboard =>
    {
        // The first read makes Windows ask keypaste for the text, which by Microsoft's documentation raises the clipboard's sequence number.
        Assert.Equal(_secret, await Task.Run(PastedText));

        Assert.True(await clipboard.IsStillOursAsync());
    });

    [Fact]
    public Task Text_copied_since_is_not_keypastes() => OnClipboardAsync(async clipboard =>
    {
        Copy(_unicodeText, Encoding.Unicode.GetBytes("a shopping list\0"));

        Assert.False(await clipboard.IsStillOursAsync());
    });

    [Fact]
    public Task An_image_copied_since_is_not_keypastes() => OnClipboardAsync(async clipboard =>
    {
        // One white pixel: a 40-byte BITMAPINFOHEADER and four bytes of colour.
        var pixel = new byte[44];
        pixel[0] = 40;
        pixel[4] = pixel[8] = pixel[12] = 1;
        pixel[14] = 32;
        pixel.AsSpan(40).Fill(0xFF);
        Copy(_deviceIndependentBitmap, pixel);

        Assert.False(await clipboard.IsStillOursAsync());
    });

    [Fact]
    public Task A_clear_another_program_refuses_leaves_the_copy_keypastes_to_clear() => OnClipboardAsync(async clipboard =>
    {
        using (new HeldElsewhere())
        {
            Assert.False(await clipboard.TryClearAsync());
            Assert.True(await clipboard.IsStillOursAsync());

            Assert.False(await clipboard.TrySetPlainAsync("a note"));
            Assert.NotEqual(false, await clipboard.IsStillOursAsync());
            Assert.False(await clipboard.TryClearAsync());
        }

        Assert.True(await clipboard.TryClearAsync());
        Assert.False(await clipboard.IsStillOursAsync());
        Assert.Null(await Task.Run(PastedText));
    });

    [Fact]
    public Task A_clear_keeps_text_copied_since() => OnClipboardAsync(async clipboard =>
    {
        Copy(_unicodeText, Encoding.Unicode.GetBytes("a shopping list\0"));

        Assert.True(await clipboard.TryClearAsync());

        Assert.Equal("a shopping list", await Task.Run(PastedText));
    });

    private static Task OnClipboardAsync(Func<AvaloniaClipboard, Task> check)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has this clipboard.");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CI") == "true", "It replaces what the person running it has copied.");

        return AppUiThread.RunAsync(async () =>
        {
            var window = new Window { ShowActivated = false, ShowInTaskbar = false, Position = new PixelPoint(-32000, -32000) };
            var clipboard = new AvaloniaClipboard(window);
            try
            {
                Assert.True(await clipboard.TrySetSecretAsync(_secret));
                Assert.True(await clipboard.IsStillOursAsync());

                await check(clipboard);
            }
            finally
            {
                await clipboard.TryClearAsync();
                window.Close();
            }
        });
    }

    private static string? PastedText()
    {
        Open();
        try
        {
            var memory = GetClipboardData(_unicodeText);
            if (memory == 0)
            {
                return null;
            }

            var text = GlobalLock(memory);
            Check(text != 0);
            try
            {
                return Marshal.PtrToStringUni(text);
            }
            finally
            {
                GlobalUnlock(memory);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static void Copy(uint format, byte[] content)
    {
        Open();
        try
        {
            Check(EmptyClipboard());
            var memory = GlobalAlloc(_movable, (nuint)content.Length);
            Marshal.Copy(content, 0, GlobalLock(memory), content.Length);
            GlobalUnlock(memory);
            Check(SetClipboardData(format, memory) != 0);
        }
        finally
        {
            CloseClipboard();
        }
    }

    // Clipboard history and other programs open the clipboard for a moment after each copy.
    private static void Open() => Check(SpinWait.SpinUntil(() => OpenClipboard(0), TimeSpan.FromSeconds(5)));

    private static void Check(bool succeeded)
    {
        if (!succeeded)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>The clipboard held open by a window of another thread, which is how Windows tells programs apart here.</summary>
    private sealed class HeldElsewhere : IDisposable
    {
        private const nint _messageOnly = -3;

        private readonly ManualResetEventSlim _held = new();
        private readonly ManualResetEventSlim _done = new();
        private readonly Thread _thread;
        private bool _opened;

        internal HeldElsewhere()
        {
            _thread = new Thread(() =>
            {
                var window = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, _messageOnly, 0, 0, 0);
                _opened = window != 0 && SpinWait.SpinUntil(() => OpenClipboard(window), TimeSpan.FromSeconds(5));
                _held.Set();
                _done.Wait();

                if (_opened)
                {
                    CloseClipboard();
                }

                DestroyWindow(window);
            });
            _thread.Start();
            _held.Wait();
            Assert.True(_opened, "the clipboard could not be held");
        }

        public void Dispose()
        {
            _done.Set();
            _thread.Join();
            _held.Dispose();
            _done.Dispose();
        }
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint extended, string kind, string? name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GetClipboardData(uint format);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint SetClipboardData(uint format, nint memory);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GlobalAlloc(uint flags, nuint size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint memory);
}
