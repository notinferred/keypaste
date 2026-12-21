using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

[Trait("Level", "UI")]
public sealed class BoxedTableTests
{
    [Fact]
    public Task The_ring_takes_no_room_and_each_rule_belongs_to_the_following_row() => HeadlessSession.On(() =>
    {
        var first = Fact("Location", new TextBlock { Text = "Home" });
        var last = Fact("Changed", new TextBlock { Text = "Today" });
        var table = new BoxedTable { Content = new GroupedRows { Children = { first, last } }, VerticalAlignment = VerticalAlignment.Top };
        var window = new Window { Content = table, Width = 644, Height = 150 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(76, table.Bounds.Height);
            Assert.Equal(new Rect(0, 0, 644, 38), first.Bounds);
            Assert.Equal(new Rect(0, 38, 644, 38), last.Bounds);
            Assert.False(Rule(first).IsEffectivelyVisible);
            Assert.True(Rule(last).IsEffectivelyVisible);
            Assert.Equal(0, Rule(last).TranslatePoint(default, table)!.Value.X);
            Assert.Equal(644, Rule(last).Bounds.Width);
            Assert.Equal(14, Label(first).TranslatePoint(default, table)!.Value.X);
            Assert.Equal(242, ValueStart(first));
            Assert.Equal(242, ValueStart(last));
            first.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(Rule(last).IsEffectivelyVisible);
            Assert.Equal(38, table.Bounds.Height);
        }
        finally
        {
            window.Close();
        }

        static Border Rule(FieldRow row) => row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Rule");
    });

    [Fact]
    public Task A_short_sheet_label_and_a_received_value_leave_room_for_their_controls() => HeadlessSession.On(() =>
    {
        var reach = Fact("Reaches", new TextBlock { Text = "All vaults" });
        var received = new TextBlock { Text = "me" };
        var field = Fact("Username", new FieldCell { Content = received });
        var stack = new StackPanel
        {
            Children =
            {
                new BoxedTable { Classes = { "in-sheet" }, Content = reach },
                new BoxedTable { Classes = { "received" }, Content = field },
            },
        };
        var window = new Window { Content = stack, Width = 400, Height = 160 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(132, ValueStart(reach));
            Assert.Equal(120, received.TranslatePoint(default, field)!.Value.X);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task A_long_name_gives_the_value_room_and_gets_its_column_back() => HeadlessSession.On(() =>
    {
        var value = new TextBlock { Text = "Today" };
        var row = Fact("A long label for a fact that might not fit", value);
        var table = new BoxedTable { Content = row, Width = 644 };
        var window = new Window { Content = table, Width = 644, Height = 80 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(242, ValueStart(row));
            table.Width = 260;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(row.Label, ToolTip.GetTip(Label(row)));
            Assert.True(value.Bounds.Width >= 80);
            Assert.True(ValueStart(row) + value.Bounds.Width <= table.Bounds.Width - 12);
            table.Width = 644;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(242, ValueStart(row));
        }
        finally
        {
            window.Close();
        }
    });

    private static FieldRow Fact(string label, Control value) => new() { Classes = { "boxed" }, Label = label, Content = value };

    private static TextBlock Label(FieldRow row) => row.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "Label");

    private static double ValueStart(FieldRow row) => Assert.IsAssignableFrom<Control>(row.Content).TranslatePoint(default, row)!.Value.X;
}
