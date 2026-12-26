using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Settings;

/// <summary>
/// Search from any app's Change, as A30 draws it: its name says the keys in force, its menu lists the keys offered and Off with the keys in
/// force marked, and choosing another sets it at once, name and mark following.
/// </summary>
[Trait("Level", "UI")]
public sealed class SearchShortcutMenuTests
{
    [Fact]
    public Task Change_opens_the_offered_keys_with_those_in_force_marked_and_a_choice_takes_effect() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-shortcut-menu-");
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        RenderedShell.Drain();

        var change = shell.Named<Button>("SearchShortcut");
        var before = settings.SearchShortcutChoice!;
        Assert.Equal($"Search from any app, {before.Label}", AutomationProperties.GetName(change));

        shell.Tap(change);
        var menu = (MenuFlyout)change.Flyout!;
        Assert.True(menu.IsOpen);

        var items = Assert.IsAssignableFrom<IEnumerable<MenuItem>>(menu.ItemsSource).ToList();
        Assert.Equal(settings.SearchShortcutChoices.Select(choice => choice.Label), items.Select(item => (string)item.Header!));
        Assert.Equal([before.Label], items.Where(item => item.IsChecked).Select(item => (string)item.Header!));
        Assert.All(items, item => Assert.Equal(MenuItemToggleType.Radio, item.ToggleType));

        var other = items.First(item => !item.IsChecked && (string)item.Header! != settings.SearchShortcutChoices[0].Label);
        other.Command!.Execute(other.CommandParameter);
        menu.Hide();
        RenderedShell.Drain();

        Assert.Equal((string)other.Header!, settings.SearchShortcutChoice!.Label);
        Assert.Equal($"Search from any app, {other.Header}", AutomationProperties.GetName(change));
        Assert.Equal((string)other.Header!, shell.Named<TextBlock>("SearchShortcutShown").Text);

        shell.Tap(change);
        var reopened = Assert.IsAssignableFrom<IEnumerable<MenuItem>>(menu.ItemsSource).ToList();
        Assert.Equal([(string)other.Header!], reopened.Where(item => item.IsChecked).Select(item => (string)item.Header!));
        menu.Hide();
    });

    /// <summary>The keys are drawn in the title bar search's typeface, and a Mac's signs a little apart, since they fill their width.</summary>
    [Theory]
    [InlineData("MacOS", 1)]
    [InlineData("Linux", 0)]
    public Task Its_keys_are_drawn_as_the_title_bars_are(string system, double apart) => HeadlessSession.On(() =>
    {
        var was = DrawnSystem.Current;
        DrawnSystem.Current = Enum.Parse<DesktopSystem>(system);

        try
        {
            using var shell = new RenderedShell("keypaste-search-shortcut-signs-");
            shell.Show<SettingsViewModel>(DestinationKind.Settings);
            RenderedShell.Drain();
            var keys = shell.Named<TextBlock>("SearchShortcutShown");
            var hint = shell.Window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Text == SearchBarViewModel.ShortcutHint);

            Assert.Equal(hint.FontFamily, keys.FontFamily);
            Assert.Equal(apart, keys.LetterSpacing);
        }
        finally
        {
            DrawnSystem.Current = was;
        }
    });

    /// <summary>Keys another app holds are drawn in the warning ink their note has, and in the ink of any value once others are chosen (A30, shortcut taken).</summary>
    [Fact]
    public Task Keys_that_are_taken_are_drawn_as_a_warning_until_others_are_chosen() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-search-shortcut-taken-");
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        RenderedShell.Drain();
        var keys = shell.Named<TextBlock>("SearchShortcutShown");

        Assert.True(settings.HasSearchShortcutNote);
        Assert.Equal(keys.FindResource(keys.ActualThemeVariant, "KpWarn"), keys.Foreground);

        settings.SearchShortcutChoice = settings.SearchShortcutChoices[^1];
        RenderedShell.Drain();

        Assert.False(settings.HasSearchShortcutNote);
        Assert.Equal(keys.FindResource(keys.ActualThemeVariant, "KpInk"), keys.Foreground);
    });
}
