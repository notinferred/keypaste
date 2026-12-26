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
/// Not covered: styles for a plain Panel, which the row's kind mark is; the parts inside another control's template, such as the icon tile's Border;
/// and a base type reached through a parent other than a list, its row or a screen.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class ItemRowStylesTests
{
    private static readonly string[] _shared = ["Typography.axaml", "TextSizes.axaml", "Lists.axaml", "ItemList.axaml"];

    // Written before the rule, for other screens' texts. No row has their classes, so they never change how one looks; each costs every text in a row one more
    // record, and leaves this list once it names its screen or its own type. Each stands whole, so another style for the same class is still told.
    private static readonly string[] _known =
    [
        ":is(Control).action-row",
        ":is(Control).action-row:pointerover",
        ":is(Control).action-row:focus-within",
        ":is(TextBlock).cell",
        ":is(TextBlock).cell.muted",
        ":is(TextBlock).cell.warn",
        ":is(TextBlock).cell.wraps",
        ":is(TextBlock).cell.mono",
        ":is(TextBlock).cell-note",
        ":is(TextBlock).table-note",
        ":is(TextBlock).note-text",
        ":is(TextBlock).form-text",
        ":is(TextBlock).value.placeholder",
        ":is(TextBlock).table-label",
        ":is(Control).picker-note",
        ":is(TextBlock).value.built",
        ":is(TextBlock).row-named",
        ":is(TextBlock).row-state",
        ":is(TextBlock).row-state.beside-name",
        ":is(TextBlock).cell-small",
        ":is(TextBlock).access-name",
        ":is(TextBlock).access-words",
        ":is(TextBlock).terminal-text",
        ":is(TextBlock).in-row",
        ":is(TextBlock).table-inset",
        ":is(TextBlock).note-text.muted",
        ":is(TextBlock).log-text.wraps",
        ":is(TextBlock).log-time",
        ":is(TextBlock).log-text",
        ":is(TextBlock).log-text.ok",
        ":is(TextBlock).log-text.danger",
        ":is(Control).sheets-spaced",
    ];

    // A list, its row, the screen around them and the row's own frame are above every item row, so naming one of them first narrows nothing.
    [GeneratedRegex(@"^((ListBoxItem|ListBox|UserControl|:is\((UserControl|Control)\)|\S*\.item-row)[^\s>]*\s+(>\s+)?)*(:is\((TextBlock|Control|Panel|Grid|StackPanel|Decorator)\)|ctl\|(MatchText|RowGrid|RowStack|MadeWhenShown|IconTile))[^\s>]*$")]
    private static partial Regex ReachesRows();

    [GeneratedRegex(@",(?![^(]*\))")]
    private static partial Regex BetweenSelectors();

    [Fact]
    public Task A_rows_parts_are_types_of_their_own_or_made_when_they_show() => HeadlessSession.On(() =>
    {
        var list = XDocument.Load(Path.Combine(Desktop(), "Views", "Items", "ItemListView.axaml"));
        var row = list.Descendants().Single(part => part.Name.LocalName == "DataTemplate" && part.Attribute("DataType")?.Value == "itemsvm:EntryRow");
        var parts = row.Descendants().Where(part => !part.Ancestors().Any(above => above.Name.LocalName == nameof(MadeWhenShown))).Select(part => part.Name).ToList();
        Assert.NotEmpty(parts);

        // One plain Panel stands: it holds the kind's mark under its tooltip.
        var plain = parts.Where(name => !name.NamespaceName.EndsWith(".Controls", StringComparison.Ordinal)).Select(name => name.LocalName).ToList();
        Assert.True(plain is [nameof(Panel)], $"an item's row holds {string.Join(", ", plain)}: use RowGrid, RowStack or MatchText, or put a part seldom seen in MadeWhenShown");

        // A type of its own can still ask to be styled as the one it extends.
        Assert.All(parts.Where(name => name.LocalName != nameof(Panel)).Distinct(), name =>
        {
            var part = (Control)Activator.CreateInstance(typeof(RowGrid).Assembly.GetType($"Keypaste.Desktop.Controls.{name.LocalName}", throwOnError: true)!)!;
            Assert.Equal(part.GetType(), part.StyleKey);
        });
    });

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
    [InlineData("ListBoxItem:selected :is(TextBlock).words", true)]
    [InlineData(":is(UserControl).new-screen ListBoxItem > :is(Control)", true)]
    [InlineData(":is(TextBlock)", true)]
    [InlineData("ctl|MatchText.new-screen", true)]
    [InlineData("ctl|IconTile.row-kind", true)]
    [InlineData(":is(Grid).item-row :is(TextBlock).row-title", true)]
    [InlineData(":is(TextBlock).cell.wraps", false)]
    [InlineData(":is(TextBlock).cell.new-screen", true)]
    public void A_style_that_reaches_every_row_is_told(string selector, bool reaches) => Assert.Equal(reaches, Reaching(selector).Any());

    private static IEnumerable<string> Reaching(string selectors) =>
        BetweenSelectors().Split(selectors).Select(selector => selector.Trim()).Where(selector => ReachesRows().IsMatch(selector) && !_known.Contains(selector));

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
