using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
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

    [Fact]
    public Task The_arrows_walk_past_a_heading_and_Return_on_a_same_site_row_unfolds_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-list-keys-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        shell.Frame();
        var rows = shell.Named<ListBox>("Rows");
        var site = entries.ListedRows.OfType<SiteRow>().Single();
        Assert.Equal("example.com", site.Site);

        Assert.IsType<ListBoxItem>(rows.ContainerFromItem(site)).Focus(NavigationMethod.Tab);
        RenderedShell.Drain();
        Press(shell, PhysicalKey.Enter);

        Assert.True(entries.ListedRows.OfType<SiteRow>().Single().IsExpanded);
        Assert.Null(entries.Selected);

        Press(shell, PhysicalKey.ArrowDown);
        Assert.NotNull(entries.Selected);
        Assert.True(entries.IsUnderSite(entries.Selected!));

        // Up from there passes back over the same-site row and the heading without choosing either.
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
        entries.ToggleSiteCommand.Execute(entries.ListedRows.OfType<SiteRow>().Single());
        shell.Frame();

        var forum = entries.Rows.Single(row => row.Title == "forum");
        Assert.True(forum.NeedsAttention);
        Assert.Contains(Resources.Strings.NeedsReview, forum.ToString(), StringComparison.Ordinal);
        Assert.True(entries.ListedRows.OfType<SiteRow>().Single().NeedsAttention);
        var dotted = shell.Window.GetVisualDescendants().OfType<Border>().Where(dot => dot.Name == "AttentionDot" && dot.IsEffectivelyVisible).Select(dot => dot.DataContext).ToList();
        Assert.Contains(forum, dotted);
        Assert.DoesNotContain(entries.Rows.Single(row => row.Title == "forum (old)"), dotted);
    });

    /// <summary>Details is always shown under its label, with no disclosure, as drawn; History from the item's menu shows the history in the fields' place.</summary>
    [Fact]
    public Task Details_shows_under_its_label_and_History_from_the_menu_replaces_the_fields() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-pane-details-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();

        Assert.True(shell.Named<Border>("DetailsRows").IsEffectivelyVisible, "Details is not shown");
        Assert.True(shell.Named<Control>("ChangedRow").IsEffectivelyVisible, "Details doesn't say when the item changed");

        // What the item menu's Show history runs.
        entries.Detail!.History.ToggleCommand.Execute(null);
        RenderedShell.Drain();

        Assert.True(entries.Detail.History.IsOpen);
        Assert.True(shell.Named<Control>("HistoryForm").IsEffectivelyVisible, "History did not show");
        Assert.False(shell.Named<Border>("ItemFields").IsEffectivelyVisible, "the fields stayed beside the history");
    });

    /// <summary>Shift with an arrow and typing a heading's first letter choose rows as plain keys do, never a heading or a same-site row.</summary>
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

        // Unfolding and folding the chosen row's same-site row draws the list again around it.
        var site = entries.ListedRows.OfType<SiteRow>().Single();
        entries.ToggleSiteCommand.Execute(site);
        RenderedShell.Drain();
        entries.ToggleSiteCommand.Execute(entries.ListedRows.OfType<SiteRow>().Single());
        RenderedShell.Drain();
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

    /// <summary>A same-site row's dot follows Security's check, which may finish after the list is drawn.</summary>
    [Fact]
    public Task A_same_site_rows_dot_follows_a_check_that_finishes_after_the_list_draws() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-list-late-check-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "forum", Username = "me", Password = "Zr8$wq1Np0aE-long-enough-1", Url = "https://forum.example.com" });
            vault.AddEntry(new VaultEntry { Title = "forum (old)", Username = "old me", Password = "Kp3@vB8nQ2xL-long-enough-2", Url = "https://www.example.com" });
        });
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        Assert.False(entries.ListedRows.OfType<SiteRow>().Single().NeedsAttention);

        var forum = new EntryName(string.Empty, "forum");
        Assert.True(shell.Session.Unlocked!.UpdateEntry(shell.Session.Unlocked.Find(forum)! with { Password = _weak }));
        shell.Shell.Recommendations.Check();
        await shell.Shell.Recommendations.Checking.ConfigureAwait(true);
        RenderedShell.Drain();

        var site = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("site-fold"));
        Assert.Contains(site.GetVisualDescendants().OfType<Border>(), dot => dot.Classes.Contains("attention") && dot.IsEffectivelyVisible);
    });

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }
}
