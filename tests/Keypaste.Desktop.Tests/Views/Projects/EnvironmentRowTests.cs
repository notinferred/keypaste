using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.Views.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>The row of environments over a project's table: it says which is in view at every width, and is where they are managed.</summary>
[Trait("Level", "UI")]
public sealed class EnvironmentRowTests
{
    private static readonly string[] _long = ["dev", "customer-preview-europe-west-one", "customer-preview-europe-west-two", "load-test", "staging", "prod-europe-west", "prod-us-east"];

    [Fact]
    public Task A_press_puts_an_environment_in_view_and_a_second_leaves_it_there() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        Assert.Equal(["All", "dev", "staging, 1 missing", "prod, 1 missing"], Tabs(shell).Select(AutomationProperties.GetName));
        Assert.Equal("All", InView(shell));

        for (var press = 0; press < 2; press++)
        {
            shell.Tap(Tabs(shell).Single(tab => AutomationProperties.GetName(tab)!.StartsWith("staging", StringComparison.Ordinal)));
            shell.Settle();
            Assert.Equal("staging", project.Table.InView);
            Assert.StartsWith("staging", InView(shell), StringComparison.Ordinal);
            Assert.True(shell.Named<Button>("EnvironmentMore").IsEffectivelyVisible);
        }

        Assert.All(Cells(shell), cell => Assert.Equal("staging", cell.Cell!.Environment));
    });

    [Fact]
    public Task It_says_which_environment_a_folder_here_keeps_and_which_isnt_saved() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        shell.Files.Set(ProjectTableSample.Shopfront, new ProjectFolder(Path.Combine(Path.GetTempPath(), "made-up-shop"), "dev") { KeepsFile = true });
        project.Table.Type("SESSION_SECRET", "prod", "made-up-new");
        shell.Settle();

        Assert.Equal(["All", "dev, kept in a .env here", "staging, 1 missing", "prod, 1 missing, not saved"], Tabs(shell).Select(AutomationProperties.GetName));
        project.Table.Open("dev");
        shell.Settle();
        shell.Tap(shell.Named<Button>("KeptIn"));
        Assert.True(project.ShowsHere);
    });

    [Fact]
    public Task One_Tab_stop_whose_parts_the_arrows_walk_keeps_the_keyboard_on_a_press() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        var all = Tabs(shell)[0];
        Assert.Single(Tabs(shell), tab => tab.IsTabStop);
        all.Focus(NavigationMethod.Tab);
        Key(shell, PhysicalKey.ArrowRight);
        Key(shell, PhysicalKey.ArrowRight);
        Key(shell, PhysicalKey.Space);
        Assert.Equal("staging", project.Table.InView);
        Assert.StartsWith("staging", AutomationProperties.GetName(Focused(shell)), StringComparison.Ordinal);

        Key(shell, PhysicalKey.ArrowRight);
        Assert.Equal("EnvironmentMore", Focused(shell).Name);
        Key(shell, PhysicalKey.End);
        Assert.Equal("NewEnvironment", Focused(shell).Name);
    });

    [Theory]
    [InlineData(1240)]
    [InlineData(1000)]
    [InlineData(1600)]
    public Task Those_that_dont_fit_are_in_a_menu_with_the_one_in_view_in_the_row(int width) => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project, "long", vault => ProjectTableSample.Apply(vault, "long", [.. ProjectTableSample.Key(_long, "API_URL", [.. _long])]), width);
        project.Table.Open("prod-us-east");
        shell.Settle();
        var row = shell.Named<EnvironmentRow>("Environments");
        Assert.StartsWith("prod-us-east", InView(shell), StringComparison.Ordinal);
        Assert.All(row.Children.Where(child => child.IsVisible), child => Assert.InRange(child.Bounds.Right, 0, row.Bounds.Width + 0.5));

        var shown = Tabs(shell).Count - 1;
        var rest = shell.Named<Button>("MoreEnvironments");
        var menu = (Keypaste.Desktop.Controls.ButtonMenu)rest.Flyout!;
        Assert.Equal(_long.Length, shown + menu.Items.Count);

        if (menu.Items.OfType<MenuItem>().FirstOrDefault() is { } first)
        {
            var name = AutomationProperties.GetName(first)!;
            first.Command!.Execute(null);
            shell.Settle();
            Assert.Equal(name, InView(shell));
        }
    });

    [Fact]
    public Task A_narrow_window_has_one_menu_for_them_all_and_the_same_ways_to_manage_them() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project, width: 720);
        var chooser = shell.Named<Button>("ChooseEnvironment");
        Assert.Equal("Environment: All", AutomationProperties.GetName(chooser));
        var menu = (Keypaste.Desktop.Controls.ButtonMenu)chooser.Flyout!;
        Assert.Equal(["All", "dev", "staging, 1 missing", "prod, 1 missing"], menu.Items.OfType<MenuItem>().Select(AutomationProperties.GetName));

        project.Table.Open("staging");
        shell.Settle();
        Assert.Equal("Environment: staging, 1 missing", AutomationProperties.GetName(shell.Named<Button>("ChooseEnvironment")));
        Assert.True(shell.Named<Button>("EnvironmentMore").IsEffectivelyVisible);
        Assert.True(shell.Named<Button>("NewEnvironment").IsEffectivelyVisible);
    });

    [Fact]
    public Task A_new_environment_is_named_at_its_button_and_put_in_view() => HeadlessSession.On(() =>
    {
        using var shell = Open(out var project);
        shell.Tap(shell.Named<Button>("NewEnvironment"));
        shell.Settle();
        WindowInput.Type(shell.Window, "staging");
        Assert.Equal("staging is already here", project.Naming!.Problem);
        Assert.False(project.Naming.ConfirmCommand.CanExecute(null));

        project.Naming.Name = "QA one";
        Assert.Equal("qa-one", project.Naming.Name);
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.Null(project.Naming);
        Assert.Equal("qa-one", project.Table.InView);
        Assert.StartsWith("qa-one", InView(shell), StringComparison.Ordinal);
    });

    private static RenderedShell Open(out EnvProjectViewModel project, string name = ProjectTableSample.Shopfront, Action<Vault>? seed = null, int width = 1240)
    {
        var shell = new RenderedShell("keypaste-environments-", seed ?? ProjectTableSample.Fill);
        shell.Window.Width = width;
        shell.Window.Height = 800;
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        projects.OpenCommand.Execute(name);
        shell.Settle();
        project = projects.OpenProject!;
        return shell;
    }

    private static List<ToggleButton> Tabs(RenderedShell shell) =>
        [.. shell.Window.GetVisualDescendants().OfType<ToggleButton>().Where(tab => tab.Name == "EnvironmentTab" && tab.IsEffectivelyVisible)];

    private static string InView(RenderedShell shell) => AutomationProperties.GetName(Assert.Single(Tabs(shell), tab => tab.IsChecked == true))!;

    private static IEnumerable<TableCellView> Cells(RenderedShell shell) => shell.Window.GetVisualDescendants().OfType<TableCellView>().Where(cell => cell.Cell is not null);

    private static Control Focused(RenderedShell shell) => Assert.IsType<Control>(shell.Window.FocusManager!.GetFocusedElement(), exactMatch: false);

    private static void Key(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        shell.Settle();
    }
}
