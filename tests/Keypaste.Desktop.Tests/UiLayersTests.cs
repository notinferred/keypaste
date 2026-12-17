using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The desktop UI's layers each depend only on the ones below (ARCHITECTURE, Desktop UI): colours are written once, in the token
/// files; a ControlTheme lives in Theme; and a view lays out parts and binds rather than styling them.
/// </summary>
/// <remarks>
/// <c>ui-layers-baseline.txt</c> lists the style blocks and ControlThemes views held when the rule began (the ControlThemes are
/// menu item containers bound to a view's own choices); a view may hold no more than its line allows,
/// and a line that allows more than the view holds must come down, so the list only shrinks as styles move into Theme.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class UiLayersTests
{
    private const string _baseline = "ui-layers-baseline.txt";

    // The raw colours: the design's palette and the brands' own colours.
    private static readonly string[] _paletteFiles = ["Primitives.axaml", "ServiceIcons.axaml"];

    // The semantic tokens and Fluent's keys mapped onto them, which read the palette and write a colour only in a shadow.
    private static readonly string[] _tokenFiles = ["Tokens.axaml", "Fluent.axaml"];

    [GeneratedRegex("#[0-9A-Fa-f]{6,8}\\b")]
    private static partial Regex ColourLiteral();

    [GeneratedRegex("<Style\\s")]
    private static partial Regex StyleBlock();

    [GeneratedRegex("<ControlTheme\\s")]
    private static partial Regex ControlTheme();

    [GeneratedRegex("<Color x:Key=\"([^\"]+)\"")]
    private static partial Regex PaletteKey();

    [Fact]
    public void Colours_are_written_only_in_the_palette()
    {
        var theme = Path.Combine(Desktop(), "Theme");
        var found = Directory.EnumerateFiles(theme, "*.axaml", SearchOption.AllDirectories)
            .Where(file => !_paletteFiles.Contains(Path.GetFileName(file)))
            .SelectMany(file => File.ReadLines(file)
                .Where(line => !(_tokenFiles.Contains(Path.GetFileName(file)) && line.Contains("<BoxShadows ", StringComparison.Ordinal)))
                .SelectMany(line => ColourLiteral().Matches(line).Select(match => $"{Path.GetFileName(file)}: {match.Value}")));
        Assert.Empty(found);
    }

    /// <summary>Above the token files a colour is read by what it is for, so a palette key appears only in them.</summary>
    [Fact]
    public void Only_the_token_files_read_the_palette()
    {
        var desktop = Desktop();
        var keys = PaletteKey().Matches(File.ReadAllText(Path.Combine(desktop, "Theme", "Tokens", "Primitives.axaml"))).Select(match => match.Groups[1].Value).ToList();
        Assert.NotEmpty(keys);
        var palette = new Regex($"\\b({string.Join('|', keys)})\\b");
        var readers = Directory.EnumerateFiles(desktop, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".axaml", StringComparison.Ordinal) || file.EndsWith(".cs", StringComparison.Ordinal))
            .Where(file => !Path.GetRelativePath(desktop, file).Replace('\\', '/').StartsWith("obj/", StringComparison.Ordinal))
            .Where(file => !_paletteFiles.Contains(Path.GetFileName(file)) && !_tokenFiles.Contains(Path.GetFileName(file)))
            .SelectMany(file => palette.Matches(File.ReadAllText(file)).Select(match => $"{Path.GetRelativePath(desktop, file)}: {match.Value}"));
        Assert.Empty(readers);
    }

    [Fact]
    public void ControlThemes_outside_Theme_live_only_in_views_and_only_as_the_baseline_allows()
    {
        var desktop = Desktop();
        var elsewhere = Directory.EnumerateFiles(desktop, "*.axaml", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(desktop, file).Replace('\\', '/'))
            .Where(file => !file.StartsWith("Theme/", StringComparison.Ordinal) && !file.StartsWith("Views/", StringComparison.Ordinal)
                && ControlTheme().IsMatch(File.ReadAllText(Path.Combine(desktop, file))));
        Assert.Empty(elsewhere);
        HoldToBaseline("ControlTheme", ControlTheme());
    }

    /// <summary>A view's styles, which belong in Theme's ControlThemes and classes.</summary>
    [Fact]
    public void Views_declare_no_more_styles_than_the_baseline_allows() => HoldToBaseline("Style", StyleBlock());

    // Each view's count of what the pattern finds may not pass its baseline line, and a line above what the view holds must come down.
    private static void HoldToBaseline(string kind, Regex pattern)
    {
        var views = Path.Combine(Desktop(), "Views");
        var now = Directory.EnumerateFiles(views, "*.axaml", SearchOption.AllDirectories)
            .Select(file => (File: Path.GetRelativePath(views, file).Replace('\\', '/'), Count: pattern.Count(File.ReadAllText(file))))
            .Where(view => view.Count > 0)
            .ToDictionary(view => view.File, view => view.Count);
        var allowed = File.ReadAllLines(Path.Combine(Root(), "tests", "Keypaste.Desktop.Tests", _baseline))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split(' '))
            .Where(parts => parts[1] == kind)
            .ToDictionary(parts => parts[0], parts => int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture));

        var over = now.Where(view => view.Value > allowed.GetValueOrDefault(view.Key)).Select(view => $"{view.Key} {kind}: {view.Value}, allowed {allowed.GetValueOrDefault(view.Key)}");
        var under = allowed.Where(line => now.GetValueOrDefault(line.Key) < line.Value).Select(line => $"{line.Key} {kind} {now.GetValueOrDefault(line.Key)}");

        Assert.True(!over.Any(), $"views that declare a {kind}; move it into Theme:\n" + string.Join('\n', over));
        Assert.True(!under.Any(), $"lower these lines of {_baseline} to what the views hold now:\n" + string.Join('\n', under));
    }

    [Fact]
    public void A_colour_literal_and_a_style_block_are_found() =>
        Assert.Equal((1, 1), (ColourLiteral().Count("""<Setter Value="#4B93FF" />"""), StyleBlock().Count("""<Style Selector="Button">""")));

    private static string Desktop() => Path.Combine(Root(), "src", "Keypaste.Desktop");

    private static string Root()
    {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            var parent = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar));

            if (string.IsNullOrEmpty(parent))
            {
                throw new InvalidOperationException($"Could not locate keypaste.app.slnx above '{AppContext.BaseDirectory}'.");
            }

            directory = parent;
        }

        return directory;
    }
}
