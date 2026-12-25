using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;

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
/// <b>Selection.</b> The two ends are offsets in the buffer. Neither the clipboard nor automation receives selected text.
/// A visible password in Edit can ask its own row to copy the whole value. Cut and undo stay disabled.
/// </para>
/// <para>
/// <b>When it masks.</b> With <see cref="AlwaysMasked"/>, a form draws one dot per character unless its eye is on.
/// Otherwise, while its window is not in front, is minimized or hidden, or a menu opens, it draws one dot per character and
/// no caret, and the edit stays open; the value shows again once the window is in front and the editor has the keyboard. With
/// <see cref="ShowsWhileInFront"/>, as every secret of an item in Edit, the value shows whenever the window is in front and
/// <see cref="Masked"/> is off, the keyboard elsewhere or not, and masked the editors without the keyboard draw a stored value's 12 dots.
/// With <see cref="ReadsAtRest"/>, a note the item's page shows with nothing pressed stays readable throughout, as it does there.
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
        AvaloniaProperty.Register<SecretEditor, double>(nameof(FontSize));

    internal static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(Foreground));

    internal static readonly StyledProperty<IBrush?> CaretBrushProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(CaretBrush));

    internal static readonly StyledProperty<TimeSpan> CaretBlinkIntervalProperty =
        TextBox.CaretBlinkIntervalProperty.AddOwner<SecretEditor>();

    internal static readonly StyledProperty<IBrush?> SelectionBrushProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(SelectionBrush));

    internal static readonly StyledProperty<ICommand?> CopyValueCommandProperty =
        AvaloniaProperty.Register<SecretEditor, ICommand?>(nameof(CopyValueCommand));

    internal static readonly StyledProperty<IBrush?> PlaceholderBrushProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(PlaceholderBrush));

    internal static readonly StyledProperty<IBrush?> DigitBrushProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(DigitBrush));

    internal static readonly StyledProperty<IBrush?> SymbolBrushProperty =
        AvaloniaProperty.Register<SecretEditor, IBrush?>(nameof(SymbolBrush));

    /// <summary>How far apart a value's lines are; its face's own height when unset.</summary>
    internal static readonly StyledProperty<double> LineHeightProperty =
        AvaloniaProperty.Register<SecretEditor, double>(nameof(LineHeight), double.NaN);

    /// <summary>What the empty editor says, in words, never a value.</summary>
    internal static readonly StyledProperty<double> CaretHeightProperty =
        AvaloniaProperty.Register<SecretEditor, double>(nameof(CaretHeight), double.NaN);

    internal static readonly StyledProperty<double> PlaceholderFontSizeProperty =
        AvaloniaProperty.Register<SecretEditor, double>(nameof(PlaceholderFontSize), double.NaN);

    internal static readonly StyledProperty<FontFamily> PlaceholderFontFamilyProperty =
        AvaloniaProperty.Register<SecretEditor, FontFamily>(nameof(PlaceholderFontFamily), FontFamily.Default);

    internal static readonly StyledProperty<string?> PlaceholderTextProperty =
        AvaloniaProperty.Register<SecretEditor, string?>(nameof(PlaceholderText));

    /// <summary>The space between the dots of a mask.</summary>
    internal static readonly StyledProperty<double> MaskSpacingProperty =
        AvaloniaProperty.Register<SecretEditor, double>(nameof(MaskSpacing));

    /// <summary>Whether only an explicit reveal through the form's eye may show the value.</summary>
    internal static readonly StyledProperty<bool> AlwaysMaskedProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(AlwaysMasked));

    /// <summary>
    /// Whether the value shows whenever its window is in front, the keyboard elsewhere or not, as every secret of an item in Edit does; masked,
    /// the editor that has the keyboard draws one dot per character and the others a stored value's 12.
    /// </summary>
    internal static readonly StyledProperty<bool> ShowsWhileInFrontProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(ShowsWhileInFront));

    /// <summary>Whether the value is one the item's page shows with nothing pressed, so nothing here hides it: a note the person hasn't hidden.</summary>
    internal static readonly StyledProperty<bool> ReadsAtRestProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(ReadsAtRest));

    /// <summary>Whether Return adds a line and the value wraps to the editor's width, as notes are typed; it grows with its lines up to its MaxHeight.</summary>
    internal static readonly StyledProperty<bool> AcceptsReturnProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(AcceptsReturn));

    /// <summary>Whether the value is drawn in its lines as notes are, though Return adds none, as a private key's is.</summary>
    internal static readonly StyledProperty<bool> DrawsLinesProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(DrawsLines));

    /// <summary>Whether the value is masked whatever else holds, as an item's Edit is once a menu opened or it sat untouched.</summary>
    internal static readonly StyledProperty<bool> MaskedProperty =
        AvaloniaProperty.Register<SecretEditor, bool>(nameof(Masked));

    /// <summary>The room a line of the value leaves at its end for the scroll bar, which lies over the editor.</summary>
    internal static readonly StyledProperty<double> BarRoomProperty =
        AvaloniaProperty.Register<SecretEditor, double>(nameof(BarRoom));

    private static double CaretWidth => Token.Of<double>("KpCaretWidth");

    private int _anchor;
    private int _caret;
    private IPointer? _drag;
    private DispatcherTimer? _blink;
    private bool _blinkOff;
    private readonly CaretLayer _caretLayer = new() { IsHitTestVisible = false, ClipToBounds = true };
    private Rect _caretBounds;
    private double _horizontalOffset;
    // Moves by the wheel, its thumb or the caret, and the lines drawn follow it a whole line at a time.
    private readonly ScrollBar _scrollBar = new() { Visibility = ScrollBarVisibility.Auto, Cursor = Cursor.Default };
    private readonly WrappedLines _lines = new();
    private bool _followsCaret;
    private bool _caretPlaced;
    private bool _trailing;
    private int _lengthSeen;
    private double? _verticalCaretX;
    private bool _menuOpen;

    // Whether a shown value was last drawn from its start, which it is until the keyboard is here.
    private bool _drawnFromStart = true;

    // Whether this editor's value is the one being typed: it took the keyboard last in its window. A menu or the window going takes the
    // keyboard elsewhere without making another value the one typed; only another control of the window taking it does.
    private bool _typing;
    private Window? _window;
    private IRevealSource? _source;
    private RevealedValue? _eye;
    private bool _measuredShown;

    static SecretEditor()
    {
        FocusableProperty.OverrideDefaultValue<SecretEditor>(true);
        AffectsRender<SecretEditor>(
            IsEffectivelyEnabledProperty, MaskedLengthProperty, FontFamilyProperty, FontSizeProperty, ForegroundProperty, CaretBrushProperty, SelectionBrushProperty,
            PlaceholderTextProperty, PlaceholderFontFamilyProperty, PlaceholderFontSizeProperty, CaretHeightProperty, AlwaysMaskedProperty, MaskSpacingProperty,
            ShowsWhileInFrontProperty, MaskedProperty, ReadsAtRestProperty, AcceptsReturnProperty, DrawsLinesProperty);
        AffectsMeasure<SecretEditor>(
            FontFamilyProperty, FontSizeProperty, LineHeightProperty, AcceptsReturnProperty, DrawsLinesProperty, BarRoomProperty, AlwaysMaskedProperty, ShowsWhileInFrontProperty, MaskedProperty, ReadsAtRestProperty, IsEffectivelyEnabledProperty);
    }

    public SecretEditor()
    {
        VisualChildren.Add(_caretLayer);
        _scrollBar.ValueChanged += (_, _) =>
        {
            InvalidateVisual();
            _caretLayer.InvalidateVisual();
        };
        FlowDirection = FlowDirection.LeftToRight;
        Cursor = new Cursor(StandardCursorType.Ibeam);

        // Opening a menu masks the value, so even a password in Edit cannot copy here.
        var paste = new MenuItem { Header = Strings.Paste };
        paste.Click += (_, _) => Paste();
        var select = new MenuItem { Header = Strings.SelectAll };
        select.Click += (_, _) => SelectAll();
        var menu = new BoxMenu
        {
            Items =
            {
                new MenuItem { Header = Strings.Cut, IsEnabled = false },
                new MenuItem { Header = Strings.Copy, IsEnabled = false },
                paste,
                select,
            },
        };
        menu.Opening += (_, _) =>
        {
            paste.IsEnabled = CanPaste;
            select.IsEnabled = Length > 0;
        };
        ContextFlyout = menu;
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

    internal TimeSpan CaretBlinkInterval
    {
        get => GetValue(CaretBlinkIntervalProperty);
        set => SetValue(CaretBlinkIntervalProperty, value);
    }

    internal IBrush? SelectionBrush
    {
        get => GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    internal ICommand? CopyValueCommand
    {
        get => GetValue(CopyValueCommandProperty);
        set => SetValue(CopyValueCommandProperty, value);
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

    internal double LineHeight
    {
        get => GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    /// <summary>How tall the caret is, centred on the line; unset, the line's height.</summary>
    internal double CaretHeight
    {
        get => GetValue(CaretHeightProperty);
        set => SetValue(CaretHeightProperty, value);
    }

    internal FontFamily PlaceholderFontFamily
    {
        get => GetValue(PlaceholderFontFamilyProperty);
        set => SetValue(PlaceholderFontFamilyProperty, value);
    }

    /// <summary>The placeholder's size, where it differs from the dots'; unset, the editor's own.</summary>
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

    internal bool ReadsAtRest
    {
        get => GetValue(ReadsAtRestProperty);
        set => SetValue(ReadsAtRestProperty, value);
    }

    internal bool AcceptsReturn
    {
        get => GetValue(AcceptsReturnProperty);
        set => SetValue(AcceptsReturnProperty, value);
    }

    internal bool DrawsLines
    {
        get => GetValue(DrawsLinesProperty);
        set => SetValue(DrawsLinesProperty, value);
    }

    internal double BarRoom
    {
        get => GetValue(BarRoomProperty);
        set => SetValue(BarRoomProperty, value);
    }

    // Whether the caret moves, and the value is drawn, in wrapped lines.
    private bool InLines => AcceptsReturn || DrawsLines;

    internal bool Masked
    {
        get => GetValue(MaskedProperty);
        set => SetValue(MaskedProperty, value);
    }

    /// <summary>Where the caret stands, from 0 to the value's length.</summary>
    internal int Caret => Math.Clamp(_caret, 0, Length);

    internal int SelectionStart => Math.Min(Math.Clamp(_anchor, 0, Length), Caret);

    internal int SelectionLength => Math.Abs(Math.Clamp(_anchor, 0, Length) - Caret);

    /// <summary>Focus stays independent of the blink phase because it also controls what may be revealed.</summary>
    internal bool HasCaret => IsKeyboardFocusWithin && IsEffectivelyEnabled && IsEffectivelyVisible && !_menuOpen && InFront;

    internal bool DrawsCaret => HasCaret && SelectionLength == 0 && !_blinkOff;

    /// <summary>
    /// Whether the field may show its value. A form's eye, the window and the editor's focus govern this independently of blinking.
    /// </summary>
    internal bool ShowsValue => ReadsAtRest || (!Masked && (AlwaysMasked ? _eye?.IsRevealed == true && (HasCaret || DrawsLines) : ShowsWhileInFront ? InFront && IsEffectivelyEnabled : HasCaret));

    internal void ShowFromEye(RevealedValue? eye)
    {
        if (ReferenceEquals(_eye, eye))
        {
            return;
        }

        _eye = eye;

        if (InLines)
        {
            InvalidateMeasure();
        }

        RefreshCaret();
    }

    private string? ShownValue() => !ShowsValue ? null : AlwaysMasked ? _eye?.Rendered : Sink?.RevealEntered()?.Reveal();

    private bool InFront => _window is { IsActive: true, IsVisible: true } window && window.WindowState != WindowState.Minimized;

    private bool UsesStoredMask => ShowsWhileInFront && !IsKeyboardFocusWithin && !_typing && Length > 0;

    private int DotCount => UsesStoredMask ? Mask.StoredDots : Length;

    /// <summary>Whether the paste gesture or the Edit menu's Paste would paste here.</summary>
    internal bool CanPaste => Sink is not null;

    internal bool CanCopy => HasCaret && !AlwaysMasked && ShowsValue && Length > 0 && CopyValueCommand?.CanExecute(Sink) == true;

    internal void Copy()
    {
        if (CanCopy)
        {
            CopyValueCommand!.Execute(Sink);
        }
    }

    /// <summary>Types a line break in place of what is selected, for an owner whose Enter keeps the value.</summary>
    internal void TypeLineBreak()
    {
        if (Sink is { } lines)
        {
            var at = SelectionStart;
            lines.Insert(at, '\n', SelectionLength);
            MoveCaret(at + 1);
        }
    }

    internal void SelectAll() => Select(0, Length);

    /// <summary>Selects from <paramref name="anchor"/> to the caret at <paramref name="caret"/>, or only places the caret where the two are one.</summary>
    internal void Select(int anchor, int caret)
    {
        ResumeAfterMenu();
        MoveCaret(anchor);
        MoveCaret(caret, extend: true);
    }

    /// <summary>What the frame draws, for a test: the dots, or a marker that the value is drawn, never the value itself.</summary>
    internal string Drawn => ShowsValue ? "(value)" : new string('•', DotCount);

    private int Length => Sink?.Length ?? 0;

    /// <summary>Inserts what is on the clipboard where the caret stands.</summary>
    internal void Paste()
    {
        if (Sink is { } sink)
        {
            ResumeAfterMenu();
            PasteCompleted = PasteAsync(sink);
        }
    }

    /// <summary>The paste this control last started, for a test to await.</summary>
    internal Task PasteCompleted { get; private set; } = Task.CompletedTask;

    private async Task PasteAsync(ICaretSink sink)
    {
        var at = SelectionStart;
        var added = await sink.PasteAt(at, SelectionLength).ConfigureAwait(true);
        if (added > 0 && ReferenceEquals(sink, Sink))
        {
            MoveCaret(at + added);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == AcceptsReturnProperty || change.Property == DrawsLinesProperty)
        {
            HoldScrollBar();
        }

        if (change.Property == SinkProperty)
        {
            if (!PasteCompleted.IsCompleted)
            {
                (change.OldValue as ICaretSink)?.CancelPaste();
            }

            WatchValue(_window is null ? null : Sink?.RevealEntered());
            ResetPosition();
        }
        else if (change.Property == MaskedLengthProperty && Length != _lengthSeen)
        {
            ResetPosition();
        }
        else if (change.Property == MaskedProperty || change.Property == ReadsAtRestProperty || change.Property == IsEffectivelyEnabledProperty || change.Property == IsVisibleProperty || change.Property == CaretBlinkIntervalProperty)
        {
            RefreshCaret();
        }
        else if (change.Property == FontFamilyProperty || change.Property == FontSizeProperty || change.Property == MaskSpacingProperty
            || change.Property == ForegroundProperty || change.Property == CaretBrushProperty || change.Property == CaretHeightProperty)
        {
            _caretLayer.InvalidateVisual();
        }
    }

    // An editor of one line has none, whose buttons a screen reader would name.
    private void HoldScrollBar()
    {
        if (InLines == VisualChildren.Contains(_scrollBar))
        {
            return;
        }

        if (InLines)
        {
            LogicalChildren.Add(_scrollBar);
            VisualChildren.Add(_scrollBar);
        }
        else
        {
            VisualChildren.Remove(_scrollBar);
            LogicalChildren.Remove(_scrollBar);
        }
    }

    // A generated value may have the same length as the one it replaced.
    private void WatchValue(IRevealSource? source)
    {
        if (_source is not null)
        {
            _source.Changed -= OnValueChanged;
        }

        _source = source;
        if (_source is not null)
        {
            _source.Changed += OnValueChanged;
        }
    }

    private void OnValueChanged(object? sender, EventArgs e) => ResetPosition();

    private void ResetPosition()
    {
        _anchor = _caret = _lengthSeen = Length;
        _trailing = false;
        _caretPlaced = false;
        _verticalCaretX = null;
        if (InLines)
        {
            _followsCaret = IsKeyboardFocusWithin;
            InvalidateMeasure();
        }

        RefreshCaret();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RevealedValue.HidingAll += OnMenuOpened;

        if (TopLevel.GetTopLevel(this) is Window window)
        {
            _window = window;
            window.AddHandler(GotFocusEvent, OnWindowFocused, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            window.PropertyChanged += OnWindowPropertyChanged;
            WatchValue(Sink?.RevealEntered());
            RefreshCaret();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        RevealedValue.HidingAll -= OnMenuOpened;
        _drag?.Capture(null);
        _blink?.Stop();
        WatchValue(null);
        _lines.Forget();
        if (!PasteCompleted.IsCompleted)
        {
            Sink?.CancelPaste();
        }

        _anchor = _caret;

        if (_window is { } window)
        {
            window.RemoveHandler(GotFocusEvent, OnWindowFocused);
            window.PropertyChanged -= OnWindowPropertyChanged;
            _window = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnMenuOpened()
    {
        _menuOpen = true;
        RefreshCaret();
    }

    // Native menus can leave focus here. Even a refused paste must show the selection under the mask.
    private void ResumeAfterMenu()
    {
        if (_menuOpen)
        {
            _menuOpen = false;
            RefreshCaret();
        }
    }

    private void OnWindowFocused(object? sender, FocusChangedEventArgs e)
    {
        // A form's field that hands the keyboard on to this editor says so after the editor has it.
        if (_typing && e.Source is Visual focused && !ReferenceEquals(focused, this) && !this.IsVisualAncestorOf(focused)
            && !(focused is MaskedInput field && ReferenceEquals(field.Editor, this)))
        {
            _typing = false;
            InvalidateVisual();
        }
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        // The window's Activated comes before it says it is active, too early to lay out a value that shows.
        if (change.Property == WindowBase.IsActiveProperty || change.Property == Window.WindowStateProperty || change.Property == IsVisibleProperty)
        {
            RefreshCaret();
        }
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _menuOpen = false;
        _drawnFromStart &= e.NavigationMethod == NavigationMethod.Pointer;
        _typing = true;

        if (e.NavigationMethod != NavigationMethod.Pointer)
        {
            FollowCaret();
        }

        RefreshCaret();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _drawnFromStart = true;
        RefreshCaret();
    }

    private void RefreshCaret()
    {
        _blink?.Stop();
        _blinkOff = false;
        InvalidateVisual();
        _caretLayer.InvalidateVisual();

        // Measured while hidden, as in a window that was not in front, it has one line's height.
        if (InLines && ShowsValue && !_measuredShown)
        {
            InvalidateMeasure();
        }

        if (!HasCaret)
        {
            _drag?.Capture(null);
            return;
        }

        if (SelectionLength > 0 || CaretBlinkInterval <= TimeSpan.Zero)
        {
            return;
        }

        if (_blink is null)
        {
            _blink = new DispatcherTimer();
            _blink.Tick += OnBlink;
        }

        _blink.Interval = CaretBlinkInterval;
        _blink.Start();
    }

    private void OnBlink(object? sender, EventArgs e)
    {
        if (!HasCaret)
        {
            _blink?.Stop();
            return;
        }

        _blinkOff = !_blinkOff;
        _caretLayer.InvalidateVisual();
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

        // The press is on the value as it was drawn without the keyboard, from its start, not scrolled to where the caret last was.
        if (_drawnFromStart && ShowsValue && !InLines)
        {
            _caret = 0;
        }

        _drawnFromStart = false;
        if (e.ClickCount >= 3 || (e.ClickCount == 2 && !SelectsWords()))
        {
            SelectAll();
        }
        else
        {
            MoveFromPointer(e, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            if (e.ClickCount == 2 && ShownValue() is { } shown)
            {
                var (start, end) = SecretSelection.WordAt(shown, Caret);
                _anchor = start;
                MoveCaret(end, extend: true);
            }
            else
            {
                _drag = e.Pointer;
                _drag.Capture(this);
            }
        }

        e.Handled = true;
    }

    // Two presses take a word of a text in lines, and the whole of any other secret.
    private bool SelectsWords() => InLines && ShownValue() is { } shown && (AcceptsReturn || SecretField.HasLines(shown));

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerMoved(e);
        if (e.Pointer == _drag)
        {
            MoveFromPointer(e, extend: true);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerReleased(e);
        if (e.Pointer == _drag)
        {
            MoveFromPointer(e, extend: true);
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _drag = null;
        base.OnPointerCaptureLost(e);
    }

    private void MoveFromPointer(PointerEventArgs e, bool extend)
    {
        var point = e.GetPosition(this);
        if (InLines && ShownValue() is { Length: > 0 } shown)
        {
            using var text = Lines(shown, Bounds.Width);
            var hit = text.HitTestPoint(new Point(point.X, point.Y + LinesAbove)).CharacterHit;
            MoveCaret(hit.FirstCharacterIndex + hit.TrailingLength, extend, hit.TrailingLength > 0);
        }
        else
        {
            MoveCaret(CaretAt(point.X), extend);
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (Sink is { } sink && e.Text is { Length: > 0 } text)
        {
            var at = SelectionStart;
            var selected = SelectionLength;
            var changed = false;

            foreach (var c in text)
            {
                // A control character is a keystroke, not part of the value.
                if (!char.IsControl(c))
                {
                    var before = sink.Length;
                    sink.Insert(at, c, selected);

                    // Typing over a generated value replaces it whole, so the caret follows what is there now.
                    at = sink.Length == before - selected + 1 ? at + 1 : sink.Length;
                    selected = 0;
                    changed = true;
                }
            }

            if (changed)
            {
                MoveCaret(at);
            }
        }

        e.Handled = true;
        base.OnTextInput(e);
    }

    // The pane must decide whether to reveal before its tunnelling key handler changes the mask.
    internal static bool KeepsMask(KeyEventArgs e) =>
        e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
        || (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.A or Key.C or Key.V or Key.X or Key.Insert)
        || (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Key is Key.Insert or Key.Delete or Key.Left or Key.Right or Key.Home or Key.End or Key.Up or Key.Down);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var command = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        var extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var toEdge = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        ResumeAfterMenu();

        switch (e.Key)
        {
            case Key.Left or Key.Right when !extend && SelectionLength > 0:
                MoveCaret(e.Key == Key.Left ? SelectionStart : SelectionStart + SelectionLength);
                e.Handled = true;
                break;

            case Key.Left or Key.Right when InLines && ShowsValue && e.KeyModifiers.HasFlag(KeyModifiers.Meta):
                MoveInLines(e.Key == Key.Left ? Key.Home : Key.End, extend);
                e.Handled = true;
                break;

            case Key.Left:
                MoveCaret(toEdge ? 0 : Sink?.GraphemeAt(Caret - 1).Start ?? 0, extend);
                e.Handled = true;
                break;

            case Key.Right:
                MoveCaret(toEdge ? Length : Sink?.GraphemeAt(Caret).End ?? 0, extend, trailing: true);
                e.Handled = true;
                break;

            case Key.Up or Key.Down or Key.Home or Key.End when InLines && ShowsValue && !toEdge:
                MoveInLines(e.Key, extend);
                e.Handled = true;
                break;

            case Key.Home or Key.Up:
                MoveCaret(0, extend);
                e.Handled = true;
                break;

            case Key.End or Key.Down:
                MoveCaret(Length, extend);
                e.Handled = true;
                break;

            case Key.A when command:
                SelectAll();
                e.Handled = true;
                break;

            case Key.C when command:
                // A repeat must not turn a Copy refused under the mask into a later release.
                RowKeys.WaitForRelease(this, Key.C);
                Copy();
                e.Handled = true;
                break;

            // Only the explicit Copy shortcut can send a password out. Cut and undo stay off.
            case Key.X or Key.Insert when command:
            case Key.Z or Key.Y when toEdge:
            case Key.Delete when e.KeyModifiers == KeyModifiers.Shift:
                e.Handled = true;
                break;

            case Key.Back or Key.Delete when Sink is { } sink:
                var at = SelectionStart;
                var selected = SelectionLength;
                if (selected > 0)
                {
                    sink.RemoveAt(at, selected);
                }
                else if (e.Key == Key.Back && at > 0)
                {
                    var before = sink.Length;
                    sink.RemoveAt(at - 1);
                    at -= before - sink.Length;
                }
                else if (e.Key == Key.Delete && at < sink.Length)
                {
                    sink.RemoveAt(at);
                }

                MoveCaret(at);
                e.Handled = true;
                break;

            case Key.V when command:
            case Key.Insert when e.KeyModifiers == KeyModifiers.Shift:
                Paste();
                e.Handled = true;
                break;

            case Key.Enter when AcceptsReturn && e.KeyModifiers == KeyModifiers.None && Sink is not null:
                TypeLineBreak();
                e.Handled = true;
                break;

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

    private void MoveCaret(int to, bool extend = false, bool trailing = false)
    {
        if (!PasteCompleted.IsCompleted)
        {
            Sink?.CancelPaste();
        }

        _verticalCaretX = null;
        _caret = Math.Clamp(to, 0, Length);

        // A dot or a glyph boundary can fall inside a single text element.
        if (_caret > 0 && _caret < Length && Sink is { } sink)
        {
            var (start, end) = sink.GraphemeAt(_caret);
            _caret = _caret - start < end - _caret ? start : end;
        }

        if (!extend)
        {
            _anchor = _caret;
        }

        _trailing = trailing;
        _lengthSeen = Length;
        _caretPlaced = true;
        FollowCaret();
        RefreshCaret();
    }

    private void FollowCaret()
    {
        if (InLines)
        {
            _followsCaret = true;
            InvalidateArrange();
        }
    }

    private void MoveInLines(Key key, bool extend)
    {
        if (ShownValue() is not { Length: > 0 } shown)
        {
            return;
        }

        using var text = Lines(shown, Bounds.Width);
        var (position, trailing, column) = SecretSelection.MoveInLines(text, key, Caret, _trailing, _verticalCaretX);
        MoveCaret(position, extend, trailing);
        _verticalCaretX = column;
    }

    private int CaretAt(double x)
    {
        if (!ShowsValue && !IsKeyboardFocusWithin)
        {
            return Length;
        }

        var shown = ShownValue();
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
            return Hit(line, new Point(x, CaretLine(line, count).Center.Y), count);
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
        var width = line?.WidthIncludingTrailingWhitespace ?? DotWidth(length, step);
        _horizontalOffset = StaysAtStart(line) ? 0 : Scroll(_horizontalOffset, x, x + CaretWidth, width + CaretWidth, Bounds.Width);
        return (x, _horizontalOffset);
    }

    // A shown value nobody types in keeps its start in view.
    private bool StaysAtStart(TextLayout? shown) => shown is not null && !IsKeyboardFocusWithin;

    // The line the caret is on, which a one-line editor draws alone when its value has several.
    private Rect CaretLine(TextLayout text, int length)
    {
        var caret = SecretSelection.CaretBounds(text, Math.Min(Caret, length), _trailing);
        return caret.Height > 0 ? caret : caret.WithHeight(Layout("•").Height);
    }

    /// <summary>How much of the wrapped lines is scrolled past the editor's top: whole lines, so none is cut there.</summary>
    internal double LinesAbove => Math.Min(Math.Round(_scrollBar.Value / LineStep) * LineStep, _scrollBar.Maximum);

    // Layout rounds to the display's pixels, so lines that fit can pass the room by less than one.
    private void ScrollLines(Size room)
    {
        var shown = ShownValue();
        var past = string.IsNullOrEmpty(shown) ? 0 : _lines.Height - room.Height;
        _scrollBar.Maximum = past > 0.5 ? past : 0;
        _scrollBar.ViewportSize = room.Height;
        _scrollBar.LargeChange = room.Height;
        _scrollBar.SmallChange = LineStep;

        if (_followsCaret && _scrollBar.Maximum > 0)
        {
            // Lines too many to show at once are entered at their start, where they read, so opening Edit scrolls nothing.
            if (!_caretPlaced)
            {
                _anchor = _caret = 0;
            }

            var caret = _lines.Caret(shown!, LinesStyle, Caret, _trailing);
            _scrollBar.Value = -Scroll(-LinesAbove, caret.Top, caret.Bottom, _lines.Height, room.Height);
        }

        _followsCaret = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerWheelChanged(e);

        // At either end the wheel is the page's again.
        var to = Math.Clamp(_scrollBar.Value - (e.Delta.Y * LineScroll.LinesPerNotch * LineStep), 0, _scrollBar.Maximum);
        if (!e.Handled && to != _scrollBar.Value)
        {
            _scrollBar.Value = to;
            e.Handled = true;
        }
    }

    // Keep the viewport still when a click or drag moves the caret inside it.
    private static double Scroll(double offset, double start, double end, double extent, double viewport) =>
        Math.Clamp(Math.Min(Math.Max(offset, -start), viewport - end), Math.Min(0, viewport - extent), 0);

    private double DotWidth(int count, double step) => count == 0 ? 0 : (count * step) - MaskSpacing;

    private double DotStep(FormattedText dot) => dot.WidthIncludingTrailingWhitespace + MaskSpacing;

    protected override Size MeasureOverride(Size availableSize)
    {
        _caretLayer.Measure(availableSize);
        if (InLines)
        {
            _scrollBar.Measure(availableSize);
        }

        // Whatever changed the value or how it wraps asks to be measured again.
        _lines.Forget();
        _measuredShown = ShowsValue;
        var line = InLines ? LineStep : Layout("•").Height;

        // Lines shown take their wrapped height; masked or empty, they take one line.
        if (InLines && ShownValue() is { Length: > 0 } shown && double.IsFinite(availableSize.Width))
        {
            PlaceLines(shown, availableSize.Width);
            return new Size(0, Math.Max(line, _lines.Height));
        }

        return new Size(0, line);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _caretLayer.Arrange(new Rect(finalSize));
        if (InLines)
        {
            ScrollLines(finalSize);
            _scrollBar.Arrange(new Rect(finalSize.Width - _scrollBar.DesiredSize.Width, 0, _scrollBar.DesiredSize.Width, finalSize.Height));
        }

        return finalSize;
    }

    // The row can grow past the page's end as lines are pasted or typed, which must not take the caret out of view.
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnSizeChanged(e);

        if (e.HeightChanged && IsKeyboardFocusWithin)
        {
            Dispatcher.UIThread.Post(this.BringIntoView, DispatcherPriority.Loaded);
        }
    }

    // A blink redraws this line alone, without requesting another string from the secret buffer.
    private sealed class CaretLayer : Control
    {
        public override void Render(DrawingContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (this.GetVisualParent() is SecretEditor { DrawsCaret: true } editor && (editor.CaretBrush ?? editor.Foreground) is { } brush)
            {
                // On whole pixels, as the platform's own caret is, since a caret a pixel wide would smear between two.
                var caret = editor._caretBounds;
                context.FillRectangle(brush, caret.WithX(Math.Floor(caret.X)).WithY(Math.Floor(caret.Y)));
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Transparent, bounds);

        var length = Length;

        if (length == 0 && PlaceholderText is { Length: > 0 } placeholder)
        {
            var words = Layout(placeholder, PlaceholderBrush ?? Foreground, isPlaceholder: true);
            context.DrawText(words, new Point(0, (bounds.Height - words.Height) / 2));
        }

        // The value is read for this frame alone and goes out of scope with it.
        var shown = ShownValue();

        if (InLines && shown is not null)
        {
            RenderLines(context, bounds, shown);
            return;
        }

        if (!Focusable && shown?.IndexOfAny(['\r', '\n']) is >= 0 and var end)
        {
            shown = string.Concat(shown.AsSpan(0, end), "…");
        }

        var text = shown is not null ? Layout(shown) : null;

        if (text is not null)
        {
            RevealedValue.Colour(text, shown!, DigitBrush, SymbolBrush);

            if (!Focusable)
            {
                text.MaxTextWidth = Math.Max(1, bounds.Width);
                text.MaxLineCount = 1;
                text.Trimming = TextTrimming.CharacterEllipsis;
            }
        }

        // An empty field takes a dot's line height.
        var dot = Layout("•");
        var step = DotStep(dot);
        using var layout = shown is null ? null : SingleLine(shown);
        var (caretX, offset) = SingleLineCaret(layout, shown?.Length ?? length, step);
        var several = layout is not null && layout.TextLines.Count > 1 ? CaretLine(layout, shown!.Length) : (Rect?)null;
        var lineHeight = several?.Height ?? (text is { } line && shown!.Length > 0 ? line.Height : dot.Height);
        var lineTop = (bounds.Height - lineHeight) / 2;
        var top = lineTop - (several?.Top ?? 0);

        using (context.PushClip(several is null ? bounds : new Rect(0, lineTop, bounds.Width, lineHeight)))
        {
            if (HasCaret && SelectionLength > 0 && SelectionBrush is { } selection)
            {
                if (layout is not null)
                {
                    SecretSelection.Highlight(context, layout, selection, SelectionStart, SelectionLength, new Vector(offset, top));
                }
                else
                {
                    var left = DotWidth(SelectionStart, step);
                    var right = DotWidth(SelectionStart + SelectionLength, step);
                    context.FillRectangle(selection, new Rect(offset + left, top, right - left, lineHeight));
                }
            }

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

            var caretHeight = double.IsNaN(CaretHeight) ? lineHeight : Math.Min(CaretHeight, lineHeight);
            _caretBounds = new Rect(offset + caretX, lineTop + ((lineHeight - caretHeight) / 2), CaretWidth, caretHeight);
        }
    }

    // Lines shown wrap to the editor's width from its top, the caret where the text puts its position, unless it is scrolled out of view.
    private void RenderLines(DrawingContext context, Rect bounds, string shown)
    {
        PlaceLines(shown, bounds.Width);
        var caret = _lines.Caret(shown, LinesStyle, Math.Min(Caret, shown.Length), _trailing);
        var offset = -LinesAbove;

        using (context.PushClip(bounds))
        {
            _lines.Draw(context, shown, LinesStyle, bounds, offset, HasCaret ? SelectionBrush : null, SelectionStart, SelectionLength);

            var top = offset + caret.Top;
            _caretBounds = top + caret.Height > 0 && top < bounds.Height ? new Rect(caret.Left, top, CaretWidth, caret.Height) : default;
        }
    }

    // A note reads as words do; any other secret's digits and symbols stand out and its lines fill the row, as where it is only read.
    private LineStyle LinesStyle => new(FontFamily, FontSize, LineStep, Foreground, AcceptsReturn ? null : DigitBrush, AcceptsReturn ? null : SymbolBrush, Fills: !AcceptsReturn);

    private double LineStep => double.IsNaN(LineHeight) ? Layout("•").Height : LineHeight;

    private void PlaceLines(string shown, double width) => _lines.Measure(shown, LinesStyle, LineWidth(width), 0);

    private TextLayout SingleLine(string shown) => new(shown, new Typeface(FontFamily), FontSize, Foreground);

    // The value's lines wrapped to the editor's width, in its face, leaving room for the caret at a line's end.
    private TextLayout Lines(string shown, double width) =>
        LinesStyle.Layout(shown, LineWidth(width), 0);

    /// <summary>Whether it still knows where a shown value's lines are.</summary>
    internal bool HasPlacedLines => _lines.Height > 0;

    private double LineWidth(double width) => Math.Max(1, width - Math.Max(CaretWidth, BarRoom));

    private FormattedText Layout(string drawn, IBrush? brush = null, bool isPlaceholder = false) =>
        new(
            drawn,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(isPlaceholder ? PlaceholderFontFamily : FontFamily),
            isPlaceholder && !double.IsNaN(PlaceholderFontSize) ? PlaceholderFontSize : FontSize,
            brush ?? Foreground);

    /// <summary>A peer with a name and no value pattern: nothing on the accessibility bus returns what is typed here.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);
}
