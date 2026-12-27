using Keypaste.Core;
using Keypaste.Core.Terms;
using Keypaste.Desktop.Terms;
using Xunit;

namespace Keypaste.Desktop.Tests.Terms;

/// <summary>The legal texts Settings › About opens: the repository's own files, whole, in words without markup.</summary>
[Trait("Level", "Unit")]
public sealed class LegalTextTests
{
    /// <summary>What the licence asks an app to show: the copyright, the licence, no warranty, and how to read the licence, here as the whole of it.</summary>
    [Fact]
    public void Licences_opens_with_the_copyright_the_licence_and_no_warranty_and_holds_the_licence_whole()
    {
        var blocks = LegalText.Licences.Blocks;

        Assert.Equal([$"keypaste {CoreInfo.Version}", LegalText.Copyright, "Free software under the GNU Affero General Public License, version 3."], blocks.Take(3).Select(block => block.Text));
        Assert.Contains("no warranty", blocks[3].Text, StringComparison.Ordinal);
        Assert.StartsWith("Copyright", LegalText.Copyright, StringComparison.Ordinal);
        Assert.Equal(Words(File.ReadAllText(Path.Combine(RepoRoot(), "LICENSE"))), Words(string.Join(' ', blocks.Skip(4).TakeWhile(block => block.Text != "Third-party notices").Select(block => block.Text))));
    }

    /// <summary>Every third party's own text arrives word for word, and nothing of the file's markup does.</summary>
    [Fact]
    public void Licences_holds_every_third_partys_text_word_for_word()
    {
        var shown = LegalText.Licences.Blocks.SkipWhile(block => block.Text != "Third-party notices").ToList();
        var parts = File.ReadAllText(Path.Combine(RepoRoot(), "THIRD_PARTY_NOTICES.md")).ReplaceLineEndings("\n").Split("\n~~~~");
        var own = parts.Where(part => part.StartsWith("text\n", StringComparison.Ordinal)).Select(part => Words(part["text\n".Length..])).ToList();
        Assert.NotEmpty(own);

        var words = " " + string.Join(' ', Words(string.Join(' ', shown.Select(block => block.Text)))) + " ";
        Assert.All(own, text => Assert.Contains(" " + string.Join(' ', text) + " ", words, StringComparison.Ordinal));
        Assert.DoesNotContain(shown, block => block.Text.StartsWith("~~~~", StringComparison.Ordinal));
        Assert.Contains(shown, block => block is { IsHeading: true, Text: "KeePassLib" });
    }

    /// <summary>The reader keeps the file's words in order, showing bullets and web addresses and leaving out notes.</summary>
    [Fact]
    public void The_terms_keep_the_opening_and_every_section_with_bullets_and_the_privacy_address()
    {
        var file = File.ReadAllLines(Path.Combine(RepoRoot(), "src", "Keypaste.Core", "Terms", "terms-of-use.txt"))
            .Where(line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
            .Select(line => line.StartsWith("## ", StringComparison.Ordinal) ? line[3..] : line.StartsWith("- ", StringComparison.Ordinal) ? "• " + line[2..] : line)
            .Select(line => line.Replace("[privacy page](https://keypaste.com/privacy)", "privacy page (https://keypaste.com/privacy)", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(new LegalBlock(file[2]), LegalText.Terms.Blocks[0]);
        Assert.Equal(file, [LegalText.Terms.Title, TermsOfUse.Carried.Status, .. LegalText.Terms.Blocks.Select(block => block.Text)]);
        Assert.DoesNotContain(LegalText.Terms.Blocks, block => block.Text.StartsWith("- ", StringComparison.Ordinal));
        Assert.Contains(LegalText.Terms.Blocks, block => block.Text.StartsWith("• ", StringComparison.Ordinal));
    }

    [Fact]
    public void The_privacy_notice_opens_with_its_title_and_date_and_keeps_every_heading()
    {
        var file = File.ReadAllLines(Path.Combine(RepoRoot(), "PRIVACY.md"));

        Assert.Equal("Privacy notice", LegalText.Privacy.Name);
        Assert.Equal(file[0]["# ".Length..], LegalText.Privacy.Title);
        Assert.Equal(file[2].TrimEnd('.'), LegalText.Privacy.Status);
        Assert.Equal(file.Where(line => line.StartsWith("## ", StringComparison.Ordinal)).Select(line => line[3..]), LegalText.Privacy.Blocks.Where(block => block.IsHeading).Select(block => block.Text));
        Assert.All(LegalText.Privacy.Blocks, block => Assert.DoesNotMatch(@"\*\*|`|\]\(|^#|^- ", block.Text));
    }

    [Fact]
    public void Markup_becomes_the_words_it_shows()
    {
        var blocks = LegalMarkdown.Read("# One\n\n- **A**, `b` and [c](https://c.example/x), see [d](docs/d.md) at <https://e.example>\n\n| Name | Licence |\n|---|:--|\n| `F` | MIT |\n\n> Quoted\n>\n\n~~~~text\n# not a heading\nA first line cut to the width that a page of this file has,\nand its end.\n    - an item\n~~~~\n");

        Assert.Equal(
            ["One", "• A, b and c (https://c.example/x), see d at https://e.example", "Name · Licence", "F · MIT", "Quoted", "# not a heading\nA first line cut to the width that a page of this file has, and its end.\n- an item"],
            blocks.Select(block => block.Text));
        Assert.Equal([true, false, false, false, false, false], blocks.Select(block => block.IsHeading));
    }

    private static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "keypaste.app.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("the repository is not above the tests");
    }
}
