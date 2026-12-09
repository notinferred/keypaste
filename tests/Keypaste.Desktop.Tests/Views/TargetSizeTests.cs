using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>A control's target is at least 20 by 20.</summary>
[Trait("Level", "UI")]
public sealed class TargetSizeTests
{
    private const double _minimum = 20;

    [Fact]
    public Task The_sidebars_folds_and_the_rails_Lock_are_large_enough() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-targets-", secondVault: "acme");
        shell.Show<EntriesViewModel>(DestinationKind.Entries);
        RenderedShell.Drain();

        var buttons = shell.Window.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToList();
        var folds = buttons.Where(button => button.Classes.Contains("fold")).ToList();

        Assert.NotEmpty(folds);
        Assert.All(folds, AssertLargeEnough);

        AssertLargeEnough(shell.Named<Button>("LockButton"));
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
