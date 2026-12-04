using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Keypaste.App.Navigation;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.App.Views;
using Xunit;

namespace Keypaste.App.Tests.Views;

/// <summary>A menu or popover closes at a click anywhere outside it, as every Mac and Windows app's does; New item's menu once its 100 ms fade ends.</summary>
[Trait("Level", "UI")]
public sealed class LightDismissTests
{
    [Fact]
    public Task A_button_menu_closes_at_a_click_elsewhere_in_the_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-menu-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("NewItemMenuButton");

        shell.Tap(shell.Named<TextBox>("TitleSearch"));

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task A_button_menu_closes_at_a_click_on_the_title_bar() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-title-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("NewItemMenuButton");

        shell.Tap(shell.Named<Border>("TitleBar"));

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task A_button_menu_closes_when_the_window_stops_being_in_front() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-deactivate-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("NewItemMenuButton");

        WindowInput.Deactivate(shell.Window);

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    // macOS makes a popup that takes the keyboard the key window, so the click back in the window only makes the window key again.
    [Fact]
    public Task A_button_menu_closes_when_its_window_comes_back_in_front() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-activate-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("NewItemMenuButton");

        Activate(shell.Window);

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task A_popover_closes_when_its_window_comes_back_in_front() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-popover-activate-");
        shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        var learnMore = shell.Named<Button>("LearnMoreRecommendations");
        learnMore.Flyout!.ShowAt(learnMore);
        RenderedShell.Drain();

        Activate(shell.Window);

        Assert.False(Popup(learnMore.Flyout).IsOpen);
    });

    [Fact]
    public Task Every_menu_closes_as_keypaste_goes_to_the_background() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-background-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("NewItemMenuButton");

        Keypaste.App.Controls.LightDismiss.CloseAll();
        RenderedShell.Drain();

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task A_popover_closes_at_a_click_elsewhere_in_the_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-popover-");
        shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        var learnMore = shell.Named<Button>("LearnMoreRecommendations");
        learnMore.Flyout!.ShowAt(learnMore);
        RenderedShell.Drain();
        var popup = Popup(learnMore.Flyout);
        Assert.True(popup.IsOpen);

        shell.Tap(shell.Named<Border>("Sidebar").IsEffectivelyVisible ? shell.Named<Border>("Sidebar") : shell.Named<ListBox>("RailNav"));

        Assert.False(popup.IsOpen);
    });

    [Fact]
    public Task A_menu_in_a_dialog_closes_at_a_click_elsewhere_in_the_dialog() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-dialog-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.ChooseTemplateCommand.Press();
        entries.NewItem!.ChooseTemplateCommand.Press(Keypaste.App.ViewModels.ItemTemplate.Login);
        RenderedShell.Drain();
        var (menu, _) = shell.OpenMenu("AddFieldMenu");

        shell.Tap(shell.Named<TextBox>("NewItemTitle"));

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task A_button_menu_closes_at_a_click_elsewhere_at_twice_the_size() => HeadlessSession.On(() =>
    {
        InterfaceZoom.Enlarge();
        InterfaceZoom.Enlarge();
        InterfaceZoom.Enlarge();
        InterfaceZoom.Enlarge();

        try
        {
            using var shell = new RenderedShell("keypaste-light-dismiss-zoom-");
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
            var (menu, _) = shell.OpenMenu("NewItemMenuButton");

            ClickFarRight(shell);

            Menus.WaitOutTheExit(menu);
            Assert.False(menu.IsOpen);
        }
        finally
        {
            while (InterfaceZoom.CanReduce)
            {
                InterfaceZoom.Reduce();
            }
        }
    });

    // The middle of the window's right edge, which no menu opened from the sidebar covers at any size.
    private static void ClickFarRight(RenderedShell shell)
    {
        var point = new Avalonia.Point(shell.Window.ClientSize.Width - 24, shell.Window.ClientSize.Height / 2);
        shell.Frame();
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(shell.Window, point, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(shell.Window, point, Avalonia.Input.MouseButton.Left);
        RenderedShell.Drain();
    }

    // What the platform does when the window becomes the one in front again.
    private static void Activate(Window window)
    {
        var activated = (Action)typeof(Avalonia.Platform.IWindowBaseImpl)
            .GetProperty("Activated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(window.PlatformImpl)!;
        activated();
        RenderedShell.Drain();
    }

    private static Popup Popup(FlyoutBase flyout) =>
        (Popup)typeof(PopupFlyoutBase).GetProperty("Popup", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(flyout)!;
}
