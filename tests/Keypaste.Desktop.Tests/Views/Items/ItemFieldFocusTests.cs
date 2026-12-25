using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

[Trait("Level", "UI")]
public sealed class ItemFieldFocusTests
{
    private const string _lines = "SENTINEL-NOTE-ff32";

    [Theory]
    [InlineData(FieldType.Checkbox)]
    [InlineData(FieldType.PrivateKey)]
    public Task A_rebuilt_field_without_a_copy_button_keeps_the_keyboard(FieldType type) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-focus-", Seed);
        var detail = Open(shell).Detail!;
        var row = ItemEditTests.FieldRowOf(shell, "Region");
        Assert.True(row.Focus(NavigationMethod.Tab));
        Assert.IsType<EntryFieldRow>(row.DataContext).TypeAndRulesCommand.Execute(null);
        shell.Settle();

        var picker = shell.Named<Button>("TypeAndRulesType");
        var option = detail.TypeAndRules!.Menu.Options.Single(choice => choice.Type == type);
        shell.Tap(picker);
        var menu = Assert.IsAssignableFrom<PopupFlyoutBase>(picker.Flyout);
        var button = Menus.Presenter(menu).GetVisualDescendants().OfType<Button>().Single(child => ReferenceEquals(child.DataContext, option));
        WindowInput.Tap(TopLevel.GetTopLevel(button)!, button);
        Eventually.Holds(() =>
        {
            shell.Settle();
            return detail.ListedFields.Any(field => field.Name == "Region" && field.Type == type);
        }, TimeSpan.FromSeconds(5), "the chosen type was not saved");

        var rebuilt = ItemEditTests.FieldRowOf(shell, "Region");
        Assert.Empty(rebuilt.GetVisualDescendants().OfType<CopyableValue>());
        if (type == FieldType.Checkbox)
        {
            var check = Assert.Single(rebuilt.GetVisualDescendants().OfType<CheckBox>());
            Assert.True(check.IsChecked);
            Assert.True(check.IsFocused);
        }
        else
        {
            Assert.True(rebuilt.IsFocused);
        }

        Assert.Equal(0, shell.Clipboard.SetCount);
        Assert.False(detail.IsEditing);
    });

    [Fact]
    public Task A_pending_focus_move_leaves_another_items_same_named_field_alone() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-field-switch-", Seed);
        var entries = Open(shell);
        var detail = entries.Detail!;
        var next = entries.Rows.Single(item => item.Title == "github");
        // Switch after the write, before the view's posted focus move runs.
        detail.FieldRebuilt += _ => entries.Selected = next;
        detail.Fields.Single(field => field.Name == "Region").TypeAndRulesCommand.Execute(null);
        var option = detail.TypeAndRules!.Menu.Options.Single(choice => choice.Type == FieldType.Secret);
        option.Command.Execute(option);
        Eventually.Holds(() =>
        {
            shell.Settle();
            return entries.Selected == next;
        }, TimeSpan.FromSeconds(5), "the field was not rebuilt");

        Assert.False(ItemEditTests.FieldRowOf(shell, "Region").IsKeyboardFocusWithin);
    });

    /// <summary>Both kinds of note are hidden and shown again by the same switch, which leaves the keyboard on the note's row.</summary>
    [Theory]
    [InlineData("Instructions")]
    [InlineData("Notes")]
    public Task Starts_hidden_hides_a_note_and_leaves_the_keyboard_on_its_row(string name) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-hide-", Seed);
        var detail = Open(shell).Detail!;
        Assert.Contains(AutomationSurface.Of(shell.Window), found => found.Text.Contains(_lines, StringComparison.Ordinal));

        foreach (var hidden in new[] { true, false })
        {
            var row = RowOf(shell, name);
            Assert.True(row.Focus(NavigationMethod.Tab));
            Assert.IsAssignableFrom<ItemField>(row.DataContext).TypeAndRulesCommand!.Execute(null);
            shell.Settle();
            var toggle = shell.Named<ToggleSwitch>("TypeAndRulesHidden");
            Assert.True(toggle.IsEffectivelyEnabled);
            Assert.Equal(!hidden, toggle.IsChecked);
            shell.Tap(toggle);
            Eventually.Holds(() =>
            {
                shell.Settle();
                return Assert.IsAssignableFrom<ItemField>(RowOf(shell, name).DataContext).StartsHidden == hidden;
            }, TimeSpan.FromSeconds(5), "the note's switch was not saved");

            Assert.Null(detail.TypeAndRules);
            Assert.True(RowOf(shell, name).IsKeyboardFocusWithin);
            var cell = Assert.Single(RowOf(shell, name).GetVisualDescendants().OfType<CopyableValue>());
            Assert.Equal(hidden, cell.Masked);
            Assert.Equal(hidden, cell.RevealToggle.IsVisible);
            Assert.Equal(!hidden, AutomationSurface.Of(cell).Any(found => found.Text.Contains(_lines, StringComparison.Ordinal)));
            Assert.Equal(!hidden, cell.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == _lines));

            if (hidden)
            {
                shell.Toggle(cell.RevealToggle);
                var shown = cell.GetVisualDescendants().OfType<RevealedValue>().Single();
                Assert.True(shown.IsRevealed && shown.Rendered == _lines);
                Assert.DoesNotContain(AutomationSurface.Of(cell), found => found.Text.Contains(_lines, StringComparison.Ordinal));
            }
        }

        Assert.False(detail.IsEditing);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    [Fact]
    public Task A_vault_that_cannot_be_written_keeps_its_notes_readable_and_their_switch_unpressable() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-read-only-", Seed);
        var path = shell.Session.VaultPath!;
        var attributes = File.GetAttributes(path);
        try
        {
            File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
            shell.Session.Changes.Look();
            var detail = Open(shell).Detail!;
            Assert.True(detail.IsReadOnlyVault);
            Assert.IsType<EntryFieldRow>(RowOf(shell, "Instructions").DataContext).TypeAndRulesCommand.Execute(null);
            shell.Settle();
            Assert.False(shell.Named<ToggleSwitch>("TypeAndRulesHidden").IsEffectivelyEnabled);
            Assert.Equal(_lines, Assert.IsType<EntryFieldRow>(RowOf(shell, "Instructions").DataContext).DisplayValue);
        }
        finally
        {
            File.SetAttributes(path, attributes);
        }
    });

    [Fact]
    public Task A_lock_hides_a_revealed_note_and_leaves_nothing_of_either_kind_on_screen() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-lock-", vault =>
        {
            Seed(vault);
            Assert.True(vault.SetNoteHidden(new EntryName(string.Empty, "Sample"), "Instructions", hidden: true));
        });
        Open(shell);
        var cell = NoteCell(shell);
        shell.Toggle(cell.RevealToggle);
        Assert.NotNull(RevealedValue.Shown);

        shell.PressLock();

        Assert.Null(RevealedValue.Shown);
        AutomationSurface.AssertNothingExposes(shell.Window, _lines);
        Assert.DoesNotContain(ShownText.Runs(shell.Window), run => run.Contains(_lines, StringComparison.Ordinal));
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    private static FieldRow RowOf(RenderedShell shell, string name) =>
        name == "Notes" ? shell.Named<FieldRow>("NotesRow") : ItemEditTests.FieldRowOf(shell, name);

    private static CopyableValue NoteCell(RenderedShell shell) =>
        Assert.Single(ItemEditTests.FieldRowOf(shell, "Instructions").GetVisualDescendants().OfType<CopyableValue>());

    private static void Seed(Vault vault) =>
        vault.CreateEntry(new VaultEntry { Title = "Sample", Notes = _lines },
            [new FieldWrite("Region", "true", Protect: false, Type: FieldType.Text),
             new FieldWrite("Instructions", _lines, Type: FieldType.Note)], []);

    private static EntriesViewModel Open(RenderedShell shell)
    {
        shell.Window.Width = 1400;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(item => item.Title == "Sample");
        shell.Settle();
        return entries;
    }
}
