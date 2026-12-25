using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Core.Projects;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Projects;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Projects;

/// <summary>A review's names are whole, so two that differ only at their end are told apart: the column widens for the longest, and one longer still wraps.</summary>
[Collection(nameof(ScreenDrawing))]
[Trait("Level", "UI")]
public sealed class ReviewNamesTests
{
    private const double _drawnWidth = 200;

    private const string _widestType = "LOGIN_CODE";

    [Theory]
    [InlineData(1280, 800, "paste")]
    [InlineData(720, 520, "paste")]
    [InlineData(1280, 800, "file")]
    [InlineData(720, 520, "file")]
    public Task Long_names_show_whole_and_what_follows_them_stays_in_one_column(int width, int height, string review) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-review-names-");
        var rows = await Reviewed(shell, review, width, height,
            "A",
            _widestType,
            "NEXT_PUBLIC_STRIPE_CHECKOUT_PUBLISHABLE_KEY",
            "NEXT_PUBLIC_STRIPE_CHECKOUT_PUBLISHABLE_URL",
            "NEXT_PUBLIC_STRIPE_CHECKOUT_SUCCESS_REDIRECT_URL_FOR_RETURNING_CUSTOMERS_IN_PRODUCTION_EU",
            "NEXT_PUBLIC_STRIPE_CHECKOUT_SUCCESS_REDIRECT_URL_FOR_RETURNING_CUSTOMERS_IN_PRODUCTION_US");

        foreach (var name in Texts(rows, "review-name"))
        {
            Assert.All(name.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, $"{name.Text} is cut"));
            Assert.True(name.TextLayout.WidthIncludingTrailingWhitespace <= name.Bounds.Width + 0.5, $"{name.Text} needs {name.TextLayout.Width} and has {name.Bounds.Width}");
            Assert.True(name.TextLayout.Height <= name.Bounds.Height + 0.5, $"{name.Text} is {name.TextLayout.Height} high in {name.Bounds.Height}");
        }

        var widest = Texts(rows, "review-name").Max(name => name.Bounds.Width);
        Assert.True(widest > _drawnWidth + 50, $"names take {widest} and leave the rest of the line empty");

        var statuses = Texts(rows, "review-status").Select(status => In(rows, status)).ToList();
        Assert.Equal(6, statuses.Count);
        Assert.All(statuses, status => Assert.Equal(statuses[0].Left, status.Left, 0.5));
        Assert.True(statuses[0].Width >= 88, $"what saving does has {statuses[0].Width} left");
        Assert.All(rows.GetVisualDescendants().OfType<Button>().Where(chip => chip.Classes.Contains("type-chip") && chip.IsEffectivelyVisible),
            chip => Assert.True(In(rows, chip).Right <= rows.Bounds.Width + 0.5, $"a type ends at {In(rows, chip).Right} in {rows.Bounds.Width}"));
    });

    [Theory]
    [InlineData(1280, 800, "paste")]
    [InlineData(720, 520, "file")]
    public Task Names_that_fit_keep_the_drawn_column(int width, int height, string review) => HeadlessSession.On(async () =>
    {
        using var shell = new RenderedShell("keypaste-review-names-");
        var rows = await Reviewed(shell, review, width, height, "A", "STRIPE_WEBHOOK_SECRET");

        var name = In(rows, Texts(rows, "review-name")[0]);
        Assert.All(Texts(rows, "review-status"), status => Assert.Equal(name.Left + _drawnWidth + 8, In(rows, status).Left, 0.5));
    });

    private static async Task<ItemsControl> Reviewed(RenderedShell shell, string review, int width, int height, params string[] names)
    {
        var project = shell.OpenProject();
        shell.Window.Width = width;
        shell.Window.Height = height;
        var text = string.Join('\n', names.Select(name => name == _widestType ? $"{name}=otpauth://totp/demo?secret=GEZDGNBVGY3TQOJQ" : $"{name}=sample-{name.Length}"));

        if (review == "paste")
        {
            shell.Clipboard.Plant(text);
            await project.Paste.PasteCommand.ExecuteAsync(null);
        }
        else
        {
            var source = Path.Combine(shell.Home, FolderEnvScan.DotEnvName);
            await File.WriteAllTextAsync(source, text, TestContext.Current.CancellationToken);
            project.Folder.ReviewFile(source);
        }

        shell.Settle();
        shell.Settle();
        var rows = shell.Named<ItemsControl>(review == "paste" ? "PasteRows" : "MoveRows");
        Assert.True(rows.FindAncestorOfType<SheetBox>()!.IsEffectivelyVisible);
        return rows;
    }

    private static List<TextBlock> Texts(ItemsControl rows, string kind) =>
        [.. rows.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains(kind) && text.DataContext is EnvPastePreviewRow)];

    private static Rect In(ItemsControl rows, Control control) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(rows)!.Value);
}
