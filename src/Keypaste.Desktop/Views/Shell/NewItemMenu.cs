using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.Views.Shell;

/// <summary>
/// The title bar's New menu (final 310): the common kinds, then Project…, Folder…, Import… and Generate password, with several vaults unlocked
/// under a heading naming the vault it adds to; opening 4 px under New, raised on a shadow, pointed at the shell as it opens. The other templates
/// are in File › New item by kind.
/// </summary>
internal static class NewItemMenu
{
    public static readonly AttachedProperty<bool> OffersTemplatesProperty =
        AvaloniaProperty.RegisterAttached<MenuFlyout, bool>("OffersTemplates", typeof(NewItemMenu));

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

    // Made before the menu first opens, as the app's other menus are.
    private static void Build(MenuFlyout menu)
    {
        menu.Items.Clear();

        // A heading, not a command: read as text, passed over by the keyboard and drawn as a heading rather than as a row that is off; shown
        // only while several vaults are unlocked, since with one the item can go nowhere else.
        var heading = new MenuItem { Name = "NewItemHeading", Classes = { "heading" }, IsVisible = false };
        menu.Items.Add(heading);

        foreach (var kind in TemplateChoice.Common)
        {
            var row = new MenuItem { Name = "CommonKind", Header = kind.Label, Icon = new KpIcon { Icon = kind.Icon }, CommandParameter = kind.Template };
            AutomationProperties.SetName(row, kind.Label);
            menu.Items.Add(row);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Name = "NewProject", Header = Strings.NewMenuProject, Icon = new KpIcon { Icon = "box" } });
        menu.Items.Add(new MenuItem { Name = "NewFolder", Header = Strings.NewMenuFolder, Icon = new KpIcon { Icon = "folder" } });
        menu.Items.Add(new MenuItem { Name = "Import", Header = Strings.NewMenuImport, Icon = new KpIcon { Icon = "download" } });
        menu.Items.Add(new MenuItem
        {
            Name = "Generate",
            Header = Strings.GeneratePassword,
            Icon = new KpIcon { Icon = "wand-2" },
            InputGesture = DrawnSystem.IsMac ? new KeyGesture(Key.G, KeyModifiers.Meta | KeyModifiers.Alt) : null,
        });

        foreach (var row in menu.Items.OfType<MenuItem>().Where(row => row.InputGesture is null))
        {
            row.PropertyChanged += SayReturn;
        }
    }

    // The chosen row says the key that takes it, as the menu opens with its first row chosen.
    private static void SayReturn(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == SelectingItemsControl.IsSelectedProperty && sender is MenuItem row)
        {
            row.InputGesture = row.IsSelected ? new KeyGesture(Key.Enter) : null;
        }
    }

    /// <summary>Points the rows at the shell the menu opens over: its vault's heading and the commands.</summary>
    private static void Point(MenuFlyout menu)
    {
        if (menu.Target?.DataContext is not ShellViewModel shell)
        {
            return;
        }

        Popover.Place(menu, (double)menu.Target.FindResource("KpNewMenuGap")!);

        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            switch (item.Name)
            {
                case "NewItemHeading":
                    item.Header = shell.NewItemHeading;
                    item.IsVisible = shell.AddsToOneOfSeveralVaults;
                    break;
                case "NewProject":
                    item.Command = shell.NewProjectCommand;
                    break;
                case "NewFolder":
                    item.Command = shell.NewFolderCommand;
                    break;
                case "Import":
                    item.Command = shell.ImportCommand;
                    break;
                case "Generate":
                    item.Command = shell.OpenGeneratorCommand;
                    break;
                default:
                    item.Command = shell.NewItemOfKindCommand;
                    break;
            }
        }
    }
}
