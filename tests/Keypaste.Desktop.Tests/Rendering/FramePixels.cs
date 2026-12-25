using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>Reads a frame in premultiplied BGRA, keeping a single managed row while the bitmap is locked.</summary>
internal readonly ref struct FramePixels
{
    private readonly ILockedFramebuffer _buffer;
    private readonly byte[] _row;

    private FramePixels(ILockedFramebuffer buffer)
    {
        _buffer = buffer;
        _row = new byte[buffer.Size.Width * 4];
    }

    internal static T Read<T>(Bitmap bitmap, Func<FramePixels, T> inspect)
    {
        using var copy = new WriteableBitmap(bitmap.PixelSize, bitmap.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var buffer = copy.Lock();
        bitmap.CopyPixels(buffer);
        return inspect(new FramePixels(buffer));
    }

    /// <summary>Valid until the next row is read. The stride can include padding at the end of a row.</summary>
    internal ReadOnlySpan<byte> Row(int y)
    {
        CopyRow(y, _row, 0);
        return _row;
    }

    internal void CopyRow(int y, byte[] target, int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, _buffer.Size.Height);
        Marshal.Copy(_buffer.Address + (y * _buffer.RowBytes), target, offset, _row.Length);
    }
}
