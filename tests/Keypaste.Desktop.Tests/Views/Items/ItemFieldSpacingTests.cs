using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Items;

[Trait("Level", "UI")]
public sealed class ItemFieldSpacingTests
{
    private static RenderedShell Open(string body = "Sample lines")
    {
        var shell = new RenderedShell("keypaste-field-spacing-", vault => vault.CreateEntry(
            new VaultEntry { Title = "Sample", Username = "user", Kind = ItemKind.Login },
            [new FieldWrite("Region", "West", Protect: false, Type: FieldType.Text),
             new FieldWrite("Runbook", body, Type: FieldType.Note)], []));
        shell.Window.Width = 1280;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows.Single(item => item.Title == "Sample");
        shell.Settle();
        return shell;
    }

    [Theory]
    [InlineData("Username")]
    [InlineData("Region")]
    [InlineData("Runbook")]
    public Task Hover_fills_twelve_past_each_edge_without_moving_the_field(string label) => HeadlessSession.On(() =>
    {
        using var shell = Open();
        var row = label == "Username" ? shell.Named<FieldRow>("UsernameRow") : ItemEditTests.FieldRowOf(shell, label);
        var columns = row.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "Columns");
        var fields = shell.Named<Border>("ItemFields");
        var start = columns.TranslatePoint(default, shell.Window)!.Value;
        Assert.Equal(fields.TranslatePoint(default, shell.Window)!.Value.X, start.X);
        Assert.Equal(fields.Bounds.Width, columns.Bounds.Width);
        Assert.Equal(38, row.Bounds.Height);
        var left = (int)(start.X * shell.Window.RenderScaling);
        var right = (int)((start.X + columns.Bounds.Width) * shell.Window.RenderScaling);
        var y = (int)((start.Y + 2) * shell.Window.RenderScaling);
        var rest = Scan();
        shell.Hover(row);
        shell.Settle();
        var hover = Scan();
        Assert.Equal(start, columns.TranslatePoint(default, shell.Window)!.Value);
        Assert.Equal(fields.Bounds.Width, columns.Bounds.Width);
        Assert.Equal(38, row.Bounds.Height);
        var reach = (int)(12 * shell.Window.RenderScaling);
        var rule = row.GetVisualDescendants().OfType<Border>().First(part => part.Name == "Rule");
        if (rule.IsVisible)
        {
            Assert.Equal(start.X, rule.TranslatePoint(default, shell.Window)!.Value.X);
            Assert.Equal(columns.Bounds.Width, rule.Bounds.Width);
        }

        foreach (var x in new[] { left - reach, left - 1, right, right + reach - 1 })
        {
            Assert.True(hover[4 * x + 2] > rest[4 * x + 2], $"Hover missed {label} at x={x} beside the {left}–{right} field.");
        }

        Assert.Equal(rest[4 * (left - reach - 1) + 2], hover[4 * (left - reach - 1) + 2]);
        Assert.Equal(rest[4 * (right + reach) + 2], hover[4 * (right + reach) + 2]);

        byte[] Scan()
        {
            using var frame = shell.Window.CaptureRenderedFrame()!;
            return FramePixels.Read(frame, pixels => pixels.Row(y).ToArray());
        }
    });

    [Fact]
    public Task A_masked_note_centres_its_label_on_the_single_line_of_dots() => HeadlessSession.On(() =>
    {
        using var shell = Open();
        var row = ItemEditTests.FieldRowOf(shell, "Runbook");
        var label = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "Label");
        var mask = row.GetVisualDescendants().OfType<RevealedValue>().Single();
        Assert.Equal(Centre(mask), Centre(label), 1.0);

        double Centre(Control part) => part.TranslatePoint(new Point(0, part.Bounds.Height / 2), row)!.Value.Y;
    });

    [Fact]
    public Task The_open_notes_protected_lines_start_under_its_title_in_body_type() => HeadlessSession.On(() =>
    {
        using var shell = Open();
        var row = ItemEditTests.FieldRowOf(shell, "Runbook");
        shell.Hover(row);
        shell.Tap(row.GetVisualDescendants().OfType<CopyableValue>().Single().OpenButton);
        shell.Settle();
        var sheet = shell.Named<SheetBox>("OpenedNote");
        var title = sheet.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("dialog-title"));
        var lines = shell.Named<RevealedValue>("OpenedNoteText");
        Assert.True(lines.IsRevealed);
        Assert.Equal(title.TranslatePoint(default, sheet)!.Value.X, lines.TranslatePoint(default, sheet)!.Value.X);
        Assert.Equal(lines.FindResource("KpSans"), lines.FontFamily);
        Assert.Equal(lines.FindResource("KpFontSizeBody"), lines.RenderedFontSize);
        Assert.Equal(lines.FindResource(lines.ActualThemeVariant, "KpText2"), lines.Foreground);

        lines.EndReveal();
        Assert.False(lines.IsRevealed);
        Assert.Equal(lines.FontSize, lines.RenderedFontSize);
        Assert.Equal(14, lines.RenderedFontSize);
    });

    [Theory]
    [InlineData(1280, 100)]
    [InlineData(1440, 200)]
    public Task An_unbroken_middle_line_wraps_inside_the_open_notes_scroll_area(int width, int zoom) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);
        try
        {
            const string marker = "test-only-first-line";
            var body = marker + "\n" + new string('X', 2800) + "\nlast line";
            using var shell = Open(body);
            shell.Window.Width = width;
            shell.Settle();
            var row = ItemEditTests.FieldRowOf(shell, "Runbook");
            var cell = row.GetVisualDescendants().OfType<CopyableValue>().Single();
            var mask = Assert.IsType<RevealedValue>(cell.Content);
            Assert.Null(mask.Source);
            Assert.Equal(14, mask.RenderedFontSize);
            Assert.True(cell.OpenButton.Focus(NavigationMethod.Tab));
            WindowInput.Enter(shell.Window);
            shell.Settle();

            var sheet = shell.Named<SheetBox>("OpenedNote");
            var lines = shell.Named<RevealedValue>("OpenedNoteText");
            var scroll = lines.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(shell.Named<Button>("CloseOpenedNote").IsFocused);
            Assert.True(lines.IsRevealed && lines.Rendered == body);
            Assert.True(lines.ClipToBounds && lines.WrapsShownValue && !lines.IsCut);
            Assert.True(scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height,
                $"Viewport {scroll.Viewport}, extent {scroll.Extent}, lines {lines.Bounds}");
            Assert.InRange(scroll.Extent.Width, 1, scroll.Viewport.Width + 1);
            using var wrapped = new TextLayout(body, new Typeface(lines.FontFamily), lines.RenderedFontSize, lines.Foreground,
                TextAlignment.Left, TextWrapping.Wrap, maxWidth: lines.Bounds.Width);
            Assert.Equal(wrapped.Height, scroll.Extent.Height, 1.0);
            var start = lines.TranslatePoint(default, sheet)!.Value.X;
            Assert.True(start > 0);
            Assert.Equal(start, sheet.Bounds.Width - lines.Bounds.Width - start, 2.0);
            scroll.ScrollToEnd();
            shell.Settle();
            Assert.Equal(scroll.Extent.Height, scroll.Offset.Y + scroll.Viewport.Height, 1.0);
            Assert.False(mask.IsRevealed);
            AutomationSurface.AssertNothingExposes(sheet, marker);

            WindowInput.Escape(shell.Window);
            shell.Settle();
            Assert.Null(RevealedValue.Shown);
            Assert.True(cell.OpenButton.IsFocused);
            Assert.Equal(0, shell.Clipboard.SetCount);
        }
        finally
        {
            InterfaceZoom.ActualSize();
        }
    });
}
