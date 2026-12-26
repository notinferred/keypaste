using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Online;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>The vault in view as a tile at the top of the icon rail, which opens the sidebar heading's menu.</summary>
[Trait("Level", "UI")]
public sealed class RailVaultTests
{
    private const string _heading = "VaultHeading";
    private const string _tile = "RailVault";

    [Theory]
    [InlineData("Personal", "P")]
    [InlineData("github", "g")]
    [InlineData("  Work", "W")]
    [InlineData("\u200B\u200FWork", "W")]
    [InlineData("\u00C9cole", "\u00C9")]
    [InlineData("E\u0301cole", "E\u0301")]
    [InlineData("2026 taxes", "2")]
    [InlineData("\u05E2\u05D1\u05D5\u05D3\u05D4", "\u05E2")]
    [InlineData("\u0639\u0645\u0644", "\u0639")]
    [InlineData("\u4ED5\u4E8B", "\u4ED5")]
    [InlineData("\U0001F3E0 Home", "\U0001F3E0")]
    [InlineData("\U0001F468\u200D\U0001F469\u200D\U0001F467 Family", "\U0001F468\u200D\U0001F469\u200D\U0001F467")]
    [InlineData("\U0001F1EA\U0001F1F8 Spain", "\U0001F1EA\U0001F1F8")]
    [InlineData("\U0001F44D\U0001F3FD", "\U0001F44D\U0001F3FD")]
    [InlineData("", "")]
    [InlineData(" \u200B\u3164\u2800", "")]
    public void The_tile_draws_the_names_first_whole_character(string name, string initial) => Assert.Equal(initial, VaultRow.InitialOf(name));

    [Fact]
    public Task The_rails_tile_names_the_vault_as_the_heading_does() => HeadlessSession.On(() =>
    {
        using var shell = Narrow();
        var tile = shell.Named<Button>(_tile);
        var peer = ControlAutomationPeer.CreatePeerForElement(tile);

        Assert.True(tile.IsEffectivelyVisible);
        Assert.False(shell.Named<Button>(_heading).IsEffectivelyVisible);
        Assert.Equal(Strings.VaultMenu, peer.GetName());
        Assert.Equal("vault", peer.GetHelpText());
        Assert.Equal("vault", ToolTip.GetTip(tile));
        Assert.Equal("v", shell.Named<TextBlock>("VaultInitial").Text);

        // On every screen, over the places, which stay clear of it.
        foreach (var place in new[] { DestinationKind.Entries, DestinationKind.Trash, DestinationKind.EnvSets, DestinationKind.Recommendations, DestinationKind.AgentActivity, DestinationKind.Settings })
        {
            shell.Shell.Current = Destinations.Of(place);
            shell.Settle();
            Assert.True(tile.IsEffectivelyVisible, $"{place} has no vault tile");
            Assert.True(BoundsOf(shell, tile).Bottom < BoundsOf(shell, shell.Named<ListBox>("RailNav")).Top);
        }
    });

    [Fact]
    public Task A_name_that_draws_nothing_shows_the_vault_icon() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rail-blank-", fileName: "\u3164.kdbx");
        Fold(shell);
        var tile = shell.Named<Button>(_tile);

        Assert.False(shell.Named<TextBlock>("VaultInitial").IsEffectivelyVisible);
        Assert.Equal("vault", tile.GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.IsEffectivelyVisible).Icon);
    });

    [Fact]
    public Task The_tile_opens_the_headings_own_menu_beside_it_and_switches_vaults() => HeadlessSession.On(() =>
    {
        using var shell = Narrow();
        var tile = shell.Named<Button>(_tile);
        Assert.Same(shell.Named<Button>(_heading).Flyout, tile.Flyout);

        var (menu, _) = shell.OpenMenu(_tile);
        CheckBeside(menu, tile);
        var vaults = menu.Items.OfType<MenuItem>().Where(item => item.Name == "VaultChoice").ToList();
        Assert.Equal(["vault", "acme"], vaults.Select(item => ((VaultRow)item.DataContext!).Title));
        Assert.Equal([true, false], vaults.Select(item => item.IsFocused));

        Menus.Choose(menu, vaults[1]);
        shell.Settle();
        Assert.Equal("a", shell.Named<TextBlock>("VaultInitial").Text);
        Assert.Equal("acme", ToolTip.GetTip(tile));

        // Back on the heading, the menu hangs from the vault's name again.
        shell.Window.Width = 1280;
        shell.Settle();
        (menu, _) = shell.OpenMenu(_heading);
        var heading = shell.Named<Button>(_heading);
        var chrome = Chrome(menu);
        Assert.Equal(heading.PointToScreen(new Point(0, heading.Bounds.Height)).Y - 11, chrome.PointToScreen(default).Y);
    });

    /// <summary>A project's unsaved changes are asked about before the tile's menu leaves their vault.</summary>
    [Theory]
    [InlineData("KeepEditing", "v")]
    [InlineData("LeaveWithout", "a")]
    public Task Switching_vaults_from_the_tile_asks_about_a_projects_changes(string answer, string initial) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rail-vault-", ProjectTableSample.Fill, secondVault: "acme");
        Fold(shell);
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Execute(ProjectTableSample.Shopfront);
        shell.Settle();
        var table = projects.OpenProject!.Table;
        table.Type("SESSION_SECRET", "dev", "made-up-new");

        var (menu, _) = shell.OpenMenu(_tile);
        Menus.Choose(menu, menu.Items.OfType<MenuItem>().Where(item => item.Name == "VaultChoice").ElementAt(1));
        shell.Settle();
        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.Equal("v", shell.Named<TextBlock>("VaultInitial").Text);

        WindowInput.Tap(shell.Window, shell.Named<Button>(answer));
        shell.Settle();
        Assert.False(shell.Shell.HasDiscardPrompt);
        Assert.Equal(initial, shell.Named<TextBlock>("VaultInitial").Text);
        Assert.Equal(answer == "KeepEditing", table.HasChanges);
        Assert.True(shell.Window.FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true }, "the keyboard is on nothing");
    });

    [Theory]
    [InlineData(_heading, 1280)]
    [InlineData(_tile, 860)]
    public Task A_vault_that_locks_while_another_is_in_view_reads_locked_in_the_menu(string name, double width) => HeadlessSession.On(() =>
    {
        using var shell = Narrow();
        shell.Window.Width = width;
        shell.Settle();
        LockSecond(shell);

        var (menu, _) = shell.OpenMenu(name);
        Assert.Equal(["unlocked", "locked"], States());

        // The same while the menu is open, which keeps the keyboard on its row.
        Press(Menus.Drawn(menu), PhysicalKey.ArrowDown);
        Assert.True(UnlockSecond(shell));
        shell.Clock.Advance(TimeSpan.FromSeconds(1));
        shell.Settle();
        Assert.Equal(["unlocked", "unlocked"], States());
        Assert.Equal([false, true, false, false], Menus.Rows(menu).Where(row => row.Focusable).Select(row => row.IsFocused));

        LockSecond(shell);
        Menus.Choose(menu, menu.Items.OfType<MenuItem>().Where(item => item.Name == "VaultChoice").Last());
        shell.Settle();
        Assert.IsType<LockedVaultViewModel>(shell.Shell.Content);
        Assert.Equal("a", shell.Named<TextBlock>("VaultInitial").Text);

        IEnumerable<string?> States() => menu.Items.OfType<MenuItem>().Where(item => item.Name == "VaultChoice").Select(item => ((Grid)item.Header!).Children.OfType<TextBlock>().Last().Text);
    });

    [Theory]
    [InlineData(_heading, 1280)]
    [InlineData(_tile, 860)]
    public Task The_vault_menu_opens_from_the_keyboard_and_Escape_gives_it_back(string name, double width) => HeadlessSession.On(() =>
    {
        using var shell = Narrow();
        shell.Window.Width = width;
        shell.Settle();
        var button = shell.Named<Button>(name);
        var menu = (MenuFlyout)button.Flyout!;

        foreach (var key in new[] { PhysicalKey.Enter, PhysicalKey.Space })
        {
            button.Focus(NavigationMethod.Tab);
            Press(shell, key);
            Assert.True(menu.IsOpen, $"{key} did not open the vault menu from {name}");
            var rows = Menus.Rows(menu).Where(row => row.Focusable).ToList();
            Assert.True(rows[0].IsFocused);
            Press(Menus.Drawn(menu), PhysicalKey.ArrowDown);
            Assert.True(rows[1].IsFocused, "Down did not move to the second vault");
            Press(Menus.Drawn(menu), PhysicalKey.Escape);
            Menus.WaitOutTheExit(menu);
            Assert.False(menu.IsOpen);
            Assert.True(button.IsFocused, $"Escape left {name} without the keyboard");
        }
    });

    [Fact]
    public Task Tab_reads_the_rail_top_to_bottom_from_the_tile() => HeadlessSession.On(() =>
    {
        using var shell = Narrow();
        shell.Named<Button>(_tile).Focus(NavigationMethod.Tab);

        Press(shell, PhysicalKey.Tab);
        Assert.True(shell.Named<ListBox>("RailNav").IsKeyboardFocusWithin);
        Press(shell, PhysicalKey.Tab);
        Assert.True(shell.Named<ListBox>("RailFoot").IsKeyboardFocusWithin);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_keyboard_stays_on_the_vault_as_the_window_crosses_the_rails_width(bool open) => HeadlessSession.On(() =>
    {
        using var shell = Narrow();
        shell.Window.Width = 1280;
        shell.Settle();
        shell.Named<Button>(_heading).Focus(NavigationMethod.Tab);
        shell.Settle();

        foreach (var (width, from, to) in new[] { (860, _heading, _tile), (1280, _tile, _heading), (720, _heading, _tile) })
        {
            MenuFlyout? menu = null;

            if (open)
            {
                (menu, _) = shell.OpenMenu(from);
            }

            shell.Window.Width = width;
            shell.Settle();

            if (menu is not null)
            {
                Menus.WaitOutTheExit(menu);
                shell.Settle();
                Assert.False(menu.IsOpen, $"the menu stayed open without its button at {width}");
            }

            Assert.True(shell.Named<Button>(to).IsFocused, $"the keyboard is on {shell.Window.FocusManager?.GetFocusedElement()} at {width}");
        }
    });

    /// <summary>With every place a vault can list. Suggestions, which comes and goes, takes one more place at the foot, and then only the places over it scroll.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task Every_place_on_the_rail_is_whole_in_the_smallest_window_and_the_foot_stays_in_view(int zoom) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);

        try
        {
            using var shell = new RenderedShell("keypaste-rail-full-", vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "in a folder", Password = "p", GroupPath = "Work" });
                Assert.True(vault.AddTag(new EntryName(string.Empty, "github"), Favorites.Tag));
                Assert.True(vault.AddTag(new EntryName(string.Empty, "github"), ShareReceipt.SharedTag));
            });
            shell.Window.Width = WindowChrome.MinimumWidth * InterfaceZoom.Factor;
            shell.Window.Height = WindowChrome.MinimumHeight * InterfaceZoom.Factor;
            shell.Settle();
            var places = shell.Named<ListBox>("RailNav");
            Assert.Equal(["layers", "star", "users", "trash", "box", "folder"], places.GetVisualDescendants().OfType<KpIcon>().Select(icon => icon.Icon));
            CheckStacked();
            Assert.All(places.GetVisualDescendants().OfType<ListBoxItem>(), CheckWhole);

            if (shell.Shell.FootPlaces.All(place => place.Destination.Kind != DestinationKind.Suggestions))
            {
                shell.Shell.FootPlaces.Insert(0, new NavItem(Destinations.Of(DestinationKind.Suggestions)));
            }

            shell.Settle();
            CheckStacked();
            var last = places.GetVisualDescendants().OfType<ListBoxItem>().Last();
            last.BringIntoView();
            shell.Settle();
            CheckWhole(last);

            void CheckStacked()
            {
                var rail = BoundsOf(shell, shell.Named<Border>("Rail"));
                var tile = BoundsOf(shell, shell.Named<Button>(_tile));
                var nav = BoundsOf(shell, places);
                var foot = BoundsOf(shell, shell.Named<ListBox>("RailFoot"));
                Assert.True(tile.Top >= rail.Top && tile.Bottom < nav.Top && nav.Bottom < foot.Top && foot.Bottom <= rail.Bottom, $"rail {rail}, tile {tile}, places {nav}, foot {foot}");
            }

            void CheckWhole(ListBoxItem place)
            {
                var nav = BoundsOf(shell, places);
                var drawn = BoundsOf(shell, place);
                Assert.True(drawn.Top >= nav.Top && drawn.Bottom <= nav.Bottom, $"{place.DataContext} is drawn at {drawn} in {nav}");
            }
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    /// <summary>An item and a project opened from another vault than the one in view bring that vault's name, menu, lock and New with them.</summary>
    [Theory]
    [InlineData(_heading, 1280, "VaultTitle", "acme")]
    [InlineData(_tile, 860, "VaultInitial", "a")]
    public Task Opening_another_vaults_item_and_its_project_shows_that_vault_everywhere(string name, double width, string drawn, string text) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rail-vault-", secondVault: "acme", seedSecond: ProjectTableSample.Fill);
        shell.Window.Width = width;
        shell.Settle();
        var other = shell.Shell.Account.Vaults[1];
        var stripe = ProjectTableSample.Stripe;

        shell.Shell.OpenEntry(stripe with { Uuid = other.Session.Unlocked!.EntryUuid(stripe) }, other.Session);
        shell.Settle();
        CheckNamed();
        var entries = shell.Shell.EntriesInView!;
        entries.OpenStage!(new ProjectMembership(ProjectTableSample.Shopfront, "dev"), other.Session);
        shell.Settle();
        CheckNamed();

        var table = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!.Table;
        table.Type("SESSION_SECRET", "dev", "made-up-new");
        shell.Commands.ContextMenu(shell.Named<Button>(name).DataContext!)!.OfType<AppCommand>().Single(command => command.Header == Strings.LockThisVault).Run();
        shell.Settle();
        Assert.True(shell.Shell.HasDiscardPrompt);
        Assert.All(shell.Shell.Account.Vaults, vault => Assert.False(vault.IsLocked));
        Assert.True(table.HasChanges);

        void CheckNamed()
        {
            Assert.Same(other, shell.Shell.VaultInView);
            Assert.Equal(text, shell.Named<TextBlock>(drawn).Text);
            Assert.Equal("New in acme", ToolTip.GetTip(shell.Named<Button>("NewButton")));
            Assert.Equal([false, true], ((MenuFlyout)shell.Named<Button>(name).Flyout!).Items.OfType<MenuItem>().Where(item => item.Name == "VaultChoice").Select(item => item.IsChecked));
        }
    });

    /// <summary>The heading's own menu acts on the vault as it is now, once a lock elsewhere closed it.</summary>
    [Fact]
    public Task The_heading_reads_locked_once_its_vault_locks() => HeadlessSession.On(() =>
    {
        using var shell = Narrow();
        shell.Shell.ShowVaultOf(shell.Shell.Account.Vaults[1].Session);
        shell.Settle();
        Assert.False(Heading().IsLocked);
        LockSecond(shell);
        Assert.True(Heading().IsLocked);

        VaultRow Heading() => Assert.IsType<VaultRow>(shell.Named<Button>(_tile).DataContext);
    });

    /// <summary>A lock that changes the places as well as the vault's state leaves the keyboard on its row of the open menu.</summary>
    [Fact]
    public Task A_lock_that_changes_the_places_keeps_the_keyboard_on_its_row_of_the_open_menu() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rail-vault-", vault => vault.AddTag(new EntryName(string.Empty, "github"), Core.Favorites.Tag), secondVault: "acme", seedSecond: vault => vault.AddTag(new EntryName(string.Empty, "example"), Core.Favorites.Tag));
        Fold(shell);
        var (menu, _) = shell.OpenMenu(_tile);
        Press(Menus.Drawn(menu), PhysicalKey.ArrowDown);
        Assert.Equal([false, true, false, false], Focused());
        var places = shell.Shell.SidebarRows;

        LockSecond(shell);
        Assert.NotSame(places, shell.Shell.SidebarRows);
        Assert.Equal([false, true, false, false], Focused());

        IEnumerable<bool> Focused() => Menus.Rows(menu).Where(row => row.Focusable).Select(row => row.IsFocused);
    });

    private static void LockSecond(RenderedShell shell)
    {
        Assert.True(RenderedShell.RunUntil(shell.Shell.LockAloneAsync(shell.Shell.Account.Vaults[1]), TimeSpan.FromSeconds(30)));
        shell.Clock.Advance(TimeSpan.FromSeconds(1));
        shell.Settle();
    }

    private static bool UnlockSecond(RenderedShell shell)
    {
        var second = shell.Shell.Account.Vaults[1];
        using var master = TempVault.Secret(RenderedShell.Master);
        return second.Session.TryUnlock(second.VaultPath, master.Value) == UnlockOutcome.Opened;
    }

    private static RenderedShell Narrow()
    {
        var shell = new RenderedShell("keypaste-rail-vault-", secondVault: "acme");
        Fold(shell);
        return shell;
    }

    private static void Fold(RenderedShell shell)
    {
        shell.Window.Width = 860 * InterfaceZoom.Factor;
        shell.Settle();
    }

    private static void Press(RenderedShell shell, PhysicalKey key) => Press(shell.Window, key);

    private static void Press(TopLevel window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }

    private static Rect BoundsOf(RenderedShell shell, Control control) => new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(shell.Window)!.Value);

    private static Border Chrome(MenuFlyout menu) => Menus.Presenter(menu).GetVisualDescendants().OfType<Border>().First();

    private static void CheckBeside(MenuFlyout menu, Button tile)
    {
        var corner = tile.PointToScreen(new Point(tile.Bounds.Width, 0));
        var top = Chrome(menu).PointToScreen(default);
        Assert.InRange(top.X, corner.X - 1, corner.X + 1);
        Assert.InRange(top.Y, corner.Y - 1, corner.Y + 1);
    }
}
