using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A shown secret that can be selected, the generator's preview and the link Share just made. The selection is held by offset, without
/// storing selected text, and a value that <see cref="RevealedValue.StaysShown"/> copies it through the clipboard that clears itself.
/// </summary>
internal sealed class SelectableReveal : RevealedValue
{
    internal static readonly StyledProperty<IBrush?> SelectionBrushProperty =
        AvaloniaProperty.Register<SelectableReveal, IBrush?>(nameof(SelectionBrush));

    internal static readonly StyledProperty<IBrush?> CaretBrushProperty =
        AvaloniaProperty.Register<SelectableReveal, IBrush?>(nameof(CaretBrush));

    /// <summary>What a shown passphrase has between its words, so its lines end there and no word is cut, or null for a value that fills its lines.</summary>
    internal static readonly StyledProperty<char?> BreaksAfterProperty =
        AvaloniaProperty.Register<SelectableReveal, char?>(nameof(BreaksAfter));

    private int _anchor;
    private int _caret;

    // At a soft wrap the same offset can end one visual line or start the next.
    private bool _trailing;
    private double? _column;
    private IPointer? _drag;

    static SelectableReveal()
    {
        AffectsRender<SelectableReveal>(SelectionBrushProperty, CaretBrushProperty, BreaksAfterProperty);
        AffectsMeasure<SelectableReveal>(BreaksAfterProperty);
    }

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

    internal char? BreaksAfter
    {
        get => GetValue(BreaksAfterProperty);
        set => SetValue(BreaksAfterProperty, value);
    }

    internal int SelectionStart => Math.Min(_anchor, _caret);

    internal int SelectionLength => Math.Abs(_anchor - _caret);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShownChanged += OnShownChanged;
        Reset();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ShownChanged -= OnShownChanged;
        base.OnDetachedFromVisualTree(e);
        Reset();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);

        if (change.Property == SourceProperty)
        {
            Reset();
        }
    }

    private void OnShownChanged()
    {
        if (Classes.Contains(":shown") != IsRevealed)
        {
            Reset();
        }
    }

    // The generator can replace one revealed value with another of the same length.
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

    /// <summary>Copies what is selected, or the whole value with nothing selected, as every copied value is, under the control's name.</summary>
    internal void Copy()
    {
        if (IsRevealed && CopyableValue.GetClipboard(this) is { } clipboard)
        {
            _ = clipboard.CopyAsync(SelectionLength > 0 ? Rendered.Substring(SelectionStart, SelectionLength) : Rendered, AutomationProperties.GetName(this) ?? Strings.Selection);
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

        // The generator answers these two itself, since its Copy takes the whole value.
        if (!e.Handled && StaysShown && IsRevealed && e.Key is (Key.A or Key.C) && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            if (e.Key == Key.A)
            {
                SelectAll();
            }
            else
            {
                Copy();
            }

            e.Handled = true;
            return;
        }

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
        var next = SecretSelection.MoveInLines(text, key, _caret, _trailing, _column);
        _column = next.Column;
        trailing = next.Trailing;
        return next.Position;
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
        var bounds = SecretSelection.CaretBounds(text, _caret, _trailing);
        return bounds.WithX(Math.Min(bounds.X, Math.Max(0, Bounds.Width - 1)));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!IsRevealed)
        {
            return base.MeasureOverride(availableSize);
        }

        using var text = Lines(availableSize.Width);
        return new Size(text.Width, text.Height);
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsRevealed)
        {
            base.Render(context);
            return;
        }

        // Hit testing follows what is drawn, so the whole box takes the pointer and not only the letters.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        using var text = Lines();

        if (IsFocused && SelectionLength > 0 && SelectionBrush is { } selection)
        {
            SecretSelection.Highlight(context, text, selection, SelectionStart, SelectionLength, default);
        }
        else if (IsFocused && CaretBrush is { } caret)
        {
            context.FillRectangle(caret, CaretBounds(text));
        }

        text.Draw(context, default);
    }

    private TextLayout Lines() => Lines(Bounds.Width);

    // The value is drawn, measured and pointed at through this one layout: its coloured runs can wrap where one colour would not.
    private TextLayout Lines(double width) =>
        (LinesStyle with { BreaksAfter = BreaksAfter }).Layout(Rendered, Math.Max(1, width), 0);

    // A keyboard stop needs a name. A control peer has no text, value or selection provider.
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);
}
