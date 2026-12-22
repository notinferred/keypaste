using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// One row of a <see cref="GroupedRows"/>: a label on the left, the value after it, and quiet actions on the right.
/// </summary>
/// <remarks>
/// <c>Classes="stacked"</c> puts the label above the value, as a field a person types in keeps it.
/// A custom field's name takes <c>Classes="mono-label"</c>. The value is the row's content; a row without one gives its label the value's room.
/// <c>Classes="adaptive"</c> keeps the label at the left and puts it above while the row is under <see cref="NarrowBelow"/> wide.
/// <see cref="LabelContent"/> takes the label's place with a control, such as a custom field's name being typed, so its value keeps the value's place.
/// The label's tooltip names it only while the label is trimmed.
/// Where an ancestor sets <see cref="LabelWidthProperty"/>, the rows under it share that label column and dragging the edge after a label resizes it.
/// </remarks>
internal sealed class FieldRow : ContentControl
{
    /// <summary>The width under which an adaptive row's label goes above its field: the label's column, a field's least width and its actions.</summary>
    internal static double NarrowBelow => Token.Of<double>("KpFieldRowNarrowBelow");

    /// <summary>What the row holds, in words: a label, never a value.</summary>
    internal static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<FieldRow, string?>(nameof(Label));

    /// <summary>Whether an agent was lately released the row's value, which the agent mark after its label draws and <see cref="AgentMarkWords"/> says.</summary>
    internal static readonly StyledProperty<bool> HasAgentMarkProperty =
        AvaloniaProperty.Register<FieldRow, bool>(nameof(HasAgentMark));

    /// <summary>What the agent mark says to assistive technology, after the row's name, since a mark alone is never the only telling.</summary>
    internal static readonly StyledProperty<string?> AgentMarkWordsProperty =
        AvaloniaProperty.Register<FieldRow, string?>(nameof(AgentMarkWords));

    /// <summary>The row's quiet actions, such as Reveal.</summary>
    internal static readonly StyledProperty<object?> ActionsProperty =
        AvaloniaProperty.Register<FieldRow, object?>(nameof(Actions));

    /// <summary>A line or two under the label, such as where a variable is missing; none by default. For a row whose label stays at its left.</summary>
    internal static readonly StyledProperty<object?> DetailProperty =
        AvaloniaProperty.Register<FieldRow, object?>(nameof(Detail));

    /// <summary>What sits in the label's column in place of the label's words, such as the name of a custom field being edited; none by default.</summary>
    internal static readonly StyledProperty<object?> LabelContentProperty =
        AvaloniaProperty.Register<FieldRow, object?>(nameof(LabelContent));

    /// <summary>The label column's width the rows under an ancestor share, or NaN for the fixed one, which no drag changes.</summary>
    public static readonly AttachedProperty<double> LabelWidthProperty =
        AvaloniaProperty.RegisterAttached<FieldRow, Control, double>("LabelWidth", double.NaN, inherits: true, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>A fixed label column the rows under an ancestor share, such as a boxed table's name column, or NaN for the row's own; no drag changes it.</summary>
    public static readonly AttachedProperty<double> FixedLabelWidthProperty =
        AvaloniaProperty.RegisterAttached<FieldRow, Control, double>("FixedLabelWidth", double.NaN, inherits: true);

    /// <summary>A row the keyboard reaches is named by its label, as a screen reader says it, unless a name is given.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new LabelledRowPeer(this);

    /// <summary>The row's name for assistive technology: its own, or else its label's words, never its value.</summary>
    private sealed class LabelledRowPeer(FieldRow row) : ControlAutomationPeer(row)
    {
        protected override string? GetNameCore() =>
            AutomationProperties.GetName(row) is { Length: > 0 } named ? named
            : row.HasAgentMark && row.AgentMarkWords is { Length: > 0 } words ? $"{row.Label}, {words}"
            : row.Label;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
    }

    internal bool HasAgentMark
    {
        get => GetValue(HasAgentMarkProperty);
        set => SetValue(HasAgentMarkProperty, value);
    }

    internal string? AgentMarkWords
    {
        get => GetValue(AgentMarkWordsProperty);
        set => SetValue(AgentMarkWordsProperty, value);
    }

    internal static double LeastLabelWidth => Token.Of<double>("KpNameColumnLeast");

    internal static double MostLabelWidth => Token.Of<double>("KpNameColumnMost");

    /// <summary>Count the gap and the cell's own inset inside the name column so the value's text starts at its edge.</summary>
    internal static readonly StyledProperty<bool> AlignCellProperty =
        AvaloniaProperty.Register<FieldRow, bool>(nameof(AlignCell));

    internal bool AlignCell
    {
        get => GetValue(AlignCellProperty);
        set => SetValue(AlignCellProperty, value);
    }

    /// <summary>The width kept for the value itself before the name can take its usual space.</summary>
    internal static readonly StyledProperty<double> MinimumValueWidthProperty =
        AvaloniaProperty.Register<FieldRow, double>(nameof(MinimumValueWidth));

    internal double MinimumValueWidth
    {
        get => GetValue(MinimumValueWidthProperty);
        set => SetValue(MinimumValueWidthProperty, value);
    }

    /// <summary>The label drawn by the current template, for editors that name their own action.</summary>
    internal static readonly DirectProperty<FieldRow, TextBlock?> LabelElementProperty =
        AvaloniaProperty.RegisterDirect<FieldRow, TextBlock?>(nameof(LabelElement), row => row.LabelElement);

    internal TextBlock? LabelElement => _label;

    private double _nameColumn;
    private double _columnGap;
    private double _cellInset;
    private TextBlock? _label;
    private Grid? _columns;
    private Control? _grip;
    private (double X, double Width)? _dragFrom;

    public FieldRow()
    {
        PseudoClasses.Set(":no-value", true);
        // Clicking the editor that already has focus raises no new GotFocus.
        AddHandler(PointerPressedEvent, (_, _) => PseudoClasses.Set(":keyboard-edit", false), RoutingStrategies.Tunnel);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        PseudoClasses.Set(":keyboard-edit", e.NavigationMethod != NavigationMethod.Pointer);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        PseudoClasses.Set(":keyboard-edit", false);
    }

    public static double GetLabelWidth(Control control) => control.GetValue(LabelWidthProperty);

    public static void SetLabelWidth(Control control, double value) => control.SetValue(LabelWidthProperty, value);

    public static double GetFixedLabelWidth(Control control) => control.GetValue(FixedLabelWidthProperty);

    public static void SetFixedLabelWidth(Control control, double value) => control.SetValue(FixedLabelWidthProperty, value);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnApplyTemplate(e);
        SetAndRaise(LabelElementProperty, ref _label, e.NameScope.Find<TextBlock>("Label"));
        _columns = e.NameScope.Find<Grid>("Columns");

        // Read the template's measures now, before detaching an editor clears its inherited styles and resources.
        _nameColumn = (double)this.FindResource("KpNameColumnWidth")!;
        _columnGap = Left("KpFieldRowColumnGap");
        _cellInset = _columnGap + Left("KpHairline") + Left("KpValueCellPadding");

        double Left(string key) => ((Thickness)this.FindResource(key)!).Left;

        if (_grip is not null)
        {
            _grip.PointerPressed -= OnGripPressed;
            _grip.PointerMoved -= OnGripMoved;
            _grip.PointerReleased -= OnGripReleased;
        }

        _grip = e.NameScope.Find<Control>("LabelGrip");

        if (_grip is not null)
        {
            _grip.PointerPressed += OnGripPressed;
            _grip.PointerMoved += OnGripMoved;
            _grip.PointerReleased += OnGripReleased;
        }

        ShowLabelWidth();
        ShareActions();
        ShowNamed();
    }

    // A row names itself by its control only while that control shows, so one template serves a named field and a labelled one.
    private void ShowNamed() => PseudoClasses.Set(":named", LabelContent is Control { IsVisible: true } or (not null and not Control));

    private void OnLabelContentChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty)
        {
            ShowNamed();
        }
    }

    private void ShowLabelWidth()
    {
        var width = GetValue(LabelWidthProperty);
        var fixedWidth = GetValue(FixedLabelWidthProperty);

        if (_columns is { ColumnDefinitions.Count: >= 2 } columns)
        {
            var name = double.IsNaN(fixedWidth) ? _nameColumn : fixedWidth;
            var inset = AlignCell ? _cellInset : 0;
            columns.ColumnDefinitions[1].MinWidth = MinimumValueWidth > 0 ? MinimumValueWidth + _columnGap : 0;
            columns.ColumnDefinitions[0].MaxWidth = double.IsNaN(width) ? Math.Max(0, name - inset) : width;
        }

        PseudoClasses.Set(":resizable", !double.IsNaN(width));
    }

    // A hidden row keeps its last measure, so it must leave the table's group until it shows again.
    private void ShareActions()
    {
        if (_columns is { ColumnDefinitions.Count: 3 } columns)
        {
            columns.ColumnDefinitions[2].SharedSizeGroup = IsVisible ? "TableActions" : null;
        }
    }

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && !double.IsNaN(GetValue(LabelWidthProperty)))
        {
            _dragFrom = (e.GetPosition(this).X, GetValue(LabelWidthProperty));
            e.Pointer.Capture(_grip);
            e.Handled = true;
        }
    }

    private void OnGripMoved(object? sender, PointerEventArgs e)
    {
        if (_dragFrom is not { } from)
        {
            return;
        }

        var width = Math.Clamp(from.Width + e.GetPosition(this).X - from.X, LeastLabelWidth, MostLabelWidth);
        var owner = this.GetVisualAncestors().OfType<Control>().FirstOrDefault(control => control.IsSet(LabelWidthProperty)) ?? this;
        owner.SetCurrentValue(LabelWidthProperty, width);
        e.Handled = true;
    }

    private void OnGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragFrom is not null)
        {
            _dragFrom = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);

        if (_label is not null)
        {
            var trimmed = _label.TextLayout.TextLines.Any(line => line.HasCollapsed);
            ToolTip.SetTip(_label, trimmed ? Label : null);
        }

        return arranged;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        base.OnPropertyChanged(change);

        if (change.Property == LabelWidthProperty || change.Property == FixedLabelWidthProperty ||
            change.Property == MinimumValueWidthProperty || change.Property == AlignCellProperty)
        {
            ShowLabelWidth();
        }
        else if (change.Property == HasAgentMarkProperty)
        {
            PseudoClasses.Set(":agent", change.GetNewValue<bool>());
        }
        else if (change.Property == LabelContentProperty)
        {
            if (change.OldValue is Control old)
            {
                old.PropertyChanged -= OnLabelContentChanged;
            }

            if (change.NewValue is Control named)
            {
                named.PropertyChanged += OnLabelContentChanged;
            }

            ShowNamed();
        }
        else if (change.Property == GroupedRows.FollowsARowProperty)
        {
            PseudoClasses.Set(":follows", change.GetNewValue<bool>());
        }
        else if (change.Property == IsVisibleProperty)
        {
            ShareActions();
        }
        else if (change.Property == ActionsProperty)
        {
            PseudoClasses.Set(":actions", change.NewValue is not null);
        }
        else if (change.Property == ContentProperty)
        {
            PseudoClasses.Set(":no-value", change.NewValue is null);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        base.OnSizeChanged(e);
        PseudoClasses.Set(":narrow", e.NewSize.Width < NarrowBelow);
    }

    internal string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    internal object? LabelContent
    {
        get => GetValue(LabelContentProperty);
        set => SetValue(LabelContentProperty, value);
    }

    internal object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    internal object? Detail
    {
        get => GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }
}
