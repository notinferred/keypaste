using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Keypaste.Desktop.Controls;

/// <summary>Only the generator's visible preview takes a selection. It keeps offsets, never a copy of the text.</summary>
internal sealed class GeneratedPreview : RevealedValue
{
    internal static readonly StyledProperty<IBrush?> SelectionBrushProperty =
        AvaloniaProperty.Register<GeneratedPreview, IBrush?>(nameof(SelectionBrush));

    internal static readonly StyledProperty<IBrush?> CaretBrushProperty =
        AvaloniaProperty.Register<GeneratedPreview, IBrush?>(nameof(CaretBrush));

    private int _anchor;
    private int _caret;

    // At a soft wrap the same offset can end one visual line or start the next.
    private bool _trailing;
    private double? _column;
    private IPointer? _drag;

    static GeneratedPreview() => AffectsRender<GeneratedPreview>(SelectionBrushProperty, CaretBrushProperty);

    internal IBrush? SelectionBrush
    {
        get => GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    internal IBrush? CaretBrush
    {
        get => GetValue(CaretBrushProperty);
        set => SetValue(CaretBrushProperty, value);
    }

    internal int SelectionStart => Math.Min(_anchor, _caret);

    internal int SelectionLength => Math.Abs(_anchor - _caret);

    // The popover tells us about a new value or the end of a reveal, even if the two values have the same length.
    internal void Reset()
    {
        _drag?.Capture(null);
        _anchor = _caret = 0;
        _trailing = false;
        _column = null;
        PseudoClasses.Set(":shown", IsRevealed);
        InvalidateVisual();
    }

    internal void SelectAll()
    {
        if (IsRevealed)
        {
            _anchor = 0;
            _caret = Rendered.Length;
            _trailing = true;
            _column = null;
            InvalidateVisual();
        }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        Reset();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerPressed(e);
        if (!IsRevealed || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus(NavigationMethod.Pointer);
        if (e.ClickCount > 1)
        {
            SelectAll();
        }
        else
        {
            _drag = e.Pointer;
            _drag.Capture(this);
            SetFromPointer(e, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }

        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerMoved(e);
        if (e.Pointer == _drag && IsRevealed)
        {
            SetFromPointer(e, extend: true);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerReleased(e);
        if (e.Pointer == _drag)
        {
            if (IsRevealed)
            {
                SetFromPointer(e, extend: true);
            }

            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _drag = null;
        base.OnPointerCaptureLost(e);
    }

    private void SetFromPointer(PointerEventArgs e, bool extend)
    {
        using var text = Lines();
        var hit = text.HitTestPoint(e.GetPosition(this)).CharacterHit;
        Move(text, hit.FirstCharacterIndex + hit.TrailingLength, extend, hit.TrailingLength > 0);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        if (e.Handled || !IsRevealed || e.Key is not (Key.Left or Key.Right or Key.Home or Key.End or Key.Up or Key.Down))
        {
            return;
        }

        using var text = Lines();
        var command = (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0;
        var extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var trailing = e.Key is Key.End or Key.Right;
        var position = e.Key switch
        {
            Key.Home or Key.Up when command => 0,
            Key.End or Key.Down when command => Rendered.Length,
            Key.Left when !extend && SelectionLength > 0 => SelectionStart,
            Key.Right when !extend && SelectionLength > 0 => SelectionStart + SelectionLength,
            Key.Left or Key.Right when !command => NextCharacter(e.Key == Key.Right),
            _ => InLines(text, e.Key, out trailing),
        };

        Move(text, position, extend, trailing, e.Key is Key.Up or Key.Down ? _column : null);
        e.Handled = true;
    }

    // A passphrase separator can join a neighbouring letter into a single grapheme.
    private int NextCharacter(bool forward)
    {
        var starts = StringInfo.ParseCombiningCharacters(Rendered);
        return forward ? starts.FirstOrDefault(index => index > _caret, Rendered.Length)
            : starts.LastOrDefault(index => index < _caret);
    }

    private int InLines(TextLayout text, Key key, out bool trailing)
    {
        var lines = text.TextLines;
        var index = 0;
        var character = _trailing ? _caret - 1 : _caret;
        while (index < lines.Count - 1 && lines[index + 1].FirstTextSourceIndex <= character)
        {
            index++;
        }

        var line = lines[index];
        trailing = key is Key.End or Key.Right;
        if (key is Key.Home or Key.Left)
        {
            return line.FirstTextSourceIndex;
        }

        if (key is Key.End or Key.Right)
        {
            return line.FirstTextSourceIndex + line.Length;
        }

        _column ??= CaretBounds(text).Left;
        var next = key == Key.Up ? index - 1 : index + 1;
        if (next < 0 || next >= lines.Count)
        {
            return next < 0 ? 0 : Rendered.Length;
        }

        var hit = lines[next].GetCharacterHitFromDistance(_column.Value);
        trailing = hit.TrailingLength > 0;
        return hit.FirstCharacterIndex + hit.TrailingLength;
    }

    private void Move(TextLayout text, int index, bool extend, bool trailing, double? column = null)
    {
        _column = column;
        _caret = Math.Clamp(index, 0, Rendered.Length);
        _trailing = trailing && _caret > 0;
        if (!extend)
        {
            _anchor = _caret;
        }

        InvalidateVisual();
        this.BringIntoView(CaretBounds(text));
    }

    private Rect CaretBounds(TextLayout text)
    {
        var caret = text.HitTestTextPosition(_caret);
        if (_trailing && _caret > 0)
        {
            var previous = text.HitTestTextPosition(_caret - 1);
            if (previous.Top < caret.Top)
            {
                return new Rect(Math.Min(previous.Right, Bounds.Width - 1), previous.Top, 1, previous.Height);
            }
        }

        return caret.WithWidth(1);
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (IsFocused && IsRevealed)
        {
            using var text = Lines();
            if (SelectionLength > 0 && SelectionBrush is { } selection)
            {
                foreach (var rect in text.HitTestTextRange(SelectionStart, SelectionLength))
                {
                    context.FillRectangle(selection, rect);
                }
            }
            else if (CaretBrush is { } caret)
            {
                context.FillRectangle(caret, CaretBounds(text));
            }
        }

        base.Render(context);
    }

    private TextLayout Lines() =>
        new(Rendered, new Typeface(FontFamily), RenderedFontSize, Foreground, TextAlignment.Left, TextWrapping.Wrap, maxWidth: Math.Max(1, Bounds.Width));

    // A keyboard stop needs a name. A control peer has no text, value or selection provider.
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);
}
