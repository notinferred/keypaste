using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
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
        Assert.Equal(1.4 * size, text.TextLayout.Height / text.TextLayout.TextLines.Count, 0.15);
        window.Close();
    });

    /// <summary>An item's menu opens 4 under its button at any zoom; PopoverTests holds the same distance over it and at the screen's edges.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task An_items_menu_opens_just_under_its_button(int zoom) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-menu-gap-");
        shell.Window.Width = 1440;
        InterfaceZoom.Set(zoom);

        try
        {
            shell.OpenPane();
            shell.Settle();
            var button = shell.Named<Button>("EntryMenu");
            var menu = Assert.IsType<ButtonMenu>(button.Flyout);
            var gap = 4.0 * zoom / 100;

            menu.ShowAt(button);
            shell.Settle();
            Assert.Equal(gap, Edge(Presenter(menu), 0) - Edge(button, 1), 1.0);
            menu.Hide();
            Menus.WaitOutTheExit(menu);
        }
        finally
        {
            InterfaceZoom.Set(WindowLayout.ActualSizePercent);
        }
    });

    /// <summary>A notice alone stands 16 above the window's foot: a screen with nothing to say takes no room under it.</summary>
    [Fact]
    public Task A_notice_alone_stands_16_above_the_foot() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell();
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.CaptureWarning.Report(true);
        shell.Settle();

        var notice = shell.Named<ToastBox>("CaptureNotice");
        var foot = shell.Window.ClientSize.Height - shell.Named<StackPanel>("FootStrips").Bounds.Height;
        Assert.Equal(16, foot - notice.TranslatePoint(new Point(0, notice.Bounds.Height), shell.Window)!.Value.Y, 0.5);
    });

    [Fact]
    public Task A_pages_title_leaves_with_the_page_and_every_field_Tab_reaches_comes_whole_into_view() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-title-scrolls-");
        shell.Window.Height = shell.Window.MinHeight;
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        shell.Settle();
        var title = shell.Named<Border>("PlaceHeader");
        var scroller = shell.Named<ScrollViewer>("PageScroller");
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height, "the page fits, so nothing scrolls");
        var atRest = Edge(title, 0);

        var reached = 0;
        shell.Window.GetVisualDescendants().OfType<ListBox>().Single(box => box is { Name: "PlaceSections", IsEffectivelyVisible: true }).Focus(NavigationMethod.Tab);

        for (var press = 0; press < 60; press++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            shell.Settle();

            if (shell.Window.FocusManager!.GetFocusedElement() is not Control held || !scroller.IsVisualAncestorOf(held))
            {
                continue;
            }

            reached++;
            Assert.True(Edge(held, 0) >= Edge(scroller, 0) - 0.5 && Edge(held, 1) <= Edge(scroller, 1) + 0.5, $"{held.Name} is cut at {scroller.Offset.Y}");
        }

        Assert.True(reached > 5, $"Tab reached {reached} fields");

        scroller.Offset = new Vector(0, 40);
        shell.Settle();
        Assert.Equal(atRest - 40, Edge(title, 0), 0.5);

        // Another section starts at its own title.
        settings.Section = SettingsSectionChoice.About;
        shell.Settle();
        Assert.Equal(atRest, Edge(title, 0), 0.5);
    });

    /// <summary>A page left while scrolled opens again at its title, in the place the title first had, at any text size.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task A_page_left_scrolled_opens_again_at_its_title(int zoom) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-title-again-");
        shell.Window.Height = shell.Window.MinHeight;
        InterfaceZoom.Set(zoom);

        try
        {
            var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
            shell.Settle();
            var first = Edge(shell.Named<Border>("PlaceHeader"), 0);
            Scroll();

            shell.Show<EntriesViewModel>(DestinationKind.Entries);
            shell.Settle();
            settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
            shell.Settle();
            Assert.Equal(first, Edge(shell.Named<Border>("PlaceHeader"), 0), 0.5);

            Scroll();
            settings.Section = SettingsSectionChoice.ThisVault;
            shell.Settle();
            settings.Section = SettingsSectionChoice.General;
            shell.Settle();
            Assert.Equal(first, Edge(shell.Named<Border>("PlaceHeader"), 0), 0.5);
        }
        finally
        {
            InterfaceZoom.Set(WindowLayout.ActualSizePercent);
        }

        void Scroll()
        {
            var scroller = shell.Named<ScrollViewer>("PageScroller");
            scroller.Offset = new Vector(0, 30);
            shell.Settle();
            Assert.Equal(30, scroller.Offset.Y);
        }
    });

    [Fact]
    public Task The_logs_title_stays_over_the_page_that_scrolls_itself() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-log-title-");
        shell.Show<LogViewModel>(DestinationKind.Log);
        shell.Settle();

        var title = shell.Named<Border>("PlaceHeader");
        Assert.False(shell.Named<ContentPresenter>("FixedPageArea").IsVisualAncestorOf(title));
        Assert.True(Edge(title, 1) <= Edge(shell.Named<ContentPresenter>("FixedPageArea"), 0) + 0.5);
    });

    [Fact]
    public Task The_search_in_use_has_a_straight_line_under_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-line-");
        var search = shell.Named<SearchField>("TitleSearch");
        var box = search.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_BorderElement");
        Assert.NotEqual(default, box.CornerRadius);

        search.Focus();
        shell.Settle();
        Assert.Equal(default, box.CornerRadius);
    });

    [Fact]
    public Task Changing_the_master_password_spaces_its_three_fields_alike() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-form-gap-");
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        settings.Section = SettingsSectionChoice.ThisVault;
        shell.Settle();
        shell.Named<Button>("ChangePassword").Command!.Execute(UnlockMethod.Password);
        shell.Settle();

        var (current, chosen, again) = (shell.Named<MaskedInput>("CurrentPassword"), shell.Named<MaskedInput>("AccessNewPassword"), shell.Named<MaskedInput>("AccessConfirmPassword"));
        Assert.Equal(Edge(chosen, 0) - Edge(current, 0), Edge(again, 0) - Edge(chosen, 0), 0.5);
    });

    private static Control Presenter(ButtonMenu menu) => (Control)Menus.Presenter(menu);

    /// <summary>A control's top (0) or bottom (1) on the screen, since a menu is drawn in a window of its own.</summary>
    private static double Edge(Control control, int end) => control.PointToScreen(new Point(0, end * control.Bounds.Height)).Y;
}
