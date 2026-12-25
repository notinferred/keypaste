using Avalonia.Controls;
using Avalonia.Layout;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A button that says it is working is as wide as before, unless its new words need more.</summary>
[Trait("Level", "UI")]
public sealed class BusyWidthTests
{
    [Theory]
    [InlineData("Delete 3 items forever", "Deleting…", false)]
    [InlineData("Open", "Waiting for your key…", true)]
    public Task A_busy_button_never_shrinks(string words, string busy, bool grows) => HeadlessSession.On(() =>
    {
        var button = new Button { Content = words, HorizontalAlignment = HorizontalAlignment.Left };
        var window = new Window { Width = 400, Height = 300, Content = button };
        window.Show();

        try
        {
            WindowInput.Drain();
            var (width, least) = (button.Bounds.Width, button.MinWidth);

            for (var time = 0; time < 2; time++)
            {
                button.Content = busy;
                button.Classes.Add("busy");
                WindowInput.Drain();
                Assert.True(grows ? button.Bounds.Width > width : button.Bounds.Width == width, $"{width} became {button.Bounds.Width}");

                button.Content = words;
                button.Classes.Remove("busy");
                WindowInput.Drain();
                Assert.Equal((width, least), (button.Bounds.Width, button.MinWidth));
            }

            button.Content = "Go";
            WindowInput.Drain();
            Assert.True(button.Bounds.Width < width, "the width outlived the wait");
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task A_stretched_busy_button_follows_the_window() => HeadlessSession.On(() =>
    {
        var button = new Button { Content = "Unlock", HorizontalAlignment = HorizontalAlignment.Stretch };
        var window = new Window { Width = 400, Height = 300, Content = button };
        window.Show();

        try
        {
            WindowInput.Drain();
            button.Classes.Add("busy");
            window.Width = 300;
            WindowInput.Drain();
            Assert.Equal(300, button.Bounds.Width);
        }
        finally
        {
            window.Close();
        }
    });
}
