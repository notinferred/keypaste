using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Where each line of a drawn value starts once it wraps, so a frame lays out only the lines in view however long the value is.
/// It keeps places, never text.
/// </summary>
internal sealed class WrappedLines
{
    private readonly List<(int Start, int Length, double Top)> _places = [];
    private (double Width, int Most, double Size, FontFamily? Face, double Step, double Beside) _for;

    internal double Height { get; private set; }

    internal void Forget()
    {
        _places.Clear();
        _for = default;
        Height = 0;
    }

    /// <summary>Places the lines of <paramref name="shown"/>, unless they are placed already; whoever changes the value calls <see cref="Forget"/>.</summary>
    /// <param name="shown">The value, read for this call alone.</param>
    /// <param name="style">How it is drawn.</param>
    /// <param name="width">Where a line wraps.</param>
    /// <param name="most">The most lines to place, or 0 for all.</param>
    /// <param name="beside">The room the first line leaves at its end, for what stands beside it.</param>
    internal void Measure(string shown, in LineStyle style, double width, int most, double beside = 0)
    {
        var wanted = (width, most, style.Size, style.Face, style.LineHeight, beside);

        if (_places.Count > 0 && _for == wanted)
        {
            return;
        }

        Forget();
        _for = wanted;

        for (var start = 0; start <= shown.Length && (most == 0 || _places.Count < most);)
        {
            var end = shown.IndexOf('\n', start, StringComparison.Ordinal);
            end = end < 0 ? shown.Length : end;
            var last = end > start && end < shown.Length && shown[end - 1] == '\r' ? end - 1 : end;

            if (_places.Count == 0 && beside > 0 && last > start)
            {
                using var first = style.Layout(shown[start..last], Math.Max(1, width - beside), 1);

                if (first.TextLines[0].Length is var length && length < last - start)
                {
                    Place(start, length);
                    start += length;
                    continue;
                }
            }

            if (last == start)
            {
                Place(start, 0);
            }
            else
            {
                using var text = style.Layout(shown[start..last], width, most == 0 ? 0 : most - _places.Count);

                foreach (var line in text.TextLines)
                {
                    Place(start + line.FirstTextSourceIndex, line.Length - line.NewLineLength);
                }
            }

            start = end + 1;
        }

        void Place(int at, int length)
        {
            _places.Add((at, length, Height));
            Height += _for.Step;
        }
    }

    /// <summary>Where the caret stands at <paramref name="at"/>, from the first line's top; <paramref name="trailing"/> keeps it at the end of a line that wrapped there.</summary>
    internal Rect Caret(string shown, in LineStyle style, int at, bool trailing)
    {
        var index = Math.Max(0, _places.FindLastIndex(place => place.Start <= at));

        if (trailing && index > 0 && _places[index].Start == at && _places[index - 1].Start + _places[index - 1].Length == at)
        {
            index--;
        }

        var place = _places[index];

        if (place.Length == 0)
        {
            return new Rect(0, place.Top, 1, _for.Step);
        }

        using var line = style.Layout(shown.Substring(place.Start, place.Length), double.PositiveInfinity, 0);
        return new Rect(line.HitTestTextPosition(Math.Min(at - place.Start, place.Length)).Left, place.Top, 1, _for.Step);
    }

    /// <summary>Draws the lines that <paramref name="view"/> covers, the first line's top at <paramref name="top"/>.</summary>
    internal void Draw(DrawingContext context, string shown, in LineStyle style, Rect view, double top = 0, IBrush? selection = null, int selectedFrom = 0, int selected = 0)
    {
        for (var i = Math.Max(0, (int)Math.Floor((view.Top - top) / _for.Step)); i < _places.Count && _places[i].Top + top < view.Bottom; i++)
        {
            if (_places[i] is { Length: > 0 } place && place.Start + place.Length <= shown.Length)
            {
                using var line = style.Layout(shown.Substring(place.Start, place.Length), double.PositiveInfinity, 0);
                var from = Math.Max(selectedFrom, place.Start);
                var length = Math.Min(selectedFrom + selected, place.Start + place.Length) - from;

                if (selection is not null && length > 0)
                {
                    SecretSelection.Highlight(context, line, selection, from - place.Start, length, new Vector(0, top + place.Top));
                }

                line.Draw(context, new Point(0, top + place.Top));
            }
        }
    }
}

/// <summary>How a drawn value's lines look; <paramref name="Fills"/> has each run to the row's end, since a break at a mark inside a key reads as the end of one of its own lines;
/// <paramref name="BreaksAfter"/> ends each after the last such character that fits, so a passphrase breaks between its words.</summary>
internal readonly record struct LineStyle(FontFamily Face, double Size, double LineHeight, IBrush? Text, IBrush? Digits, IBrush? Symbols, bool Fills = false, char? BreaksAfter = null)
{
    // More than any row holds, so few lines are measured twice and a long value is never shaped whole.
    private const int _measuredAtOnce = 1024;

    /// <summary>Lays <paramref name="text"/> out, its digits and symbols in their own brushes where there are any.</summary>
    internal TextLayout Layout(string text, double width, int most)
    {
        var face = new Typeface(Face);

        if ((Fills || BreaksAfter is not null) && double.IsFinite(width) && Ends(text, face, width, most) is { } ends)
        {
            var style = new GenericTextRunProperties(face, Size, foregroundBrush: Text);
            return new TextLayout(
                new BrokenText(text, ends, style, Coloured(text, face)),
                new GenericTextParagraphProperties(FlowDirection.LeftToRight, TextAlignment.Left, true, false, style, TextWrapping.NoWrap, LineHeight, 0, 0),
                maxLines: most);
        }

        return new TextLayout(text, face, Size, Text, TextAlignment.Left, TextWrapping.Wrap, maxWidth: width, lineHeight: LineHeight, maxLines: most, textStyleOverrides: Coloured(text, face));
    }

    // Where each line ends, or null for a text that runs right to left in places, whose characters are not drawn in order.
    private List<int>? Ends(string text, Typeface face, double width, int most)
    {
        List<int> ends = [];
        var measured = _measuredAtOnce;

        for (var start = 0; start < text.Length && (most == 0 || ends.Count < most);)
        {
            var length = Math.Min(measured, text.Length - start);
            using var part = new TextLayout(text.Substring(start, length), face, Size, Text);
            var from = 0;

            foreach (var line in part.TextLines)
            {
                if (line.TextRuns.OfType<ShapedTextRun>().Any(run => !run.ShapedBuffer.IsLeftToRight))
                {
                    return null;
                }

                var left = 0d;
                var last = line.FirstTextSourceIndex + line.Length - line.NewLineLength;
                from = line.FirstTextSourceIndex;

                // A hair more than the row, so a line that fits it exactly is not cut by rounding.
                while (line.WidthIncludingTrailingWhitespace - left > width + 0.01)
                {
                    var at = line.GetCharacterHitFromDistance(left + width + 0.01).FirstCharacterIndex;

                    if (at <= from)
                    {
                        var next = line.GetNextCaretCharacterHit(new CharacterHit(from));
                        at = next.FirstCharacterIndex + next.TrailingLength;
                    }

                    if (at >= last)
                    {
                        break;
                    }

                    if (BreaksAfter is { } mark && text.AsSpan(start + from, at - from).LastIndexOf(mark) is >= 0 and var found)
                    {
                        at = from + found + 1;
                    }

                    ends.Add(start + at);
                    (from, left) = (at, line.GetDistanceFromCharacterHit(new CharacterHit(at)));
                }
            }

            if (start + length == text.Length)
            {
                break;
            }

            // The last line may go on past what was measured, so it is measured again from its start.
            measured = from == 0 ? measured * 2 : _measuredAtOnce;
            start += from;
        }

        return ends;
    }

    private List<ValueSpan<TextRunProperties>>? Coloured(string text, Typeface face)
    {
        if (Digits is null && Symbols is null)
        {
            return null;
        }

        List<ValueSpan<TextRunProperties>> spans = [];
        TextRunProperties? digits = Digits is null ? null : new GenericTextRunProperties(face, Size, foregroundBrush: Digits);
        TextRunProperties? symbols = Symbols is null ? null : new GenericTextRunProperties(face, Size, foregroundBrush: Symbols);

        foreach (var (start, length, isDigit) in RevealedValue.Tinted(text))
        {
            if ((isDigit ? digits : symbols) is { } properties)
            {
                spans.Add(new ValueSpan<TextRunProperties>(start, length, properties));
            }
        }

        return spans;
    }
}
