using System.Text.RegularExpressions;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>keypaste's website is keypaste.com alone. <c>keypaste.app</c> is the Mac app's file name, and no text may let it pass for a web address.</summary>
[Trait("Level", "Rules")]
public sealed partial class OurWebAddressTests
{
    private const string _reason = "keypaste.app as a web address isn't keypaste's, and plain text naming it can turn into a link there: write keypaste.com for the site, \"the keypaste app\" for the app, and a file's name or path in code marks.";

    [Fact]
    public void Nothing_gives_or_reads_as_an_address_at_keypaste_app()
    {
        var files = ScriptRulesTests.TrackedTextFiles();
        Assert.Contains("CHANGELOG.md", files.Keys);
        Assert.Contains("src/Keypaste.Desktop/Resources/Strings.resx", files.Keys);

        var found = files.Where(file => !file.Key.EndsWith($"/{nameof(OurWebAddressTests)}.cs", StringComparison.Ordinal)).SelectMany(file => Refused(file.Key, file.Value)).ToList();

        Assert.True(found.Count == 0, $"{_reason}\n  {string.Join("\n  ", found)}");
    }

    [Theory]
    [InlineData("scripts/a.sh", "curl https://keypaste.app/latest.json", true)]
    [InlineData("docs/a.md", "Ask `news@keypaste.app`.", true)]
    [InlineData("src/A.cs", "    // api.keypaste.app answers", true)]
    [InlineData("docs/a.md", "Move keypaste.app to Applications.", true)]
    [InlineData("docs/a.md", "It is at /Applications/keypaste.app now.", true)]
    [InlineData("src/A.resx", "<value>Open KeyPaste.app again</value>", true)]
    [InlineData("src/A.cs", "    \"only when it runs as keypaste.app\";", true)]
    [InlineData("docs/a.md", "Move `keypaste.app` to Applications, as `keypaste.app.slnx` and [desktop](desktop.md) say.", false)]
    [InlineData("docs/a.md", "```\nopen /Applications/keypaste.app\n```", false)]
    [InlineData("src/A.cs", "    var installed = Path.Combine(applications, \"keypaste.app\"); // the running keypaste.app", false)]
    [InlineData("scripts/a.sh", "codesign -d $stage/keypaste.app # com.keypaste.app", false)]
    [InlineData("tests/a.js", "tests/Keypaste.AppDriver holds the vault", false)]
    public void An_address_is_refused_anywhere_and_the_plain_name_where_a_person_reads_it(string path, string text, bool refused) =>
        Assert.Equal(refused, Refused(path, text).Any());

    private static IEnumerable<string> Refused(string path, string text)
    {
        var inFence = false;
        var number = 0;

        foreach (var line in text.Split('\n'))
        {
            number++;
            inFence ^= line.TrimStart().StartsWith("```", StringComparison.Ordinal);

            if (Address().IsMatch(line) || (!inFence && Name().IsMatch(ReadByAPerson(path, line))))
            {
                yield return $"{path}:{number}";
            }
        }
    }

    /// <summary>What a line shows a person as plain text: a document outside its code marks, the app's words, and a string holding more than a name or a path.</summary>
    private static string ReadByAPerson(string path, string line) => Path.GetExtension(path) switch
    {
        ".md" => CodeMarked().Replace(line, string.Empty),
        ".resx" or ".axaml" => line,
        ".cs" when path.StartsWith("src/", StringComparison.Ordinal) => NameAlone().Replace(Comment().Replace(line, string.Empty), string.Empty),
        _ => string.Empty,
    };

    [GeneratedRegex(@"(@|://|(?<![\w-])(?!com\.)[a-z0-9-]+\.)keypaste\.app(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"keypaste\.app(?![\w-]|\.slnx)", RegexOptions.IgnoreCase)]
    private static partial Regex Name();

    [GeneratedRegex("`[^`]*`")]
    private static partial Regex CodeMarked();

    [GeneratedRegex("\"[^\" ]*\"")]
    private static partial Regex NameAlone();

    [GeneratedRegex(@"(?<!:)//.*")]
    private static partial Regex Comment();
}
