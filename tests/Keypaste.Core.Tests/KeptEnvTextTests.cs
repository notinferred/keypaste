using System.Text;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A kept <c>.env</c>'s text: a change touches only its own line, and a value is written only in a form its readers take alike.</summary>
[Trait("Level", "Unit")]
public sealed class KeptEnvTextTests
{
    private const string _file =
        "# the app's settings\r\n\r\nexport API_KEY='old key'   # from the dashboard\r\nPORT = 8080\r\n  URL=\"https://example.com/\"\r\nPEM=\"one\r\ntwo\"\r\n#last";

    [Theory]
    [InlineData("", "''")]
    [InlineData("abc", "abc")]
    [InlineData("a b", "'a b'")]
    [InlineData("a#b", "'a#b'")]
    [InlineData("a \"b\"", "'a \"b\"'")]
    [InlineData(@"C:\new\table", @"'C:\new\table'")]
    [InlineData("one\ntwo", "'one\ntwo'")]
    [InlineData("it's", "\"it's\"")]
    [InlineData("it's\n#1", "\"it's\n#1\"")]
    [InlineData("costs 5$", "'costs 5$'")]
    [InlineData("a`b`", "'a`b`'")]
    [InlineData("$(id)", "'$(id)'")]
    public void A_value_with_a_form_every_reader_takes_alike_is_written_in_it(string value, string written)
    {
        Assert.True(KeptEnvForm.TryWrite(value, KeptEnvReader.Any, out var form, out _));
        Assert.Equal(written, form);
    }

    [Theory]
    [InlineData("a$b", KeptEnvReader.Any, KeptEnvFormProblem.Dollar)]
    [InlineData("a${b}", KeptEnvReader.Any, KeptEnvFormProblem.Dollar)]
    [InlineData("a$1", KeptEnvReader.Any, KeptEnvFormProblem.Dollar)]
    [InlineData("it's $5", KeptEnvReader.Literal, KeptEnvFormProblem.Dollar)]
    [InlineData("it's $(id)", KeptEnvReader.Literal, KeptEnvFormProblem.Dollar)]
    [InlineData("${b}", KeptEnvReader.Python, KeptEnvFormProblem.Dollar)]
    [InlineData(@"a\$b", KeptEnvReader.Expanding, KeptEnvFormProblem.Dollar)]
    [InlineData(@"a\\b", KeptEnvReader.Any, KeptEnvFormProblem.Backslash)]
    [InlineData(@"C:\", KeptEnvReader.Any, KeptEnvFormProblem.Backslash)]
    [InlineData(@"C:\", KeptEnvReader.Literal, KeptEnvFormProblem.Backslash)]
    [InlineData("it's \"x\"", KeptEnvReader.Any, KeptEnvFormProblem.Quotes)]
    [InlineData(@"it's a\b", KeptEnvReader.Any, KeptEnvFormProblem.Quotes)]
    [InlineData("it's `x`", KeptEnvReader.Any, KeptEnvFormProblem.Quotes)]
    [InlineData("one\r\ntwo", KeptEnvReader.Any, KeptEnvFormProblem.CarriageReturn)]
    [InlineData("a\0b", KeptEnvReader.Any, KeptEnvFormProblem.NotText)]
    public void A_value_with_none_is_named_and_never_written(string value, KeptEnvReader reader, KeptEnvFormProblem problem)
    {
        Assert.False(KeptEnvForm.TryWrite(value, reader, out var written, out var why));
        Assert.Null(written);
        Assert.Equal(problem, why);
        Assert.NotEmpty(KeptEnvFiles.Words(why));
    }

    [Theory]
    [InlineData("a$b", KeptEnvReader.Literal, "'a$b'")]
    [InlineData("a$b", KeptEnvReader.Expanding, @"'a\$b'")]
    [InlineData("a$b", KeptEnvReader.Python, "'a$b'")]
    [InlineData(@"a\\b", KeptEnvReader.Literal, @"'a\\b'")]
    [InlineData(@"C:\", KeptEnvReader.Python, @"'C:\\'")]
    public void Saying_what_reads_the_file_gives_a_form_to_more_values(string value, KeptEnvReader reader, string written)
    {
        Assert.True(KeptEnvForm.TryWrite(value, reader, out var form, out _));
        Assert.Equal(written, form);
    }

    [Fact]
    public void A_file_whose_values_are_the_same_is_written_back_byte_for_byte()
    {
        var bytes = (byte[])[.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(_file)];
        var text = Read(bytes);

        Assert.Equal(bytes, text.With([.. text.Names.Select(name => Line(name, text.Values[name]))], new HashSet<string>(), [], out var left, out _).ToBytes());
        Assert.Empty(left);
    }

    [Fact]
    public void A_changed_value_changes_its_own_line_alone()
    {
        var next = With(_file, [("API_KEY", "new key"), ("PORT", "8080"), ("URL", "https://example.com/"), ("PEM", "one\ntwo"), ("EXTRA", "x y")]);

        Assert.Equal(_file.Replace("'old key'", "'new key'", StringComparison.Ordinal) + "\r\nEXTRA='x y'\r\n", next);
    }

    [Fact]
    public void A_new_line_starts_with_export_where_every_other_does() =>
        Assert.Equal("export A=1\nexport B=2\n", With("export A=1\n", [("A", "1"), ("B", "2")]));

    [Fact]
    public void A_name_the_stage_lacks_keeps_its_place_and_comment_until_it_is_back()
    {
        var text = Read(Encoding.UTF8.GetBytes("A=1\nB=2 # why\nC=3\n"));
        var without = text.With([Line("A", "1"), Line("C", "3")], new HashSet<string> { "B" }, [], out _, out _);

        Assert.Equal("A=1\n# B has no value here (keypaste) # why\nC=3\n", Encoding.UTF8.GetString(without.ToBytes()));
        Assert.Equal("A=1\nB=5 # why\nC=3\n", With(Encoding.UTF8.GetString(without.ToBytes()), [("A", "1"), ("B", "5"), ("C", "3")]));
    }

    [Fact]
    public void A_line_no_other_stage_has_goes_whole() =>
        Assert.Equal("A=1\n", With("A=1\nB=2\n", [("A", "1")]));

    [Fact]
    public void A_comment_holding_a_secret_of_the_stage_left_goes_with_it()
    {
        var text = Read(Encoding.UTF8.GetBytes("# was sk-made-up-1\n# keep me\nA=sk-made-up-1 # sk-made-up-1\n"));
        var next = text.With([Line("A", "other")], new HashSet<string>(), ["sk-made-up-1"], out _, out var removed);

        Assert.Equal("# keep me\nA=other\n", Encoding.UTF8.GetString(next.ToBytes()));
        Assert.Equal(2, removed);
    }

    [Fact]
    public void A_value_with_no_form_leaves_its_line_unless_the_line_says_it_already()
    {
        var kept = Read(Encoding.UTF8.GetBytes("A=\"x$y\"\n")).With([Line("A", "x$y")], new HashSet<string>(), [], out var none, out _);
        var gone = Read(Encoding.UTF8.GetBytes("A=old\n")).With([Line("A", "x$y")], new HashSet<string>(), [], out var left, out _);

        Assert.Equal("A=\"x$y\"\n", Encoding.UTF8.GetString(kept.ToBytes()));
        Assert.Empty(none);
        Assert.Equal("# A has no value here (keypaste)\n", Encoding.UTF8.GetString(gone.ToBytes()));
        Assert.Equal([("A", KeptEnvFormProblem.Dollar)], left);
    }

    [Theory]
    [InlineData("/Users/sam/Library/Mobile Documents/com~apple~CloudDocs/app", "iCloud Drive")]
    [InlineData("/Users/sam/Library/CloudStorage/GoogleDrive-sam@example.com/My Drive/app", "Google Drive")]
    [InlineData("/Users/sam/Library/CloudStorage/OneDrive-Example/app", "OneDrive")]
    [InlineData("/home/sam/Dropbox (Example)/app", "Dropbox")]
    [InlineData("/home/sam/OneDrive - Example/app", "OneDrive")]
    [InlineData("/home/sam/code/dropbox-client/app", null)]
    [InlineData("/home/sam/code/app", null)]
    public void A_folder_a_service_made_is_known_by_its_path(string folder, string? service) => Assert.Equal(service, SyncedFolder.Of(folder));

    private static KeptEnvText Read(byte[] bytes)
    {
        Assert.True(KeptEnvText.TryRead(bytes, out var text, out var problem), problem);
        return text!;
    }

    private static string With(string file, IReadOnlyList<(string Name, string Value)> values) =>
        Encoding.UTF8.GetString(Read(Encoding.UTF8.GetBytes(file)).With([.. values.Select(each => Line(each.Name, each.Value))], new HashSet<string>(), [], out _, out _).ToBytes());

    private static KeptEnvLine Line(string name, string value) =>
        new(name, value, KeptEnvForm.TryWrite(value, KeptEnvReader.Any, out var written, out var problem) ? written : null, problem);
}
