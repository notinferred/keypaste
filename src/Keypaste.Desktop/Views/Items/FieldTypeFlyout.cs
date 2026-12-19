using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views.Items;

/// <summary>
/// Gives a type chip the shared grouped type menu (<see cref="FieldTypeMenuView"/>) in a flyout, opened to the chip's left so what sits under
/// the chip, such as a sheet's buttons, stays in view, and closed once a type is chosen.
/// </summary>
internal static class FieldTypeFlyout
{
    public static readonly AttachedProperty<FieldTypeMenu?> MenuProperty =
        AvaloniaProperty.RegisterAttached<Button, FieldTypeMenu?>("Menu", typeof(FieldTypeFlyout));

    static FieldTypeFlyout() =>
        MenuProperty.Changed.AddClassHandler<Button>((chip, change) => chip.Flyout = change.NewValue is FieldTypeMenu menu ? FlyoutFor(menu) : null);

    public static FieldTypeMenu? GetMenu(Button chip) => chip.GetValue(MenuProperty);

    public static void SetMenu(Button chip, FieldTypeMenu? value) => chip.SetValue(MenuProperty, value);

    private static Flyout FlyoutFor(FieldTypeMenu menu)
    {
        var view = new FieldTypeMenuView { DataContext = menu };
        var flyout = new Flyout { Content = view, Placement = PlacementMode.LeftEdgeAlignedBottom };

        // The click reaches here before the option's command runs, which may replace the chip; the menu is closed either way.
        view.AddHandler(Button.ClickEvent, (_, _) => flyout.Hide(), RoutingStrategies.Bubble);
        return flyout;
    }
}
