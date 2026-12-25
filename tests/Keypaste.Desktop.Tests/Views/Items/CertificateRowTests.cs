using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
    private static void Seed(Vault vault) => Seed(vault, AppClock.Start.AddDays(20));

    private static void Seed(Vault vault, DateTimeOffset expires)
    {
        var certificate = FieldScreensExport.DemoCertificate("api.acme.dev", expires, "api.acme.dev");
        vault.AddEntry(new VaultEntry { Title = "TLS" });
        Assert.True(vault.SetFields(new EntryName(string.Empty, "TLS"), [new FieldWrite("Chain", certificate, Type: FieldType.Certificate)]));
    }

    /// <summary>In a narrow window the date and the days left stay whole, and when it warns goes under them.</summary>
    [Theory]
    [InlineData(1280, false)]
    [InlineData(860, true)]
    [InlineData(720, false)]
    public Task When_it_expires_is_never_cut(int width, bool under) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-certificate-", Seed);
        shell.Window.Width = width;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "TLS");
        shell.Settle();

        var expiry = Part("CertificateExpiry");
        var warns = Part("CertificateWarns");
        Assert.All(expiry.TextLayout.TextLines.Concat(warns.TextLayout.TextLines), line => Assert.False(line.HasCollapsed));
        Assert.True(expiry.Bounds.Width + 0.5 >= expiry.TextLayout.WidthIncludingTrailingWhitespace);
        Assert.Equal(under, warns.TranslatePoint(default, shell.Window)!.Value.Y >= expiry.TranslatePoint(new Point(0, expiry.Bounds.Height), shell.Window)!.Value.Y);

        TextBlock Part(string name) =>
            Assert.Single(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == name && text.IsEffectivelyVisible);
    });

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

    /// <summary>With no warning beside it, the date starts where the other facts do; a certificate that names no site has no row for names.</summary>
    [Fact]
    public Task The_facts_line_up_and_leave_out_what_the_certificate_does_not_say() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-certificate-plain-", vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "TLS" });
            Assert.True(vault.SetFields(new EntryName(string.Empty, "TLS"), [new FieldWrite("Chain", FieldScreensExport.DemoCertificate("api.acme.dev", AppClock.Start.AddDays(80)), Type: FieldType.Certificate)]));
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "TLS");
        shell.Settle();

        var table = Assert.Single(shell.Window.GetVisualDescendants().OfType<BoxedTable>(), part => part.Classes.Contains("cert-facts") && part.IsEffectivelyVisible);
        var facts = table.GetVisualDescendants().OfType<FieldRow>().Where(fact => fact.IsEffectivelyVisible).ToArray();
        Assert.Equal([Strings.Subject, Strings.Issuer, Strings.Expires], facts.Select(fact => fact.Label));
        var expiry = shell.Named<TextBlock>("CertificateExpiry");
        Assert.DoesNotContain("warn", expiry.Classes);
        Assert.Equal(162, expiry.TranslatePoint(default, table)!.Value.X);
    });

    [Fact]
    public Task An_item_that_is_only_a_certificate_reads_as_one_and_its_row_says_when_it_expires_soon() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-certificate-item-", vault =>
        {
            Seed(vault);
            vault.AddEntry(new VaultEntry { Title = "Renewed", Kind = ItemKind.SecureNote });
            vault.AddEntry(new VaultEntry { Title = "Signing" });
            Assert.True(vault.SetFields(new EntryName(string.Empty, "Signing"), [new FieldWrite("Certificate", CodeSigningCertificate(), Type: FieldType.Certificate)]));
            Assert.True(vault.SetFields(new EntryName(string.Empty, "Renewed"), [new FieldWrite("Certificate", FieldScreensExport.DemoCertificate("acme.dev", AppClock.Start.AddDays(80), "acme.dev"), Type: FieldType.Certificate)]));
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        var row = entries.Rows.Single(each => each.Title == "TLS");
        Assert.Equal(("TLS certificate", "shield-check", "20 days"), (row.KindLabel, row.Icon, row.ExpiryText));
        Assert.Contains("expires in 20 days", row.ToString(), StringComparison.Ordinal);
        entries.Selected = row;
        shell.Settle();

        var expiry = Assert.Single(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "RowExpiry" && text.IsEffectivelyVisible);
        Assert.Equal("20 days", expiry.Text);
        Assert.Equal(expiry.FindResource(expiry.ActualThemeVariant, "KpWarn"), expiry.Foreground);
        var tile = shell.Named<IconTile>("ItemTile");
        Assert.Contains("warn", tile.Classes);
        Assert.Equal("shield-check", tile.Icon);
        Assert.StartsWith("TLS certificate", shell.Named<TextBlock>("ItemSubtitle").Text, StringComparison.Ordinal);

        // One that lasts longer than the warning says nothing in its row; a note with nothing written in it offers Add a note, not an empty body.
        entries.Selected = entries.Rows.Single(each => each.Title == "Renewed");
        shell.Settle();
        Assert.Equal("TLS certificate", entries.Detail!.KindLabel);
        Assert.False(entries.Selected!.ExpiresSoon);
        Assert.DoesNotContain("warn", shell.Named<IconTile>("ItemTile").Classes);
        Assert.False(entries.Detail.ShowsNotesRow);
        Assert.True(shell.Named<Button>("AddItemNote").IsEffectivelyVisible);

        // One for signing code is a certificate, not a TLS one.
        entries.Selected = entries.Rows.Single(each => each.Title == "Signing");
        shell.Settle();
        Assert.Equal(("Certificate", "Certificate"), (entries.Selected!.KindLabel, entries.Detail!.KindLabel));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_row_and_the_open_item_count_the_same_days_as_time_passes(bool listReadAgain) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-certificate-days-", vault =>
        {
            // A minute past a whole day, so the count changes before the vault locks for want of use.
            Seed(vault, AppClock.Start.AddDays(20).AddMinutes(1));
            vault.AddEntry(new VaultEntry { Title = "Other" });
        });
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == "TLS");
        shell.Settle();
        Assert.Equal("20 days", ShownText("RowExpiry"));
        shell.SessionClock.Advance(TimeSpan.FromMinutes(2));

        if (listReadAgain)
        {
            entries.Reload();
        }
        else
        {
            entries.Selected = entries.Rows.Single(row => row.Title == "Other");
            shell.Settle();
            entries.Selected = entries.Rows.Single(row => row.Title == "TLS");
        }

        shell.Settle();
        Assert.Equal("19 days", ShownText("RowExpiry"));
        Assert.EndsWith("in 19 days", ShownText("CertificateExpiry"), StringComparison.Ordinal);

        string ShownText(string name) =>
            Assert.Single(shell.Window.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == name && text.IsEffectivelyVisible).Text!;
    });

    [Fact]
    public Task Sorting_by_kind_reads_in_the_order_of_the_labels_shown() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-certificate-sort-", Seed);
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Table.Choose(TableStates.Kind);

        Assert.Contains("TLS certificate", entries.Rows.Select(row => row.KindLabel));
        Assert.Equal(entries.Rows.Select(row => row.KindLabel).Order(Comparer<string>.Create(TableSorting.CompareText)), entries.Rows.Select(row => row.KindLabel));
    });

    private static string CodeSigningCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Acme", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], critical: false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return certificate.ExportCertificatePem();
    }
}
