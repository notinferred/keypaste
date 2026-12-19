using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Views;

/// <summary>
/// The title bar's New menu (final 310): the common kinds and the kinds made last in the vault, then Project…, Folder…, Import… and Generate
/// password, with Import .env… on Projects and, with several vaults unlocked, a heading naming the vault it adds to; opening 4 px under New,
/// raised on a shadow, pointed at the shell as it opens. The other templates are in File › New item by kind.
/// </summary>
internal static class NewItemMenu
{
    public static readonly AttachedProperty<bool> OffersTemplatesProperty =
        AvaloniaProperty.RegisterAttached<MenuFlyout, bool>("OffersTemplates", typeof(NewItemMenu));

    /// <summary>The room the raised menu's style keeps round it for its shadow, as its margin.</summary>
    internal static readonly Thickness ShadowRoom = new(60, 36, 60, 84);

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
                menu.Placement = WindowChrome.ActionsAtEnd ? PlacementMode.BottomEdgeAlignedRight : PlacementMode.BottomEdgeAlignedLeft;

                // Never moved sideways to fit: the shadow's room reaches past the window's edge beside New once zoomed, and fitting it would move the menu off New.
                menu.PlacementConstraintAdjustment &= ~(PopupPositionerConstraintAdjustment.FlipX | PopupPositionerConstraintAdjustment.SlideX | PopupPositionerConstraintAdjustment.ResizeX);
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

        // A heading, not a command: read as text, passed over by the keyboard and drawn as a heading rather than as a row that is off; shown
        // only while several vaults are unlocked, since with one the item can go nowhere else.
        var heading = new MenuItem { Name = "NewItemHeading", Focusable = false, IsHitTestVisible = false, IsVisible = false };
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
        menu.Items.Add(new MenuItem { Name = "NewProject", Header = Strings.NewMenuProject, Icon = new KpIcon { Icon = "box", Size = 14 } });
        menu.Items.Add(new MenuItem { Name = "NewFolder", Header = Strings.NewMenuFolder, Icon = new KpIcon { Icon = "folder", Size = 14 } });
        menu.Items.Add(new MenuItem { Name = "ImportEnv", Header = Strings.ImportEnvLabel, Icon = new KpIcon { Icon = "file-input", Size = 14 }, IsVisible = false });
        menu.Items.Add(new MenuItem { Name = "Import", Header = Strings.NewMenuImport, Icon = new KpIcon { Icon = "download", Size = 14 } });
        menu.Items.Add(new MenuItem
        {
            Name = "Generate",
            Header = Strings.GeneratePassword,
            Icon = new KpIcon { Icon = "wand-2", Size = 14 },
            InputGesture = OperatingSystem.IsMacOS() ? new KeyGesture(Key.G, KeyModifiers.Meta | KeyModifiers.Alt) : null,
        });
    }

    private static MenuItem Row(TemplateChoice kind)
    {
        var row = new MenuItem { Name = "CommonKind" };
        Show(row, kind);
        return row;
    }

    private static void Show(MenuItem row, TemplateChoice kind)
    {
        row.Header = kind.Label;
        row.Icon = new KpIcon { Icon = kind.Icon, Size = 14 };
        row.CommandParameter = kind.Template;
        AutomationProperties.SetName(row, kind.Label);
    }

    /// <summary>Points the rows at the shell the menu opens over: its vault's heading, the kinds made last there, ⌘N on the kind it makes, and the commands; on Projects, Import .env… too.</summary>
    private static void Point(MenuFlyout menu)
    {
        if (menu.Target?.DataContext is not ShellViewModel shell)
        {
            return;
        }

        Place(menu);
        var here = shell.KindHere.Template;
        // A place's own kind that isn't a common one leads the kinds made last, so the row ⌘N makes is in the menu.
        var madeLast = new Queue<TemplateChoice>(
            (TemplateChoice.Common.Any(kind => kind.Template == here) ? [] : new[] { shell.KindHere }).Concat(shell.KindsMadeLast.Where(kind => kind.Template != here)));
        var onProjects = shell.NewStartsProject;

        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            switch (item.Name)
            {
                case "NewItemHeading":
                    item.Header = shell.NewItemHeading;
                    item.IsVisible = shell.AddsToOneOfSeveralVaults;
                    break;
                case "ImportEnv":
                    item.IsVisible = onProjects;
                    item.Command = shell.ProjectsInView?.BeginImportCommand;
                    break;
                case "NewProject":
                    item.Command = shell.NewProjectCommand;
                    item.InputGesture = onProjects ? new KeyGesture(Key.N, Command) : null;
                    break;
                case "NewFolder":
                    item.Command = shell.NewFolderInViewCommand;
                    break;
                case "Import":
                    item.Command = shell.ImportCommand;
                    break;
                case "Generate":
                    item.Command = shell.OpenGeneratorCommand;
                    break;
                case "CommonKind":
                    goto default;
                case "KindMadeLast":
                    item.IsVisible = madeLast.TryDequeue(out var kind);
                    if (kind is not null)
                    {
                        Show(item, kind);
                    }

                    goto default;
                default:
                    item.Command = shell.NewItemOfKindCommand;
                    item.InputGesture = !onProjects && Equals(item.CommandParameter, here) ? new KeyGesture(Key.N, Command) : null;
                    break;
            }
        }
    }

    // The menu hangs from New: its left edge under New's, _gap below it. The offsets are the window's own units, which the interface's zoom scales
    // the title bar within, so they are measured there.
    private static void Place(MenuFlyout menu)
    {
        if (menu.Target is not { } button
            || TopLevel.GetTopLevel(button) is not { } window
            || button.TranslatePoint(default, window) is not { } top
            || button.TranslatePoint(new Point(0, button.Bounds.Height), window) is not { } bottom)
        {
            return;
        }

        // The popup sets its content's margin, the shadow's room, back by its unscaled size but draws it scaled with the window, so the rest is
        // taken off here.
        var zoom = button.Bounds.Height > 0 ? (bottom.Y - top.Y) / button.Bounds.Height : 1;
        menu.HorizontalOffset = WindowChrome.ActionsAtEnd ? ShadowRoom.Right * (zoom - 1) : -(ShadowRoom.Left * (zoom - 1));
        menu.VerticalOffset = (_gap * zoom) - (ShadowRoom.Top * (zoom - 1));
    }
}
