using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Views.Sheets;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

[Trait("Level", "UI")]
public sealed class SheetBackdropTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Only_the_opened_sheet_is_built_and_it_takes_the_new_model_on_reopening(bool openBeforeAttachment) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        var sheets = shell.Window.GetVisualDescendants().OfType<SheetBackdrop>().ToList();
        Assert.NotEmpty(sheets);
        Assert.All(sheets, sheet => Assert.Null(sheet.Child));

        var content = shell.Root.Content;
        if (openBeforeAttachment)
        {
            shell.Root.Content = null;
        }

        shell.Shell.OpenReceived(null);
        if (openBeforeAttachment)
        {
            shell.Root.Content = content;
        }

        RenderedShell.Drain();
        var first = shell.Shell.Received;
        Assert.NotNull(first);
        var opened = Assert.Single(sheets, sheet => sheet.Child is not null);
        var view = Assert.IsType<ReceiveShareView>(opened.Child);
        Assert.Same(first, view.DataContext);
        var link = shell.Named<TextBox>("ReceiveLink");
        Assert.True(link.IsFocused);
        WindowInput.Type(shell.Window, "unfinished");
        Assert.Equal("unfinished", link.Text);

        shell.Tap(shell.Named<Button>("CloseReceive"));
        Assert.False(opened.IsVisible);
        Assert.Null(view.DataContext);

        shell.Shell.OpenReceived(null);
        RenderedShell.Drain();
        Assert.Same(view, opened.Child);
        Assert.NotSame(first, view.DataContext);
        Assert.Same(shell.Shell.Received, view.DataContext);
        Assert.True(link.IsFocused);
        Assert.True(string.IsNullOrEmpty(link.Text));
        shell.Tap(shell.Named<Button>("CloseReceive"));
    });
}
