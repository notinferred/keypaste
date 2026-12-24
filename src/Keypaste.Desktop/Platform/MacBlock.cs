using System.Runtime.InteropServices;

namespace Keypaste.Desktop.Platform;

/// <summary>The Objective-C block an answer from macOS comes back through.</summary>
internal static class MacBlock
{
    private const int _isGlobal = 1 << 28;

    /// <summary>A block with no captures, which Block_copy and Block_release leave alone; it lives as long as the process.</summary>
    /// <param name="invoke">The function it calls, whose first argument is the block.</param>
    internal static nint Of(nint invoke)
    {
        var descriptor = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(descriptor, 0, 0);
        Marshal.WriteIntPtr(descriptor, IntPtr.Size, 4 * IntPtr.Size);

        var block = Marshal.AllocHGlobal(4 * IntPtr.Size);
        Marshal.WriteIntPtr(block, 0, NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteGlobalBlock"));
        Marshal.WriteInt32(block, IntPtr.Size, _isGlobal);
        Marshal.WriteInt32(block, IntPtr.Size + sizeof(int), 0);
        Marshal.WriteIntPtr(block, 2 * IntPtr.Size, invoke);
        Marshal.WriteIntPtr(block, 3 * IntPtr.Size, descriptor);
        return block;
    }
}
