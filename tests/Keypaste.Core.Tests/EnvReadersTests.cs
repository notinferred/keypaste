using System.Text;
using System.Text.Json;
using Keypaste.Core.Processes;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What the programs people's apps read a <c>.env</c> with make of a file keypaste's own writer made: exactly the value, for every form
/// <see cref="KeptEnvForm"/> gives, and the lines around it too.
/// </summary>
/// <remarks><c>scripts/verify-env-readers.sh</c> installs the readers and names their folder in <c>KEYPASTE_ENV_READERS</c>; without it the test is skipped.</remarks>
[Trait("Level", "Process")]
public sealed class EnvReadersTests
{
    private static readonly string[] _literal = ["dotenv", "node", "ruby-dotenv", "godotenv", "docker-compose", "bash"];
    private static readonly string[] _expanding = ["dotenv-expand", "vite", "next"];
    private static readonly string[] _python = ["python-dotenv"];

    private static readonly string[] _values =
    [
        "", "abc123", "postgres://u:p@h:5432/d?x=1&y=2", "two words", "  pad  ", "hunter2#42", "a #b", "#ff0000", "it's", "it's #1", "say \"hi\"", "\"a", "'a",
        "it's \"x\"", "a`b", "it's `x`", @"C:\new\table", @"a\nb", @"abc\", @"\\srv\x", @"a\\nb", @"it's\d", @"it's\n", "\"x\"\\d",
        "pa$word1", "a${HOME_X}c", "a $ b", "cost$", "pa$$word", "pa$1x", "a$(echo x)", "it's$word", "it's $(echo x)", "$word", "a$.b$/c", "$2b$10$N9qo8uLOickgx2ZMRZoMyeIjZAgcfl7p92ldGxad68LJZdL17lhWy", @"a\$b", @"a\${b}",
        "-----BEGIN K-----\nAbC+/=\nx y\n-----END K-----", "-----BEGIN K-----\nAbC+/=\n-----END K-----\n", "it's\ntwo", "say \"x\"\ntwo", "a\n#b\nC=d", "a$b\nc", "a\\nb\nc", "a`b\nc",
        "a\rb", "a\r\nb", "a\tb", "h\u00e9 \u2603", "k\U0001F511y", "{\"a\":\"b\",\"n\":1}", "{\"a\":\"it's\"}", "a!b*c?d", "a;b|c&d<e>", "~/x", "a=b==", "a: b",
        "\u00a0a\u00a0", "50%s", "(a)[b]{c}", "a,b;c", "@x", "-x", "export X", "^a^", "true", "null", "007",
        "it's$!x", "it's $$ x", "it's$#1", "it's$?", "it's$*", "it's$@x", "it's$-x", "it's$", "it's a!b", "it's !!", @"a\$!", @"cost\$", @"a\$ b", "$!", "pw$$", "a$-b", "$$", "$", "a$&b", "a$`b", "a$'b",
        "a\u0085b", "a\u2028b", "a\vb", "a\fb", "\uFEFFx", "x\uFEFF", "\n", "\n\nx", "x\n", "a\u0001b", "a\u007fb", "a\u001bb", "it's\u0001", "''", "it's\n\nKEY=2", "'\n#", "a\\\nb", "e\u0301",
        "it's\ttab", "#", " #", "=", "=a", "a =b", "%VAR%", "!!", "a\u3000b", "\u3000", " ", "\t", "\\'", "`", "``", "\"", "\"\"", "\\\"", "it's\\", "{{x}}", "a\nexport B=1",
        new string('x', 100_000), string.Concat(Enumerable.Repeat("h\u00e9 #", 20_000)), string.Concat(Enumerable.Repeat("line of text=\n", 5_000)),
    ];

    [Fact]
    public void Every_reader_gets_exactly_the_value_keypaste_wrote()
    {
        var readers = Environment.GetEnvironmentVariable("KEYPASTE_ENV_READERS");
        Assert.SkipWhen(string.IsNullOrEmpty(readers), "scripts/verify-env-readers.sh didn't install the readers");
        var directory = Directory.CreateTempSubdirectory("keypaste-env-readers-").FullName;

        try
        {
            var cases = Path.Combine(directory, "cases");
            Dictionary<string, (string Value, string[] Readers)> written = [];

            foreach (var reader in Enum.GetValues<KeptEnvReader>())
            {
                foreach (var value in _values.Where(value => KeptEnvForm.TryWrite(value, reader, out _, out _)))
                {
                    foreach (var before in Files())
                    {
                        var name = $"{written.Count}";

                        // A shell takes a Windows line ending as part of the value, whoever wrote the line.
                        written.Add(name, (value, before.Contains('\r', StringComparison.Ordinal) ? [.. ReadersOf(reader).Except(["bash"])] : ReadersOf(reader)));
                        Directory.CreateDirectory(Path.Combine(cases, name));
                        File.WriteAllBytes(Path.Combine(cases, name, ".env"), With(before, value, reader));
                    }
                }
            }

            // What the rule keeps out: were each reader to read it, the rule would be stricter than it need be and this test would prove nothing.
            Directory.CreateDirectory(Path.Combine(cases, "misread"));
            File.WriteAllText(Path.Combine(cases, "misread", ".env"), "BEFORE=1\nKEY='pa$word1'\nAFTER=2\n");

            var run = new SystemProcessRunner().Run(Environment.GetEnvironmentVariable("KEYPASTE_ENV_BASH")!, [readers + "/read.sh", cases.Replace('\\', '/'), directory.Replace('\\', '/')], null, new UTF8Encoding(false), TimeSpan.FromMinutes(5));
            Assert.True(run.Succeeded, run.StandardError);
            var read = Directory.GetFiles(directory, "*.json")
                .SelectMany(file => JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string?[]>>>(File.ReadAllText(file))!)
                .ToDictionary();

            Assert.Equal(ReadersOf(KeptEnvReader.Any).Order(StringComparer.Ordinal), read.Keys.Order(StringComparer.Ordinal));
            Assert.All(_expanding, reader => Assert.NotEqual("pa$word1", read[reader]["misread"].ElementAtOrDefault(1)));
            List<string> wrong = [.. written
                .SelectMany(each => each.Value.Readers.Where(reader => !read[reader][each.Key].SequenceEqual(["1", each.Value.Value, "2"]))
                    .Select(reader => $"{reader} read {Short(JsonSerializer.Serialize(read[reader][each.Key]))} from {Short(JsonSerializer.Serialize(File.ReadAllText(Path.Combine(cases, each.Key, ".env"))))}"))];
            Assert.True(wrong.Count == 0, string.Join("\n", wrong.Distinct()));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string Short(string text) => text.Length > 160 ? text[..160] + "…" : text;

    private static string[] ReadersOf(KeptEnvReader reader) => reader switch
    {
        KeptEnvReader.Literal => _literal,
        KeptEnvReader.Expanding => _expanding,
        KeptEnvReader.Python => _python,
        KeptEnvReader.LiteralAndPython => [.. _literal, .. _python],
        _ => [.. _literal, .. _expanding, .. _python],
    };

    /// <summary>The files a value is written into: one keypaste makes, one with export, Windows line endings and a comment behind it, and one it is added to.</summary>
    private static IEnumerable<string> Files() =>
        ["", "# mine\r\nexport BEFORE=1\r\n\r\nexport KEY=old # why\r\nexport AFTER=2\r\n", "BEFORE=1\nAFTER=2"];

    private static byte[] With(string before, string value, KeptEnvReader reader)
    {
        Assert.True(KeptEnvText.TryRead(Encoding.UTF8.GetBytes(before), out var text, out var problem), problem);
        return text!.With(
            [.. new[] { ("BEFORE", "1"), ("KEY", value), ("AFTER", "2") }.Select(each => new KeptEnvLine(
                each.Item1, each.Item2, KeptEnvForm.TryWrite(each.Item2, reader, out var form, out var none) ? form : null, none))],
            reader, [], out _, out _).ToBytes();
    }
}
