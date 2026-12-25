using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>What opens for a field's row, its type menu, the question before a deletion and a box's suggestions, keeps a gap to the row, over it where there is no room under it.</summary>
[Trait("Level", "UI")]
public sealed class OpensClearOfTheRowTests
{
    private static readonly EntryName _box = new(string.Empty, "box");

    private static EntriesViewModel Open(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "box");
        shell.Settle();
        return entries;
    }

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = "box", Username = "ops" });
        Assert.True(vault.SetFields(_box, [.. Enumerable.Range(1, 12).Select(field => new FieldWrite($"Field {field}", "north", Protect: false, Type: FieldType.Text))]));
    }

    private static Rect OnScreen(Control control)
    {
        var from = control.PointToScreen(default);
        var to = control.PointToScreen(new Point(control.Bounds.Width, control.Bounds.Height));
        return new Rect(from.X, from.Y, to.X - from.X, to.Y - from.Y);
    }

    private static void KeepsTheGap(Rect row, Rect card, double gap, string what)
    {
        var under = Math.Abs(card.Y - (row.Bottom + gap));
        var over = Math.Abs(card.Bottom - (row.Y - gap));
        Assert.True(Math.Min(under, over) <= 2, $"{what}: the row is {row} and what it opened {card}, not {gap} apart");
    }

    [Theory]
    [InlineData("Field 1", 100)]
    [InlineData("Field 12", 100)]
    [InlineData("Field 1", 200)]
    [InlineData("Field 12", 200)]
    public Task The_type_menu_leaves_the_line_being_written_in_view(string name, int zoom) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-clear-type-", Seed);
        InterfaceZoom.Set(zoom);

        // Tall enough at 200% to hold the menu beside the row.
        shell.Window.Height = 8 * zoom;
        var detail = Open(shell).Detail!;
        detail.EditCommand.Execute(null);
        shell.Settle();
        detail.EditorOf(name).ChangeTypeCommand.Press();
        shell.Settle();

        var chip = shell.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "EditedFieldType" && button.Flyout!.IsOpen);
        var row = chip.FindAncestorOfType<FieldRow>()!;
        var card = ((FieldTypeMenuView)((Flyout)chip.Flyout!).Content!).GetVisualAncestors().OfType<Border>().First(part => part.Name == "LayoutRoot");
        KeepsTheGap(OnScreen(row), OnScreen(card), 4 * zoom / 100d, name);
        Assert.Equal(OnScreen(chip).Right, OnScreen(card).Right, 2d);
        chip.Flyout!.Hide();
    });

    [Theory]
    [InlineData("Field 1", 100)]
    [InlineData("Field 12", 100)]
    [InlineData("Field 1", 200)]
    [InlineData("Field 12", 200)]
    public Task The_question_before_a_deletion_leaves_its_field_in_view_as_the_window_changes(string name, int zoom) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-clear-delete-", Seed);
        InterfaceZoom.Set(zoom);
        Open(shell);
        var row = shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(row => row.Label == name && row.IsEffectivelyVisible);
        row.BringIntoView();
        row.Focus(NavigationMethod.Tab);
        shell.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        shell.Settle();
        var card = shell.Named<Border>("DeleteField");
        KeepsTheGap(OnScreen(row), OnScreen(card), 30 * zoom / 100d, name);

        shell.Window.Width -= 200;
        shell.Settle();
        KeepsTheGap(OnScreen(row), OnScreen(card), 30 * zoom / 100d, $"{name}, in a narrower window");
    });

    [Fact]
    public Task A_username_boxs_suggestions_are_a_menu() => HeadlessSession.On(() =>
    {
        var longest = string.Concat(Enumerable.Repeat("a-long-name-", 12)) + "@example.com";
        using var shell = new RenderedShell("keypaste-clear-names-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "one", Username = "alex@example.com" });
            vault.AddEntry(new VaultEntry { Title = "two", Username = longest });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.BeginAddCommand.Execute(null);
        RenderedShell.Drain();
        var box = shell.Named<UsernameBox>("NewEntryUsername");
        box.GetVisualDescendants().OfType<TextBox>().First().Focus(NavigationMethod.Tab);
        shell.Window.KeyTextInput("a");
        shell.Settle();
        Assert.True(box.IsDropDownOpen);

        var list = box.GetVisualDescendants().OfType<Popup>().Single().Child!.GetSelfAndVisualDescendants().OfType<ListBox>().Single();
        var card = list.GetVisualAncestors().OfType<Border>().First(part => part.Name == "PART_SuggestionsContainer");
        var rows = list.GetVisualDescendants().OfType<ListBoxItem>().ToList();
        Assert.Equal(2, rows.Count);
        KeepsTheGap(OnScreen(box.FindAncestorOfType<FieldRow>()!), OnScreen(card), 8, "the suggestions");
        Assert.All(rows, row =>
        {
            Assert.Equal(28, row.Bounds.Height);
            Assert.Equal(OnScreen(card).X + 7, OnScreen(row).X, 1.5);
            Assert.True(OnScreen(row).Right <= OnScreen(card).Right - 5, $"a row at {OnScreen(row)} reaches the menu's edge at {OnScreen(card)}");
        });
        Assert.True(OnScreen(card).Right <= OnScreen(shell.Window).Right, $"the menu at {OnScreen(card)} leaves the window");
    });
}
