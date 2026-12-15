using Avalonia.Media;

namespace Keypaste.Desktop.Platform;

/// <summary>WCAG 2's contrast ratio between two colours.</summary>
internal static class ContrastRatio
{
    /// <summary>The ratio, from 1 for the same luminance to 21 for black on white.</summary>
    internal static double Of(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(Color colour)
    {
        static double Linear(byte channel)
        {
            var c = channel / 255d;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linear(colour.R)) + (0.7152 * Linear(colour.G)) + (0.0722 * Linear(colour.B));
    }
}
