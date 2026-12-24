using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A plain value a person selects as in any text view: a click places the insertion point, a double-click takes a word,
/// a triple-click the line or paragraph, a drag what it passes over, and Shift with the arrows, Home and End moves the
/// selection's end from the keyboard. It is never a secret's: a selection reaches the accessibility tree and, on Linux,
/// the primary selection.
/// </summary>
internal sealed class SelectableValueText : SelectableTextBlock
{
    // Fewer lines than this are drawn as any text is; past it, only those in view.
    private const int _linesDrawnWhole = 200;

    private Rect? _inView;

    static SelectableValueText() => AffectsMeasure<SelectableValueText>(FieldCell.BesideFirstLineProperty);

    public SelectableValueText()
    {
        Focusable = true;
        EffectiveViewportChanged += (_, e) =>
        {
            _inView = e.EffectiveViewport;

            if (TextWrapping != TextWrapping.NoWrap)
            {
                InvalidateVisual();
            }
        };
    }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    // Kept from the measure, since it is then arranged no wider than its longest line.
    private double _rowWidth = double.PositiveInfinity;

    protected override Size MeasureOverride(Size availableSize)
    {
        _rowWidth = availableSize.Width;
        return base.MeasureOverride(availableSize);
    }

    // The first line ends before the buttons beside it and the rest at the row's end, in one layout, so a click, a selection and the drawn text agree.
    protected override TextLayout CreateTextLayout(string? text)
    {
        var even = base.CreateTextLayout(text);
        var beside = FieldCell.GetBesideFirstLine(this);
        var stop = Math.Max(1, _rowWidth - beside);

        if (beside <= 0 || string.IsNullOrEmpty(text) || TextWrapping == TextWrapping.NoWrap || even.TextLines[0].Width <= stop)
        {
            return even;
        }

        var (width, most) = (even.MaxWidth, even.TextLines[0].Length);
        even.Dispose();
        var face = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var style = new GenericTextRunProperties(face, FontSize, TextDecorations, Foreground, fontFeatures: FontFeatures);
        using var first = new TextLayout(text[..most], face, FontSize, Foreground, TextAlignment, TextWrapping, maxWidth: stop, lineHeight: LineHeight, maxLines: 1, fontFeatures: FontFeatures, letterSpacing: LetterSpacing);
        return new TextLayout(
            new BrokenOnce(text, first.TextLines[0].Length, style),
            new GenericTextParagraphProperties(FlowDirection, TextAlignment, true, false, style, TextWrapping, LineHeight, 0, LetterSpacing),
            TextTrimming,
            width,
            maxLines: MaxLines);
    }

    /// <summary>A text whose first line ends at a place of its own; the text and where each character stands in it stay as they are.</summary>
    private sealed class BrokenOnce(string text, int at, TextRunProperties style) : ITextSource
    {
        private bool _broken;

        public TextRun? GetTextRun(int textSourceIndex)
        {
            if (!_broken && textSourceIndex == at)
            {
                _broken = true;
                return null;
            }

            var end = _broken ? text.Length : at;
            return textSourceIndex < end ? new TextCharacters(text.AsMemory(textSourceIndex, end - textSourceIndex), style) : new TextEndOfParagraph();
        }
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        ArgumentNullException.ThrowIfNull(context);
        var lines = TextLayout.TextLines;

        if (lines.Count <= _linesDrawnWhole || _inView is not { } view)
        {
            base.RenderTextLayout(context, origin);
            return;
        }

        var (start, end) = (Math.Min(SelectionStart, SelectionEnd), Math.Max(SelectionStart, SelectionEnd));
        var top = origin.Y;

        foreach (var line in lines)
        {
            if (top > view.Bottom)
            {
                break;
            }

            if (top + line.Height >= view.Top)
            {
                var from = Math.Max(start, line.FirstTextSourceIndex);
                var length = Math.Min(end, line.FirstTextSourceIndex + line.Length) - from;

                if (length > 0 && SelectionBrush is { } brush)
                {
                    foreach (var part in line.GetTextBounds(from, length))
                    {
                        context.FillRectangle(brush, new Rect(origin.X + part.Rectangle.X, top, part.Rectangle.Width, line.Height));
                    }
                }

                line.Draw(context, new Point(origin.X + line.Start, top));
            }

            top += line.Height;
        }
    }

    /// <summary>Where the insertion point is: the end of the selection a click or a key last moved.</summary>
    private int Caret => SelectionEnd;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (e.ClickCount == 3 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && Text is { } text)
        {
            var (start, end) = ParagraphAround(text, Caret);
            SelectionStart = start;
            SelectionEnd = end;
            Focus(NavigationMethod.Pointer);
            e.Handled = true;
            return;
        }

        base.OnPointerPressed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (Text is { Length: > 0 } text && Moved(text, e) is { } caret)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                SelectionEnd = caret;
            }
            else
            {
                SelectionStart = caret;
                SelectionEnd = caret;
            }

            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    /// <summary>Where a key moves the insertion point, or null for a key that moves nothing here.</summary>
    private int? Moved(string text, KeyEventArgs e)
    {
        var byWord = e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Alt : KeyModifiers.Control);
        var toEdge = OperatingSystem.IsMacOS() && e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var caret = Math.Clamp(Caret, 0, text.Length);

        return e.Key switch
        {
            Key.Left when toEdge => LineStart(text, caret),
            Key.Right when toEdge => LineEnd(text, caret),
            Key.Left when byWord => WordStartBefore(text, caret),
            Key.Right when byWord => WordEndAfter(text, caret),
            Key.Left => Math.Max(0, caret - 1),
            Key.Right => Math.Min(text.Length, caret + 1),
            Key.Home => LineStart(text, caret),
            Key.End => LineEnd(text, caret),
            Key.Up => 0,
            Key.Down => text.Length,
            _ => null,
        };
    }

    private static int LineStart(string text, int caret) => caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1, StringComparison.Ordinal) + 1;

    private static int LineEnd(string text, int caret) => text.IndexOf('\n', caret, StringComparison.Ordinal) is >= 0 and var end ? end : text.Length;

    private static int WordStartBefore(string text, int caret)
    {
        var at = caret;

        while (at > 0 && !char.IsLetterOrDigit(text[at - 1]))
        {
            at--;
        }

        while (at > 0 && char.IsLetterOrDigit(text[at - 1]))
        {
            at--;
        }

        return at;
    }

    private static int WordEndAfter(string text, int caret)
    {
        var at = caret;

        while (at < text.Length && !char.IsLetterOrDigit(text[at]))
        {
            at++;
        }

        while (at < text.Length && char.IsLetterOrDigit(text[at]))
        {
            at++;
        }

        return at;
    }

    /// <summary>The line or paragraph holding <paramref name="caret"/>, without its line break.</summary>
    internal static (int Start, int End) ParagraphAround(string text, int caret)
    {
        ArgumentNullException.ThrowIfNull(text);

        caret = Math.Clamp(caret, 0, text.Length);
        return (LineStart(text, caret), LineEnd(text, caret));
    }
}
