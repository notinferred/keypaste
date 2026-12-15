using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// The title bar's search: one surface centred on the window, narrower at rest and full width in use, its scope pill its left end, ringed
/// inside its own bounds only for focus reached by keyboard; a dropdown hanging from where typed text starts, of at most three recent
/// searches and three top items, used last then favorites, then of mixed suggestions in one list with the typed part bold, each search
/// once; Return fills the list with Search results, Top then All, the match marked; Escape clears, then leaves; the scope pill, the
/// filter's panel in the dropdown's place, and Save search, which makes a smart group in the vault through Core.
/// </summary>
[Trait("Level", "UI")]
public sealed class SearchBarTests
{
    private static readonly RawInputModifiers _command =
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "workday", Username = "dan@acme.dev", Password = "w-secret", Url = "https://acme.workday.com" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "work vpn", Username = "dan.ochoa", Password = "v-secret" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "wordpress admin", Username = "editor@acme.dev", Password = "p-secret" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "gitlab", Username = "dan", Password = "g-secret" });
        vault.AddEntry(new VaultEntry { Title = "netflix", Username = "family", Password = "n-secret" });
        Assert.True(vault.AddTag(new EntryName("Work", "gitlab"), "work"));
        Assert.True(vault.AddTag(new EntryName(string.Empty, "netflix"), Favorites.Tag));
    }

    private static void Find(RenderedShell shell)
    {
        shell.Window.KeyPressQwerty(PhysicalKey.F, _command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.F, _command);
        RenderedShell.Drain();
    }

    private static void TabInto(RenderedShell shell)
    {
        shell.Named<TextBox>("TitleSearch").Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
    }

    private static void Key(RenderedShell shell, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        shell.Window.KeyPressQwerty(key, modifiers);
        shell.Window.KeyReleaseQwerty(key, modifiers);
        RenderedShell.Drain();
    }

    private static Rect Bounds(RenderedShell shell, Visual control) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(shell.Window)!.Value);

    private static List<string> ItemsSuggested(SearchBarViewModel bar) =>
        [.. bar.Suggestions.OfType<SearchSuggestion>().Where(row => row.Kind == SuggestionKind.Item).Select(row => row.Text)];

    private static void UntilRingShows(Border ring)
    {
        for (var tick = 0; tick < 200 && ring.Opacity < 1; tick++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(5);
            RenderedShell.Drain();
        }

        Assert.Equal(1, ring.Opacity);
    }

    [Fact]
    public Task At_rest_the_bar_is_a_pills_width_narrower_on_each_side_and_shows_only_the_icon_and_Search() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-rest-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var pill = shell.Named<Button>("Scope").Bounds.Width;

        var drawn = Bounds(shell, shell.Named<Border>("Box"));
        Assert.Equal(shell.Window.Bounds.Width / 2, drawn.Center.X, 1);
        Assert.Equal(880 - (2 * pill), drawn.Width, 1);
        Assert.Equal(1, shell.Named<StackPanel>("RestFace").Opacity);

        // One surface: the field draws no fill of its own over the bar's, at rest or in use.
        var fill = shell.Named<TextBox>("TitleSearch").GetVisualDescendants().OfType<Border>().First(part => part.Name == "PART_BorderElement");
        Assert.True(fill.Background is null || fill.Background is Avalonia.Media.ISolidColorBrush { Color.A: 0 }, $"the field draws a fill of its own at rest: {fill.Background}");
        Assert.All(new Control[] { shell.Named<Button>("Scope"), shell.Named<Button>("FilterButton"), shell.Named<Button>("Go"), shell.Named<TextBox>("TitleSearch") }, control => Assert.Equal(0, control.Opacity));
        Assert.All(new Control[] { shell.Named<Button>("Scope"), shell.Named<Button>("FilterButton"), shell.Named<Button>("Go") }, control => Assert.False(control.IsHitTestVisible, $"{control.Name} takes a press while hidden at rest"));

        // A click anywhere on it gives the field the keyboard, and the bar grows to its full width, darker, with no ring.
        shell.Tap(shell.Named<Border>("Box"));
        Assert.True(shell.Named<TextBox>("TitleSearch").IsFocused, "a click on the bar at rest left the field without the keyboard");
        var focused = Bounds(shell, shell.Named<Border>("Box"));
        Assert.Equal(880, focused.Width, 1);
        Assert.Equal(drawn.Left - pill, focused.Left, 1);
        Assert.Contains("focused", shell.Named<Panel>("Bar").Classes);
        Assert.DoesNotContain("keyboard", shell.Named<Panel>("Bar").Classes);
        Assert.Equal(0, shell.Named<Border>("Ring").Opacity);

        // The full bar stays while a search shows, after the field lets go.
        shell.Shell.SearchBar.Run("wor");
        shell.Window.FocusManager!.Focus(null);
        RenderedShell.Drain();
        Assert.Equal(880, Bounds(shell, shell.Named<Border>("Box")).Width, 1);
        Assert.DoesNotContain("focused", shell.Named<Panel>("Bar").Classes);

        shell.Shell.SearchBar.Clear();
        RenderedShell.Drain();
        Assert.Equal(880 - (2 * pill), Bounds(shell, shell.Named<Border>("Box")).Width, 1);
    });

    [Fact]
    public Task Focus_reached_by_Tab_draws_one_ring_round_the_full_bar_inside_its_own_bounds() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-ring-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var view = shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Views.SearchBarView>().Single();
        var box = shell.Named<Border>("Box");
        var ring = shell.Named<Border>("Ring");
        var field = shell.Named<TextBox>("TitleSearch");
        var scope = shell.Named<Button>("Scope");

        TabInto(shell);
        var drawn = Bounds(shell, box);
        Assert.Equal(shell.Window.Bounds.Width / 2, drawn.Center.X, 1);
        Assert.Equal(880, drawn.Width, 1);
        Assert.Equal(28, drawn.Height, 1);

        // The scope pill is the bar's left end: flush with it, its height, and its outer corners.
        var pill = Bounds(shell, scope);
        Assert.Equal((drawn.Left, drawn.Top, drawn.Height), (pill.Left, pill.Top, pill.Height));
        Assert.Equal(new CornerRadius(box.CornerRadius.TopLeft, 0, 0, box.CornerRadius.BottomLeft), scope.CornerRadius);

        // The filter and → sit inside the bar's right end, side by side.
        var filter = Bounds(shell, shell.Named<Button>("FilterButton"));
        var go = Bounds(shell, shell.Named<Button>("Go"));
        Assert.True(drawn.Contains(filter) && drawn.Contains(go), "the filter or → runs out of the bar");
        Assert.True(filter.Right <= go.Left && drawn.Right - go.Right <= 4, $"the filter ({filter}) and → ({go}) are not side by side at the bar's end ({drawn})");

        Assert.True(field.IsFocused);
        Assert.Contains("keyboard", shell.Named<Panel>("Bar").Classes);
        UntilRingShows(ring);

        // One ring, a 2px gap and 2px of accent round the whole bar, inside the control so nothing clips it.
        Assert.Equal(new CornerRadius(box.CornerRadius.TopLeft + 4), ring.CornerRadius);
        Assert.Equal(Bounds(shell, view), Bounds(shell, ring));
        Assert.Equal(drawn.Inflate(4), Bounds(shell, ring));
        Assert.True(Bounds(shell, shell.Named<Border>("TitleBar")).Contains(Bounds(shell, ring)), "the ring runs out of the title bar");
        Assert.Null(field.FocusAdorner);

        // The bar is one surface with a 1px edge, and the field draws no border, fill or glow of its own.
        Assert.Equal(new Thickness(1), box.BorderThickness);
        var border = field.GetVisualDescendants().OfType<Border>().First(part => part.Name == "PART_BorderElement");
        Assert.Equal(default, border.BorderThickness);
        Assert.True(border.Background is null || border.Background is Avalonia.Media.ISolidColorBrush { Color.A: 0 }, $"the field draws a fill of its own: {border.Background}");
        Assert.True(border.BoxShadow.Count == 0 || border.BoxShadow[0] is { Blur: 0, Spread: 0 }, "the field draws a glow of its own");
    });

    [Fact]
    public Task Find_and_the_search_shortcut_focus_the_bar_full_width_with_no_ring() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-find-no-ring-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var field = shell.Named<TextBox>("TitleSearch");
        var bar = shell.Named<Panel>("Bar");

        Find(shell);
        Assert.True(field.IsFocused, "Find left the field without the keyboard");
        Assert.Contains("focused", bar.Classes);
        Assert.DoesNotContain("keyboard", bar.Classes);
        Assert.Equal(880, Bounds(shell, shell.Named<Border>("Box")).Width, 1);

        // The search shortcut focuses the bar the way Find does.
        shell.Window.FocusManager!.Focus(null);
        RenderedShell.Drain();
        shell.Shell.StartSearch();
        RenderedShell.Drain();
        Assert.True(field.IsFocused, "the search shortcut's focus left the field without the keyboard");
        Assert.DoesNotContain("keyboard", bar.Classes);
        Assert.Equal(0, shell.Named<Border>("Ring").Opacity);
    });

    [Fact]
    public Task The_focused_bar_draws_its_ring_at_the_top_of_its_middle_where_a_clipped_ring_showed_only_its_corners() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-ring-drawn-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var ring = shell.Named<Border>("Ring");
        TabInto(shell);
        UntilRingShows(ring);

        Assert.True(shell.Window.TryFindResource("KpAccent", shell.Window.ActualThemeVariant, out var resource), "no KpAccent");
        var expected = resource switch
        {
            Avalonia.Media.ISolidColorBrush brush => brush.Color,
            Avalonia.Media.Color color => color,
            _ => throw new Xunit.Sdk.XunitException($"KpAccent is a {resource?.GetType().Name}"),
        };

        AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
        RenderedShell.Drain();
        using var frame = shell.Window.CaptureRenderedFrame();
        Assert.True(frame is not null, "the session drew no frame");
        var (pixels, width, _) = AccentElements.Read(frame);

        // The ring's top edge, halfway along: 2px thick, so the row one in from its top lies wholly on it.
        var drawn = Bounds(shell, ring);
        var scaling = shell.Window.RenderScaling;
        var x = (int)(drawn.Center.X * scaling);
        var y = (int)((drawn.Top + 1) * scaling);
        var at = ((y * width) + x) * 4;
        var found = Avalonia.Media.Color.FromRgb(pixels[at + 2], pixels[at + 1], pixels[at]);
        Assert.True(
            Math.Abs(found.R - expected.R) <= 8 && Math.Abs(found.G - expected.G) <= 8 && Math.Abs(found.B - expected.B) <= 8,
            $"expected the ring's {expected} at ({x}, {y}), the top of the ring {drawn} halfway along; found {found}");
    });

    [Fact]
    public Task A_narrow_bar_with_a_long_scope_name_keeps_its_filter_and_go_buttons_inside_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-narrow-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var view = shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Views.SearchBarView>().Single();
        shell.Named<TextBlock>("ScopeLabel").Text = "Thíííís váúúúúúlt ñññññññññ";
        shell.Shell.SearchBar.Run("w");
        view.Width = 220;
        RenderedShell.Drain();

        var box = Bounds(shell, shell.Named<Border>("Box"));
        Assert.All(new Control[] { shell.Named<Button>("Scope"), shell.Named<Button>("FilterButton"), shell.Named<Button>("Go") }, control => Assert.True(box.Contains(Bounds(shell, control)), $"{control.Name} runs out of the bar"));
    });

    [Fact]
    public Task Go_is_always_shown_off_until_there_is_something_to_search_searches_then_clears_and_Escape_clears_then_leaves() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-keys-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        var go = shell.Named<Button>("Go");

        Find(shell);
        Assert.True(go.IsEffectivelyVisible);
        Assert.Equal(1, go.Opacity);
        Assert.False(go.IsEffectivelyEnabled, "→ is on with nothing typed and no filter");
        Assert.Equal("arrow-right", bar.GoIcon);

        WindowInput.Type(shell.Window, "wor");
        RenderedShell.Drain();
        Assert.True(go.IsEffectivelyEnabled, "→ is off with something typed");
        Assert.Equal("arrow-right", bar.GoIcon);
        Assert.Equal(string.Empty, shell.Shell.Search);
        Assert.Contains(entries.Rows, row => row.Title == "netflix");

        go.Command!.Execute(null);
        RenderedShell.Drain();
        Assert.Equal("wor", shell.Shell.Search);
        Assert.Equal("x", bar.GoIcon);
        Assert.True(go.IsEffectivelyEnabled, "× is off once the search has run");
        Assert.DoesNotContain(entries.Rows, row => row.Title == "netflix");

        WindowInput.Type(shell.Window, "k");
        Key(shell, PhysicalKey.Escape);
        Assert.Equal("wor", bar.Text);
        Assert.Equal("wor", shell.Shell.Search);

        Key(shell, PhysicalKey.Escape);
        Assert.Equal(string.Empty, bar.Text);
        Assert.Equal(string.Empty, shell.Shell.Search);
        Assert.True(shell.Named<TextBox>("TitleSearch").IsFocused);

        Key(shell, PhysicalKey.Escape);
        Assert.False(shell.Named<TextBox>("TitleSearch").IsFocused);
        Assert.False(bar.IsDropdownOpen);
    });

    [Fact]
    public Task Recent_searches_are_the_vaults_kept_in_memory_only_forgotten_on_its_lock_and_never_written() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-recent-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        bar.Run("gitlab");
        bar.Run("w-secret");
        bar.Run("netflix");
        Assert.Equal(["netflix", "gitlab"], shell.Shell.RecentSearches);

        bar.Clear();
        Find(shell);
        Assert.True(bar.IsDropdownOpen);
        Assert.True(shell.Named<Popup>("DropdownPopup").IsOpen);
        var rows = bar.Suggestions.OfType<SearchSuggestion>().ToList();
        Assert.Equal(["netflix", "gitlab"], rows.Where(row => row.Kind == SuggestionKind.Recent).Select(row => row.Text));
        Assert.Contains(rows, row => row.Kind == SuggestionKind.Item);
        // One list, recent searches then top items, with no heading between them.
        Assert.Equal([.. rows.Where(row => row.Kind == SuggestionKind.Recent), .. rows.Where(row => row.Kind == SuggestionKind.Item)], rows);

        bar.ActCommand.Execute(rows.First(row => row.Text == "netflix"));
        Assert.Equal(["gitlab"], shell.Shell.RecentSearches);

        // Nothing of them reaches a file: app.toml holds no name searched for.
        var settings = Path.Combine(shell.Shell.Home!, "app.toml");
        Assert.True(!File.Exists(settings) || !File.ReadAllText(settings).Contains("gitlab", StringComparison.Ordinal), "a search was written to app.toml");

        // A lock forgets them: nothing is held for an unlock to show again.
        var model = shell.Shell;
        Assert.True(model.HoldsRecentSearches);
        shell.Session.Lock(Keypaste.Desktop.Session.VaultLockReason.Manual);
        RenderedShell.Drain();
        Assert.False(model.HoldsRecentSearches);
    });

    [Fact]
    public Task Empty_shows_three_recent_searches_then_only_used_or_favorite_items_and_typing_lists_any_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-empty-", vault =>
        {
            Seed(vault);
            Assert.True(vault.AddTag(new EntryName("Work", "wordpress admin"), Favorites.Tag));
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        foreach (var query in new[] { "gitlab", "workday", "netflix", "work vpn", "wordpress" })
        {
            bar.Run(query);
        }

        bar.Clear();
        Find(shell);
        Assert.Equal(["wordpress", "work vpn", "netflix"], bar.Suggestions.OfType<SearchSuggestion>().Where(row => row.Kind == SuggestionKind.Recent).Select(row => row.Text));

        // Nothing used yet: only the favorites are top items, never an item listed by when it changed.
        Assert.Equal(["netflix", "wordpress admin"], ItemsSuggested(bar).Order(StringComparer.Ordinal));

        // In the window's own search, each item's key names the keys that work here: ⌘↩ copies its password and Return opens it.
        var keys = OperatingSystem.IsMacOS() ? ("⌘↩", "↩") : ("Ctrl+Enter", "Enter");
        Assert.All(
            bar.Suggestions.OfType<SearchSuggestion>().Where(row => row.Kind == SuggestionKind.Item),
            row => Assert.Equal($"Copy password ({keys.Item1}) or open the item ({keys.Item2})", row.ActionLabel));

        // Typing suggests items whether or not they were used or are favorites.
        WindowInput.Type(shell.Window, "wor");
        RenderedShell.Drain();
        var typed = ItemsSuggested(bar);
        Assert.Equal(4, typed.Count);
        Assert.Contains("work vpn", typed);
    });

    [Fact]
    public Task A_screen_reader_hears_the_chosen_suggestion_and_how_many_results_a_search_found() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-announce-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        Find(shell);
        WindowInput.Type(shell.Window, "netf");
        Key(shell, PhysicalKey.ArrowDown);
        var chosen = bar.Suggestions.OfType<SearchSuggestion>().Single(row => row.IsActive);
        Assert.Equal(chosen.ToString(), bar.Announcement);
        Assert.Equal(bar.Announcement, shell.Named<Border>("SearchAnnouncer").GetValue(Announcer.SaysProperty));

        bar.Run("wor");
        Assert.Equal("4 results", bar.Announcement);

        bar.Clear();
        shell.Shell.StartSearch(handsBack: true);
        RenderedShell.Drain();
        Assert.Equal(bar.Suggestions.OfType<SearchSuggestion>().Single(row => row.IsActive).ToString(), bar.Announcement);
    });

    [Fact]
    public Task Save_search_in_This_folder_keeps_the_folder() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-save-place-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        RenderedShell.Drain();
        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.ThisFolder).Command.Execute(SearchScope.ThisFolder);
        bar.Run("w");
        shell.Shell.BeginSaveSearch();
        Assert.Null(shell.Shell.SaveSearchProblem);
        shell.Shell.SaveSearchCommand.Press();

        var saved = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups());
        Assert.Equal([new SmartCondition(SmartRule.SearchFinds, "w"), new SmartCondition(SmartRule.FolderIs, "Work")], saved.Conditions);
    });

    /// <summary>The filter form's Save search pressed twice before the first save lands keeps the search once (D.6).</summary>
    [Fact]
    public Task The_same_search_saved_twice_at_once_is_kept_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-save-twice-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SearchBar.Run("w");
        ISearchBarHost host = shell.Shell;

        host.SaveSearch();
        host.SaveSearch();
        Eventually.Holds(
            () =>
            {
                RenderedShell.Drain();
                return !shell.Session.IsWriting;
            },
            TimeSpan.FromSeconds(20),
            "the two saves never both ended");

        Assert.Single(shell.Session.Unlocked!.ReadSmartGroups());
    });

    /// <summary>
    /// The pill offers only scopes that differ from This vault: This folder while a folder or smart group is in view, never on a place of the
    /// whole vault or of a kind, and with This vault alone it names the scope without a chevron or a menu, still named for a screen reader.
    /// </summary>
    [Fact]
    public Task The_pill_offers_This_folder_only_on_a_folder_and_falls_back_to_This_vault_when_it_leaves() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-scopes-offered-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        var pill = shell.Named<Button>("Scope");
        var chevron = pill.GetVisualDescendants().OfType<KpIcon>().Single();

        Assert.Equal([SearchScope.ThisVault], bar.ScopeChoices.Select(choice => choice.Scope));
        Assert.Equal([nameof(SearchScope.ThisVault)], bar.FormScopes.Select(choice => choice.Value));
        Assert.False(pill.IsEnabled, "the pill opens a menu of one choice");
        Assert.False(chevron.IsVisible, "the pill shows a chevron with nothing to choose");
        Assert.Equal("Search scope: This vault", pill.GetValue(Avalonia.Automation.AutomationProperties.NameProperty));

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<PlaceRow>().First(row => row is { IsTop: false, Place: ItemPlace.Logins });
        RenderedShell.Drain();
        Assert.Equal([SearchScope.ThisVault], bar.ScopeChoices.Select(choice => choice.Scope));

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        RenderedShell.Drain();
        Assert.Equal(["This folder", "This vault"], bar.ScopeChoices.Select(choice => choice.Label));
        Assert.True(pill.IsEnabled && chevron.IsVisible, "the pill offers no menu with two scopes to choose from");
        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.ThisFolder).Command.Execute(SearchScope.ThisFolder);
        Assert.Equal(SearchScope.ThisFolder, bar.Scope);

        shell.Shell.ShowEveryItem();
        RenderedShell.Drain();
        Assert.Equal(SearchScope.ThisVault, bar.Scope);
        Assert.False(pill.IsEnabled);

        // A scope no longer offered is refused rather than chosen.
        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        Assert.Equal(SearchScope.ThisVault, bar.Scope);
    });

    [Fact]
    public Task The_filter_offers_every_kind_and_the_bar_shows_no_keycap_its_field_naming_the_chord_in_its_tooltip() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-kinds-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        Assert.Equal(SmartGroups.Kinds.Select(kind => kind.ToLowerInvariant()), SearchBarViewModel.KindChoices.Where(choice => choice.Value.Length > 0).Select(choice => choice.Value));

        var view = shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Views.SearchBarView>().Single();
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("kc"));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == ShellViewModel.SearchShortcut);
        Assert.Contains(ShellViewModel.SearchShortcut, Assert.IsType<string>(ToolTip.GetTip(shell.Named<TextBox>("TitleSearch"))), StringComparison.Ordinal);
    });

    /// <summary>The filter button shows once the bar is in use, so a click on the bar comes first where it rests.</summary>
    private static Popup OpenFilterPanel(RenderedShell shell)
    {
        if (!shell.Named<Button>("FilterButton").IsHitTestVisible)
        {
            shell.Tap(shell.Named<Border>("Box"));
        }

        shell.Tap(shell.Named<Button>("FilterButton"));
        RenderedShell.Drain();
        var panel = shell.Named<Popup>("FilterPopup");
        Assert.True(panel.IsOpen, "the filter button opened no panel");
        return panel;
    }

    [Fact]
    public Task The_filter_opens_a_form_from_where_typed_text_starts_in_the_dropdowns_place_and_Escape_gives_the_field_back() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-bar-panel-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var bar = shell.Shell.SearchBar;
        var dropdown = shell.Named<Popup>("DropdownPopup");
        var field = shell.Named<TextBox>("TitleSearch");

        Find(shell);
        Assert.True(bar.IsDropdownOpen);

        var panel = OpenFilterPanel(shell);
        Assert.True(bar.IsFilterOpen);
        Assert.Contains("open", shell.Named<Button>("FilterButton").Classes);
        Assert.False(bar.IsDropdownOpen, "the dropdown stayed open under the filter form");
        await Session.ClosingTheMainWindowTests.Until(() => !dropdown.IsOpen);

        shell.Frame();
        var box = Bounds(shell, shell.Named<Border>("Box"));
        var pill = Bounds(shell, shell.Named<Button>("Scope"));
        var drawn = Bounds(shell, shell.Named<Border>("FilterPanel"));
        Assert.Equal(pill.Right, drawn.Left, 1);
        Assert.Equal(box.Right, drawn.Right, 1);
        Assert.True(Math.Abs(drawn.Top - box.Bottom) <= 1, $"the form ({drawn}) does not hang from the bar's lower edge ({box})");

        // Its rows, each with its label at the left; Add more options holds the rest; Save search at the left and Search, filled, at the right; no Clear.
        List<string?> Labels() => [.. shell.Named<Border>("FilterPanel").GetVisualDescendants().OfType<TextBlock>().Where(label => label.Classes.Contains("form-label") && label.IsEffectivelyVisible).Select(label => label.Text)];
        Assert.Equal(["Search in", "Title", "Username", "Website", "Tag", "Keywords", "Changed", "One-time code"], Labels());
        shell.Tap(shell.Named<Button>("AddMoreOptions"));
        RenderedShell.Drain();
        Assert.Equal(["Search in", "Title", "Username", "Website", "Tag", "Keywords", "Changed", "One-time code", "Kind", "Folder", "Has field", "Has attachment", "Expires within"], Labels());
        var save = Bounds(shell, shell.Named<Button>("SaveFilter"));
        var search = Bounds(shell, shell.Named<Button>("ApplyFilter"));
        Assert.True(save.Right < search.Left, "the footer is not Save search, then Search");
        Assert.Contains("primary", shell.Named<Button>("ApplyFilter").Classes);
        Assert.DoesNotContain(shell.Named<Border>("FilterPanel").GetVisualDescendants().OfType<Button>(), button => button.Name == "ClearFilter");

        Key(shell, PhysicalKey.Escape);
        Assert.False(bar.IsFilterOpen);
        Assert.False(panel.IsOpen);
        Assert.True(field.IsFocused, "Escape in the form left the field without the keyboard");

        // Focusing the field closes the form; it and the dropdown are never open together.
        OpenFilterPanel(shell);
        field.Focus();
        RenderedShell.Drain();
        Assert.False(bar.IsFilterOpen);
        Assert.True(bar.IsDropdownOpen);
    });

    /// <summary>Search writes the form into the bar as text and runs it; opening the form again reads the bar's terms back into its rows, keeping any it has no row for.</summary>
    [Fact]
    public Task The_form_writes_its_rows_into_the_bar_and_reads_the_bars_terms_back() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-website-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        OpenFilterPanel(shell);
        shell.Named<TextBox>("FormWebsite").Text = "workday";
        bar.ApplyFilterCommand.Execute(null);
        RenderedShell.Drain();

        Assert.Equal("site:workday", bar.Query);
        Assert.Equal("site:workday", bar.Text);
        Assert.Equal(["workday"], entries.Rows.Select(row => row.Title));
        Assert.False(bar.IsFilterOpen);

        bar.Text = "tag:work tag:home title:git changed:7d changed:3d has:attachment folder:Work \"two words\"";
        bar.OpenFilter();
        Assert.Equal(("git", "work", "\"two words\""), (bar.FormTitle, bar.FormTag, bar.FormKeywords));
        Assert.Equal((Strings.PastSevenDays, "Work", true, true), (bar.FormChanged.Label, bar.FormFolder.Label, bar.FormAttachment, bar.ShowsMoreOptions));
        Assert.Equal("title:git tag:work folder:Work changed:7d has:attachment tag:home changed:3d \"two words\"", bar.FormText());

        bar.FormTitle = string.Empty;
        bar.FormOneTimeCode = true;
        bar.FormKind = SearchBarViewModel.KindChoices.Single(choice => choice.Value == "login");
        Assert.Equal("tag:work kind:login folder:Work changed:7d has:otp has:attachment tag:home changed:3d \"two words\"", bar.FormText());

        // Today is since local midnight, as the list's Today section is, not the past day.
        bar.Text = "changed:today";
        bar.OpenFilter();
        Assert.Equal(Strings.Today, bar.FormChanged.Label);
        Assert.Equal("changed:today", bar.FormText());
    });

    [Fact]
    public Task The_forms_Save_search_keeps_the_bars_whole_search_as_a_smart_group_named_from_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-save-filter-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        OpenFilterPanel(shell);
        bar.FormTag = "work";
        bar.SaveFilterCommand.Execute(null);
        RenderedShell.Drain();

        var saved = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups());
        Assert.Equal([new SmartCondition(SmartRule.TagIs, "work")], saved.Conditions);
        Assert.Equal("tag:work", saved.Name);
        Assert.Contains(shell.Shell.SidebarRows.OfType<SmartGroupRow>(), row => row.Group.Id == saved.Id);

        bar.Clear();
        bar.Text = "git";
        OpenFilterPanel(shell);
        bar.FormKind = SearchBarViewModel.KindChoices.Single(choice => choice.Value == "login");
        bar.SaveFilterCommand.Execute(null);
        RenderedShell.Drain();

        var typed = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups(), group => group.Id != saved.Id);
        Assert.Equal([new SmartCondition(SmartRule.KindIs, "Login"), new SmartCondition(SmartRule.SearchFinds, "git")], typed.Conditions);
        Assert.Equal("kind:login git", typed.Name);
        Assert.Contains("kind:login git", shell.Shell.RecentSearches);
    });

    [Fact]
    public Task Typing_mixes_items_folders_tags_and_websites_with_the_typed_part_bold_and_the_keys_choose_among_them() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-typing-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        Find(shell);
        WindowInput.Type(shell.Window, "wor");
        RenderedShell.Drain();
        var rows = bar.Suggestions.OfType<SearchSuggestion>().ToList();

        Assert.Equal(["wordpress admin", "work vpn", "workday"], rows.Where(row => row.Kind == SuggestionKind.Item).Select(row => row.Text).Take(3).Order(StringComparer.Ordinal));
        Assert.All(rows.Where(row => row.Kind == SuggestionKind.Item && row.Text.StartsWith("wor", StringComparison.Ordinal)), row => Assert.Equal(new TextSpan(0, 3), row.TextMarks[0]));
        Assert.Contains(rows, row => row is { Kind: SuggestionKind.Folder, Text: "Work", Detail: "folder:Work · 4 items" });
        Assert.Contains(rows, row => row is { Kind: SuggestionKind.Tag, Text: "work", Detail: "tag:work · 1 item", Writes: "tag:work" });
        Assert.Contains(rows, row => row.Kind == SuggestionKind.Website && row.Text.Contains("workday", StringComparison.Ordinal) && row.Detail.StartsWith("site:", StringComparison.Ordinal));
        Assert.Equal(SuggestionKind.Search, rows[^1].Kind);
        Assert.DoesNotContain(rows, row => row.IsActive);

        Key(shell, PhysicalKey.ArrowDown);
        Assert.True(rows[0].IsActive);
        Key(shell, PhysicalKey.ArrowDown);
        Assert.True(rows[1].IsActive);
        Key(shell, PhysicalKey.ArrowUp);
        Key(shell, PhysicalKey.ArrowUp);
        Assert.True(rows[^1].IsActive);

        // Return on a tag searches for it whole.
        while (bar.Suggestions.OfType<SearchSuggestion>().Single(row => row.IsActive).Kind != SuggestionKind.Tag)
        {
            Key(shell, PhysicalKey.ArrowDown);
        }

        Key(shell, PhysicalKey.Enter);
        Assert.Equal("tag:work", shell.Shell.Search);
        Assert.Equal(["gitlab"], entries.Rows.Select(row => row.Title));

        // Return on an item opens it.
        bar.Clear();
        WindowInput.Type(shell.Window, "netf");
        Key(shell, PhysicalKey.ArrowDown);
        Key(shell, PhysicalKey.Enter);
        Assert.Equal("netflix", Assert.IsType<EntriesViewModel>(shell.Shell.Content).Selected?.Title);
        Assert.Equal(string.Empty, shell.Shell.Search);
    });

    [Fact]
    public Task Command_Return_copies_the_chosen_items_password_through_the_countdown() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-bar-copy-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        Find(shell);
        WindowInput.Type(shell.Window, "netf");
        Key(shell, PhysicalKey.Enter, _command);
        await Session.ClosingTheMainWindowTests.Until(() => shell.Clipboard.Content is not null);

        Assert.Equal("n-secret", shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting);
        Assert.Equal("Password", shell.Shell.Clipboard.Label);
    });

    [Fact]
    public Task A_search_lists_Top_results_then_All_results_marked_in_accent_text_and_Save_search_makes_a_smart_group() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-results-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        bar.Run("w");
        RenderedShell.Drain();

        Assert.Equal("Search results", shell.Named<TextBlock>("ListTitle").Text);
        var sections = entries.ListedRows.OfType<ListSection>().ToList();
        Assert.Equal(["Top results", "All results"], sections.Select(section => section.Title));
        Assert.Equal(EntriesViewModel.TopResultCount, sections[0].Count);
        Assert.Equal(entries.Rows.Count, sections.Sum(section => section.Count));
        Assert.Equal(entries.Rows.Count, entries.ListedRows.OfType<EntryRow>().Distinct().Count());

        // The match is drawn in accent text with no ground, as the design marks it, and a screen reader hears the line unmarked.
        var marked = shell.Window.GetVisualDescendants().OfType<MatchText>().First(text => text.Whole == "workday");
        var run = Assert.IsType<Avalonia.Controls.Documents.Run>(marked.Inlines![1]);
        Assert.Equal(MatchText.Pad + "w" + MatchText.Pad, run.Text);
        Assert.Equal(Avalonia.Media.Colors.Transparent, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(run.Background).Color);
        Assert.Equal(Avalonia.Media.Color.Parse("#8fb8ff"), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(run.Foreground).Color);
        Assert.Equal("workday", marked.ToString());

        // Each result names its folder in an outlined badge.
        Assert.All(entries.Rows.Where(row => row.GroupPath == "Work"), row => Assert.Equal("Work", row.Trail));
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<Border>(), badge => badge.Name == "RowTrail" && badge.IsEffectivelyVisible && badge.BorderThickness == new Thickness(1));

        Assert.True(shell.Shell.ShowsSaveSearch);
        Assert.True(shell.Named<Button>("SaveSearch").IsEffectivelyVisible);
        shell.Shell.BeginSaveSearch();
        shell.Shell.SaveSearchName = "Everything w";
        shell.Shell.SaveSearchCommand.Press();
        RenderedShell.Drain();

        var saved = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups(), group => group.Name == "Everything w");
        Assert.Equal([new SmartCondition(SmartRule.SearchFinds, "w")], saved.Conditions);
        Assert.Contains(shell.Shell.SidebarRows.OfType<SmartGroupRow>(), row => row.Group.Id == saved.Id);
    });

    [Fact]
    public Task The_scope_pill_chooses_where_and_the_filter_narrows_by_kind_tag_folder_expiry_and_field() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-scope-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        Assert.Equal("This vault", bar.ScopeLabel);
        Assert.Equal("Search scope: This vault", shell.Named<Button>("Scope").GetValue(Avalonia.Automation.AutomationProperties.NameProperty));

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        RenderedShell.Drain();
        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.ThisFolder).Command.Execute(SearchScope.ThisFolder);
        Assert.Equal("Search", shell.Named<TextBox>("TitleSearch").PlaceholderText);
        Assert.Equal("Search, This folder", shell.Named<TextBox>("TitleSearch").GetValue(Avalonia.Automation.AutomationProperties.NameProperty));
        bar.Run("n");
        Assert.DoesNotContain(Assert.IsType<EntriesViewModel>(shell.Shell.Content).Rows, row => row.Title == "netflix");

        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.ThisVault).Command.Execute(SearchScope.ThisVault);
        Assert.Contains(Assert.IsType<EntriesViewModel>(shell.Shell.Content).Rows, row => row.Title == "netflix");

        bar.Clear();
        bar.OpenFilter();
        Assert.Contains(bar.FolderChoices, choice => choice.Label == "Work");
        bar.FormKind = SearchBarViewModel.KindChoices.Single(choice => choice.Value == "login");
        bar.FormTag = "work";
        bar.ApplyFilterCommand.Execute(null);
        RenderedShell.Drain();

        Assert.True(bar.IsFiltered);
        Assert.Equal("tag:work kind:login", bar.Query);
        Assert.Equal(["gitlab"], Assert.IsType<EntriesViewModel>(shell.Shell.Content).Rows.Select(row => row.Title));
        Assert.Contains("on", shell.Named<Button>("FilterButton").Classes);

        bar.Clear();
        Assert.False(bar.IsFiltered);
        _ = entries;
    });

    [Fact]
    public Task Each_search_is_suggested_once_and_Return_with_nothing_chosen_searches_what_is_typed() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-once-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        bar.Run("tag:work");
        bar.Clear();

        Find(shell);
        WindowInput.Type(shell.Window, "wor");
        RenderedShell.Drain();

        // The tag suggestion writes tag:work, so the recent search tag:work is not listed again beside it.
        Assert.Single(bar.Suggestions, row => string.Equals(row.Writes, "tag:work", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(bar.Suggestions, row => row.IsActive);

        Key(shell, PhysicalKey.Enter);
        Assert.Equal("wor", shell.Shell.Search);
    });

    [Fact]
    public Task The_scope_menu_marks_the_chosen_scope_with_one_check_and_closes_the_dropdown_while_it_is_open() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-scope-menu-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        var field = shell.Named<TextBox>("TitleSearch");
        var scope = shell.Named<Button>("Scope");
        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        RenderedShell.Drain();

        shell.Tap(shell.Named<Border>("Box"));
        Assert.True(bar.IsDropdownOpen);

        shell.Tap(scope);
        var menu = (MenuFlyout)scope.Flyout!;
        Assert.True(menu.IsOpen, "a press on the pill opened no menu");
        Assert.False(bar.IsDropdownOpen, "the dropdown stayed open under the scope menu");

        var rows = Menus.Rows(menu).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(MenuItemToggleType.None, row.ToggleType));
        Assert.Equal(["This vault"], bar.ScopeChoices.Where(choice => choice.Mark == "check").Select(choice => choice.Label));

        Menus.Choose(menu, rows.Single(row => Equals(row.Header, "This folder")));
        RenderedShell.Drain();
        Assert.Equal(SearchScope.ThisFolder, bar.Scope);
        Assert.True(field.IsFocused && bar.IsDropdownOpen, "the dropdown did not come back as the scope menu closed");
    });

    [Fact]
    public Task This_folder_looks_in_the_folder_and_every_folder_inside_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-subfolders-", vault =>
        {
            Seed(vault);
            vault.AddEntry(new VaultEntry { GroupPath = "Work/AWS", Title = "aws console", Username = "dan", Password = "a-secret" });
            vault.AddEntry(new VaultEntry { GroupPath = "Workshop", Title = "aws workshop", Username = "dan", Password = "s-secret" });
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        RenderedShell.Drain();
        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.ThisFolder).Command.Execute(SearchScope.ThisFolder);
        bar.Run("aws");

        Assert.Equal(["aws console"], Assert.IsType<EntriesViewModel>(shell.Shell.Content).Rows.Select(row => row.Title));
    });
    /// <summary>
    /// Typing lists at most ten suggestions in one list ranked by fit, each once, the search itself last; choosing a tag writes its term in
    /// place of the word being typed, and an item says why it matched.
    /// </summary>
    [Fact]
    public Task Suggestions_are_ranked_by_fit_at_most_ten_each_once_and_a_tag_writes_its_term_in_place_of_the_word_typed() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-ranked-", vault =>
        {
            Seed(vault);

            for (var at = 0; at < 12; at++)
            {
                vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = $"worker {at}", Password = "x" });
            }
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        Find(shell);
        WindowInput.Type(shell.Window, "wor");
        RenderedShell.Drain();
        var rows = bar.Suggestions.ToList();

        Assert.Equal(10, rows.Count);
        Assert.Equal(SuggestionKind.Search, rows[^1].Kind);
        Assert.Equal(rows.Count, rows.Select(row => (row.Kind, row.Text)).Distinct().Count());
        Assert.All(rows.Take(rows.Count - 1).Where(row => row.Kind == SuggestionKind.Item), row => Assert.StartsWith("wor", row.Text, StringComparison.Ordinal));

        // An item needs every word; a place is ranked by its name as an item by its title, and before an item it ties with.
        bar.Clear();
        WindowInput.Type(shell.Window, "deploy git");
        Assert.DoesNotContain(bar.Suggestions, row => row.Kind == SuggestionKind.Item);
        bar.Text = "gitl";
        RenderedShell.Drain();
        Assert.Equal(["gitlab", "gitl"], bar.Suggestions.Select(row => row.Text));
        bar.Text = "work";
        RenderedShell.Drain();
        var kinds = bar.Suggestions.Select(row => row.Kind).ToList();
        Assert.True(kinds.IndexOf(SuggestionKind.Folder) < kinds.IndexOf(SuggestionKind.Tag), string.Join(", ", kinds));
        bar.Text = "lab work";
        RenderedShell.Drain();
        var gitlab = bar.Suggestions.Single(row => row.Text == "gitlab");
        Assert.Equal("dan · tag work", gitlab.Detail);
        Assert.Equal([new TextSpan(10, 4)], gitlab.DetailMarks);

        bar.Text = "gitlab wor";
        RenderedShell.Drain();
        bar.ChooseCommand.Execute(bar.Suggestions.Single(row => row.Kind == SuggestionKind.Tag));
        RenderedShell.Drain();
        Assert.Equal("gitlab tag:work", shell.Shell.Search);
        Assert.Equal(["gitlab"], entries.Rows.Select(row => row.Title));
        Assert.Equal("gitlab tag:work", shell.Shell.RecentSearches[0]);
    });

    /// <summary>A results row marks each word's match, so a search of two words marks both.</summary>
    [Fact]
    public Task A_result_marks_each_word_found() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-marks-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        shell.Shell.SearchBar.Run("vpn work");
        RenderedShell.Drain();

        var row = Assert.Single(entries.Rows);
        Assert.Equal([new TextSpan(0, 4), new TextSpan(5, 3)], row.TitleMarks);
        var marked = shell.Window.GetVisualDescendants().OfType<MatchText>().First(text => text.Whole == "work vpn");
        Assert.Equal(2, marked.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Count(run => run.Text!.StartsWith(MatchText.Pad, StringComparison.Ordinal)));
    });

    [Fact]
    public Task An_item_found_only_by_its_folder_says_so_on_its_second_line_with_the_folder_marked() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-folder-reason-", vault =>
            vault.AddEntry(new VaultEntry { GroupPath = "Work/AWS", Title = "console", Username = "maya@acme.dev", Password = "c-secret" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        const string line = "maya@acme.dev · in Work / AWS";
        TextSpan[] awsMarked = [new(line.LastIndexOf("AWS", StringComparison.Ordinal), 3)];

        Find(shell);
        WindowInput.Type(shell.Window, "aws");
        RenderedShell.Drain();
        var suggestion = Assert.Single(bar.Suggestions.OfType<SearchSuggestion>(), row => row.Kind == SuggestionKind.Item);
        Assert.Equal(line, suggestion.Detail);
        Assert.Equal(awsMarked, suggestion.DetailMarks);

        bar.Run("aws");
        RenderedShell.Drain();
        var row = Assert.Single(entries.Rows);
        Assert.Equal(line, row.SecondLine);
        Assert.Equal(awsMarked, row.SecondLineMarks);

        // Found by its title too, the row names its username alone.
        bar.Run("console aws");
        RenderedShell.Drain();
        Assert.Equal("maya@acme.dev", Assert.Single(entries.Rows).SecondLine);
    });
}
