using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// A menu or popover closes at a click anywhere outside it, as every Mac and Windows app's does; New item's menu once its 100 ms fade ends.
/// The search lets go of the keyboard at a click outside it and what it opened, its dropdown closing, even on ground that takes no focus.
/// </summary>
[Trait("Level", "UI")]
public sealed class LightDismissTests
{
    /// <summary>
    /// A combo box's list closes once the keyboard moves to another control in its window, as a form's own focus can move it, so the keyboard
    /// is never left behind a list still open over it; the keyboard in the box or among its items keeps it open.
    /// </summary>
    [Fact]
    public Task A_combo_boxs_list_closes_when_the_keyboard_moves_elsewhere_in_its_window() => HeadlessSession.On(() =>
    {
        var box = new ComboBox { ItemsSource = new[] { "first", "second" }, SelectedIndex = 0 };
        var other = new Button { Content = "other" };
        var window = new Window { Width = 400, Height = 300, Content = new StackPanel { Children = { box, other } } };
        window.Show();
        WindowInput.Drain();

        box.Focus(Avalonia.Input.NavigationMethod.Tab);
        box.IsDropDownOpen = true;
        WindowInput.Drain();
        (box.ContainerFromIndex(1) as Control)?.Focus(Avalonia.Input.NavigationMethod.Directional);
        WindowInput.Drain();
        Assert.True(box.IsDropDownOpen, "the list closed while the keyboard was among its items");
        box.Focus(Avalonia.Input.NavigationMethod.Tab);
        WindowInput.Drain();
        Assert.True(box.IsDropDownOpen, "the list closed while the keyboard was in its box");

        other.Focus(Avalonia.Input.NavigationMethod.Tab);
        WindowInput.Drain();
        Assert.False(box.IsDropDownOpen, "the list stayed open over a window whose keyboard had moved on");
        window.Close();
    });

    [Fact]
    public Task A_button_menu_closes_at_a_click_elsewhere_in_the_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-menu-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("NewButton");

        shell.Tap(shell.Named<TextBox>("TitleSearch"));

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task A_button_menu_closes_at_a_click_on_the_title_bar() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-title-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("NewButton");

        shell.Tap(shell.Named<Border>("TitleBar"));

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task A_button_menu_closes_when_the_window_stops_being_in_front() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-deactivate-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("NewButton");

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
        var (menu, _) = shell.OpenMenu("NewButton");

        Activate(shell.Window);

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    // A popover: a pasted variable's type, in Projects.
    private static async Task<Button> PastedTypeAsync(RenderedShell shell)
    {
        var project = shell.OpenProject();
        shell.Clipboard.Plant("API_TOKEN=sample\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        shell.Settle();
        var row = Assert.Single(project.Paste.Rows);
        return shell.Window.GetVisualDescendants().OfType<Button>().Single(button => ReferenceEquals(button.DataContext, row) && button.Classes.Contains("type-chip"));
    }

    [Fact]
    public Task A_popover_closes_when_its_window_comes_back_in_front() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-popover-activate-");
        var type = await PastedTypeAsync(shell);
        type.Flyout!.ShowAt(type);
        RenderedShell.Drain();

        Activate(shell.Window);

        Assert.False(Popup(type.Flyout).IsOpen);
    });

    [Fact]
    public Task Every_menu_closes_as_keypaste_goes_to_the_background() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-background-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var (menu, _) = shell.OpenMenu("NewButton");

        Keypaste.Desktop.Controls.LightDismiss.CloseAll();
        RenderedShell.Drain();

        Menus.WaitOutTheExit(menu);
        Assert.False(menu.IsOpen);
    });

    [Fact]
    public Task A_popover_closes_at_a_click_elsewhere_in_the_window() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-popover-");
        var type = await PastedTypeAsync(shell);
        type.Flyout!.ShowAt(type);
        RenderedShell.Drain();
        var popup = Popup(type.Flyout);
        Assert.True(popup.IsOpen);

        shell.Tap(shell.Named<Border>("Sidebar").IsEffectivelyVisible ? shell.Named<Border>("Sidebar") : shell.Named<ListBox>("RailNav"));

        Assert.False(popup.IsOpen);
    });

    [Fact]
    public Task A_menu_in_a_dialog_closes_at_a_click_elsewhere_in_the_dialog() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-dialog-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddOfKindCommand.Press(Keypaste.Desktop.ViewModels.Items.ItemTemplate.Login);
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
            var (menu, _) = shell.OpenMenu("NewButton");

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

    // A press on ground that takes no focus left the keyboard in the search, its dropdown open, until the window learned to take it back.
    [Theory]
    [InlineData("the list's ground")]
    [InlineData("the item pane's ground")]
    [InlineData("the title bar")]
    public Task A_click_on_ground_outside_the_search_closes_its_dropdown_and_takes_the_keyboard_from_its_field(string where) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-search-", vault => vault.AddEntry(new Keypaste.Core.VaultEntry { Title = "github", Username = "maya", Password = "p" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows[0];
        RenderedShell.Drain();
        var field = shell.Named<TextBox>(ShellView.SearchName);
        // A recent search gives the dropdown a row: with nothing to list it doesn't open.
        shell.Shell.SearchBar.Run("github");
        shell.Shell.SearchBar.Clear();
        shell.Shell.FocusSearch();
        RenderedShell.Drain();
        Assert.True(field.IsFocused && shell.Shell.SearchBar.IsDropdownOpen, "the search never held the keyboard with its dropdown open");

        var point = where switch
        {
            "the list's ground" => Inside(shell, shell.Named<ListBox>("Rows"), fromBottom: true),
            "the item pane's ground" => Inside(shell, shell.Named<ContentControl>("EntryPane"), fromBottom: true),
            _ => Inside(shell, shell.Named<Border>("TitleBar"), fromBottom: false),
        };

        ClickAt(shell, point);

        Assert.False(field.IsFocused, $"a click on {where} left the keyboard in the search");
        Assert.False(shell.Shell.SearchBar.IsDropdownOpen, $"a click on {where} left the search's dropdown open");
    });

    [Fact]
    public Task A_click_on_the_search_its_dropdown_or_its_filter_panel_keeps_what_is_open() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-light-dismiss-search-inside-");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        var field = shell.Named<TextBox>(ShellView.SearchName);
        // A recent search gives the dropdown a row: with nothing to list it doesn't open.
        bar.Run("github");
        bar.Clear();
        shell.Shell.FocusSearch();
        RenderedShell.Drain();

        shell.Tap(field);
        Assert.True(field.IsFocused && bar.IsDropdownOpen, "a click on the field closed its dropdown");

        // On the dropdown's own ground, its padding, rather than on a row, which runs what it holds.
        var dropdown = shell.Named<Border>("Dropdown");
        ClickAt(shell, dropdown.TranslatePoint(new Point(dropdown.Bounds.Width / 2, 3), shell.Window)!.Value);
        Assert.True(field.IsFocused && bar.IsDropdownOpen, "a click inside the dropdown closed it");

        shell.Tap(shell.Named<Button>("FilterButton"));
        Assert.True(bar.IsFilterOpen, "the filter button opened no panel");
        shell.Tap(shell.Named<Border>("FilterPanel").GetVisualDescendants().OfType<TextBlock>().First(label => label.Classes.Contains("label")));
        Assert.True(bar.IsFilterOpen && shell.Named<Popup>("FilterPopup").IsOpen, "a click inside the filter form closed it");

        ClickAt(shell, Inside(shell, shell.Named<ListBox>("Rows"), fromBottom: true));
        Assert.False(shell.Named<Popup>("FilterPopup").IsOpen, "a click outside the filter form left it open");
        Assert.False(bar.IsFilterOpen);
    });

    // A control's ground, where no row, button or text sits: halfway across and 8 up from its foot, or for a bar 40 in from its start, halfway down.
    private static Point Inside(RenderedShell shell, Visual control, bool fromBottom)
    {
        shell.Frame();
        var drawn = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(shell.Window)!.Value);
        return fromBottom ? new Point(drawn.Center.X, drawn.Bottom - 8) : new Point(drawn.X + 40, drawn.Center.Y);
    }

    private static void ClickAt(RenderedShell shell, Point point)
    {
        shell.Frame();
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(shell.Window, point, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(shell.Window, point, Avalonia.Input.MouseButton.Left);
        RenderedShell.Drain();
    }

    // The middle of the window's right edge, which no menu opened from the sidebar covers at any size.
    private static void ClickFarRight(RenderedShell shell)
    {
        var point = new Point(shell.Window.ClientSize.Width - 24, shell.Window.ClientSize.Height / 2);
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
