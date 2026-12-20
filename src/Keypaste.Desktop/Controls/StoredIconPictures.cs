using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using Keypaste.Core;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Each stored icon's pictures, decoded once per device size and shared by every row and header that draws it, for as long as the
/// vault's read that holds the icon is alive.
/// </summary>
/// <remarks>
/// Keyed by the <see cref="StoredIcon"/> a read returns, which the items sharing an icon share: a row scrolled back into view or a
/// recycled row draws it again without decoding, and a new read, after a change, a merge or an unlock, brings new icons and so new
/// pictures. A picture is shared, so none is disposed while a row may draw it; it goes with its icon once no row, pane or read holds
/// it, and Skia frees its pixels then.
/// </remarks>
internal static class StoredIconPictures
{
    private static readonly ConditionalWeakTable<StoredIcon, Dictionary<int, Bitmap?>> _decoded = [];

    /// <summary>The icon's picture at <paramref name="pixels"/>, decoded on its first use, or null when it is refused or doesn't decode.</summary>
    internal static Bitmap? For(StoredIcon icon, int pixels)
    {
        var sizes = _decoded.GetOrCreateValue(icon);

        lock (sizes)
        {
            if (!sizes.TryGetValue(pixels, out var picture))
            {
                picture = StoredIconPicture.Decode(icon, pixels);
                sizes[pixels] = picture;
            }

            return picture;
        }
    }
}
