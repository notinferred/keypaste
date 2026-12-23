using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Desktop.Tests;

/// <summary>
/// Every search box in the app is the one search field part, <c>ctl:SearchField</c>, with its own placeholder (DESIGN, Title bar and search):
/// a text box in a view that searches, finds or filters by what is typed into it is that part, never a TextBox or AutoCompleteBox styled
/// to look like one.
/// </summary>
/// <remarks>
/// A box searches when its name, the value it binds, its placeholder or its accessible name says so: Search, Find, Query or Filter. A form
/// that builds a search, such as the search filter's Title or a saved search's condition, takes ordinary fields and says none of these.
/// </remarks>
[Trait("Level", "Rules")]
public sealed partial class SearchBoxesTests
{
    // A text input's opening tag, with its attributes, over as many lines as it takes.
    [GeneratedRegex(@"<(?<type>TextBox|AutoCompleteBox|ctl:SearchField|ctl:UsernameBox)\b(?<attributes>[^>]*)>", RegexOptions.Singleline)]
    private static partial Regex TextInput();

    // The attributes that say what a box is for: its name, the value it binds, its placeholder and its accessible name.
    [GeneratedRegex(@"\b(?:x:Name|Name|Text|PlaceholderText|AutomationProperties\.Name)=""(?<value>[^""]*)""")]
    private static partial Regex Purpose();

    [GeneratedRegex("Search|Find|Query|Filter")]
    private static partial Regex Searches();

    [Fact]
    public void Every_search_box_in_the_views_is_the_search_field_part()
    {
        var boxes = SearchBoxes().ToList();

        // The title bar's, Add item's find in a stage and Move's: a rule that finds none of them finds nothing.
        Assert.Contains(boxes, box => box.Where == "Views/Search/SearchBarView.axaml" && box.Type == "ctl:SearchField");
        Assert.Contains(boxes, box => box.Where == "Views/Projects/EnvSetsView.axaml" && box.Type == "ctl:SearchField");
        Assert.Contains(boxes, box => box.Where == "Views/Items/EntriesView.axaml" && box.Type == "ctl:SearchField");
        Assert.Empty(boxes.Where(box => box.Type != "ctl:SearchField").Select(box => $"{box.Where}: a {box.Type} that searches ({box.Says})"));
    }

    /// <summary>The part is a TextBox, so text editing, the caret and a screen reader treat it as every other text box; it has no look of its own in a view.</summary>
    [Fact]
    public void The_search_field_is_a_text_box_drawn_only_by_its_own_theme()
    {
        Assert.True(typeof(Keypaste.Desktop.Controls.SearchField).IsSubclassOf(typeof(Avalonia.Controls.TextBox)));
        var desktop = Desktop();
        Assert.Contains("<ControlTheme x:Key=\"{x:Type ctl:SearchField}\"", File.ReadAllText(Path.Combine(desktop, "Theme", "Parts", "Parts.axaml")), StringComparison.Ordinal);

        // The old list-search look on a TextBox is gone, so no box can take it instead of the part.
        var styled = Directory.EnumerateFiles(Path.Combine(desktop, "Theme"), "*.axaml", SearchOption.AllDirectories)
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"(TextBox\.search\b|\^\.search\b)"))
            .Select(file => Path.GetRelativePath(desktop, file));
        Assert.Empty(styled);
    }

    private static IEnumerable<(string Where, string Type, string Says)> SearchBoxes()
    {
        var desktop = Desktop();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(desktop, "Views"), "*.axaml", SearchOption.AllDirectories))
        {
            foreach (Match input in TextInput().Matches(File.ReadAllText(file)))
            {
                var says = Purpose().Matches(input.Groups["attributes"].Value).Select(purpose => purpose.Groups["value"].Value).Where(value => Searches().IsMatch(value)).ToList();

                if (says.Count > 0)
                {
                    yield return (Path.GetRelativePath(desktop, file).Replace('\\', '/'), input.Groups["type"].Value, string.Join(", ", says));
                }
            }
        }
    }

    /// <summary>Every box on a card, the unlock form or New item, which a browser can bring up, awaits the keyboard itself or in a part that does, so one added later does too.</summary>
    [Fact]
    public void Every_box_a_request_can_bring_up_awaits_the_keyboard()
    {
        var views = Path.Combine(Desktop(), "Views");
        var boxes = Directory.EnumerateFiles(Path.Combine(views, "Cards"), "*.axaml")
            .Append(Path.Combine(views, "Vaults", "UnlockForm.axaml"))
            .Append(Path.Combine(views, "Items", "NewItemSheet.axaml"))
            .SelectMany(file => System.Xml.Linq.XDocument.Load(file).Descendants()
                .Where(box => box.Name.LocalName is "MaskedInput" or "SecretEditor" or "TextBox" or "AutoCompleteBox" or "UsernameBox" or "CalendarDatePicker" or "NumericUpDown")
                .Select(box => (File: Path.GetFileName(file), Classes: box.AncestorsAndSelf().SelectMany(part => ((string?)part.Attribute("Classes") ?? string.Empty).Split(' ')))))
            .ToList();

        Assert.True(boxes.Count >= 20, "the boxes were not found");
        Assert.All(boxes, box => Assert.True(box.Classes.Contains("awaits-keyboard"), box.File));
    }

    private static string Desktop() => Path.Combine(Root(), "src", "Keypaste.Desktop");

    private static string Root()
    {
        var directory = AppContext.BaseDirectory;

        while (!File.Exists(Path.Combine(directory, "keypaste.app.slnx")))
        {
            directory = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar)) ?? throw new InvalidOperationException("keypaste.app.slnx not found above the tests");
        }

        return directory;
    }
}
