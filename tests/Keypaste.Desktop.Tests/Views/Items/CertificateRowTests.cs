using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

[Trait("Level", "UI")]
public sealed class CertificateRowTests
{
    private static void Seed(Core.Vault vault)
    {
        var certificate = FieldScreensExport.DemoCertificate("api.acme.dev", AppClock.Start.AddDays(20), "api.acme.dev");
        vault.AddEntry(new VaultEntry { Title = "TLS" });
        Assert.True(vault.SetFields(new EntryName(string.Empty, "TLS"), [new FieldWrite("Chain", certificate, Type: FieldType.Certificate)]));
    }

    [Fact]
    public Task The_certificate_facts_span_the_row_and_leave_with_it_during_edit() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-certificate-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "TLS");
        shell.Settle();

        var parts = shell.Window.GetVisualDescendants().ToList();
        var row = Assert.Single(parts.OfType<FieldRow>(), part => part.Label == "Chain" && part.IsEffectivelyVisible);
        var table = Assert.Single(parts.OfType<BoxedTable>(), part => part.Classes.Contains("cert-facts") && part.IsEffectivelyVisible);
        Assert.Equal(row.Bounds.Width, table.Bounds.Width);
        Assert.Equal(0, table.TranslatePoint(default, row)!.Value.X);
        Assert.Equal(row.Bounds.Height + 10, table.TranslatePoint(default, row)!.Value.Y);
        var facts = table.GetVisualDescendants().OfType<FieldRow>().ToArray();
        Assert.Equal([Strings.Subject, Strings.Issuer, Strings.Expires, Strings.Names], facts.Select(fact => fact.Label));
        Assert.All(facts, fact =>
        {
            Assert.Equal(38, fact.Bounds.Height);
            Assert.Equal(162, Assert.IsAssignableFrom<Control>(fact.Content).TranslatePoint(default, table)!.Value.X);
        });
        var expiry = Assert.Single(table.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "CertificateExpiry");
        Assert.Contains("warn", expiry.Classes);
        Assert.Equal(expiry.FindResource(expiry.ActualThemeVariant, "KpWarn"), expiry.Foreground);

        var detail = entries.Detail!;
        var field = Assert.Single(detail.Fields);
        detail.EditCommand.Press();
        shell.Settle();
        Assert.True(detail.IsEditing);
        Assert.False(field.IsShown);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants().OfType<BoxedTable>(), part => part.Classes.Contains("cert-facts") && part.IsEffectivelyVisible);
        detail.CancelCommand.Press();
        shell.Settle();
        Assert.False(detail.IsEditing);
        Assert.True(field.IsShown);
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<FieldRow>(), part => part.Label == "Chain" && part.IsEffectivelyVisible);
        Assert.Contains(shell.Window.GetVisualDescendants().OfType<BoxedTable>(), part => part.Classes.Contains("cert-facts") && part.IsEffectivelyVisible);
    });
}
