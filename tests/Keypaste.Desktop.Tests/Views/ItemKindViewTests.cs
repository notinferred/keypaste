using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// A database item drawn in the real shell: its known plain fields in the clear in the template's order, every other value,
/// a plain one KeePass users keep secrets in included, out of the accessibility tree in the pane and in Edit (THREATS T-22).
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemKindViewTests
{
    private const string _plainSecret = "SENTINEL-UNKNOWN-PLAIN-0c3f9e";
    private const string _password = "SENTINEL-DB-PASSWORD-51d0aa";

    private static readonly EntryName _db = new(string.Empty, "billing-db");

    private static void Seed(Vault vault) =>
        vault.CreateEntry(
            new VaultEntry { Title = _db.Title, GroupPath = string.Empty, Username = "app_rw", Password = _password, Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false),
                new FieldWrite(IndexedEntry.HostField, "db.acme.internal", Protect: false),
                new FieldWrite(DatabaseEngines.PortField, "5432", Protect: false),
                new FieldWrite(DatabaseEngines.UrlField, "postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}", Protect: true),
                new FieldWrite("Region", _plainSecret, Protect: false),
            ],
            []);

    [Fact]
    public Task Known_plain_values_show_in_the_clear_and_nothing_else_reaches_the_accessibility_tree() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-item-kind-view-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == _db.Title);
        RenderedShell.Drain();

        var lead = shell.Named<ItemsControl>("LeadFields");
        Assert.Equal(
            ["PostgreSQL", "db.acme.internal", "5432"],
            lead.GetVisualDescendants().OfType<SelectableTextBlock>().Where(text => text.Name == "PlainFieldValue" && text.IsVisible).Select(text => text.Text));
        Assert.Contains(shell.Named<ItemsControl>("TrailFields").GetVisualDescendants().OfType<RevealedValue>(), value => value.Name == "FieldValue" && value.IsVisible);
        Assert.Contains(shell.Named<ItemsControl>("CustomFields").GetVisualDescendants().OfType<RevealedValue>(), value => value.Name == "FieldValue" && value.IsVisible);
        Assert.True(shell.Named<StackPanel>("ServerCard").IsEffectivelyVisible);
        AutomationSurface.AssertNothingExposes(shell.Window, _plainSecret);
        AutomationSurface.AssertNothingExposes(shell.Window, _password);

        // Each field is edited in place on its own: a known plain value as text, anything else in the drawn secret editor.
        entries.Detail!.EditPartCommand.Press(ItemParts.Field("Port"));
        RenderedShell.Drain();

        var port = shell.Window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "TemplateFieldText" && box.IsEffectivelyVisible && box.DataContext is EditedFieldRow { Name: "Port" });
        Assert.Equal("5432", port.Text);
        entries.Detail.RestoreCommand.Press();
        RenderedShell.Drain();

        entries.Detail.EditPartCommand.Press(ItemParts.Field("Region"));
        RenderedShell.Drain();
        Assert.Contains(
            shell.Window.GetVisualDescendants().OfType<SecretEditor>(),
            editor => editor.Name == "EditedFieldValue" && editor.IsEffectivelyVisible && editor.DataContext is EditedFieldRow { Name: "Region" });
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible && box.Text == _plainSecret);
        AutomationSurface.AssertNothingExposes(shell.Window, _plainSecret);
        AutomationSurface.AssertNothingExposes(shell.Window, _password);
    });
}
