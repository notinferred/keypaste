using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// A field the item's kind uses but the item does not hold yet, such as a card's Number, shows as an empty row that a click fills in place, so a
/// kind change or an import that left it out never leaves it out of reach.
/// </summary>
[Trait("Level", "UI")]
public sealed class EmptyTemplateFieldTests
{
    private static readonly EntryName _card = new(string.Empty, "visa");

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

        shell.Tap(row);
        Assert.Equal(ItemParts.Field(KindFieldNames.Number), detail.EditingPart);
        var editor = shell.Window.GetVisualDescendants().OfType<SecretEditor>().SingleOrDefault(each => each.IsEffectivelyVisible);
        var text = shell.Window.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(each => each.Name == "TemplateFieldText" && each.IsEffectivelyVisible);
        Assert.True(editor?.IsFocused == true || text?.IsFocused == true, "the empty row's editor did not take the keyboard");

        WindowInput.Type(shell.Window, "4111111111111111");
        WindowInput.Enter(shell.Window);
        shell.Settle();

        Assert.False(detail.IsEditingPart, entries.Error);
        using var file = ClaimedVault.Open(shell.Session.VaultPath!, RenderedShell.Master);
        Assert.Equal("4111111111111111", file.ReadField(_card, KindFieldNames.Number));
        Assert.DoesNotContain(entries.Detail!.EmptyTemplateRows, each => each.Name == KindFieldNames.Number);
    });
}
