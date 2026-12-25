using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Keypaste.Desktop.Controls;

/// <summary>Selection geometry for drawn values. Only offsets and a preferred column survive a frame.</summary>
internal static class SecretSelection
{
    internal static (int Start, int End) WordAt(string shown, int position)
    {
        if (shown.Length == 0)
        {
            return default;
        }

        var starts = StringInfo.ParseCombiningCharacters(shown);
        var index = Array.BinarySearch(starts, Math.Min(position, shown.Length - 1));
        var first = index >= 0 ? index : ~index - 1;
        var last = first;

        static int Kind(char c) => char.IsLetterOrDigit(c) || c == '_' ? 1 : char.IsWhiteSpace(c) ? 2 : 3;

        var kind = Kind(shown[starts[first]]);
        while (first > 0 && Kind(shown[starts[first - 1]]) == kind)
        {
            first--;
        }

        while (last + 1 < starts.Length && Kind(shown[starts[last + 1]]) == kind)
        {
            last++;
        }

        return (starts[first], last + 1 < starts.Length ? starts[last + 1] : shown.Length);
    }

    internal static (int Position, bool Trailing, double? Column) MoveInLines(
        TextLayout text, Key key, int at, bool trailing, double? column)
    {
        var lines = text.TextLines;
        var index = 0;
        while (index + 1 < lines.Count && lines[index + 1].FirstTextSourceIndex <= at)
        {
            if (trailing && lines[index].NewLineLength == 0 && lines[index + 1].FirstTextSourceIndex == at)
            {
                break;
            }

            index++;
        }

        static int End(TextLine line) => line.FirstTextSourceIndex + line.Length - line.NewLineLength;

        if (key is Key.Home or Key.Left)
        {
            return (lines[index].FirstTextSourceIndex, false, null);
        }

        if (key is Key.End or Key.Right)
        {
            return (End(lines[index]), true, null);
        }

        // Keep the preferred column when passing through a shorter line.
        var x = column ?? CaretBounds(text, at, trailing).Left;
        var next = key == Key.Up ? index - 1 : index + 1;
        if (next < 0 || next >= lines.Count)
        {
            return (next < 0 ? 0 : End(lines[^1]), next >= lines.Count, x);
        }

        var target = lines[next];
        var hit = target.GetCharacterHitFromDistance(x);
        var position = Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, target.FirstTextSourceIndex, End(target));
        return (position, hit.TrailingLength > 0, x);
    }

    // A soft line break puts two caret positions at the same offset.
    internal static Rect CaretBounds(TextLayout text, int at, bool trailing)
    {
        var caret = text.HitTestTextPosition(at);
        if (trailing && at > 0)
        {
            var previous = text.HitTestTextPosition(at - 1);
            if (previous.Top < caret.Top && text.TextLines.Any(line => line.NewLineLength == 0 && line.FirstTextSourceIndex + line.Length == at))
            {
                return new Rect(previous.Right, previous.Top, 1, previous.Height);
            }
        }

        return caret.WithWidth(1);
    }

    internal static void Highlight(DrawingContext context, TextLayout layout, IBrush brush, int start, int length, Vector offset)
    {
        foreach (var rect in layout.HitTestTextRange(start, length))
        {
            context.FillRectangle(brush, rect.Translate(offset));
        }
    }
}
