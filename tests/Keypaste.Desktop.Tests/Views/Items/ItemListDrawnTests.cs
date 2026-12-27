using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>Items' list and pane as drawn: a heading folds and is never chosen, the dot marks an item needing attention, and Details waits closed at the pane's foot.</summary>
[Trait("Level", "UI")]
public sealed class ItemListDrawnTests
{
    private const string _weak = "hunter2";

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "forum", Username = "me", Password = _weak, Url = "https://forum.example.com" });
        vault.AddEntry(new VaultEntry { Title = "forum (old)", Username = "old me", Password = "Zr8$wq1Np0aE-long-enough", Url = "https://www.example.com" });
    }

    /// <summary>A file's name is a machine name though its ending is also a web address's; a site's keeps the text font.</summary>
    [Theory]
    [InlineData("notes.md", true)]
    [InlineData("backup-codes.txt", true)]
    [InlineData("Recovery.PDF", true)]
    [InlineData(".env.newsletter", true)]
    [InlineData("github-deploy", true)]
    [InlineData("github.com", false)]
    [InlineData("northwind.dev", false)]
    [InlineData("bun.sh", false)]
    [InlineData("my notes.md", false)]
    [InlineData("notes", false)]
    public void A_files_name_is_told_from_a_web_address(string title, bool machine) => Assert.Equal(machine, new EntryRow(title, string.Empty) { Uuid = "1" }.IsMachineName);

    [Fact]
    public Task Trash_keeps_the_list_header_and_a_single_line_for_each_deleted_item() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-trash-list-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        entries.DeleteCommand.Execute(null);
        Assert.True(RenderedShell.RunUntil(entries.DeleteCommand.ExecutionTask!, TimeSpan.FromSeconds(30)));
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Selected = Assert.Single(trash.Rows);
        shell.Frame();

        Assert.Equal(14, shell.Named<TextBlock>("ListTitle").FontSize);
        Assert.Equal(13, shell.Named<TextBlock>("TrashCount").FontSize);
        var list = shell.Named<ListBox>("TrashRows");
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.True(row.IsSelected);
        Assert.True(row.Focus(NavigationMethod.Tab));
        Assert.Equal(30, row.Bounds.Height);
        Assert.Equal(new Thickness(6, 0), row.Margin);
        Assert.Equal(new Thickness(12, 0), row.Padding);
        var grid = row.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Classes.Contains("item-row"));
        Assert.Equal(10, grid.ColumnSpacing);
        Assert.Equal(12, grid.Children.OfType<TextBlock>().Single(text => text.Text == trash.Selected.Age).FontSize);
        var icon = grid.GetVisualDescendants().OfType<KpIcon>().Single();
        Assert.Equal(16, icon.Size);
        Assert.True(shell.Window.TryFindResource("KpAccent", shell.Window.ActualThemeVariant, out var token));
        Assert.Equal(((ISolidColorBrush)token!).Color, ((ISolidColorBrush)icon.Foreground!).Color);
    });

    [Fact]
    public Task The_list_marks_each_order_group_and_the_kind_on_reopening() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-choices-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        var sort = shell.Named<Button>("SortMenu");
        Assert.Equal(12.5, sort.GetVisualDescendants().OfType<TextBlock>().Single().FontSize);
        Assert.Equal(new Thickness(8, 0), sort.Padding);
        var (menu, _) = Menus.Open(sort);
        var rows = Menus.Rows(menu).ToList();
        Assert.Equal(["Recent", "Descending", "None"], rows.Where(row => row.IsChecked).Select(row => row.Header));
        Assert.False(rows.Single(row => Equals(row.Header, "Sort by")).Focusable);
        Menus.Choose(menu, rows.Single(row => Equals(row.Header, "Name")));
        Assert.Equal("Name", entries.OrderTitle);
        Assert.Contains(entries.OrderTitle, AutomationProperties.GetName(sort), StringComparison.Ordinal);
        (menu, _) = Menus.Open(sort);
        var marked = Menus.Rows(menu).Where(row => row.IsChecked).ToList();
        Assert.Equal(["Name", "Ascending", "None"], marked.Select(row => row.Header));
        Assert.All(marked, row => Assert.True(row.GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.Icon == "check").IsEffectivelyVisible));
        menu.Hide();
        Menus.WaitOutTheExit(menu);

        var kinds = shell.Named<Button>("KindMenu");
        (menu, _) = Menus.Open(kinds);
        var first = Menus.Rows(menu).First(row => row.DataContext is KindChoice { IsChosen: false, IsLine: false });
        var kind = Assert.IsType<KindChoice>(first.DataContext);
        Menus.Choose(menu, first);
        Assert.Equal(kind.Kind, entries.Kind);
        Assert.Equal(kind.Title, AutomationProperties.GetName(kinds));
        (menu, _) = Menus.Open(kinds);
        var chosen = Menus.Rows(menu).Single(row => row.IsChecked);
        Assert.Equal(kind.Title, chosen.Header);
        Assert.Equal("Chosen", AutomationProperties.GetItemStatus(chosen));
        Assert.Equal(kind.Icon, Assert.IsType<KpIcon>(chosen.Icon).Icon);
        Assert.True(chosen.GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.Icon == "check").IsEffectivelyVisible);
        menu.Hide();
        Menus.WaitOutTheExit(menu);
    });

    [Fact]
    public Task Trash_marks_the_active_sort_and_keeps_its_direction_and_selection() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-trash-sort-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        entries.DeleteCommand.Execute(null);
        Assert.True(RenderedShell.RunUntil(entries.DeleteCommand.ExecutionTask!, TimeSpan.FromSeconds(30)));
        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        var selected = trash.Selected = Assert.Single(trash.Rows);
        shell.Frame();
        var button = shell.Named<Button>("SortMenu");
        var original = AutomationProperties.GetName(button);
        var (menu, _) = Menus.Open(button);
        var current = Menus.Rows(menu).Single(row => row.IsChecked);
        var sort = Assert.IsType<SortChoice>(current.DataContext);
        Assert.Contains(sort.Spoken, original, StringComparison.Ordinal);
        Assert.Equal(sort.Arrow, Assert.IsType<KpIcon>(current.Icon).Icon);
        Assert.True(current.GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.Icon == "check").IsEffectivelyVisible);
        Menus.Choose(menu, current);
        Assert.Same(selected, trash.Selected);
        var reversed = trash.SortChoices.Single(choice => choice.IsChosen);
        Assert.Equal(sort.Column, reversed.Column);
        Assert.NotEqual(sort.Arrow, reversed.Arrow);
        Assert.Contains(reversed.Spoken, AutomationProperties.GetName(button), StringComparison.Ordinal);
        Assert.NotEqual(original, AutomationProperties.GetName(button));

        (menu, _) = Menus.Open(button);
        var chosen = Menus.Rows(menu).Single(row => row.IsChecked);
        Assert.Equal(reversed, Assert.IsType<SortChoice>(chosen.DataContext));
        Assert.Equal(reversed.Arrow, Assert.IsType<KpIcon>(chosen.Icon).Icon);
        menu.Hide();
        Menus.WaitOutTheExit(menu);
    });

    [Fact]
    public Task Machine_names_use_the_monospace_size_and_words_keep_the_body_size() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-type-", vault =>
        {
            foreach (var title in new[] { ".env.newsletter", "release-checklist", ".env.release", "API_TOKEN", "github.com", "Work email" })
            {
                vault.AddEntry(new VaultEntry { Title = title, Password = _weak });
            }
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "API_TOKEN");
        shell.Frame();

        var list = shell.Named<ListBox>("Rows");
        Assert.True(shell.Window.TryFindResource("KpAccent", shell.Window.ActualThemeVariant, out var token));
        var selected = Assert.IsType<ListBoxItem>(list.ContainerFromItem(entries.Selected));
        var kind = selected.GetVisualDescendants().OfType<IconTile>().Single();
        Assert.Equal(((ISolidColorBrush)token!).Color, ((ISolidColorBrush)kind.Foreground!).Color);
        var names = list.GetVisualDescendants().OfType<MatchText>()
            .Where(text => text.IsEffectivelyVisible && text.Classes.Contains("row-title")).ToDictionary(text => text.Whole!, StringComparer.Ordinal);
        foreach (var title in new[] { ".env.newsletter", "release-checklist", ".env.release", "API_TOKEN" })
        {
            Assert.Contains("mono", names[title].Classes);
            Assert.Equal(12.5, names[title].FontSize);
        }

        foreach (var title in new[] { "github.com", "Work email" })
        {
            Assert.DoesNotContain("mono", names[title].Classes);
            Assert.Equal(13, names[title].FontSize);
        }
    });

    [Fact]
    public Task Pressing_a_sections_heading_folds_it_and_chooses_nothing() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-fold-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        shell.Frame();
        var heading = shell.Window.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("section-fold"));

        shell.Tap(heading);
        RenderedShell.Drain();

        Assert.Null(entries.Selected);
        var folded = entries.ListedRows.OfType<ListSection>().First();
        Assert.True(folded.IsCollapsed);
        Assert.IsType<ListSection>(entries.ListedRows.SkipWhile(row => !ReferenceEquals(row, folded)).Skip(1).FirstOrDefault() ?? folded);
    });

    /// <summary>Two accounts on one site are two rows the arrows choose in turn (A11); the heading over them is passed, never chosen.</summary>
    [Fact]
    public Task The_arrows_walk_past_a_heading_and_through_each_account_on_a_site() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-keys-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        shell.Frame();
        var rows = shell.Named<ListBox>("Rows");
        var listed = entries.ListedRows;
        var at = listed.ToList().FindIndex(row => row is EntryRow { Title: "forum" or "forum (old)" });
        var heading = Assert.IsType<ListSection>(listed[at - 1]);
        Assert.Equal(["forum", "forum (old)"], listed.Skip(at).Take(2).Cast<EntryRow>().Select(row => row.Title).Order(StringComparer.Ordinal));

        var fold = Assert.IsType<ListBoxItem>(rows.ContainerFromItem(heading));
        Assert.Equal(heading.Spoken, AutomationProperties.GetName(fold));
        Assert.True(fold.Focus(NavigationMethod.Tab));
        RenderedShell.Drain();
        Press(shell, PhysicalKey.ArrowDown);
        var first = Assert.IsType<EntryRow>(entries.Selected);
        Press(shell, PhysicalKey.ArrowDown);
        Assert.NotSame(first, entries.Selected);

        // Up from there passes back over the heading without choosing it.
        Press(shell, PhysicalKey.ArrowUp);
        Press(shell, PhysicalKey.Home);
        Assert.IsType<EntryRow>(entries.Selected);
        Assert.IsType<ListSection>(((Avalonia.Visual?)shell.Window.FocusManager?.GetFocusedElement())?.DataContext);
    });

    [Fact]
    public Task A_row_whose_password_needs_review_carries_the_dot_and_says_so() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-list-attention-", Seed);
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.GroupByCommand.Execute(ListGrouping.None);
        shell.Frame();

        var forum = entries.Rows.Single(row => row.Title == "forum");
        Assert.True(forum.NeedsAttention);
        Assert.Contains(Resources.Strings.NeedsReview, forum.ToString(), StringComparison.Ordinal);
        var dotted = shell.Window.GetVisualDescendants().OfType<Border>().Where(dot => dot.Name == "AttentionDot" && dot.IsEffectivelyVisible).Select(dot => dot.DataContext).ToList();
        Assert.Contains(forum, dotted);
        Assert.DoesNotContain(entries.Rows.Single(row => row.Title == "forum (old)"), dotted);
    });

    /// <summary>A letter typed beside an open item leaves the item alone: nothing in its pane changes, and Move's folders are read only when its popover opens.</summary>
    [Fact]
    public Task A_letter_typed_beside_an_open_item_does_no_work_for_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-pane-search-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();

        var changed = new List<string>();
        var pane = shell.Named<Control>("ItemColumn");
        pane.GetVisualDescendants().OfType<Control>().ToList().ForEach(part => part.PropertyChanged += (_, change) => changed.Add($"{part.GetType().Name} {part.Name}: {change.Property.Name}"));
        entries.PropertyChanged += (_, change) => { if (change.PropertyName == nameof(EntriesViewModel.MoveMatches)) { changed.Add(change.PropertyName); } };
        var open = entries.Detail;

        foreach (var typed in new[] { "g", "gi", "git" })
        {
            entries.Search = typed;
            RenderedShell.Drain();
            Assert.Same(open, entries.Detail);
            Assert.Equal("github", (shell.Named<ListBox>("Rows").SelectedItem as EntryRow)?.Title);
        }

        Assert.Empty(changed);

        entries.BeginMoveCommand.Execute(null);
        Assert.Contains(nameof(EntriesViewModel.MoveMatches), changed);
        entries.CloseMoveCommand.Execute(null);
    });

    /// <summary>A search that opens another item reads no vault's folders for Move while its popover is closed.</summary>
    [Fact]
    public Task A_search_that_opens_another_item_leaves_Moves_folders_unread() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-pane-move-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "maple", Password = "m-secret" });
            vault.AddEntry(new VaultEntry { Title = "willow", Password = "w-secret" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        var asked = 0;
        entries.PropertyChanged += (_, change) => asked += change.PropertyName == nameof(EntriesViewModel.MoveMatches) ? 1 : 0;

        foreach (var title in new[] { "maple", "willow", "maple" })
        {
            entries.Search = title;
            RenderedShell.Drain();
            Assert.Equal(title, entries.Detail?.Title);
        }

        Assert.Equal(0, asked);
    });

    /// <summary>A field's row follows its type, and its note being hidden, as either changes while the row shows: what agents get is said for the type it has now, and its value is masked or in the clear.</summary>
    [Fact]
    public Task A_fields_row_follows_its_type_as_it_changes() => HeadlessSession.On(() =>
    {
        var item = new EntryName(string.Empty, "server");
        using var shell = new RenderedShell("keypaste-pane-types-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = item.Title, Username = "me", Password = "s-secret" });
            vault.SetFields(item, [new FieldWrite("Config", "plain words", Protect: false, Type: FieldType.Text)]);
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == item.Title);
        shell.Settle();
        Holds(says: null, masked: false);

        Retype(FieldType.PrivateKey);
        Holds(says: Resources.Strings.AgentsDontGetItsValueUnlessYouAllowItInKeypaste, masked: null);

        Retype(FieldType.Note);
        Holds(says: null, masked: false);

        Field().TypePopoverCommand.Execute(null);
        entries.Detail!.TypePopover!.HideCommand!.Execute(null);
        Holds(says: null, masked: true);

        Field().TypePopoverCommand.Execute(null);
        entries.Detail!.TypePopover!.HideCommand!.Execute(null);
        Holds(says: null, masked: false);

        EntryFieldRow Field() => entries.Detail!.Fields.Single(row => row.Name == "Config");

        void Retype(FieldType type)
        {
            Field().TypePopoverCommand.Execute(null);
            shell.Settle();
            var chosen = entries.Detail!.TypePopover!.Menu.Options.Single(option => option.Type == type);
            chosen.Command.Execute(chosen);
            shell.Settle();
            entries.Detail!.Loosening?.Confirm.Execute(null);
            Eventually.Holds(() => { shell.Settle(); return Field().Type == type; }, TimeSpan.FromSeconds(10), $"the field did not become {type}");
        }

        void Holds(string? says, bool? masked) => Eventually.Holds(
            () =>
            {
                shell.Settle();
                var row = shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(drawn => drawn is { IsEffectivelyVisible: true, DataContext: EntryFieldRow { Name: "Config" } });
                var lines = row.GetVisualDescendants().OfType<Control>().Where(part => part is { Name: "AgentsGetLine", IsEffectivelyVisible: true }).SelectMany(line => line.GetVisualDescendants().OfType<TextBlock>()).Where(text => !string.IsNullOrEmpty(text.Text)).Select(text => text.Text).ToList();
                return (says is null ? lines.Count == 0 : lines.Contains(says)) && (masked is null || row.GetVisualDescendants().OfType<CopyableValue>().First(value => value.IsEffectivelyVisible).Masked == masked);
            },
            TimeSpan.FromSeconds(10), $"the row does not say '{says}' with its value masked: {masked}");
    });

    /// <summary>The open item's editors, problems and history are made when they first show, whole and said aloud as they come, and stay out of sight again after.</summary>
    [Fact]
    public Task An_open_item_makes_its_seldom_shown_parts_only_when_they_show() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-pane-parts-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();

        string[] editors = ["DraftUsername", "ReplacementPassword", "DraftUrl"];
        string[] seldom = [.. editors, "TitleProblem", "TitleSaveProblem", "RenameAgentNote", "VariableLine", "SaveState", "AgentsGetLine", "DatabaseUrlBreaks", "ServerCard", "GeneratedPasswordsCard", "HistoryForm"];
        Assert.DoesNotContain(Named(), seldom.Contains);

        entries.Detail!.EditCommand.Press();
        RenderedShell.Drain();
        Assert.Equal(editors, editors.Intersect(Named(shown: true)));
        Assert.DoesNotContain("TitleProblem", Named());

        entries.Detail.DraftTitle = "a/b";
        RenderedShell.Drain();
        var problem = shell.Named<TextBlock>("TitleProblem");
        Assert.True(problem.IsEffectivelyVisible);
        Assert.Contains("caption", problem.Classes);
        Assert.Equal(problem.Text, shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live")).Text);

        entries.Detail.DraftTitle = "github";
        entries.Detail.CancelCommand.Press();
        RenderedShell.Drain();
        Assert.DoesNotContain(Named(shown: true), seldom.Contains);

        List<string?> Named(bool shown = false) => [.. shell.Window.GetVisualDescendants().OfType<Control>().Where(part => !shown || part.IsEffectivelyVisible).Select(part => part.Name)];
    });

    /// <summary>Details is always shown under its label, with no disclosure, as drawn; History from the item's menu shows the history in the fields' place.</summary>
    [Fact]
    public Task Details_shows_under_its_label_and_History_from_the_menu_replaces_the_fields() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-pane-details-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();

        Assert.True(shell.Named<BoxedTable>("DetailsRows").IsEffectivelyVisible, "Details is not shown");
        Assert.True(shell.Named<Control>("ChangedRow").IsEffectivelyVisible, "Details doesn't say when the item changed");

        // What the item menu's Show history runs.
        entries.Detail!.History.ToggleCommand.Execute(null);
        RenderedShell.Drain();

        Assert.True(entries.Detail.History.IsOpen);
        Assert.True(shell.Named<Control>("HistoryForm").IsEffectivelyVisible, "History did not show");
        Assert.False(shell.Named<Border>("ItemFields").IsEffectivelyVisible, "the fields stayed beside the history");

        var revisions = shell.Named<ListBox>("Revisions");
        revisions.SelectedIndex = 1;
        shell.Frame();
        Assert.True(shell.Named<Border>("CurrentVersion").IsEffectivelyVisible, "the current version isn't over the earlier ones");
        Assert.Equal($"History · {revisions.ItemCount + 1} versions", shell.Named<TextBlock>("HistoryHeading").Text);
        var row = Assert.IsType<ListBoxItem>(revisions.ContainerFromIndex(1));
        Assert.True(row.IsSelected);
        var fill = row.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        var rule = row.GetVisualDescendants().OfType<Separator>().Single(line => line.IsEffectivelyVisible);
        Assert.Equal(1, rule.Bounds.Height);
        Assert.Equal(0, fill.BorderThickness.Bottom);
        Assert.True(rule.TranslatePoint(default, row)!.Value.Y >= fill.TranslatePoint(new Point(0, fill.Bounds.Height), row)!.Value.Y, "the chosen row's fill covers the line under it");
        var restore = RestoreIn(row);
        Assert.True(restore.IsEffectivelyVisible);
        Assert.Equal(1, restore.FindAncestorOfType<HoverActions>()!.Opacity);

        // A row at rest gives its names the room Restore takes only while it shows, by the pointer or the keyboard.
        var resting = Assert.IsType<ListBoxItem>(revisions.ContainerFromIndex(0));
        var names = resting.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "RevisionChanges");
        var whole = names.Bounds.Width;
        Assert.Equal(0, RestoreIn(resting).FindAncestorOfType<HoverActions>()!.Bounds.Width);
        WindowInput.Hover(shell.Window, resting);
        shell.Frame();
        Assert.True(RestoreIn(resting).Bounds.Width > 0);
        Assert.True(names.Bounds.Width < whole - 40, $"the names keep {names.Bounds.Width} of {whole} under Restore");
        WindowInput.Hover(shell.Window, shell.Named<TextBlock>("HistoryHeading"));
        shell.Frame();
        Assert.Equal(whole, names.Bounds.Width);
        Assert.DoesNotContain(RestoreIn(resting).GetVisualDescendants().OfType<TextBlock>(), word => word.IsEffectivelyVisible);
        Assert.Equal("Restore this revision", ControlAutomationPeer.CreatePeerForElement(RestoreIn(resting)).GetName());
        Assert.True(RestoreIn(resting).Focus(NavigationMethod.Tab), "a screen reader can't move to a resting row's Restore");
        shell.Frame();
        Assert.True(RestoreIn(resting).Bounds.Width > 0);
        Assert.Contains(RestoreIn(resting).GetVisualDescendants().OfType<TextBlock>(), word => word.IsEffectivelyVisible && word.Text == "Restore");

        // The list is one stop, so Tab goes on to the chosen version's own Restore.
        row.Focus(NavigationMethod.Tab);

        for (var stops = 0; stops < 10 && !shell.Named<Button>("RestoreRevision").IsFocused; stops++)
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        }

        Assert.True(shell.Named<Button>("RestoreRevision").IsFocused, "Tab doesn't reach the chosen version's Restore");

        static Button RestoreIn(Control row) => row.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "RestoreRow");
    });

    /// <summary>Shift with an arrow and typing a heading's first letter choose rows as plain keys do, never a heading.</summary>
    [Fact]
    public Task Shift_arrows_and_type_ahead_never_choose_a_heading() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-shift-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        var rows = shell.Named<ListBox>("Rows");
        var first = entries.ListedRows.OfType<EntryRow>().First();
        entries.Selected = first;
        RenderedShell.Drain();
        Assert.IsType<ListBoxItem>(rows.ContainerFromItem(first)).Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        shell.Window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Shift);
        shell.Window.KeyReleaseQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Shift);
        RenderedShell.Drain();
        Assert.IsType<EntryRow>(rows.SelectedItem);

        WindowInput.Type(shell.Window, "T");
        RenderedShell.Drain();
        Assert.True(rows.SelectedItem is null or EntryRow, $"the list chose {rows.SelectedItem}");
        Assert.IsType<EntryRow>(entries.Selected);
    });

    /// <summary>The list drawn again under another grouping keeps its chosen row chosen, as the pane keeps the item.</summary>
    [Fact]
    public Task Grouping_again_keeps_the_row_chosen_in_the_list() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-regroup-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        var rows = shell.Named<ListBox>("Rows");
        entries.Selected = entries.Rows.First(row => row.Title == "forum");
        RenderedShell.Drain();

        entries.GroupByCommand.Execute(ListGrouping.Folder);
        RenderedShell.Drain();
        Assert.Same(entries.Selected, rows.SelectedItem);

        entries.GroupByCommand.Execute(ListGrouping.None);
        RenderedShell.Drain();
        Assert.Same(entries.Selected, rows.SelectedItem);

        entries.GroupByCommand.Execute(ListGrouping.Folder);
        entries.GroupByCommand.Execute(ListGrouping.None);
        RenderedShell.Drain();
        Assert.Contains(entries.ListedRows, row => ReferenceEquals(row, entries.Selected));
        Assert.Same(entries.Selected, rows.SelectedItem);
    });

    /// <summary>A heading's row is announced with its fold, as its words say it.</summary>
    [Fact]
    public Task A_headings_row_is_announced_with_its_fold() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-spoken-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        shell.Frame();
        var rows = shell.Named<ListBox>("Rows");
        var heading = entries.ListedRows.OfType<ListSection>().First();

        Assert.Equal(heading.ToString(), Avalonia.Automation.AutomationProperties.GetName(Assert.IsType<ListBoxItem>(rows.ContainerFromItem(heading))));
        Assert.EndsWith("open", heading.ToString(), StringComparison.Ordinal);
    });

    private static readonly string[] _seldomShown = ["RowAgentMark", "RowTell", "ReturnCopies", "RowExpiry", "AttentionDot", "RowTrail"];

    /// <summary>A row makes its mark, second line, dot, days left, vault and Return's hint only once they show, since each letter of a search makes every row on screen again.</summary>
    [Fact]
    public Task A_row_makes_its_seldom_shown_parts_only_when_they_show() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-parts-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "plain", Username = "me", Password = "Zr8$wq1Np0aE-long-enough-1" });
            vault.AddEntry(new VaultEntry { Title = "other", Username = "plainly", Password = "Kp3@vB8nQ2xL-long-enough-2" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Settle();
        Assert.Empty(Parts("plain"));

        // Found by its title, which the row draws, or by its username, which the second line says.
        entries.Search = "plain";
        shell.Settle();
        Assert.Empty(Parts("plain"));
        var tell = Assert.IsType<MatchText>(Assert.Single(Parts("other")));
        Assert.Equal(("RowTell", "username plainly"), (tell.Name, tell.Whole));
        Assert.Equal(tell.Whole, ToolTip.GetTip(tell));
        Assert.True(tell.IsEffectivelyVisible && tell.Bounds.Width > 0);

        // With no item to read, a part has nothing to show either.
        var emptied = RowOf(shell, "plain").GetVisualDescendants().OfType<Grid>().First(grid => grid.Classes.Contains("item-row"));
        emptied.DataContext = null;
        shell.Settle();
        Assert.DoesNotContain(emptied.GetVisualDescendants().OfType<Control>(), part => _seldomShown.Contains(part.Name));

        IReadOnlyList<Control> Parts(string title) => [.. RowOf(shell, title).GetVisualDescendants().OfType<Control>().Where(part => _seldomShown.Contains(part.Name))];
    });

    /// <summary>A part that comes while its row is on screen is drawn, named for a screen reader and explained by its tip at once, in the row's own direction and text size, and goes when its state ends.</summary>
    [Fact]
    public Task A_part_that_comes_while_its_row_shows_is_whole_at_once() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-row-late-parts-", vault => vault.AddEntry(new VaultEntry { Title = "deploy key", Username = "me", Password = "Zr8$wq1Np0aE-long-enough-1" }));
        shell.Window.FlowDirection = FlowDirection.RightToLeft;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Settle();
        var row = entries.Rows.Single(item => item.Title == "deploy key");
        var drawn = RowOf(shell, "deploy key");
        Assert.DoesNotContain(drawn.GetVisualDescendants().OfType<Border>(), part => part.Name is "RowAgentMark" or "AttentionDot");

        row.Apply(Released(row.Title), AppClock.Start);
        row.NeedsAttention = true;
        shell.Window.UpdateLayout();

        var mark = drawn.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "RowAgentMark");
        var dot = drawn.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "AttentionDot");
        Assert.Same(drawn, RowOf(shell, "deploy key"));
        Assert.All(new[] { mark, dot }, part => Assert.True(part is { IsEffectivelyVisible: true, FlowDirection: FlowDirection.RightToLeft } && part.Bounds.Width > 0));
        Assert.Equal(row.AgentMarkWords, AutomationProperties.GetName(mark));
        Assert.Equal(row.AgentMarkWords, ToolTip.GetTip(mark));
        Assert.Equal(Resources.Strings.NeedsReview, ToolTip.GetTip(dot));

        row.Apply(EntryActivity.Build([], string.Empty, ApproverActivity.None, [], AppClock.Start, []), AppClock.Start);
        row.NeedsAttention = false;
        shell.Window.UpdateLayout();
        Assert.False(mark.IsEffectivelyVisible || dot.IsEffectivelyVisible);
    });

    private static EntryActivity Released(string title) => EntryActivity.Build(
        [], string.Empty, ApproverActivity.None,
        [new ReleaseSeen(title, "claude-code", "always allowed", AppClock.Start.AddMinutes(-4))],
        AppClock.Start, [new AgentReach("claude-code", (_, _, _) => ExposureReach.Entry)]);

    private static ListBoxItem RowOf(RenderedShell shell, string title) =>
        shell.Named<ListBox>("Rows").GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.DataContext is EntryRow { } item && item.Title == title);

    /// <summary>A row's dot follows Security's check, which may finish after the list is drawn.</summary>
    [Fact]
    public Task A_rows_dot_follows_a_check_that_finishes_after_the_list_draws() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-list-late-check-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "forum", Username = "me", Password = "Zr8$wq1Np0aE-long-enough-1", Url = "https://forum.example.com" });
            vault.AddEntry(new VaultEntry { Title = "forum (old)", Username = "old me", Password = "Kp3@vB8nQ2xL-long-enough-2", Url = "https://www.example.com" });
        });
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        Assert.DoesNotContain(Dotted(shell), row => row is EntryRow);

        var forum = new EntryName(string.Empty, "forum");
        Assert.True(shell.Session.Unlocked!.UpdateEntry(shell.Session.Unlocked.Find(forum)! with { Password = _weak }));
        shell.Shell.Recommendations.Check();
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        RenderedShell.Drain();

        shell.Frame();
        Assert.Equal(["forum"], Dotted(shell).OfType<EntryRow>().Select(row => row.Title));
    });

    /// <summary>Favorites with nothing starred counts 0 and offers no kinds to narrow by; a kind that finds nothing keeps the menu that undoes it (402).</summary>
    [Fact]
    public Task Favorites_with_nothing_starred_counts_0_and_offers_no_kinds() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-favorites-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Place = ItemPlace.Favorites;
        shell.Frame();
        var kinds = shell.Named<Button>("KindMenu");

        Assert.Equal("Star an item to keep it here", entries.ListEmptyNote);
        Assert.Equal("0", shell.Named<TextBlock>("ListCount").Text);
        Assert.True(shell.Named<Button>("SortMenu").IsVisible);
        Assert.False(kinds.IsVisible);

        // Its line, with no link under it, stands in the middle of the list.
        var empty = shell.Named<EmptyState>("ListEmpty");
        var line = empty.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_Text");
        var list = empty.GetVisualParent<Panel>()!;
        Assert.Equal(list.Bounds.Height / 2, line.TranslatePoint(new Point(0, line.Bounds.Height / 2), list)!.Value.Y, 0.51);

        entries.ChooseKindCommand.Execute(ItemPlace.Notes);
        shell.Frame();
        Assert.Empty(entries.Rows);
        Assert.True(kinds.IsVisible);

        entries.Place = ItemPlace.All;
        entries.ChooseKindCommand.Execute(ItemPlace.All);
        shell.Frame();
        Assert.True(kinds.IsVisible);
    });

    /// <summary>A new vault's list offers the two ways to a first item in the window's own size, and nothing to sort or narrow, until it has one.</summary>
    [Fact]
    public Task An_empty_vault_offers_new_item_and_import() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-empty-", Empty, fileName: "Personal.kdbx", picker: new FakeVaultFilePicker());
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();

        var add = shell.Named<Button>("NewItemFromEmpty");
        var import = shell.Named<Button>("ImportFromEmpty");
        Assert.Equal(("New item", "Import"), (add.Content, import.Content));
        Assert.All(new[] { add, import }, link => Assert.True(link is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && link.Classes.Contains("link")));
        Assert.Equal("0", shell.Named<TextBlock>("ListCount").Text);
        Assert.False(shell.Named<Button>("SortMenu").IsVisible);
        Assert.False(shell.Named<Button>("KindMenu").IsVisible);
        Assert.Equal("Search Personal", shell.Shell.SearchPlaceholder);

        // The links take a click: the list lies under them.
        shell.Shell.SearchBar.Run("nothing");
        shell.Frame();
        Assert.False(add.IsVisible || import.IsVisible);
        shell.Tap(shell.Named<Button>("ClearSearch"));
        Assert.Equal(string.Empty, entries.Search);
        shell.Frame();

        shell.Tap(import);
        Assert.True(shell.Shell.HasImport);
        shell.Shell.ImportSheet!.CancelCommand.Execute(null);
        shell.Frame();

        shell.Tap(add);
        RenderedShell.Drain();

        Assert.Equal(ItemTemplate.Login, entries.NewItem!.Template);
        Assert.False(shell.Named<EmptyState>("ListEmpty").IsVisible);
        entries.NewItem.Title = "first";
        entries.ConfirmAddCommand.Execute(null);
        RenderedShell.Drain();

        Assert.Equal(["first"], entries.Rows.Select(row => row.Title));
        Assert.True(shell.Named<Button>("SortMenu").IsVisible && shell.Named<Button>("KindMenu").IsVisible);
        Assert.Equal("Search 1 item", shell.Shell.SearchPlaceholder);

        static void Empty(Vault vault)
        {
            foreach (var entry in vault.ReadEntries())
            {
                Assert.NotEqual(DeletionOutcome.NothingMatched, vault.RemoveEntry(new EntryName(entry.GroupPath, entry.Title) { Uuid = entry.Uuid }));
            }

            vault.EmptyRecycleBin();
        }
    });

    // The rows whose attention dot is drawn.
    private static List<object?> Dotted(RenderedShell shell) =>
        [.. shell.Window.GetVisualDescendants().OfType<Border>().Where(dot => dot.Name == "AttentionDot" && dot.IsEffectivelyVisible).Select(dot => dot.DataContext)];

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }
}
