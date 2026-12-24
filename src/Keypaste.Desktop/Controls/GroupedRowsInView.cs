using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>A long list's <see cref="GroupedRows"/>: it builds the rows in view and some either side, so a list's length costs nothing to open.</summary>
/// <remarks>
/// Each row has a height of its own, remembered once it was built, so one that grows moves only the rows below it. Tab goes through
/// them all, and the row holding the keyboard and its neighbours are kept. Any other that scrolls out is given to another item. A
/// value shown in a row hides as the row leaves the view, whichever it is.
/// </remarks>
internal sealed class GroupedRowsInView : VirtualizingPanel
{
    // How much of the height in view is built above it and below it too, so a scroll meets rows already there.
    private const double _eitherSide = 0.2;

    /// <summary>Whether a row is only coming back into view, so what it holds isn't new: a form in it takes no keyboard and its lines aren't said again.</summary>
    internal static readonly AttachedProperty<bool> IsReturningProperty =
        AvaloniaProperty.RegisterAttached<GroupedRowsInView, Control, bool>("IsReturning", inherits: true);

    private readonly SortedList<int, Control> _rows = [];
    private readonly Dictionary<int, Control> _leaving = [];
    private readonly Stack<Control> _spare = [];
    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly List<Control> _returning = [];
    private double?[] _heights = [];
    private Rect _inView;
    private IScrollAnchorProvider? _page;

    public GroupedRowsInView()
    {
        EffectiveViewportChanged += OnScrolled;

        // Which rows are kept for the keyboard goes with it.
        AddHandler(GotFocusEvent, (_, _) => InvalidateMeasure());
        AddHandler(LostFocusEvent, (_, _) => InvalidateMeasure());
    }

    internal static bool IsReturning(Control control) => control.GetValue(IsReturningProperty);

    private (double Top, double Bottom) Built => (_inView.Top - (_inView.Height * _eitherSide), _inView.Bottom + (_inView.Height * _eitherSide));

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Items.Count == 0)
        {
            return default;
        }

        if (_heights.All(height => height is null))
        {
            // The first row says how high one is, which places all the others.
            Measured(0, availableSize);
        }

        var (top, bottom) = Built;
        var (first, reached) = RowAt(top);
        var next = first;

        do
        {
            reached += Measured(next, availableSize);
        }
        while (++next < Items.Count && reached < bottom);

        // Tab goes to the next row built, so the keyboard's has its neighbours wherever the page is.
        var kept = _rows.Where(row => row.Value.IsKeyboardFocusWithin).SelectMany(row => new[] { row.Key - 1, row.Key, row.Key + 1 })
            .Where(index => index >= 0 && index < Items.Count && (index < first || index >= next)).ToList();

        foreach (var index in _rows.Keys.Where(index => index < first || index >= next).Except(kept).ToList())
        {
            Leave(index);
        }

        foreach (var index in kept)
        {
            Measured(index, availableSize);
        }

        // Measuring built the rows, contents and all, so what shows in them from now on is new.
        _returning.ForEach(row => row.ClearValue(IsReturningProperty));
        _returning.Clear();
        return new Size(_rows.Values.Max(row => row.DesiredSize.Width), TopOf(Items.Count));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, row) in _rows)
        {
            row.Arrange(new Rect(0, TopOf(index), finalSize.Width, row.DesiredSize.Height));

            // The page keeps a row in view where it is when one above it turns out another height than was guessed.
            _page?.RegisterAnchorCandidate(row);
        }

        return finalSize;
    }

    private double Measured(int index, Size available)
    {
        var row = Build(index);
        row.Measure(available.WithHeight(double.PositiveInfinity));
        _heights[index] = row.DesiredSize.Height;
        return row.DesiredSize.Height;
    }

    /// <summary>A row not built yet counts as high as the lowest one known, which is a row at rest.</summary>
    private double RestingHeight => _heights.Min() ?? 0;

    private double TopOf(int index)
    {
        var resting = RestingHeight;
        return _heights.Take(index).Sum(height => height ?? resting);
    }

    /// <summary>The row at a distance from the list's top, the last for one past its end, and where that row starts.</summary>
    private (int Index, double Top) RowAt(double distance)
    {
        var (resting, top) = (RestingHeight, 0d);

        for (var index = 0; index < Items.Count - 1; index++)
        {
            var height = _heights[index] ?? resting;

            if (top + height > distance)
            {
                return (index, top);
            }

            top += height;
        }

        return (Items.Count - 1, top);
    }

    private Control Build(int index)
    {
        if (_rows.TryGetValue(index, out var built))
        {
            return built;
        }

        if (_leaving.Remove(index, out var left))
        {
            left.IsVisible = true;
            _rows.Add(index, left);
            return left;
        }

        var generator = ItemContainerGenerator!;
        var item = Items[index]!;
        generator.NeedsContainer(item, index, out var kind);
        var row = _spare.TryPop(out var spare) ? spare : generator.CreateContainer(item, index, kind);

        if (!_seen.Add(item))
        {
            row.SetValue(IsReturningProperty, true);
            _returning.Add(row);
        }

        // Its place in the whole list, which a screen reader can't count from the rows built.
        row.SetValue(GroupedRows.FollowsARowProperty, index > 0);
        AutomationProperties.SetPositionInSet(row, index + 1);
        AutomationProperties.SetSizeOfSet(row, Items.Count);
        generator.PrepareItemContainer(row, item, index);
        _rows.Add(index, row);
        var place = _rows.IndexOfKey(index);
        InsertInternalChild(place + 1 < _rows.Count ? Children.IndexOf(_rows.GetValueAtIndex(place + 1)) : Children.Count, row);
        generator.ItemContainerPrepared(row, item, index);
        return row;
    }

    /// <summary>Hides a row out of view and empties it once this layout is done: what it holds may be waiting to be measured, which throws off the page.</summary>
    private void Leave(int index)
    {
        if (_leaving.Count == 0)
        {
            Dispatcher.UIThread.Post(EmptyLeaving);
        }

        _rows[index].IsVisible = false;
        _leaving.Add(index, _rows[index]);
        _rows.Remove(index);
    }

    private void EmptyLeaving()
    {
        foreach (var row in _leaving.Values)
        {
            _page?.UnregisterAnchorCandidate(row);
            ItemContainerGenerator!.ClearItemContainer(row);
            RemoveInternalChild(row);
            row.IsVisible = true;
            _spare.Push(row);
        }

        _leaving.Clear();
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(items);

        base.OnItemsChanged(items, e);

        foreach (var index in _rows.Keys.ToList())
        {
            Leave(index);
        }

        EmptyLeaving();
        _seen.Clear();

        // The same list read again keeps its heights, so the page stays where it was.
        if (_heights.Length != items.Count)
        {
            _heights = new double?[items.Count];
        }

        InvalidateMeasure();
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        _rows.Clear();
        _leaving.Clear();
        _spare.Clear();
        _seen.Clear();
        _heights = new double?[Items.Count];
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _page = this.FindAncestorOfType<IScrollAnchorProvider>();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _page = null;
    }

    private void OnScrolled(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (e.EffectiveViewport != _inView)
        {
            _inView = e.EffectiveViewport;

            if (RevealedValue.Shown is { } shown && _rows.Values.Any(row => row.IsVisualAncestorOf(shown) && !row.Bounds.Intersects(_inView)))
            {
                RevealedValue.HideShown();
            }

            InvalidateMeasure();
        }
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count)
        {
            return null;
        }

        this.BringIntoView(new Rect(0, TopOf(index), Bounds.Width, _heights[index] ?? RestingHeight));
        UpdateLayout();

        // The rows built on the way may be higher than was guessed.
        var row = ContainerFromIndex(index);
        row?.BringIntoView();
        UpdateLayout();
        return row;
    }

    protected override Control? ContainerFromIndex(int index) => _rows.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container) => _rows.IndexOfValue(container) is var place and >= 0 ? _rows.GetKeyAtIndex(place) : -1;

    protected override IEnumerable<Control> GetRealizedContainers() => _rows.Values;

    // The arrows move between no rows, as in GroupedRows: a row takes no keyboard, only what it holds does.
    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap) => null;
}
