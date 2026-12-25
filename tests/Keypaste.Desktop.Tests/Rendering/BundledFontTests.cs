using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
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
    [InlineData("KpMono", "JetBrains Mono NL", new[] { 400, 500, 600 })]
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

    /// <summary>A password or a command read off the screen shows the characters it holds, so none is joined with its neighbour into another sign.</summary>
    [Theory]
    [InlineData("!=")]
    [InlineData("->")]
    [InlineData("//")]
    [InlineData("===")]
    [InlineData("www")]
    [InlineData("<!--")]
    [InlineData("0x")]
    public Task Machine_readable_text_draws_each_character_as_it_draws_alone(string text) => HeadlessSession.On(() =>
    {
        foreach (var weight in new[] { FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold })
        {
            var face = new Typeface(Mono, FontStyle.Normal, weight);
            var together = Drawn(context => context.DrawText(Layout(text, face), default));
            var apart = Drawn(context =>
            {
                for (var at = 0; at < text.Length; at++)
                {
                    context.DrawText(Layout(text[at].ToString(), face), new Point(at * _advance, 0));
                }
            });

            Assert.Contains(together, value => value is > 0 and < byte.MaxValue);
            Assert.True(together.SequenceEqual(apart), $"{text} at {weight} is drawn joined");
        }

        static FormattedText Layout(string text, Typeface face) =>
            new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, _wholePixelSize, Brushes.White);
    });

    // The mono face is 0.6 em wide, so at this size each character starts on a whole pixel.
    private const double _wholePixelSize = 20;
    private const double _advance = 12;

    private static byte[] Drawn(Action<DrawingContext> draw)
    {
        var window = new Window { Width = 80, Height = 40, Background = Brushes.Black, Content = new Drawing(draw) };
        window.Show();

        try
        {
            using var frame = window.CaptureRenderedFrame()!;
            return FramePixels.Read(frame, pixels =>
            {
                var all = new byte[frame.PixelSize.Height * frame.PixelSize.Width * 4];

                for (var y = 0; y < frame.PixelSize.Height; y++)
                {
                    pixels.CopyRow(y, all, y * frame.PixelSize.Width * 4);
                }

                return all;
            });
        }
        finally
        {
            window.Close();
        }
    }

    private sealed class Drawing(Action<DrawingContext> draw) : Control
    {
        public override void Render(DrawingContext context) => draw(context);
    }

    [Fact]
    public Task Text_in_a_window_is_the_interface_face_unless_it_says_otherwise() => HeadlessSession.On(() =>
    {
        var block = new TextBlock { Text = _sample };
        var window = new Window { Content = block };
        window.Show();

        Assert.Equal(Sans, block.FontFamily);
        window.Close();
    });

    /// <summary>
    /// A key symbol, arrow or mark Gantari lacks draws in the bundled JetBrains Mono before any system font, so every machine
    /// shows the same glyph.
    /// </summary>
    [Fact]
    public Task A_symbol_Gantari_lacks_falls_back_to_the_bundled_mono() => HeadlessSession.On(() =>
    {
        Assert.True(FontManager.Current.TryMatchCharacter('⌘', FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, Sans, CultureInfo.InvariantCulture, out var typeface));
        Assert.Equal(Mono.Name, typeface.FontFamily.Name);
    });

    /// <summary>Every symbol the app's words and controls show has a glyph in a bundled face, so none depends on the system's fonts.</summary>
    [Fact]
    public Task Every_symbol_the_app_shows_has_a_bundled_glyph() => HeadlessSession.On(() =>
    {
        var faces = new[] { Sans, Mono }.Select(family => FontManager.Current.TryGetGlyphTypeface(new Typeface(family), out var face) ? face : throw new InvalidOperationException(family + " does not resolve")).ToArray();

        var missing = SymbolsTheAppShows()
            .Where(symbol => !_drawnBySystem.Contains(symbol) && !faces.Any(face => face.CharacterToGlyphMap.ContainsGlyph(symbol)))
            .Select(symbol => $"U+{symbol:X4} {(char)symbol}");

        Assert.Empty(missing);
    });

    // None: Return, Copy's key, which neither bundled face has, is drawn as the icon library's return.
    private static readonly HashSet<int> _drawnBySystem = [];

    /// <summary>Each symbol, arrow and mark in the desktop app's views, themes and code: what is not a letter, digit or space of ASCII or any script.</summary>
    private static IEnumerable<int> SymbolsTheAppShows()
    {
        var source = Path.Combine(RepoRoot(), "src", "Keypaste.Desktop");

        return Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".axaml", StringComparison.Ordinal) || file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".resx", StringComparison.Ordinal))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(File.ReadAllText)
            .Where(character => character > '~' && !char.IsLetterOrDigit(character) && !char.IsWhiteSpace(character) && !char.IsControl(character) && !char.IsSurrogate(character) && character != '\uFEFF')
            .Select(character => (int)character)
            .Distinct()
            .Order();
    }

    private static string RepoRoot()
    {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar)) ?? throw new InvalidOperationException("Could not locate keypaste.app.slnx above " + AppContext.BaseDirectory);
        }

        return directory;
    }

    private static FontFamily Sans => (FontFamily)Application.Current!.FindResource("KpSans")!;

    private static FontFamily Mono => (FontFamily)Application.Current!.FindResource("KpMono")!;

    private static double Width(string text, Typeface typeface) =>
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 14, Brushes.White).Width;
}
