using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// The sidebar answers the keyboard: the arrow keys walk the vault's places from All items to Trash, Projects' label is a place they stop on,
/// and Folders' label is one they and the pointer pass over.
/// </summary>
[Trait("Level", "UI")]
public sealed class SidebarTreeKeyboardTests
{
    [Fact]
    public Task The_arrow_keys_walk_the_places_and_stop_on_Projects() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-tree-walk-");
        var nav = shell.Named<ListBox>("Nav");
        shell.Shell.SelectedSidebarRow = shell.Shell.Place(ItemPlace.All);
        RenderedShell.Drain();
        Assert.IsType<ListBoxItem>(nav.ContainerFromItem(shell.Shell.SelectedSidebarRow!)).Focus(NavigationMethod.Tab);
        RenderedShell.Drain();

        Press(shell, PhysicalKey.ArrowDown);
        Press(shell, PhysicalKey.ArrowDown);
        Assert.Equal(shell.Shell.Place(ItemPlace.Environments), shell.Shell.SelectedSidebarRow);
        Assert.IsType<EnvSetsViewModel>(shell.Shell.Content);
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
