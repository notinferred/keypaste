using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>One key's row: its name, which stays while the marks scroll, then its value in the environment in view, or a mark for every one and, while it is open, its lines.</summary>
internal sealed class TableRowView : Panel
{
    private readonly TableGrid _grid;
    private readonly TableRows _rows;
    private readonly KpIcon _icon = new();
    private readonly KpIcon _opens = new() { Classes = { "key-opens" } };
    private readonly TextBlock _words = new() { Classes = { "mono" } };
    private readonly Border _name;
    private readonly Grid _nameLine;
    private readonly List<TableMark> _marks = [];
    private TableCellView? _value;
    private TableLines? _lines;
    private Button? _keep;
    private TableKeyRow? _row;
    private double _height;

    internal TableRowView(TableGrid grid, TableRows rows)
    {
        _grid = grid;
        _rows = rows;
        Classes.Add("table-row");
        Grid.SetColumn(_words, 1);
        Grid.SetColumn(_opens, 2);
        Key = new TableKeyButton
        {
            Classes = { "table-key" },
            Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Classes = { "table-name-line" }, Children = { _icon, _words, _opens } },
            Command = new RelayCommand(Press),
        };
        Key.GotFocus += (_, _) => _grid.Take(_row?.Name, null);
        _nameLine = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { Key } };

        // Read first and drawn over the marks, which scroll beneath it.
        _name = new Border { Classes = { "table-name" }, Child = new Border { Classes = { "name-ground" }, Child = _nameLine }, ZIndex = 1 };
        Children.Add(_name);
    }

    internal TableKeyButton Key { get; }

    /// <summary>The key's value in the environment in view, or each one's while it is open.</summary>
    internal IReadOnlyList<TableCellView> Cells => _lines?.Cells ?? (_value is { } value ? [value] : []);

    private ProjectTableViewModel? Table => _grid.DataContext as ProjectTableViewModel;

    internal void Show(TableKeyRow? row, ProjectTableViewModel? table, double height, TableLinePlaces? lines)
    {
        if (!ReferenceEquals(_row, row))
        {
            _row?.PropertyChanged -= OnRowChanged;
            _row = row;
            row?.PropertyChanged += OnRowChanged;
        }

        _height = height;
        var marks = table is { IsAll: true } ? table.Environments : [];

        while (_marks.Count > marks.Count)
        {
            Children.Remove(_marks[^1]);
            _marks[^1].Show(null);
            _marks.RemoveAt(_marks.Count - 1);
        }

        while (_marks.Count < marks.Count)
        {
            var mark = new TableMark(_grid);
            mark.Classes.Set("first", _marks.Count == 0);
            _marks.Add(mark);
            Children.Add(mark);
        }

        for (var at = 0; at < _marks.Count; at++)
        {
            _marks[at].Show(row?[marks[at]], table!.ShowsSame);
        }

        if (row is not null && table?.InView is { } inView)
        {
            if (_value is null)
            {
                _value = new TableCellView(_grid, isLine: false) { Classes = { "first", "last" } };
                Children.Add(_value);
            }

            _value.Show(row[inView]);
        }
        else if (_value is not null)
        {
            _value.Show(null);
            Children.Remove(_value);
            _value = null;
        }

        if (!ReferenceEquals(_lines?.Row, lines is null ? null : row) || !ReferenceEquals(_lines?.Places, lines))
        {
            if (_lines is not null)
            {
                _lines.Leave();
                Children.Remove(_lines);
                _lines = null;
            }

            if (row is not null && lines is not null)
            {
                Children.Add(_lines = new TableLines(_grid, row, lines));
            }
        }

        if (row is not null)
        {
            Say(row);
        }

        MarkSpot();
        InvalidateMeasure();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_row is { } row)
        {
            Say(row);
        }
    }

    /// <summary>One part of the table takes Tab; the arrow keys reach the rest.</summary>
    internal void MarkSpot()
    {
        Key.IsTabStop = _row is { } row && _grid.Spot == (row.Name, null);

        foreach (var cell in Cells)
        {
            cell.MarkSpot();
        }
    }

    private void Press()
    {
        if (_row is not { IsRemoved: false } row || Table is not { } table)
        {
            return;
        }

        if (table.IsAll)
        {
            table.ToggleKey(row);
        }
        else
        {
            table.OpenInAll(row.Name);
        }

        _grid.Focus(row.Name, null, _grid.ShowsKeyboard ? NavigationMethod.Directional : NavigationMethod.Pointer);
    }

    private void Say(TableKeyRow row)
    {
        var (isAll, opens) = (Table is { IsAll: true }, Table is { OffersAll: true } && !row.IsRemoved);
        var isOpen = _lines is not null;
        Classes.Set("new", row.IsNew);
        Classes.Set("removed", row.IsRemoved);
        Classes.Set("opened", isOpen);
        _icon.Icon = row.Icon;
        _words.Text = string.Join('\n', WrappedName.Lines(row.ShownName, _rows.Columns.Characters));
        AutomationProperties.SetName(this, row.IsRemoved ? UseText.KeyIsGoing(row.ShownName) : row.ShownName);

        _opens.IsVisible = opens;
        _opens.Icon = !isAll ? "layers" : isOpen ? "chevron-up" : "chevron-down";
        _opens.Classes.Set("in-all", isAll);
        Key.IsHitTestVisible = opens;
        Key.Focusable = opens;
        Key.IsOpen = isAll ? isOpen : null;
        AutomationProperties.SetName(Key, isAll || !opens ? row.ShownName : UseText.OpenKeyInAll(row.ShownName));
        ToolTip.SetTip(Key, isAll || !opens ? null : Strings.OpenInAll);

        if (_keep is not null && (!row.IsRemoved || !ReferenceEquals(_keep.CommandParameter, row)))
        {
            _nameLine.Children.Remove(_keep);
            _keep = null;
        }

        if (row.IsRemoved && _keep is null && Table is { } table)
        {
            _keep = new Button { Classes = { "sm" }, Content = Strings.KeepIt, Command = table.KeepKeyCommand, CommandParameter = row };
            AutomationProperties.SetName(_keep, UseText.KeepKey(row.ShownName));
            Grid.SetColumn(_keep, 1);
            _nameLine.Children.Add(_keep);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var columns = _rows.Columns;
        _name.Measure(new Size(columns.Name, _height));
        _value?.Measure(new Size(columns.Each, _height));

        foreach (var mark in _marks)
        {
            mark.Measure(new Size(columns.Each, _height));
        }

        _lines?.Measure(new Size(_rows.ViewWidth, _lines.Places.Height));
        return new Size(columns.Total, _height + (_lines?.Places.Height ?? 0));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = _rows.Columns;
        _name.Arrange(new Rect(_rows.Offset.X, 0, columns.Name, _height));
        _value?.Arrange(new Rect(columns.Name, 0, columns.Each, _height));

        for (var at = 0; at < _marks.Count; at++)
        {
            _marks[at].Arrange(new Rect(columns.Left(at), 0, columns.Each, _height));
        }

        _lines?.Arrange(new Rect(_rows.Offset.X, _height, _rows.ViewWidth, _lines.Places.Height));
        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Group);
}
