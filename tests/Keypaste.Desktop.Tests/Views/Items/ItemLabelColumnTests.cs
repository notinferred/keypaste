using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// The item pane's name column is the design's 220 (DESIGN, name-column): every row's value starts 220 after its name, and no row offers an edge to
/// drag it wider. On a narrower page it gives its width to the values, so an ordinary one keeps its line beside its row's buttons.
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemLabelColumnTests
{
    private const string _email = "samantha@northwind-ltd.de";
    private const string _site = "https://northwind.dev";
    private static readonly EntryName _item = new(string.Empty, "northwind.dev");

    private static void Seed(Vault vault)
    {
        vault.AddEntry(new VaultEntry { Title = _item.Title, Username = _email, Password = RenderedShell.Current, Url = _site });
        Assert.True(vault.SetTotp(_item, "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));
    }

    private static void Open(RenderedShell shell)
    {
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(row => row.Title == _item.Title);
        shell.Settle();
    }

    private static FieldRow Row(RenderedShell shell, string label) =>
        Assert.Single(shell.Window.GetVisualDescendants().OfType<FieldRow>(), row => row.IsEffectivelyVisible && row.Label == label);

    private static double Names(FieldRow row) => row.GetVisualDescendants().OfType<Grid>().First(grid => grid.Name == "Columns").ColumnDefinitions[0].ActualWidth;

    private static int Lines(RenderedShell shell, string value) =>
        Assert.Single(shell.Window.GetVisualDescendants().OfType<SelectableValueText>(), text => text.IsEffectivelyVisible && text.Text == value).TextLayout.TextLines.Count;

    private static void AssertWhole(FieldRow row)
    {
        var line = Assert.Single(row.LabelElement!.TextLayout.TextLines);
        Assert.False(line.HasCollapsed, $"{row.Label} is cut in a column of {Names(row)}");
    }

    [Fact]
    public Task Every_rows_value_starts_220_after_its_name_and_no_edge_resizes_it() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-label-column-");
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        foreach (var title in new[] { "github" })
        {
            entries.Selected = entries.Rows.First(row => row.Title == title);
            RenderedShell.Drain();
            shell.Frame();

            Assert.Empty(Grips(shell));
            var username = shell.Named<FieldRow>("UsernameRow");
            var value = shell.Named<Control>("UsernameText");
            Assert.Equal(220, value.TranslatePoint(default, shell.Window)!.Value.X - username.TranslatePoint(default, shell.Window)!.Value.X, 0.5);
        }
    });

    /// <summary>At each text size, in a window of 860 and in the smallest one, both measured at that size.</summary>
    [Theory]
    [InlineData(100, 860)]
    [InlineData(100, 720)]
    [InlineData(200, 860)]
    [InlineData(200, 720)]
    public Task An_ordinary_value_and_the_fixed_names_stand_on_one_line_each(int zoom, int width) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-names-", Seed);
        InterfaceZoom.Set(zoom);

        try
        {
            shell.Window.Width = width * zoom / 100;
            shell.Window.Height = WindowChrome.MinimumHeight * zoom / 100;
            Open(shell);

            Assert.Equal(1, Lines(shell, _email));
            Assert.Equal(1, Lines(shell, _site));
            AssertWhole(Row(shell, "One-time code"));
            AssertWhole(Row(shell, "Security’s checks"));
        }
        finally
        {
            InterfaceZoom.Set(WindowLayout.ActualSizePercent);
        }
    });

    /// <summary>The names keep their usual width until the value needs it, then lose no more than the page does, and Details' stay beside them.</summary>
    [Fact]
    public Task The_names_narrow_evenly_with_the_window() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-names-drag-", Seed);
        shell.Window.Width = 1280;
        Open(shell);
        var page = shell.Named<ItemColumn>("ItemColumn");
        var usual = Token.Of<double>("KpNameColumnWidth");
        var floor = Token.Of<double>("KpNameColumnFloor");
        var username = Row(shell, "Username");
        var location = Row(shell, "Security’s checks");
        var apart = Names(location) - Names(username);
        Assert.Equal(usual, Names(location));
        var (names, wide) = (usual, page.Bounds.Width);
        var narrowed = false;

        for (var width = 1279; width >= WindowChrome.MinimumWidth; width--)
        {
            shell.Window.Width = width;
            shell.Settle();
            var (now, room) = (Names(location), page.Bounds.Width);
            Assert.InRange(now, floor, usual);
            Assert.Equal(apart, now - Names(username), 3);
            Assert.True(Math.Abs(now - names) <= Math.Abs(room - wide) + 0.01, $"at {width} the names went from {names} to {now} while the page went from {wide} to {room}");
            Assert.True(now == usual || Math.Abs(now - floor) < 0.01 || Lines(shell, _email) == 1, $"at {width} the email broke with the names at {now}");
            narrowed |= now < usual;
            (names, wide) = (now, room);
        }

        Assert.True(narrowed, "no window made the names give way");
    });

    private static List<Border> Grips(RenderedShell shell) =>
        [.. shell.Named<ContentControl>("EntryPane").GetVisualDescendants().OfType<Border>().Where(border => border.Name == "LabelGrip" && border.IsEffectivelyVisible)];
}
