using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// The desktop UI's layers each depend only on the ones below (ARCHITECTURE, Desktop UI): colours are written once, in the token
/// files; a ControlTheme lives in Theme and names no view; a view lays out parts and binds rather than styling them; and a view model
/// holds no visual type.
/// </summary>
[Trait("Level", "Rules")]
public sealed partial class UiLayersTests
{
    // The raw colours: the design's palette.
    private const string _paletteFile = "Primitives.axaml";

    // The semantic tokens and Fluent's keys mapped onto them, which read the palette and write a colour only in a shadow.
    private static readonly string[] _tokenFiles = ["Tokens.axaml", "Fluent.axaml"];

    [GeneratedRegex("#[0-9A-Fa-f]{6,8}\\b")]
    private static partial Regex ColourLiteral();

    [GeneratedRegex("<Style\\s|\\bnew Style\\b")]
    private static partial Regex StyleBlock();

    [GeneratedRegex("<ControlTheme\\s|\\bnew ControlTheme\\b")]
    private static partial Regex ControlTheme();

    [GeneratedRegex("<Color x:Key=\"([^\"]+)\"")]
    private static partial Regex PaletteKey();

    // A name from Avalonia, or from one of the app's own visual layers, written whole or from inside Keypaste or Keypaste.Desktop.
    [GeneratedRegex(@"\bAvalonia\b|(?<![\w.])(?:Views|Controls|Theme)\.[A-Z]|\bDesktop\.(?:Views|Controls|Theme)\b")]
    private static partial Regex VisualName();

    [GeneratedRegex(@"(?<![\w.])(?:Views|ViewModels)\.[A-Z]|\bDesktop\.(?:Views|ViewModels)\b")]
    private static partial Regex ScreenName();

    [Fact]
    public void Colours_are_written_only_in_the_palette()
    {
        var theme = Path.Combine(Desktop(), "Theme");
        var found = Directory.EnumerateFiles(theme, "*.axaml", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file) != _paletteFile)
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
            .Where(file => Path.GetFileName(file) != _paletteFile && !_tokenFiles.Contains(Path.GetFileName(file)))
            .SelectMany(file => palette.Matches(File.ReadAllText(file)).Select(match => $"{Path.GetRelativePath(desktop, file)}: {match.Value}"));
        Assert.Empty(readers);
    }

    /// <summary>A style or a ControlTheme, in markup or in C#, belongs in Theme, where every screen that shows the part finds it.</summary>
    [Fact]
    public void Styles_and_ControlThemes_are_written_only_in_Theme()
    {
        var desktop = Desktop();
        var found = Directory.EnumerateFiles(desktop, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".axaml", StringComparison.Ordinal) || file.EndsWith(".cs", StringComparison.Ordinal))
            .Select(file => (File: Path.GetRelativePath(desktop, file).Replace('\\', '/'), Text: File.ReadAllText(file)))
            .Where(file => !file.File.StartsWith("Theme/", StringComparison.Ordinal) && !file.File.StartsWith("obj/", StringComparison.Ordinal))
            .Where(file => StyleBlock().IsMatch(file.Text) || ControlTheme().IsMatch(file.Text))
            .Select(file => file.File);
        Assert.Empty(found);
    }

    /// <summary>A view model says what is so and what can be done, never what draws it; a comment may name the control that reads it.</summary>
    [Fact]
    public void View_models_and_what_they_present_name_no_visual_type() => Assert.Empty(
        from folder in new[] { "ViewModels", "Presentation" }
        from file in Directory.EnumerateFiles(Path.Combine(Desktop(), folder), "*.*", SearchOption.AllDirectories)
        from line in File.ReadLines(file)
        where NamesVisual(line)
        select $"{Path.GetRelativePath(Desktop(), file)}: {line.Trim()}");

    /// <summary>A theme knows parts and classes, never the view that shows them, so any screen can use what it styles.</summary>
    [Fact]
    public void Theme_names_no_view_and_no_view_model() => Assert.Empty(
        from file in Directory.EnumerateFiles(Path.Combine(Desktop(), "Theme"), "*.*", SearchOption.AllDirectories)
        from line in File.ReadLines(file)
        where ScreenName().IsMatch(line)
        select $"{Path.GetRelativePath(Desktop(), file)}: {line.Trim()}");

    [Theory]
    [InlineData("using Avalonia;", true)]
    [InlineData("using Avalonia.Controls;", true)]
    [InlineData("    internal global::Avalonia.Media.IBrush? Ink { get; }", true)]
    [InlineData("using Keypaste.Desktop.Views.Shell;", true)]
    [InlineData("        var width = Views.Shell.WindowChrome.ListWidth;", true)]
    [InlineData("    private Controls.MaskedInput? _box;", true)]
    [InlineData("    private Desktop.Controls.MaskedInput? _box;", true)]
    [InlineData("using static Keypaste.Desktop.Theme.Tokens.Token;", true)]
    [InlineData("    /// styled property on <see cref=\"Controls.MaskedInput\"/>", false)]
    [InlineData("        info.Views - views", false)]
    public void A_visual_name_in_a_view_model_is_found(string line, bool found) => Assert.Equal(found, NamesVisual(line));

    [Theory]
    [InlineData("        xmlns:shell=\"using:Keypaste.Desktop.Views.Shell\"", true)]
    [InlineData("        xmlns:vm=\"clr-namespace:Keypaste.Desktop.ViewModels.Items;assembly=keypaste-app\"", true)]
    [InlineData("using Keypaste.Desktop.Views.Cards;", true)]
    [InlineData("    private static double Bar => Views.Shell.WindowChrome.TitleBarHeight;", true)]
    [InlineData("    private static double Bar => Desktop.Views.Shell.WindowChrome.TitleBarHeight;", true)]
    [InlineData("    New item in place (Views/Items/NewItemSheet): the item pane's own parts", false)]
    public void A_view_or_view_model_named_in_the_theme_is_found(string line, bool found) => Assert.Equal(found, ScreenName().IsMatch(line));

    private static bool NamesVisual(string line) => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && VisualName().IsMatch(line);

    [Fact]
    public void A_colour_literal_a_style_block_and_a_control_theme_are_found()
    {
        Assert.Equal(1, ColourLiteral().Count("""<Setter Value="#4B93FF" />"""));
        Assert.Equal(2, StyleBlock().Count("""<Window.Styles><Style Selector="Button"><StyleInclude /> new Style(x => x)"""));
        Assert.Equal(2, ControlTheme().Count("""<ControlTheme TargetType="Button"> new ControlTheme(typeof(Button))"""));
    }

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
