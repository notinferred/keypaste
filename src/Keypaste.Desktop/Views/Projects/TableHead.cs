using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Projects;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>The table's headings: Key, then each environment in view.</summary>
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

        foreach (var environment in table.Shown)
        {
            Children.Add(Heading(table, environment, first: Children.Count == 1));
        }
    }

    private static TableHeading Heading(ProjectTableViewModel table, string environment, bool first)
    {
        var shown = Keypaste.Model.EntryNameSanitizer.Sanitize(environment).Text;

        // Whole on as many lines as it needs, since two long names can differ only at their end.
        if (table.IsAll)
        {
            var mark = new TableHeading { Classes = { "table-heading", "mark" }, Child = new TextBlock { Classes = { "mono", "table-environment" }, Text = shown } };
            mark.Classes.Set("first", first);
            AutomationProperties.SetName(mark, shown);
            return mark;
        }

        var words = new StackPanel { Classes = { "environment-words" }, Children = { new TextBlock { Classes = { "value-in" }, Text = Strings.ValueIn } } };
        words.Children.Add(new TextBlock { Classes = { "mono", "table-environment" }, Text = shown });

        if (!table.IsNarrow && Fact(table, environment) is { } fact)
        {
            words.Children.Add(fact);
        }

        var heading = new TableHeading { Classes = { "table-heading" }, Child = words };
        heading.Classes.Set("first", first);
        AutomationProperties.SetName(heading, UseText.ValueIn(shown));
        return heading;
    }

    /// <summary>The .env here that keeps an environment, which opens the project's folders, or null.</summary>
    internal static Button? Fact(ProjectTableViewModel table, string environment)
    {
        if (table.KeptIn(environment) is not { Count: > 0 } files)
        {
            return null;
        }

        var words = new StackPanel { Classes = { "environment-words" }, Children = { new KpIcon { Icon = "laptop", Classes = { "small" } }, new TextBlock { Classes = { "mono" }, Text = files[0] } } };

        if (files.Count > 1)
        {
            words.Children.Add(new TextBlock { Text = UseText.Plus(files.Count - 1) });
        }

        var fact = new Button { Name = "KeptIn", Classes = { "ghost", "kept-in" }, Content = words, Command = table.ShowFoldersCommand };
        var tip = UseText.KeepsEnvironmentIn(Keypaste.Model.EntryNameSanitizer.Sanitize(environment).Text, UseText.And(files));
        ToolTip.SetTip(fact, tip);
        AutomationProperties.SetName(fact, tip);
        return fact;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = Token.Of<double>("KpTableHeadHeight");

        foreach (var part in Children)
        {
            part.Measure(new Size(part == _name ? _columns.Name : _columns.Each, double.PositiveInfinity));
            height = Math.Max(height, part.DesiredSize.Height);
        }

        return new Size(double.IsInfinity(availableSize.Width) ? _columns.Total : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var at = 1; at < Children.Count; at++)
        {
            Children[at].Arrange(new Rect(_columns.Left(at - 1) - _offset, 0, _columns.Each, finalSize.Height));
        }

        _name.Arrange(new Rect(0, 0, _columns.Name, finalSize.Height));
        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TablePartPeer(this, AutomationControlType.Header);
}
