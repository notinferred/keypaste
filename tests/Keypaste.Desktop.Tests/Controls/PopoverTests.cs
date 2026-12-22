using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>The surface around the real picker, its type choices, and a tip. Each keeps its own way of leaving.</summary>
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
    public Task The_empty_projects_tip_opens_from_the_keyboard_and_returns_to_its_link() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-projects-tip-", vault =>
            Assert.Equal(DeletionOutcome.Recycled, vault.RemoveEntry(ProjectVariables.Home("billing"))));
        var projects = shell.Show<EnvSetsViewModel>(DestinationKind.EnvSets);
        Assert.True(projects.IsEmpty);
        var link = shell.Window.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && AutomationProperties.GetName(button) == Strings.LearnMoreAboutProjects);
        Assert.True(link.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        shell.Settle();
        var tip = Assert.IsType<Popover>(link.Flyout);
        Assert.True(tip.IsOpen);
        var presenter = Assert.IsType<FlyoutPresenter>(Menus.Presenter(tip));
        AssertFlyout(presenter);
        Assert.Contains(presenter.GetVisualDescendants().OfType<TextBlock>(), text =>
            text.IsEffectivelyVisible && text.IsFocused && text.Text == Strings.AProjectIsTheItemsInYourX4fbb7f);
        WindowInput.Escape(TopLevel.GetTopLevel(presenter)!);
        shell.Settle();
        Assert.False(tip.IsOpen);
        Assert.True(link.IsKeyboardFocusWithin);
    });

    [Fact]
    public Task A_backups_tip_uses_the_same_surface_and_still_closes_on_Escape() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-backups-popover-");
        var settings = shell.Show<SettingsViewModel>(DestinationKind.Settings);
        settings.Section = SettingsSectionChoice.ThisVault;
        shell.Settle();
        var button = shell.Named<Button>("LearnMoreBackups");
        var tip = Assert.IsType<Popover>(button.Flyout);
        tip.ShowAt(button);
        shell.Settle();
        var presenter = Assert.IsType<FlyoutPresenter>(Menus.Presenter(tip));
        AssertFlyout(presenter);
        Assert.Contains(presenter.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Name == "BackupsDetails" && text.IsEffectivelyVisible);
        WindowInput.Escape(TopLevel.GetTopLevel(presenter)!);
        shell.Settle();
        Assert.False(tip.IsOpen);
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
        Assert.True(preview.HasTypeMenu);
        var chip = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => ReferenceEquals(button.DataContext, preview) && button.Classes.Contains("type-chip"));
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
