using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// A view sets no colour, font, size or spacing of its own: each comes from the theme, so one part looks the same on every screen.
/// </summary>
/// <remarks>
/// <c>theme-literals-baseline.txt</c> lists the literal values views held when the rule began, by file and property; a view may
/// hold no more than its line allows, and a line that allows more than the view holds must come down, so the list only shrinks
/// as screens move their values into Theme. Transparent and zero are no design value and stay allowed.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class ThemeLiteralsTests
{
    private const string _baseline = "theme-literals-baseline.txt";

    /// <summary>A view's attribute that sets a colour, a font, a size (an icon's too), spacing, a line or opacity to a literal rather than a theme resource or binding.</summary>
    [GeneratedRegex(@"\s(Foreground|Background|BorderBrush|Fill|Stroke|FontSize|FontWeight|FontFamily|LetterSpacing|LineHeight|Padding|Margin|CornerRadius|Width|Height|MinWidth|MinHeight|MaxWidth|MaxHeight|Spacing|RowSpacing|ColumnSpacing|ItemSpacing|LineSpacing|BoxShadow|BorderThickness|Opacity|StrokeThickness|Size)=""(?!\{)(?!Transparent"")(?!0"")(?!0,0,0,0"")([^""]*)""")]
    private static partial Regex Literal();

    [Fact]
    public void Views_hold_no_more_literal_values_than_the_baseline_allows()
    {
        var root = RepoRoot();
        var now = Counts(root);
        var allowed = File.ReadAllLines(Path.Combine(root, "tests", "Keypaste.Desktop.Tests", _baseline))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split(' '))
            .ToDictionary(parts => (parts[0], parts[1]), parts => int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture));

        var over = now.Where(count => count.Value > allowed.GetValueOrDefault(count.Key)).Select(count => $"{count.Key.Item1} {count.Key.Item2}: {count.Value}, allowed {allowed.GetValueOrDefault(count.Key)}");
        var under = allowed.Where(line => now.GetValueOrDefault(line.Key) < line.Value).Select(line => $"{line.Key.Item1} {line.Key.Item2} {now.GetValueOrDefault(line.Key)}");

        Assert.True(!over.Any(), "views that set values the theme owns; use or add a Theme style or resource:\n" + string.Join('\n', over));
        Assert.True(!under.Any(), $"lower these lines of {_baseline} to what the views hold now:\n" + string.Join('\n', under));
    }

    [Fact]
    public void A_literal_colour_or_size_is_found_and_a_resource_is_not()
    {
        var found = Literal().Matches("""<Border Background="#FF0000" Padding="12,8" Margin="0" Width="{DynamicResource KpSize}" Foreground="Transparent">""");
        Assert.Equal(["Background", "Padding"], found.Select(match => match.Groups[1].Value));
    }

    // A pattern's setter giving a property the same literal value a view's attribute would.
    [GeneratedRegex(@"<Setter Property=""(Foreground|Background|BorderBrush|Fill|Stroke|FontSize|FontWeight|FontFamily|LetterSpacing|LineHeight|Padding|Margin|CornerRadius|Width|Height|MinWidth|MinHeight|MaxWidth|MaxHeight|Spacing|RowSpacing|ColumnSpacing|ItemSpacing|LineSpacing|BoxShadow|BorderThickness|Opacity|StrokeThickness|Size)"" Value=""(?!\{)(?!Transparent"")(?!0"")(?!0,0,0,0"")([^""]*)""")]
    private static partial Regex SetterLiteral();

    // The pattern files whose sizes and spacing are all tokens; a file joins once it holds no literal, and never leaves.
    private static readonly string[] _tokenizedPatterns = ["Flows.axaml", "Projects.axaml", "Sheets.axaml"];

    /// <summary>
    /// A pattern file that sizes its parts only through the semantic tokens (ARCHITECTURE, Desktop UI) keeps doing so: a literal colour, size or
    /// spacing in one of its setters fails, as in a view.
    /// </summary>
    [Fact]
    public void Tokenized_patterns_hold_no_literal_values()
    {
        var patterns = Path.Combine(RepoRoot(), "src", "Keypaste.Desktop", "Theme", "Patterns");
        var found = _tokenizedPatterns
            .SelectMany(file => SetterLiteral().Matches(File.ReadAllText(Path.Combine(patterns, file))).Select(match => $"{file}: {match.Groups[1].Value}={match.Groups[2].Value}"))
            .ToList();

        Assert.True(found.Count == 0, "pattern setters that hold a value a token should; add a Kp token in Tokens.axaml:\n" + string.Join('\n', found));
    }

    [Fact]
    public void A_patterns_literal_setter_is_found_and_a_token_or_a_state_is_not()
    {
        var found = SetterLiteral().Matches("""<Setter Property="Margin" Value="14,8" /><Setter Property="Opacity" Value="0" /><Setter Property="Spacing" Value="{DynamicResource KpGap}" />""");
        Assert.Equal(["Margin"], found.Select(match => match.Groups[1].Value));
    }

    private static Dictionary<(string File, string Property), int> Counts(string root)
    {
        var views = Path.Combine(root, "src", "Keypaste.Desktop", "Views");
        return Directory.EnumerateFiles(views, "*.axaml", SearchOption.AllDirectories)
            .SelectMany(file => Literal().Matches(File.ReadAllText(file)).Select(match => (File: Path.GetRelativePath(views, file).Replace('\\', '/'), Property: match.Groups[1].Value)))
            .GroupBy(literal => literal)
            .ToDictionary(group => group.Key, group => group.Count());
    }

    private static string RepoRoot()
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
