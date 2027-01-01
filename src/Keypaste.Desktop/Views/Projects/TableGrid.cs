using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>
/// A project's table: its headings, which stay over the rows, and the rows in view. The arrow keys walk the keys and their values, typing starts a
/// value, and the keyboard comes back to where it left.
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

    /// <summary>Where the arrow keys start from: a key's value in an environment, or its name.</summary>
    internal (string Key, string? Environment)? Spot { get; private set; }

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
        if (_table is { Rows: var rows } table)
        {
            var key = Spot is { } spot && rows.Any(row => row.Name == spot.Key) ? spot.Key : rows.Count > 0 ? rows[0].Name : null;
            var isName = table.OffersAll && Spot is { Environment: null };

            // The same key in another view: its value where one environment is, its name or its open line where every one is.
            Spot = key is null ? null : (key, table.InView is { } inView ? isName ? null : inView : key == table.OpenedKey && table.Environments.Contains(Spot?.Environment ?? string.Empty, StringComparer.Ordinal) ? Spot?.Environment : null);
        }

        var held = IsKeyboardFocusWithin;
        _head.Show(_table);
        _rows.Show(_table);
        InvalidateMeasure();

        // Rows read again are drawn anew, which takes the keyboard from the one that had it.
        if (held && !IsKeyboardFocusWithin)
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel)
                    {
                        FocusSpot();
                    }
                },
                DispatcherPriority.Loaded);
        }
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
            : TableColumns.In(Math.Max(0, availableSize.Width - sides), _table.LongestName, _table.IsAll ? _table.Environments.Count : 0, _table.IsNarrow);
        _head.Columns = columns;
        _rows.Columns = columns;
        _head.Measure(availableSize);
        _rows.Room = availableSize.Height - _head.DesiredSize.Height - ToastClearance.GetFoot(this) - sides;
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

    /// <summary>Puts the keyboard on a key's value in an environment or on its name, scrolled into view.</summary>
    /// <param name="key">The key.</param>
    /// <param name="environment">The environment, or null for the name.</param>
    /// <param name="how">Whether the keyboard or the pointer asked for it.</param>
    internal void Focus(string key, string? environment, NavigationMethod how = NavigationMethod.Directional)
    {
        if (environment is not null && _table is { IsAll: true })
        {
            _table.OpenInAll(key);
        }

        Spot = (key, environment);
        ScrollTo(key, environment);
        _rows.MarkSpot();

        if (environment is null)
        {
            _rows.KeyOf(key)?.Focus(how);
        }
        else
        {
            _rows.CellOf(key, environment)?.Focus(how);
        }
    }

    /// <summary>Puts the keyboard back where it last was.</summary>
    internal void FocusSpot()
    {
        if (Spot is { } spot)
        {
            Focus(spot.Key, spot.Environment);
        }
    }

    /// <summary>Opens the logins a cell can take its value from.</summary>
    /// <param name="cell">The cell.</param>
    /// <param name="all">Every cell that takes it, or null for that one.</param>
    internal void OpenLogins(TableCell cell, IReadOnlyList<TableCell>? all = null)
    {
        Focus(cell.Row.Name, cell.Environment);

        if (_table is { } table)
        {
            _rows.CellOf(cell.Row.Name, cell.Environment)?.ChooseLogin(table, cell, all);
        }
    }

    /// <summary>Opens the environments a cell can take a copy from.</summary>
    internal void OpenSources(TableCell cell)
    {
        Focus(cell.Row.Name, cell.Environment);
        _rows.CellOf(cell.Row.Name, cell.Environment)?.OpenSources();
    }

    internal void OpenMenu(TableCell cell) => _rows.CellOf(cell.Row.Name, cell.Environment)?.OpenMenu();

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

    /// <summary>Has the arrow keys start from what took the keyboard.</summary>
    internal void Take(string? key, string? environment)
    {
        if (key is not null && Spot is { } was && was != (key, environment))
        {
            Spot = (key, environment);
            _rows.MarkSpot();
        }
    }

    private void ScrollTo(string key, string? environment)
    {
        if (_rows.PlaceOf(key, environment) is not { } place)
        {
            return;
        }

        // The names, the value in view and an open key's lines stay in view while the marks scroll sideways.
        var view = _scroll.Viewport;
        var y = _scroll.Offset.Y;

        // An opened key comes in with its lines, as far as they fit.
        if (environment is null && key == _table?.OpenedKey && _table.Environments is [.., var last] && _rows.PlaceOf(key, last) is { } end)
        {
            place = place.WithHeight(Math.Min(end.Bottom - place.Top, view.Height));
        }

        y = place.Top < y ? place.Top : place.Bottom > y + view.Height ? place.Bottom - view.Height : y;
        _scroll.Offset = _scroll.Offset.WithY(Math.Max(0, y));
        _rows.Show(_scroll.Offset, view);
        _rows.UpdateLayout();
    }

    /// <summary>What Tab walks while a value is typed: the values in view, or an open key's.</summary>
    private static List<TableCell> CellsIn(ProjectTableViewModel table) => table.InView is { } environment
        ? [.. table.Rows.Select(row => row[environment])]
        : [.. table.Rows.Where(row => row.Name == table.OpenedKey).SelectMany(row => row.Cells)];

    /// <summary>Moves the value being typed in along, and answers whether there was one.</summary>
    internal bool Step(int by)
    {
        if (_table is not { Editing: { } editing } table)
        {
            return false;
        }

        var from = CellsIn(table).IndexOf(editing);
        table.EndEdit();
        var cells = CellsIn(table);

        // A row that is being removed takes no values, so the keyboard passes over it.
        for (var at = from + by; at >= 0 && at < cells.Count; at += by)
        {
            if (cells[at] is { TakesEdits: true } cell)
            {
                ScrollTo(cell.Row.Name, cell.Environment);
                table.BeginEdit(cell);
                return true;
            }
        }

        FocusSpot();
        return false;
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
        if (e.Handled || _table is not { } table || Spot is not { } spot || table.Find(spot.Key) is not { } row)
        {
            return;
        }

        var plain = e.KeyModifiers == KeyModifiers.None;

        if (e.Source is TableKeyButton)
        {
            e.Handled = plain && OnNameKey(table, row, e.Key);
        }
        else if (e.Source is TableCellView { Cell: { } cell } view)
        {
            e.Handled = plain ? OnCellKey(table, cell, view, e.Key) : e.Key == Key.C && e.KeyModifiers is KeyModifiers.Meta or KeyModifiers.Control && Copy(table, cell);
        }
        else if (plain && e.Source is Button button && button.FindAncestorOfType<TableCellView>() is { Cell: { } held } holder)
        {
            e.Handled = holder.StepAction(button, e.Key) || (e.Key is Key.Up or Key.Down && Move(table, held.Row.Name, held.Environment, e.Key == Key.Up ? -1 : 1));
        }
    }

    private static bool Copy(ProjectTableViewModel table, TableCell cell)
    {
        _ = table.CopyAsync(cell);
        return true;
    }

    private bool OnNameKey(ProjectTableViewModel table, TableKeyRow row, Key key)
    {
        switch (key)
        {
            case Key.Up or Key.Down:
                return Move(table, row.Name, null, key == Key.Up ? -1 : 1);

            case Key.Right when table.InView is { } environment:
                Focus(row.Name, environment);
                return true;

            case Key.Right when table.OpenedKey != row.Name && !row.IsRemoved:
            case Key.Left or Key.Escape when table.OpenedKey == row.Name:
                table.ToggleKey(row);
                Focus(row.Name, null);
                return true;

            default:
                return false;
        }
    }

    private bool OnCellKey(ProjectTableViewModel table, TableCell cell, TableCellView view, Key key)
    {
        switch (key)
        {
            case Key.Enter or Key.F2:
                table.BeginEdit(cell);
                return true;

            case Key.Delete or Key.Back:
                table.Clear(cell);
                return true;

            case Key.Up or Key.Down:
                return Move(table, cell.Row.Name, cell.Environment, key == Key.Up ? -1 : 1);

            case Key.Right:
                return view.StepAction(null, key);

            case Key.Left when table is { IsAll: false, OffersAll: true } && !cell.Row.IsRemoved:
            case Key.Escape when table.IsAll:
                Focus(cell.Row.Name, null);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Goes to the key over or under this one, by way of an open key's lines.</summary>
    private bool Move(ProjectTableViewModel table, string key, string? environment, int by)
    {
        List<(string Key, string? Environment)> places = table.InView is null
            ? [.. table.Rows.SelectMany(row => row.Name == table.OpenedKey ? row.Cells.Select(cell => (row.Name, (string?)cell.Environment)).Prepend((row.Name, null)) : [(row.Name, null)])]
            : [.. table.Rows.Select(row => (row.Name, environment))];
        var at = places.IndexOf((key, environment)) + by;

        if (at >= 0 && at < places.Count)
        {
            Focus(places[at].Key, places[at].Environment);
        }

        return true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Table);
}
