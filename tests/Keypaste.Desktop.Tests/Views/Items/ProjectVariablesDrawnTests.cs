using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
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
