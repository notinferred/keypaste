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
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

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

    /// <summary>A table of six columns, the narrowest two fixed and the rest shares, to size.</summary>
    private static TableState Sized() => new(
        "sized",
        [
            new("time", () => "Time", 84, IsShare: false, Least: 84, IsTime: true),
            new("actor", () => "Actor", 110, IsShare: false, Least: 56),
            new("action", () => "Action", 100, IsShare: false, Least: 56),
            new("secrets", () => "Values", 1.2, IsShare: true, Least: 64),
            new("where", () => "Where", 1, IsShare: true, Least: 56),
            new("result", () => "Result", 0.8, IsShare: true, Least: 120),
        ],
        new TableOrder("time", Descending: true, AsRowsArrive: true));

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

        Assert.Equal(new TableOrder(TableStates.Modified, Descending: true), table.Order);
        Assert.True(table.IsOwnWay);
        Assert.Equal("Title, not sorted", table.HeadName(TableStates.Title));

        table.Press(TableStates.Title);
        Assert.Equal(new TableOrder(TableStates.Title, false), table.Order);
        Assert.Equal("Title, sorted ascending", table.HeadName(TableStates.Title));

        table.Press(TableStates.Title);
        Assert.Equal("Title, sorted descending", table.HeadName(TableStates.Title));
        Assert.False(table.IsOwnWay);

        table.Press(TableStates.LastUsed);
        Assert.Equal("Last used, sorted newest first", table.HeadName(TableStates.LastUsed));
        table.Press(TableStates.LastUsed);
        Assert.Equal("Last used, sorted oldest first", table.HeadName(TableStates.LastUsed));

        table.Reset();
        Assert.Equal(new TableOrder(TableStates.Modified, Descending: true), table.Order);
        Assert.True(table.IsOwnWay);
    }

    [Fact]
    public void A_sort_by_a_column_the_window_dropped_holds_only_while_it_shows()
    {
        var table = TableStates.NewItems();
        var changes = 0;
        table.OrderChanged += () => changes++;
        table.Press(TableStates.Username);
        changes = 0;

        table.Show(TableStates.Username, shows: false);
        Assert.Equal(TableStates.Modified, table.Order?.Column);
        Assert.Equal(1, changes);

        table.Show(TableStates.Username, shows: true);
        Assert.Equal(new TableOrder(TableStates.Username, false), table.Order);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Resizing_moves_one_edge_and_stops_at_each_columns_least()
    {
        var table = Sized();
        double[] drawn = [84, 110, 100, 300, 200, 100];

        table.Resize("actor", 0, drawn);
        Assert.Null(table.Widths);

        table.Resize("actor", 30, drawn);
        Assert.Equal([84d, 140d, 70d, 300d, 200d, 100d], table.Widths!);

        table.Resize("actor", -1000, drawn);
        Assert.Equal([84d, 56d, 154d, 300d, 200d, 100d], table.Widths!);

        table.Resize("actor", 1000, drawn);
        Assert.Equal([84d, 154d, 56d, 300d, 200d, 100d], table.Widths!);
    }

    [Fact]
    public void An_edge_beside_a_dropped_column_moves_the_next_column_showing()
    {
        var table = Sized();
        double[] drawn = [84, 110, 100, 300, 0, 140];

        table.Resize("secrets", 20, drawn);

        Assert.Equal(320, table.Widths![3]);
        Assert.Equal(120, table.Widths![5]);
        Assert.True(table.Widths![4] > 0, "the Where column comes back with a width");
    }

    [Fact]
    public void Each_table_reads_back_what_it_kept_and_leaves_anything_else_as_its_own()
    {
        var states = new TableStates();
        Assert.Null(states.SortsText);
        Assert.Null(states.WidthsText);

        states.Items.Press(TableStates.Url);
        states.Trash.Press(TableStates.Title);

        var read = TableStates.Read(states.SortsText, states.WidthsText);

        Assert.Equal("items:url:asc,trash:title:asc", states.SortsText);
        Assert.Equal(states.Items.Order, read.Items.Order);
        Assert.Equal(states.Trash.Order, read.Trash.Order);

        var odd = TableStates.Read("items:password:asc,trash:title:up,nothing", "items:1,2;log:1,2,3,4,5,x");

        Assert.Equal(TableStates.Modified, odd.Items.Order?.Column);
        Assert.Null(odd.Items.Widths);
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
        Assert.Null(shell.Shell.Tables.WidthsText);

        entries.SortByCommand.Press(TableStates.Username);
        Assert.True(tables.CanRun());
        Assert.Equal("items:username:asc", shell.Shell.Tables.SortsText);

        tables.Run();
        shell.Frame();
        Assert.Null(shell.Shell.Tables.SortsText);
        Assert.Equal("Username, not sorted", entries.SortChoices.Single(choice => choice.Column == TableStates.Username).Spoken);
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
