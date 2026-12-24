using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>In a window too narrow for the list of stages, the stage's name opens a menu of them; beside the list it is plain text.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class StageSwitcherTests
{
    [Fact]
    public Task Under_the_width_that_holds_the_list_every_stage_opens_by_mouse_and_keyboard() => HeadlessSession.On(() =>
    {
        using var shell = At(859);
        var project = OpenIn(shell);
        Assert.Equal(["dev", "staging", "prod, protected"], Choices(shell).Select(AutomationProperties.GetName));

        shell.Tap(Name(shell));
        Assert.True(Menu(shell).IsOpen, "a click on the name opened no menu");
        var prod = Choices(shell)[2];
        WindowInput.Tap(TopLevel.GetTopLevel(prod)!, prod);
        shell.Settle();
        Assert.Equal("prod", project.SelectedProfile);
        Assert.Equal("prod, protected, Stages menu", AutomationProperties.GetName(Name(shell)));
        Assert.True(Choices(shell)[2].IsChecked);
        Assert.True(Name(shell).IsFocused, "choosing a stage by mouse left the keyboard on nothing");

        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        RenderedShell.Drain();
        var dev = Choices(shell)[0];
        var drawn = TopLevel.GetTopLevel(dev)!;

        for (var step = 0; step < 6 && !dev.IsFocused; step++)
        {
            drawn.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            drawn.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            RenderedShell.Drain();
        }

        Assert.True(dev.IsFocused, "the arrow keys never reached dev");
        drawn.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.Equal("dev", project.SelectedProfile);
        Assert.True(Name(shell).IsFocused, "choosing a stage by keyboard left the keyboard on nothing");
    });

    [Fact]
    public Task Add_a_stage_from_the_menu_opens_its_sheet() => HeadlessSession.On(() =>
    {
        using var shell = At(859);
        shell.Tap(Name(shell));
        var add = Menus.Rows(Menu(shell)).Single(item => item.Name == "MenuAddStage");
        WindowInput.Tap(TopLevel.GetTopLevel(add)!, add);
        shell.Settle();

        Assert.True(OpenIn(shell).IsAddingProfile);
        Assert.True(shell.Named<TextBox>("NewStageName").IsFocused);
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.False(OpenIn(shell).IsAddingProfile);
        Assert.True(Name(shell).IsFocused, "leaving the sheet left the keyboard on nothing");
    });

    [Fact]
    public Task The_header_lines_up_and_says_the_project_once() => HeadlessSession.On(() =>
    {
        using var shell = At(859);
        var tile = Bounds(shell, shell.Named<IconTile>("StageTile"));
        var project = Bounds(shell, shell.Named<Button>("ProjectMenu").GetVisualDescendants().OfType<TextBlock>().First());
        var stage = Name(shell).GetVisualDescendants().OfType<TextBlock>().First();
        var arrow = Bounds(shell, Name(shell).GetVisualDescendants().OfType<KpIcon>().Single());

        Assert.Equal(tile.X, project.X);
        Assert.Equal(6, arrow.X - Bounds(shell, stage).Right, 0.5);
        Assert.Equal(tile.Center.Y, Bounds(shell, stage).Center.Y, 1.0);
        Assert.Equal(tile.Center.Y, arrow.Center.Y, 1.0);
        Assert.Single(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "billing");
    });

    [Fact]
    public Task The_list_and_the_menu_hand_each_other_the_keyboard_as_the_window_is_resized() => HeadlessSession.On(() =>
    {
        using var shell = At(860);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<Button>(), button => button.Name == "StageMenu" && button.IsEffectivelyVisible);
        Assert.True(shell.Named<TextBlock>("StageTitle").IsEffectivelyVisible);
        var rows = shell.Named<ListBox>("StageRows");
        Assert.True(rows.ContainerFromItem(rows.SelectedItem!)!.Focus());

        Resize(shell, 859);
        Assert.True(Name(shell).IsFocused, "the list went and left the keyboard on nothing");
        Resize(shell, 860);
        rows = shell.Named<ListBox>("StageRows");
        Assert.True(rows.ContainerFromItem(rows.SelectedItem!)!.IsFocused, "the menu went and left the keyboard on nothing");

        OpenIn(shell).BeginRenameStage("staging");
        OpenIn(shell).SelectedProfile = "staging";
        shell.Settle();
        OpenIn(shell).StageRenameTo = "qa";
        Resize(shell, 859);
        var box = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(input => input is { Name: "StageRenameBox", IsEffectivelyVisible: true });
        Assert.Equal("qa", box.Text);
        Assert.True(box.IsFocused, "a name being typed lost the keyboard");
    });

    private static RenderedShell At(int width)
    {
        var shell = new RenderedShell("keypaste-stage-switcher-", vault =>
        {
            ProjectVariables.Set(vault, "billing", "dev", "PORT", "80");
            ProjectVariables.Set(vault, "billing", "staging", "PORT", "81");
            ProjectVariables.Set(vault, "billing", "prod", "PORT", "443");
        });
        shell.OpenProject();
        Resize(shell, width);
        return shell;
    }

    private static void Resize(RenderedShell shell, int width)
    {
        shell.Window.Width = width;
        shell.Frame();
        shell.Settle();
    }

    private static EnvProjectViewModel OpenIn(RenderedShell shell) => Assert.IsType<EnvSetsViewModel>(shell.Shell.Content).OpenProject!;

    private static Button Name(RenderedShell shell) => shell.Named<Button>("StageMenu");

    private static MenuFlyout Menu(RenderedShell shell) => (MenuFlyout)Name(shell).Flyout!;

    private static List<MenuItem> Choices(RenderedShell shell) => [.. Menu(shell).Items.OfType<MenuItem>().Where(item => item.Name == "StageChoice")];

    private static Rect Bounds(RenderedShell shell, Visual visual) => new Rect(visual.Bounds.Size).TransformToAABB(visual.TransformToVisual(shell.Window)!.Value);
}
