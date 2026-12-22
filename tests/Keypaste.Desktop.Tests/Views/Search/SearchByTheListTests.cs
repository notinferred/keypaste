using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Search;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Search;

/// <summary>The app's one search, centred in the title bar over Items, what the list's header names, and a pane that shows only what the list does.</summary>
[Trait("Level", "UI")]
public sealed class SearchByTheListTests
{

    private static readonly RawInputModifiers _command =
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static void SeedWithAPassword(Core.Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "box", Username = "ops", Password = "a password", GroupPath = "servers" });
    }

    private static void Seed(Core.Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "box", Username = "ops", GroupPath = "servers" });
        vault.AddEntry(new VaultEntry { Title = "spare", GroupPath = "other" });
    }

    private static void Find(RenderedShell shell)
    {
        shell.Window.KeyPressQwerty(PhysicalKey.F, _command);
        shell.Window.KeyReleaseQwerty(PhysicalKey.F, _command);
        RenderedShell.Drain();
    }

    private static Rect Bounds(RenderedShell shell, Control control) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(shell.Window)!.Value);

    [Fact]
    public Task Return_in_the_title_bars_search_fills_the_list_with_what_it_finds() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-header-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var search = shell.Named<TextBox>("TitleSearch");

        // The placeholder names how many items the vault holds, as "Search 341 items" does.
        Assert.Equal($"Search {shell.Shell.VaultInView.CountOf(ItemPlace.All)} items", search.PlaceholderText);
        Assert.Equal("Search, This vault", AutomationProperties.GetName(search));
        Assert.Contains(search, shell.Named<Border>("TitleBar").GetVisualDescendants());
        Assert.DoesNotContain(shell.Named<Border>("ListColumn").GetVisualDescendants(), control => control is TextBox);
        Assert.True(Bounds(shell, search).Bottom <= Bounds(shell, shell.Named<TextBlock>("ListTitle")).Top);
        Assert.Contains(ShellViewModel.SearchShortcut, Assert.IsType<string>(ToolTip.GetTip(search)), StringComparison.Ordinal);

        // Typing suggests; Return searches, filling the list (DESIGN, Search).
        Find(shell);
        WindowInput.Type(shell.Window, "box");
        RenderedShell.Drain();
        Assert.Contains(entries.Rows, row => row.Title == "spare");

        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Equal("box", search.Text);
        Assert.Equal(["box"], entries.Rows.Select(row => row.Title));
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task Choosing_a_folder_or_All_items_clears_search_even_on_the_current_row(bool folder, bool again) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-place-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var nav = shell.Named<ListBox>("Nav");
        var servers = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "servers");
        var all = shell.Shell.SidebarRows.OfType<PlaceRow>().Single(row => row.Place == ItemPlace.All);
        if (folder == again)
        {
            shell.Shell.SelectedSidebarRow = servers;
        }

        var bar = shell.Shell.SearchBar;
        bar.Run("title:spare");
        shell.Frame();
        Assert.True(bar.IsFiltered);
        Assert.Equal(["spare"], entries.Rows.Select(row => row.Title));

        object destination = folder ? servers : all;
        shell.Tap(Assert.IsType<ListBoxItem>(nav.ContainerFromItem(destination)));

        Assert.Equal(destination, shell.Shell.SelectedSidebarRow);
        Assert.False(bar.HasSearch);
        Assert.Empty(shell.Shell.Search);
        Assert.Empty(entries.Search);
        Assert.Equal(string.Empty, shell.Named<TextBox>("TitleSearch").Text);
        Assert.DoesNotContain("on", shell.Named<Button>("FilterButton").Classes);
        Assert.Contains(entries.Rows, row => row.Title == "box");
        Assert.Equal(!folder, entries.Rows.Any(row => row.Title == "spare"));
    });

    [Fact]
    public Task Choosing_a_folder_clears_words_still_being_typed() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-typing-", Seed);
        Find(shell);
        WindowInput.Type(shell.Window, "spare");
        shell.Frame();
        var bar = shell.Shell.SearchBar;
        Assert.Equal("spare", bar.Text);
        Assert.False(bar.IsSearching);

        var nav = shell.Named<ListBox>("Nav");
        var servers = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "servers");
        shell.Tap(Assert.IsType<ListBoxItem>(nav.ContainerFromItem(servers)));

        Assert.Equal(servers, shell.Shell.SelectedSidebarRow);
        Assert.Empty(bar.Text);
        Assert.False(bar.IsDropdownOpen);
    });

    [Fact]
    public Task All_items_leaves_an_all_vaults_search_without_changing_its_scope() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-vaults-", secondVault: "second");
        var bar = shell.Shell.SearchBar;
        var vault = shell.Shell.VaultInView;
        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        bar.Run("github");
        shell.Frame();
        Assert.True(shell.Shell.EntriesInView!.ListsSeveralVaults);

        var nav = shell.Named<ListBox>("Nav");
        shell.Tap(Assert.IsType<ListBoxItem>(nav.ContainerFromItem(shell.Shell.SelectedSidebarRow!)));

        Assert.False(bar.HasSearch);
        Assert.Equal(SearchScope.AllVaults, bar.Scope);
        Assert.Same(vault, shell.Shell.VaultInView);
        Assert.False(shell.Shell.EntriesInView!.ListsSeveralVaults);
        Assert.Contains("github", shell.Shell.RecentSearches);
    });

    [Fact]
    public Task The_header_says_All_items_or_the_group_and_only_the_status_names_the_file() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-title-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var title = shell.Named<TextBlock>("ListTitle");

        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        entries.Detail!.EditCommand.Press();
        entries.Detail.CancelCommand.Press();
        RenderedShell.Drain();

        Assert.Equal("All items", title.Text);
        Assert.Equal(entries.Rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), shell.Named<TextBlock>("ListCount").Text);
        Assert.Equal("vault", shell.Named<TextBlock>("VaultTitle").Text);

        // The title, its count and the order menu share one line in the 44 px header; the sidebar's heading names the vault.
        var line = Bounds(shell, title).Center.Y;
        Assert.All(new Control[] { shell.Named<TextBlock>("ListCount"), shell.Named<Button>("SortMenu") }, control => Assert.Equal(line, Bounds(shell, control).Center.Y, 0.5));
        Assert.Equal(WindowChrome.TitleBarHeight + (WindowChrome.TitleBarHeight / 2), line, 1.0);
        Assert.False(shell.Named<TextBlock>("VaultSaveState").IsEffectivelyVisible, "a saved vault says nothing of it");
        Assert.Contains(shell.Session.VaultPath!, shell.Shell.VaultStatusDetail, StringComparison.Ordinal);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), block => block.IsEffectivelyVisible && block.Text?.Contains("vault.kdbx", StringComparison.Ordinal) == true);
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public Task Find_reaches_the_field_from_any_place(int place) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-find-", Seed);
        shell.Shell.GoTo(place);
        RenderedShell.Drain();

        Find(shell);

        Assert.Equal(DestinationKind.Entries, shell.Shell.Current.Kind);
        Assert.True(shell.Named<TextBox>("TitleSearch").IsFocused);
    });

    [Fact]
    public Task Find_reaches_the_field_in_the_narrowest_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-narrow-", Seed);
        shell.Window.Width = WindowChrome.MinimumWidth;
        RenderedShell.Drain();
        Assert.True(shell.Shell.ShowsRail);

        Find(shell);

        Assert.True(shell.Named<TextBox>("TitleSearch").IsFocused);
        Assert.True(shell.Named<SearchBarView>("SearchBar").Bounds.Width > 0);
    });

    [Fact]
    public Task The_searchs_tooltip_names_a_chord_Find_answers() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-keycap-", Seed);

        Assert.Equal($"Search, {(OperatingSystem.IsMacOS() ? "⌘F" : "Ctrl F")}", ToolTip.GetTip(shell.Named<TextBox>("TitleSearch")));
    });

    [Fact]
    public Task A_search_that_hides_the_chosen_item_chooses_its_first_match_and_one_with_none_clears_the_pane() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-hides-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        var pane = entries.Detail;
        shell.Shell.Search = "bo";
        Assert.Same(pane, entries.Detail);
        Assert.Equal("box", entries.Selected?.Title);

        shell.Shell.Search = "spare";
        Assert.Equal("spare", entries.Selected?.Title);
        Assert.Equal("spare", entries.Detail?.Title);

        shell.Shell.Search = "nothing-matches";
        Assert.Null(entries.Detail);
        Assert.Null(entries.Selected);

        shell.Shell.Search = string.Empty;
        Assert.Null(entries.Detail);
    });

    [Fact]
    public Task Down_Up_and_Return_in_the_search_choose_through_the_matches_with_the_keyboard_kept_there() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-arrows-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "box", Username = "ops", GroupPath = "servers" });
            vault.AddEntry(new VaultEntry { Title = "crate", Username = "ops", GroupPath = "servers" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var search = shell.Named<TextBox>("TitleSearch");

        void Press(PhysicalKey key)
        {
            shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        Find(shell);
        WindowInput.Type(shell.Window, "ops");
        RenderedShell.Drain();
        Assert.Null(entries.Selected);

        Press(PhysicalKey.Enter);
        Assert.Equal(entries.Rows[0], entries.Selected);
        Assert.True(search.IsFocused, "Return took the keyboard out of the search");

        Press(PhysicalKey.ArrowDown);
        Assert.Equal(entries.Rows[1], entries.Selected);
        Press(PhysicalKey.ArrowDown);
        Assert.Equal(entries.Rows[1], entries.Selected);
        Press(PhysicalKey.ArrowUp);
        Assert.Equal(entries.Rows[0], entries.Selected);
        Assert.Equal(entries.Selected?.Title, entries.Detail?.Title);
        Assert.True(search.IsFocused, "the arrows took the keyboard out of the search");

        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.Enter);
        Assert.Equal(entries.Rows[1], entries.Selected);
        Assert.Equal("ops", search.Text);
    });

    [Fact]
    public Task The_list_keeps_a_row_selected_while_it_stays_listed() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-list-selection-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "box", Username = "ops", GroupPath = "servers" });
            vault.AddEntry(new VaultEntry { Title = "crate", Username = "ops", GroupPath = "servers" });
            vault.AddEntry(new VaultEntry { Title = "spare", GroupPath = "other" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var list = shell.Named<ListBox>("Rows");

        void AssertListSelects(string title, string at)
        {
            RenderedShell.Drain();
            Assert.Equal(title, entries.Selected?.Title);
            Assert.True(ReferenceEquals(entries.Selected, list.SelectedItem), $"the list selects {(list.SelectedItem as EntryRow)?.Title ?? "nothing"} {at}, the pane {title}");
            var row = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromItem(list.SelectedItem!));
            Assert.True(row.IsSelected, $"the row is not drawn selected {at}");
        }

        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        AssertListSelects("box", "as chosen");

        shell.Shell.Search = "b";
        AssertListSelects("box", "narrowing to a title");
        shell.Shell.Search = "bo";
        AssertListSelects("box", "narrowing again");
        shell.Shell.Search = "b";
        AssertListSelects("box", "widening");
        shell.Shell.Search = string.Empty;
        AssertListSelects("box", "clearing the search");
        shell.Shell.Search = "ops";
        AssertListSelects("box", "matching another field");

        shell.Shell.Search = string.Empty;
        AssertListSelects("box", "clearing the search again");

        shell.Shell.Search = "ops";
        AssertListSelects("box", "before the keyboard");
        list.ContainerFromItem(list.SelectedItem!)!.Focus(NavigationMethod.Directional);
        shell.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        AssertListSelects("crate", "after the Down key");

        // A form's draft that moving would lose asks first, and Keep holds the row.
        var pane = entries.Detail!;
        entries.Detail!.BeginSetTotpCommand.Press();
        entries.Detail.NewTotp.Type('t');
        RenderedShell.Drain();
        list.SelectedItem = entries.Rows.Single(row => row.Title == "box");
        RenderedShell.Drain();
        Assert.True(shell.Shell.HasDiscardPrompt);
        shell.Shell.KeepDraftCommand.Press();
        AssertListSelects("crate", "after Cancel on the question");
        Assert.Same(pane, entries.Detail);
        Assert.True(entries.Detail.NewTotp.HasValue, "Keep lost the draft");
    });

    /// <summary>
    /// A group or a search asks first about an Edit's changes or a form's draft it would lose, such as a one-time code being set up, Keep
    /// holding it and Discard rebuilding the list.
    /// </summary>
    [Fact]
    public Task A_search_or_a_group_asks_before_it_loses_a_draft_in_the_pane() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-draft-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        entries.Detail!.EditCommand.Press();
        entries.Detail.DraftUsername = "half typed";
        RenderedShell.Drain();

        shell.Named<ListBox>("Nav").SelectedItem = shell.Shell.Place(ItemPlace.Trash);
        shell.Settle();
        Assert.True(shell.Shell.HasDiscardPrompt, "a group left an Edit's changes without asking");
        shell.Shell.ConfirmDiscardCommand.Press();
        shell.Settle();
        Assert.NotEqual("half typed", shell.Session.Unlocked!.Find(new EntryName("servers", "box"))!.Username);

        entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        RenderedShell.Drain();
        entries.Detail!.BeginSetTotpCommand.Press();
        entries.Detail.NewTotp.Type('t');
        RenderedShell.Drain();

        shell.Named<ListBox>("Nav").SelectedItem = shell.Shell.Place(ItemPlace.Trash);
        RenderedShell.Drain();
        Assert.True(shell.Shell.HasDiscardPrompt);
        shell.Shell.KeepDraftCommand.Press();
        RenderedShell.Drain();
        Assert.True(entries.Detail!.NewTotp.HasValue, "Keep lost the draft");

        shell.Shell.Search = "s";
        RenderedShell.Drain();
        Assert.True(shell.Shell.HasDiscardPrompt);
        shell.Shell.ConfirmDiscardCommand.Press();
        RenderedShell.Drain();
        var rebuilt = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal("s", rebuilt.Search);
        Assert.Null(rebuilt.Detail);
    });

    [Fact]
    public Task A_search_keeps_history_open_beside_the_list_and_closes_an_empty_new_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-whole-view-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        entries.Detail!.History.ToggleCommand.Press();
        shell.Shell.Search = "box";
        Assert.True(entries.Detail!.History.IsOpen);
        shell.Shell.Search = string.Empty;

        entries.BeginAddCommand.Press();
        shell.Shell.Search = "box";
        Assert.Null(entries.NewItem);
    });

    [Fact]
    public Task A_save_that_takes_the_item_out_of_the_result_keeps_it_listed_with_its_pane() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-pin-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.Search = "ops";
        entries.Selected = entries.Rows.Single(row => row.Title == "box");

        entries.Detail!.EditCommand.Press();
        entries.Detail.DraftUsername = "nobody";
        entries.Detail.SaveCommand.Press();
        RenderedShell.Drain();

        Assert.Equal("box", entries.Selected?.Title);
        Assert.NotNull(entries.Detail);
        Assert.Null(entries.Error);

        shell.Shell.Search = "opsx";
        Assert.Null(entries.Detail);
    });

    [Fact]
    public Task A_long_file_name_gives_way_in_the_sidebar_and_its_path_is_the_tooltip() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-long-file-", Seed, new string('n', 150) + ".kdbx", secondVault: "acme");
        shell.Window.Width = 1000;
        shell.Frame();

        shell.Window.Width = 1280;
        shell.Frame();
        var vault = shell.Named<TextBlock>("VaultTitle");

        Assert.True(vault.TextLayout.TextLines[0].HasCollapsed);
        Assert.True(Bounds(shell, vault).Right <= WindowChrome.SidebarWidth);
        Assert.Equal(shell.Session.VaultPath, ToolTip.GetTip(shell.Named<Button>("VaultHeading")));
        Assert.True(Bounds(shell, shell.Named<Button>("LockButton")).Right <= 1280);
    });

    [Fact]
    public Task An_open_item_holds_no_accent_and_New_stays_quiet() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-amber-", SeedWithAPassword);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var add = shell.Named<Button>("NewButton");
        shell.Frame();
        Assert.DoesNotContain("primary", add.Classes);
        AccentElements.AssertOne(shell.Window, null, "Items at rest");
        var barAtRest = Bounds(shell, shell.Named<TextBox>("TitleSearch"));

        Find(shell);
        shell.Frame();
        AccentElements.AssertOne(shell.Window, null, "the search focused");

        // The field keeps its place and width as it takes the keyboard.
        Assert.Equal(barAtRest, Bounds(shell, shell.Named<TextBox>("TitleSearch")));

        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        RenderedShell.Drain();
        shell.Frame();
        // As Passwords draws an item, its actions are quiet: no filled button competes with the values.
        Assert.DoesNotContain(shell.Named<StackPanel>("ItemToolbar").GetVisualDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && button.Classes.Contains("primary"));
        AccentElements.AssertOne(shell.Window, null, "an open item");
        Assert.DoesNotContain("primary", add.Classes);
    });
}
