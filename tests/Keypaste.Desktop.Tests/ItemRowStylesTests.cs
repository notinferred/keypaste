using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia.Controls;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// An item's row is out of reach of the styles written for other screens. A control is given every style that names its type, whether or not it has
/// the style's class, and a letter typed in the search makes every row on screen again, so each such style would slow every letter.
/// </summary>
/// <remarks>
/// A row's parts are therefore types of their own, or are made only when they show, and a style that names a base type with no parent before it,
/// such as <c>:is(TextBlock).caption</c>, reaches a row whatever its type, so new ones stand with the text styles every screen shares.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class ItemRowStylesTests
{
    private static readonly string[] _shared = ["Typography.axaml", "TextSizes.axaml", "Lists.axaml", "ItemList.axaml"];

    // Written before the rule, for other screens; each can leave once its style names its screen or its own type.
    private static readonly string[] _known =
    [
        "action-row", "cell", "cell-note", "table-note", "note-text", "form-text", "value", "table-label", "picker-note", "row-named", "row-state", "cell-small",
        "access-name", "access-words", "terminal-text", "in-row", "table-inset", "log-text", "log-time", "sheets-spaced",
    ];

    [GeneratedRegex(@"^:is\((TextBlock|Control|Panel|Grid|StackPanel|Decorator)\)\.([\w-]+)[^\s>]*$")]
    private static partial Regex BareBaseType();

    [GeneratedRegex(@",(?![^(]*\))")]
    private static partial Regex BetweenSelectors();

    [Fact]
    public void A_rows_parts_are_types_of_their_own_or_made_when_they_show()
    {
        var list = XDocument.Load(Path.Combine(Desktop(), "Views", "Items", "ItemListView.axaml"));
        var row = list.Descendants().Single(part => part.Name.LocalName == "DataTemplate" && part.Attribute("DataType")?.Value == "itemsvm:EntryRow");
        var parts = row.Descendants().Where(part => !part.Ancestors().Any(above => above.Name.LocalName == nameof(MadeWhenShown))).Select(part => part.Name).ToList();
        Assert.NotEmpty(parts);

        // A plain Panel has few styles, and holds a part under a tooltip or a second condition.
        var plain = parts.Where(name => !name.NamespaceName.EndsWith(".Controls", StringComparison.Ordinal) && name.LocalName != nameof(Panel)).Select(name => name.LocalName).ToList();
        Assert.True(plain.Count == 0, $"an item's row holds {string.Join(", ", plain)}: use RowGrid, RowStack or MatchText, or put a part seldom seen in MadeWhenShown");
    }

    [Fact]
    public Task A_rows_types_are_styled_as_themselves() => HeadlessSession.On(() =>
        Assert.All(new Control[] { new RowGrid(), new RowStack(), new MatchText(), new MadeWhenShown() }, part => Assert.Equal(part.GetType(), part.StyleKey)));

    [Fact]
    public void No_other_screens_style_reaches_every_row()
    {
        var found = Directory.GetFiles(Path.Combine(Desktop(), "Theme"), "*.axaml", SearchOption.AllDirectories)
            .Where(file => !_shared.Contains(Path.GetFileName(file)))
            .SelectMany(file => XDocument.Load(file).Descendants().Where(part => part.Name.LocalName == "Style").SelectMany(style => Reaching(style.Attribute("Selector")?.Value ?? string.Empty)).Select(selector => $"{Path.GetFileName(file)}: {selector}"))
            .ToList();

        Assert.True(found.Count == 0, "styles that every item row is given; name the screen's own parent before the class, or the plain type:\n" + string.Join('\n', found));
    }

    [Theory]
    [InlineData(":is(TextBlock).new-screen", true)]
    [InlineData("Border.card, :is(Control).new-screen:pointerover", true)]
    [InlineData("TextBlock.new-screen", false)]
    [InlineData("Grid.new-screen > :is(TextBlock).words", false)]
    [InlineData(":is(TextBlock).cell.wraps", false)]
    public void A_style_that_reaches_every_row_is_told(string selector, bool reaches) => Assert.Equal(reaches, Reaching(selector).Any());

    private static IEnumerable<string> Reaching(string selectors) =>
        BetweenSelectors().Split(selectors).Select(selector => selector.Trim()).Where(selector => BareBaseType().Match(selector) is { Success: true } bare && !_known.Contains(bare.Groups[2].Value));

    private static string Desktop()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);

        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "keypaste.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine(folder?.FullName ?? throw new InvalidOperationException("the repository's root was not found"), "src", "Keypaste.Desktop");
    }
}
