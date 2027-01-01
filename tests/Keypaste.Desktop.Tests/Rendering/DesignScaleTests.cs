using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Every spacing, radius, type size and icon size written in the app is on the design system's type, shape or icon scales.
/// </summary>
/// <remarks>
/// The compiler takes any number, and a frame off by a pixel or two reads as fine, so the numbers drift unless something reads them. A token is checked by the
/// value it holds; ThemeLiteralsTests keeps numbers out of everything else.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class DesignScaleTests
{
    // 18, 22, 30, 36 and 84 are the design's item header, section gap, item pane and sheet offsets, and 60 its shadow's blur, the room a menu keeps for it.
    // 1 between the sidebar's rows, 5 round a field's 28 cell in its 38 row and 7 between a button's icon and its words, as the design's source sets them.
    // 9 between a note's icon and its words, 28 above a vault screen's actions, 44 the title bar a vault screen's column sits under and 64 the room
    // the column leaves for the logo above and the links below.
    private static readonly HashSet<double> _spacing = [0, 1, 2, 4, 5, 6, 7, 8, 9, 10, 12, 14, 16, 18, 20, 22, 24, 28, 30, 32, 36, 40, 44, 56, 60, 64, 84];
    // 1.5 is the agent mark's corner, which keeps an 8 px diamond sharp; 5 and 9 are the design's tag and start tile.
    private static readonly HashSet<double> _radii = [0, 1.5, 4, 5, 6, 7, 8, 9, 10, 12, 14];
    // 12 is a chevron's, as the design sizes a chevron.
    private static readonly HashSet<double> _icons = [12, 14, 16, 20, 26];

    // Display, title, sheet title, list header and dialog title, list title, body, mono and meta, small, label and fine.
    private static readonly HashSet<double> _typeSizes = [54, 20, 16, 15, 14, 13, 12.5, 12, 11.5, 11];

    /// <summary>The design's sizes, each as its token holds it.</summary>
    private static readonly Dictionary<string, double> _designSizes = new()
    {
        ["KpWindowWidth"] = 1280,
        ["KpWindowHeight"] = 800,
        ["KpSideWidth"] = 244,
        ["KpListWidth"] = 320,
        ["KpSideMinWidth"] = 208,
        ["KpListMinWidth"] = 232,
        ["KpNarrowSideInset"] = 6,
        ["KpNarrowSidePadding"] = 8,
        ["KpNarrowSideGap"] = 6,
        ["KpItemPaneMinWidth"] = 520,
        ["KpRailWidth"] = 56,
        ["KpNarrowShrink"] = 1280,
        ["KpNarrowRail"] = 1100,
        ["KpNarrowStack"] = 860,
        ["KpColumnWidth"] = 400,
        ["KpBarHeight"] = 44,
        ["KpNavHeight"] = 28,
        ["KpRowHeight"] = 30,
        ["KpFieldHeight"] = 38,
        ["KpButtonHeight"] = 30,
        ["KpStripHeight"] = 34,
        ["KpMenuHeight"] = 28,
        ["KpTileSize"] = 36,
        ["KpTileIconSize"] = 18,
        ["KpIconSize"] = 16,
        ["KpIconSizeHover"] = 14,
        ["KpIconSizeChevron"] = 12,
        ["KpIconStroke"] = 1.6,
        ["KpNameColumnWidth"] = 220,
        ["KpSearchWidth"] = 480,
        ["KpSheetWidth"] = 520,
        ["KpCardWidth"] = 380,
        ["KpBarPad"] = 16,
        ["KpSectionGap"] = 22,
        ["KpFontSizeTitle"] = 20,
        ["KpFontSizeBody"] = 13,
        ["KpFontSizeMono"] = 12.5,
        ["KpFontSizeMeta"] = 12.5,
        ["KpFontSizeSmall"] = 12,
        ["KpFontSizeLabel"] = 11.5,
    };

    /// <summary>The design's insets, as the rows, headings, panes and headers that take them hold them: row-pad 12, row-margin 6, side-head-pad 16, item-pad 36 and item-head-pad 30 and 18.</summary>
    private static readonly Dictionary<string, string> _designInsets = new()
    {
        ["KpLineRowsPadding"] = "12,0",
        ["KpSidebarRowPadding"] = "12,0",
        ["KpLineRowsMargin"] = "6,0",
        ["KpListSectionPad"] = "12,16,12,6",
        ["KpItemColumnMargin"] = "36,0,36,24",
        ["KpItemHeaderPad"] = "36,30,36,18",
        ["KpPlaceHeaderPad"] = "36,30,36,18",
    };

    private static readonly HashSet<string> _spacingProperties = ["Margin", "Padding", "Spacing", "RowSpacing", "ColumnSpacing", "ItemSpacing", "LineSpacing"];

    /// <summary>Every token that holds a negative margin, and the room it gives back. Anything else moves the element rather than joining this list.</summary>
    private static readonly Dictionary<string, string> _negativeMargins = new()
    {
        ["KpAgentCardLeadLinkMargin"] = "The link that starts a card's foot is pressed 6px past its words, in the card's padding, so they keep the card's edge.",
        ["KpAgentCardLinkMargin"] = "The link that ends a card's foot is pressed 6px past its words, in the card's padding, so they keep the card's edge.",
        ["KpEyeOutset"] = "A masked field's eye sits in the field's end padding, so the dots keep their room.",
        ["KpFieldRowReach"] = "A field row on the pane fills and outlines 12px past each side, in the pane's margin, so its words keep the pane's edge.",
        ["KpFlowRowRemoveReach"] = "The × at a key's row reaches 2px past the row's end, so its icon stands 4px in with equal room around it.",
        ["KpFormLineOutset"] = "A form field's content keeps its room and place while its line rises a pixel.",
        ["KpHeadingDisclosureMargin"] = "A heading that opens what is under it keeps its button's target in a heading's line.",
        ["KpInlineLinkOutset"] = "A link keeps its 20px target in a 16px line without making the line taller.",
        ["KpLogEditedMargin"] = "The log's rows reach 12px past the page each side, so an edited row's tint can.",
        ["KpPlaceAddMargin"] = "The + beside a heading reaches 4px past the heading's end and 2px past its foot, the room its 20px target needs around the label's middle.",
        ["KpSheetsScrollOutset"] = "A scroll viewer leaves a focused field its glow and a button its face past the column, and takes the card's padding for its bar.",
        ["KpSheetsScrollRingMargin"] = "The ring round a list the keyboard scrolls stands in the card's padding, clear of the words it holds.",
        ["KpShowAllMargin"] = "Show all keeps its 20px target while its words stand 10px off the row's line, as a line of text does.",
        ["KpUseKeyChevronMargin"] = "Use a key's chevron sits 2px closer to its words, as the kit draws a chevron after a label.",
    };

    /// <summary>Every token an icon's size reads off the scale, and the icon it sizes.</summary>
    private static readonly Dictionary<string, string> _iconSizesOffTheScale = new()
    {
        ["KpDropPointerIconSize"] = "The pointer drawn over a drop is 28.",
        ["KpGeneratorIconSize"] = "The icons in the generator's window are 18, as it is drawn.",
        ["KpSearchScopeChevronSize"] = "The search scope's chevron is 11.",
        ["KpTileIconSize"] = "An item's icon on its tile is 18, as the design's sizes list it.",
        ["KpToastClockSize"] = "A toast's clock is 13.",
    };

    /// <summary>Every type size off the table there is, by where it is read.</summary>
    private static readonly Dictionary<string, string> _typeSizesOffTheTable = new()
    {
        ["Prompts.axaml: <Setter> {StaticResource KpFontSizeCardHead}"] = "A request card's head is 13.5, which the table doesn't list.",
    };

    /// <summary>Doubles that are not on any of the design system's lists because Fluent's own control defines what they mean.</summary>
    private static readonly Dictionary<string, string> _chromeSizes = new()
    {
        ["ScrollBarSize"] = "The width of Fluent's scroll bar track, which none of the design system's sizes lists.",
    };

    /// <summary>The mono text above 13: the design system's masks draw at 14 or larger, and a pairing code the person compares with the browser's is drawn large.</summary>
    private static readonly HashSet<string> _masks = ["{Binding Code}"];

    [Fact]
    public void Spacing_is_on_the_scale() =>
        Assert.Empty(Offenders(_spacingProperties, _spacing, element => element.Name.LocalName == "Thickness" && !element.Attributes().Any(attribute => attribute.Name.LocalName == "Key" && attribute.Value.Contains("Thickness", StringComparison.Ordinal))));

    [Fact]
    public void A_negative_margin_is_one_the_list_names() =>
        Assert.Equal(_negativeMargins.Keys, XDocument.Load(TokensFile()).Descendants()
            .Where(element => element.Name.LocalName == "Thickness" && element.Value.Contains('-', StringComparison.Ordinal))
            .Select(Key).Order(StringComparer.Ordinal));

    [Fact]
    public void Radii_are_on_the_list() =>
        Assert.Empty(Offenders(["CornerRadius", "RadiusX", "RadiusY"], _radii, element => element.Name.LocalName == "CornerRadius"));

    [Fact]
    public void Type_sizes_are_on_the_table() =>
        Assert.Equal(_typeSizesOffTheTable.Keys, Offenders(["FontSize"], _typeSizes, _ => false));

    [Fact]
    public void A_double_resource_is_on_its_list() =>
        Assert.Empty(
            from file in Files()
            from element in XDocument.Load(file).Descendants()
            where element.Name.LocalName == "Double" && Path.GetFileName(file) != "Tokens.axaml"
            let key = element.Attributes().Single(attribute => attribute.Name.LocalName == "Key").Value
            where !_chromeSizes.ContainsKey(key)
            let allowed = key.Contains("FontSize", StringComparison.Ordinal) ? _typeSizes : key.StartsWith("KpGap", StringComparison.Ordinal) || key.StartsWith("KpSpace", StringComparison.Ordinal) ? _spacing : []
            where !Number(element.Value).All(allowed.Contains)
            select $"{Path.GetFileName(file)}: {key} {element.Value}");

    [Fact]
    public void The_tokens_hold_the_design_sizes() =>
        Assert.All(_designSizes, size => Assert.True(
            _tokens.TryGetValue(size.Key, out var held) && double.Parse(held, CultureInfo.InvariantCulture) == size.Value,
            $"{size.Key} is {_tokens.GetValueOrDefault(size.Key, "missing")}, not {size.Value}"));

    [Fact]
    public void The_tokens_hold_the_design_insets() =>
        Assert.All(_designInsets, inset => Assert.Equal(inset.Value, _tokens.GetValueOrDefault(inset.Key, "missing")));

    [Fact]
    public void Icons_are_the_five_sizes()
    {
        Assert.DoesNotContain(_tokens, token => token.Key.StartsWith("KpIconSize", StringComparison.Ordinal) && !Number(token.Value).All(_icons.Contains));
        Assert.Equal(_iconSizesOffTheScale.Keys, Offenders(["Size"], _icons, _ => false).Select(site => Token().Match(site[site.IndexOf('{', StringComparison.Ordinal)..]).Groups["key"].Value).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_view_sets_a_size_through_a_class() =>
        Assert.Empty(
            from file in Directory.EnumerateFiles(Path.Combine(App(), "Views"), "*.axaml", SearchOption.AllDirectories)
            from element in XDocument.Load(file).Descendants()
            from value in Values(element, ["FontSize"], _ => false)
            select $"{Path.GetFileName(file)}: <{element.Name.LocalName}> {value}");

    [Fact]
    public void Mono_is_12_to_13_outside_a_mask() =>
        Assert.Empty(
            from file in Files()
            from element in XDocument.Load(file).Descendants()
            where element.Name.LocalName != "MaskedInput" && IsMono(element)
            where SizeClasses(element).Any(size => size is > 13) && !_masks.Contains((string?)element.Attribute("Text") ?? string.Empty)
            select $"{Path.GetFileName(file)}: {element.Attribute("Classes")} {element.Attribute("Text")}");

    /// <summary>The design's small size, 12, is for counts and shortcuts in sans; any other sans text at 12 is a label.</summary>
    [Fact]
    public void Sans_at_12_is_a_label_a_count_or_a_shortcut() =>
        Assert.Empty(
            from file in Files()
            let document = XDocument.Load(file)
            let monoOrLabel = ClassesSetting("FontFamily", "{DynamicResource KpMono}").Append("label").ToHashSet()
            from element in document.Descendants()
            where element.Name.LocalName is "TextBlock" or "SelectableTextBlock"
            where SizeClasses(element).Contains(12)
            where !IsMono(element) && !Classes(element).Overlaps(monoOrLabel) && !Classes(element).Overlaps(["count", "shortcut"]) && (string?)element.Attribute("FontWeight") is null
            where !element.Ancestors().Any(ancestor => Classes(ancestor).Overlaps(["terminal"]))
            select $"{Path.GetFileName(file)}: {element.Attribute("Classes")} {element.Attribute("Text")}");

    [Fact]
    public void Each_title_ranks_where_DESIGN_puts_it()
    {
        Assert.Equal(20, ClassSize("h1"));
        Assert.Equal(20, ClassSize("title"));
        Assert.Equal(15, ClassSize("list-title"));
        Assert.Equal(16, ClassSize("dialog-title"));
    }

    [Fact]
    public void A_helper_line_is_not_larger_than_its_label() =>
        Assert.True(ClassSize("caption") <= ClassSize("label"));

    [Fact]
    public void An_icon_is_20_only_on_the_rail_or_in_a_tile()
    {
        Assert.Empty(
            from file in Directory.EnumerateFiles(Path.Combine(App(), "Views"), "*.axaml", SearchOption.AllDirectories)
            from icon in XDocument.Load(file).Descendants().Where(element => element.Name.LocalName == "KpIcon" && Resolved((string?)element.Attribute("Size") ?? string.Empty) == "20")
            where !icon.Ancestors().Any(ancestor => (string?)ancestor.Attribute("Name") == "Rail" || ((string?)ancestor.Attribute("Classes"))?.Contains("tile", StringComparison.Ordinal) == true)
            select $"{Path.GetFileName(file)}: {icon}");
    }

    [Fact]
    public void A_sidebar_row_icon_is_16()
    {
        var shell = XDocument.Load(Path.Combine(App(), "Views", "Shell", "ShellView.axaml"));

        Assert.All(
            shell.Descendants().Where(element => element.Name.LocalName == "KpIcon" && ((string?)element.Attribute("Icon"))?.Contains("{Binding Icon}", StringComparison.Ordinal) == true && !element.Ancestors().Any(ancestor => (string?)ancestor.Attribute("Name") == "Rail")),
            icon =>
            {
                // The icon takes the theme's size, set by no attribute or size class of its own.
                Assert.Null(icon.Attribute("Size"));
                Assert.DoesNotContain(((string?)icon.Attribute("Classes") ?? string.Empty).Split(' '), name => name is "small" or "chevron");
            });
        var tokens = XDocument.Load(Path.Combine(App(), "Theme", "Tokens", "Tokens.axaml"));
        Assert.Equal("16", tokens.Descendants().Single(element => (string?)element.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) == "KpIconSize").Value);
    }

    private static double ClassSize(string name) =>
        (from style in XDocument.Load(Path.Combine(App(), "Theme", "Patterns", "Typography.axaml")).Descendants().Where(element => element.Name.LocalName == "Style")
         where (string?)style.Attribute("Selector") == $":is(TextBlock).{name}"
         from setter in style.Elements()
         where (string?)setter.Attribute("Property") == "FontSize"
         select double.Parse(Resolved((string)setter.Attribute("Value")!), CultureInfo.InvariantCulture)).Single();

    private static IEnumerable<string> Offenders(HashSet<string> properties, HashSet<double> allowed, Func<XElement, bool> isResource) =>
        from file in Files()
        from element in XDocument.Load(file).Descendants()
        from value in Values(element, properties, isResource)
        where !Number(Resolved(value)).All(allowed.Contains)
        select $"{Path.GetFileName(file)}: <{element.Name.LocalName}> {value}";

    private static IEnumerable<string> Values(XElement element, HashSet<string> properties, Func<XElement, bool> isResource)
    {
        if (isResource(element))
        {
            yield return element.Value;
        }

        if (element.Name.LocalName == "Setter" && properties.Contains(Unowned((string?)element.Attribute("Property") ?? string.Empty)))
        {
            yield return (string?)element.Attribute("Value") ?? string.Empty;
        }

        foreach (var attribute in element.Attributes().Where(attribute => properties.Contains(Unowned(attribute.Name.LocalName))))
        {
            yield return attribute.Value;
        }
    }

    private static readonly Dictionary<string, string> _tokens = XDocument.Load(TokensFile()).Descendants()
        .Where(element => element.Name.LocalName is "Double" or "Thickness" or "CornerRadius" && element.Attributes().Any())
        .ToDictionary(Key, element => element.Value);

    private static string TokensFile() => Path.Combine(App(), "Theme", "Tokens", "Tokens.axaml");

    private static string Key(XElement resource) => resource.Attributes().Single(attribute => attribute.Name.LocalName == "Key").Value;

    [GeneratedRegex(@"^\{(Static|Dynamic)Resource (?<key>Kp\w+)\}$")]
    private static partial Regex Token();

    /// <summary>What a token holds, or the value itself where it is no token.</summary>
    private static string Resolved(string value) => Token().Match(value) is { Success: true } token && _tokens.TryGetValue(token.Groups["key"].Value, out var held) ? held : value;

    /// <summary>The property's name without its owner: <c>TextElement.FontSize</c> is a size as <c>FontSize</c> is.</summary>
    private static string Unowned(string property) => property[(property.LastIndexOf('.') + 1)..];

    /// <summary>The magnitudes a literal holds; a markup extension holds none.</summary>
    private static IEnumerable<double> Number(string value) =>
        value.StartsWith('{')
            ? []
            : value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).Select(part => Math.Abs(double.Parse(part, CultureInfo.InvariantCulture)));

    private static HashSet<string> Classes(XElement element) =>
        [.. ((string?)element.Attribute("Classes") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    private static IEnumerable<double> SizeClasses(XElement element) =>
        Classes(element).Where(name => name.StartsWith("size-", StringComparison.Ordinal))
            .Select(name => double.Parse(name["size-".Length..].Replace('-', '.'), CultureInfo.InvariantCulture));

    private static bool IsMono(XElement element) =>
        Classes(element).Contains("mono") || (string?)element.Attribute("FontFamily") == "{DynamicResource KpMono}";

    /// <summary>The classes a style names as it sets a property to a value.</summary>
    private static HashSet<string> ClassesSetting(string property, string value) =>
        [.. from file in Files()
            from style in XDocument.Load(file).Descendants().Where(element => element.Name.LocalName == "Style")
            where style.Elements().Any(setter => (string?)setter.Attribute("Property") == property && (string?)setter.Attribute("Value") == value)
            from selector in ((string?)style.Attribute("Selector") ?? string.Empty).Split(',')
            let name = selector.Trim().Split(' ')[^1]
            where name.Contains('.', StringComparison.Ordinal)
            select name[(name.LastIndexOf('.') + 1)..]];

    private static string App()
    {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar))
                ?? throw new InvalidOperationException("keypaste.app.slnx is not above the tests.");
        }

        return Path.Combine(directory, "src", "Keypaste.Desktop");
    }

    private static IEnumerable<string> Files() =>
        Directory.EnumerateFiles(Path.Combine(App(), "Views"), "*.axaml", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(Path.Combine(App(), "Theme"), "*.axaml", SearchOption.AllDirectories));
}
