using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>The surface around the real picker, and its type choices. Each keeps its own way of leaving.</summary>
[Trait("Level", "UI")]
public sealed class PopoverTests
{
    [Fact]
    public Task The_picker_links_the_named_field_and_cancel_leaves_the_item_as_it_was() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-picker-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "service", Password = "sample" });
            vault.SetFields(new EntryName(string.Empty, "service"), [new FieldWrite("REGION", "east", Type: FieldType.Text)]);
        });
        var detail = shell.OpenPane();
        detail.BeginAddFieldCommand.Execute(null);
        var added = detail.AddedFields[^1];
        added.Name = "Target";
        added.Type = FieldType.Text;
        added.Text = "@service";
        shell.Settle();

        var picker = shell.Window.GetVisualDescendants().OfType<Border>().Single(part => part.Classes.Contains("field-picker"));
        AssertSurface(picker, new Thickness(6));
        var row = picker.GetVisualDescendants().OfType<Button>().Single(button => button.DataContext is FieldPick { Field: "REGION" });
        Assert.Equal("service › REGION", AutomationProperties.GetName(row));
        Assert.True(row.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.False(added.IsPicking);
        Assert.Equal(FieldType.Reference, added.Type);
        Assert.Equal("service › REGION", added.Linked);
        Assert.True(detail.IsEditing);
        detail.CancelCommand.Execute(null);
        Assert.DoesNotContain(detail.Fields, field => field.Name == "Target");
    });

    [Fact]
    public Task Type_and_rules_keeps_the_original_choice_on_Escape_and_closes_on_a_pick() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-rules-", vault =>
            vault.SetFields(new EntryName(string.Empty, "github"), [new FieldWrite("Department", "sales", Type: FieldType.Text)]));
        var detail = shell.OpenPane();
        detail.Fields.Single(field => field.Name == "Department").TypeAndRulesCommand.Execute(null);
        shell.Settle();

        var card = shell.Named<Border>("TypeAndRules");
        AssertSurface(card, new Thickness(16, 14));
        var type = shell.Named<Button>("TypeAndRulesType");
        Assert.True(type.Focus(NavigationMethod.Tab));
        var options = Assert.IsType<Popover>(type.Flyout);
        options.ShowAt(type);
        shell.Settle();
        var presenter = Assert.IsType<FlyoutPresenter>(Menus.Presenter(options));
        AssertFlyout(presenter);
        Assert.Equal(454, presenter.Bounds.Width);
        Assert.Equal(FieldType.Text, detail.TypeAndRules?.Type);
        var active = Option(presenter, FieldType.Text);
        Assert.Contains("active", active.Classes);
        Assert.Equal(28, active.Bounds.Height);
        Assert.True(active.Focus(NavigationMethod.Tab));
        WindowInput.Escape(TopLevel.GetTopLevel(active)!);
        shell.Settle();
        Assert.False(options.IsOpen);
        Assert.Equal("Department", detail.TypeAndRules?.Field);
        Assert.False(detail.Fields.Single(field => field.Name == "Department").IsProtected);

        options.ShowAt(type);
        shell.Settle();
        var secret = Option(Menus.Presenter(options), FieldType.Secret);
        Assert.DoesNotContain("active", secret.Classes);
        WindowInput.Tap(TopLevel.GetTopLevel(secret)!, secret);
        shell.Settle();
        Assert.False(options.IsOpen);
        Assert.Null(detail.TypeAndRules);
        Eventually.Holds(() =>
        {
            shell.Settle();
            return detail.Fields.Single(field => field.Name == "Department") is { Type: FieldType.Secret, IsProtected: true };
        }, TimeSpan.FromSeconds(10), "the type chosen in the menu was not saved");
    });

    [Fact]
    public Task A_popover_opens_from_the_keyboard_and_Escape_returns_to_its_button() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-popover-keys-");
        var project = shell.OpenProject();
        shell.Clipboard.Plant("API_TOKEN=sample\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        shell.Settle();
        var chip = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Classes.Contains("type-chip"));
        Assert.True(chip.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        shell.Settle();
        var types = Assert.IsType<Popover>(chip.Flyout);
        Assert.True(types.IsOpen);
        var presenter = Assert.IsType<FlyoutPresenter>(Menus.Presenter(types));
        AssertFlyout(presenter);
        Assert.True(Option(presenter, FieldType.Text).Focus(NavigationMethod.Tab));
        WindowInput.Escape(TopLevel.GetTopLevel(presenter)!);
        shell.Settle();
        Assert.False(types.IsOpen);
        Assert.True(chip.IsKeyboardFocusWithin);
        Assert.True(project.Paste.IsPreviewing);
    });

    [Fact]
    public Task The_type_picked_from_a_paste_preview_reaches_the_rebuilt_row_and_Cancel_forgets_it() => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-paste-type-");
        var project = shell.OpenProject();
        shell.Clipboard.Plant("API_TOKEN=sample\n");
        await project.Paste.PasteCommand.ExecuteAsync(null);
        shell.Settle();

        var preview = Assert.Single(project.Paste.Rows);
        Assert.NotNull(preview.Chip);
        var chip = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.DataContext is FieldTypeChip { TypeSubject: "API_TOKEN" } && button.IsEffectivelyVisible && button.Classes.Contains("type-chip"));
        var types = Assert.IsType<Popover>(chip.Flyout);
        Assert.True(chip.Focus(NavigationMethod.Tab));
        types.ShowAt(chip);
        shell.Settle();
        var presenter = Menus.Presenter(types);
        var unavailable = Option(presenter, FieldType.Reference);
        Assert.False(unavailable.IsEffectivelyEnabled);
        Assert.False(unavailable.Focus(NavigationMethod.Tab));
        var text = Option(presenter, FieldType.Text);
        Assert.True(text.Focus(NavigationMethod.Tab));
        WindowInput.Enter(TopLevel.GetTopLevel(text)!);
        shell.Settle();

        Assert.False(types.IsOpen);
        Assert.True(project.Paste.IsPreviewing);
        var updated = Assert.Single(project.Paste.Rows);
        Assert.NotSame(preview, updated);
        Assert.Equal(FieldType.Text, updated.Type);
        Assert.Contains(updated.TypeMenu!.Options, option => option is { IsChosen: true, IsGuessed: false, Type: FieldType.Text });
        project.Paste.CancelCommand.Execute(null);
        Assert.False(project.Paste.IsPreviewing);
        Assert.Empty(project.Paste.Rows);
    });

    /// <summary>
    /// At every zoom, in the middle and at each edge of the screen, a menu's box stands 4 from its button above or below and touches it beside, on the
    /// side it opens or the one it turns to for want of room, lines up with an end or the middle of the button, covers none of it and stays on the screen.
    /// </summary>
    [Theory]
    [MemberData(nameof(PlacementsAndZooms))]
    public Task A_menu_stands_against_its_button_at_every_zoom(PlacementMode placement, int percent) => HeadlessSession.On(() =>
        AtEverySpot(percent, (window, button, spot) =>
        {
            var menu = new ButtonMenu { Placement = placement };
            Fill(menu);
            menu.ShowAt(button);
            WindowInput.Drain();
            var card = OnScreen(Card(menu));
            var anchor = OnScreen(button);
            var screen = Limits(window);
            var beside = placement is PlacementMode.RightEdgeAlignedTop or PlacementMode.LeftEdgeAlignedBottom;
            var gap = 4 * percent / 100d;
            var (first, second) = placement switch
            {
                PlacementMode.Top => (anchor.Y - gap - card.Height, anchor.Bottom + gap),
                PlacementMode.RightEdgeAlignedTop => (anchor.Right, anchor.X - card.Width),
                PlacementMode.LeftEdgeAlignedBottom => (anchor.X - card.Width, anchor.Right),
                _ => (anchor.Bottom + gap, anchor.Y - gap - card.Height),
            };
            var fits = beside ? first >= screen.X && first + card.Width <= screen.Right : first >= screen.Y && first + card.Height <= screen.Bottom;
            Near(fits ? first : second, beside ? card.X : card.Y, $"{spot} opens away from its button");
            Assert.True(screen.Inflate(1).Contains(card), $"{spot} leaves the screen: {card}");
            var (start, end, low, high) = beside ? (card.Y, card.Bottom, anchor.Y, anchor.Bottom) : (card.X, card.Right, anchor.X, anchor.Right);
            var (least, most) = beside ? (screen.Y, screen.Bottom) : (screen.X, screen.Right);
            Assert.True(
                new[] { start - low, end - high, ((start + end) - (low + high)) / 2, start - least, end - most }.Any(off => Math.Abs(off) <= 1),
                $"{spot} lines up with neither its button nor the screen: {card} at {anchor}");
            menu.Hide();
        }));

    /// <summary>A menu that marks the choice in effect starts on it, whether its rows are its own or a list's, so one row alone is lit; any other starts at its top.</summary>
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    [InlineData(false, null)]
    [InlineData(true, null)]
    public Task A_menu_starts_on_the_choice_in_effect(bool fromAList, int? chosen) => HeadlessSession.On(() =>
        AtEverySpot(100, (window, button, spot) =>
        {
            var menu = new ButtonMenu();
            var rows = Enumerable.Range(0, 4).Select(index => new MenuItem { Header = $"Choice {index}", ToggleType = MenuItemToggleType.CheckBox, IsChecked = index == chosen }).ToList();

            if (fromAList)
            {
                menu.ItemsSource = rows;
            }
            else
            {
                rows.ForEach(row => menu.Items.Add(row));
            }

            menu.ShowAt(button);
            WindowInput.Drain();
            Assert.Equal([rows[chosen ?? 0]], rows.Where(row => row.IsSelected || row.IsFocused));
            menu.Hide();
        }));

    /// <summary>A row that opens a further menu shows its arrow, a line with a colour and a width, and a row that doesn't shows none.</summary>
    [Fact]
    public Task A_row_that_opens_a_further_menu_shows_an_arrow() => HeadlessSession.On(() =>
        AtEverySpot(100, (_, button, _) =>
        {
            var opens = new MenuItem { Header = "Move to", Items = { new MenuItem { Header = "CV" } } };
            var acts = new MenuItem { Header = "Duplicate" };
            var menu = new ButtonMenu { Items = { opens, acts } };
            menu.ShowAt(button);
            WindowInput.Drain();
            var arrow = Arrow(opens);
            Assert.True(arrow is { IsEffectivelyVisible: true, StrokeThickness: > 0, Stroke: ISolidColorBrush { Color.A: > 0 }, Bounds: { Width: > 0, Height: > 0 } }, "the arrow draws nothing");
            Assert.False(Arrow(acts).IsEffectivelyVisible);
            menu.Hide();

            static Avalonia.Controls.Shapes.Path Arrow(MenuItem row) =>
                row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(path => path.Name == "PART_ChevronPath");
        }));

    public static TheoryData<PlacementMode, int> PlacementsAndZooms()
    {
        var cases = new TheoryData<PlacementMode, int>();

        foreach (var placement in new[] { PlacementMode.BottomEdgeAlignedLeft, PlacementMode.BottomEdgeAlignedRight, PlacementMode.Bottom, PlacementMode.Top, PlacementMode.RightEdgeAlignedTop, PlacementMode.LeftEdgeAlignedBottom })
        {
            foreach (var percent in new[] { 100, 150, 200 })
            {
                cases.Add(placement, percent);
            }
        }

        return cases;
    }

    /// <summary>A menu's own window ends its box where the box is drawn: what lies round it is the shadow's room at the zoom, on every side.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(200)]
    public Task A_menu_keeps_its_shadows_room_on_every_side_at_every_zoom(int percent) => HeadlessSession.On(() =>
        AtEverySpot(percent, (window, button, spot) =>
        {
            var tip = new Popover { Placement = PlacementMode.BottomEdgeAlignedLeft, Content = new TextBlock { Text = "Details" } };
            tip.ShowAt(button);
            WindowInput.Drain();
            var card = Card(tip);
            Visual drawn = card.GetVisualAncestors().First(host => host is PopupRoot or OverlayPopupHost);
            var box = new Rect(card.TranslatePoint(default, drawn)!.Value, card.Bounds.Size * (percent / 100d));
            var room = (Thickness)button.FindResource("KpMenuShadowRoom")! * (percent / 100d);
            Near(room.Left, box.X, spot);
            Near(room.Top, box.Y, spot);
            Near(room.Right, drawn.Bounds.Width - box.Right, spot);
            Near(room.Bottom, drawn.Bounds.Height - box.Bottom, spot);
            tip.Hide();
        }));

    /// <summary>The room round a menu is its own window, so a press on the shadow closes the menu as one anywhere else outside it does.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task A_press_on_a_menus_shadow_closes_it(int percent) => HeadlessSession.On(() =>
        AtEverySpot(percent, (window, button, spot) =>
        {
            foreach (var side in new[] { new Vector(-20, 0), new Vector(0, -20), new Vector(1, 0), new Vector(0, 1) })
            {
                var menu = new ButtonMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
                Fill(menu);
                menu.ShowAt(button);
                WindowInput.Drain();
                var card = Card(menu);
                var drawn = TopLevel.GetTopLevel(card)!;
                var at = side.X < 0 || side.Y < 0
                    ? new Point(card.Bounds.Width / 2 * (side.X < 0 ? 0 : 1), card.Bounds.Height / 2 * (side.Y < 0 ? 0 : 1)) + side
                    : new Point(card.Bounds.Width * (side.X > 0 ? 1 : 0.5), card.Bounds.Height * (side.Y > 0 ? 1 : 0.5)) + (side * 20);
                var pressed = card.TranslatePoint(at, drawn)!.Value;

                // Drawn in the window, a menu at its edge has shadow no pointer reaches.
                if (new Rect(drawn.ClientSize).Contains(pressed))
                {
                    drawn.MouseDown(pressed, MouseButton.Left);
                    WindowInput.Drain();
                    Menus.WaitOutTheExit(menu);
                    Assert.False(menu.IsOpen, $"{spot} stays open at a press {side} off its box");
                }

                menu.Hide();
            }
        }));

    [Fact]
    public Task Nothing_cuts_a_menus_shadow() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-shadow-", vault => vault.AddEntry(new VaultEntry { Title = "service", Password = "sample" }));
        shell.OpenPane();
        var button = shell.Named<Button>("EntryMenu");
        var (menu, _) = Menus.Open(button);
        var card = Menus.Presenter(menu).GetVisualDescendants().OfType<Border>().Single(part => part.Name == "LayoutRoot");
        var reach = new Rect(card.Bounds.Size).Inflate((Thickness)button.FindResource("KpMenuShadowRoom")!);

        Assert.NotEqual(default, card.BoxShadow);
        Assert.All(
            card.GetVisualAncestors().TakeWhile(ancestor => ancestor is not TopLevel).Where(ancestor => ancestor.ClipToBounds),
            ancestor => Assert.True(
                new Rect(ancestor.Bounds.Size).Contains(reach.TransformToAABB(card.TransformToVisual(ancestor)!.Value)),
                $"{ancestor.GetType().Name} cuts the shadow"));
    });

    /// <summary>A corner of a secondary click's menu is at the pointer wherever on the screen the click is.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(200)]
    public Task A_secondary_clicks_menu_opens_at_the_pointer_at_every_zoom(int percent) => HeadlessSession.On(() =>
        AtEverySpot(percent, (window, button, spot) =>
        {
            var menu = new PointerMenu();
            Fill(menu);
            button.ContextFlyout = menu;
            var at = button.TranslatePoint(new Point(20, 15), window)!.Value;
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            WindowInput.Drain();
            var card = OnScreen(Card(menu));
            var pressed = window.PointToScreen(at);
            Assert.True(Math.Min(Math.Abs(card.X - pressed.X), Math.Abs(card.Right - pressed.X)) <= 2, $"{spot} opens beside the pointer: {card} at {pressed}");
            Assert.True(Math.Min(Math.Abs(card.Y - pressed.Y), Math.Abs(card.Bottom - pressed.Y)) <= 2, $"{spot} opens off the pointer's line: {card} at {pressed}");
            Assert.True(Limits(window).Inflate(1).Contains(card), $"{spot} leaves the screen: {card}");
            menu.Hide();
        }));

    // A window as large as the screen, so its edges are the ones a menu turns at.
    private static void AtEverySpot(int percent, Action<Window, Button, string> check)
    {
        InterfaceZoom.Set(percent);
        try
        {
            var zoom = percent / 100d;
            var probe = new Window();
            var size = Limits(probe).Size / zoom;
            foreach (var (spot, x, y) in new[]
            {
                ("mid", (size.Width / 2) - 20, (size.Height / 2) - 15),
                ("top left", 4, 4),
                ("top right", size.Width - 44, 4),
                ("bottom left", 4, size.Height - 34),
                ("bottom right", size.Width - 44, size.Height - 34),
                ("low", size.Width / 2, size.Height - 150),
            })
            {
                var button = new Button { Width = 40, Height = 30, Content = "x" };
                Canvas.SetLeft(button, x);
                Canvas.SetTop(button, y);
                var window = new Window { Width = size.Width * zoom, Height = size.Height * zoom, Content = new ZoomFrame(new Canvas { Children = { button } }) };
                window.Show();
                WindowInput.Drain();
                var platform = PopupOptions(window);

                var usual = platform.OverlayPopups;
                try
                {
                    // The app's menus are windows of their own; where a platform gives none, Avalonia draws them in the window.
                    foreach (var drawnInWindow in new[] { false, true })
                    {
                        platform.OverlayPopups = drawnInWindow;
                        check(window, button, drawnInWindow ? $"{spot}, in the window" : spot);
                        WindowInput.Drain();
                    }
                }
                finally
                {
                    platform.OverlayPopups = usual;
                }

                window.Close();
                WindowInput.Drain();
            }
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    }

    // The headless platform keeps its options to itself, and every window of the run shares them.
    private static AvaloniaHeadlessPlatformOptions PopupOptions(Window window)
    {
        var platform = typeof(TopLevel).GetProperty("PlatformImpl")!.GetValue(window)!;
        return (AvaloniaHeadlessPlatformOptions)platform.GetType().GetField("_options", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(platform)!;
    }

    private static void Fill(MenuFlyout menu)
    {
        for (var choice = 1; choice <= 5; choice++)
        {
            menu.Items.Add(new MenuItem { Header = $"Choice number {choice}" });
        }
    }

    private static Border Card(PopupFlyoutBase flyout) => Menus.Presenter(flyout).GetVisualDescendants().OfType<Border>().Single(part => part.Name == "LayoutRoot");

    private static Rect Limits(Window window) => window.Screens.Primary!.WorkingArea.ToRect(1);

    private static Rect OnScreen(Control control)
    {
        var from = control.PointToScreen(default);
        var to = control.PointToScreen(new Point(control.Bounds.Width, control.Bounds.Height));
        return new Rect(from.X, from.Y, to.X - from.X, to.Y - from.Y);
    }

    private static void Near(double wanted, double got, string what) => Assert.True(Math.Abs(wanted - got) <= 1, $"{what}: {got}, not {wanted}");

    private static Button Option(Control presenter, FieldType type) => presenter.GetVisualDescendants().OfType<Button>()
        .Single(button => button.DataContext is FieldTypeOption option && option.Type == type);

    private static void AssertFlyout(FlyoutPresenter presenter)
    {
        var card = presenter.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "LayoutRoot" && part.TemplatedParent == presenter);
        AssertSurface(card, new Thickness(6));
    }

    private static void AssertSurface(Border box, Thickness inset)
    {
        Assert.Equal(new Thickness(1), box.BorderThickness);
        Assert.Equal(new CornerRadius(12), box.CornerRadius);
        Assert.Equal(inset, box.Padding);
        Assert.Equal(box.FindResource(box.ActualThemeVariant, "KpSurface"), box.Background);
        Assert.Equal(box.FindResource(box.ActualThemeVariant, "KpRingSurface"), box.BorderBrush);
        Assert.Equal(Assert.IsType<BoxShadows>(box.FindResource(box.ActualThemeVariant, "KpShadow")), box.BoxShadow);
    }
}
