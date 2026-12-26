using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Settings;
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
            Assert.Equal(14 + 120, received.TranslatePoint(default, field)!.Value.X);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task A_long_name_wraps_whole_beside_the_value_and_gets_its_column_back() => HeadlessSession.On(() =>
    {
        var value = new TextBlock { Text = "Today" };
        var row = Fact("A long label for a fact that might not fit", value);
        var table = new BoxedTable { Content = row, Width = 644, VerticalAlignment = VerticalAlignment.Top };
        var window = new Window { Content = table, Width = 644, Height = 200 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(242, ValueStart(row));
            table.Width = 260;
            Dispatcher.UIThread.RunJobs();
            var label = Label(row);
            var lines = label.TextLayout.TextLines;
            var place = new Rect(label.TranslatePoint(default, row)!.Value, label.Bounds.Size);
            Assert.True(lines.Count > 1);
            Assert.DoesNotContain(lines, line => line.HasCollapsed);
            Assert.True(lines.Sum(line => line.Length) >= row.Label!.Length);
            Assert.All(lines.Skip(1), line => Assert.Equal(' ', row.Label[line.FirstTextSourceIndex - 1]));
            Assert.All(lines, line => Assert.True(line.Width <= place.Width));
            Assert.True(label.TextLayout.Height <= place.Height);
            Assert.True(row.Bounds.Height > 38, "the row kept the height of one line");
            Assert.True(place.Top >= 9 && place.Bottom <= row.Bounds.Height - 9, $"the name at {place} touches the edge of its row, {row.Bounds.Height} high");
            Assert.True(place.Right <= ValueStart(row));
            Assert.Null(ToolTip.GetTip(label));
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

    [Fact]
    public Task A_row_without_actions_uses_the_space_beside_its_neighbours_button() => HeadlessSession.On(() =>
    {
        var value = new TextBlock { Text = "Home" };
        var first = Fact("Location", value);
        var next = Fact("Changed", new TextBlock { Text = "Today" });
        next.Actions = new Button { Content = "Change" };
        var table = new BoxedTable { Content = new GroupedRows { Children = { first, next } } };
        var window = new Window { Content = table, Width = 360, Height = 110 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var withAction = ValueStart(first);
            Assert.Equal(withAction, ValueStart(next));
            Assert.Equal(table.Bounds.Width - 12, withAction + value.Bounds.Width);
            next.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            Assert.True(ValueStart(first) > withAction);
            next.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(withAction, ValueStart(first));
            next.Actions = null;
            Dispatcher.UIThread.RunJobs();
            Assert.True(ValueStart(first) > withAction);
            Assert.Equal(ValueStart(first), ValueStart(next));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Adjacent_settings_keep_one_value_start_as_their_different_actions_take_room() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-boxed-settings-");
        shell.Show<SettingsViewModel>(DestinationKind.Settings).Section = SettingsSectionChoice.ThisVault;
        shell.Settle();
        var first = shell.Named<TextBlock>("PasswordState").FindAncestorOfType<FieldRow>()!;
        var next = shell.Named<TextBlock>("KeyfileState").FindAncestorOfType<FieldRow>()!;
        var table = first.FindAncestorOfType<BoxedTable>()!;
        Assert.Same(table, next.FindAncestorOfType<BoxedTable>());
        var actions = new[] { Assert.IsAssignableFrom<Control>(first.Actions), Assert.IsAssignableFrom<Control>(next.Actions) };
        var widths = actions.Select(action => action.Bounds.Width).ToArray();
        Assert.NotEqual(widths[0], widths[1]);
        table.Width = 360;
        shell.Settle();
        Assert.Equal(360, table.Bounds.Width);
        Assert.Equal(ValueStart(first), ValueStart(next));
        foreach (var (row, action, width) in new[] { (first, actions[0], widths[0]), (next, actions[1], widths[1]) })
        {
            var value = Assert.IsType<TextBlock>(row.Content);
            Assert.True(value.Bounds.Width > 0);
            Assert.Equal(width, action.Bounds.Width);
            Assert.True(ValueStart(row) + value.Bounds.Width <= action.TranslatePoint(default, row)!.Value.X - 8);
            Assert.Equal(table.Bounds.Width - 12, action.TranslatePoint(default, row)!.Value.X + width);
        }

        table.Width = 644;
        shell.Settle();
        Assert.Equal(242, ValueStart(first));
        Assert.Equal(242, ValueStart(next));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_pointed_or_chosen_row_fills_to_the_tables_rounded_corners_and_no_further(bool chosen) => HeadlessSession.On(() =>
    {
        var files = new ListBox { Classes = { "fw-files" }, Items = { "Personal.kdbx" } };
        var row = Row();
        var table = new BoxedTable { Content = chosen ? files : row, VerticalAlignment = VerticalAlignment.Top };
        var window = new Window { Content = table, Width = 200, Height = 100 };
        window.Show();
        try
        {
            var rest = Pixels(window);

            if (chosen)
            {
                files.SelectedIndex = 0;
            }
            else
            {
                WindowInput.Hover(window, row);
            }

            var lit = Pixels(window);
            var (right, bottom) = ((int)table.Bounds.Width - 1, (int)table.Bounds.Height - 1);

            Assert.NotEqual(rest[(right / 2, 1)], lit[(right / 2, 1)]);

            foreach (var (x, y) in OutsideTheCurve(table.CornerRadius.TopLeft))
            {
                foreach (var corner in new[] { (x, y), (right - x, y), (x, bottom - y), (right - x, bottom - y) })
                {
                    Assert.Equal(rest[corner], lit[corner]);
                }
            }
        }
        finally
        {
            window.Close();
        }

        static IEnumerable<(int X, int Y)> OutsideTheCurve(double radius) =>
            from x in Enumerable.Range(0, (int)radius)
            from y in Enumerable.Range(0, (int)radius)
            where Math.Pow(radius - x - 0.5, 2) + Math.Pow(radius - y - 0.5, 2) > Math.Pow(radius + 1, 2)
            select (x, y);
    });

    [Fact]
    public Task The_keyboards_ring_is_whole_on_the_first_and_last_rows() => HeadlessSession.On(() =>
    {
        var rows = new[] { Row(), Row(), Row() };
        var group = new GroupedRows();
        group.Children.AddRange(rows);
        var table = new BoxedTable { Content = group, VerticalAlignment = VerticalAlignment.Top };
        var window = new Window { Content = table, Width = 200, Height = 200 };
        window.Show();
        try
        {
            var rings = rows.Select(row =>
            {
                var top = (int)row.TranslatePoint(default, table)!.Value.Y;
                Assert.True(row.Focus(NavigationMethod.Tab));
                var pixels = Pixels(window);
                return Enumerable.Range(0, (int)row.Bounds.Height)
                    .SelectMany(y => Enumerable.Range(0, (int)row.Bounds.Width).Where(x => IsRing(pixels[(x, top + y)])).Select(x => (x, y)))
                    .ToList();
            }).ToList();

            Assert.NotEmpty(rings[1]);
            Assert.Equal(rings[1], rings[0]);
            Assert.Equal(rings[1], rings[2]);
        }
        finally
        {
            window.Close();
        }

        static bool IsRing((byte Blue, byte Green, byte Red) pixel) => pixel.Blue - pixel.Red > 90;
    });

    private static Button Row() => new() { Classes = { "boxed-row" }, MinHeight = 38 };

    private static Dictionary<(int X, int Y), (byte Blue, byte Green, byte Red)> Pixels(Window window)
    {
        WindowInput.Drain();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        return FramePixels.Read(frame, pixels =>
        {
            var read = new Dictionary<(int X, int Y), (byte Blue, byte Green, byte Red)>();

            for (var y = 0; y < frame.PixelSize.Height; y++)
            {
                var row = pixels.Row(y);

                for (var x = 0; x < frame.PixelSize.Width; x++)
                {
                    read[(x, y)] = (row[x * 4], row[(x * 4) + 1], row[(x * 4) + 2]);
                }
            }

            return read;
        });
    }

    private static FieldRow Fact(string label, Control value) => new() { Classes = { "boxed" }, Label = label, Content = value };

    private static TextBlock Label(FieldRow row) => row.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "Label");

    private static double ValueStart(FieldRow row) => Assert.IsAssignableFrom<Control>(row.Content).TranslatePoint(default, row)!.Value.X;
}
