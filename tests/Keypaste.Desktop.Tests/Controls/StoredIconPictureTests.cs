using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using SkiaSharp;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// An icon stored in the vault is untrusted image data: only a PNG within the byte and pixel caps is decoded, in its own colours and
/// no larger than it is drawn; anything else, a huge declared image, an oversized file, another format or a broken PNG, is refused
/// without throwing.
/// </summary>
[Trait("Level", "UI")]
public sealed class StoredIconPictureTests
{
    [Fact]
    public Task A_PNG_within_the_caps_is_decoded_in_its_own_colours() => HeadlessSession.On(() =>
    {
        var picture = StoredIconPicture.Decode(Icon(Png(24, 24, SKColors.OrangeRed)), 24);

        Assert.NotNull(picture);
        Assert.Equal(new PixelSize(24, 24), picture.PixelSize);
        Assert.Equal(SKColors.OrangeRed, CentreOf(picture));
    });

    [Theory]
    [InlineData(200, 200, 40, 40, 40)]
    [InlineData(100, 200, 40, 20, 40)]
    [InlineData(256, 64, 20, 20, 5)]
    [InlineData(16, 16, 40, 16, 16)]
    public Task A_PNG_is_drawn_no_larger_than_its_tile(int width, int height, int drawn, int decodedWidth, int decodedHeight) => HeadlessSession.On(() =>
    {
        var picture = StoredIconPicture.Decode(Icon(Png(width, height, SKColors.SeaGreen)), drawn);

        Assert.NotNull(picture);
        Assert.Equal(new PixelSize(decodedWidth, decodedHeight), picture.PixelSize);
    });

    /// <summary>A small file declaring a huge image is refused from its header, and so is a real PNG one pixel past the cap.</summary>
    [Theory]
    [InlineData(100_000, 100_000)]
    [InlineData(1, 65_536)]
    [InlineData(0, 16)]
    [InlineData(StoredIconPicture.MaxSide + 1, 16)]
    public Task A_PNG_declaring_more_pixels_than_the_cap_is_refused_before_it_is_decoded(int width, int height) => HeadlessSession.On(() =>
    {
        var declared = Declaring(Png(16, 16, SKColors.SeaGreen), width, height);

        Assert.Null(StoredIconPicture.DeclaredSize(declared));
        Assert.Null(StoredIconPicture.Decode(Icon(declared), 40));
    });

    [Fact]
    public Task A_real_PNG_past_the_pixel_cap_is_refused_and_one_at_it_is_drawn() => HeadlessSession.On(() =>
    {
        Assert.Null(StoredIconPicture.Decode(Icon(Png(StoredIconPicture.MaxSide + 1, 8, SKColors.SeaGreen)), 20));
        Assert.NotNull(StoredIconPicture.Decode(Icon(Png(StoredIconPicture.MaxSide, 8, SKColors.SeaGreen)), 20));
    });

    /// <summary>A decoder reads past a PNG's end, so a valid picture padded past the byte cap would still decode; it is refused by its length.</summary>
    [Fact]
    public Task A_file_past_the_byte_cap_is_refused() => HeadlessSession.On(() =>
    {
        var png = Png(16, 16, SKColors.SeaGreen);
        var padded = png.Concat(new byte[StoredIconPicture.MaxBytes - png.Length + 1]).ToArray();

        Assert.NotNull(StoredIconPicture.Decode(Icon(png.Concat(new byte[StoredIconPicture.MaxBytes - png.Length]).ToArray()), 16));
        Assert.Null(StoredIconPicture.DeclaredSize(padded));
        Assert.Null(StoredIconPicture.Decode(Icon(padded), 16));
    });

    /// <summary>Each is a picture Skia's own decoders read; none reaches one, since only the PNG signature does.</summary>
    [Theory]
    [MemberData(nameof(OtherFormats))]
    public Task A_picture_in_another_format_is_refused(string format, byte[] picture) => HeadlessSession.On(() =>
    {
        using (var skia = SKBitmap.Decode(picture))
        {
            Assert.True(skia is not null, $"{format} is a picture Skia decodes");
        }

        Assert.Null(StoredIconPicture.DeclaredSize(picture));
        Assert.Null(StoredIconPicture.Decode(Icon(picture), 16));
    });

    public static TheoryData<string, byte[]> OtherFormats() => new()
    {
        { "JPEG", Encoded(SKEncodedImageFormat.Jpeg) },
        { "WebP", Encoded(SKEncodedImageFormat.Webp) },
        { "GIF", Gif() },
        { "BMP", Bmp() },
    };

    /// <summary>A PNG broken past its header, cut short or its data scrambled, gives no picture, not a partial one, and never throws.</summary>
    [Theory]
    [InlineData("truncated")]
    [InlineData("header only")]
    [InlineData("scrambled")]
    [InlineData("image data corrupt, every chunk whole")]
    public Task A_broken_PNG_is_refused_without_throwing(string broken) => HeadlessSession.On(() =>
    {
        var png = Png(32, 32, SKColors.SeaGreen);
        var bytes = broken switch
        {
            "truncated" => png[..(png.Length / 2)],
            "header only" => png[..33],
            "scrambled" => [.. png[..33], .. Enumerable.Range(0, png.Length - 33).Select(i => (byte)(i * 37))],
            _ => CorruptImageData(png),
        };

        Assert.NotNull(StoredIconPicture.DeclaredSize(bytes));
        Assert.Null(StoredIconPicture.Decode(Icon(bytes), 32));
    });

    /// <summary>A PNG carrying a colour profile decodes, and Skia is handed it without the profile, so its profile parser never reads vault bytes.</summary>
    [Fact]
    public Task A_PNG_reaches_Skia_without_its_colour_profile() => HeadlessSession.On(() =>
    {
        using var p3 = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3);
        using var bitmap = new SKBitmap(new SKImageInfo(16, 16, SKColorType.Rgba8888, SKAlphaType.Premul, p3));
        bitmap.Erase(SKColors.SeaGreen);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        var png = encoded.ToArray();
        using (var carried = SKCodec.Create(SKData.CreateCopy(png)))
        {
            Assert.True(carried.Info.ColorSpace is { IsSrgb: false }, "the PNG carries a profile Skia reads");
        }

        var passed = StoredIconPicture.ImageChunks(png)!;

        Assert.DoesNotContain("iCCP", System.Text.Encoding.Latin1.GetString(passed), StringComparison.Ordinal);
        using (var handed = SKCodec.Create(SKData.CreateCopy(passed)))
        {
            Assert.True(handed.Info.ColorSpace is null or { IsSrgb: true }, "Skia is handed no profile");
        }

        Assert.NotNull(StoredIconPicture.Decode(Icon(png), 16));
    });

    /// <summary>A chunk whose length runs past the file's end, or a file with no end chunk, is refused before Skia sees it.</summary>
    [Fact]
    public void A_PNG_whose_chunks_do_not_fit_is_refused()
    {
        var png = Png(16, 16, SKColors.SeaGreen);
        var overrun = png.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(overrun.AsSpan(33), int.MaxValue);

        Assert.NotNull(StoredIconPicture.ImageChunks(png));
        Assert.Null(StoredIconPicture.ImageChunks(overrun));
        Assert.Null(StoredIconPicture.ImageChunks(png.AsSpan(0, png.Length - 12)));
    }

    private static StoredIcon Icon(byte[] data) => new("00112233445566778899AABBCCDDEEFF", data);

    internal static byte[] Png(int width, int height, SKColor colour)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(colour);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    internal static byte[] Encoded(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(SKColors.SeaGreen);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    // A 1×1 GIF89a: its header, a two-colour table, an image block and the trailer.
    private static byte[] Gif() =>
    [
        .. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 0x2E, 0x8B, 0x57, 0xFF, 0xFF, 0xFF,
        0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 0x01, 0, 0x3B,
    ];

    // A 1×1 24-bit BMP: its file header, its info header and one padded row.
    private static byte[] Bmp()
    {
        var bmp = new byte[58];
        "BM"u8.CopyTo(bmp);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(28), 24);
        bmp[54] = 0x7A;
        bmp[55] = 0x8A;
        bmp[56] = 0x2E;
        return bmp;
    }

    /// <summary>The PNG with its image data's compressed stream overwritten past its first bytes, each chunk's checksum made right again, so only inflating it fails.</summary>
    internal static byte[] CorruptImageData(byte[] png)
    {
        var corrupt = png.ToArray();
        var at = 8;

        while (at < corrupt.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(corrupt.AsSpan(at));

            if (corrupt.AsSpan(at + 4, 4).SequenceEqual("IDAT"u8))
            {
                corrupt.AsSpan(at + 8 + 2, length - 2).Fill(0xFF);
                BinaryPrimitives.WriteUInt32BigEndian(corrupt.AsSpan(at + 8 + length), Crc32(corrupt.AsSpan(at + 4, length + 4)));
                return corrupt;
            }

            at += 12 + length;
        }

        throw new InvalidOperationException("The PNG holds no image data.");
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;

        foreach (var b in bytes)
        {
            crc ^= b;

            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    // The same PNG with its header's width and height replaced; its pixel data stays that of the real 16 px picture.
    private static byte[] Declaring(byte[] png, int width, int height)
    {
        var declared = png.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(declared.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(declared.AsSpan(20), height);
        return declared;
    }

    private static SKColor CentreOf(Bitmap picture)
    {
        using var copy = new WriteableBitmap(picture.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var buffer = copy.Lock();
        picture.CopyPixels(buffer);
        var at = buffer.Address + (buffer.RowBytes * (picture.PixelSize.Height / 2)) + (4 * (picture.PixelSize.Width / 2));
        var pixel = (uint)Marshal.ReadInt32(at);
        return new SKColor((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel, (byte)(pixel >> 24));
    }
}
