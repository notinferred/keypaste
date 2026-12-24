using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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

    [Theory]
    [InlineData(100, PlacementMode.BottomEdgeAlignedLeft)]
    [InlineData(200, PlacementMode.BottomEdgeAlignedLeft)]
    [InlineData(200, PlacementMode.BottomEdgeAlignedRight)]
    [InlineData(200, PlacementMode.LeftEdgeAlignedBottom)]
    [InlineData(200, PlacementMode.Bottom)]
    public Task A_flyout_stays_against_its_button_at_the_windows_zoom(int percent, PlacementMode placement) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);
        var tip = new Popover { Placement = placement, Content = new TextBlock { Text = "Details" } };
        var button = new Button { Content = "Learn more", Flyout = tip, Margin = new Thickness(300, 150, 0, 0) };
        var window = new Window { Width = 1150, Height = 800, Content = new ZoomFrame(new Canvas { Children = { button } }) };
        try
        {
            window.Show();
            WindowInput.Drain();
            tip.ShowAt(button);
            WindowInput.Drain();
            var card = Menus.Presenter(tip).GetVisualDescendants().OfType<Border>().Single(part => part.Name == "LayoutRoot");
            var anchor = placement switch
            {
                PlacementMode.Bottom => button.Bounds.Width / 2,
                PlacementMode.BottomEdgeAlignedRight => button.Bounds.Width,
                _ => 0,
            };
            var edge = placement switch
            {
                PlacementMode.Bottom => new Point(card.Bounds.Width / 2, 0),
                PlacementMode.BottomEdgeAlignedRight => new Point(card.Bounds.Width, 0),
                PlacementMode.LeftEdgeAlignedBottom => new Point(card.Bounds.Width, card.Bounds.Height),
                _ => default,
            };
            var under = button.PointToScreen(new Point(anchor, button.Bounds.Height));
            var aligned = card.PointToScreen(edge);
            Assert.InRange(aligned.X, under.X - 1, under.X + 1);
            Assert.InRange(aligned.Y, under.Y - 1, under.Y + 1);
        }
        finally
        {
            window.Close();
            InterfaceZoom.Set(100);
        }
    });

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

    [Theory]
    [InlineData(100)]
    [InlineData(200)]
    public Task A_secondary_clicks_menu_opens_at_the_pointer_at_the_windows_zoom(int percent) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(percent);
        var box = new Border { Background = Brushes.Black, Width = 200, Height = 40, Margin = new Thickness(20, 50, 0, 0), ContextFlyout = new PointerMenu { Items = { new MenuItem { Header = "Copy" } } } };
        var window = new Window { Width = 1150, Height = 800, Content = new ZoomFrame(new Canvas { Children = { box } }) };
        try
        {
            window.Show();
            WindowInput.Drain();
            var at = box.TranslatePoint(new Point(50, 20), window)!.Value;
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            WindowInput.Drain();
            var card = Menus.Presenter((MenuFlyout)box.ContextFlyout).GetVisualDescendants().OfType<Border>().Single(part => part.Name == "LayoutRoot");
            var corner = card.PointToScreen(default);
            var pressed = window.PointToScreen(at);
            Assert.InRange(corner.X, pressed.X - 2, pressed.X + 2);
            Assert.InRange(corner.Y, pressed.Y - 2, pressed.Y + 2);
        }
        finally
        {
            box.ContextFlyout.Hide();
            window.Close();
            InterfaceZoom.Set(100);
        }
    });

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
