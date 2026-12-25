using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A long text's lines, wherever it is read: its first ones and Show all, which opens the rest in place and then says Show less.
/// </summary>
/// <remarks>
/// It holds text to select or a <see cref="RevealedValue"/>, and counts only heights, so it never holds or says a hidden one's text. The text
/// keeps every line while folded, so Select All and Copy take the whole; only what is drawn is folded.
/// </remarks>
[TemplatePart(_areaPart, typeof(FoldedLinesArea))]
[TemplatePart(_togglePart, typeof(ShowAllButton))]
internal sealed class FoldedLines : ContentControl
{
    /// <summary>How many lines show while folded, counted as they wrap.</summary>
    internal static readonly StyledProperty<int> LinesKeptProperty =
        AvaloniaProperty.Register<FoldedLines, int>(nameof(LinesKept), 6);

    /// <summary>The fewest lines worth folding away; fewer show whole.</summary>
    internal static readonly StyledProperty<int> FewestFoldedProperty =
        AvaloniaProperty.Register<FoldedLines, int>(nameof(FewestFolded), 2);

    /// <summary>The most lines what it holds needs to lay out: while folded, as many as tell whether to fold, however long it is; open, 0 for all.</summary>
    internal static readonly DirectProperty<FoldedLines, int> LinesNeededProperty =
        AvaloniaProperty.RegisterDirect<FoldedLines, int>(nameof(LinesNeeded), lines => lines.LinesNeeded);

    /// <summary>Whether every line shows. The item it is read in keeps it, so all the long texts of one item open and fold together.</summary>
    internal static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<FoldedLines, bool>(nameof(IsOpen), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>How far apart the lines of what it holds are.</summary>
    internal static readonly StyledProperty<double> LineHeightProperty =
        AvaloniaProperty.Register<FoldedLines, double>(nameof(LineHeight));

    /// <summary>Whether it holds enough lines to fold.</summary>
    internal static readonly DirectProperty<FoldedLines, bool> IsLongProperty =
        AvaloniaProperty.RegisterDirect<FoldedLines, bool>(nameof(IsLong), lines => lines.IsLong);

    private const string _togglePart = "PART_Toggle";
    private const string _areaPart = "PART_Area";

    private ShowAllButton? _toggle;
    private FoldedLinesArea? _area;

    public FoldedLines() => CountLines();

    internal bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    internal int LinesKept
    {
        get => GetValue(LinesKeptProperty);
        set => SetValue(LinesKeptProperty, value);
    }

    internal int FewestFolded
    {
        get => GetValue(FewestFoldedProperty);
        set => SetValue(FewestFoldedProperty, value);
    }

    internal int LinesNeeded
    {
        get;
        private set => SetAndRaise(LinesNeededProperty, ref field, value);
    }

    internal double LineHeight
    {
        get => GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    internal bool IsLong
    {
        get;
        private set => SetAndRaise(IsLongProperty, ref field, value);
    }

    internal double FoldedHeight => LinesKept * LineHeight;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnApplyTemplate(e);
        _toggle?.Click -= OnToggle;
        _area = e.NameScope.Find<FoldedLinesArea>(_areaPart);
        _toggle = e.NameScope.Find<ShowAllButton>(_togglePart);
        _toggle?.Click += OnToggle;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);

        if (change.Property == IsOpenProperty || change.Property == LinesKeptProperty || change.Property == FewestFoldedProperty)
        {
            CountLines();
            _area?.InvalidateMeasure();
        }
    }

    private void CountLines() => LinesNeeded = IsOpen ? 0 : LinesKept + FewestFolded;

    /// <summary>Takes how tall every line is together.</summary>
    internal void Counted(double height) =>
        IsLong = LineHeight > 0 && Math.Round(height / LineHeight) >= LinesKept + FewestFolded;

    // Others above it open and fold too, so the page scrolls by as much as they moved it. Folded from its end, the link comes back into view.
    private void OnToggle(object? sender, RoutedEventArgs e)
    {
        var page = this.FindAncestorOfType<ScrollViewer>();
        var from = Top();
        SetCurrentValue(IsOpenProperty, !IsOpen);

        if (page is null)
        {
            return;
        }

        page.UpdateLayout();
        page.Offset += new Vector(0, Top() - from);

        if (!IsOpen)
        {
            page.UpdateLayout();
            _toggle?.BringIntoView();
        }

        double Top() => page is null ? 0 : this.TranslatePoint(default, page)?.Y ?? 0;
    }
}

/// <summary>Measures every line of what it holds and, folded, shows only the first of them.</summary>
internal sealed class FoldedLinesArea : Decorator
{
    static FoldedLinesArea() => ClipToBoundsProperty.OverrideDefaultValue<FoldedLinesArea>(true);

    private FoldedLines? Lines => TemplatedParent as FoldedLines;

    protected override Size MeasureOverride(Size availableSize)
    {
        var whole = base.MeasureOverride(availableSize.WithHeight(double.PositiveInfinity));

        if (Lines is not { } lines)
        {
            return whole;
        }

        lines.Counted(whole.Height);
        return lines is { IsLong: true, IsOpen: false } ? whole.WithHeight(lines.FoldedHeight) : whole;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(finalSize.WithHeight(Math.Max(finalSize.Height, Child.DesiredSize.Height))));
        return finalSize;
    }
}

/// <summary>Show all, then Show less: a link that also says to a screen reader whether what it opens is expanded.</summary>
internal sealed class ShowAllButton : Button
{
    /// <summary>Whether what it opens is open.</summary>
    internal static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<ShowAllButton, bool>(nameof(IsOpen));

    public ShowAllButton() => Say();

    protected override Type StyleKeyOverride => typeof(Button);

    internal bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);

        if (change.Property == IsOpenProperty)
        {
            Say();
            (ControlAutomationPeer.FromElement(this) as Peer)?.Moved(IsOpen);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private void Say() => Content = IsOpen ? Strings.ShowLess : Strings.ShowAll;

    private sealed class Peer(ShowAllButton owner) : ButtonAutomationPeer(owner), IExpandCollapseProvider
    {
        public ExpandCollapseState ExpandCollapseState => State(owner.IsOpen);

        public bool ShowsMenu => false;

        public void Expand()
        {
            if (!owner.IsOpen)
            {
                Invoke();
            }
        }

        public void Collapse()
        {
            if (owner.IsOpen)
            {
                Invoke();
            }
        }

        internal void Moved(bool open) =>
            RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, State(!open), State(open));

        private static ExpandCollapseState State(bool open) => open ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
    }
}
