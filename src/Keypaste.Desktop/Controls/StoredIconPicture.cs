using System.Buffers.Binary;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Keypaste.Core;
using SkiaSharp;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The one place an icon stored in the vault becomes a picture: only a PNG within the caps reaches a decoder, and the picture is never
/// larger than it is drawn.
/// </summary>
/// <remarks>
/// Whoever can write the vault decides the bytes, and Skia, which draws the app, carries decoders for several formats and picks one
/// from the bytes. So before anything decodes them, the bytes are checked for their length, the PNG signature and the width and
/// height the PNG's header declares: anything else is refused, no other decoder is ever reached, and a small file declaring a huge
/// image never gets its pixels allocated. Only then does Skia's PNG codec decode it whole, within the pixel cap, and the picture is
/// scaled down to the size it is drawn at. The project's banned symbols keep every other decode out of the app.
/// </remarks>
internal static class StoredIconPicture
{
    /// <summary>The widest and tallest an icon may declare itself: over four times the 60 device pixels the largest tile draws at 3×, and 256 KiB of pixels decoded.</summary>
    internal const int MaxSide = 256;

    /// <summary>The most bytes an icon may hold: the largest icon's raw pixels, which its PNG compresses below.</summary>
    internal const int MaxBytes = MaxSide * MaxSide * 4;

    // The signature, then the first chunk's length and type, then the header's width and height.
    private const int _headerEnd = 8 + 4 + 4 + 8;

    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> HeaderChunk => [0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];

    /// <summary>The size a PNG within the caps declares, or null for any bytes that aren't one: none of them is decoded.</summary>
    /// <param name="data">The icon's bytes as the vault holds them.</param>
    /// <returns>Its declared width and height in pixels.</returns>
    internal static PixelSize? DeclaredSize(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes || data.Length < _headerEnd || !data.StartsWith(Signature) || !data[8..16].SequenceEqual(HeaderChunk))
        {
            return null;
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(data[16..20]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(data[20..24]);

        return width is >= 1 and <= MaxSide && height is >= 1 and <= MaxSide ? new PixelSize((int)width, (int)height) : null;
    }

    /// <summary>The icon as a picture whose longer side is at most <paramref name="pixels"/>, or null when it is refused or doesn't decode whole.</summary>
    /// <param name="icon">The icon the vault stores.</param>
    /// <param name="pixels">The longer side it is drawn at, in device pixels.</param>
    internal static Bitmap? Decode(StoredIcon icon, int pixels)
    {
        ArgumentNullException.ThrowIfNull(icon);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);

        if (DeclaredSize(icon.Data.Span) is not { } size)
        {
            return null;
        }

#pragma warning disable RS0030 // The one decode of bytes from outside the app, reached only by a PNG within the caps.
        using var data = SKData.CreateCopy(icon.Data.Span);
        using var codec = SKCodec.Create(data);

        // Skia's PNG codec, which reads through libpng, and only for a picture of the size its header declared.
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png || codec.Info.Width != size.Width || codec.Info.Height != size.Height)
        {
            return null;
        }

        var whole = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(whole);

        if (codec.GetPixels(whole, decoded.GetPixels()) != SKCodecResult.Success)
        {
            return null;
        }

        var scale = Math.Min(1, (double)pixels / Math.Max(size.Width, size.Height));
        var drawn = new SKImageInfo(Math.Max(1, (int)Math.Round(size.Width * scale)), Math.Max(1, (int)Math.Round(size.Height * scale)), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var scaled = new SKBitmap(drawn);

        if (!decoded.ScalePixels(scaled, new SKSamplingOptions(SKCubicResampler.Mitchell)))
        {
            return null;
        }

        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, scaled.GetPixels(), new PixelSize(drawn.Width, drawn.Height), new Vector(96, 96), scaled.RowBytes);
#pragma warning restore RS0030
    }
}
