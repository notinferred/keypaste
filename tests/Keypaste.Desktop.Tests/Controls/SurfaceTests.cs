using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

[Trait("Level", "UI")]
public sealed class SurfaceTests
{
    [Theory]
    [InlineData("", "KpSel", "KpAccent")]
    [InlineData("plain", "KpFillControl", "KpMuted")]
    [InlineData("agent", "KpAgentTintStrong", "KpAgent")]
    [InlineData("warn", "KpWarnTint", "KpWarn")]
    public Task A_header_tile_colours_its_own_icon(string variant, string fill, string foreground) => HeadlessSession.On(() =>
    {
        var tile = new IconTile { Icon = "lock" };
        if (variant.Length > 0)
        {
            tile.Classes.Add(variant);
        }

        Show(tile, () =>
        {
            var glyph = tile.GetVisualDescendants().OfType<KpIcon>().Single();
            Assert.Equal(new Size(36, 36), tile.Bounds.Size);
            Assert.Equal(new Size(18, 18), glyph.Bounds.Size);
            Assert.Equal(new CornerRadius(10), tile.CornerRadius);
            Assert.Equal("lock", glyph.Icon);
            AssertColour(fill, tile.Background);
            AssertColour(foreground, glyph.Foreground);
        });
    });

    [Fact]
    public Task A_note_keeps_its_words_and_size_as_its_tone_changes() => HeadlessSession.On(() =>
    {
        var text = new TextBlock { Text = "Update all devices first" };
        var note = new Note { Content = text };
        Show(note, () =>
        {
            var bounds = text.Bounds;
            Assert.True(bounds.Width > 0);
            Assert.Equal(new Thickness(12, 10), note.Padding);
            Assert.Equal(new CornerRadius(10), note.CornerRadius);
            AssertColour("KpFillHover", note.Background);
            AssertColour("KpText2", text.Foreground);
            Assert.Null(note.BorderBrush);
            foreach (var (tone, fill, line) in new[]
            {
                ("warn", "KpWarnTint", "KpWarnLine"),
                ("agent", "KpAgentTint", "KpAgentLine"),
                ("danger", "KpDangerTint", null),
            })
            {
                note.Classes.Add(tone);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(bounds, text.Bounds);
                AssertColour(fill, note.Background);
                if (line is null)
                {
                    Assert.Null(note.BorderBrush);
                }
                else
                {
                    AssertColour(line, note.BorderBrush);
                }

                note.Classes.Remove(tone);
            }

            AssertColour("KpFillHover", note.Background);
        });
    });

    [Fact]
    public Task A_destructive_confirmation_keeps_the_form_insets_and_adds_a_danger_ring() => HeadlessSession.On(() =>
    {
        var card = new Card { Content = new Button { Content = "Cancel" } };
        Show(card, () =>
        {
            Assert.Equal(new Thickness(16), card.Padding);
            Assert.Equal(new Thickness(1), card.BorderThickness);
            Assert.Equal(new CornerRadius(12), card.CornerRadius);
            AssertColour("KpBgPanel", card.Background);
            AssertColour("KpLine", card.BorderBrush);
            card.Classes.Add("danger");
            AssertColour("KpDangerTint", card.Background);
            AssertColour("KpDanger", card.BorderBrush);
        });
    });

    private static void AssertColour(string key, IBrush? actual)
    {
        var app = Application.Current!;
        Assert.True(app.TryGetResource(key, app.ActualThemeVariant, out var resource));
        Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(resource).Color, Assert.IsAssignableFrom<ISolidColorBrush>(actual).Color);
    }

    private static void Show(Control part, Action check)
    {
        var window = new Window { Width = 320, Height = 100, Content = part };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            check();
        }
        finally
        {
            window.Close();
        }
    }
}
