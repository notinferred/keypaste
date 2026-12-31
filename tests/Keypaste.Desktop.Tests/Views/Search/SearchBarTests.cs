using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Items;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Search;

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
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "workday", Username = "sam@acme.test", Password = "w-secret", Url = "https://acme.workday.com" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "work vpn", Username = "sam.rivera", Password = "v-secret" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "wordpress admin", Username = "editor@acme.dev", Password = "p-secret" });
        vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "gitlab", Username = "sam", Password = "g-secret" });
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

    // The saved search editor's Save, once its write has landed.
    private static void SaveInEditor(RenderedShell shell)
    {
        var editor = Assert.IsType<SmartGroupEditor>(shell.Shell.SmartGroupEditor);
        editor.SaveCommand.Execute(null);
        Eventually.Holds(
            () =>
            {
                RenderedShell.Drain();
                return shell.Shell.SmartGroupEditor is null;
            },
            TimeSpan.FromSeconds(20),
            "the saved search editor never closed on Save");
    }

    // The field's edit-line, an inset shadow under the whole field rather than a border.
    private static bool EditLine(Border box) => box.BoxShadow.Count > 0 && box.BoxShadow[0].IsInset;

    // The title bar's search field, and a part of its template by name: PART_BorderElement its box, PART_Ring Tab's ring, PART_Clear its ×, PART_Hint its shortcut.
    private static Keypaste.Desktop.Controls.SearchField Field(RenderedShell shell) => shell.Named<Keypaste.Desktop.Controls.SearchField>("TitleSearch");

    private static T Part<T>(RenderedShell shell, string name)
        where T : Control => Field(shell).GetVisualDescendants().OfType<T>().Single(part => part.Name == name);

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

    /// <summary>
    /// The title bar's search: search-width at the window's centre, 30 high on the control fill at rest with the icon, "Search 4 items" and the
    /// shortcut; holding the keyboard, the accent's edit line under it and no fill.
    /// </summary>
    [Fact]
    public Task At_rest_the_field_is_filled_and_centred_on_the_window_with_the_count_and_the_shortcut() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-rest-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var box = Part<Border>(shell, "PART_BorderElement");

        var drawn = Bounds(shell, box);
        Assert.Equal(shell.Window.Bounds.Width / 2, drawn.Center.X, 1);
        Assert.Equal(Keypaste.Desktop.Views.Shell.WindowChrome.SearchWidth, drawn.Width, 1);
        Assert.Equal(30, drawn.Height, 1);
        Assert.Equal(1, Part<TextBlock>(shell, "PART_Hint").Opacity);
        Assert.Equal(Keypaste.Desktop.Resources.UseText.SearchItems(shell.Shell.VaultInView.CountOf(ItemPlace.All)), Field(shell).PlaceholderText);
        Assert.Equal(SearchBarViewModel.ShortcutHint, Part<TextBlock>(shell, "PART_Hint").Text);
        Assert.Equal(drawn.Right - 10, Bounds(shell, Part<TextBlock>(shell, "PART_Hint")).Right, 1);
        Assert.True(shell.Window.TryFindResource("KpFillControl", shell.Window.ActualThemeVariant, out var control), "no KpFillControl");
        Assert.Equal(((Avalonia.Media.ISolidColorBrush)control!).Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(box.Background).Color);
        Assert.Equal(new CornerRadius(7), box.CornerRadius);
        Assert.Equal(default, box.BorderThickness);
        var ends = Part<Avalonia.Controls.Presenters.ContentPresenter>(shell, "PART_InnerRightContent");
        Assert.Equal(0, ends.Opacity);
        Assert.False(ends.IsHitTestVisible, "the filter takes a press while hidden at rest");
        Assert.False(shell.Named<Button>("Scope").IsVisible, "the scope shows with nothing to choose");
        Assert.False(Part<Button>(shell, "PART_Clear").IsVisible, "× shows with nothing to clear");

        // A click gives the field the keyboard: the edit line, the same width, no ring.
        shell.Tap(box);
        Assert.True(shell.Named<TextBox>("TitleSearch").IsFocused, "a click on the bar at rest left the field without the keyboard");
        Assert.Equal(drawn, Bounds(shell, box));
        Assert.True(EditLine(box), "no edit line under the field");
        Assert.True(box.Background is null || box.Background is Avalonia.Media.ISolidColorBrush { Color.A: 0 }, $"the field keeps its fill while typing: {box.Background}");
        Assert.Equal(0, Part<Border>(shell, "PART_Ring").Opacity);

        // Once the field lets go of a search it shows, the edit line goes and the × stays (A13's results); no line says what Esc does.
        shell.Shell.SearchBar.Run("wor");
        shell.Window.FocusManager!.Focus(null);
        RenderedShell.Drain();
        Assert.False(EditLine(box), "the edit line stayed once the field let go");
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "Esc clears");
        Assert.True(Part<Button>(shell, "PART_Clear").IsEffectivelyVisible);

        shell.Shell.SearchBar.Clear();
        RenderedShell.Drain();
        Assert.False(EditLine(box), "an edit line with nothing searched");
    });

    /// <summary>Clear search in an empty list's place leaves with that list, so the keyboard goes to the list it brings back rather than to nothing.</summary>
    [Fact]
    public Task Clear_search_from_the_empty_list_gives_the_keyboard_to_the_list() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-clear-empty-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SearchBar.Run("no-such-item");
        RenderedShell.Drain();
        var clear = shell.Named<Button>("ClearSearch");
        Assert.True(clear.IsEffectivelyVisible);

        clear.Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Key(shell, PhysicalKey.Space);
        RenderedShell.Drain();

        Assert.False(shell.Shell.SearchBar.HasSearch);
        var focused = shell.Window.FocusManager?.GetFocusedElement() as Visual;
        Assert.True(focused is not null && focused.GetSelfAndVisualAncestors().Contains(shell.Named<ListBox>("Rows")), $"the keyboard went to {focused}");
    });

    /// <summary>A search that found nothing here offers every open vault first, and clearing once they are all searched (403); it shows 0 and no menu to narrow nothing.</summary>
    [Fact]
    public Task A_search_that_finds_nothing_offers_every_open_vault_then_clearing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-widen-", Seed, secondVault: "acme");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SearchBar.Run("no-such-item");
        RenderedShell.Drain();

        Assert.Equal((true, false), (shell.Named<Button>("SearchEveryVault").IsEffectivelyVisible, shell.Named<Button>("ClearSearch").IsEffectivelyVisible));
        Assert.Equal(("0", false), (entries.ListCount, shell.Named<Button>("KindMenu").IsEffectivelyVisible));

        shell.Tap(shell.Named<Button>("SearchEveryVault"));
        RenderedShell.Drain();
        Assert.Equal((SearchScope.AllVaults, "no-such-item"), (shell.Shell.SearchBar.Scope, shell.Shell.SearchBar.Query));
        Assert.Equal((false, true), (shell.Named<Button>("SearchEveryVault").IsEffectivelyVisible, shell.Named<Button>("ClearSearch").IsEffectivelyVisible));

        shell.Tap(shell.Named<Button>("ClearSearch"));
        RenderedShell.Drain();
        Assert.True(shell.Named<Button>("KindMenu").IsEffectivelyVisible);
    });

    /// <summary>Pressed from the keyboard the offer goes, so the keyboard goes to what the wider search found, to its item's Back where one pane shows, or to Clear search when it found nothing.</summary>
    [Theory]
    [InlineData("example", 1280)]
    [InlineData("example", 560)]
    [InlineData("no-such-item", 1280)]
    public Task Searching_every_vault_from_the_keyboard_leaves_it_on_the_list(string query, double width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-widen-keys-", secondVault: "acme");
        shell.Window.Width = width;
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SearchBar.Run(query);
        RenderedShell.Drain();
        var offer = shell.Named<Button>("SearchEveryVault");
        Assert.True(offer.Focus(NavigationMethod.Tab));

        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Equal((SearchScope.AllVaults, false), (shell.Shell.SearchBar.Scope, offer.IsEffectivelyVisible));
        var focused = Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.True(focused.IsEffectivelyVisible);
        Assert.Equal(
            query == "no-such-item" ? "ClearSearch" : width < 600 ? "BackToList" : "example",
            focused is ListBoxItem { DataContext: EntryRow row } ? row.Title : focused.Name);
    });

    /// <summary>The offer goes with the only other open vault, so the keyboard it held goes to Clear search, which takes its place.</summary>
    [Fact]
    public Task The_offer_of_every_vault_goes_with_the_only_other_vault() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-widen-lock-", secondVault: "acme");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SearchBar.Run("no-such-item");
        RenderedShell.Drain();
        Assert.True(shell.Named<Button>("SearchEveryVault").Focus(NavigationMethod.Tab));

        shell.Shell.CloseVault(shell.Shell.Account.Vaults.Single(vault => vault.Title == "acme"));
        RenderedShell.Drain();

        Assert.False(shell.Named<Button>("SearchEveryVault").IsEffectivelyVisible);
        Assert.Same(shell.Named<Button>("ClearSearch"), shell.Window.FocusManager!.GetFocusedElement());
    });

    /// <summary>The window's hidden live text keeps no name of an item whose vault has gone, once the field is left.</summary>
    [Fact]
    public Task The_live_text_lets_go_of_a_gone_vaults_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-live-", secondVault: "acme");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        shell.Named<TextBox>(ShellView.SearchName).Focus();
        bar.Text = "example";
        bar.MoveActive(1);
        RenderedShell.Drain();
        var live = shell.Window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Classes.Contains("live"));
        Assert.Contains("example", live.Text, StringComparison.Ordinal);

        shell.Named<Button>("SortMenu").Focus();
        RenderedShell.Drain();
        Assert.False(bar.IsFocused);
        Assert.Contains("example", live.Text, StringComparison.Ordinal);
        shell.Shell.CloseVault(shell.Shell.Account.Vaults.Single(vault => vault.Title == "acme"));
        RenderedShell.Drain();
        Assert.DoesNotContain("example", live.Text ?? string.Empty, StringComparison.Ordinal);
    });

    /// <summary>
    /// The vault in view locks under a search's results with one of its items open: nothing of that vault is left in the window, what is
    /// typed goes on into the search and never into a password, and the unlock form takes the keyboard once the search is cleared.
    /// </summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task Results_outlast_the_lock_of_the_vault_in_view_and_keep_the_keyboard(int width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-lock-", vault => vault.AddEntry(new VaultEntry { Title = "exam-open", Username = "maya", Password = "o-secret" }), fileName: "personal.kdbx", secondVault: "acme", seedSecond: vault => vault.AddEntry(new VaultEntry { Title = "exam-gone", Username = "gone-user", Password = "l-secret" }));
        shell.Window.Width = width;
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.ShowVaultFromMenuCommand.Execute(shell.Shell.VaultMenuRows.Single(row => row.Title == "acme"));
        var bar = shell.Shell.SearchBar;
        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        var field = shell.Named<TextBox>(ShellView.SearchName);
        field.Focus();
        WindowInput.Type(shell.Window, "exam");
        Key(shell, PhysicalKey.Enter);
        var entries = shell.Shell.EntriesInView!;
        entries.Selected = entries.Rows.Single(row => row.Title == "exam-gone");
        field.Focus();
        RenderedShell.Drain();
        Assert.Equal("exam-gone", entries.Detail?.Title);

        shell.Shell.Vaults!.LockAlone(shell.Shell.Vaults.All.Single(open => !ReferenceEquals(open.Session, shell.Session)));
        shell.Shell.CountWhenAVaultChanged();
        RenderedShell.Drain();

        var left = shell.Shell.EntriesInView!;
        Assert.Equal(("exam-open", "1"), (Assert.Single(left.Rows).Title, left.ListCount));
        Assert.Equal("personal", Assert.Single(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text is { Name: "RowTrail", IsEffectivelyVisible: true }).Text);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text is { } said && (said.Contains("exam-gone", StringComparison.Ordinal) || said.Contains("gone-user", StringComparison.Ordinal)));
        Assert.True(field.IsFocused);
        WindowInput.Type(shell.Window, "ab");
        Assert.Contains("ab", bar.Text, StringComparison.Ordinal);

        bar.Clear();
        RenderedShell.Drain();
        var form = Assert.IsType<LockedVaultViewModel>(shell.Shell.Content).Unlock;
        Assert.Equal(0, form.MaskedLength);
        WindowInput.Type(shell.Window, "a");
        Assert.Equal(1, form.MaskedLength);
    });

    /// <summary>One vault's items leave the window with its lock while another stays open: neither the rows kept for reuse nor the row its open item came from holds one.</summary>
    [Theory]
    [InlineData(1280)]
    [InlineData(720)]
    public Task A_vault_locked_beside_an_open_one_leaves_none_of_its_items_in_the_lists_rows(int width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-rows-", vault => vault.AddEntry(new VaultEntry { Title = "exam-open", Username = "maya", Password = "o-secret" }), fileName: "personal.kdbx", secondVault: "acme", seedSecond: vault =>
        {
            foreach (var number in Enumerable.Range(1, 6))
            {
                vault.AddEntry(new VaultEntry { Title = $"exam-gone-{number}", Username = "gone-user", Password = "l-secret" });
            }
        });
        shell.Window.Width = 1280;
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SearchBar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        shell.Named<TextBox>(ShellView.SearchName).Focus();
        WindowInput.Type(shell.Window, "exam");
        Key(shell, PhysicalKey.Enter);
        RenderedShell.Drain();
        var list = shell.Named<ListBox>("Rows");
        var entries = shell.Shell.EntriesInView!;
        entries.Selected = entries.Rows.Single(item => item.Title == "exam-gone-3");
        shell.Settle();
        Assert.True(list.ContainerFromItem(entries.Selected)!.Focus(NavigationMethod.Directional));

        var drawn = list.GetRealizedContainers().ToList();

        // Too narrow for both, the window keeps the open item, and the row it came from for the way back.
        shell.Window.Width = width;
        shell.Settle();
        var view = shell.Window.GetVisualDescendants().OfType<EntriesView>().Single();
        var opened = typeof(EntriesView).GetField("_opened", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(width == 720 ? "exam-gone-3" : null, (opened.GetValue(view) as EntryRow)?.Title);

        shell.Shell.Vaults!.LockAlone(shell.Shell.Vaults.All.Single(open => !ReferenceEquals(open.Session, shell.Session)));
        shell.Shell.CountWhenAVaultChanged();
        RenderedShell.Drain();

        Assert.Equal("exam-open", Assert.Single(shell.Shell.EntriesInView!.Rows).Title);
        Assert.Same(view, shell.Window.GetVisualDescendants().OfType<EntriesView>().Single());
        Assert.Same(list, shell.Named<ListBox>("Rows"));
        // The list keeps a row it no longer shows, out of the window, to use for another item.
        Assert.True(drawn.Count >= 7, $"only {drawn.Count} rows were drawn");
        Assert.DoesNotContain(drawn, row => row.DataContext is EntryRow { Title: not "exam-open" });
        Assert.Null(opened.GetValue(view));
    });

    /// <summary>Another vault's lock leaves the way back to the row an item came from, its shown values changed meanwhile or not: the keyboard goes to that row, not to the list's first.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Another_vaults_lock_gives_the_keyboard_back_to_the_open_items_row(bool edited) => HeadlessSession.On(async () =>
    {
        using var shell = TwoVaults("keypaste-bar-back-");
        var entries = shell.Shell.EntriesInView!;
        entries.Selected = entries.Rows.Single(item => item.Title == "exam-open-2");
        shell.Settle();
        Assert.True(shell.Named<ListBox>("Rows").ContainerFromItem(entries.Selected)!.Focus(NavigationMethod.Directional));
        shell.Window.Width = 720;
        shell.Settle();
        Assert.True(shell.Named<Button>("BackToList").IsFocused);

        if (edited)
        {
            entries.Detail!.EditCommand.Press();
            shell.Settle();
            entries.Detail.DraftUsername = "someone else";
            await entries.Detail.SaveCommand.ExecuteAsync(null);
            shell.Settle();
            Assert.Equal("someone else", entries.Selected!.Username);
            Assert.True(shell.Named<Button>("BackToList").Focus());
        }

        LockSecond(shell);

        Assert.Equal(["exam-open-1", "exam-open-2"], shell.Shell.EntriesInView!.Rows.Select(row => row.Title).Order(StringComparer.Ordinal));
        Assert.Equal("exam-open-2", ((shell.Window.FocusManager!.GetFocusedElement() as Control)?.DataContext as EntryRow)?.Title);
    });

    /// <summary>A lock while the button is down on one of several chosen rows leaves the page holding none of the locked vault's, and its release chooses none.</summary>
    [Fact]
    public Task A_vault_locked_during_a_press_on_its_row_leaves_the_page_holding_none() => HeadlessSession.On(() =>
    {
        using var shell = TwoVaults("keypaste-bar-press-");
        var list = shell.Named<ListBox>("Rows");
        var gone = shell.Shell.EntriesInView!.Rows.Where(row => row.Title.StartsWith("exam-gone", StringComparison.Ordinal)).ToList();
        WindowInput.Tap(shell.Window, list.ContainerFromItem(gone[0])!);
        shell.Settle();
        var other = list.ContainerFromItem(gone[1])!;
        var at = new Rect(other.Bounds.Size).TransformToAABB(other.TransformToVisual(shell.Window)!.Value).Center;
        shell.Window.MouseDown(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Window.MouseUp(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Settle();
        Assert.True(shell.Shell.EntriesInView!.HasSeveralChosen);
        var view = shell.Window.GetVisualDescendants().OfType<EntriesView>().Single();

        shell.Window.MouseDown(at, MouseButton.Left);
        Assert.Contains(gone[1], Held());
        LockSecond(shell);

        Assert.Same(view, shell.Window.GetVisualDescendants().OfType<EntriesView>().Single());
        Assert.DoesNotContain(Held(), row => row.Title.StartsWith("exam-gone", StringComparison.Ordinal));
        shell.Window.MouseUp(at, MouseButton.Left);
        RenderedShell.Drain();
        Assert.DoesNotContain("exam-gone", $"{shell.Shell.EntriesInView!.Selected?.Title} {(list.SelectedItem as EntryRow)?.Title}", StringComparison.Ordinal);

        List<EntryRow> Held() =>
        [
            .. typeof(EntriesView).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)
                .Select(field => field.GetValue(view))
                .SelectMany(held => held is System.Runtime.CompilerServices.ITuple several ? Enumerable.Range(0, several.Length).Select(part => several[part]) : [held])
                .OfType<EntryRow>(),
        ];
    });

    /// <summary>A row a new search leaves out of the list while the button is down on it isn't opened by the release.</summary>
    [Fact]
    public Task A_row_that_leaves_the_list_during_a_press_is_not_opened_by_the_release() => HeadlessSession.On(() =>
    {
        using var shell = TwoVaults("keypaste-bar-left-");
        var list = shell.Named<ListBox>("Rows");
        var entries = shell.Shell.EntriesInView!;
        var leaving = entries.Rows.Where(row => row.Title.StartsWith("exam-gone", StringComparison.Ordinal)).ToList();
        WindowInput.Tap(shell.Window, list.ContainerFromItem(leaving[0])!);
        shell.Settle();
        var pressed = list.ContainerFromItem(leaving[1])!;
        var at = new Rect(pressed.Bounds.Size).TransformToAABB(pressed.TransformToVisual(shell.Window)!.Value).Center;
        shell.Window.MouseDown(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Window.MouseUp(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Settle();
        Assert.True(entries.HasSeveralChosen);

        shell.Window.MouseDown(at, MouseButton.Left);
        entries.Search = "exam-open";
        shell.Settle();
        Assert.Same(entries, shell.Shell.EntriesInView);
        shell.Window.MouseUp(at, MouseButton.Left);
        shell.Settle();

        Assert.All(entries.Rows, row => Assert.StartsWith("exam-open", row.Title, StringComparison.Ordinal));
        Assert.StartsWith("exam-open", entries.Selected?.Title, StringComparison.Ordinal);
        Assert.StartsWith("exam-open", entries.Detail?.Title, StringComparison.Ordinal);
    });

    /// <summary>A press the system takes over is over: the button coming up later leaves the chosen rows as they are, and the row it was on is let go.</summary>
    [Fact]
    public Task A_press_that_loses_the_pointer_leaves_the_chosen_rows_alone() => HeadlessSession.On(() =>
    {
        using var shell = TwoVaults("keypaste-bar-lost-");
        var list = shell.Named<ListBox>("Rows");
        var entries = shell.Shell.EntriesInView!;
        IPointer? pointer = null;
        shell.Window.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer, RoutingStrategies.Tunnel);
        WindowInput.Tap(shell.Window, list.ContainerFromItem(entries.Rows[0])!);
        shell.Settle();
        var row = list.ContainerFromItem(entries.Rows[1])!;
        var at = new Rect(row.Bounds.Size).TransformToAABB(row.TransformToVisual(shell.Window)!.Value).Center;
        shell.Window.MouseDown(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Window.MouseUp(at, MouseButton.Left, RawInputModifiers.Shift);
        shell.Settle();
        Assert.Equal(2, entries.Chosen.Count);

        shell.Window.MouseDown(at, MouseButton.Left);
        pointer!.Capture(null);
        shell.Settle();
        shell.Window.MouseUp(at, MouseButton.Left);
        shell.Settle();
        Assert.Equal(2, entries.Chosen.Count);

        // A whole press on the row still chooses it alone.
        shell.Window.MouseDown(at, MouseButton.Left);
        shell.Window.MouseUp(at, MouseButton.Left);
        shell.Settle();
        Assert.Single(entries.Chosen);
    });

    /// <summary>A row folded away while its item is open is still the one the way back goes to once its section is open again.</summary>
    [Fact]
    public Task The_way_back_goes_to_a_row_that_was_folded_away_meanwhile() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-folded-", vault => vault.AddEntry(new VaultEntry { Title = "zebra", GroupPath = "Work", Username = "z", Password = "z-secret" }));
        shell.Window.Width = 1280;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        entries.Selected = entries.Rows.Single(row => row.Title == "zebra");
        shell.Settle();
        Assert.True(shell.Named<ListBox>("Rows").ContainerFromItem(entries.Selected)!.Focus(NavigationMethod.Directional));
        shell.Window.Width = 720;
        shell.Settle();

        var section = entries.ListedRows.TakeWhile(row => !ReferenceEquals(row, entries.Selected)).OfType<ListSection>().Last();
        entries.ToggleSectionCommand.Execute(section);
        shell.Settle();
        Assert.DoesNotContain(entries.ListedRows.OfType<EntryRow>(), row => row.Title == "zebra");
        entries.ToggleSectionCommand.Execute(entries.ListedRows.OfType<ListSection>().Single(row => row.Key == section.Key));
        shell.Settle();

        var back = shell.Named<Button>("BackToList");
        Assert.True(back.Focus());
        WindowInput.Tap(shell.Window, back);
        shell.Settle();
        Assert.Equal("zebra", ((shell.Window.FocusManager!.GetFocusedElement() as Control)?.DataContext as EntryRow)?.Title);
    });

    private static RenderedShell TwoVaults(string prefix)
    {
        var shell = new RenderedShell(prefix, vault => Add(vault, "exam-open"), fileName: "personal.kdbx", secondVault: "acme", seedSecond: vault => Add(vault, "exam-gone"));
        shell.Window.Width = 1280;
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SearchBar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        shell.Named<TextBox>(ShellView.SearchName).Focus();
        WindowInput.Type(shell.Window, "exam");
        Key(shell, PhysicalKey.Enter);
        shell.Settle();
        return shell;

        static void Add(Vault vault, string name)
        {
            foreach (var number in Enumerable.Range(1, 2))
            {
                vault.AddEntry(new VaultEntry { Title = $"{name}-{number}", Username = "maya", Password = "x-secret" });
            }
        }
    }

    private static void LockSecond(RenderedShell shell)
    {
        shell.Shell.Vaults!.LockAlone(shell.Shell.Vaults.All.Single(open => !ReferenceEquals(open.Session, shell.Session)));
        shell.Shell.CountWhenAVaultChanged();
        shell.Settle();
    }

    /// <summary>
    /// Every way to start a search, over results beside a locked vault in view or from another screen they were left for, puts what is typed
    /// next in the search in place of its words, and none of it in that vault's password.
    /// </summary>
    [Theory]
    [InlineData("shortcut", false)]
    [InlineData("shortcut", true)]
    [InlineData("search", false)]
    [InlineData("search", true)]
    [InlineData("find", false)]
    [InlineData("find", true)]
    public Task Starting_a_search_beside_a_locked_vault_types_into_the_search(string start, bool elsewhere) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-start-", fileName: "personal.kdbx", secondVault: "acme");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.ShowVaultFromMenuCommand.Execute(shell.Shell.VaultMenuRows.Single(row => row.Title == "acme"));
        var bar = shell.Shell.SearchBar;
        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        bar.Run("git");
        shell.Shell.Vaults!.LockAlone(shell.Shell.Vaults.All.Single(open => !ReferenceEquals(open.Session, shell.Session)));
        shell.Shell.CountWhenAVaultChanged();
        RenderedShell.Drain();

        if (elsewhere)
        {
            shell.Show<AgentsViewModel>(DestinationKind.AgentActivity);
        }

        if (start == "find")
        {
            Find(shell);
        }
        else
        {
            shell.Commands.StartSearch(handsBack: start == "shortcut");
        }

        RenderedShell.Drain();
        WindowInput.Type(shell.Window, "hub");
        RenderedShell.Drain();
        Assert.Equal(("hub", start == "shortcut", true), (bar.Text, bar.HandsBack, shell.Named<TextBox>(ShellView.SearchName).IsFocused));
        Assert.Equal("github", Assert.Single(shell.Shell.EntriesInView!.Rows).Title);

        bar.Clear();
        RenderedShell.Drain();
        Assert.Equal(0, Assert.IsType<LockedVaultViewModel>(shell.Shell.Content).Unlock.MaskedLength);
    });

    /// <summary>A kind chosen from the list's menu can be why a search finds nothing, so the menu stays to lift it and the words stay typed.</summary>
    [Fact]
    public Task A_chosen_kind_that_hides_every_result_stays_in_reach() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-kind-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.ChooseKindCommand.Execute(ItemPlace.Cards);
        shell.Shell.SearchBar.Run("gitlab");
        RenderedShell.Drain();

        var kinds = shell.Named<Button>("KindMenu");
        Assert.Empty(entries.Rows);
        Assert.Equal((true, ItemPlaces.Title(ItemPlace.Cards)), (kinds.IsEffectivelyVisible, entries.KindTitle));

        entries.ChooseKindCommand.Execute(ItemPlace.All);
        RenderedShell.Drain();
        Assert.Equal(("gitlab", "gitlab"), (shell.Shell.SearchBar.Query, Assert.Single(entries.Rows).Title));
        Assert.True(kinds.IsEffectivelyVisible);
    });

    /// <summary>Each scope counts what a search of it can find: a folder with those inside it, and a vault with its projects' variables.</summary>
    [Fact]
    public Task Each_scope_counts_what_a_search_of_it_can_find() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-counts-", vault =>
        {
            foreach (var (group, title) in new[] { ("Work", "one"), ("Work/AWS", "two"), ("Workshop", "three"), (string.Empty, "four"), ("env/shop", "PORT") })
            {
                vault.AddEntry(new VaultEntry { GroupPath = group, Title = title, Password = "e-secret" });
            }

            Assert.All(vault.ReadEntries(), entry => Assert.True(vault.AddTag(EntryName.Of(entry), "counted")));
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        RenderedShell.Drain();
        var bar = shell.Shell.SearchBar;

        foreach (var (scope, count) in new[] { (SearchScope.ThisFolder, 2), (SearchScope.ThisVault, shell.Session.Unlocked!.ReadEntries().Count) })
        {
            bar.ScopeChoices.Single(choice => choice.Scope == scope).Command.Execute(scope);
            Assert.Equal(UseText.Items(count), bar.ScopeChoices.Single(choice => choice.Scope == scope).Detail);
            Assert.Equal(UseText.SearchItems(count), shell.Shell.SearchPlaceholder);
            bar.Run("tag:counted");
            RenderedShell.Drain();
            Assert.Equal(count, Assert.IsType<EntriesViewModel>(shell.Shell.Content).Rows.Count);
            bar.Clear();
            RenderedShell.Drain();
        }
    });

    /// <summary>The filter's icon is in the accent while the search holds a term, and only then.</summary>
    [Fact]
    public Task The_filter_is_in_the_accent_while_a_term_narrows_the_search() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-filter-on-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var icon = Assert.IsType<KpIcon>(shell.Named<Button>("FilterButton").Content);
        Avalonia.Media.Color Drawn() => Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(icon.Foreground).Color;

        shell.Shell.SearchBar.Run("work");
        RenderedShell.Drain();
        Assert.NotEqual(Avalonia.Media.Color.Parse("#4b93ff"), Drawn());

        shell.Shell.SearchBar.Run("tag:env");
        RenderedShell.Drain();
        Assert.Equal(Avalonia.Media.Color.Parse("#4b93ff"), Drawn());
    });

    /// <summary>Escape from anywhere in the window clears a search in effect, once whatever had Escape for its own job has taken it.</summary>
    [Fact]
    public Task Escape_anywhere_in_the_window_clears_a_search_in_effect() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-escape-anywhere-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        // From the list.
        bar.Run("wor");
        RenderedShell.Drain();
        shell.Named<ListBox>("Rows").Focus();
        Key(shell, PhysicalKey.Escape);
        Assert.Equal(string.Empty, shell.Shell.Search);
        Assert.False(bar.HasSearch);
        Assert.Contains(entries.Rows, row => row.Title == "netflix");

        // From the item pane.
        bar.Run("wor");
        entries.Selected = entries.Rows[0];
        RenderedShell.Drain();
        shell.Named<Button>("EntryMenu").Focus();
        Key(shell, PhysicalKey.Escape);
        Assert.False(bar.HasSearch);

        // An edit in progress takes Escape first, and the next Escape clears the search.
        bar.Run("wor");
        entries.Selected = entries.Rows[0];
        RenderedShell.Drain();
        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        shell.Window.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible && box.Name != "TitleSearch").Focus();
        Key(shell, PhysicalKey.Escape);
        Assert.True(bar.HasSearch, "Escape cleared the search before the edit it was in");
        Assert.False(entries.Detail?.IsEditing == true, "the edit took no Escape");
        Key(shell, PhysicalKey.Escape);
        Assert.False(bar.HasSearch);
    });

    [Fact]
    public Task Focus_reached_by_Tab_draws_one_ring_round_the_field_inside_its_own_bounds() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-ring-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var view = shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Views.Search.SearchBarView>().Single();
        var box = Part<Border>(shell, "PART_BorderElement");
        var ring = Part<Border>(shell, "PART_Ring");
        var field = shell.Named<TextBox>("TitleSearch");

        TabInto(shell);
        var drawn = Bounds(shell, box);
        Assert.Equal(shell.Window.Bounds.Width / 2, drawn.Center.X, 1);
        Assert.Equal(Keypaste.Desktop.Views.Shell.WindowChrome.SearchWidth, drawn.Width, 1);
        Assert.Equal(30, drawn.Height, 1);

        // The filter sits inside the field's right end.
        Assert.True(drawn.Contains(Bounds(shell, shell.Named<Button>("FilterButton"))), "the filter runs out of the field");

        Assert.True(field.IsFocused);
        Assert.Contains(":keyboard", field.Classes);
        UntilRingShows(ring);

        // The shadow extends 4 px beyond the field without changing its hit target.
        Assert.Equal(drawn, Bounds(shell, ring));
        Assert.False(ring.IsHitTestVisible);
        Assert.Equal(field.CornerRadius, ring.CornerRadius);
        Assert.Equal(Application.Current!.FindResource(field.ActualThemeVariant, "KpFocus"), ring.BoxShadow);
        var outside = Bounds(shell, ring).Inflate(4);
        Assert.Equal(Bounds(shell, view), outside);
        Assert.True(Bounds(shell, shell.Named<Border>("TitleBar")).Contains(outside), "the ring runs out of the title bar");
        Assert.Null(field.FocusAdorner);

        // Typing, the field draws no border, fill or glow; its only mark is the edit line.
        Assert.True(EditLine(box), "no edit line under the field");
        Assert.Equal(default, box.BorderThickness);
        Assert.True(box.Background is null || box.Background is Avalonia.Media.ISolidColorBrush { Color.A: 0 }, $"the field keeps its fill while typing: {box.Background}");
        Assert.True(box.BoxShadow.Count == 0 || box.BoxShadow[0] is { Blur: 0, Spread: 0 }, "the field draws a glow of its own");

        field.CornerRadius = new CornerRadius(10);
        RenderedShell.Drain();
        Assert.Equal(field.CornerRadius, ring.CornerRadius);
        Assert.Equal(drawn, Bounds(shell, box));
    });

    [Fact]
    public Task Find_and_the_search_shortcut_focus_the_bar_full_width_with_no_ring() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-find-no-ring-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var field = Field(shell);

        Find(shell);
        Assert.True(field.IsFocused, "Find left the field without the keyboard");
        Assert.True(EditLine(Part<Border>(shell, "PART_BorderElement")), "no edit line under the field");
        Assert.DoesNotContain(":keyboard", field.Classes);
        Assert.Equal(Keypaste.Desktop.Views.Shell.WindowChrome.SearchWidth, Bounds(shell, Part<Border>(shell, "PART_BorderElement")).Width, 1);

        // The search shortcut focuses the bar the way Find does.
        shell.Window.FocusManager!.Focus(null);
        RenderedShell.Drain();
        shell.Shell.StartSearch();
        RenderedShell.Drain();
        Assert.True(field.IsFocused, "the search shortcut's focus left the field without the keyboard");
        Assert.DoesNotContain(":keyboard", field.Classes);
        Assert.Equal(0, Part<Border>(shell, "PART_Ring").Opacity);
    });

    [Fact]
    public Task The_focused_bar_draws_its_ring_at_the_top_of_its_middle_where_a_clipped_ring_showed_only_its_corners() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-ring-drawn-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Window.Width = 1440;
        RenderedShell.Drain();
        var ring = Part<Border>(shell, "PART_Ring");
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
        var drawn = Bounds(shell, ring).Inflate(4);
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
        using var shell = new RenderedShell("keypaste-bar-narrow-", Seed, secondVault: "acme");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var view = shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Views.Search.SearchBarView>().Single();
        shell.Named<TextBlock>("ScopeLabel").Text = "Thíííís váúúúúúlt ñññññññññ";
        shell.Shell.SearchBar.Run("w");
        view.Width = 220;
        RenderedShell.Drain();

        var box = Bounds(shell, Part<Border>(shell, "PART_BorderElement"));
        var filter = shell.Named<Button>("FilterButton");
        var clear = Part<Button>(shell, "PART_Clear");
        Assert.All(new Control[] { shell.Named<Button>("Scope"), filter, clear }, control => Assert.True(box.Contains(Bounds(shell, control)), $"{control.Name} runs out of the bar"));
        Assert.All([filter, clear], button =>
        {
            Assert.Equal(new Size(24, 24), button.Bounds.Size);
            Assert.Equal(14, Assert.IsType<KpIcon>(button.Content).Size);
        });
        Assert.Equal(Strings.Filter, AutomationProperties.GetName(filter));
        Assert.Equal(Strings.ClearSearch, AutomationProperties.GetName(clear));
    });

    [Fact]
    public Task The_clear_shows_while_there_is_something_to_clear_and_Escape_puts_back_then_clears_then_leaves() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-keys-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;
        var go = Part<Button>(shell, "PART_Clear");

        Find(shell);
        Assert.False(go.IsVisible, "× shows with nothing to clear");

        // Typing suggests, and the × clears what is typed; Return searches.
        WindowInput.Type(shell.Window, "wor");
        RenderedShell.Drain();
        Assert.True(go.IsEffectivelyVisible, "no × for the text typed");
        Assert.Equal(string.Empty, shell.Shell.Search);
        Assert.Contains(entries.Rows, row => row.Title == "netflix");

        Key(shell, PhysicalKey.Enter);
        RenderedShell.Drain();
        Assert.Equal("wor", shell.Shell.Search);
        Assert.True(go.IsEffectivelyVisible && go.IsEffectivelyEnabled, "no × once the search has run");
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

    /// <summary>With nothing typed, no recent search and no saved one, the field takes the keyboard with no dropdown: an empty one is a bare box under it.</summary>
    [Fact]
    public Task A_focused_search_with_nothing_to_suggest_opens_no_dropdown() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-empty-", vault =>
        {
            for (var i = 0; i < 40; i++)
            {
                vault.AddEntry(new VaultEntry { Title = "item " + i, Password = "p" });
            }
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        Find(shell);

        Assert.True(shell.Named<TextBox>("TitleSearch").IsFocused);
        Assert.Empty(bar.Suggestions);
        Assert.False(bar.IsDropdownOpen);
        Assert.False(shell.Named<Popup>("DropdownPopup").IsOpen);

        // Typing gives it rows, and it opens.
        bar.Text = "item";
        RenderedShell.Drain();
        Assert.NotEmpty(bar.Suggestions);
        Assert.True(shell.Named<Popup>("DropdownPopup").IsOpen);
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
        // Each group under its heading, a line parting it from the one above: Recent searches, then Recently seen (A13).
        Assert.Equal([Keypaste.Desktop.Resources.Strings.RecentSearches, Keypaste.Desktop.Resources.Strings.LastUsed], rows.Where(row => row.IsHeading).Select(row => row.Text));
        Assert.Equal([SuggestionKind.Heading, SuggestionKind.Recent, SuggestionKind.Recent, SuggestionKind.Heading], rows.Take(4).Select(row => row.Kind));
        Assert.Equal([false, false, false, true], rows.Take(4).Select(row => row.StartsGroup));
        Assert.All(rows.Skip(4), row => Assert.Equal(SuggestionKind.Item, row.Kind));
        var dropdown = shell.Named<Popup>("DropdownPopup").Child!;

        // A heading stands over its rows' icons, however wide the dropdown is.
        double Left(Visual part) => part.TranslatePoint(default, dropdown)!.Value.X;
        var icon = dropdown.GetVisualDescendants().OfType<Button>().First(row => row.Classes.Contains("search-row") && row.IsEffectivelyVisible).GetVisualDescendants().OfType<KpIcon>().First();
        Assert.All(
            dropdown.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("menu-heading") && text.IsEffectivelyVisible),
            heading => Assert.InRange(Left(heading), Left(icon) - 6, Left(icon) + 6));
        var labels = dropdown.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("section-heading") && text.IsEffectivelyVisible).ToList();
        Assert.Equal(rows.Where(row => row.IsHeading).Select(row => row.Text), labels.Select(text => text.Text));
        Assert.All(labels, label =>
        {
            Assert.Equal(11.5, label.FontSize);
            Assert.Equal(new Thickness(10, 6, 10, 4), label.Margin);
        });
        var line = dropdown.GetVisualDescendants().OfType<Separator>().Single(separator => separator.IsEffectivelyVisible);
        Assert.Equal(new Thickness(4, 5), line.Margin);
        Assert.Equal(1, line.Bounds.Height);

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

        // In the window's own search, each item's tooltip names the keys that work here: ⌘↩ copies its password and Return opens it.
        var keys = OperatingSystem.IsMacOS() ? ("⌘↩", "↩") : ("Ctrl Enter", "Enter");
        Assert.All(
            bar.Suggestions.OfType<SearchSuggestion>().Where(row => row.Kind == SuggestionKind.Item),
            row => Assert.Equal($"Copy password ({keys.Item1}) or open the item ({keys.Item2})", row.KeysHint));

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
        Assert.Null(shell.Shell.SaveSearchProblem);
        ((ISearchBarHost)shell.Shell).SaveSearch();
        SaveInEditor(shell);

        var saved = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups());
        Assert.Equal([new SmartCondition(SmartRule.SearchFinds, "w"), new SmartCondition(SmartRule.FolderIs, "Work")], saved.Conditions);
    });

    /// <summary>The saved search editor's Save pressed twice before the first save lands keeps the search once (D.6).</summary>
    [Fact]
    public Task The_same_search_saved_twice_at_once_is_kept_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-save-twice-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.SearchBar.Run("w");
        ISearchBarHost host = shell.Shell;

        host.SaveSearch();
        var editor = shell.Shell.SmartGroupEditor!;
        editor.SaveCommand.Execute(null);
        editor.SaveCommand.Execute(null);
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

        Assert.Equal([SearchScope.ThisVault], bar.ScopeChoices.Select(choice => choice.Scope));
        Assert.False(pill.IsVisible, "the scope shows with nothing to choose");
        Assert.Equal("Search scope: This vault", pill.GetValue(Avalonia.Automation.AutomationProperties.NameProperty));

        shell.Shell.ShowKind(ItemPlace.Logins);
        RenderedShell.Drain();
        Assert.Equal([SearchScope.ThisVault], bar.ScopeChoices.Select(choice => choice.Scope));

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        RenderedShell.Drain();
        Assert.Equal(["This folder", "This vault"], bar.ScopeChoices.Select(choice => choice.Label));
        RenderedShell.Drain();
        Assert.True(pill.IsVisible && pill.GetVisualDescendants().OfType<KpIcon>().Single().IsVisible, "the scope offers no menu with two to choose from");
        bar.ScopeChoices.Single(choice => choice.Scope == SearchScope.ThisFolder).Command.Execute(SearchScope.ThisFolder);
        Assert.Equal(SearchScope.ThisFolder, bar.Scope);

        shell.Shell.ShowEveryItem();
        RenderedShell.Drain();
        Assert.Equal(SearchScope.ThisVault, bar.Scope);
        Assert.False(pill.IsVisible);

        // A scope no longer offered is refused rather than chosen.
        bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
        Assert.Equal(SearchScope.ThisVault, bar.Scope);
    });

    /// <summary>At rest a folder's search reads from where every place's does; the scope takes its room only once the search is in use.</summary>
    [Fact]
    public Task The_placeholder_starts_in_one_place_whether_or_not_there_is_a_scope_to_choose() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-placeholder-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        double Start() => Part<TextBlock>(shell, "PART_Watermark").TranslatePoint(default, shell.Window)!.Value.X;
        var everywhere = Start();

        shell.Shell.SelectedSidebarRow = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        RenderedShell.Drain();
        Assert.Equal(everywhere, Start());

        TabInto(shell);
        var pill = shell.Named<Button>("Scope");
        Assert.True(pill.IsEffectivelyVisible);
        Assert.True(Start() > pill.TranslatePoint(new Point(pill.Bounds.Width, 0), shell.Window)!.Value.X, "the placeholder runs under the scope");
    });

    [Fact]
    public Task The_filter_offers_every_kind_and_the_bar_shows_no_keycap_its_field_naming_the_chord_in_its_tooltip() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-kinds-", Seed);
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        Assert.Equal(SmartGroups.Kinds.Select(kind => kind.ToLowerInvariant()), SearchBarViewModel.KindChoices.Where(choice => choice.Value.Length > 0).Select(choice => choice.Value));

        var view = shell.Window.GetVisualDescendants().OfType<Keypaste.Desktop.Views.Search.SearchBarView>().Single();
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("kc"));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == ShellViewModel.SearchShortcut);
        Assert.Contains(ShellViewModel.SearchShortcut, Assert.IsType<string>(ToolTip.GetTip(shell.Named<TextBox>("TitleSearch"))), StringComparison.Ordinal);
    });

    /// <summary>The filter button shows once the bar is in use, so a click on the bar comes first where it rests.</summary>
    private static Popup OpenFilterPanel(RenderedShell shell)
    {
        if (!Field(shell).Classes.Contains(":active"))
        {
            shell.Tap(Part<Border>(shell, "PART_BorderElement"));
        }

        shell.Tap(shell.Named<Button>("FilterButton"));
        RenderedShell.Drain();
        var panel = shell.Named<Popup>("FilterPopup");
        Assert.True(panel.IsOpen, "the filter button opened no panel");
        return panel;
    }

    [Fact]
    public Task The_filter_opens_a_form_under_the_field_in_the_dropdowns_place_and_Escape_gives_the_field_back() => HeadlessSession.On(async () =>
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
        var title = shell.Named<TextBox>("FormTitle");
        Assert.Contains("field", title.Classes);
        Assert.Equal(30, title.Bounds.Height);
        Assert.True(title.IsFocused);
        Assert.True(EditLine(title.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_BorderElement")));
        // The field draws no edit line while the form's own fields take the typing, and its filter no fill (A14).
        Assert.False(EditLine(Part<Border>(shell, "PART_BorderElement")), "the field drew its edit line under the open filter form");
        Assert.False(bar.IsDropdownOpen, "the dropdown stayed open under the filter form");
        await Session.ClosingTheMainWindowTests.Until(() => !dropdown.IsOpen);

        shell.Frame();
        var box = Bounds(shell, Part<Border>(shell, "PART_BorderElement"));
        var drawn = Bounds(shell, shell.Named<Border>("FilterPanel"));
        Assert.Equal(box.Left - Keypaste.Desktop.Views.Search.SearchBarView.MenuReach, drawn.Left, 1);
        Assert.Equal(Keypaste.Desktop.Views.Search.SearchBarView.MenuWidth, drawn.Width, 1);
        Assert.True(drawn.Top >= box.Bottom && drawn.Top - box.Bottom <= 7, $"the form ({drawn}) does not hang 6 under the field's lower edge ({box})");

        // Its rows, each with its label at the left, and no Search in, since the scope pill chooses where it looks; Add more options holds the rest; Save search at the left and Search, filled, at the right; no Clear.
        List<string?> Labels() => [.. shell.Named<Border>("FilterPanel").GetVisualDescendants().OfType<TextBlock>().Where(label => label.Parent is Grid row && row.Classes.Contains("filter-row") && label.IsEffectivelyVisible).Select(label => label.Text)];
        Assert.Equal(["Title", "Username", "Website", "Tag", "Keywords", "Changed", "One-time code"], Labels());
        shell.Tap(shell.Named<Button>("AddMoreOptions"));
        RenderedShell.Drain();
        Assert.Equal(["Title", "Username", "Website", "Tag", "Keywords", "Changed", "One-time code", "Kind", "Folder", "Has field", "Has attachment", "Expires within"], Labels());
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
        Assert.NotNull(bar.FormFolder);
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
        SaveInEditor(shell);

        var saved = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups());
        Assert.Equal([new SmartCondition(SmartRule.TagIs, "work")], saved.Conditions);
        Assert.Equal("tag:work", saved.Name);
        Assert.Contains(shell.Shell.SavedSearches, row => row.Group.Id == saved.Id);

        bar.Clear();
        bar.Text = "git";
        OpenFilterPanel(shell);
        bar.FormKind = SearchBarViewModel.KindChoices.Single(choice => choice.Value == "login");
        bar.SaveFilterCommand.Execute(null);
        SaveInEditor(shell);

        var typed = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups(), group => group.Id != saved.Id);
        Assert.Equal([new SmartCondition(SmartRule.KindIs, "Login"), new SmartCondition(SmartRule.SearchFinds, "git")], typed.Conditions);
        Assert.Equal("kind:login git", typed.Name);
        Assert.Contains("kind:login git", shell.Shell.RecentSearches);
    });

    [Fact]
    public Task An_empty_folder_is_suggested_with_its_count_of_none() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-empty-folder-", vault => Assert.Equal(GroupOutcome.Created, vault.CreateGroup(string.Empty, "Archive", out _)));
        shell.Show<EntriesViewModel>(DestinationKind.Entries);

        Find(shell);
        WindowInput.Type(shell.Window, "arch");
        RenderedShell.Drain();

        Assert.Contains(shell.Shell.SearchBar.Suggestions.OfType<SearchSuggestion>(), row => row is { Kind: SuggestionKind.Folder, Text: "Archive", Detail: "folder:Archive · 0 items" });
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
        Key(shell, PhysicalKey.ArrowDown);
        Key(shell, PhysicalKey.Enter, _command);
        await Session.ClosingTheMainWindowTests.Until(() => shell.Clipboard.Content is not null);

        Assert.Equal("n-secret", shell.Clipboard.Content);
        Assert.True(shell.Clipboard.ContentWasSetAsASecret);
        Assert.True(shell.Shell.Clipboard.IsCounting);
        Assert.Equal("Password", shell.Shell.Clipboard.Label);
    });

    [Fact]
    public Task A_search_lists_exact_titles_as_Top_results_then_All_results_marked_in_accent_text_and_Save_search_makes_a_smart_group() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-results-", vault =>
        {
            Seed(vault);
            vault.AddEntry(new VaultEntry { Title = "work", Username = "sam", Password = "k-secret" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        // Top results holds the items titled as the whole search, then All results the rest (A13's search across vaults).
        bar.Run("work");
        RenderedShell.Drain();

        Assert.Equal("Results", shell.Named<TextBlock>("ListTitle").Text);
        var sections = entries.ListedRows.OfType<ListSection>().ToList();
        Assert.Equal(["Top results", "All results"], sections.Select(section => section.Title));
        Assert.Equal(["work"], entries.ListedRows.OfType<EntryRow>().Take(sections[0].Count).Select(row => row.Title));
        Assert.Equal(entries.Rows.Count, sections.Sum(section => section.Count));
        Assert.Equal(entries.Rows.Count, entries.ListedRows.OfType<EntryRow>().Distinct().Count());

        // They fold nothing, so the arrows walk past them, from one result to the next.
        var list = shell.Named<ListBox>("Rows");
        var headings = sections.Select(section => (ListBoxItem)list.ContainerFromItem(section)!).ToList();
        Assert.All(headings, heading => Assert.DoesNotContain(heading.GetVisualDescendants().OfType<Control>(), part => part is Button or KpIcon && part.IsEffectivelyVisible));
        Assert.All(headings, heading => Assert.False(heading.Focusable));
        var results = entries.ListedRows.OfType<EntryRow>().ToList();
        list.ContainerFromItem(results[0])!.Focus(NavigationMethod.Tab);
        Key(shell, PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.Same(results[1], entries.Selected);

        // A search no title is the whole of lists its results under no heading, as app 7 and A13 draw them.
        bar.Run("w");
        RenderedShell.Drain();
        Assert.True(entries.Rows.Count > 3);
        Assert.Empty(entries.ListedRows.OfType<ListSection>());

        // The match is drawn in accent text with no ground, as the design marks it, and a screen reader hears the line unmarked.
        var marked = shell.Window.GetVisualDescendants().OfType<MatchText>().First(text => text.Whole == "workday");
        var run = Assert.IsType<Avalonia.Controls.Documents.Run>(marked.Inlines![1]);
        Assert.Equal("w", run.Text);
        Assert.Equal(Avalonia.Media.Colors.Transparent, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(run.Background).Color);
        Assert.Equal(Avalonia.Media.Color.Parse("#8fb8ff"), Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(run.Foreground).Color);
        Assert.Equal("workday", marked.ToString());

        // With one vault listed, a result's row ends in nothing: no folder, as A13 draws results (its vault shows only across vaults).
        Assert.All(entries.Rows, row => Assert.Equal(string.Empty, row.Trail));
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), place => place.Name == "RowTrail" && place.IsEffectivelyVisible);

        // The search field's menu offers Save this search while the search is in effect; it opens the saved search editor holding the
        // search, named for what it asks (A15), and Save keeps it.
        Assert.True(shell.Shell.ShowsSaveSearch);
        shell.Named<TextBox>("TitleSearch").Focus();
        RenderedShell.Drain();
        var save = Assert.Single(bar.Suggestions, row => row.Kind == SuggestionKind.SaveSearch);
        Assert.Equal("Save this search “w”", save.Text);
        bar.ChooseCommand.Execute(save);
        RenderedShell.Drain();
        var editor = Assert.IsType<SmartGroupEditor>(shell.Shell.SmartGroupEditor);
        Assert.Equal("New saved search in " + shell.Shell.VaultInView.Title, editor.Heading);
        Assert.Equal(("w", SmartRule.SearchFinds, "w"), (editor.Name, Assert.Single(editor.Conditions).Rule.Rule, editor.Conditions[0].Value));
        Assert.Empty(shell.Session.Unlocked!.ReadSmartGroups());
        SaveInEditor(shell);

        var saved = Assert.Single(shell.Session.Unlocked!.ReadSmartGroups(), group => group.Name == "w");
        Assert.Equal([new SmartCondition(SmartRule.SearchFinds, "w")], saved.Conditions);
        Assert.Contains(shell.Shell.SavedSearches, row => row.Group.Id == saved.Id);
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
        var inWork = shell.Session.Unlocked!.ReadEntries().Count(entry => entry.GroupPath == "Work" || entry.GroupPath.StartsWith("Work/", StringComparison.Ordinal));
        Assert.Equal(UseText.SearchItems(inWork), shell.Named<TextBox>("TitleSearch").PlaceholderText);
        Assert.Equal([UseText.Items(inWork), UseText.Items(shell.Session.Unlocked!.ReadEntries().Count)], bar.ScopeChoices.Select(choice => choice.Detail));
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

        shell.Tap(Part<Border>(shell, "PART_BorderElement"));
        Assert.True(bar.IsDropdownOpen);

        shell.Tap(scope);
        var menu = (MenuFlyout)scope.Flyout!;
        Assert.True(menu.IsOpen, "a press on the pill opened no menu");
        Assert.False(bar.IsDropdownOpen, "the dropdown stayed open under the scope menu");

        var rows = Menus.Rows(menu).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(MenuItemToggleType.None, row.ToggleType));
        Assert.Equal(["This vault"], bar.ScopeChoices.Where(choice => choice.IsChosen).Select(choice => choice.Label));
        Assert.Equal("This vault", rows.Single(row => row.IsChecked).Header);
        Assert.All(rows, row => Assert.Equal(row.IsChecked, row.GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.Icon == "check").IsEffectivelyVisible));

        Menus.Choose(menu, rows.Single(row => Equals(row.Header, "This folder")));
        RenderedShell.Drain();
        Assert.Equal(SearchScope.ThisFolder, bar.Scope);
        // The field keeps the keyboard, and the dropdown comes back once it has a row to list; This folder suggests nothing until typed into.
        Assert.True(field.IsFocused, "the field lost the keyboard as the scope menu closed");
        Assert.Equal(bar.Suggestions.Count > 0, bar.IsDropdownOpen);
        bar.Text = "git";
        RenderedShell.Drain();
        Assert.True(bar.IsDropdownOpen, "the dropdown did not come back with something to suggest");
    });

    [Fact]
    public Task This_folder_looks_in_the_folder_and_every_folder_inside_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-subfolders-", vault =>
        {
            Seed(vault);
            vault.AddEntry(new VaultEntry { GroupPath = "Work/AWS", Title = "aws console", Username = "sam", Password = "a-secret" });
            vault.AddEntry(new VaultEntry { GroupPath = "Workshop", Title = "aws workshop", Username = "sam", Password = "s-secret" });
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
        Assert.Equal(["gitlab", Keypaste.Desktop.Resources.UseText.SearchFor("gitl")], bar.Suggestions.Select(row => row.Text));
        bar.Text = "work";
        RenderedShell.Drain();
        var kinds = bar.Suggestions.Select(row => row.Kind).ToList();
        Assert.True(kinds.IndexOf(SuggestionKind.Folder) < kinds.IndexOf(SuggestionKind.Tag), string.Join(", ", kinds));
        bar.Text = "lab work";
        RenderedShell.Drain();
        // An item's second line gives its username, why else it matched, then where it is.
        var gitlab = bar.Suggestions.Single(row => row.Text == "gitlab");
        Assert.Equal("sam · tag work · in Work", gitlab.Detail);
        Assert.Equal([new TextSpan(10, 4)], gitlab.DetailMarks);
        Assert.True(gitlab.StartsGroup || bar.Suggestions[0] == gitlab, "the items begin no group of their own");

        bar.Text = "gitlab wor";
        RenderedShell.Drain();
        bar.ChooseCommand.Execute(bar.Suggestions.Single(row => row.Kind == SuggestionKind.Tag));
        RenderedShell.Drain();
        Assert.Equal("gitlab tag:work", shell.Shell.Search);
        Assert.Equal(["gitlab"], entries.Rows.Select(row => row.Title));
        Assert.Equal("gitlab tag:work", shell.Shell.RecentSearches[0]);
    });

    /// <summary>A results row marks each word's match, so a search of two words marks both.</summary>
    /// <summary>
    /// Two accounts of one name tell themselves apart in the search's menu by their usernames, which a screen reader hears with the title,
    /// as the search shortcut's promise names items by title, username and folder or vault.
    /// </summary>
    [Fact]
    public Task Same_named_accounts_are_told_apart_in_the_menu_by_their_usernames() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-bar-same-name-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "stripe", Username = "maya@acme.dev", Password = "m-secret" });
            vault.AddEntry(new VaultEntry { GroupPath = "Work", Title = "stripe", Username = "deploy@acme.dev", Password = "d-secret" });
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var bar = shell.Shell.SearchBar;

        Find(shell);
        WindowInput.Type(shell.Window, "stripe");
        RenderedShell.Drain();

        var items = bar.Suggestions.Where(row => row.Kind == SuggestionKind.Item && row.Text == "stripe").ToList();
        Assert.Contains(items, row => row.Detail == "maya@acme.dev" && row.ToString() == "stripe, maya@acme.dev");
        Assert.Contains(items, row => row.Detail == "deploy@acme.dev · in Work" && row.ToString() == "stripe, deploy@acme.dev · in Work");
        Assert.Equal(items.Count, items.Select(row => row.Detail).Distinct().Count());
    });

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
        Assert.Equal(["work", "vpn"], marked.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Where(run => run.IsSet(Avalonia.Controls.Documents.TextElement.ForegroundProperty)).Select(run => run.Text));
    });

    [Fact]
    public Task An_item_found_only_by_its_folder_says_so_on_its_second_line_with_the_folder_marked_and_the_menu_names_its_folder() => HeadlessSession.On(() =>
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
        Assert.Equal("in Work / AWS", row.BelowLine);
        Assert.Equal(["AWS"], row.BelowLineMarks.Select(span => row.BelowLine.Substring(span.Start, span.Length)));

        // Found by its title too, its folder is no reason to name, so its row takes one line.
        bar.Run("console aws");
        RenderedShell.Drain();
        Assert.False(Assert.Single(entries.Rows).TellsBelow);
    });
}
