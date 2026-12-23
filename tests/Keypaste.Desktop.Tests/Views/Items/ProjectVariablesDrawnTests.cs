using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>A project variable as the window draws it: its stages under its name in a result and under its title, each a link to the stage, and All items without it.</summary>
[Trait("Level", "UI")]
public sealed class ProjectVariablesDrawnTests
{
    private static readonly EntryName _stripe = new("env/billing", "STRIPE_KEY");

    private const string _longProject = "acme-customer-billing-and-invoicing-platform-services";

    [Theory]
    [InlineData("VariableStages")]
    [InlineData("EnvironmentLines")]
    public Task Pressing_a_stage_on_a_variables_page_opens_it(string where) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);
            Assert.True(vault.AddTag(_stripe, "env:shop:prod"));
        });
        shell.Shell.SearchBar.Run("stripe");
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.Selected = Assert.Single(items.Rows);
        RenderedShell.Drain();

        var stages = Stages(shell, where);
        Assert.Equal(["billing › dev", "shop › prod"], stages.Select(AutomationProperties.GetName));
        Assert.False(shell.Named<TextBlock>("ItemSubtitle").IsEffectivelyVisible);

        shell.Tap(stages[1]);
        RenderedShell.Drain();

        var project = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;
        Assert.Equal(("shop", "prod"), (project.Name, project.SelectedProfile));
    });

    /// <summary>The page's title and tile stand where any other item's do, and long names give way inside the pane at each window's size.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task Its_header_is_an_items_header_and_long_names_stay_inside(int width, int height) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);
            Assert.Null(new EnvStore(vault).Set(_longProject, "staging-europe-west", "LONG_KEY", RenderedShell.EnvValue).Refusal);
            Assert.True(vault.AddTag(new EntryName("env/" + _longProject, "LONG_KEY"), "env:billing"));
        });
        shell.Window.Width = width;
        shell.Window.Height = height;
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        items.Selected = items.Rows.Single(row => row.Title == "github");
        RenderedShell.Drain();
        var title = Top(shell, "TitleCell");

        shell.Shell.SearchBar.Run("stripe");
        items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.Selected = Assert.Single(items.Rows);
        RenderedShell.Drain();
        Assert.Equal(title, Top(shell, "TitleCell"));
        Assert.Equal(shell.Named<FieldRow>("CreatedRow").Bounds.Height, shell.Named<FieldRow>("EnvironmentsCard").Bounds.Height);

        shell.Shell.SearchBar.Run("long_key");
        items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.Selected = Assert.Single(items.Rows);
        RenderedShell.Drain();

        foreach (var where in new[] { "VariableStages", "EnvironmentLines" })
        {
            var room = shell.Named<ItemsControl>(where);
            Assert.All(Stages(shell, where), stage =>
            {
                var from = stage.TranslatePoint(default, shell.Window)!.Value.X;
                Assert.True(from >= 0 && from + stage.Bounds.Width <= room.TranslatePoint(new Point(room.Bounds.Width, 0), shell.Window)!.Value.X + 0.5 && from + stage.Bounds.Width <= width, $"{where}: {from} + {stage.Bounds.Width}");
                Assert.True(stage.Bounds.Width > 20);
            });
        }
    });

    /// <summary>Several stages wrap under the title with no separator at a line's end, and stand in Details with a one-line row's room above and below them.</summary>
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(720, 520)]
    public Task Its_stages_wrap_with_no_separator_at_a_lines_end_and_keep_off_the_rows_dividers(int width, int height) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);

            foreach (var tag in new[] { "env:billing:staging", "env:billing:prod", "env:keypaste-services", "env:keypaste-services:staging" })
            {
                Assert.True(vault.AddTag(_stripe, tag));
            }
        });
        shell.Window.Width = width;
        shell.Window.Height = height;
        shell.Shell.SearchBar.Run("stripe");
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        items.Selected = Assert.Single(items.Rows);
        RenderedShell.Drain();
        DrawnFrame.AssertDrawn(shell.Window);

        var line = Stages(shell, "VariableStages").Select(stage => (Y: stage.TranslatePoint(default, shell.Window)!.Value.Y, Separator: stage.FindAncestorOfType<Grid>()!.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("separator")))).ToList();
        Assert.True(line.Select(stage => stage.Y).Distinct().Count() > 1, "the stages fit one line, so nothing wrapped");

        for (var at = 0; at < line.Count; at++)
        {
            var ends = at == line.Count - 1 || line[at + 1].Y > line[at].Y;
            Assert.Equal(!ends, line[at].Separator is { IsVisible: true, Opacity: 1 });
        }

        var row = shell.Named<FieldRow>("EnvironmentsCard");
        var stages = Stages(shell, "EnvironmentLines");
        Assert.Equal(5, stages.Count);
        var above = stages[0].TranslatePoint(default, row)!.Value.Y;
        var below = row.Bounds.Height - stages[^1].TranslatePoint(new Point(0, stages[^1].Bounds.Height), row)!.Value.Y;
        Assert.True(above >= 9 && below >= 9, $"{above} above and {below} below");
    });

    [Fact]
    public Task A_result_draws_its_stage_under_its_name_and_says_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", OwnItem);
        Assert.DoesNotContain(Lines(shell), line => line.Whole == "billing › dev");

        shell.Shell.SearchBar.Run("stripe");
        RenderedShell.Drain();

        var line = Assert.Single(Lines(shell), line => line.Whole == "billing › dev");
        var row = line.FindAncestorOfType<ListBoxItem>()!;
        Assert.Contains("STRIPE_KEY, billing › dev", row.DataContext!.ToString(), StringComparison.Ordinal);
        Assert.True(line.TranslatePoint(new Point(0, line.Bounds.Height), row)!.Value.Y <= row.Bounds.Height);
    });

    [Fact]
    public Task A_vault_of_only_variables_says_where_they_are_with_no_menus() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(string.Empty, "github"), out _));
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        Assert.False(shell.Named<Button>("SortMenu").IsEffectivelyVisible);
        Assert.False(shell.Named<Button>("KindMenu").IsEffectivelyVisible);
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == Strings.OnlyProjectVariables);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == Strings.NoItemsYet);
    });

    /// <summary>
    /// A variable open beside All items, which leaves it out, never moves the rows a click, a key or a drag lands on: what is chosen is what is
    /// highlighted, so Move to folder and Move to Trash take the items the person chose.
    /// </summary>
    [Theory]
    [InlineData("click")]
    [InlineData("command")]
    [InlineData("shift")]
    [InlineData("arrows")]
    [InlineData("drag")]
    [InlineData("trash")]
    public Task An_open_variable_never_changes_which_items_are_chosen(string gesture) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);

            foreach (var title in new[] { "inwork", "middle", "zfourth" })
            {
                vault.AddEntry(new VaultEntry { Title = title, Username = "ada", Password = "a-password-7Jq2", GroupPath = title == "inwork" ? "Work" : string.Empty });
            }
        });
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        shell.Shell.OpenEntry(_stripe with { Uuid = shell.Session.Unlocked!.EntryUuid(_stripe) }, shell.Session);
        RenderedShell.Drain();
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal("STRIPE_KEY", items.Detail?.DisplayTitle);
        Assert.Equal("STRIPE_KEY", items.Selected?.DisplayTitle);

        shell.Tap(Row(shell, "github"));
        AssertChosen(shell, "github");
        Assert.Equal(["github", "inwork", "middle", "zfourth"], items.Rows.Select(row => row.Title));

        switch (gesture)
        {
            case "command":
                Click(shell, "zfourth", _command);
                AssertChosen(shell, "github", "zfourth");
                Assert.True(items.MoveChosenAsync("Work").Finish());
                RenderedShell.Drain();
                Assert.Equal(["github", "inwork", "zfourth"], shell.Session.Unlocked!.ReadEntries().Where(entry => entry.GroupPath == "Work").Select(entry => entry.Title).Order(StringComparer.Ordinal));
                break;
            case "shift":
                Click(shell, "middle", RawInputModifiers.Shift);
                AssertChosen(shell, "github", "inwork", "middle");
                break;
            case "arrows":
                foreach (var title in new[] { "inwork", "middle" })
                {
                    shell.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                    shell.Window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                    RenderedShell.Drain();
                    AssertChosen(shell, title);
                }

                break;
            case "drag":
                Click(shell, "zfourth", _command);
                var from = Row(shell, "zfourth").TranslatePoint(new Point(40, 10), shell.Window)!.Value;
                shell.Window.MouseDown(from, MouseButton.Left);
                shell.Window.MouseMove(from + new Point(-30, 0), RawInputModifiers.LeftMouseButton);
                AssertChosen(shell, "github", "zfourth");
                break;
            case "trash":
                items.DeleteCommand.ExecuteAsync(null).Finish();
                RenderedShell.Drain();
                Assert.Equal(["github"], shell.Session.Unlocked!.ReadRecycled().Select(item => item.Title).Where(title => title != "variables"));
                break;
        }
    });

    /// <summary>
    /// Back by keyboard, where the item stands alone, goes from a variable to the list's first item, as the variable has no row there; in an
    /// empty list it goes to what the list offers, or to the sidebar's place when it offers nothing.
    /// </summary>
    [Theory]
    [InlineData("items")]
    [InlineData("variables")]
    [InlineData("search")]
    public Task Back_by_keyboard_always_leaves_something_focused(string holds) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-variables-", vault =>
        {
            OwnItem(vault);

            if (holds == "variables")
            {
                Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(new EntryName(string.Empty, "github"), out _));
            }
        });
        shell.Window.Width = 720;
        shell.Window.Height = 520;

        // An empty result opens no item, so there the pane that hides is New item's form.
        if (holds == "search")
        {
            shell.Shell.SearchBar.Run("nothing-has-this");
            Assert.IsType<EntriesViewModel>(shell.Shell.Content).BeginAddCommand.Execute(null);
        }
        else
        {
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
            shell.Shell.OpenEntry(_stripe with { Uuid = shell.Session.Unlocked!.EntryUuid(_stripe) }, shell.Session);
        }

        RenderedShell.Drain();
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        var back = shell.Named<Button>("BackToList");
        Assert.True(back.Focus(NavigationMethod.Tab));
        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();

        Assert.Null(items.Detail);
        var focused = Assert.IsAssignableFrom<Control>(shell.Window.FocusManager!.GetFocusedElement());
        Assert.True(focused.IsEffectivelyVisible);

        switch (holds)
        {
            case "items":
                Assert.Same(items.Rows[0], Assert.IsType<ListBoxItem>(focused).DataContext);
                break;
            case "variables":
                Assert.Same(shell.Shell.Place(ItemPlace.All), Assert.IsType<ListBoxItem>(focused).DataContext);
                break;
            default:
                Assert.Equal("ClearSearch", focused.Name);
                break;
        }
    });

    // The headless platform's list adds a row on Control whatever the system.
    private const RawInputModifiers _command = RawInputModifiers.Control;

    private static void Click(RenderedShell shell, string title, RawInputModifiers modifiers)
    {
        var row = Row(shell, title);
        var at = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), shell.Window)!.Value;
        shell.Window.MouseDown(at, MouseButton.Left, modifiers);
        shell.Window.MouseUp(at, MouseButton.Left, modifiers);
        RenderedShell.Drain();
    }

    private static ListBoxItem Row(RenderedShell shell, string title) =>
        shell.Window.GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.IsEffectivelyVisible && row.DataContext is EntryRow item && item.Title == title);

    private static void AssertChosen(RenderedShell shell, params string[] titles)
    {
        var items = Assert.IsType<EntriesViewModel>(shell.Shell.Content);
        Assert.Equal(titles, items.Chosen.Select(row => row.Title).Order(StringComparer.Ordinal));
        Assert.Equal(titles, shell.Window.GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.IsSelected && row.IsEffectivelyVisible && row.DataContext is EntryRow).Select(row => ((EntryRow)row.DataContext!).Title).Order(StringComparer.Ordinal));
    }

    // The shell's sample keeps the project's variables on one item of several; this gives STRIPE_KEY an item of its own, as keypaste does.
    private static void OwnItem(Vault vault)
    {
        Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(ProjectVariables.Home("billing"), out _));
        Assert.Null(new EnvStore(vault).Set("billing", "dev", "STRIPE_KEY", RenderedShell.EnvValue).Refusal);
        Assert.NotNull(vault.Find(_stripe));
    }

    private static List<Button> Stages(RenderedShell shell, string where) =>
        [.. shell.Named<ItemsControl>(where).GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("stage") && button.IsEffectivelyVisible)];

    private static List<MatchText> Lines(RenderedShell shell) =>
        [.. shell.Window.GetVisualDescendants().OfType<MatchText>().Where(text => text.Name == "RowTell" && text.IsEffectivelyVisible)];

    private static double Top(RenderedShell shell, string name) => shell.Named<Control>(name).TranslatePoint(default, shell.Window)!.Value.Y;
}
