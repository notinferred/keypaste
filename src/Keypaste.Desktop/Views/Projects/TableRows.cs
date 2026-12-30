using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>
/// The table's rows, of which only those in view and one either side are built, so a project of five hundred keys opens as fast as one of twenty.
/// A row is as high as its name's lines, and an open key's lines follow it.
/// The row for a new key and the cell being typed in are drawn over them.
/// </summary>
/// <param name="grid">The table.</param>
internal sealed class TableRows(TableGrid grid) : Panel
{
    private readonly Dictionary<TableKeyRow, TableRowView> _built = [];
    private readonly Stack<TableRowView> _spare = [];
    private ProjectTableViewModel? _table;
    private TableNewKey? _newKey;
    private TableEditor? _editor;
    private double _newKeyHeight;

    // Where each row starts and how high it is, but for the lines of an open key, which follow it.
    private double[] _tops = [0];
    private double[] _heights = [];
    private TableLinePlaces? _lines;
    private (IReadOnlyList<string>? Environments, bool IsNarrow) _linesOf;
    private double _editorWidth;

    // While every row is in view, what is said under the last one hangs over the table's foot, which then clips nothing.
    private bool _hangs;
    private Vector _offset;
    private Size _view;

    internal TableColumns Columns
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                Place();
                Build();
                InvalidateMeasure();

                foreach (var row in _built.Values)
                {
                    row.InvalidateMeasure();
                }
            }
        }
    } = TableColumns.None;

    internal TableGrid Grid => grid;

    internal Vector Offset => _offset;

    /// <summary>How much of the table's width is in view.</summary>
    internal double ViewWidth => _view.Width > 0 && !double.IsInfinity(_view.Width) ? _view.Width : Columns.Total;

    /// <summary>The place of an open key's lines, which stay in view while the marks scroll.</summary>
    private Rect LinesIn(TableLinePlaces lines, double top) => new Rect(_offset.X, top, ViewWidth, lines.Height).Deflate(lines.Pad).Deflate(Token.Of<Thickness>("KpHairline"));

    /// <summary>How high the rows can be before they scroll.</summary>
    internal double Room { get; set; }

    internal double RowHeight { get; } = Token.Of<double>("KpTableRowHeight");

    // How high the row for a new key is, which every other row starts under.
    private double Top => _newKey is null ? 0 : _newKeyHeight;

    internal void Show(ProjectTableViewModel? table)
    {
        _table = table;

        if (table?.NewKey is { } adding)
        {
            if (_newKey is null || !ReferenceEquals(_newKey.DataContext, adding) || _newKey.IsNarrow != table.IsNarrow)
            {
                Remove(_newKey);
                _newKey = new TableNewKey(this, table, adding);
                Children.Insert(0, _newKey);
            }
        }
        else if (_newKey is not null)
        {
            Remove(_newKey);
            _newKey = null;
        }

        Place();
        Build();
        InvalidateMeasure();
    }

    private void Place()
    {
        var rows = _table?.Rows ?? [];
        var most = Columns.Characters;

        // The same place while nothing it is made from changed, so an open key's lines stay as they are drawn.
        if (_table is not { OpenedKey: not null } table)
        {
            (_lines, _linesOf) = (null, default);
        }
        else if (_linesOf != (table.Environments, table.IsNarrow))
        {
            _linesOf = (table.Environments, table.IsNarrow);
            _lines = TableLinePlaces.Of(table.Environments, table.IsNarrow);
        }

        _tops = new double[rows.Count + 1];
        _heights = new double[rows.Count];

        for (var at = 0; at < rows.Count; at++)
        {
            _heights[at] = rows[at].ShownName is var name && name.Length <= most ? RowHeight : WrappedName.Height(WrappedName.Lines(name, most).Count, RowHeight);
            _tops[at + 1] = _tops[at] + _heights[at] + (rows[at].Name == _table?.OpenedKey ? _lines!.Height : 0);
        }
    }

    // The row at a height, or the one after them all.
    private int RowAt(double top)
    {
        var at = Array.BinarySearch(_tops, top);
        return Math.Clamp(at < 0 ? ~at - 1 : at, 0, _heights.Length);
    }

    internal void Show(Vector offset, Size view)
    {
        if (_offset == offset && _view == view)
        {
            return;
        }

        if (_offset.X != offset.X)
        {
            foreach (var row in _built.Values)
            {
                row.InvalidateArrange();
            }

            _newKey?.InvalidateArrange();
        }

        (_offset, _view) = (offset, view);
        Build();
    }

    private void Remove(Control? part)
    {
        if (part is not null)
        {
            Children.Remove(part);
        }
    }

    private void Build()
    {
        var rows = _table?.Rows ?? [];
        var first = Math.Max(RowAt(_offset.Y - Top) - 1, 0);
        var last = double.IsInfinity(_view.Height) ? rows.Count : Math.Clamp(RowAt(_offset.Y - Top + _view.Height) + 2, first, rows.Count);
        HashSet<TableKeyRow> wanted = [.. rows.Skip(first).Take(last - first)];

        // The row with the keyboard stays built, or scrolling would take the keyboard away.
        foreach (var (row, view) in _built.ToList())
        {
            if (!wanted.Contains(row) && !(view.IsKeyboardFocusWithin && rows.Contains(row)))
            {
                _built.Remove(row);
                view.Show(null, null, 0, null);
                Children.Remove(view);
                _spare.Push(view);
            }
        }

        // In the order they are drawn, which is the order a screen reader takes them in.
        var place = _newKey is null ? 0 : 1;

        for (var at = 0; at < rows.Count; at++)
        {
            var row = rows[at];

            if (!wanted.Contains(row) && !_built.ContainsKey(row))
            {
                continue;
            }

            if (!_built.TryGetValue(row, out var view))
            {
                view = _spare.TryPop(out var spare) ? spare : new TableRowView(grid, this);
                _built[row] = view;
                Children.Insert(place, view);
            }

            view.Show(row, _table, _heights[at], row.Name == _table?.OpenedKey ? _lines : null);
            place++;
        }

        InvalidateArrange();
    }

    internal TableCellView? CellOf(string key, string environment) =>
        _built.FirstOrDefault(row => row.Key.Name == key).Value?.Cells.FirstOrDefault(cell => cell.Cell?.Environment == environment);

    internal TableKeyButton? KeyOf(string key) => _built.FirstOrDefault(row => row.Key.Name == key).Value?.Key;

    /// <summary>Where a key's name, or its value in an environment, is among the rows, built or not.</summary>
    internal Rect? PlaceOf(string key, string? environment)
    {
        var rows = _table?.Rows ?? [];
        var row = rows.TakeWhile(each => each.Name != key).Count();

        if (row == rows.Count)
        {
            return null;
        }

        var top = Top + _tops[row];

        if (environment is null)
        {
            return new Rect(0, top, Columns.Name, _heights[row]);
        }

        if (_table!.InView is { } inView)
        {
            return environment == inView ? new Rect(Columns.Name, top, Columns.Each, _heights[row]) : null;
        }

        var line = _table.Environments.TakeWhile(each => each != environment).Count();

        if (key != _table.OpenedKey || _lines is not { } lines || line == lines.Heights.Count)
        {
            return null;
        }

        var under = LinesIn(lines, top + _heights[row]);
        return new Rect(under.Left + lines.Name, under.Top + lines.Heights.Take(line).Sum(), under.Width - lines.Name, lines.Heights[line]);
    }

    private double EditorTop(Rect cell) => cell.Top - (_editor is { SaysAbove: true } editor ? editor.UnderHeight : 0);

    /// <summary>A cell without the lines that part it from the row above and the one before it, which stay in view while it is typed in.</summary>
    private Rect? InsideOf(string key, string environment) => PlaceOf(key, environment) is { } place
        ? place.Deflate(Token.Of<Thickness>(_table?.IsAll == true ? "KpTableCellLine" : "KpTableRowLine"))
        : null;

    internal void MarkSpot()
    {
        foreach (var row in _built.Values)
        {
            row.MarkSpot();
        }
    }

    /// <summary>Opens the cell being typed in, or closes it.</summary>
    internal void ShowEditor()
    {
        var had = _editor is not null;
        var focused = _editor?.IsKeyboardFocusWithin == true;
        Remove(_editor);
        _editor = null;

        if (_table is { Editing: { } cell, EditText: { } text } table)
        {
            _editor = new TableEditor(grid, table, cell, text);
            Children.Add(_editor);
            UpdateLayout();
            _editor.TakeKeyboard();
        }
        else if (had && focused)
        {
            grid.FocusSpot();
        }

        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = _tops[^1];
        _hangs = false;

        if (_newKey is not null)
        {
            _newKey.Measure(new Size(Columns.Total, double.PositiveInfinity));
            _newKeyHeight = _newKey.DesiredSize.Height;
            height += _newKeyHeight;
        }

        foreach (var row in _built.Values)
        {
            row.Measure(new Size(Columns.Total, double.PositiveInfinity));
        }

        if (_editor is not null && InsideOf(_editor.Cell.Row.Name, _editor.Cell.Environment) is { } place)
        {
            _editorWidth = Math.Max(place.Width, Math.Min(Columns.Total, Token.Of<double>("KpTableEditorLeast")));
            _editor.Measure(new Size(_editorWidth, double.PositiveInfinity));
            _hangs = height <= Room && place.Top + _editor.DesiredSize.Height <= Room;
            _editor.SaysAbove = !_hangs && place.Top + _editor.DesiredSize.Height > height && place.Top >= _editor.UnderHeight;
            _editor.Measure(new Size(_editorWidth, double.PositiveInfinity));
            height = _hangs ? height : Math.Max(height, EditorTop(place) + _editor.DesiredSize.Height);
        }

        return new Size(_table is { Shown.Count: > 0 } ? Columns.Total : 0, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _newKey?.Arrange(new Rect(0, 0, Columns.Total, Top));
        grid.Classes.Set("let-out", _hangs);

        if (_table is { } table)
        {
            for (var at = 0; at < table.Rows.Count; at++)
            {
                if (_built.TryGetValue(table.Rows[at], out var view))
                {
                    view.Arrange(new Rect(0, Top + _tops[at], Columns.Total, _tops[at + 1] - _tops[at]));
                }
            }

            if (_editor is not null && InsideOf(_editor.Cell.Row.Name, _editor.Cell.Environment) is { } place)
            {
                // Wider than its column, it opens towards the side with room.
                var left = place.Left + _editorWidth > Math.Max(finalSize.Width, _offset.X + _view.Width) ? place.Right - _editorWidth : place.Left;
                _editor.Classes.Set("from-the-right", left < place.Left);
                _editor.Arrange(new Rect(left, EditorTop(place), _editorWidth, _editor.DesiredSize.Height));
            }
        }

        return finalSize;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        // A press beside the cells ends the typing, as one anywhere else on the page does.
        if (!e.Handled && e.Source is not TableCellView)
        {
            _table?.EndEdit();
        }
    }
}
