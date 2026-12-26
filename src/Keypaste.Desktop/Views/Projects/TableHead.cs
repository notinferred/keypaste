using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The table's headings: Key, then each environment with its menu, or every environment as a switch while one shows alone.</summary>
internal sealed class TableHead : Panel
{
    private readonly TableHeading _name = new() { Classes = { "table-heading", "names" }, Child = new TextBlock { Text = Strings.Key } };
    private TableColumns _columns = TableColumns.None;
    private double _offset;

    public TableHead()
    {
        Classes.Add("table-head");
        ClipToBounds = true;
        AutomationProperties.SetName(_name, Strings.Key);
    }

    internal TableColumns Columns
    {
        set
        {
            if (_columns != value)
            {
                _columns = value;
                InvalidateMeasure();
            }
        }
    }

    internal double Offset
    {
        set
        {
            _offset = value;
            InvalidateArrange();
        }
    }

    internal void Show(ProjectTableViewModel? table)
    {
        Children.Clear();

        if (table is null)
        {
            return;
        }

        // First for a screen reader, and drawn over the headings, which scroll under it.
        Children.Add(_name);

        if (table.HasTabs)
        {
            Children.Add(Tabs(table));
        }
        else
        {
            foreach (var environment in table.Shown)
            {
                Children.Add(Heading(table, environment, first: Children.Count == 1));
            }
        }
    }

    private static TableHeading Heading(ProjectTableViewModel table, string environment, bool first)
    {
        var shown = Keypaste.Core.EntryNameSanitizer.Sanitize(environment).Text;
        var name = new Button { Classes = { "table-environment" }, Content = shown, Command = table.ShowOnlyCommand, CommandParameter = environment };
        ToolTip.SetTip(name, UseText.ShowOnly(shown));
        AutomationProperties.SetName(name, UseText.ShowOnly(shown));
        var menu = new ButtonMenu { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(new MenuItem { Header = UseText.ShowOnly(shown), Icon = new KpIcon { Icon = "eye" }, Command = table.ShowOnlyCommand, CommandParameter = environment });

        if (table.Shown.Count > 1)
        {
            menu.Items.Add(new MenuItem { Header = UseText.HideEnvironment(shown), Icon = new KpIcon { Icon = "eye-off" }, Command = table.ToggleColumnCommand, CommandParameter = environment });
        }

        foreach (var choice in table.EnvironmentMenu(environment))
        {
            var item = new MenuItem { Header = choice.Words, Icon = new KpIcon { Icon = choice.Icon }, Command = choice.Run };
            item.Classes.Set("danger", choice.IsDanger);

            if (choice.StartsGroup)
            {
                menu.Items.Add(new Separator());
            }

            menu.Items.Add(item);
        }

        var more = new Button { Classes = { "icon", "ghost", "table-action" }, Content = new KpIcon { Icon = "ellipsis", Classes = { "small" } }, Flyout = menu };
        AutomationProperties.SetName(more, UseText.MoreFor(shown));
        ToolTip.SetTip(more, UseText.MoreFor(shown));
        Grid.SetColumn(more, 1);
        var heading = new TableHeading { Classes = { "table-heading" }, Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { name, more } } };
        heading.Classes.Set("first", first);
        AutomationProperties.SetName(heading, shown);
        return heading;
    }

    private static TableHeading Tabs(ProjectTableViewModel table)
    {
        var tabs = new StackPanel { Classes = { "table-tabs" } };

        foreach (var environment in table.Environments)
        {
            var shown = Keypaste.Core.EntryNameSanitizer.Sanitize(environment).Text;
            var tab = new ToggleButton { Classes = { "table-tab" }, Content = shown, IsChecked = environment == table.Only, Command = table.ShowOnlyCommand, CommandParameter = environment };
            AutomationProperties.SetName(tab, UseText.ShowOnly(shown));
            tabs.Children.Add(tab);
        }

        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { new ScrollViewer { Content = tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled } } };

        if (!table.IsNarrow)
        {
            var every = new Button { Classes = { "ghost", "sm" }, Content = Strings.ShowAllEnvironments, Command = table.ShowEveryCommand };
            Grid.SetColumn(every, 1);
            line.Children.Add(every);
        }

        var heading = new TableHeading { Classes = { "table-heading", "first" }, Child = line };
        AutomationProperties.SetName(heading, table.Only ?? string.Empty);
        return heading;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = Token.Of<double>("KpTableHeadHeight");
        var environments = Children.Count - 1;

        _name.Measure(new Size(_columns.Name, height));

        for (var at = 0; at < environments; at++)
        {
            Children[at + 1].Measure(new Size(_columns.Of(at, environments).Width, height));
        }

        return new Size(double.IsInfinity(availableSize.Width) ? _columns.Total : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var environments = Children.Count - 1;

        for (var at = 0; at < environments; at++)
        {
            var (left, width) = _columns.Of(at, environments);
            Children[at + 1].Arrange(new Rect(left - _offset, 0, width, finalSize.Height));
        }

        _name.Arrange(new Rect(0, 0, _columns.Name, finalSize.Height));
        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Header);
}
