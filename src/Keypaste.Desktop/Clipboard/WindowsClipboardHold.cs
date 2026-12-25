using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Keypaste.Desktop.Clipboard;

/// <summary>Windows' clipboard, opened. Windows gives it to one thread at a time, which has to be the one that closes it.</summary>
internal sealed class WindowsClipboardHold : IClipboardHold
{
    private const int _tries = 10;

    private WindowsClipboardHold()
    {
    }

    /// <summary>Opens the clipboard, trying for about a second while another program has it.</summary>
    /// <param name="window">Whose hold it is. Windows lets two programs that name no window open the clipboard at once.</param>
    /// <returns>The hold, or null when the other program kept it.</returns>
    internal static async Task<IClipboardHold?> TryAsync(nint window)
    {
        for (var tried = 1; !OpenClipboard(window); tried++)
        {
            if (tried == _tries)
            {
                return null;
            }

            await Task.Delay(100).ConfigureAwait(true);
        }

        return new WindowsClipboardHold();
    }

    /// <inheritdoc/>
    public void Empty()
    {
        if (!EmptyClipboard())
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    public void Dispose() => CloseClipboard();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint window);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();
}
