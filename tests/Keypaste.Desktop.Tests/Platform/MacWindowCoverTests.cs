using Avalonia;
using Avalonia.Media;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>The app's own window is covered whole, in the window colour the app's tokens hold.</summary>
[Trait("Level", "UI")]
public sealed class MacWindowCoverTests
{
    [Fact]
    public Task The_sheet_fills_the_apps_window_in_its_colour() => HeadlessSession.On(() =>
    {
        var window = new MainWindow();
        window.Show();
        WindowInput.Drain();

        var shape = Assert.NotNull(MacWindowCover.Shape(window));

        Assert.Equal(new Rect(window.ClientSize), shape.Place);
        Assert.Equal(byte.MaxValue, shape.Colour.A);
        Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color, shape.Colour);
        window.Close();
    });
}
