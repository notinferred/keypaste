using System.Text.RegularExpressions;

namespace Keypaste.Desktop.Terms;

/// <summary>Reads the repository's legal files into words a person reads in the app: what they say, without the markup that says how a web page shows it.</summary>
internal static partial class LegalMarkdown
{
    private const string _fence = "~~~~";

    /// <summary>A line this long was cut to fit a page, so the one after it carries on its sentence.</summary>
    private const int _cutLine = 50;

    /// <summary>The headings and paragraphs of <paramref name="markdown"/>; a fenced text in it is another's own and keeps its characters.</summary>
    internal static List<LegalBlock> Read(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        List<LegalBlock> blocks = [];
        List<string>? fenced = null;

        foreach (var line in Lines(markdown))
        {
            if (fenced is not null)
            {
                if (line.TrimEnd() == _fence)
                {
                    blocks.AddRange(Plain(string.Join('\n', fenced)));
                    fenced = null;
                }
                else
                {
                    fenced.Add(line);
                }
            }
            else if (line.StartsWith(_fence, StringComparison.Ordinal))
            {
                fenced = [];
            }
            else if (Heading().Match(line) is { Success: true } heading)
            {
                blocks.Add(new LegalBlock(Words(heading.Groups[1].Value), IsHeading: true));
            }
            else if (!TableRule().IsMatch(line) && Words(Unquoted(line)) is { Length: > 0 } words)
            {
                blocks.Add(new LegalBlock(words));
            }
        }

        return blocks;
    }

    /// <summary>The paragraphs of a plain text, each on lines of its own again where the file only cut them to a page's width.</summary>
    internal static List<LegalBlock> Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<LegalBlock> blocks = [];
        List<string> paragraph = [];
        var cut = false;

        foreach (var line in Lines(text).Append(string.Empty))
        {
            var words = line.Trim();

            if (words.Length == 0)
            {
                if (paragraph.Count > 0)
                {
                    blocks.Add(new LegalBlock(string.Join('\n', paragraph)));
                    paragraph.Clear();
                }
            }
            else if (paragraph.Count > 0 && cut && !OwnLine().IsMatch(line))
            {
                paragraph[^1] += " " + words;
            }
            else
            {
                paragraph.Add(words);
            }

            // A copyright line is whole however long it is.
            cut = words.Length >= _cutLine && !words.StartsWith("Copyright", StringComparison.OrdinalIgnoreCase);
        }

        return blocks;
    }

    /// <summary>A list item's hyphen as the one bullet every text shows.</summary>
    internal static string Bulleted(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.StartsWith("- ", StringComparison.Ordinal) ? "• " + line[2..] : line;
    }

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    private static string Unquoted(string line) => line.StartsWith('>', StringComparison.Ordinal) ? line[1..] : line;

    private static string Words(string line)
    {
        var text = line.Trim();

        if (text.StartsWith('|', StringComparison.Ordinal))
        {
            text = string.Join(" · ", text.Trim('|').Split('|').Select(cell => cell.Trim()).Where(cell => cell.Length > 0));
        }
        else
        {
            text = Bulleted(text);
        }

        text = WebLink().Replace(text, "$1 ($2)");
        text = FileLink().Replace(text, "$1");
        return Address().Replace(text, "$1").Replace("**", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal).Trim();
    }

    [GeneratedRegex("^#{1,6} (.+)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\|[-| :]+\|\s*$")]
    private static partial Regex TableRule();

    // A line of its own in a paragraph: indented past a paragraph's first line, or an item of a list.
    [GeneratedRegex(@"^(\s{4,}|\s*([-*•]|\(?[0-9a-z]{1,2}[.)])\s)")]
    private static partial Regex OwnLine();

    [GeneratedRegex(@"\[([^\]]+)\]\((https?://[^)\s]+)\)")]
    private static partial Regex WebLink();

    // A link to another file of the repository, which a reader in the app has no page to open.
    [GeneratedRegex(@"\[([^\]]+)\]\((?!https?://)[^)\s]+\)")]
    private static partial Regex FileLink();

    [GeneratedRegex(@"<(https?://[^>\s]+|[^>\s@]+@[^>\s]+)>")]
    private static partial Regex Address();
}
