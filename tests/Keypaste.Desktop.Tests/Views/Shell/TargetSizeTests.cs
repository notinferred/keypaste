using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>A control's target is at least 20 by 20.</summary>
[Trait("Level", "UI")]
public sealed class TargetSizeTests
{
    private const double _minimum = 20;

    [Fact]
    public Task The_title_bars_New_and_Lock_the_vault_heading_and_the_rails_places_are_large_enough() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-targets-", secondVault: "acme");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        AssertLargeEnough(shell.Named<Button>("NewButton"));
        AssertLargeEnough(shell.Named<Button>("LockButton"));
        AssertLargeEnough(shell.Named<Button>("VaultHeading"));

        shell.Window.Width = 820;
        shell.Frame();
        AssertLargeEnough(shell.Named<Button>("RailVault"));
        var places = shell.Named<ListBox>("RailNav").GetVisualDescendants().OfType<ListBoxItem>().Where(row => row.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(places);
        Assert.All(places, place => Assert.True(place.Bounds.Width >= _minimum && place.Bounds.Height >= _minimum, $"{place.DataContext} is {place.Bounds.Width}x{place.Bounds.Height}"));
    });

    [Fact]
    public Task A_chips_remove_button_is_large_enough() => HeadlessSession.On(() =>
    {
        var remove = new Button { Classes = { "chip-remove" } };
        var window = new Window { Content = new StackPanel { Children = { remove } } };
        window.Show();
        RenderedShell.Drain();

        AssertLargeEnough(remove);
        window.Close();
    });

    private static void AssertLargeEnough(Button button) =>
        Assert.True(button.Bounds.Width >= _minimum && button.Bounds.Height >= _minimum, $"{button.Name} is {button.Bounds.Width}x{button.Bounds.Height}");
}
