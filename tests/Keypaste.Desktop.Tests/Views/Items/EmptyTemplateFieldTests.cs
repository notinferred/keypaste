using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// A field the item's kind uses but the item does not hold yet, such as a card's Number, shows as an empty row that a click fills in place, so a
/// kind change or an import that left it out never leaves it out of reach.
/// </summary>
[Trait("Level", "UI")]
public sealed class EmptyTemplateFieldTests
{
    private static readonly EntryName _card = new(string.Empty, "visa");

    [Fact]
    public Task Save_keeps_a_generated_value_in_an_empty_row_as_the_only_change() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-generated-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "visa" });
            vault.AddTag(_card, ItemKinds.CardTag);
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "visa");
        RenderedShell.Drain();
        var detail = entries.Detail!;
        detail.EditCommand.Press();
        shell.Settle();
        var row = detail.EmptyTemplateRows.Single(field => field.Name == KindFieldNames.Number).Editor!;
        row.GenerateCommand.Press();
        detail.GeneratorPopover!.UseCommand.Press();
        shell.Settle();

        Assert.True(row.Value.IsGenerated);
        var generated = row.Value.Compose();
        Assert.NotEmpty(generated);
        detail.SaveCommand.Press();
        shell.Settle();

        Assert.False(detail.IsEditing, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.True(generated == file.ReadField(_card, KindFieldNames.Number));
        Assert.True(row.Value.IsZeroed);
    });

    [Fact]
    public Task A_cards_missing_number_is_an_empty_row_that_a_click_fills() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-empty-template-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "visa" });
            vault.AddTag(_card, ItemKinds.CardTag);
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "visa");
        RenderedShell.Drain();

        var detail = entries.Detail!;
        Assert.Contains(detail.EmptyTemplateRows, row => row.Name == KindFieldNames.Number);
        var row = shell.Window.GetVisualDescendants().OfType<FieldRow>().Single(each => each.IsEffectivelyVisible && each.DataContext is EmptyTemplateRow { Name: KindFieldNames.Number });

        row.Focus();
        Assert.True(RowKeys.Begin(row));
        shell.Settle();
        Assert.True(detail.IsEditing);
        var focused = shell.Window.FocusManager?.GetFocusedElement() as Control;
        Assert.True(focused is { Name: "TemplateFieldValue" or "TemplateFieldText", DataContext: EditedFieldRow { Preset.Name: KindFieldNames.Number } }, "the empty row's editor did not take the keyboard");

        WindowInput.Type(shell.Window, "4111111111111111");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.False(detail.IsEditing, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("4111111111111111", file.ReadField(_card, KindFieldNames.Number));
        Assert.DoesNotContain(entries.Detail!.EmptyTemplateRows, each => each.Name == KindFieldNames.Number);
    });
}
