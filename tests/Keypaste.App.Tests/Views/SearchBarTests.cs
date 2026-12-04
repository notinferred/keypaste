using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.App.Controls;
using Keypaste.App.Navigation;
using Keypaste.App.Tests.Rendering;
using Keypaste.App.ViewModels;
using Keypaste.Core;
using Xunit;

namespace Keypaste.App.Tests.Views;

/// <summary>
/// The title bar's search: one element centred on the window, its scope pill its left end, with one ring round all of it drawn inside its
/// own bounds; a dropdown of at most three recent searches and three top items, used last then favorites, then of mixed suggestions with
/// the typed part bold; Return fills the list with Search results, Top then All, the match marked; Escape clears, then leaves; the scope
/// pill, the filter's panel in the dropdown's place, and Save search, which makes a smart group in the vault through Core.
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
    public Task The_bar_is_one_element_centred_on_the_window_and_focused_draws_one_ring_inside_its_own_bounds() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-ring-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var view = shell.Window.GetVisualDescendants().OfType<Keypaste.App.Views.SearchBarView>().Single();
        var box = shell.Named<Border>("Box");
        var ring = shell.Named<Border>("Ring");
        var field = shell.Named<TextBox>("TitleSearch");
        var scope = shell.Named<Button>("Scope");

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

        Find(shell);
        Assert.True(field.IsFocused);
        Assert.Contains("focused", shell.Named<Panel>("Bar").Classes);
        UntilRingShows(ring);

        // One ring, a 2px gap and 2px of accent round the whole bar, inside the control so nothing clips it.
        Assert.Equal(new CornerRadius(box.CornerRadius.TopLeft + 4), ring.CornerRadius);
        Assert.Equal(Bounds(shell, view), Bounds(shell, ring));
        Assert.Equal(drawn.Inflate(4), Bounds(shell, ring));
        Assert.True(Bounds(shell, shell.Named<Border>("TitleBar")).Contains(Bounds(shell, ring)), "the ring runs out of the title bar");
        Assert.Null(field.FocusAdorner);

        // The box draws no line of its own focused, and the field no border, fill or glow, so the ring is the only outline.
        Assert.Equal(default, box.BorderThickness);
        var border = field.GetVisualDescendants().OfType<Border>().First(part => part.Name == "PART_BorderElement");
        Assert.Equal(default, border.BorderThickness);
        Assert.True(border.Background is null || border.Background is Avalonia.Media.ISolidColorBrush { Color.A: 0 }, $"the field draws a fill of its own: {border.Background}");
        Assert.True(border.BoxShadow.Count == 0 || border.BoxShadow[0] is { Blur: 0, Spread: 0 }, "the field draws a glow of its own");
    });

    [Fact]
    public Task The_focused_bar_draws_its_ring_at_the_top_of_its_middle_where_a_clipped_ring_showed_only_its_corners() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-ring-drawn-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var ring = shell.Named<Border>("Ring");
        Find(shell);
        UntilRingShows(ring);

        Assert.True(shell.Window.TryFindResource("KpFocusRing", shell.Window.ActualThemeVariant, out var resource), "no KpFocusRing");
        var expected = resource switch
        {
            Avalonia.Media.ISolidColorBrush brush => brush.Color,
            Avalonia.Media.Color color => color,
            _ => throw new Xunit.Sdk.XunitException($"KpFocusRing is a {resource?.GetType().Name}"),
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
        var view = shell.Window.GetVisualDescendants().OfType<Keypaste.App.Views.SearchBarView>().Single();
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
        Assert.Equal(["Recent searches", "Top items"], bar.Suggestions.OfType<SuggestionHeading>().Select(heading => heading.Title));

        bar.ActCommand.Execute(rows.First(row => row.Text == "netflix"));
        Assert.Equal(["gitlab"], shell.Shell.RecentSearches);

        // Nothing of them reaches a file: app.toml holds no name searched for.
        var settings = Path.Combine(shell.Shell.Home!, "app.toml");
        Assert.True(!File.Exists(settings) || !File.ReadAllText(settings).Contains("gitlab", StringComparison.Ordinal), "a search was written to app.toml");

        // A lock forgets them: nothing is held for an unlock to show again.
        var model = shell.Shell;
        Assert.True(model.HoldsRecentSearches);
        shell.Session.Lock(Keypaste.App.Session.VaultLockReason.Manual);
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
    public Task Save_search_keeps_the_places_kind_and_refuses_what_one_smart_group_cannot_hold() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-save-place-", vault =>
        {
            Seed(vault);
            vault.AddEntry(new VaultEntry { Title = "visa", Username = "dan", Notes = "n", Password = "c-secret" });
            vault.AddTag(new EntryName(string.Empty, "visa"), "Credit Card");
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        var current = bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.CurrentFolder);

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<PlaceRow>().Single(row => row is { IsTop: false, Place: ItemPlace.Cards });
        current.Command.Execute(SearchScope.CurrentFolder);
        bar.Run("v");
        shell.Shell.BeginSaveSearch();
        Assert.Null(shell.Shell.SaveSearchProblem);
        shell.Shell.SaveSearchCommand.Execute(null);
        var saved = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups());
        Assert.Equal([new SmartCondition(SmartRule.SearchFinds, "v"), new SmartCondition(SmartRule.KindIs, "Card")], saved.Conditions);

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<PlaceRow>().Single(row => row is { IsTop: false, Place: ItemPlace.Logins });
        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.CurrentFolder).Command.Execute(SearchScope.CurrentFolder);
        bar.Run("w");
        shell.Shell.BeginSaveSearch();
        Assert.NotNull(shell.Shell.SaveSearchProblem);
        Assert.False(shell.Shell.SaveSearchCommand.CanExecute(null));

        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        bar.Run("w");
        shell.Shell.BeginSaveSearch();
        Assert.NotNull(shell.Shell.SaveSearchProblem);
        Assert.False(shell.Shell.SaveSearchCommand.CanExecute(null));
        Assert.Single(shell.Session.Unlocked!.ReadSmartGroups());
    });

    [Fact]
    public Task The_filter_offers_every_kind_and_the_bar_shows_no_keycap_its_field_naming_the_chord_in_its_tooltip() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-kinds-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        Assert.Equal(SmartGroups.Kinds, shell.Shell.SearchBar.FilterKinds.Where(chip => chip.Kind.Length > 0).Select(chip => chip.Kind));

        var view = shell.Window.GetVisualDescendants().OfType<Keypaste.App.Views.SearchBarView>().Single();
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("kc"));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == ShellViewModel.SearchShortcut);
        Assert.Contains(ShellViewModel.SearchShortcut, Assert.IsType<string>(ToolTip.GetTip(shell.Named<TextBox>("TitleSearch"))), StringComparison.Ordinal);
    });

    private static Popup OpenFilterPanel(RenderedShell shell)
    {
        shell.Tap(shell.Named<Button>("FilterButton"));
        RenderedShell.Drain();
        var panel = shell.Named<Popup>("FilterPopup");
        Assert.True(panel.IsOpen, "the filter button opened no panel");
        return panel;
    }

    [Fact]
    public Task The_filter_opens_a_panel_under_the_bar_at_its_width_in_the_dropdowns_place_and_Escape_gives_the_field_back() => HeadlessSession.On(async () =>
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
        Assert.False(bar.IsDropdownOpen, "the dropdown stayed open under the filter's panel");
        await Session.ClosingTheMainWindowTests.Until(() => !dropdown.IsOpen);

        shell.Frame();
        var box = Bounds(shell, shell.Named<Border>("Box"));
        var drawn = Bounds(shell, shell.Named<Border>("FilterPanel"));
        Assert.Equal(box.Width, drawn.Width, 1);
        Assert.Equal(box.Left, drawn.Left, 1);
        Assert.True(drawn.Top >= box.Bottom && drawn.Top - box.Bottom <= 8, $"the panel ({drawn}) is not attached under the bar ({box})");

        // Kind, tag, folder, website, field and expiry, each with its label at the left; Save search, Clear and Search below.
        var labels = shell.Named<Grid>("FilterRows").Children.OfType<TextBlock>().Select(label => label.Text).ToList();
        Assert.Equal(["Kind is", "Tag is", "Folder is", "Website contains", "Has field", "Expires within (days)"], labels);
        var save = Bounds(shell, shell.Named<Button>("SaveFilter"));
        var clear = Bounds(shell, shell.Named<Button>("ClearFilter"));
        var search = Bounds(shell, shell.Named<Button>("ApplyFilter"));
        Assert.True(save.Right < clear.Left && clear.Right < search.Left, "the footer is not Save search, then Clear and Search");
        Assert.Contains("primary", shell.Named<Button>("ApplyFilter").Classes);

        Key(shell, PhysicalKey.Escape);
        Assert.False(bar.IsFilterOpen);
        Assert.False(panel.IsOpen);
        Assert.True(field.IsFocused, "Escape in the panel left the field without the keyboard");

        // Focusing the field closes the panel; it and the dropdown are never open together.
        OpenFilterPanel(shell);
        field.Focus();
        RenderedShell.Drain();
        Assert.False(bar.IsFilterOpen);
        Assert.True(bar.IsDropdownOpen);
    });

    [Fact]
    public Task The_filters_website_contains_narrows_by_a_website_condition() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-website-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        OpenFilterPanel(shell);
        shell.Named<TextBox>("FilterWebsite").Text = "workday";
        bar.ApplyFilterCommand.Execute(null);
        RenderedShell.Drain();

        Assert.Equal([new SmartCondition(SmartRule.WebsiteContains, "workday")], bar.Filter);
        Assert.Equal(["website contains workday"], bar.FilterChips);
        Assert.Equal(["workday"], entries.Rows.Select(row => row.Title));
        Assert.False(bar.IsFilterOpen);
    });

    [Fact]
    public Task The_filters_Save_search_keeps_its_conditions_and_anything_typed_as_a_smart_group_even_with_nothing_typed() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-save-filter-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        OpenFilterPanel(shell);
        bar.FilterTag = "work";
        bar.SaveFilterCommand.Execute(null);
        RenderedShell.Drain();

        var saved = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups());
        Assert.Equal([new SmartCondition(SmartRule.TagIs, "work")], saved.Conditions);
        Assert.Equal("#work", saved.Name);
        Assert.Contains(shell.Shell.SidebarRows.OfType<SmartGroupRow>(), row => row.Group.Id == saved.Id);

        bar.Clear();
        bar.Text = "git";
        OpenFilterPanel(shell);
        bar.FilterKinds.Single(chip => chip.Kind == "Login").ChooseCommand.Execute(null);
        bar.SaveFilterCommand.Execute(null);
        RenderedShell.Drain();

        var typed = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups(), group => group.Id != saved.Id);
        Assert.Equal([new SmartCondition(SmartRule.SearchFinds, "git"), new SmartCondition(SmartRule.KindIs, "Login")], typed.Conditions);
        Assert.Equal("git", typed.Name);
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
        Assert.All(rows.Where(row => row.Kind == SuggestionKind.Item && row.Text.Contains("wor", StringComparison.Ordinal)), row => Assert.Equal("wor", row.Match, ignoreCase: true));
        Assert.Contains(rows, row => row.Kind == SuggestionKind.Folder && row.Text == "Work");
        Assert.Contains(rows, row => row.Kind == SuggestionKind.Tag && row.Text == "tag:work");
        Assert.Contains(rows, row => row.Kind == SuggestionKind.Website && row.Text.Contains("workday", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.IsActive);

        Key(shell, PhysicalKey.ArrowDown);
        Assert.True(rows[0].IsActive);
        Key(shell, PhysicalKey.ArrowDown);
        Assert.True(rows[1].IsActive);
        Key(shell, PhysicalKey.ArrowUp);
        Key(shell, PhysicalKey.ArrowUp);
        Assert.True(rows[^1].IsActive);

        // Return on a tag searches for it whole.
        while (!bar.Suggestions.OfType<SearchSuggestion>().Single(row => row.IsActive).Text.StartsWith("tag:", StringComparison.Ordinal))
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
    public Task A_search_lists_Top_results_then_All_results_marked_in_yellow_and_Save_search_makes_a_smart_group() => HeadlessSession.On(() =>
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

        var marked = shell.Window.GetVisualDescendants().OfType<MatchText>().First(text => text.Whole == "workday");
        var run = Assert.IsType<Avalonia.Controls.Documents.Run>(marked.Inlines![1]);
        Assert.Equal("w", run.Text);
        Assert.Contains(Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(run.Background).Color.ToString(), new[] { "#ffffe066", "#ffe8c547" });

        Assert.True(shell.Shell.ShowsSaveSearch);
        Assert.True(shell.Named<Button>("SaveSearch").IsEffectivelyVisible);
        shell.Shell.BeginSaveSearch();
        shell.Shell.SaveSearchName = "Everything w";
        shell.Shell.SaveSearchCommand.Execute(null);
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
        Assert.Equal(["Current folder", "This vault", "All vaults"], bar.ScopeChoices.Select(choice => choice.Label));
        Assert.Equal("Search scope: This vault", shell.Named<Button>("Scope").GetValue(Avalonia.Automation.AutomationProperties.NameProperty));

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        RenderedShell.Drain();
        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.CurrentFolder).Command.Execute(SearchScope.CurrentFolder);
        Assert.Equal("Search Work", bar.Placeholder);
        bar.Run("n");
        Assert.DoesNotContain(Assert.IsType<EntriesViewModel>(shell.Shell.Content).Rows, row => row.Title == "netflix");

        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.ThisVault).Command.Execute(SearchScope.ThisVault);
        Assert.Contains(Assert.IsType<EntriesViewModel>(shell.Shell.Content).Rows, row => row.Title == "netflix");

        bar.OpenFilter();
        Assert.Contains("work", bar.FilterTags);
        Assert.Contains("Work", bar.FilterFolders);
        bar.FilterKinds.Single(chip => chip.Kind == "Login").ChooseCommand.Execute(null);
        bar.FilterTag = "work";
        bar.ApplyFilterCommand.Execute(null);
        RenderedShell.Drain();

        Assert.True(bar.IsFiltered);
        Assert.Equal(["Login", "#work"], bar.FilterChips);
        Assert.Equal(["gitlab"], Assert.IsType<EntriesViewModel>(shell.Shell.Content).Rows.Select(row => row.Title));
        Assert.Contains("on", shell.Named<Button>("FilterButton").Classes);

        bar.ClearFilterCommand.Execute(null);
        Assert.False(bar.IsFiltered);
        _ = entries;
    });
}
