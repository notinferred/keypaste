using Avalonia.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>The measures many screens share, as DESIGN gives them, so one screen's fix can't move the others.</summary>
[Trait("Level", "UI")]
public sealed class SharedMeasuresTests
{
    /// <summary>Text on several lines stands 1.4 times its size apart (DESIGN, 1.2), at every size a sentence takes.</summary>
    [Theory]
    [InlineData("cell wraps", 13)]
    [InlineData("form-text", 13)]
    [InlineData("note-text", 12.5)]
    [InlineData("log-text wraps", 12.5)]
    [InlineData("sheet-sub", 12.5)]
    [InlineData("sheets-sub", 12.5)]
    [InlineData("sheets-line", 12.5)]
    [InlineData("sheets-note", 12.5)]
    [InlineData("sheets-file-sub", 12.5)]
    [InlineData("cell-note", 11.5)]
    [InlineData("table-note", 11.5)]
    [InlineData("field-problem", 11.5)]
    [InlineData("generator-note", 11.5)]
    public Task Text_on_several_lines_stands_as_far_apart_as_drawn(string classes, double size) => HeadlessSession.On(() =>
    {
        var text = new TextBlock { Text = "one\ntwo\nthree" };
        text.Classes.AddRange(classes.Split(' '));
        var window = new Window { Content = text, Width = 300, Height = 200 };
        window.Show();
        WindowInput.Drain();

        Assert.Equal(size, text.FontSize);
        Assert.Equal(1.4 * size, text.TextLayout.Height / 3, 0.15);
        window.Close();
    });
}
