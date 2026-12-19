using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>A place's sections, those drawn by a screen of their own too, are reached from its one list with the keyboard alone.</summary>
[Trait("Level", "UI")]
public sealed class PlaceSectionsKeyboardTests
{
    [Fact]
    public Task Settings_six_sections_are_reached_in_place_from_the_section_list() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-sections-keys-");
        shell.Show<SettingsViewModel>(DestinationKind.Settings);

        Press(shell, PhysicalKey.End);
        var settings = Assert.IsType<SettingsViewModel>(shell.Shell.Content);
        Assert.Equal(SettingsSectionChoice.About, settings.Section);
        Assert.False(shell.Shell.HasBack);

        Press(shell, PhysicalKey.Home);
        Assert.Equal(SettingsSectionChoice.General, Assert.IsType<SettingsViewModel>(shell.Shell.Content).Section);
    });

    [Fact]
    public Task Security_opens_its_screens_from_its_list_and_keeps_its_list() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-security-keys-");
        shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);

        Press(shell, PhysicalKey.End);
        Assert.IsType<LogViewModel>(shell.Shell.Content);
        Assert.False(shell.Shell.HasBack);
        Assert.Equal("Security", shell.Shell.SelectedFootPlace?.Title);

        Press(shell, PhysicalKey.Home);
        Assert.IsType<RecommendationsViewModel>(shell.Shell.Content);
    });

    /// <summary>Puts the keyboard in the section list in view and presses a key there.</summary>
    private static void Press(RenderedShell shell, PhysicalKey key)
    {
        var list = shell.Window.GetVisualDescendants().OfType<ListBox>().Single(box => box is { Name: "PlaceSections", IsEffectivelyVisible: true });
        var row = (ListBoxItem)list.ContainerFromItem(list.SelectedItem!)!;
        Assert.True(row.Focus(NavigationMethod.Tab), "the section list took no focus");
        shell.Window.KeyPressQwerty(key, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        RenderedShell.Drain();
    }
}
