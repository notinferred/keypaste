using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The app draws in its bundled faces, Gantari for words and JetBrains Mono for what a machine reads, each weight the design uses from
/// a file of its own, so no system font or font server decides how keypaste looks.
/// </summary>
[Trait("Level", "UI")]
public sealed class BundledFontTests
{
    private const string _sample = "keypaste Secrets DATABASE_URL";
    private const string _bundled = "avares://keypaste-app/Assets/Fonts";

    [Fact]
    public Task Both_faces_are_the_bundled_files() => HeadlessSession.On(() =>
    {
        Assert.StartsWith(_bundled, Sans.ToString(), StringComparison.Ordinal);
        Assert.StartsWith(_bundled, Mono.ToString(), StringComparison.Ordinal);
    });

    /// <summary>
    /// On macOS hinted text goes through Core Graphics' font smoothing, which thickens every stroke, and subpixel text keeps it even
    /// unhinted; the design is drawn with smoothing off, so each window draws its text grayscale and unhinted there.
    /// </summary>
    [Fact]
    public Task A_window_draws_text_as_the_design_does_on_macOS() => HeadlessSession.On(() =>
    {
        var window = new Window { Width = 100, Height = 100 };
        window.Show();

        try
        {
            var expected = OperatingSystem.IsMacOS() ? (TextRenderingMode.Antialias, TextHintingMode.None) : (TextRenderingMode.Unspecified, TextHintingMode.Unspecified);
            Assert.Equal(expected, (TextOptions.GetTextRenderingMode(window), TextOptions.GetTextHintingMode(window)));
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData("KpSans", "Gantari", new[] { 400, 500, 600 })]
    [InlineData("KpMono", "JetBrains Mono", new[] { 400, 500, 600 })]
    public Task Each_design_weight_draws_from_its_own_file(string face, string family, int[] weights) => HeadlessSession.On(() =>
    {
        var fonts = (FontFamily)Application.Current!.FindResource(face)!;

        foreach (var weight in weights)
        {
            Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(fonts, FontStyle.Normal, (FontWeight)weight), out var glyphs), $"{family} {weight} does not resolve");
            // A static file's own family name carries its weight, "Gantari Medium"; the collection files it under the typographic family.
            Assert.StartsWith(family, glyphs.FamilyName, StringComparison.Ordinal);
            Assert.Equal((FontWeight)weight, glyphs.Weight);
            Assert.Equal(FontSimulations.None, glyphs.FontSimulations);
        }
    });

    [Fact]
    public Task Each_heavier_weight_draws_wider() => HeadlessSession.On(() =>
    {
        var widths = new[] { FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold }.Select(weight => Width(_sample, new Typeface(Sans, FontStyle.Normal, weight))).ToArray();

        Assert.True(widths[0] < widths[1] && widths[1] < widths[2], $"widths {string.Join(", ", widths)}");
    });

    [Fact]
    public Task Machine_readable_text_is_monospaced_and_words_are_not() => HeadlessSession.On(() =>
    {
        Assert.Equal(Width("iiii", new Typeface(Mono)), Width("WWWW", new Typeface(Mono)), 1);
        Assert.True(Width("iiii", new Typeface(Sans)) < Width("WWWW", new Typeface(Sans)) / 2);
    });

    [Fact]
    public Task Text_in_a_window_is_the_interface_face_unless_it_says_otherwise() => HeadlessSession.On(() =>
    {
        var block = new TextBlock { Text = _sample };
        var window = new Window { Content = block };
        window.Show();

        Assert.Equal(Sans, block.FontFamily);
        window.Close();
    });

    private static FontFamily Sans => (FontFamily)Application.Current!.FindResource("KpSans")!;

    private static FontFamily Mono => (FontFamily)Application.Current!.FindResource("KpMono")!;

    private static double Width(string text, Typeface typeface) =>
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 14, Brushes.White).Width;
}
