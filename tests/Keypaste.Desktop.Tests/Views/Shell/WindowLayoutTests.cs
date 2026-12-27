using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.JourneyDriver;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>The window opens as it was left and on a screen, and lays its three panes out at its breakpoints.</summary>
[Trait("Level", "UI")]
public sealed class WindowLayoutTests
{
    private static readonly Size _minimum = new(720, 520);
    private static readonly ScreenArea _main = new(new PixelRect(0, 25, 1440, 875), 1);
    private static readonly ScreenArea _left = new(new PixelRect(-1920, 0, 1920, 1040), 1);

    private static WindowLayout Saved(int x, int y, int width = 1000, int height = 680) => new(x, y, width, height, WindowMode.Normal, false);

    [Fact]
    public void A_window_on_a_screen_stays_where_it_was()
    {
        var (position, size) = WindowPlacement.Fit(Saved(100, 60), _minimum, [_main, _left]);

        Assert.Equal(new PixelPoint(100, 60), position);
        Assert.Equal(new Size(1000, 680), size);
    }

    [Fact]
    public void A_window_on_a_screen_left_of_the_main_one_stays_there()
    {
        var (position, _) = WindowPlacement.Fit(Saved(-1500, 40), _minimum, [_main, _left]);

        Assert.Equal(new PixelPoint(-1500, 40), position);
    }

    [Theory]
    [InlineData(-1500, 40)]
    [InlineData(5000, 40)]
    [InlineData(100, 5000)]
    [InlineData(100, -5000)]
    public void A_window_on_no_screen_comes_back_onto_the_main_one(int x, int y)
    {
        var (position, size) = WindowPlacement.Fit(Saved(x, y), _minimum, [_main]);

        Assert.True(_main.WorkingArea.Contains(new PixelRect(position, new PixelSize((int)size.Width, (int)size.Height))), $"{position} {size}");
    }

    [Fact]
    public void A_window_hanging_off_the_edge_is_brought_wholly_inside()
    {
        var (position, _) = WindowPlacement.Fit(Saved(900, 500), _minimum, [_main]);

        Assert.Equal(new PixelPoint(440, 220), position);
    }

    [Fact]
    public void A_window_larger_than_the_screen_fits_it_and_one_under_the_minimum_grows_to_it()
    {
        Assert.Equal(new Size(1440, 875), WindowPlacement.Fit(Saved(0, 0, 3000, 2000), _minimum, [_main]).Size);
        Assert.Equal(_minimum, WindowPlacement.Fit(Saved(0, 25, 300, 200), _minimum, [_main]).Size);
    }

    [Fact]
    public void A_scaled_screen_counts_its_own_units_against_the_window_size()
    {
        var scaled = new ScreenArea(new PixelRect(0, 0, 2000, 1200), 2);

        var (position, size) = WindowPlacement.Fit(Saved(1800, 900), _minimum, [scaled]);

        Assert.Equal(new Size(1000, 600), size);
        Assert.Equal(new PixelPoint(0, 0), position);
    }

    /// <summary>The first window at its own size where there is room, else as large as the taskbar or Dock leaves, never under the smallest size unless the screen is.</summary>
    [Theory]
    [InlineData("1024x768 with a taskbar", 0, 0, 1024, 728, 1, 0, 0, 1024, 728)]
    [InlineData("1366x768 with a taskbar", 0, 0, 1366, 728, 1, 43, 0, 1280, 728)]
    [InlineData("1280x800 with a menu bar and a Dock", 0, 25, 1280, 705, 1, 0, 25, 1280, 705)]
    [InlineData("1920x1080 at 150%", 0, 0, 1920, 1020, 1.5, 0, 0, 1280, 680)]
    [InlineData("1024x768 at 150%, which is under the smallest size", 0, 0, 1024, 728, 1.5, 0, 0, 1024 / 1.5, 728 / 1.5)]
    [InlineData("1920x1080 left of the first screen", -1920, 0, 1920, 1040, 1, -1600, 120, 1280, 800)]
    [InlineData("1024x768 left of the first screen", -1024, 0, 1024, 728, 1, -1024, 0, 1024, 728)]
    [InlineData("2560x1440, where there is room", 0, 0, 2560, 1400, 1, 640, 300, 1280, 800)]
    public Task The_first_window_is_whole_and_in_the_middle_of_its_screen(
        string screen, int left, int top, int across, int down, double scaling, int x, int y, double width, double height) => HeadlessSession.On(() =>
    {
        var area = new ScreenArea(new PixelRect(left, top, across, down), scaling);

        var placed = WindowPlacement.Centre(new Size(1280, 800), WindowPlacement.Minimum(1, area), area);

        Assert.True((new PixelPoint(x, y), new Size(width, height)) == placed, $"on {screen} it opens at {placed.Position}, {placed.Size}");
    });

    [Fact]
    public void A_frame_the_system_draws_takes_its_room_from_the_screen()
    {
        var area = new ScreenArea(new PixelRect(-1920, 25, 1920, 1000), 1.5).Within(new Size(2, 30.5));

        Assert.Equal(new PixelRect(-1920, 25, 1917, 954), area.WorkingArea);
    }

    /// <summary>A window 800 high on a 900 px screen with a panel moves 3 px up for its title bar at the size it has, and must not count as there before it moved.</summary>
    [Theory]
    [InlineData(80, 66, 1280, 800, false)]
    [InlineData(80, 63, 1280, 831, false)]
    [InlineData(80, 63, 1280, 800, true)]
    [InlineData(81, 62, 1279.5, 800.5, true)]
    public void A_window_has_made_room_once_both_its_place_and_its_size_are_the_ones_asked(int x, int y, double width, double height, bool stands) =>
        Assert.Equal(stands, WindowPlacement.Stands((new PixelPoint(80, 63), new Size(1280, 800)), new PixelPoint(x, y), new Size(width, height)));

    [Fact]
    public Task A_first_window_larger_than_its_screen_opens_at_the_screens_size() => HeadlessSession.On(() =>
    {
        var window = new MainWindow { Width = 4000, Height = 3000 };
        var area = window.Screens!.Primary!.WorkingArea;

        window.PlaceFirst();
        window.Show();
        WindowInput.Drain();

        Assert.Equal((area.Position, new Size(area.Width, area.Height)), (window.Position, window.ClientSize));
        window.Close();
    });

    /// <summary>Linux draws its title bar around the window, and says how high only once the window shows.</summary>
    [Fact]
    public Task A_frame_drawn_around_a_window_that_fills_the_screen_is_brought_onto_it() => HeadlessSession.On(() =>
    {
        var window = new MainWindow { Width = 4000, Height = 3000 };
        var area = window.Screens!.Primary!.WorkingArea;
        window.PlaceFirst();
        window.Show();
        WindowInput.Drain();

        window.HoldFrame(new Size(2, 30));
        WindowInput.Drain();

        Assert.Equal((area.Position, new Size(area.Width - 2, area.Height - 30)), (window.Position, window.ClientSize));
        window.Close();
    });

    [Fact]
    public Task A_frame_leaves_a_window_with_room_for_it_where_it_is() => HeadlessSession.On(() =>
    {
        var window = new MainWindow { Width = 800, Height = 600 };
        window.PlaceFirst();
        window.Show();
        WindowInput.Drain();
        var before = window.Layout(false);

        var moves = 0;
        window.PositionChanged += (_, _) => moves++;

        window.HoldFrame(new Size(2, 30));
        WindowInput.Drain();

        Assert.Equal(before, window.Layout(false));
        Assert.Equal(0, moves);
        window.Close();
    });

    /// <summary>Linux takes its title bar away in full screen, so the frame is first known as the window leaves it, still as large as the screen.</summary>
    [Fact]
    public Task A_frame_first_known_on_leaving_full_screen_keeps_the_windows_own_size() => HeadlessSession.On(() =>
    {
        var window = new MainWindow();
        var area = window.Screens!.Primary!.WorkingArea;
        var saved = new WindowLayout(area.X + 40, area.Y + 30, 800, 600, WindowMode.FullScreen, false);
        window.Restore(saved);
        window.Show();
        WindowInput.Drain();
        window.Width = area.Width;
        window.Height = area.Height;
        WindowInput.Drain();

        window.WindowState = WindowState.Normal;
        window.HoldFrame(new Size(2, 30));

        Assert.NotEqual(area.Width - 2, window.Width);
        window.Close();
    });

    [Fact]
    public Task Saved_bounds_are_restored_and_read_back_as_they_were() => HeadlessSession.On(() =>
    {
        var window = new MainWindow();
        var area = window.Screens!.Primary!.WorkingArea;
        var saved = new WindowLayout(area.X + 40, area.Y + 30, 800, 600, WindowMode.Normal, false);

        window.Restore(saved);
        window.Show();
        WindowInput.Drain();

        Assert.Equal(new PixelPoint(area.X + 40, area.Y + 30), window.Position);
        Assert.Equal(new Size(800, 600), window.ClientSize);
        Assert.Equal(saved, window.Layout(false));
        window.Close();
    });

    // A move posts its minimum and bounds to run after the platform settles, which a quit can come before (seen on Windows).
    [Fact]
    public Task A_move_whose_posted_work_runs_after_the_window_closed_does_nothing() => HeadlessSession.On(() =>
    {
        var window = new MainWindow();
        window.Show();
        WindowInput.Drain();

        window.Position = new PixelPoint(window.Position.X + 20, window.Position.Y + 10);
        window.Close();
        WindowInput.Drain();

        Assert.False(window.IsVisible);
    });

    [Fact]
    public Task Bounds_off_the_screen_come_back_onto_it_and_a_maximized_window_opens_maximized() => HeadlessSession.On(() =>
    {
        var window = new MainWindow();
        var area = window.Screens!.Primary!.WorkingArea;

        window.Restore(new WindowLayout(area.Right + 4000, area.Bottom + 4000, 800, 600, WindowMode.Maximized, false));
        window.Show();
        WindowInput.Drain();

        Assert.Equal(WindowState.Maximized, window.WindowState);
        var kept = window.Layout(false)!;
        Assert.Equal(WindowMode.Maximized, kept.Mode);
        Assert.True(area.Contains(new PixelPoint(kept.X, kept.Y)), $"kept at {kept.X},{kept.Y}, outside {area}");
        Assert.Equal((800, 600), (kept.Width, kept.Height));
        window.Close();
    });

    /// <summary>Windows gives a window it shows maximized the keyboard, so one opened at login fills the screen only once it is used, and a quit before that keeps how it was left.</summary>
    [Theory]
    [InlineData(WindowMode.Maximized, WindowState.Maximized)]
    [InlineData(WindowMode.FullScreen, WindowState.FullScreen)]
    public Task A_window_shown_without_the_keyboard_fills_the_screen_once_it_is_used(WindowMode left, WindowState state) => HeadlessSession.On(() =>
    {
        var window = new MainWindow { ShowActivated = false };
        var area = window.Screens!.Primary!.WorkingArea;
        window.Restore(new WindowLayout(area.X + 40, area.Y + 40, 900, 640, left, false), fillsOnceActive: true);

        window.Show();
        WindowInput.Drain();
        Assert.Equal(WindowState.Normal, window.WindowState);
        Assert.False(window.IsActive);
        Assert.Equal(left, window.Layout(false)!.Mode);

        window.Activate();
        WindowInput.Drain();
        Assert.Equal(state, window.WindowState);
        Assert.Equal(left, window.Layout(false)!.Mode);
        window.Close();
    });

    [Fact]
    public Task Neither_a_maximize_nor_a_minimize_replaces_the_bounds_kept_under_it() => HeadlessSession.On(() =>
    {
        var window = new MainWindow { Width = 800, Height = 600 };
        window.Show();
        WindowInput.Drain();
        var before = window.Layout(false)!;

        window.WindowState = WindowState.Maximized;
        WindowInput.Drain();
        window.Position = new PixelPoint(before.X + 300, before.Y + 300);
        WindowInput.Drain();
        Assert.Equal(before with { Mode = WindowMode.Maximized }, window.Layout(false));

        window.WindowState = WindowState.Minimized;
        WindowInput.Drain();
        Assert.Equal(before with { Mode = WindowMode.Maximized }, window.Layout(false));
        window.Close();
    });

    [Fact]
    public Task A_window_that_never_showed_keeps_nothing() => HeadlessSession.On(() =>
    {
        var window = new MainWindow();

        Assert.Null(window.Layout(false));
    });

    [Fact]
    public Task The_window_can_go_down_to_720_wide() => HeadlessSession.On(() =>
    {
        var window = new MainWindow();

        Assert.Equal(720, window.MinWidth);
        Assert.Equal(520, window.MinHeight);
    });

    [Theory]
    [InlineData(1280, 244, 320)]
    [InlineData(1190, 226, 276)]
    [InlineData(1100, 208, 232)]
    public Task The_labelled_sidebar_and_list_leave_the_item_its_room(int width, double sidebarWidth, double listWidth) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-window-panes-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows[0];
        shell.Window.Width = width;
        DrawnFrame.AssertDrawn(shell.Window);

        var sidebar = shell.Named<Border>("Sidebar");
        var list = shell.Named<Border>("ListColumn");
        Assert.True(sidebar.IsEffectivelyVisible);
        Assert.False(shell.Named<Border>("Rail").IsEffectivelyVisible);
        Assert.Equal(sidebarWidth, sidebar.Bounds.Width);
        Assert.Equal(listWidth, list.Bounds.Width);
        Assert.Equal(sidebarWidth, list.TranslatePoint(default, shell.Window)!.Value.X);
        var item = width - sidebarWidth - listWidth;
        Assert.True(item >= WindowChrome.ItemPaneLeast, $"the item pane is {item} wide at {width}");
        Assert.True(shell.Named<ContentControl>("EntryPane").IsEffectivelyVisible);
    });

    [Fact]
    public Task Under_1100_the_sidebar_folds_to_the_56_px_rail_and_a_wider_window_brings_it_back() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-window-narrow-");
        var sidebar = shell.Named<Border>("Sidebar");
        var rail = shell.Named<Border>("Rail");
        shell.Window.Width = 1100;
        DrawnFrame.AssertDrawn(shell.Window);
        Assert.True(sidebar.IsEffectivelyVisible);
        Assert.False(rail.IsEffectivelyVisible);
        Assert.False(shell.Shell.IsNarrow);

        shell.Window.Width = 1099;
        DrawnFrame.AssertDrawn(shell.Window);
        Assert.False(sidebar.IsEffectivelyVisible);
        Assert.True(rail.IsEffectivelyVisible);
        Assert.Equal(WindowChrome.RailWidth, rail.Bounds.Width);
        Assert.True(shell.Shell.IsNarrow);
        Assert.Equal(WindowChrome.RailWidth, shell.Named<Border>("ListColumn").TranslatePoint(default, shell.Window)!.Value.X);

        // The rail keeps the places as icons, the counts hidden.
        var railNav = shell.Named<ListBox>("RailNav");
        Assert.DoesNotContain(railNav.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible);
        var foot = shell.Named<ListBox>("RailFoot").GetVisualDescendants().OfType<ListBoxItem>().Select(row => Avalonia.Automation.AutomationProperties.GetName(row)).ToList();
        Assert.Equal(3, foot.Count);
        Assert.All(foot.Zip(["Security", "Agents", "Settings"]), pair => Assert.StartsWith(pair.Second, pair.First, StringComparison.Ordinal));

        foreach (var (width, sidebarWidth) in new[] { (1100, 208), (1200, 228) })
        {
            shell.Window.Width = width;
            DrawnFrame.AssertDrawn(shell.Window);
            Assert.True(sidebar.IsEffectivelyVisible);
            Assert.False(rail.IsEffectivelyVisible);
            Assert.False(shell.Shell.IsNarrow);
            Assert.Equal(sidebarWidth, sidebar.Bounds.Width);
        }
    });

    [Fact]
    public Task Under_860_an_open_item_takes_the_lists_place_with_a_back_arrow() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-window-stacked-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var list = shell.Named<Border>("ListColumn");

        shell.Window.Width = WindowChrome.StackBelow;
        DrawnFrame.AssertDrawn(shell.Window);
        entries.Selected = entries.Rows[0];
        DrawnFrame.AssertDrawn(shell.Window);
        Assert.True(list.IsEffectivelyVisible, "at 860 the list and the item stand side by side");
        Assert.True(shell.Named<ContentControl>("EntryPane").IsEffectivelyVisible);

        shell.Window.Width = WindowChrome.StackBelow - 1;
        DrawnFrame.AssertDrawn(shell.Window);
        Assert.False(list.IsEffectivelyVisible);
        Assert.True(shell.Named<ContentControl>("EntryPane").IsEffectivelyVisible);
        var back = shell.Named<Button>("BackToList");
        Assert.True(back.IsEffectivelyVisible);

        shell.Tap(back);
        DrawnFrame.AssertDrawn(shell.Window);
        Assert.True(list.IsEffectivelyVisible);
    });

    [Fact]
    public Task Hide_sidebar_folds_it_to_the_rail_at_any_width_and_the_menu_says_the_way_back() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-window-hide-");
        shell.Window.Width = 1280;
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        DrawnFrame.AssertDrawn(shell.Window);
        var rows = shell.Named<ListBox>("Rows");
        var before = shell.Named<ContentControl>("EntryPane").Bounds.Width;
        var commands = shell.Commands;
        var hide = commands.All.Single(command => command.Header == "Hide sidebar");
        var drawn = AppMenu.Bar(commands.Menus).Items.OfType<NativeMenuItem>().Single(item => item.Header == "View").Menu!
            .Items.OfType<NativeMenuItem>().Single(item => item.Header == "Hide sidebar");

        hide.Run();
        DrawnFrame.AssertDrawn(shell.Window);

        Assert.False(shell.Named<Border>("Sidebar").IsEffectivelyVisible);
        Assert.True(shell.Named<Border>("Rail").IsEffectivelyVisible);
        Assert.True(shell.Named<ContentControl>("EntryPane").Bounds.Width > before);
        Assert.True(rows.IsEffectivelyVisible, "a wide window keeps the list beside the item with the sidebar hidden");
        Assert.Equal("Show sidebar", drawn.Header);

        hide.Run();
        DrawnFrame.AssertDrawn(shell.Window);

        Assert.True(shell.Named<Border>("Sidebar").IsEffectivelyVisible);
        Assert.Equal("Hide sidebar", drawn.Header);
    });

    /// <summary>The keyboard on the sidebar's chosen place moves to the same place on the rail as the window narrows, rather than to nothing.</summary>
    [Fact]
    public Task Focus_inside_a_sidebar_that_folds_moves_to_the_rails_place_and_focus_elsewhere_stays() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-window-focus-");
        shell.Window.Width = 1280;
        DrawnFrame.AssertDrawn(shell.Window);
        shell.Named<ListBox>("Nav").ContainerFromItem(shell.Shell.SelectedSidebarRow!)!.Focus();
        WindowInput.Drain();

        shell.Window.Width = 840;
        DrawnFrame.AssertDrawn(shell.Window);
        WindowInput.Drain();

        var rail = shell.Named<ListBox>("RailNav");
        Assert.True(rail.ContainerFromItem(shell.Shell.SelectedSidebarRow!)!.IsFocused, "the keyboard left the folded sidebar for nothing");

        // Focus outside the sidebar stays where it is.
        var search = shell.Named<TextBox>("TitleSearch");
        search.Focus();
        WindowInput.Drain();
        shell.Window.Width = 1280;
        DrawnFrame.AssertDrawn(shell.Window);
        WindowInput.Drain();
        Assert.True(search.IsFocused);
    });

    [Fact]
    public Task A_lock_keeps_the_layout_and_the_next_unlock_opens_with_it() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var vault = Path.Combine(fixture.Home, "layout.kdbx");

        using (var created = ClaimedVault.Create(vault, TempVault.Password))
        {
            created.AddEntry(new VaultEntry { GroupPath = "Work", Title = "github", Username = "me", Password = "layout-secret" });
            created.Save();
        }

        var settingsHome = Path.Combine(fixture.Home, "layout-home");
        Directory.CreateDirectory(settingsHome);
        var settingsPath = KeypasteHome.SettingsPath(settingsHome);
        File.WriteAllText(settingsPath, "[[settings]]\nidle_timeout_seconds = 137\n");
        var preferences = new DesktopPreferences(settingsHome);

        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        Attach(lifetime);
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences };
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

        var main = lifetime.MainWindow!;
        main.Width = 1100;
        main.Height = 800;
        main.Show();
        var root = main.FindControl<ContentControl>("Root")!;

        var shell = await Unlock(main, root, vault);
        shell.ToggleSidebar();
        DrawnFrame.AssertDrawn(main);

        app.Menus!.All.Single(command => command.Header == "Lock").Run();
        await Until(() => root.Content is UnlockView);

        // The file holds the layout and the hand edit, and it reads whole for the CLI's reader.
        Assert.True(AppSettings.TryLoad(settingsPath, out var kept));
        Assert.Equal(137, kept.IdleTimeoutSeconds);
        Assert.Equal((1100, 800), (kept.Window!.Width, kept.Window.Height));
        Assert.True(kept.Window.SidebarHidden);

        // A lock with nothing changed writes nothing.
        var written = File.ReadAllBytes(settingsPath);
        var stamp = File.GetLastWriteTimeUtc(settingsPath);
        var reopened = await Unlock(main, root, vault);
        Assert.True(reopened.SidebarHidden);
        Assert.DoesNotContain(main.GetVisualDescendants().OfType<Border>(), border => border.Name == "Sidebar" && border.IsEffectivelyVisible);

        app.Menus!.All.Single(command => command.Header == "Lock").Run();
        await Until(() => root.Content is UnlockView);
        Assert.Equal(written, File.ReadAllBytes(settingsPath));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(settingsPath));

        main.Close();
    });

    [Fact]
    public Task The_zoom_is_written_as_it_changes_and_comes_back_clamped_at_the_next_launch() => HeadlessSession.On(() =>
    {
        var home = Directory.CreateTempSubdirectory("keypaste-zoom-launch-").FullName;
        var settingsPath = KeypasteHome.SettingsPath(home);

        // Closing into the tray, as Moving_the_window_is_kept_on_closing_it does: a real close ends the shared headless session where the tray is off, Linux's default, and every later test then waits on it forever.
        File.WriteAllText(settingsPath, "[[settings]]\nstay_in_tray = 1\n");
        var untouched = File.ReadAllBytes(settingsPath);

        try
        {
            using (var lifetime = new ClassicDesktopStyleApplicationLifetime())
            {
                Attach(lifetime);
                using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(home) };
                app.Launch(lifetime);
                lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
                var main = lifetime.MainWindow!;
                main.Show();
                WindowInput.Drain();
                Assert.Equal(untouched, File.ReadAllBytes(settingsPath));

                app.Menus!.All.Single(command => command.Header == "Zoom in").Run();
                WindowInput.Drain();
                Assert.Equal(125, AppSettings.Load(settingsPath).Window!.ZoomPercent);
                main.Close();
            }

            File.WriteAllText(settingsPath, File.ReadAllText(settingsPath).Replace("125%", "9000%", StringComparison.Ordinal));

            using (var lifetime = new ClassicDesktopStyleApplicationLifetime())
            {
                Attach(lifetime);
                using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(home) };
                app.Launch(lifetime);
                lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
                var main = lifetime.MainWindow!;

                Assert.Equal(200, InterfaceZoom.Percent);
                Assert.Equal(1440, main.MinWidth);
                main.Close();
            }
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    });

    [Fact]
    public Task A_lock_keeps_each_tables_order_and_widths_and_the_next_unlock_opens_with_them() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var vault = Path.Combine(fixture.Home, "tables.kdbx");

        using (var created = ClaimedVault.Create(vault, TempVault.Password))
        {
            created.AddEntry(new VaultEntry { Title = "zeta", Password = "tables-secret" });
            created.AddEntry(new VaultEntry { Title = "alpha", Password = "tables-secret" });
            created.AddEntry(new VaultEntry { Title = "binned", Password = "tables-secret" });
            created.RemoveEntry(new EntryName(string.Empty, "binned"));
            created.Save();
        }

        var settingsHome = Path.Combine(fixture.Home, "tables-home");
        Directory.CreateDirectory(settingsHome);
        var settingsPath = KeypasteHome.SettingsPath(settingsHome);
        File.WriteAllText(settingsPath, "[[settings]]\nstay_in_tray = 1\n");

        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        Attach(lifetime);
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(settingsHome) };
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

        var main = lifetime.MainWindow!;
        main.Width = 1100;
        main.Height = 800;
        main.Show();
        var root = main.FindControl<ContentControl>("Root")!;

        var shell = await Unlock(main, root, vault);
        shell.Tables.Items.Press(TableStates.Kind);

        app.Menus!.All.Single(command => command.Header == "Lock").Run();
        await Until(() => root.Content is UnlockView);

        Assert.True(AppSettings.TryLoad(settingsPath, out var kept));
        Assert.Equal("items:kind:asc", kept.Window!.TableSorts);

        var reopened = await Unlock(main, root, vault);
        Assert.NotSame(shell, reopened);
        Assert.Equal(new TableOrder(TableStates.Kind, false), reopened.Tables.Items.Order);

        app.Menus!.All.Single(command => command.Header == "Lock").Run();
        await Until(() => root.Content is UnlockView);
        main.Close();
    });

    [Fact]
    public Task A_window_nobody_touched_writes_nothing_on_closing() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var settingsHome = Path.Combine(fixture.Home, "untouched-home");
        Directory.CreateDirectory(settingsHome);
        var settingsPath = KeypasteHome.SettingsPath(settingsHome);
        var written = "[[settings]]\nidle_timeout_seconds = 137\nstay_in_tray = 1\n"u8.ToArray();
        File.WriteAllBytes(settingsPath, written);

        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        Attach(lifetime);
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(settingsHome) };
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

        var main = lifetime.MainWindow!;
        Assert.Equal(WindowStartupLocation.Manual, main.WindowStartupLocation);
        main.Show();
        WindowInput.Drain();
        main.Close();
        WindowInput.Drain();

        Assert.Equal(written, File.ReadAllBytes(settingsPath));
    });

    [Fact]
    public Task Making_room_for_the_systems_title_bar_is_nothing_a_person_did() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var settingsHome = Path.Combine(fixture.Home, "room-home");
        Directory.CreateDirectory(settingsHome);
        var settingsPath = KeypasteHome.SettingsPath(settingsHome);
        var written = "[[settings]]\nidle_timeout_seconds = 137\nstay_in_tray = 1\n"u8.ToArray();
        File.WriteAllBytes(settingsPath, written);

        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        Attach(lifetime);
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(settingsHome) };
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

        var main = Assert.IsType<MainWindow>(lifetime.MainWindow);
        main.Show();
        WindowInput.Drain();
        var before = main.ClientSize;
        main.HoldFrame(new Size(0, main.Screens!.Primary!.WorkingArea.Height - 700));
        WindowInput.Drain();
        Assert.Equal(before.WithHeight(700), main.ClientSize);
        main.Close();
        WindowInput.Drain();

        Assert.Equal(written, File.ReadAllBytes(settingsPath));
    });

    [Fact]
    public Task Moving_the_window_is_kept_on_closing_it() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        var settingsHome = Path.Combine(fixture.Home, "moved-home");
        Directory.CreateDirectory(settingsHome);
        var settingsPath = KeypasteHome.SettingsPath(settingsHome);
        File.WriteAllText(settingsPath, "[[settings]]\nstay_in_tray = 1\n");

        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        Attach(lifetime);
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(settingsHome) };
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

        var main = lifetime.MainWindow!;
        main.Show();
        WindowInput.Drain();
        main.Width = 900;
        WindowInput.Drain();
        main.Close();
        WindowInput.Drain();

        Assert.Equal(900, AppSettings.Load(settingsPath).Window!.Width);
        Assert.True(AppSettings.Load(settingsPath).StayInTray);
    });

    [Fact]
    public Task A_lock_leaves_alone_a_file_it_cannot_read() => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        var vault = Path.Combine(fixture.Home, "unreadable.kdbx");

        using (var created = ClaimedVault.Create(vault, TempVault.Password))
        {
            created.Save();
        }

        var settingsHome = Path.Combine(fixture.Home, "unreadable-home");
        Directory.CreateDirectory(settingsHome);
        var settingsPath = KeypasteHome.SettingsPath(settingsHome);
        var handEdit = "[[settings]]\nnot a pair\n"u8.ToArray();
        File.WriteAllBytes(settingsPath, handEdit);

        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        Attach(lifetime);
        using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(settingsHome) };
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

        var main = lifetime.MainWindow!;
        main.Show();
        var root = main.FindControl<ContentControl>("Root")!;

        _ = await Unlock(main, root, vault);
        main.Width = 1100;
        DrawnFrame.AssertDrawn(main);
        app.Menus!.All.Single(command => command.Header == "Lock").Run();
        await Until(() => root.Content is UnlockView);

        Assert.Equal(handEdit, File.ReadAllBytes(settingsPath));
        main.Close();
    });

    [Fact]
    public void Keeping_the_window_takes_nothing_else_from_the_running_copy()
    {
        using var home = new TempHome();
        var path = KeypasteHome.SettingsPath(home.Path);
        AppSettings.Save(path, AppSettings.Default with { IdleTimeoutSeconds = 600 });
        var preferences = new DesktopPreferences(home.Path);

        // A hand edit while the app runs takes effect at the next launch, so nothing may write the running copy's value over it.
        AppSettings.Save(path, AppSettings.Default with { IdleTimeoutSeconds = 900 });
        preferences.KeepWindow(Saved(1, 2));

        var read = AppSettings.Load(path);
        Assert.Equal(900, read.IdleTimeoutSeconds);
        Assert.Equal(Saved(1, 2), read.Window);
        Assert.Equal(600, preferences.Current.IdleTimeoutSeconds);

        // A choice in Settings keeps it too.
        Assert.Null(preferences.Update(settings => settings with { LockOnSleep = false }));
        Assert.Equal(Saved(1, 2), AppSettings.Load(path).Window);
        Assert.Equal(Saved(1, 2), preferences.Current.Window);
    }

    private static async Task<ShellViewModel> Unlock(Window main, ContentControl root, string vault)
    {
        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);
        Assert.True(unlock.Offer(vault, null));
        WindowInput.Drain();
        WindowInput.Click(main, Named<MaskedInput>(main, "Password"));
        WindowInput.Type(main, TempVault.Password);
        Key(main, PhysicalKey.Enter, RawInputModifiers.None);
        await Until(() => root.Content is ShellView);
        var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);
        DrawnFrame.AssertDrawn(main);
        return shell;
    }
}
