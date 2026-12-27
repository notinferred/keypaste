using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A cell that shows dots, and shows a value from when somebody asks until they hide it, they leave it,
/// its window stops being in front of them or Hide a revealed value after passes.
/// </summary>
/// <remarks>
/// <para>
/// <b>A harder case than <see cref="MaskedInput"/>, and the difference is worth stating.</b>
/// MaskedInput's answer to T-22 is that it holds no password at all, so there is nothing for a peer
/// to return. That answer is unavailable here: putting the characters on the screen is the entire
/// feature. What is claimed instead is narrower and checkable: the value exists in this control only
/// while it is shown, it is drawn rather than handed to a control that publishes text, and no
/// accessibility path returns it.
/// </para>
/// <para>
/// <b><see cref="TextBlock"/> was ruled out, and not for the reason <c>TextBox</c> was.</b> Avalonia
/// 12.1.0 ships <c>TextBlockAutomationPeer</c>, whose name comes from the control's text, so a
/// TextBlock publishes a secret over AT-SPI as the automation <em>name</em> rather than through a
/// value pattern. That is a different property on the same bus, and T-22's original wording, which
/// reasons entirely about <c>IValueProvider</c>, does not cover it. <c>SelectableTextBlock</c> is
/// worse again, with a clipboard path outside the app's clearing clipboard.
/// </para>
/// <para>
/// <b>The value is not a styled property.</b> A <c>StyledProperty&lt;string&gt;</c> would put it in
/// the property store, where it is readable through <c>GetValue</c>, bindable, visible to a
/// diagnostics overlay, and retained for the control's lifetime rather than the reveal's. It is a
/// private field, cleared when the value is hidden, and this control draws it itself.
/// <see cref="SourceProperty"/> carries the <em>row</em>, which knows how to read a value; it never
/// carries the value.
/// </para>
/// <para>
/// <b>The honest limit, stated rather than papered over.</b> Drawing text needs a
/// <see cref="FormattedText"/>, which takes a <c>string</c>. So while it is shown the value exists in
/// this process as a string the runtime will not let anyone wipe: the same limit MaskedInput already
/// records for its keystrokes, and T-18's territory unchanged. What the design buys is that the string
/// is not in a control that publishes it and not on the clipboard. A screenshot, a screen recording, a
/// remote-desktop session and a shoulder all still see it, and SECURITY.md says so.
/// </para>
/// </remarks>
internal class RevealedValue : Control
{
    /// <summary>How many characters the hidden value has. All this control knows at rest.</summary>
    internal static readonly StyledProperty<int> MaskedLengthProperty =
        AvaloniaProperty.Register<RevealedValue, int>(nameof(MaskedLength));

    /// <summary>The row to ask for a value. Never the value itself.</summary>
    internal static readonly StyledProperty<IRevealSource?> SourceProperty =
        AvaloniaProperty.Register<RevealedValue, IRevealSource?>(nameof(Source));

    internal static readonly StyledProperty<FontFamily> FontFamilyProperty =
        AvaloniaProperty.Register<RevealedValue, FontFamily>(nameof(FontFamily), FontFamily.Default);

    internal static readonly StyledProperty<FontFamily?> ShownFontFamilyProperty =
        AvaloniaProperty.Register<RevealedValue, FontFamily?>(nameof(ShownFontFamily));

    /// <summary>The size to draw at: a masked value stays at 14px or larger. Until a style sets it, it is the platform's own text size, as text of size 0 can't be measured.</summary>
    internal static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<RevealedValue, double>(nameof(FontSize), TextElement.FontSizeProperty.GetDefaultValue(typeof(TextBlock)));

    /// <summary>Optional type size for the revealed text, leaving the mask at its own size.</summary>
    internal static readonly StyledProperty<double?> ShownFontSizeProperty =
        AvaloniaProperty.Register<RevealedValue, double?>(nameof(ShownFontSize));

    /// <summary>How far apart the lines of a shown value are; its face's own height when unset.</summary>
    internal static readonly StyledProperty<double> LineHeightProperty =
        AvaloniaProperty.Register<RevealedValue, double>(nameof(LineHeight), double.NaN);

    internal static readonly StyledProperty<bool> FillsLinesProperty =
        AvaloniaProperty.Register<RevealedValue, bool>(nameof(FillsLines));

    /// <summary>The most lines a value read as lines lays out, or 0 for all of them.</summary>
    internal static readonly StyledProperty<int> MaxLinesProperty =
        AvaloniaProperty.Register<RevealedValue, int>(nameof(MaxLines));

    internal static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<RevealedValue, IBrush?>(nameof(Foreground));

    /// <summary>What a shown value is drawn on, covering whatever sits under the control; none by default.</summary>
    internal static readonly StyledProperty<IBrush?> RevealBackgroundProperty =
        AvaloniaProperty.Register<RevealedValue, IBrush?>(nameof(RevealBackground));

    /// <summary>How much of the clipping ancestor's right side a shown value leaves clear, for a row's actions and the Hide among them.</summary>
    internal static readonly StyledProperty<double> KeepsClearProperty =
        AvaloniaProperty.Register<RevealedValue, double>(nameof(KeepsClear));

    /// <summary>How much of the cell's end a shown value leaves clear, for icons that lie over the end of a value at rest and stay while it shows.</summary>
    internal static readonly StyledProperty<double> ShownEndInsetProperty =
        AvaloniaProperty.Register<RevealedValue, double>(nameof(ShownEndInset));

    /// <summary>Whether a shown value wraps within the width it has, taller instead of cut, for a cell whose width is fixed at rest.</summary>
    internal static readonly StyledProperty<bool> WrapsShownValueProperty =
        AvaloniaProperty.Register<RevealedValue, bool>(nameof(WrapsShownValue));

    /// <summary>Whether a shown value's face is only as wide as the value, inside the cell, rather than the whole cell and on past it.</summary>
    internal static readonly StyledProperty<bool> HugsShownValueProperty =
        AvaloniaProperty.Register<RevealedValue, bool>(nameof(HugsShownValue));

    /// <summary>Whether the dots and a shown value keep to the cell's end instead of its start.</summary>
    internal static readonly StyledProperty<bool> KeepsToEndProperty =
        AvaloniaProperty.Register<RevealedValue, bool>(nameof(KeepsToEnd));

    /// <summary>What a shown value's digits are drawn in, so a 0 never reads as an O; letters keep <see cref="Foreground"/>.</summary>
    internal static readonly StyledProperty<IBrush?> DigitBrushProperty =
        AvaloniaProperty.Register<RevealedValue, IBrush?>(nameof(DigitBrush));

    /// <summary>What a shown value's symbols are drawn in, so a | never reads as an l.</summary>
    internal static readonly StyledProperty<IBrush?> SymbolBrushProperty =
        AvaloniaProperty.Register<RevealedValue, IBrush?>(nameof(SymbolBrush));

    /// <summary>What the dots are drawn in, quieter than a shown value; the text's brush when unset.</summary>
    internal static readonly StyledProperty<IBrush?> MaskBrushProperty =
        AvaloniaProperty.Register<RevealedValue, IBrush?>(nameof(MaskBrush));

    /// <summary>Whether a value shown on one line asks only for its mask's room, cut at the cell's end, so a reveal changes nothing around the cell.</summary>
    internal static readonly StyledProperty<bool> KeepsMaskRoomProperty =
        AvaloniaProperty.Register<RevealedValue, bool>(nameof(KeepsMaskRoom));

    /// <summary>The room after each of the mask's dots, as the design's letter spacing sets them apart (DESIGN, mask).</summary>
    internal static readonly StyledProperty<double> MaskSpacingProperty =
        AvaloniaProperty.Register<RevealedValue, double>(nameof(MaskSpacing));

    /// <summary>Whether the value shows for as long as the control is on screen, as a link just made does: it takes no turn, no time runs and leaving the window keeps it.</summary>
    internal static readonly StyledProperty<bool> StaysShownProperty =
        AvaloniaProperty.Register<RevealedValue, bool>(nameof(StaysShown));

    /// <summary>How many dots every mask draws, whatever the value's length, so the mask tells nothing of it (DESIGN Type, Mono).</summary>
    internal const int MaskDots = Presentation.Mask.StoredDots;

    private static double RevealInset => Token.Of<double>("KpRevealInset");

    private string? _shown;
    private IRevealSource? _reading;
    private ITimer? _hides;
    private Window? _window;
    private Rect? _inView;
    private readonly WrappedLines _lines = new();

    public RevealedValue() => FlowDirection = FlowDirection.LeftToRight;

    static RevealedValue()
    {
        AffectsRender<RevealedValue>(MaskedLengthProperty, FontFamilyProperty, ShownFontFamilyProperty, FontSizeProperty, ShownFontSizeProperty, ForegroundProperty, RevealBackgroundProperty, KeepsToEndProperty, HugsShownValueProperty, DigitBrushProperty, SymbolBrushProperty, MaskBrushProperty, MaskSpacingProperty);
        AffectsMeasure<RevealedValue>(MaskedLengthProperty, FontFamilyProperty, ShownFontFamilyProperty, FontSizeProperty, ShownFontSizeProperty, LineHeightProperty, MaxLinesProperty, FillsLinesProperty, WrapsShownValueProperty, MaskSpacingProperty, FieldCell.BesideFirstLineProperty);
    }

    /// <summary>Whichever cell is showing a value now: the app shows one at a time.</summary>
    internal static RevealedValue? Shown { get; private set; }

    /// <summary><see cref="Shown"/> changed. Carries nothing, so nothing that listens can learn a value from it.</summary>
    internal static event Action? ShownChanged;

    /// <summary>Hides whatever is shown, for a vault whose contents just moved under it.</summary>
    internal static void HideShown()
    {
        Shown?.EndReveal();
        HidingAll?.Invoke();
    }

    /// <summary>Everything shown is being hidden, as a menu opens over the pane; a secret being edited masks too, its edit left open.</summary>
    internal static event Action? HidingAll;

    internal int MaskedLength
    {
        get => GetValue(MaskedLengthProperty);
        set => SetValue(MaskedLengthProperty, value);
    }

    internal IRevealSource? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    internal FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    /// <summary>The face of a shown value, leaving the dots in <see cref="FontFamily"/>, which draws both when this is unset.</summary>
    internal FontFamily? ShownFontFamily
    {
        get => GetValue(ShownFontFamilyProperty);
        set => SetValue(ShownFontFamilyProperty, value);
    }

    internal FontFamily RenderedFontFamily => IsRevealed ? ShownFontFamily ?? FontFamily : FontFamily;

    internal double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    internal double? ShownFontSize
    {
        get => GetValue(ShownFontSizeProperty);
        set => SetValue(ShownFontSizeProperty, value);
    }

    internal int MaxLines
    {
        get => GetValue(MaxLinesProperty);
        set => SetValue(MaxLinesProperty, value);
    }

    /// <summary>Whether a shown value's lines end only where the row does or at its own line breaks, as a key's do; words wrap between words.</summary>
    internal bool FillsLines
    {
        get => GetValue(FillsLinesProperty);
        set => SetValue(FillsLinesProperty, value);
    }

    private protected LineStyle LinesStyle => new(RenderedFontFamily, RenderedFontSize, LineHeight, Foreground, DigitBrush, SymbolBrush, FillsLines);

    // No row is wide enough for this many characters, so a long value is not laid out whole only to find that it is long.
    private const int _moreThanALine = 1024;

    private bool FitsOneLine(double width) =>
        _shown is { Length: < _moreThanALine } shown && !Presentation.SecretField.HasLines(shown)
        && Layout().WidthIncludingTrailingWhitespace <= width;

    // Only the lines in view are laid out for each frame, since a whole long value takes seconds.
    private bool ReadsAsLines => WrapsShownValue && !double.IsNaN(LineHeight) && _shown is not null;

    internal double LineHeight
    {
        get => GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    internal double RenderedFontSize => !IsRevealed ? FontSize : ShownFontSize ?? FontSize;

    internal IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    internal bool StaysShown
    {
        get => GetValue(StaysShownProperty);
        set => SetValue(StaysShownProperty, value);
    }

    internal double KeepsClear
    {
        get => GetValue(KeepsClearProperty);
        set => SetValue(KeepsClearProperty, value);
    }

    /// <summary>How wide a shown value may be drawn from the cell's left edge.</summary>
    internal double ShownRoom => Room(Bounds.Width);

    internal double ShownEndInset
    {
        get => GetValue(ShownEndInsetProperty);
        set => SetValue(ShownEndInsetProperty, value);
    }

    internal bool KeepsToEnd
    {
        get => GetValue(KeepsToEndProperty);
        set => SetValue(KeepsToEndProperty, value);
    }

    internal bool HugsShownValue
    {
        get => GetValue(HugsShownValueProperty);
        set => SetValue(HugsShownValueProperty, value);
    }

    internal bool WrapsShownValue
    {
        get => GetValue(WrapsShownValueProperty);
        set => SetValue(WrapsShownValueProperty, value);
    }

    internal bool KeepsMaskRoom
    {
        get => GetValue(KeepsMaskRoomProperty);
        set => SetValue(KeepsMaskRoomProperty, value);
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

    internal double MaskSpacing
    {
        get => GetValue(MaskSpacingProperty);
        set => SetValue(MaskSpacingProperty, value);
    }

    internal IBrush? MaskBrush
    {
        get => GetValue(MaskBrushProperty);
        set => SetValue(MaskBrushProperty, value);
    }

    internal IBrush? RevealBackground
    {
        get => GetValue(RevealBackgroundProperty);
        set => SetValue(RevealBackgroundProperty, value);
    }

    /// <summary>Whether the last value shown here was hidden by its time passing, rather than by anyone.</summary>
    internal bool TimedOut { get; private set; }

    /// <summary>Whether a value is on screen right now.</summary>
    internal bool IsRevealed => _shown is not null;

    /// <summary>
    /// How many characters of a long secret the cell keeps room for beside its buttons, so a revealed one is seldom cut: as many as fit beside
    /// the hover buttons' words in the item pane of a window at the design's 1280, past its 220 name column.
    /// </summary>
    internal const int SecretRoom = 27;

    /// <summary><see cref="SecretRoom"/> while the buttons show their keys too, on Windows and Linux Ctrl R, the widest.</summary>
    internal const int SecretRoomBesideKeys = 21;

    /// <summary>The width a long secret is given in a shown value's face and size, the same whatever the value holds.</summary>
    internal double RoomForASecret(bool besideKeys) =>
        Layout(new string('0', besideKeys ? SecretRoomBesideKeys : SecretRoom), isValue: false, ShownFontFamily ?? FontFamily, ShownFontSize ?? FontSize).WidthIncludingTrailingWhitespace;

    /// <summary>Whether a shown value needs more than the room kept for it beside its row's buttons and their keys.</summary>
    internal bool PassesItsRoom => _shown is not null && WrapsShownValue && !FitsOneLine(RoomForASecret(besideKeys: true));

    /// <summary>
    /// What is on screen: the value while shown, otherwise dots.
    /// </summary>
    /// <remarks>
    /// The generator uses the drawn text for hit testing while visible. This is never a bindable property.
    /// </remarks>
    internal string Rendered => _shown ?? (MaskedLength > 0 ? new string('•', MaskDots) : string.Empty);

    /// <summary>Whether a shown value is cut short of its end, so its tooltip draws it whole.</summary>
    internal bool IsCut { get; private set; }

    /// <summary>Shows the value, or hides it if it is shown.</summary>
    internal void ToggleReveal()
    {
        if (IsRevealed)
        {
            EndReveal();
        }
        else
        {
            BeginReveal();
        }
    }

    /// <summary>Asks the row for its value and draws it in place of any other cell's, and again whenever the row says its value moved on.</summary>
    /// <remarks>Idempotent: a second ask while already revealed does not ask twice. A row with nothing to give hands its slot straight back.</remarks>
    internal void BeginReveal()
    {
        if (_shown is not null || Source is not { } source)
        {
            return;
        }

        if (!StaysShown)
        {
            Shown?.EndReveal();
        }

        _shown = source.Reveal();

        if (_shown is null)
        {
            source.Conceal();
            return;
        }

        TimedOut = false;
        Read(source);

        if (!StaysShown)
        {
            WatchForLeaving();
            StartTime();
            Shown = this;
            ShownChanged?.Invoke();
        }

        InvalidateVisual();
        MeasureAgain();
    }

    /// <summary>Stops drawing the value and tells the row, even when nothing was shown, since a row may still hold the view model's single slot.</summary>
    internal void EndReveal()
    {
        StopShowing();
        Source?.Conceal();
        InvalidateVisual();
        MeasureAgain();
    }

    /// <summary>
    /// A new row to ask hides the old row's value.
    /// </summary>
    /// <remarks>
    /// Rows rebuilt or a template recycled onto another row arrive here as a new source, and without this
    /// one row's value would stay drawn under the next row's name. The old row is the one told, since it
    /// is the one holding the view model's reveal slot.
    /// </remarks>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property != SourceProperty)
        {
            return;
        }

        StopShowing();
        (change.OldValue as IRevealSource)?.Conceal();
        InvalidateVisual();
        MeasureAgain();
        ShowIfItStays();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowIfItStays();
    }

    private void ShowIfItStays()
    {
        if (StaysShown && this.IsAttachedToVisualTree())
        {
            BeginReveal();
        }
    }

    // Its cell measures too, since what the row's buttons may show depends on what is shown beside them.
    private void MeasureAgain()
    {
        InvalidateMeasure();
        this.FindAncestorOfType<FieldCell>()?.InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (dot, step) = Dot();
        var mask = MaskWidth(MaskedLength > 0 ? MaskDots : 0, step);

        if (_shown is null || (KeepsMaskRoom && !WrapsShownValue))
        {
            return new Size(mask, dot.Height);
        }

        if (ReadsAsLines)
        {
            var width = Math.Max(1, availableSize.Width - ShownEndInset);
            _lines.Measure(_shown, LinesStyle, width, MaxLines, FieldCell.GetBesideFirstLine(this));
            // The lines wrap in the room the row gives. Asking for their own width would show a value's length in the measures of what holds it.
            return new Size(mask, _lines.Height);
        }

        var text = Layout();

        var wraps = (HugsShownValue ? availableSize.Width - (2 * RevealInset) : availableSize.Width) - ShownEndInset;

        if (_shown is not null && WrapsShownValue && wraps is > 0 and < double.PositiveInfinity && text.Width > wraps)
        {
            text.MaxTextWidth = wraps;
        }

        return new Size(text.Width, Math.Max(dot.Height, dot.Baseline - text.Baseline + text.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        var cut = _shown is not null && !WrapsShownValue && Layout().WidthIncludingTrailingWhitespace > Room(finalSize.Width) - ShownEndInset + 1;

        if (cut != IsCut)
        {
            IsCut = cut;
            ToolTip.SetTip(this, cut ? new WholeValueTip(this) : null);
        }

        return arranged;
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Hit testing follows what is drawn, so the whole cell answers with its tooltip and not only the dots.
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Transparent, bounds);

        // A shown value in another face stays on the baseline of its row's, so it is level with its label.
        if (ReadsAsLines)
        {
            _lines.Draw(context, _shown!, LinesStyle, _inView ?? bounds, FirstBaseline(LinesStyle with { Face = FontFamily }) - FirstBaseline(LinesStyle));
            return;
        }

        var text = Layout();

        if (_shown is null)
        {
            // A cell narrower than the mask draws as many whole dots as it holds, never half of one.
            var (dot, step) = Dot();
            var dots = MaskedLength > 0 ? MaskDots : 0;

            if (bounds.Width > 0 && MaskWidth(dots, step) > bounds.Width)
            {
                dots = (int)((bounds.Width + MaskSpacing) / step);
            }

            // Inside a mirrored cell the mask keeps to the cell's start, as its note expects; only the letters stay left to right.
            var first = HasMirrorTransform != KeepsToEnd ? EndOffset(bounds.Width, MaskWidth(dots, step)) : 0;

            for (var i = 0; i < dots; i++)
            {
                context.DrawText(dot, new Point(first + (i * step), 0));
            }

            return;
        }

        // A shown value may run on over whatever lies to its right, on its own face, as far as the
        // clipping ancestor allows; past that it is cut with an ellipsis.
        var room = Room(bounds.Width) - ShownEndInset;
        var end = bounds.Width - ShownEndInset;

        var wraps = HugsShownValue ? end - (2 * RevealInset) : end;

        if (WrapsShownValue)
        {
            if (text.WidthIncludingTrailingWhitespace > wraps + 1)
            {
                text.MaxTextWidth = Math.Max(1, wraps);
            }
        }
        else if (text.WidthIncludingTrailingWhitespace > room + 1)
        {
            text.MaxLineCount = 1;
            text.MaxTextWidth = room;
            text.Trimming = TextTrimming.CharacterEllipsis;
        }

        // A face as wide as the value stays inside the cell, so the value ends its inset short of where the dots end.
        var drawn = text.WidthIncludingTrailingWhitespace;
        var hugged = Math.Min(drawn, Math.Max(0, end - (2 * RevealInset)));
        var start = !KeepsToEnd || HasMirrorTransform ? 0
            : HugsShownValue ? EndOffset(end - RevealInset, hugged)
            : EndOffset(end, drawn);
        var width = Math.Max(end, Math.Min(room, drawn + RevealInset));
        var over = Token.Of<double>("KpRevealOverhang");
        var face = HugsShownValue
            ? new Rect(start - RevealInset, -over, hugged + (2 * RevealInset), bounds.Height + (2 * over))
            : new Rect(-RevealInset, -over, width + RevealInset, bounds.Height + (2 * over));

        using (context.PushClip(face))
        {
            if (RevealBackground is { } background)
            {
                context.DrawRectangle(background, null, new RoundedRect(face, Token.Of<CornerRadius>("KpRevealRadius")));
            }

            context.DrawText(text, new Point(start, Dot().Dot.Baseline - text.Baseline));
        }
    }

    /// <summary>Where text <paramref name="drawn"/> wide starts so it ends at the cell's edge, on a whole device pixel so its glyphs stay crisp.</summary>
    private double EndOffset(double width, double drawn)
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        return Math.Floor(Math.Max(0, width - drawn) * scaling) / scaling;
    }

    private void Read(IRevealSource source)
    {
        _reading = source;
        source.Changed += OnReadingChanged;
    }

    /// <summary>Everything that ends a reveal comes through here, so none of it can leave a watcher behind.</summary>
    private void StopShowing()
    {
        _shown = null;
        _lines.Forget();
        EffectiveViewportChanged -= OnInViewChanged;
        _inView = null;
        _hides?.Dispose();
        _hides = null;

        if (IsCut)
        {
            IsCut = false;
            ToolTip.SetTip(this, null);
        }

        if (_reading is { } read)
        {
            read.Changed -= OnReadingChanged;
            _reading = null;
        }

        if (_window is { } window)
        {
            window.Deactivated -= OnWindowLeft;
            window.PropertyChanged -= OnWindowChanged;
            _window = null;
        }

        LayoutUpdated -= OnLayoutUpdated;

        if (ReferenceEquals(Shown, this))
        {
            Shown = null;
            ShownChanged?.Invoke();
        }
    }

    /// <summary>Starts the value's time on screen, Hide a revealed value after, or starts it again.</summary>
    private void StartTime()
    {
        _hides?.Dispose();

        // Each start makes a timer of its own, so one already on its way as the value's time began again hides nothing.
        ITimer? started = null;
        _hides = started = GetValue(CopyableValue.ClockProperty).CreateTimer(_ => UiThread.Post(() => EndTime(started)), null, Mask.HideRevealedAfter, Timeout.InfiniteTimeSpan);
    }

    private void EndTime(ITimer? passed)
    {
        if (_hides is not null && ReferenceEquals(_hides, passed))
        {
            TimedOut = true;
            EndReveal();
        }
    }

    private void WatchForLeaving()
    {
        LayoutUpdated += OnLayoutUpdated;

        if (WrapsShownValue)
        {
            EffectiveViewportChanged += OnInViewChanged;
        }

        if (TopLevel.GetTopLevel(this) is Window window)
        {
            _window = window;
            window.Deactivated += OnWindowLeft;
            window.PropertyChanged += OnWindowChanged;
        }
    }

    private void OnInViewChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        _inView = e.EffectiveViewport;
        InvalidateVisual();
    }

    private void OnWindowLeft(object? sender, EventArgs e) => EndReveal();

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (sender is Window window
            && ((change.Property == Window.WindowStateProperty && window.WindowState == WindowState.Minimized)
                || (change.Property == IsVisibleProperty && !window.IsVisible)))
        {
            EndReveal();
        }
    }

    // A panel that hides a cell, such as the item pane going into its edit form, leaves it attached.
    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!IsEffectivelyVisible)
        {
            EndReveal();
        }
    }

    private void OnReadingChanged(object? sender, EventArgs e)
    {
        if (_reading is not { } source)
        {
            return;
        }

        _shown = source.Reveal();
        _lines.Forget();

        if (_shown is null)
        {
            EndReveal();
            return;
        }

        if (source.ChangesByHand)
        {
            StartTime();
        }

        InvalidateVisual();
        MeasureAgain();
    }

    /// <summary>How wide a shown value may be drawn: the control's own width, inside the insets of a face that hugs it, or with another face, up to the clipping ancestor's edge.</summary>
    private double Room(double own)
    {
        if (HugsShownValue)
        {
            return Math.Max(0, own - (2 * RevealInset));
        }

        if (RevealBackground is null)
        {
            return Math.Max(0, own);
        }

        var clip = this.GetVisualAncestors().FirstOrDefault(ancestor => ancestor.ClipToBounds);

        if (clip is null || this.TranslatePoint(default, clip) is not { } origin)
        {
            return Math.Max(0, own);
        }

        return Math.Max(own, clip.Bounds.Width - origin.X - Token.Of<double>("KpRevealEdge") - KeepsClear);
    }

    /// <summary>
    /// Leaving the visual tree hides the value.
    /// </summary>
    /// <remarks>
    /// The lock path: <c>ShellViewModel</c> replaces its content rather than hiding it, so a control
    /// showing a value at the moment the vault locks is detached rather than told.
    /// </remarks>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        EndReveal();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// A peer that contributes nothing to the automation tree.
    /// </summary>
    /// <remarks>
    /// Stronger than <see cref="MaskedInput"/>'s <c>ControlAutomationPeer</c>, and correctly so.
    /// MaskedInput needs a name and focus because somebody using a screen reader has to know where
    /// their password is going. A value cell needs neither: the button beside it is what carries
    /// the name, and it names the variable rather than what the variable holds.
    /// </remarks>
    protected override AutomationPeer OnCreateAutomationPeer() => new NoneAutomationPeer(this);

    // One of the mask's dots, and how far each starts from the one before.
    private (FormattedText Dot, double Step) Dot()
    {
        var dot = Layout("•");
        return (dot, dot.WidthIncludingTrailingWhitespace + MaskSpacing);
    }

    private static double FirstBaseline(in LineStyle style)
    {
        using var text = style.Layout("0", double.PositiveInfinity, 1);
        return text.Baseline;
    }

    private double MaskWidth(int dots, double step) => dots == 0 ? 0 : (dots * step) - MaskSpacing;

    private FormattedText Layout(string? drawn = null) => Layout(drawn ?? Rendered, drawn is null, drawn is null ? RenderedFontFamily : FontFamily, drawn is null ? RenderedFontSize : FontSize);

    private FormattedText Layout(string drawn, bool isValue, FontFamily face, double size)
    {
        var text = new FormattedText(
            drawn,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(face),
            size,
            _shown is null ? MaskBrush ?? Foreground : Foreground);

        if (!double.IsNaN(LineHeight))
        {
            text.LineHeight = LineHeight;
        }

        if (isValue && _shown is not null)
        {
            // Default trimming can collapse an unbroken line before a newline to a single ellipsis.
            if (WrapsShownValue)
            {
                text.Trimming = TextTrimming.None;
            }

            Colour(text, drawn, DigitBrush, SymbolBrush);
        }

        return text;
    }

    /// <summary>Draws each run of digits and of symbols in its own brush, leaving letters and spaces in the text's.</summary>
    internal static void Colour(FormattedText text, string shown, IBrush? digits, IBrush? symbols)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(shown);

        foreach (var (start, length, isDigit) in Tinted(shown))
        {
            if ((isDigit ? digits : symbols) is { } brush)
            {
                text.SetForegroundBrush(brush, start, length);
            }
        }
    }

    /// <summary>Each run of digits and of symbols; letters and spaces, which keep the text's brush, are left out.</summary>
    internal static IEnumerable<(int Start, int Length, bool IsDigit)> Tinted(string shown)
    {
        var start = 0;

        while (start < shown.Length)
        {
            var kind = KindOf(shown[start]);
            var end = start + 1;

            while (end < shown.Length && KindOf(shown[end]) == kind)
            {
                end++;
            }

            if (kind != CharacterKind.Letter)
            {
                yield return (start, end - start, kind == CharacterKind.Digit);
            }

            start = end;
        }
    }

    private static CharacterKind KindOf(char character) =>
        char.IsDigit(character) ? CharacterKind.Digit
        : char.IsLetter(character) || char.IsWhiteSpace(character) || char.IsSurrogate(character) || char.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? CharacterKind.Letter
        : CharacterKind.Symbol;

    private enum CharacterKind
    {
        Letter,
        Digit,
        Symbol,
    }

    /// <summary>
    /// A cut value's tooltip, which draws the cell's own value from the cell and holds none of it.
    /// </summary>
    /// <remarks>A string tooltip would be a TextBlock, whose peer publishes its text (T-22); this has no peer and no text property.</remarks>
    private sealed class WholeValueTip(RevealedValue cell) : Control
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            if (cell._shown is null)
            {
                return default;
            }

            var text = cell.Layout();
            text.MaxTextWidth = Math.Min(Token.Of<double>("KpRevealTipWidth"), availableSize.Width);
            return new Size(text.WidthIncludingTrailingWhitespace, text.Height);
        }

        public override void Render(DrawingContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (cell._shown is null)
            {
                return;
            }

            var text = cell.Layout();
            text.MaxTextWidth = Math.Max(1, Bounds.Width);
            context.DrawText(text, default);
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new NoneAutomationPeer(this);
    }
}
