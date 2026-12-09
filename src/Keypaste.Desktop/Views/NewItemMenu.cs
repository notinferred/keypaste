using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

/// <summary>
/// New item's arrow menu: a heading naming the vault it adds to, the common kinds, the kinds made last in that vault and More templates…, or on Environments
/// Import .env…, opening 4px under the split button it belongs to, raised on a shadow, pointed at the shell as it opens.
/// </summary>
internal static class NewItemMenu
{
    public static readonly AttachedProperty<bool> OffersTemplatesProperty =
        AvaloniaProperty.RegisterAttached<MenuFlyout, bool>("OffersTemplates", typeof(NewItemMenu));

    /// <summary>The room the raised menu's style keeps round it for its shadow, as its margin.</summary>
    internal static readonly Thickness ShadowRoom = new(24, 16, 24, 32);

    /// <summary>How far under its split button the menu opens.</summary>
    private const double _gap = 4;

    // Slots for the kinds made last, filled as the menu opens: rows added while a flyout opens are never drawn.
    private const int _kindsMadeLast = 2;

    static NewItemMenu() =>
        OffersTemplatesProperty.Changed.AddClassHandler<MenuFlyout>((menu, change) =>
        {
            if (change.NewValue is true)
            {
                Build(menu);
                menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
                menu.FlyoutPresenterClasses.Add("raised");
                menu.Opening += (_, _) => Point(menu);
                MenuMotion.Attach(menu);
            }
        });

    public static bool GetOffersTemplates(MenuFlyout menu) => menu.GetValue(OffersTemplatesProperty);

    public static void SetOffersTemplates(MenuFlyout menu, bool value) => menu.SetValue(OffersTemplatesProperty, value);

    private static KeyModifiers Command => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    // Made before the menu first opens, as the app's other menus are.
    private static void Build(MenuFlyout menu)
    {
        menu.Items.Clear();

        // A heading, not a command: read as text, passed over by the keyboard and drawn as a heading rather than as a row that is off.
        var heading = new MenuItem { Name = "NewItemHeading", Focusable = false, IsHitTestVisible = false };
        heading.Classes.Add("heading");
        AutomationProperties.SetControlTypeOverride(heading, AutomationControlType.Text);
        menu.Items.Add(heading);

        foreach (var kind in TemplateChoice.Common)
        {
            menu.Items.Add(Row(kind));
        }

        for (var slot = 0; slot < _kindsMadeLast; slot++)
        {
            menu.Items.Add(new MenuItem { Name = "KindMadeLast", IsVisible = false });
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem
        {
            Name = "MoreTemplates",
            Header = Strings.MoreTemplatesLabel,
            Icon = new KpIcon { Icon = "ellipsis", Size = 14 },
            InputGesture = new KeyGesture(Key.N, Command | KeyModifiers.Shift),
        });

        menu.Items.Add(new MenuItem { Name = "ImportEnv", Header = Strings.ImportEnvLabel, Icon = new KpIcon { Icon = "file-input", Size = 14 }, IsVisible = false });
    }

    private static MenuItem Row(TemplateChoice kind)
    {
        var row = new MenuItem { Name = "CommonKind" };
        Show(row, kind);
        return row;
    }

    private static void Show(MenuItem row, TemplateChoice kind)
    {
        row.Header = kind.MenuLabel;
        row.Icon = new KpIcon { Icon = kind.Icon, Size = 14 };
        row.CommandParameter = kind.Template;
        AutomationProperties.SetName(row, kind.Label);
    }

    /// <summary>Points the rows at the shell the menu opens over: its vault's heading, the kinds made last there, ⌘N on the kind the face makes, and the commands; on Environments, Import .env… alone under the heading.</summary>
    private static void Point(MenuFlyout menu)
    {
        if (menu.Target?.DataContext is not ShellViewModel shell)
        {
            return;
        }

        Place(menu);
        var madeLast = new Queue<TemplateChoice>(shell.KindsMadeLast);
        var here = shell.KindHere.Template;
        var offersKinds = !shell.NewStartsProject;

        foreach (var separator in menu.Items.OfType<Separator>())
        {
            separator.IsVisible = offersKinds;
        }

        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            switch (item.Name)
            {
                case "NewItemHeading":
                    item.Header = shell.NewItemHeading;
                    break;
                case "ImportEnv":
                    item.IsVisible = !offersKinds;
                    item.Command = shell.ProjectsInView?.BeginImportCommand;
                    break;
                case "MoreTemplates":
                    item.IsVisible = offersKinds;
                    item.Command = shell.NewItemCommand;
                    break;
                case "CommonKind":
                    item.IsVisible = offersKinds;
                    goto default;
                case "KindMadeLast":
                    item.IsVisible = madeLast.TryDequeue(out var kind) && offersKinds;
                    if (kind is not null)
                    {
                        Show(item, kind);
                    }

                    goto default;
                default:
                    item.Command = shell.NewItemOfKindCommand;
                    item.InputGesture = Equals(item.CommandParameter, here) ? new KeyGesture(Key.N, Command) : null;
                    break;
            }
        }
    }

    // The ▾ opens the menu, but it hangs from the whole split button: its left edge under the button's, _gap below it. The offsets are the window's
    // own units, which the interface's zoom scales the toolbar within, so they are measured there.
    private static void Place(MenuFlyout menu)
    {
        if (menu.Target is not { } chevron
            || chevron.GetVisualAncestors().OfType<Border>().FirstOrDefault(border => border.Classes.Contains("split")) is not { } split
            || TopLevel.GetTopLevel(split) is not { } window
            || split.TranslatePoint(default, window) is not { } splitTop
            || split.TranslatePoint(new Point(0, split.Bounds.Height), window) is not { } splitBottom
            || chevron.TranslatePoint(new Point(0, chevron.Bounds.Height), window) is not { } chevronBottom)
        {
            return;
        }

        // The popup sets its content's margin, the shadow's room, back by its unscaled size but draws it scaled with the window, so the rest is
        // taken off here.
        var zoom = split.Bounds.Height > 0 ? (splitBottom.Y - splitTop.Y) / split.Bounds.Height : 1;
        menu.HorizontalOffset = splitBottom.X - chevronBottom.X - (ShadowRoom.Left * (zoom - 1));
        menu.VerticalOffset = splitBottom.Y - chevronBottom.Y + (_gap * zoom) - (ShadowRoom.Top * (zoom - 1));
    }
}
