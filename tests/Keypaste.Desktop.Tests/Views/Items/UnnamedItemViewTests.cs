using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>An unnamed item's site stands in its title's place in the list row and the header, muted, so it doesn't read as a name.</summary>
[Trait("Level", "UI")]
public sealed class UnnamedItemViewTests
{
    [Fact]
    public Task Its_row_and_header_show_its_site_muted() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-unnamed-view-", vault => vault.AddEntry(new VaultEntry { Title = string.Empty, Username = "sam", Url = "https://northwind.dev", GroupPath = "sites" }));
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.IsUnnamed);
        shell.Settle();

        Assert.True(shell.Window.TryFindResource("KpMuted", shell.Window.ActualThemeVariant, out var token));
        var muted = ((ISolidColorBrush)token!).Color;
        var header = shell.Named<TextBlock>("EntryTitle");
        var row = shell.Named<ListBox>("Rows").GetVisualDescendants().OfType<MatchText>().Single(text => text.Classes.Contains("row-title") && text.Whole == "northwind.dev");

        Assert.Equal("northwind.dev", header.Text);
        Assert.Equal(muted, ((ISolidColorBrush)header.Foreground!).Color);
        Assert.Equal(muted, ((ISolidColorBrush)row.Foreground!).Color);
    });
}
