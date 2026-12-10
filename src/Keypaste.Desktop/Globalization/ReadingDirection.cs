using System.Globalization;
using Avalonia.Media;

namespace Keypaste.Desktop.Globalization;

/// <summary>Which way the app's windows run: left to right, until the words themselves exist in a language that reads the other way. A prompt window keeps its own, left to right.</summary>
internal static class ReadingDirection
{
    /// <summary>The languages keypaste's words are translated into, by two-letter name. English is the source, not a translation.</summary>
    private static readonly IReadOnlySet<string> _translated = new HashSet<string>(StringComparer.Ordinal);

    internal static FlowDirection Of(CultureInfo culture) => Of(culture, _translated);

    /// <summary>Right to left only for a culture that reads so and whose language has a translation; a mirrored window of English words serves nobody.</summary>
    /// <param name="culture">The system's interface culture.</param>
    /// <param name="translated">The languages with a translation, by two-letter name.</param>
    internal static FlowDirection Of(CultureInfo culture, IReadOnlySet<string> translated)
    {
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(translated);

        return culture.TextInfo.IsRightToLeft && translated.Contains(culture.TwoLetterISOLanguageName)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
    }
}
