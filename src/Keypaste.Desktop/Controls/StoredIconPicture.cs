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
/// image never gets its pixels allocated. Only the chunks the picture needs are passed on, so no colour profile or other data in the
/// file reaches Skia. Then Skia's PNG codec decodes it whole, within the pixel cap, and the picture is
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

    /// <summary>
    /// The PNG rebuilt from only the chunks its picture needs, each whole so its checksum still holds, or null when its chunks don't
    /// fit inside it or it has no end: a colour profile, text and every other chunk are dropped, since keypaste applies none of them,
    /// so Skia's colour-profile parser and anything else that reads them never see the vault's bytes.
    /// </summary>
    internal static byte[]? ImageChunks(ReadOnlySpan<byte> png)
    {
        using var kept = new MemoryStream(png.Length);
        kept.Write(Signature);

        for (var at = Signature.Length; at + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png[at..]);

            if (length > (uint)(png.Length - at - 12))
            {
                return null;
            }

            var chunk = png.Slice(at, 12 + (int)length);
            var type = chunk[4..8];

            if (type.SequenceEqual("IHDR"u8) || type.SequenceEqual("PLTE"u8) || type.SequenceEqual("tRNS"u8) || type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8))
            {
                kept.Write(chunk);
            }

            if (type.SequenceEqual("IEND"u8))
            {
                return kept.ToArray();
            }

            at += chunk.Length;
        }

        return null;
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

        if (ImageChunks(icon.Data.Span) is not { } image)
        {
            return null;
        }

#pragma warning disable RS0030 // The one decode of bytes from outside the app, reached only by a PNG within the caps.
        using var data = SKData.CreateCopy(image);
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
