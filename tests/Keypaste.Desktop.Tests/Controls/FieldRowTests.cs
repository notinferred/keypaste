using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A row's hairline, and its label, which names itself in a tooltip only while it is trimmed, so pointing at a whole label shows nothing new.</summary>
[Trait("Level", "UI")]
public sealed class FieldRowTests
{
    private static object? TipOf(string label)
    {
        var row = new FieldRow { Label = label, Content = new TextBlock { Text = "value" } };
        var window = new Window { Width = 400, Height = 100, Content = row };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var tip = ToolTip.GetTip(row.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "Label"));
        window.Close();
        return tip;
    }

    [Theory]
    [InlineData("field-row", true)]
    [InlineData("field-row-editing", false)]
    [InlineData("field-row-error", false)]
    public Task An_items_row_stands_on_its_hairline_until_an_edit_or_error_line_takes_its_place(string id, bool shown) => HeadlessSession.On(() =>
    {
        var part = ComponentSheet.Parts.Single(part => part.Id == id);
        var rows = part.Build();
        var window = ComponentSheet.Cell(rows, part.Width, part.Height);
        window.Show();
        WindowInput.Drain();
        rows.GetVisualDescendants().OfType<UsernameBox>().SingleOrDefault()?.Focus(NavigationMethod.Tab);
        WindowInput.Drain();

        var row = rows.GetVisualDescendants().OfType<FieldRow>().Single();
        var rule = row.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Rule");
        Assert.Equal(shown, rule.IsVisible);
        if (shown)
        {
            Assert.Equal(row.Bounds.Height, rule.TranslatePoint(new Point(0, rule.Bounds.Height), row)!.Value.Y);
        }

        // The rows' frame draws no line of its own, which would sit under an error's message.
        Assert.Equal(0, rows.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("fields")).BoxShadow.Count);
        window.Close();
    });

    [Fact]
    public Task A_whole_label_has_no_tooltip() => HeadlessSession.On(() => Assert.Null(TipOf("Username")));

    [Fact]
    public Task A_trimmed_label_names_itself_in_its_tooltip()
    {
        const string label = "A label far longer than the label column has room for";
        return HeadlessSession.On(() => Assert.Equal(label, TipOf(label)));
    }
}
