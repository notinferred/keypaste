using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// Every colour, font, size, space, line and opacity the app draws has a name in the token files, so a value is changed once and says what it is for:
/// a view, a control's theme, a part's theme and a pattern read tokens and write none of these themselves.
/// </summary>
/// <remarks>
/// What holds no design value is written where it is used, by one rule: nothing (<c>0</c>, <c>Transparent</c>), and a size left to the layout
/// (<c>Auto</c>, a star share, <c>NaN</c>, <c>Infinity</c>). An amount beside one of these, as in <c>0,4</c>, is a design value.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class ThemeLiteralsTests
{
    private static readonly HashSet<string> _properties =
    [
        "Foreground", "Background", "Fill", "Stroke", "Color",
        "FontFamily", "FontSize", "FontWeight", "FontStyle", "LetterSpacing", "LineHeight",
        "Margin", "Padding", "Spacing", "RowSpacing", "ColumnSpacing", "ItemSpacing", "LineSpacing",
        "Width", "Height", "MinWidth", "MinHeight", "MaxWidth", "MaxHeight", "Size", "ColumnDefinitions", "RowDefinitions",
        "BorderThickness", "StrokeThickness", "StrokeDashArray", "CornerRadius", "RadiusX", "RadiusY", "BoxShadow", "Opacity",
    ];

    [GeneratedRegex(@"^(0+(\.0+)?|Transparent|Auto|[\d.]*\*|NaN|Infinity)$")]
    private static partial Regex NoDesignValue();

    [Fact]
    public void Views_themes_and_patterns_hold_no_literal_values()
    {
        var desktop = Path.Combine(RepoRoot(), "src", "Keypaste.Desktop");
        string[] layers = ["Views", "Theme/Controls", "Theme/Parts", "Theme/Patterns"];
        var files = layers.ToDictionary(layer => layer, layer => Directory.GetFiles(Path.Combine(desktop, layer), "*.axaml", SearchOption.AllDirectories));
        Assert.All(files, layer => Assert.NotEmpty(layer.Value));

        var found = files.SelectMany(layer => layer.Value)
            .SelectMany(file => Literals(XDocument.Load(file)).Select(literal => $"{Path.GetRelativePath(desktop, file)}: {literal}"))
            .ToList();

        Assert.True(found.Count == 0, "values that need a name; use the token that means the same or add one to Tokens.axaml:\n" + string.Join('\n', found));
    }

    [Theory]
    [InlineData("""<Border Background="#FF0000" Padding="12,8" />""", "Background=#FF0000", "Padding=12,8")]
    [InlineData("""<StackPanel TextElement.FontSize="13" Margin="0,4" />""", "FontSize=13", "Margin=0,4")]
    [InlineData("""<Setter Property="Margin" Value="14,8" />""", "Margin=14,8")]
    [InlineData("""<Setter Property="TextElement.FontSize" Value="13" />""", "FontSize=13")]
    [InlineData("""<Setter Property="BorderBrush" Value="Red" />""", "BorderBrush=Red")]
    [InlineData("""<Setter Property="Height"><Setter.Value>32</Setter.Value></Setter>""", "Height=32")]
    [InlineData("""<Border><Border.Padding>12</Border.Padding></Border>""", "Padding=12")]
    [InlineData("""<Grid ColumnDefinitions="16,*" />""", "ColumnDefinitions=16,*")]
    [InlineData("""<Grid><Grid.ColumnDefinitions><ColumnDefinition Width="150" /></Grid.ColumnDefinitions></Grid>""", "Width=150")]
    public void A_literal_value_is_found(string markup, params string[] literals) => Assert.Equal(literals, Literals(XDocument.Parse(markup)));

    [Theory]
    [InlineData("""<Border Padding="{StaticResource KpPad}" Background="Transparent" Margin="0" BorderThickness="0,0,0,0" />""")]
    [InlineData("""<Setter Property="Opacity" Value="0" />""")]
    [InlineData("""<Setter Property="MaxWidth" Value="Infinity" />""")]
    [InlineData("""<Setter Property="Grid.Column" Value="1" />""")]
    [InlineData("""<Grid ColumnDefinitions="Auto,1.5*,*" RowDefinitions="Auto, *"><Grid.RowDefinitions /></Grid>""")]
    public void A_token_nothing_and_a_size_left_to_the_layout_are_not(string markup) => Assert.Empty(Literals(XDocument.Parse(markup)));

    /// <summary>Each design property the document gives a value of its own, on an element, in a setter or as a property element.</summary>
    private static IEnumerable<string> Literals(XDocument document) =>
        from element in document.Descendants()
        from pair in Values(element)
        let property = pair.Property[(pair.Property.LastIndexOf('.') + 1)..]
        where _properties.Contains(property) || property.EndsWith("Brush", StringComparison.Ordinal)
        where !pair.Value.StartsWith('{') && !pair.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).All(part => NoDesignValue().IsMatch(part))
        select $"{property}={pair.Value}";

    private static IEnumerable<(string Property, string Value)> Values(XElement element)
    {
        if (element.Name.LocalName == "Setter")
        {
            return [((string?)element.Attribute("Property") ?? string.Empty, (string?)element.Attribute("Value") ?? OwnText(element.Elements().FirstOrDefault(child => child.Name.LocalName == "Setter.Value")))];
        }

        var attributes = element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration).Select(attribute => (attribute.Name.LocalName, attribute.Value));
        return element.Name.LocalName.Contains('.', StringComparison.Ordinal) ? attributes.Append((element.Name.LocalName, OwnText(element))) : attributes;
    }

    private static string OwnText(XElement? element) => string.Concat(element?.Nodes().OfType<XText>().Select(text => text.Value) ?? []).Trim();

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
