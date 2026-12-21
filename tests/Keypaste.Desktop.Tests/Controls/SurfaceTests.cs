using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views.Items;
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

    [Fact]
    public Task A_machine_name_reads_left_to_right_and_an_outlined_warning_keeps_its_ring() => HeadlessSession.On(() =>
    {
        var tag = new TagChip { Classes = { "mono", "outline" }, Content = "env:billing:prod" };
        Show(new Border { FlowDirection = FlowDirection.RightToLeft, Child = tag }, () =>
        {
            Assert.Equal(FlowDirection.LeftToRight, tag.FlowDirection);
            Assert.Equal("JetBrains Mono", tag.FontFamily.Name);
            Assert.Equal(new CornerRadius(5), tag.CornerRadius);
            Assert.Equal(new Thickness(7, 0), tag.Padding);
            Assert.Equal(20, tag.Bounds.Height);
            Assert.Equal(new Thickness(1), tag.BorderThickness);
            AssertColour("KpRingSurface", tag.BorderBrush);
            AssertColour("KpInk", tag.Foreground);
            tag.Classes.Add("warn");
            AssertColour("KpWarn", tag.BorderBrush);
            AssertColour("KpWarn", tag.Foreground);
            Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(tag.Background).Color.A);
        });
    });

    [Theory]
    [InlineData("1")]
    [InlineData("123")]
    public Task A_count_grows_to_fit_its_digits_and_centres_them_on_the_accent(string digits) => HeadlessSession.On(() =>
    {
        var tag = new TagChip { Classes = { "count" }, Content = digits };
        Show(tag, () =>
        {
            var text = Assert.Single(tag.GetVisualDescendants().OfType<TextBlock>());
            Assert.Equal(digits, text.Text);
            Assert.True(text.IsEffectivelyVisible && text.Bounds.Width > 0);
            Assert.Equal(11, text.FontSize);
            Assert.Equal(FontWeight.SemiBold, text.FontWeight);
            AssertColour("KpAccent", tag.Background);
            AssertColour("KpCountTagInk", text.Foreground);
            Assert.Equal(15, tag.MinWidth);
            Assert.Equal(15, tag.Bounds.Height);
            Assert.Equal(new CornerRadius(8), tag.CornerRadius);
            Assert.Equal(new Thickness(4, 0), tag.Padding);
            Assert.DoesNotContain(text.TextLayout.TextLines, line => line.HasCollapsed);
            Assert.True(tag.Bounds.Width >= text.Bounds.Width + 8);

            // Extra room makes a leading alignment distinguishable from a centred one.
            var width = text.Bounds.Width;
            tag.Width = tag.Bounds.Width + 20;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(tag.Width, tag.Bounds.Width);
            Assert.Equal(width, text.Bounds.Width);
            var centre = text.TranslatePoint(new Rect(text.Bounds.Size).Center, tag)!.Value;
            Assert.InRange(Math.Abs(centre.X - (tag.Bounds.Width / 2)), 0, 0.5);
            Assert.InRange(Math.Abs(centre.Y - (tag.Bounds.Height / 2)), 0, 0.5);
        });
    });

    [Fact]
    public Task A_guessed_secret_keeps_the_warning_that_it_starts_hidden() => HeadlessSession.On(() =>
    {
        FieldType? chosen = null;
        var menu = new FieldTypeMenuView { DataContext = new FieldTypeMenu(FieldType.Secret, true, type => chosen = type) };
        Show(menu, () =>
        {
            var chip = Assert.Single(menu.GetVisualDescendants().OfType<TagChip>(), tag => tag.IsEffectivelyVisible);
            var button = chip.FindAncestorOfType<Button>()!;
            Assert.Equal(Strings.Guessed, chip.Content);
            AssertColour("KpAccentText", chip.Foreground);
            Assert.Contains(Strings.Guessed, AutomationProperties.GetName(button), StringComparison.Ordinal);
            Assert.Contains(Strings.StartsHidden, AutomationProperties.GetName(button), StringComparison.Ordinal);
            Assert.Contains(button.GetVisualDescendants().OfType<KpIcon>(), icon => icon.Icon == "eye-off" && icon.IsEffectivelyVisible);
            button.IsEnabled = false;
            AssertColour("KpDim", chip.Foreground);
            menu.DataContext = new FieldTypeMenu(FieldType.Text, false, type => chosen = type);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(menu.GetVisualDescendants().OfType<TagChip>(), tag => tag.IsEffectivelyVisible);
            Assert.Null(chosen);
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
