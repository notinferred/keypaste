using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// The sidebar answers the keyboard: the arrow keys walk the vault's places from All items to Trash, and Projects' and Folders' labels are
/// ones they and the pointer pass over, as the kit draws both (A70).
/// </summary>
[Trait("Level", "UI")]
public sealed class SidebarTreeKeyboardTests
{
    [Fact]
    public Task The_arrow_keys_walk_the_places_past_Projects_label_to_its_first_project() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tree-walk-");
        var nav = shell.Named<ListBox>("Nav");
        shell.Shell.SelectedSidebarRow = shell.Shell.Place(ItemPlace.All);
        RenderedShell.Drain();
        Assert.IsType<ListBoxItem>(nav.ContainerFromItem(shell.Shell.SelectedSidebarRow!)).Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        Press(shell, PhysicalKey.ArrowDown);
        Press(shell, PhysicalKey.ArrowDown);
        Assert.Equal(shell.Shell.ProjectRowNamed("billing"), shell.Shell.SelectedSidebarRow);
        Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
    });

    /// <summary>
    /// Projects' label is a heading like Folders': nothing chooses it, and the project open is the row the sidebar marks (A70), however Projects
    /// opened; the rail, which has no room for the projects, keeps its Projects icon chosen in their place.
    /// </summary>
    [Fact]
    public Task The_projects_label_cannot_be_chosen_and_the_open_project_is_marked() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tree-projects-label-");
        var nav = shell.Named<ListBox>("Nav");
        var label = shell.Shell.SidebarRows.OfType<SectionRow>().Single(row => row.IsPlace);
        Assert.Equal("Projects", label.Title);
        var item = Assert.IsType<ListBoxItem>(nav.ContainerFromItem(label));
        Assert.False(item.Focusable);
        Assert.Contains("heading", item.Classes);

        var chosen = shell.Shell.SelectedSidebarRow;
        shell.Tap(item);
        RenderedShell.Drain();
        Assert.Equal(chosen, shell.Shell.SelectedSidebarRow);
        Assert.IsNotType<EnvSetsViewModel>(shell.Shell.Content);

        // Projects from the rail opens its first project, whose row the sidebar marks and the label never does.
        shell.Shell.SelectedRailRow = label;
        RenderedShell.Drain();
        var projects = Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
        Assert.Equal("billing", projects.OpenProject?.Name);
        Assert.Equal(shell.Shell.ProjectRowNamed("billing"), shell.Shell.SelectedSidebarRow);
        Assert.Equal(label, shell.Shell.SelectedRailRow);
        Assert.False(item.IsSelected);
        Assert.True(Assert.IsType<ListBoxItem>(nav.ContainerFromItem(shell.Shell.ProjectRowNamed("billing")!)).IsSelected);
    });

    [Fact]
    public Task The_folders_label_cannot_be_chosen_and_the_keyboard_passes_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tree-folders-label-", seed: vault => vault.AddEntry(new Core.VaultEntry { Title = "aws", Password = "x", GroupPath = "Work" }));
        var nav = shell.Named<ListBox>("Nav");
        var label = shell.Shell.SidebarRows.OfType<SectionRow>().Single(row => !row.IsPlace);
        var chosen = shell.Shell.SelectedSidebarRow;

        Assert.Equal("Folders", label.Title);
        var item = Assert.IsType<ListBoxItem>(nav.ContainerFromItem(label));
        Assert.False(item.Focusable);
        Assert.Equal(11.5, item.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == label.Title).FontSize);
        Assert.DoesNotContain(item.GetVisualDescendants().OfType<KpIcon>(), icon => icon.IsEffectivelyVisible);
        var folder = shell.Shell.SidebarRows.OfType<FolderRow>().Single(row => row.Name == "Work");
        var row = Assert.IsType<ListBoxItem>(nav.ContainerFromItem(folder));
        Assert.Equal("folder", row.GetVisualDescendants().OfType<KpIcon>().Single(icon => icon.IsEffectivelyVisible).Icon);

        shell.Tap(item);
        RenderedShell.Drain();
        Assert.Equal(chosen, shell.Shell.SelectedSidebarRow);
    });

    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }
}
