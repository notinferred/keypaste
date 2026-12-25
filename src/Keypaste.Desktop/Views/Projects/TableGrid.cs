using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>
/// A project's table: its headings, which stay over the rows, and the rows in view. The arrow keys walk the cells, typing starts a value, and the
/// keyboard comes back to the cell it left.
/// </summary>
internal sealed class TableGrid : Border
{
    private readonly TableHead _head;
    private readonly TableRows _rows;
    private readonly ScrollViewer _scroll;
    private ProjectTableViewModel? _table;

    public TableGrid()
    {
        Classes.Add("project-table");
        _head = new TableHead();
        _rows = new TableRows(this);
        _scroll = new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _scroll.ScrollChanged += (_, _) =>
        {
            _head.Offset = _scroll.Offset.X;
            _rows.Show(_scroll.Offset, _scroll.Viewport);
        };

        DockPanel.SetDock(_head, Dock.Top);
        Child = new DockPanel { Children = { _head, _scroll } };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Bubble);
        AddHandler(TextInputEvent, OnTyped, RoutingStrategies.Bubble);
    }

    /// <summary>The cell the arrow keys start from.</summary>
    internal (string Key, string Environment)? Spot { get; private set; }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_table is not null)
        {
            _table.LayoutChanged -= OnLayoutChanged;
            _table.EditChanged -= OnEditChanged;
        }

        _table = DataContext as ProjectTableViewModel;
        Spot = null;

        if (_table is not null)
        {
            _table.LayoutChanged += OnLayoutChanged;
            _table.EditChanged += OnEditChanged;
            AutomationProperties.SetName(this, _table.DisplayName);
        }

        _scroll.Offset = default;
        Arrange();
    }

    private void OnLayoutChanged(object? sender, EventArgs e) => Arrange();

    private void Arrange()
    {
        if (_table is { Rows: { } rows, Shown: { } shown } && (Spot is not { } spot || !shown.Contains(spot.Environment, StringComparer.Ordinal) || !rows.Any(row => row.Name == spot.Key)))
        {
            Spot = rows.Count > 0 && shown.Count > 0 ? (rows[0].Name, shown[0]) : null;
        }

        _head.Show(_table);
        _rows.Show(_table);
        InvalidateMeasure();
    }

    private void OnEditChanged(object? sender, EventArgs e)
    {
        if (_table?.Editing is { } cell)
        {
            Spot = (cell.Row.Name, cell.Environment);
        }

        _rows.ShowEditor();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var sides = BorderThickness.Left + BorderThickness.Right;
        var columns = _table is null || double.IsInfinity(availableSize.Width) ? TableColumns.None
            : TableColumns.In(Math.Max(0, availableSize.Width - sides), _table.LongestName, _table.Shown.Count);
        _head.Columns = columns;
        _rows.Columns = columns;
        _rows.Room = availableSize.Height - Token.Of<double>("KpTableHeadHeight") - ToastClearance.GetFoot(this) - sides;
        _rows.Show(_scroll.Offset, new Size(Math.Max(0, availableSize.Width - sides), availableSize.Height));

        // The table ends at its last row: what a notice covers can be scrolled to, and adds nothing to the table while it covers no row.
        var measured = base.MeasureOverride(availableSize);
        var ends = measured.Height - _rows.Margin.Bottom;
        var covered = Math.Clamp(ends + ToastClearance.GetFoot(this) - availableSize.Height, 0, ToastClearance.GetFoot(this));

        if (_rows.Margin.Bottom != covered)
        {
            ToastClearance.SetFoot(_scroll, covered);
            measured = base.MeasureOverride(availableSize);
        }

        return measured.WithHeight(Math.Min(measured.Height, ends));
    }

    /// <summary>Puts the keyboard on a cell, scrolled into view.</summary>
    /// <param name="key">The key.</param>
    /// <param name="environment">The environment.</param>
    internal void Focus(string key, string environment)
    {
        Spot = (key, environment);
        ScrollTo(key, environment);
        _rows.MarkSpot();
        _rows.CellOf(key, environment)?.Focus(NavigationMethod.Directional);
    }

    /// <summary>Puts the keyboard back on the cell it was last on.</summary>
    internal void FocusSpot()
    {
        if (Spot is { } spot)
        {
            Focus(spot.Key, spot.Environment);
        }
    }

    /// <summary>Opens the logins a cell can take its value from.</summary>
    internal void OpenLogins(TableCell cell)
    {
        Focus(cell.Row.Name, cell.Environment);

        if (_table is { } table)
        {
            _rows.CellOf(cell.Row.Name, cell.Environment)?.ChooseLogin(table, cell);
        }
    }

    /// <summary>Whether what has the keyboard shows it, as it does when the keyboard and not the pointer took it there.</summary>
    internal bool ShowsKeyboard => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is StyledElement { Classes: var classes } && classes.Contains(":focus-visible");

    /// <summary>Opens the generator for a cell's value.</summary>
    internal void OpenGenerator(TableCell cell, bool byKeyboard)
    {
        Focus(cell.Row.Name, cell.Environment);

        if (_table is { } table)
        {
            _rows.CellOf(cell.Row.Name, cell.Environment)?.Generate(table, cell, byKeyboard);
        }
    }

    internal void Take(TableCell cell)
    {
        if (Spot is { } was && was != (cell.Row.Name, cell.Environment))
        {
            Spot = (cell.Row.Name, cell.Environment);
            _rows.MarkSpot();
        }
    }

    private void ScrollTo(string key, string environment)
    {
        if (_table is null || _rows.PlaceOf(key, environment) is not { } place)
        {
            return;
        }

        var view = _scroll.Viewport;
        var frozen = _rows.Columns.Name;
        var (x, y) = (_scroll.Offset.X, _scroll.Offset.Y);
        x = place.Left < x + frozen ? place.Left - frozen : place.Right > x + view.Width ? place.Right - view.Width : x;
        y = place.Top < y ? place.Top : place.Bottom > y + view.Height ? place.Bottom - view.Height : y;
        _scroll.Offset = new Vector(Math.Max(0, x), Math.Max(0, y));
        _rows.Show(_scroll.Offset, view);
        _rows.UpdateLayout();
    }

    /// <summary>Moves the cell being typed in along, the row's end going on to the next row, and answers whether there was one.</summary>
    internal bool Step(int by)
    {
        if (_table is not { Editing: { } editing } table)
        {
            return false;
        }

        var (rows, shown) = (table.Rows, table.Shown);
        var from = (Index(rows, editing.Row.Name) * shown.Count) + Index(shown, editing.Environment);
        table.EndEdit();
        rows = table.Rows;

        // A row that is being removed takes no values, so the keyboard passes over it.
        for (var at = from + by; at >= 0 && at < rows.Count * shown.Count; at += by)
        {
            var cell = rows[at / shown.Count][shown[at % shown.Count]];

            if (cell.TakesEdits)
            {
                ScrollTo(cell.Row.Name, cell.Environment);
                table.BeginEdit(cell);
                return true;
            }
        }

        FocusSpot();
        return false;
    }

    private static int Index(IReadOnlyList<TableKeyRow> rows, string key)
    {
        for (var at = 0; at < rows.Count; at++)
        {
            if (rows[at].Name == key)
            {
                return at;
            }
        }

        return -1;
    }

    private static int Index(IReadOnlyList<string> environments, string environment)
    {
        for (var at = 0; at < environments.Count; at++)
        {
            if (environments[at] == environment)
            {
                return at;
            }
        }

        return -1;
    }

    private void OnTyped(object? sender, TextInputEventArgs e)
    {
        if (e.Source is TableCellView { Cell: { } cell } && e.Text is [var first, ..] && !char.IsControl(first) && first != ' ')
        {
            _table?.BeginEdit(cell, first);
            e.Handled = true;
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _table is not { } table || e.Source is not TableCellView { Cell: { } cell })
        {
            return;
        }

        var command = e.KeyModifiers is KeyModifiers.Meta or KeyModifiers.Control;

        switch (e.Key)
        {
            case Key.Enter or Key.F2 when e.KeyModifiers == KeyModifiers.None:
                table.BeginEdit(cell);
                break;

            case Key.Delete or Key.Back when e.KeyModifiers == KeyModifiers.None:
                table.Clear(cell);
                break;

            case Key.Left or Key.Right or Key.Up or Key.Down when e.KeyModifiers == KeyModifiers.None:
                Move(cell, e.Key);
                break;

            case Key.C when command:
                _ = table.CopyAsync(cell);
                break;

            default:
                return;
        }

        e.Handled = true;
    }

    private void Move(TableCell from, Key key)
    {
        if (_table is not { } table)
        {
            return;
        }

        var row = Index(table.Rows, from.Row.Name) + (key == Key.Up ? -1 : key == Key.Down ? 1 : 0);
        var column = Index(table.Shown, from.Environment) + (key == Key.Left ? -1 : key == Key.Right ? 1 : 0);

        if (row >= 0 && row < table.Rows.Count && column >= 0 && column < table.Shown.Count)
        {
            Focus(table.Rows[row].Name, table.Shown[column]);
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Table);
}
