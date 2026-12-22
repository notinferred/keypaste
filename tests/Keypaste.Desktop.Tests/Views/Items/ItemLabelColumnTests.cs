using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

/// <summary>
/// The item pane's name column is the design's, fixed at 220 (DESIGN, name-column): every row's value starts 220 after its name,
/// and no row offers an edge to drag it wider.
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemLabelColumnTests
{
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

    private static List<Border> Grips(RenderedShell shell) =>
        [.. shell.Named<ContentControl>("EntryPane").GetVisualDescendants().OfType<Border>().Where(border => border.Name == "LabelGrip" && border.IsEffectivelyVisible)];
}
