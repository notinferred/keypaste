using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>An open key under its row: a line for each environment, where its value is read, changed, added and copied.</summary>
internal sealed class TableLines : Border
{
    private readonly List<TableCellView> _cells = [];

    internal TableLines(TableGrid grid, TableKeyRow row, TableLinePlaces places)
    {
        Row = row;
        Places = places;
        Classes.Add("table-lines");
        Padding = places.Pad;
        AutomationProperties.SetName(this, UseText.KeyEverywhere(row.ShownName));
        var lines = new Grid { ColumnDefinitions = [new ColumnDefinition(places.Name, GridUnitType.Pixel), new ColumnDefinition(1, GridUnitType.Star)] };

        for (var at = 0; at < row.Cells.Count; at++)
        {
            lines.RowDefinitions.Add(new RowDefinition(places.Heights[at], GridUnitType.Pixel));
            var name = new Border { Classes = { "table-line-name" }, Child = new TextBlock { Classes = { "mono" }, Text = string.Join('\n', places.Names[at]) } };
            var cell = new TableCellView(grid, isLine: true) { Classes = { "last" } };
            name.Classes.Set("first-line", at == 0);
            cell.Classes.Set("first-line", at == 0);
            Grid.SetRow(name, at);
            Grid.SetRow(cell, at);
            Grid.SetColumn(cell, 1);
            cell.Show(row.Cells[at]);
            _cells.Add(cell);
            lines.Children.Add(name);
            lines.Children.Add(cell);
        }

        Child = new Border { Classes = { "table-lines-box" }, Child = lines };
    }

    internal TableKeyRow Row { get; }

    internal TableLinePlaces Places { get; }

    internal IReadOnlyList<TableCellView> Cells => _cells;

    /// <summary>Lets go of the cells, as the key closes.</summary>
    internal void Leave() => _cells.ForEach(cell => cell.Show(null));

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Group);
}
