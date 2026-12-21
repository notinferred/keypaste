using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The one editor for a secret: a stored secret in its row while its item is in Edit, and the text of every <see cref="MaskedInput"/>, such as a
/// master password. It draws the value or its dots with a caret while the person edits it, and keeps its characters only in the sink behind it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not a <c>TextBox</c>.</b> A text box holds its text as a <c>string</c> in a styled property, publishes it through its
/// automation peer's value pattern, and keeps an undo stack of earlier strings; each is a copy of the secret nobody can wipe and the
/// first is readable over AT-SPI or UI Automation by any process of the person's (THREATS T-22). This control holds nothing: each key
/// goes to an <see cref="ICaretSink"/>, a buffer that zeroes what it frees, and the value is read back through
/// <see cref="ISecretSink.RevealEntered"/> only to draw a frame, as <see cref="RevealedValue"/> draws a revealed one.
/// </para>
/// <para>
/// <b>What it offers.</b> A caret that the arrows, Home, End and a click move; typing, Backspace, Delete and paste where it stands.
/// It has no selection, so nothing can be cut or copied out of it, and no undo, so no earlier value is kept: Esc restores the stored value
/// by ending the edit, which is the row's, not this control's.
/// </para>
/// <para>
/// <b>When it masks.</b> With <see cref="AlwaysMasked"/>, as every form's password field is, it draws one dot per character and the caret
/// among them. Otherwise, while its window is not in front, is minimized or hidden, or a menu opens, it draws one dot per character and
/// no caret, and the edit stays open; the value shows again once the window is in front and the editor has the keyboard. With
/// <see cref="ShowsWhileInFront"/>, as every secret of an item in Edit, the value shows whenever the window is in front and
/// <see cref="Masked"/> is off, the keyboard elsewhere or not, and masked the editors without the keyboard draw a stored value's 12 dots.
/// A lock ends the edit, and its sink with it.
/// </para>
/// <para>
/// <b>The honest limit.</b> Drawing text takes a <c>string</c>, so each frame drawn while the value shows makes one, as a reveal does, and
/// keys and pastes arrive as strings (THREATS T-18).
/// </para>
/// </remarks>
internal sealed class SecretEditor : Control
{
    internal static readonly StyledProperty<ICaretSink?> SinkProperty =
        AvaloniaProperty.Register<SecretEditor, ICaretSink?>(nameof(Sink));

    /// <summary>How many characters the sink holds, bound so the editor draws again as it changes; never the value.</summary>
    internal static readonly StyledProperty<int> MaskedLengthProperty =
        AvaloniaProperty.Register<SecretEditor, int>(nameof(MaskedLength));

    internal static readonly StyledProperty<FontFamily> FontFamilyProperty =
        AvaloniaProperty.Register<SecretEditor, FontFamily>(nameof(FontFamily), FontFamily.Default);

    internal static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<SecretEditor, double>(nameof(FontSize), 14d);

    internal static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(Foreground));

    internal static readonly StyledProperty<IBrush?> CaretBrushProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(CaretBrush));

    internal static readonly StyledProperty<IBrush?> PlaceholderBrushProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(PlaceholderBrush));

    internal static readonly StyledProperty<IBrush?> DigitBrushProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(DigitBrush));

    internal static readonly StyledProperty<IBrush?> SymbolBrushProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(SymbolBrush));

    /// <summary>What the empty editor says, in words, never a value.</summary>
    internal static readonly StyledProperty<double> CaretHeightProperty =
        AvaloniaProperty.Register<SecretEditor, double>(nameof(CaretHeight), double.NaN);

    internal static readonly StyledProperty<double> PlaceholderFontSizeProperty =
        AvaloniaProperty.Register<SecretEditor, double>(nameof(PlaceholderFontSize), double.NaN);

    internal static readonly StyledProperty<string?> PlaceholderTextProperty =
        AvaloniaProperty.Register<SecretEditor, string?>(nameof(PlaceholderText));

    /// <summary>The space between the dots of a mask.</summary>
    internal static readonly StyledProperty<double> MaskSpacingProperty =
        AvaloniaProperty.Register<SecretEditor, double>(nameof(MaskSpacing));

    /// <summary>Whether the value stays masked even while edited, as the vault's own password does.</summary>
    internal static readonly StyledProperty<bool> AlwaysMaskedProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(AlwaysMasked));

    /// <summary>
    /// Whether the value shows whenever its window is in front, the keyboard elsewhere or not, as every secret of an item in Edit does; masked,
    /// the editor that has the keyboard draws one dot per character and the others a stored value's 12.
    /// </summary>
    internal static readonly StyledProperty<bool> ShowsWhileInFrontProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(ShowsWhileInFront));

    /// <summary>Whether Return adds a line and the value wraps to the editor's width, as notes are typed; it grows with its lines up to its MaxHeight.</summary>
    internal static readonly StyledProperty<bool> AcceptsReturnProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(AcceptsReturn));

    /// <summary>Whether the value is masked whatever else holds, as an item's Edit is once a menu opened or it sat untouched.</summary>
    internal static readonly StyledProperty<bool> MaskedProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(Masked));

    private const double _caretWidth = 1.5;

    private int _caret;
    private int _lengthSeen;
    private double? _verticalCaretX;
    private bool _menuOpen;

    // Whether this editor's value is the one being typed: it took the keyboard last in its window. A menu or the window going takes the
    // keyboard elsewhere without making another value the one typed; only another control of the window taking it does.
    private bool _typing;
    private Window? _window;

    static SecretEditor()
    {
        FocusableProperty.OverrideDefaultValue<SecretEditor>(true);
        AffectsRender<SecretEditor>(
            IsEffectivelyEnabledProperty, MaskedLengthProperty, FontFamilyProperty, FontSizeProperty, ForegroundProperty, CaretBrushProperty,
            PlaceholderTextProperty, PlaceholderFontSizeProperty, CaretHeightProperty, AlwaysMaskedProperty, MaskSpacingProperty,
            ShowsWhileInFrontProperty, MaskedProperty, AcceptsReturnProperty);
        AffectsMeasure<SecretEditor>(
            FontFamilyProperty, FontSizeProperty, AcceptsReturnProperty, AlwaysMaskedProperty, ShowsWhileInFrontProperty, MaskedProperty, IsEffectivelyEnabledProperty);
    }

    public SecretEditor()
    {
        FlowDirection = FlowDirection.LeftToRight;
        Cursor = new Cursor(StandardCursorType.Ibeam);

        // A hidden field's menu: no Cut or Copy, ever, and Paste where the caret stands.
        var paste = new MenuItem { Header = Strings.Paste };
        paste.Click += (_, _) => Paste();
        ContextMenu = new ContextMenu
        {
            Items =
            {
                new MenuItem { Header = Strings.Cut, IsEnabled = false },
                new MenuItem { Header = Strings.Copy, IsEnabled = false },
                paste,
            },
        };
        ContextMenu.Opening += (_, _) => paste.IsEnabled = Sink is not null;
    }

    /// <summary>The person pressed Return: the row keeps the edit.</summary>
    internal event EventHandler? Kept;

    /// <summary>The person pressed Esc: the row restores the stored value.</summary>
    internal event EventHandler? Restored;

    internal ICaretSink? Sink
    {
        get => GetValue(SinkProperty);
        set => SetValue(SinkProperty, value);
    }

    internal int MaskedLength
    {
        get => GetValue(MaskedLengthProperty);
        set => SetValue(MaskedLengthProperty, value);
    }

    internal FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    internal double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    internal double MaskSpacing
    {
        get => GetValue(MaskSpacingProperty);
        set => SetValue(MaskSpacingProperty, value);
    }

    internal IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    internal IBrush? CaretBrush
    {
        get => GetValue(CaretBrushProperty);
        set => SetValue(CaretBrushProperty, value);
    }

    internal IBrush? PlaceholderBrush
    {
        get => GetValue(PlaceholderBrushProperty);
        set => SetValue(PlaceholderBrushProperty, value);
    }

    internal IBrush? DigitBrush
    {
        get => GetValue(DigitBrushProperty);
        set => SetValue(DigitBrushProperty, value);
    }

    internal IBrush? SymbolBrush
    {
        get => GetValue(SymbolBrushProperty);
        set => SetValue(SymbolBrushProperty, value);
    }

    /// <summary>How tall the caret is, centred on the line; unset, the line's height.</summary>
    internal double CaretHeight
    {
        get => GetValue(CaretHeightProperty);
        set => SetValue(CaretHeightProperty, value);
    }

    /// <summary>The placeholder's size, which is words in the sans, where it differs from the dots'; unset, the editor's own.</summary>
    internal double PlaceholderFontSize
    {
        get => GetValue(PlaceholderFontSizeProperty);
        set => SetValue(PlaceholderFontSizeProperty, value);
    }

    internal string? PlaceholderText
    {
        get => GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    internal bool AlwaysMasked
    {
        get => GetValue(AlwaysMaskedProperty);
        set => SetValue(AlwaysMaskedProperty, value);
    }

    internal bool ShowsWhileInFront
    {
        get => GetValue(ShowsWhileInFrontProperty);
        set => SetValue(ShowsWhileInFrontProperty, value);
    }

    internal bool AcceptsReturn
    {
        get => GetValue(AcceptsReturnProperty);
        set => SetValue(AcceptsReturnProperty, value);
    }

    internal bool Masked
    {
        get => GetValue(MaskedProperty);
        set => SetValue(MaskedProperty, value);
    }

    /// <summary>Where the caret stands, from 0 to the value's length.</summary>
    internal int Caret => Math.Clamp(_caret, 0, Length);

    /// <summary>Whether the caret is drawn: the editor has the keyboard, its window is in front and no menu is open.</summary>
    internal bool HasCaret =>
        IsKeyboardFocusWithin && !_menuOpen
        && _window is { IsActive: true, IsVisible: true } window && window.WindowState != WindowState.Minimized;

    /// <summary>
    /// Whether the value is drawn now rather than its dots: it is not masked, and the caret is drawn or, with <see cref="ShowsWhileInFront"/>,
    /// its window is in front; a menu masks it until <see cref="Masked"/> lets it show again.
    /// </summary>
    internal bool ShowsValue => !AlwaysMasked && !Masked && (ShowsWhileInFront ? InFront && IsEffectivelyEnabled : HasCaret);

    private bool InFront => _window is { IsActive: true, IsVisible: true } window && window.WindowState != WindowState.Minimized;

    private bool UsesStoredMask => ShowsWhileInFront && !IsKeyboardFocusWithin && !_typing && Length > 0;

    private int DotCount => UsesStoredMask ? Mask.StoredDots : Length;

    /// <summary>Whether the paste gesture or the Edit menu's Paste would paste here.</summary>
    internal bool CanPaste => Sink is not null;

    /// <summary>What the frame draws, for a test: the dots, or a marker that the value is drawn, never the value itself.</summary>
    internal string Drawn => ShowsValue ? "(value)" : new string('•', DotCount);

    private int Length => Sink?.Length ?? 0;

    /// <summary>Inserts what is on the clipboard where the caret stands.</summary>
    internal void Paste()
    {
        if (Sink is { } sink)
        {
            PasteCompleted = PasteAsync(sink);
        }
    }

    /// <summary>The paste this control last started, for a test to await.</summary>
    internal Task PasteCompleted { get; private set; } = Task.CompletedTask;

    private async Task PasteAsync(ICaretSink sink)
    {
        var at = Caret;
        var added = await sink.PasteAt(at).ConfigureAwait(true);
        if (added > 0 && ReferenceEquals(sink, Sink))
        {
            MoveCaret(at + added);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == SinkProperty)
        {
            _lengthSeen = Length;
            _caret = Length;
            _verticalCaretX = null;
            InvalidateVisual();
        }
        else if (change.Property == MaskedLengthProperty)
        {
            if (AcceptsReturn)
            {
                InvalidateMeasure();
            }

            // A change this control did not make, such as Generate filling the value, leaves the caret at its end.
            if (Length != _lengthSeen)
            {
                _caret = Length;
                _lengthSeen = Length;
                _verticalCaretX = null;
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RevealedValue.HidingAll += OnMenuOpened;

        if (TopLevel.GetTopLevel(this) is Window window)
        {
            _window = window;
            window.AddHandler(GotFocusEvent, OnWindowFocused, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            window.Activated += OnWindowChanged;
            window.Deactivated += OnWindowChanged;
            window.PropertyChanged += OnWindowPropertyChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        RevealedValue.HidingAll -= OnMenuOpened;

        if (_window is { } window)
        {
            window.RemoveHandler(GotFocusEvent, OnWindowFocused);
            window.Activated -= OnWindowChanged;
            window.Deactivated -= OnWindowChanged;
            window.PropertyChanged -= OnWindowPropertyChanged;
            _window = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnMenuOpened()
    {
        _menuOpen = true;
        InvalidateVisual();
    }

    private void OnWindowChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void OnWindowFocused(object? sender, FocusChangedEventArgs e)
    {
        if (_typing && e.Source is Visual focused && !ReferenceEquals(focused, this) && !this.IsVisualAncestorOf(focused))
        {
            _typing = false;
            InvalidateVisual();
        }
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == Window.WindowStateProperty || change.Property == IsVisibleProperty)
        {
            InvalidateVisual();
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _menuOpen = false;
        _typing = true;
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnPointerPressed(e);

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _menuOpen = false;
        Focus(NavigationMethod.Pointer);
        MoveCaret(AcceptsReturn && ShowsValue ? LineCaretAt(e.GetPosition(this)) : CaretAt(e.GetPosition(this).X));
        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (Sink is { } sink && e.Text is { Length: > 0 } text)
        {
            var at = Caret;

            foreach (var c in text)
            {
                // A control character is a keystroke, not part of the value.
                if (!char.IsControl(c))
                {
                    var before = sink.Length;
                    sink.Insert(at, c);

                    // Typing over a generated value replaces it whole, so the caret follows what is there now.
                    at = sink.Length == before + 1 ? at + 1 : sink.Length;
                }
            }

            MoveCaret(at);
        }

        e.Handled = true;
        base.OnTextInput(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

        switch (e.Key)
        {
            case Key.Left:
                MoveCaret(e.KeyModifiers.HasFlag(command) ? 0 : Sink?.GraphemeAt(Caret - 1).Start ?? 0);
                e.Handled = true;
                break;

            case Key.Right:
                MoveCaret(e.KeyModifiers.HasFlag(command) ? Length : Sink?.GraphemeAt(Caret).End ?? 0);
                e.Handled = true;
                break;

            case Key.Up or Key.Down or Key.Home or Key.End when AcceptsReturn && ShowsValue && !e.KeyModifiers.HasFlag(command):
                MoveInLines(e.Key);
                e.Handled = true;
                break;

            case Key.Home:
                MoveCaret(0);
                e.Handled = true;
                break;

            case Key.End:
                MoveCaret(Length);
                e.Handled = true;
                break;

            case Key.Back when Sink is { } sink:
                var before = sink.Length;
                var at = Caret;

                if (at > 0)
                {
                    sink.RemoveAt(at - 1);
                }

                MoveCaret(at - (before - sink.Length));
                e.Handled = true;
                break;

            case Key.Delete when Sink is { } sink:
                if (Caret < sink.Length)
                {
                    var here = Caret;
                    sink.RemoveAt(here);
                    MoveCaret(Math.Min(here, sink.Length));
                }

                e.Handled = true;
                break;

            case Key.V when e.KeyModifiers == command:
                Paste();
                e.Handled = true;
                break;

            // Nothing is selected, nothing leaves, and nothing earlier is kept to go back to.
            case Key.C or Key.X or Key.A or Key.Z or Key.Y when e.KeyModifiers.HasFlag(command):
                e.Handled = true;
                break;

            case Key.Enter when AcceptsReturn && e.KeyModifiers == KeyModifiers.None && Sink is { } lines:
                var line = Caret;
                lines.Insert(line, '\n');
                MoveCaret(line + 1);
                e.Handled = true;
                break;

            // Left to the row around it, whose Return keeps, unless something listens here.
            case Key.Enter:
                Kept?.Invoke(this, EventArgs.Empty);
                e.Handled = Kept is not null;
                break;

            case Key.Escape:
                Restored?.Invoke(this, EventArgs.Empty);
                e.Handled = Restored is not null;
                break;

            default:
                break;
        }

        base.OnKeyDown(e);
    }

    private void MoveCaret(int to)
    {
        _verticalCaretX = null;
        _caret = Math.Clamp(to, 0, Length);

        // A dot or a glyph boundary can fall inside a single text element.
        if (_caret > 0 && _caret < Length && Sink is { } sink)
        {
            var (start, end) = sink.GraphemeAt(_caret);
            _caret = _caret - start < end - _caret ? start : end;
        }

        _lengthSeen = Length;
        InvalidateVisual();
    }

    private void MoveInLines(Key key)
    {
        if (Sink?.RevealEntered()?.Reveal() is not { Length: > 0 } shown)
        {
            return;
        }

        using var text = Lines(shown, Bounds.Width);
        var lines = text.TextLines;
        var at = Math.Min(Caret, shown.Length);
        var index = 0;

        while (index + 1 < lines.Count && lines[index + 1].FirstTextSourceIndex <= at)
        {
            index++;
        }

        static int End(TextLine line) => line.FirstTextSourceIndex + line.Length - line.NewLineLength;

        if (key is Key.Home or Key.End)
        {
            MoveCaret(key == Key.Home ? lines[index].FirstTextSourceIndex : End(lines[index]));
            return;
        }

        var next = key == Key.Up ? index - 1 : index + 1;

        if (next < 0 || next >= lines.Count)
        {
            MoveCaret(next < 0 ? 0 : shown.Length);
            return;
        }

        // Keep the preferred column when passing through a shorter line.
        var x = _verticalCaretX ?? text.HitTestTextPosition(at).Left;
        var target = lines[next];
        var hit = target.GetCharacterHitFromDistance(x);
        MoveCaret(Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, target.FirstTextSourceIndex, End(target)));
        _verticalCaretX = x;
    }

    private int LineCaretAt(Point at)
    {
        if (Sink?.RevealEntered()?.Reveal() is not { Length: > 0 } shown)
        {
            return 0;
        }

        using var text = Lines(shown, Bounds.Width);
        var (_, offset) = WrappedCaret(text, shown.Length);
        return Hit(text, new Point(at.X, at.Y - offset), shown.Length);
    }

    private int CaretAt(double x)
    {
        if (!ShowsValue && !IsKeyboardFocusWithin)
        {
            return Length;
        }

        var shown = ShowsValue ? Sink?.RevealEntered()?.Reveal() : null;
        var count = shown?.Length ?? Length;

        if (count == 0)
        {
            return 0;
        }

        using var line = shown is null ? null : SingleLine(shown);
        var step = DotStep(Layout("•"));
        var (_, offset) = SingleLineCaret(line, count, step);
        x -= offset;

        if (line is not null)
        {
            return Hit(line, new Point(x, 0), count);
        }

        for (var i = 1; i <= count; i++)
        {
            var left = DotWidth(i - 1, step);
            var right = DotWidth(i, step);

            if (x < (left + right) / 2)
            {
                return i - 1;
            }
        }

        return count;
    }

    private static int Hit(TextLayout text, Point at, int length)
    {
        var hit = text.HitTestPoint(at).CharacterHit;
        return Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, 0, length);
    }

    // Drawing and clicks share the same origin, including the scroll that keeps the caret in view.
    private (double X, double Offset) SingleLineCaret(TextLayout? line, int length, double step)
    {
        // A stored mask always starts at the cell's edge, regardless of the secret's length or last caret position.
        if (line is null && UsesStoredMask)
        {
            return (0, 0);
        }

        var at = Math.Min(Caret, length);
        var x = line is null ? DotWidth(at, step) : line.HitTestTextPosition(at).Left;
        return (x, Math.Min(0, Bounds.Width - _caretWidth - x));
    }

    private (Rect Caret, double Offset) WrappedCaret(TextLayout text, int length)
    {
        var caret = text.HitTestTextPosition(Math.Min(Caret, length));

        if (caret.Height <= 0)
        {
            caret = caret.WithHeight(Layout("•").Height);
        }

        return (caret, Math.Min(0, Bounds.Height - caret.Bottom));
    }

    private double DotWidth(int count, double step) => count == 0 ? 0 : (count * step) - MaskSpacing;

    private double DotStep(FormattedText dot) => dot.WidthIncludingTrailingWhitespace + MaskSpacing;

    protected override Size MeasureOverride(Size availableSize)
    {
        var line = Layout("•");

        // Lines shown take their wrapped height; masked, they take one line, as the mask draws.
        if (AcceptsReturn && ShowsValue && Sink?.RevealEntered()?.Reveal() is { Length: > 0 } shown && double.IsFinite(availableSize.Width))
        {
            using var lines = Lines(shown, availableSize.Width);
            return new Size(0, Math.Max(line.Height, lines.Height));
        }

        return new Size(0, line.Height);
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Transparent, bounds);

        var length = Length;

        if (length == 0 && PlaceholderText is { Length: > 0 } placeholder)
        {
            var words = Layout(placeholder, PlaceholderBrush ?? Foreground, sans: true);
            context.DrawText(words, new Point(0, (bounds.Height - words.Height) / 2));
        }

        // The value is read for this frame alone and goes out of scope with it.
        var shown = ShowsValue ? Sink?.RevealEntered()?.Reveal() : null;

        if (AcceptsReturn && shown is not null)
        {
            RenderLines(context, bounds, shown);
            return;
        }

        var text = shown is not null ? Layout(shown) : null;

        if (text is not null)
        {
            RevealedValue.Colour(text, shown!, DigitBrush, SymbolBrush);
        }

        // An empty field takes a dot's line height.
        var dot = Layout("•");
        var step = DotStep(dot);
        using var layout = shown is null ? null : SingleLine(shown);
        var (caretX, offset) = SingleLineCaret(layout, shown?.Length ?? length, step);
        var lineHeight = text is { } line && shown!.Length > 0 ? line.Height : dot.Height;
        var top = (bounds.Height - lineHeight) / 2;

        using (context.PushClip(bounds))
        {
            if (text is not null)
            {
                context.DrawText(text, new Point(offset, top));
            }
            else
            {
                // The dots of what is typed, each a step apart, as a stored value's mask spaces them.
                for (var i = 0; i < DotCount; i++)
                {
                    context.DrawText(dot, new Point(offset + (i * step), top));
                }
            }

            if (HasCaret)
            {
                var caretHeight = double.IsNaN(CaretHeight) ? lineHeight : Math.Min(CaretHeight, lineHeight);
                context.FillRectangle(CaretBrush ?? Foreground ?? Brushes.White, new Rect(offset + caretX, top + ((lineHeight - caretHeight) / 2), _caretWidth, caretHeight));
            }
        }
    }

    // Lines shown wrap to the editor's width from its top, the caret where the text puts its position, scrolled so the caret stays in view.
    private void RenderLines(DrawingContext context, Rect bounds, string shown)
    {
        using var text = Lines(shown, bounds.Width);
        var (caret, offset) = WrappedCaret(text, shown.Length);

        using (context.PushClip(bounds))
        {
            text.Draw(context, new Point(0, offset));

            if (HasCaret)
            {
                context.FillRectangle(CaretBrush ?? Foreground ?? Brushes.White, new Rect(caret.Left, offset + caret.Top, _caretWidth, caret.Height));
            }
        }
    }

    private TextLayout SingleLine(string shown) => new(shown, new Typeface(FontFamily), FontSize, Foreground);

    // The value's lines wrapped to the editor's width, in its face, leaving room for the caret at a line's end.
    private TextLayout Lines(string shown, double width) =>
        new(shown, new Typeface(FontFamily), FontSize, Foreground, TextAlignment.Left, TextWrapping.Wrap, maxWidth: Math.Max(1, width - _caretWidth));

    private FormattedText Layout(string drawn, IBrush? brush = null, bool sans = false) =>
        new(
            drawn,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            sans ? new Typeface(FontFamily.Default) : new Typeface(FontFamily),
            sans && !double.IsNaN(PlaceholderFontSize) ? PlaceholderFontSize : FontSize,
            brush ?? Foreground);

    /// <summary>A peer with a name and no value pattern: nothing on the accessibility bus returns what is typed here.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);
}
