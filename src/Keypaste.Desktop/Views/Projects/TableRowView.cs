using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>One key's row: its name, which stays while the environments scroll, and a cell for each environment in view.</summary>
internal sealed class TableRowView : Panel
{
    private readonly TableGrid _grid;
    private readonly TableRows _rows;
    private readonly KpIcon _icon = new();
    private readonly TextBlock _words = new() { Classes = { "mono" } };
    private readonly Border _name;
    private readonly Grid _nameLine;
    private readonly List<TableCellView> _cells = [];
    private Button? _keep;
    private TableKeyRow? _row;
    private IReadOnlyList<string> _shown = [];

    internal TableRowView(TableGrid grid, TableRows rows)
    {
        _grid = grid;
        _rows = rows;
        Classes.Add("table-row");
        Grid.SetColumn(_words, 1);
        _nameLine = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Classes = { "table-name-line" }, Children = { _icon, _words } };

        // Read first and drawn over the cells, which scroll beneath it.
        _name = new Border { Classes = { "table-name" }, Child = new Border { Classes = { "name-ground" }, Child = _nameLine }, ZIndex = 1 };
        Children.Add(_name);
    }

    internal IReadOnlyList<TableCellView> Cells => _cells;

    internal void Show(TableKeyRow? row, IReadOnlyList<string> shown)
    {
        if (ReferenceEquals(_row, row) && _shown.SequenceEqual(shown, StringComparer.Ordinal))
        {
            return;
        }

        _row?.PropertyChanged -= OnRowChanged;
        _row = row;
        _shown = shown;

        while (_cells.Count > shown.Count)
        {
            Children.Remove(_cells[^1]);
            _cells.RemoveAt(_cells.Count - 1);
        }

        while (_cells.Count < shown.Count)
        {
            var cell = new TableCellView(_grid);
            _cells.Add(cell);
            Children.Add(cell);
        }

        for (var at = 0; at < _cells.Count; at++)
        {
            _cells[at].Classes.Set("first", at == 0);
            _cells[at].Classes.Set("last", at > 0 && at == _cells.Count - 1);
            _cells[at].Show(row?[shown[at]]);
        }

        if (row is not null)
        {
            row.PropertyChanged += OnRowChanged;
            Say(row);
        }

        InvalidateMeasure();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_row is { } row)
        {
            Say(row);
        }
    }

    private void Say(TableKeyRow row)
    {
        Classes.Set("new", row.IsNew);
        Classes.Set("removed", row.IsRemoved);
        _icon.Icon = row.Icon;
        _words.Text = row.ShownName;
        AutomationProperties.SetName(this, row.IsRemoved ? UseText.KeyIsGoing(row.ShownName) : row.ShownName);

        if (_keep is not null && !ReferenceEquals(_keep.CommandParameter, row))
        {
            _nameLine.Children.Remove(_keep);
            _keep = null;
        }

        if (row.IsRemoved && _keep is null && _grid.DataContext is ProjectTableViewModel table)
        {
            _keep = new Button { Classes = { "sm" }, Content = Strings.KeepIt, Command = table.KeepKeyCommand, CommandParameter = row };
            AutomationProperties.SetName(_keep, UseText.KeepKey(row.ShownName));
            Grid.SetColumn(_keep, 1);
            _nameLine.Children.Add(_keep);
        }
        else if (!row.IsRemoved && _keep is not null)
        {
            _nameLine.Children.Remove(_keep);
            _keep = null;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var columns = _rows.Columns;
        _name.Measure(new Size(columns.Name, _rows.RowHeight));

        for (var at = 0; at < _cells.Count; at++)
        {
            _cells[at].Measure(new Size(columns.Of(at, _cells.Count).Width, _rows.RowHeight));
        }

        return new Size(columns.Total, _rows.RowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = _rows.Columns;
        _name.Arrange(new Rect(_rows.Offset.X, 0, columns.Name, finalSize.Height));

        for (var at = 0; at < _cells.Count; at++)
        {
            var (left, width) = columns.Of(at, _cells.Count);
            _cells[at].Arrange(new Rect(left, 0, width, finalSize.Height));
        }

        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Group);
}
