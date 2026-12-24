using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A text whose lines also end at given places, so one layout can wrap where its own rules would not. The text, and where each character stands
/// in it, stay as they are, so a click, a selection and a copy read it whole.
/// </summary>
/// <param name="text">The text, whose own line breaks still end a line.</param>
/// <param name="breaks">Where a line ends, in order.</param>
/// <param name="style">How it is drawn.</param>
/// <param name="overrides">Parts drawn otherwise, in order.</param>
internal sealed class BrokenText(string text, IReadOnlyList<int> breaks, TextRunProperties style, IReadOnlyList<ValueSpan<TextRunProperties>>? overrides = null) : ITextSource
{
    private int _broken;
    private int _override;

    // The layout asks for places in order and starts a line where the last one ended.
    public TextRun? GetTextRun(int textSourceIndex)
    {
        if (textSourceIndex >= text.Length)
        {
            return null;
        }

        if (_broken < breaks.Count && textSourceIndex == breaks[_broken])
        {
            _broken++;
            return null;
        }

        var end = _broken < breaks.Count ? breaks[_broken] : text.Length;
        var look = style;

        while (_override < overrides?.Count && overrides[_override].Start + overrides[_override].Length <= textSourceIndex)
        {
            _override++;
        }

        if (_override < overrides?.Count)
        {
            var part = overrides[_override];
            var inside = part.Start <= textSourceIndex;
            end = Math.Min(end, inside ? part.Start + part.Length : part.Start);
            look = inside ? part.Value : style;
        }

        return new TextCharacters(text.AsMemory(textSourceIndex, end - textSourceIndex), look);
    }
}
