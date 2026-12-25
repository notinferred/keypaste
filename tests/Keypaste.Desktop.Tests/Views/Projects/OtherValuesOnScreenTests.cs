using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>Another copy's values on the screen: a mark in the cell, a box to compare and choose in, the list of them all and the project's dot.</summary>
[Trait("Level", "UI")]
public sealed class OtherValuesOnScreenTests
{
    private const string _older = "zq-made-up-laptop";
    private const string _inUse = "made-up-session-dev";

    [Fact]
    public Task The_mark_opens_a_box_where_each_value_has_its_eye_and_a_choice_closes_it() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project, ("SESSION_SECRET", _older));
        var cell = Cell(shell, "SESSION_SECRET", "dev");
        shell.Tap(Mark(cell));
        shell.Settle();
        var box = Box(cell);
        var eyes = box.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("icon") && button.IsVisible).ToList();
        Assert.Equal(2, eyes.Count);
        Assert.Equal([Strings.Keep, Strings.UseIt], Choices(box).Select(button => (string)button.Content!));

        foreach (var eye in eyes)
        {
            eye.Command!.Execute(null);
        }

        shell.Settle();
        Assert.Equal([_inUse, _older], box.GetVisualDescendants().OfType<RevealedValue>().Where(value => value.IsEffectivelyVisible).Select(value => ((TableValue)value.Source!).Text));
        TellsNothing(box, _older, _inUse);

        Choices(box)[1].Command!.Execute(null);
        shell.Settle();
        Assert.Null(cell.Opened);
        Assert.All(project.Table.OtherRows[0].Sides, side => Assert.True(side.Value.IsMasked));
        Assert.Contains(Words(cell), run => run == Strings.OtherCopy);
        AutomationSurface.AssertNothingExposes(shell.Window, _older);
    });

    [Fact]
    public Task Another_copys_removal_offers_Remove_and_the_empty_cell_still_says_what_was_chosen() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project, ("SESSION_SECRET", null));
        var cell = Cell(shell, "SESSION_SECRET", "dev");
        shell.Tap(Mark(cell));
        shell.Settle();
        Assert.Equal([Strings.Keep, Strings.Remove], Choices(Box(cell)).Select(button => (string)button.Content!));

        Choices(Box(cell))[1].Command!.Execute(null);
        shell.Settle();

        Assert.False(project.Table.Find("SESSION_SECRET")!["dev"].HasValue);
        Assert.Equal(Strings.OtherCopy, Assert.Single(Mark(Cell(shell, "SESSION_SECRET", "dev")).GetVisualDescendants().OfType<TextBlock>()).Text);
    });

    [Fact]
    public Task With_the_keyboard_the_cells_first_action_opens_the_box() => HeadlessSession.On(() =>
    {
        using var shell = Open(out _, ("SESSION_SECRET", _older));
        var cell = Cell(shell, "SESSION_SECRET", "dev");
        cell.Focus(NavigationMethod.Directional);
        shell.Settle();

        var first = cell.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("table-action"));
        Assert.Equal(UseText.ChooseTheValueOf("SESSION_SECRET in dev"), AutomationProperties.GetName(first));
        first.Command!.Execute(null);
        shell.Settle();

        Assert.NotNull(Box(cell));
    });

    [Theory]
    [InlineData(1280)]
    [InlineData(760)]
    public Task The_filter_lists_both_values_and_a_click_on_one_chooses_it(int width) => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project, ("ALGOLIA_API_KEY", _older), ("SESSION_SECRET", _older));
        shell.Window.Width = width;
        shell.Settle();
        shell.Tap(shell.Named<ToggleButton>("ShowOther"));
        shell.Settle();
        var list = shell.Named<OtherValuesView>("OtherValues");
        Assert.True(list.IsEffectivelyVisible);
        Assert.False(shell.Named<TableGrid>("Table").IsEffectivelyVisible);
        Assert.Contains(Strings.NotHere, Words(list));

        var sides = list.GetVisualDescendants().OfType<RadioButton>().ToList();
        Assert.Equal(4, sides.Count);
        shell.Tap(sides[1]);
        shell.Tap(sides[2]);
        shell.Settle();
        Assert.Equal([false, true, true, false], sides.Select(side => side.IsChecked == true));
        Assert.Equal([true, false], project.Table.OtherRows.Select(row => row.Others[0].IsChosen));

        foreach (var side in project.Table.OtherRows.SelectMany(row => row.Sides))
        {
            side.ToggleRevealCommand.Execute(null);
        }

        shell.Settle();
        TellsNothing(list, _older, _inUse);

        shell.Tap(shell.Named<Button>("KeepAll"));
        shell.Settle();
        Assert.Equal((2, 0), (project.Table.ChangeCount, project.Table.OtherCount));
        Assert.All(project.Table.OtherRows, row => Assert.True(row.InUse.IsChosen));

        project.Table.AddKey("NEW_KEY");
        shell.Settle();
        Assert.True(shell.Named<TableGrid>("Table").IsEffectivelyVisible);
    });

    [Fact]
    public Task The_sidebar_marks_a_project_that_waits_until_its_choice_is_saved() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project, ("SESSION_SECRET", _older));
        Assert.Equal([ProjectTableSample.Shopfront], Waiting(shell));
        Assert.Contains(UseText.ProjectWithOtherValues(ProjectTableSample.Shopfront), shell.Shell.SidebarRows.OfType<ProjectRow>().Select(row => row.Title));

        project.Table.KeepAll();
        shell.Settle();
        Assert.Equal([ProjectTableSample.Shopfront], Waiting(shell));

        project.Table.SaveAllAsync().Finish();
        shell.Settle();
        Assert.Empty(Waiting(shell));
        Assert.False(shell.Named<ToggleButton>("ShowOther").IsVisible);
    });

    [Fact]
    public Task A_deleted_project_stays_in_the_sidebar_while_something_waits() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-other-deleted-", ProjectTableSample.Fill, written: path =>
        {
            Arrive(path, ("SESSION_SECRET", _older));
            using var vault = ClaimedVault.Open(path, RenderedShell.Master);
            Assert.True(ProjectDeletion.Preview(vault, ProjectTableSample.Shopfront).TryApply(vault, out var problem), problem);
            vault.Save();
        });
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        Assert.Contains(ProjectTableSample.Shopfront, projects.Projects);
        projects.OpenCommand.Press(ProjectTableSample.Shopfront);
        shell.Settle();
        Assert.Equal([ProjectTableSample.Shopfront], Waiting(shell));
        Assert.Contains(Strings.NotHere, Words(shell.Named<OtherValuesView>("OtherValues")));

        var table = projects.OpenProject!.Table;
        table.KeepAll();
        Assert.Equal(1, table.ChangeCount);
        table.SaveAllAsync().Finish();
        shell.Settle();
        Assert.Null(projects.Error);
        Assert.False(table.HasOthers);
        Assert.Empty(shell.Session.Read(OtherValues.Read, []));
        Assert.Empty(Waiting(shell));

        projects.OpenCommand.Press(ProjectTableSample.Billing);
        shell.Settle();
        Assert.DoesNotContain(shell.Shell.SidebarRows.OfType<ProjectRow>(), row => row.Name == ProjectTableSample.Shopfront);
    });

    [Fact]
    public Task Locking_drops_what_was_chosen_and_the_question_stays() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project, ("SESSION_SECRET", _older));
        project.Table.UseAll();
        shell.Settle();
        shell.Session.Lock(VaultLockReason.Idle);
        shell.UntilLocked();

        using var vault = ClaimedVault.Open(Path.Combine(shell.Home, "vault.kdbx"), RenderedShell.Master);
        Assert.Equal(["SESSION_SECRET"], OtherValues.Read(vault).Select(key => key.Key));
        Assert.Equal(_inUse, ProjectTable.ReadValue(vault, ProjectTableSample.Shopfront, "SESSION_SECRET", "dev"));
    });

    private static List<string> Waiting(RenderedShell shell) => [.. shell.Shell.SidebarRows.OfType<ProjectRow>().Where(row => row.HasOtherValues).Select(row => row.Name)];

    private static TableCellView Cell(RenderedShell shell, string key, string environment) =>
        shell.Window.GetVisualDescendants().OfType<TableCellView>().Single(cell => cell.Cell!.Row.Name == key && cell.Cell.Environment == environment);

    private static IEnumerable<string> Words(Visual shown) => shown.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? string.Empty);

    private static Button Mark(TableCellView cell) => cell.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("other-mark"));

    private static OtherValueBox Box(TableCellView cell) => Menus.Presenter(cell.Opened!).GetVisualDescendants().OfType<OtherValueBox>().Single();

    private static List<Button> Choices(OtherValueBox box) => [.. box.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("act"))];

    /// <summary>Whatever an eye shows, no control tells a screen reader a value.</summary>
    private static void TellsNothing(Control shown, params string[] values) => Assert.All(values, value => AutomationSurface.AssertNothingExposes(shown, value));

    private static RenderedShell Open(out EnvProjectViewModel project, params (string Key, string? Value)[] changes)
    {
        var shell = new RenderedShell("keypaste-other-values-", ProjectTableSample.Fill, written: path => Arrive(path, changes));
        shell.Window.Width = 1280;
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Press(ProjectTableSample.Shopfront);
        shell.Settle();
        project = projects.OpenProject!;
        return shell;
    }

    private static void Arrive(string path, params (string Key, string? Value)[] changes) =>
        OlderCopy.Reaches(path, RenderedShell.Master, ProjectTableSample.Shopfront, "dev", [.. changes.Select(change => (change.Key, change.Value, new DateTime(2026, 3, 12, 9, 30, 0, DateTimeKind.Utc)))]);
}
