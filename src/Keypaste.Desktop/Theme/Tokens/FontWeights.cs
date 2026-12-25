using Avalonia.Controls;
using Avalonia.Media;

namespace Keypaste.Desktop.Theme.Tokens;

/// <summary>
/// Loads the weights the app draws in its two bundled faces before anything draws, so each weight resolves to its own file for the whole run.
/// </summary>
/// <remarks>
/// The design draws Gantari at 400, 500 and 600 and JetBrains Mono at 400 and 500, each a file of its own; JetBrains Mono's 600 is
/// bundled too, so a mono text set heavier takes a file rather than a synthesized copy. A weight a face has no
/// file for resolves to the nearest file loaded so far, and a weight of 600 or more whose nearest file is lighter gets a synthesized
/// copy, during which Avalonia 12.1 crashes the process if a collection runs; so only the design's weights are asked for, and
/// nothing heavier than 600 or slanted.
/// </remarks>
internal static class FontWeights
{
    // Each face and the weights the design draws it in, each a file of its own.
    private static readonly (string Face, FontWeight[] Weights)[] _faces =
    [
        ("KpSans", [FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold]),
        ("KpMono", [FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold]),
    ];

    /// <summary>Resolves the upright weights the design draws of each face <paramref name="resources"/> names in <paramref name="fonts"/>.</summary>
    /// <returns>The face each weight resolved to.</returns>
    internal static IReadOnlyList<GlyphTypeface> Pin(IResourceHost resources, FontManager fonts)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(fonts);

        var resolved = new List<GlyphTypeface>();

        foreach (var (face, weights) in _faces)
        {
            if (!resources.TryFindResource(face, out var found) || found is not FontFamily family)
            {
                continue;
            }

            foreach (var weight in weights)
            {
                if (fonts.TryGetGlyphTypeface(new Typeface(family, FontStyle.Normal, weight), out var glyphTypeface))
                {
                    resolved.Add(glyphTypeface);
                }
            }
        }

        return resolved;
    }
}
