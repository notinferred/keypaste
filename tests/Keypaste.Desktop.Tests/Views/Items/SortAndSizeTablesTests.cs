using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Security;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

[Trait("Level", "UI")]
public sealed class SortAndSizeTablesTests
{
    private static Rect InWindow(Visual control, TopLevel window) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);

    private static List<string> Titles(EntriesViewModel entries) => [.. entries.Rows.Select(row => row.Title)];

    private static void Press(RenderedShell shell, Control control)
    {
        var at = InWindow(control, shell.Window).Center;
        shell.Window.MouseMove(at);
        shell.Window.MouseDown(at, MouseButton.Left);
        shell.Window.MouseUp(at, MouseButton.Left);
        shell.Frame();
    }

    private static List<string> Secrets(LogViewModel log) => [.. log.Rows.Select(row => row.Secrets)];

    private static RenderedShell ShellWith(string prefix, int width, int height, params string[] titles)
    {
        var shell = new RenderedShell(
            prefix,
            vault =>
            {
                foreach (var title in titles)
                {
                    vault.AddEntry(new VaultEntry { Title = title, Password = "a password no row holds" });
                }
            });
        shell.Window.Width = width;
        shell.Window.Height = height;
        return shell;
    }

    private static EntriesViewModel Items(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Frame();
        return entries;
    }

    [Fact]
    public void Text_compares_without_case_and_every_row_ties_the_same_way()
    {
        Assert.Equal(0, TableSorting.CompareText("github", "GitHub"));
        Assert.True(TableSorting.CompareText("apple", "Banana") < 0);

        (string Name, int At)[] rows = [("b", 1), ("A", 2), ("a", 3), (string.Empty, 4)];
        var ascending = TableSorting.Sorted(rows, new TableOrder("name", false), static (row, _) => new SortValue(row.Name), static (left, right) => right.At.CompareTo(left.At));
        var descending = TableSorting.Sorted(rows, new TableOrder("name", true), static (row, _) => new SortValue(row.Name), static (left, right) => right.At.CompareTo(left.At));

        Assert.Equal([3, 2, 1, 4], ascending.Select(row => row.At));
        Assert.Equal([1, 3, 2, 4], descending.Select(row => row.At));
    }

    [Fact]
    public void What_has_no_time_sorts_last_in_either_direction()
    {
        (long? Ticks, int At)[] rows = [(null, 1), (5, 2), (long.MaxValue, 3)];

        Assert.Equal([3, 2, 1], TableSorting.Sorted(rows, new TableOrder("t", true), static (row, _) => SortValue.At(row.Ticks), static (_, _) => 0).Select(row => row.At));
        Assert.Equal([2, 3, 1], TableSorting.Sorted(rows, new TableOrder("t", false), static (row, _) => SortValue.At(row.Ticks), static (_, _) => 0).Select(row => row.At));
    }

    [Fact]
    public void A_press_sorts_again_reverses_and_a_time_column_starts_at_the_newest()
    {
        var table = TableStates.NewItems();

        Assert.Equal(new TableOrder(TableStates.Recent, Descending: true), table.Order);
        Assert.True(table.IsOwnWay);
        Assert.Equal("Name, not sorted", table.HeadName(TableStates.Title));

        table.Press(TableStates.Title);
        Assert.Equal(new TableOrder(TableStates.Title, false), table.Order);
        Assert.Equal("Name, sorted ascending", table.HeadName(TableStates.Title));

        table.Press(TableStates.Title);
        Assert.Equal("Name, sorted descending", table.HeadName(TableStates.Title));
        Assert.False(table.IsOwnWay);

        table.Press(TableStates.Modified);
        Assert.Equal("Changed, sorted newest first", table.HeadName(TableStates.Modified));
        table.Press(TableStates.Modified);
        Assert.Equal("Changed, sorted oldest first", table.HeadName(TableStates.Modified));

        table.Reset();
        Assert.Equal(new TableOrder(TableStates.Recent, Descending: true), table.Order);
        Assert.True(table.IsOwnWay);
    }

    /// <summary>The Recent menu: a sort runs its own way and keeps its way when chosen again; Ascending and Descending turn the sort in force.</summary>
    [Fact]
    public void The_menu_chooses_a_sort_and_its_way_apart()
    {
        var table = TableStates.NewItems();
        var changes = 0;
        table.OrderChanged += () => changes++;

        table.Choose(TableStates.Kind);
        Assert.Equal(new TableOrder(TableStates.Kind, false), table.Order);
        table.Choose(TableStates.Kind);
        Assert.Equal(new TableOrder(TableStates.Kind, false), table.Order);
        Assert.Equal(1, changes);

        table.Run(descending: true);
        Assert.Equal(new TableOrder(TableStates.Kind, true), table.Order);
        table.Run(descending: true);
        Assert.Equal(2, changes);

        table.Choose(TableStates.Recent);
        Assert.Equal(new TableOrder(TableStates.Recent, true), table.Order);
        Assert.True(table.IsOwnWay);
    }

    [Fact]
    public void A_sort_by_a_column_the_window_dropped_holds_only_while_it_shows()
    {
        var table = TableStates.NewItems();
        var changes = 0;
        table.OrderChanged += () => changes++;
        table.Press(TableStates.Kind);
        changes = 0;

        table.Show(TableStates.Kind, shows: false);
        Assert.Equal(TableStates.Recent, table.Order?.Column);
        Assert.Equal(1, changes);

        table.Show(TableStates.Kind, shows: true);
        Assert.Equal(new TableOrder(TableStates.Kind, false), table.Order);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Each_table_reads_back_what_it_kept_and_leaves_anything_else_as_its_own()
    {
        var states = new TableStates();
        Assert.Null(states.SortsText);

        states.Items.Press(TableStates.Kind);
        states.Trash.Press(TableStates.Title);

        var read = TableStates.Read(states.SortsText);

        Assert.Equal("items:kind:asc,trash:title:asc", states.SortsText);
        Assert.Equal(states.Items.Order, read.Items.Order);
        Assert.Equal(states.Trash.Order, read.Trash.Order);

        var odd = TableStates.Read("items:password:asc,trash:title:up,nothing");

        Assert.Equal(TableStates.Recent, odd.Items.Order?.Column);
        Assert.Equal(TableStates.Deleted, odd.Trash.Order!.Value.Column);
    }

    [Fact]
    public Task The_selected_row_stays_selected_and_in_view_and_the_pane_stays_open_through_a_sort() => HeadlessSession.On(() =>
    {
        using var shell = ShellWith("keypaste-table-selection-", 1280, 800, [.. Enumerable.Range(0, 60).Select(number => $"item {number:00}")]);
        var entries = Items(shell);
        var rows = shell.Named<ListBox>("Rows");

        entries.Selected = entries.Rows.First(row => row.Title == "item 00");
        shell.Frame();
        var pane = entries.Detail;
        Assert.NotNull(pane);

        entries.Table.Press(TableStates.Title);
        entries.Table.Press(TableStates.Title);
        shell.Frame();

        Assert.Same(pane, entries.Detail);
        Assert.Equal("item 00", entries.Selected!.Title);
        var selected = Assert.IsType<EntryRow>(rows.SelectedItem);
        Assert.Equal("item 00", selected.Title);
        var container = rows.ContainerFromItem(selected);
        Assert.NotNull(container);
        Assert.True(InWindow(rows, shell.Window).Intersects(InWindow(container, shell.Window)), "the selected row left the list's view");
    });

    [Fact]
    public Task Sorting_applies_to_what_the_search_kept_and_never_clears_a_held_row() => HeadlessSession.On(() =>
    {
        using var shell = ShellWith("keypaste-table-search-", 1280, 800, "needle b", "needle a", "other");
        var entries = Items(shell);

        entries.Search = "needle";
        entries.Table.Press(TableStates.Title);
        Assert.Equal(["needle a", "needle b"], Titles(entries));

        entries.Table.Press(TableStates.Title);
        Assert.Equal(["needle b", "needle a"], Titles(entries));
        Assert.Equal("needle", entries.Search);
    });

    [Fact]
    public Task A_press_shows_in_what_the_window_would_keep_and_Reset_takes_it_back() => HeadlessSession.On(() =>
    {
        using var shell = ShellWith("keypaste-table-kept-", 1280, 800, "beta");
        var entries = Items(shell);
        var tables = shell.Commands.All.Single(command => command.Header == "Reset list order");

        Assert.False(tables.CanRun());
        Assert.Null(shell.Shell.Tables.SortsText);

        entries.SortByCommand.Press(TableStates.Kind);
        Assert.True(tables.CanRun());
        Assert.Equal("items:kind:asc", shell.Shell.Tables.SortsText);

        tables.Run();
        shell.Frame();
        Assert.Null(shell.Shell.Tables.SortsText);
        Assert.Equal("Kind, not sorted", entries.SortChoices.Single(choice => choice.Column == TableStates.Kind).Spoken);
    });

    [Fact]
    public Task Trash_keeps_what_is_selected_through_a_sort_and_a_confirmation_stays_armed() => HeadlessSession.On(() =>
    {
        using var shell = ShellWith("keypaste-table-trash-", 1280, 800, "zeta", "Alpha");
        var entries = Items(shell);

        foreach (var title in new[] { "zeta", "Alpha" })
        {
            entries.Selected = entries.Rows.First(row => row.Title == title);
            entries.DeleteCommand.Press();
        }

        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        trash.Load();
        shell.Frame();
        var list = shell.Window.GetVisualDescendants().OfType<ListBox>().Single(box => AutomationProperties.GetName(box) == "Deleted items");
        trash.Selected = trash.Rows.First(row => row.Title == "zeta");
        shell.Frame();
        trash.PurgeCommand.Execute(null);
        Assert.True(trash.IsConfirmingPurge);

        trash.SortByCommand.Press(TableStates.Title);

        Assert.Equal(["Alpha", "zeta"], trash.Rows.Select(row => row.Title).Where(title => title is "Alpha" or "zeta"));
        Assert.Equal("zeta", trash.Selected!.Title);
        Assert.True(trash.IsConfirmingPurge);
        Assert.Equal("zeta", Assert.IsType<TrashRow>(list.SelectedItem).Title);
        Assert.Contains("zeta", trash.PurgePrompt, StringComparison.Ordinal);

        trash.CancelPurgeCommand.Execute(null);
    });

    [Fact]
    public void A_log_whose_clock_stepped_back_still_reads_newest_first_by_time()
    {
        using var home = new TempAuditHome();
        home.AppendAt(AppClock.Start, "env/dev/FIRST");
        home.AppendAt(AppClock.Start.AddMinutes(60), "env/dev/SECOND");
        home.AppendAt(AppClock.Start.AddMinutes(-60), "env/dev/THIRD");

        var screen = new LogViewModel(home.Home);

        Assert.Equal(["SECOND", "FIRST", "THIRD"], Secrets(screen));
    }
}
