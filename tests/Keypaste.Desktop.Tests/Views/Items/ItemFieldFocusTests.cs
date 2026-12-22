using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Escape_closes_a_note_opened_by_click_and_returns_to_Open(bool readOnly) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-focus-", Seed);
        var path = shell.Session.VaultPath!;
        var attributes = File.GetAttributes(path);
        try
        {
            if (readOnly)
            {
                File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
            }

            var detail = Open(shell).Detail!;
            Assert.Equal(readOnly, detail.IsReadOnlyVault);
            var cell = NoteCell(shell);
            WindowInput.Reveal(shell.Window, cell);
            WindowInput.Hover(shell.Window, cell);
            shell.Tap(cell.OpenButton);
            var shown = shell.Named<RevealedValue>("OpenedNoteText");
            Assert.True(shown.IsRevealed && shown.Rendered == _lines);
            Assert.False(Assert.IsType<RevealedValue>(cell.Content).IsRevealed);
            AutomationSurface.AssertNothingExposes(shell.Window, _lines);
            var close = shell.Named<Button>("CloseOpenedNote");
            Assert.True(close.IsFocused);
            Assert.DoesNotContain(":focus-visible", close.Classes);

            WindowInput.Escape(shell.Window);
            shell.Settle();
            Assert.False(detail.ShowsOpenedNote);
            Assert.False(shown.IsRevealed);
            Assert.Null(RevealedValue.Shown);
            Assert.True(cell.OpenButton.IsFocused);
            Assert.Equal(0, shell.Clipboard.SetCount);
            Assert.False(detail.IsEditing);
        }
        finally
        {
            File.SetAttributes(path, attributes);
        }
    });

    [Theory]
    [InlineData(RawInputModifiers.None)]
    [InlineData(RawInputModifiers.Shift)]
    public Task The_first_Tab_after_clicking_Open_draws_focus_on_Close(RawInputModifiers modifiers) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-tab-", Seed);
        var detail = Open(shell).Detail!;
        var cell = NoteCell(shell);
        WindowInput.Reveal(shell.Window, cell);
        WindowInput.Hover(shell.Window, cell);
        shell.Tap(cell.OpenButton);
        var close = shell.Named<Button>("CloseOpenedNote");
        var layer = AdornerLayer.GetAdornerLayer(close)!;
        Assert.True(close.IsFocused);
        Assert.Empty(layer.Children);

        shell.Window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
        shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
        shell.Settle();
        Assert.True(close.IsFocused);
        Assert.Contains(":focus-visible", close.Classes);
        Assert.Single(layer.Children);
        Assert.True(shell.Named<RevealedValue>("OpenedNoteText").IsRevealed);

        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.False(detail.ShowsOpenedNote);
        Assert.Null(RevealedValue.Shown);
        Assert.True(cell.OpenButton.IsFocused);
    });

    [Fact]
    public Task Holding_Return_on_Open_cannot_press_Close() => CheckHeldReturn(opening: true);

    [Fact]
    public Task Holding_Return_on_Close_cannot_reopen_the_note() => CheckHeldReturn(opening: false);

    private static Task CheckHeldReturn(bool opening) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-return-", Seed);
        var detail = Open(shell).Detail!;
        var open = NoteCell(shell).OpenButton;
        Assert.True(open.Focus(NavigationMethod.Tab));
        if (!opening)
        {
            WindowInput.Enter(shell.Window);
            shell.Settle();
            Assert.True(shell.Named<Button>("CloseOpenedNote").IsFocused);
        }

        shell.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shell.Settle();
        Assert.Equal(opening, detail.ShowsOpenedNote);
        Assert.True((opening ? shell.Named<Button>("CloseOpenedNote") : open).IsFocused);
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal(opening, detail.ShowsOpenedNote);

        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.Equal(!opening, detail.ShowsOpenedNote);
        if (opening)
        {
            Assert.True(open.IsFocused);
            WindowInput.Enter(shell.Window);
            shell.Settle();
        }

        Assert.True(shell.Named<Button>("CloseOpenedNote").IsFocused);
        WindowInput.Escape(shell.Window);
        shell.Settle();
        Assert.False(detail.ShowsOpenedNote);
        Assert.True(open.IsFocused);
        Assert.Null(RevealedValue.Shown);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    [Fact]
    public Task The_keyboard_stays_in_the_note_until_Close_returns_it_to_Open() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-keys-", Seed);
        var detail = Open(shell).Detail!;
        var open = NoteCell(shell).OpenButton;
        Assert.True(open.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.True(detail.ShowsOpenedNote);
        var close = shell.Named<Button>("CloseOpenedNote");
        Assert.True(close.IsFocused);
        Assert.Contains(":focus-visible", close.Classes);
        foreach (var modifiers in new[] { RawInputModifiers.None, RawInputModifiers.Shift })
        {
            shell.Window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
            shell.Window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
            shell.Settle();
            Assert.True(shell.Named<SheetBox>("OpenedNote").IsKeyboardFocusWithin);
        }

        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.False(detail.ShowsOpenedNote);
        Assert.True(open.IsFocused);
        Assert.Null(RevealedValue.Shown);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    [Fact]
    public Task Dismissing_a_note_returns_to_Open_and_lock_clears_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-note-dismiss-", Seed);
        var detail = Open(shell).Detail!;
        var open = NoteCell(shell).OpenButton;
        Assert.True(open.Focus(NavigationMethod.Tab));
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.True(detail.ShowsOpenedNote);
        shell.TapOutside();
        Assert.False(detail.ShowsOpenedNote);
        Assert.Null(RevealedValue.Shown);
        Assert.True(open.IsFocused);
        WindowInput.Enter(shell.Window);
        shell.Settle();
        Assert.True(shell.Named<Button>("CloseOpenedNote").IsFocused);
        shell.PressLock();
        Assert.False(detail.ShowsOpenedNote);
        Assert.Null(RevealedValue.Shown);
        Assert.False(open.IsFocused);
        Assert.Equal(0, shell.Clipboard.SetCount);
    });

    private static CopyableValue NoteCell(RenderedShell shell) =>
        Assert.Single(ItemEditTests.FieldRowOf(shell, "Instructions").GetVisualDescendants().OfType<CopyableValue>());

    private static void Seed(Core.Vault vault) =>
        vault.CreateEntry(new VaultEntry { Title = "Sample" },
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
