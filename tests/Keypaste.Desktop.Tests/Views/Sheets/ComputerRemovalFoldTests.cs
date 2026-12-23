using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Clients;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Removal;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.Views.Sheets;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Sheets;

/// <summary>
/// Uninstall's list in a short window (144): it ends between two lines with its scroll bar in view, whatever the window's height and
/// however much it lists, and in a window with room it is shown whole.
/// </summary>
[Trait("Level", "UI")]
public sealed class ComputerRemovalFoldTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task No_window_height_cuts_a_line_of_the_list(bool hasTool) => HeadlessSession.On(async () =>
    {
        using var home = new TempVault();
        var machine = McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? home.Home : null, McpClientMachine.CurrentPlatform);

        if (hasTool)
        {
            var file = McpClientCatalog.Find("cursor")!.Configuration!.PathOn(machine)!;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, """{"mcpServers": {"keypaste": {"command": "k"}}}""", TestContext.Current.CancellationToken);
        }

        using var removal = new ComputerRemovalViewModel(
            () => new ComputerRemoval(machine, new NothingRuns()) { Login = new RecordingLoginItem(), TerminalLink = FakeCliLink.At(CliLinkState.ThisCopy) },
            home.Home, new InstallRoute(InstalledBy.Unknown, null, null), TimeProvider.System, () => { }, () => { }, () => { }, [home.Path_], signedIn: true);
        var window = new Window { Width = 720, Height = 900, Content = new ComputerRemovalDialog { DataContext = removal } };
        window.Show();
        await removal.AskCommand.PressAsync();
        Assert.Equal(RemovalStage.Confirming, removal.Stage);
        WindowInput.Drain();

        var list = window.GetVisualDescendants().OfType<WholeLines>().Single(lines => lines.IsEffectivelyVisible);
        var scroller = Assert.IsType<ScrollViewer>(list.Child);
        var bar = scroller.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical);
        Assert.Equal(list.Bounds.Height, scroller.Bounds.Height + scroller.Margin.Top + scroller.Margin.Bottom, 0.5);
        Assert.False(bar.IsVisible);
        Assert.False(scroller.Focusable, "a list shown whole is a Tab stop");
        var shortened = 0;

        for (var height = 520; height > 300; height -= 3)
        {
            window.Height = height;
            WindowInput.Drain();
            var presenter = scroller.Presenter!;

            if (scroller.Extent.Height <= scroller.Viewport.Height + 0.5)
            {
                continue;
            }

            shortened++;
            Assert.True(scroller.Focusable && scroller.IsTabStop, $"the keyboard can't reach the list at {height}");
            Assert.True(bar.IsVisible, $"no scroll bar at {height}");
            Assert.True(ShownWhole(bar), $"the scroll bar is cut off at {height}");

            foreach (var line in presenter.GetVisualDescendants().OfType<Control>().Where(control => control is TextBlock or KpIcon && control.IsEffectivelyVisible))
            {
                var top = line.TranslatePoint(default, presenter)!.Value.Y;
                Assert.False(top < presenter.Bounds.Height - 0.5 && top + line.Bounds.Height > presenter.Bounds.Height + 1, $"{(line as TextBlock)?.Text} is cut at {height}");
            }
        }

        Assert.True(shortened > 20, $"only {shortened} heights were short");
        window.Close();
    });

    /// <summary>With only the keyboard, Shift+Tab from Cancel reaches a list too long for its window, Page Down shows its end, and Tab goes back to Cancel.</summary>
    [Fact]
    public Task The_keyboard_reaches_and_scrolls_a_list_too_long_for_its_window() => HeadlessSession.On(async () =>
    {
        using var home = new TempVault();
        var machine = McpClientMachine.From(name => name is "HOME" or "USERPROFILE" ? home.Home : null, McpClientMachine.CurrentPlatform);
        using var removal = new ComputerRemovalViewModel(
            () => new ComputerRemoval(machine, new NothingRuns()) { Login = new RecordingLoginItem(), TerminalLink = FakeCliLink.At(CliLinkState.ThisCopy) },
            home.Home, new InstallRoute(InstalledBy.Unknown, null, null), TimeProvider.System, () => { }, () => { }, () => { }, [home.Path_], signedIn: true);
        var window = new Window { Width = 720, Height = 360, Content = new ComputerRemovalDialog { DataContext = removal } };
        window.Show();
        await removal.AskCommand.PressAsync();
        WindowInput.Drain();
        var scroller = Assert.IsType<ScrollViewer>(window.GetVisualDescendants().OfType<WholeLines>().Single(lines => lines.IsEffectivelyVisible).Child);
        var cancel = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CancelRemoval");
        cancel.Focus();

        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.True(scroller.IsFocused, $"Shift+Tab reached {window.FocusManager?.GetFocusedElement()}");
        window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.Equal(scroller.Extent.Height - scroller.Viewport.Height, scroller.Offset.Y, 0.5);

        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Assert.True(cancel.IsFocused);
        window.Close();
    });

    // Whether nothing it is in clips it; its scroll viewer stands past the form's edge, in the sheet's padding.
    private static bool ShownWhole(Control control) => control.GetVisualAncestors().Where(ancestor => ancestor.ClipToBounds)
        .All(ancestor => control.TranslatePoint(new Point(control.Bounds.Width, 0), ancestor)!.Value.X <= ancestor.Bounds.Width + 0.5);
}
