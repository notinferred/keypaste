using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A <c>.env.keypaste</c>'s seal (T-31): the MAC covers the format version, key ID, project ID and every other line after line
/// endings are normalised; nothing but those three values is read before it holds; and every ambiguous or hostile shape is refused
/// rather than read in some way.
/// </summary>
[Trait("Level", "Unit")]
public sealed class EnvSealTests
{
    private const string _projectId = "p4qz9kab";
    private const string _keyId = "k7f3amnb";

    private static readonly byte[] _key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    [Fact]
    public void A_written_file_reads_back_with_its_project_and_key_and_verifies()
    {
        var text = Write("DB=kp://myapp/DATABASE_URL?id=vr91aksx", "LOG_LEVEL=debug");

        Assert.StartsWith("[myapp id=p4qz9kab]\n", text, StringComparison.Ordinal);
        Assert.Matches(@"\n# keypaste-seal: 1 k7f3amnb [A-Za-z0-9_-]{43}\n$", text);

        var verified = Verified(text);
        Assert.Equal(_projectId, verified.ProjectId);
        Assert.Equal(_keyId, verified.KeyId);
        Assert.Equal(["DB", "LOG_LEVEL"], verified.Document.Lines.Select(line => line.Name));
        Assert.Equal(new StageFreeReference("myapp", "DATABASE_URL", "vr91aksx"), verified.Document.Lines[0].Reference);
        Assert.Equal("debug", verified.Document.Lines[1].Literal);
    }

    [Fact]
    public void The_mac_is_hmac_sha256_over_the_domain_version_key_id_project_id_and_each_covered_line()
    {
        var text = Write("A=1");
        var expected = Convert.ToBase64String(HMACSHA256.HashData(
                _key,
                Encoding.UTF8.GetBytes("keypaste-env-seal\n1\nk7f3amnb\np4qz9kab\n[myapp id=p4qz9kab]\nA=1\n")))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.EndsWith($"# keypaste-seal: 1 {_keyId} {expected}\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_header_alone_verifies_and_holds_no_line()
    {
        var verified = Verified(Write());

        Assert.Empty(verified.Document.Lines);
        Assert.Equal("[myapp id=p4qz9kab]", verified.ShownText);
    }

    [Theory]
    [InlineData("crlf")]
    [InlineData("cr")]
    [InlineData("bom")]
    [InlineData("trailing-blank-lines")]
    [InlineData("no-final-newline")]
    public void Line_endings_a_leading_bom_and_trailing_blank_lines_keep_the_seal(string variant)
    {
        var text = Write("A=1", "B=two words");
        var changed = variant switch
        {
            "crlf" => text.Replace("\n", "\r\n", StringComparison.Ordinal),
            "cr" => text.Replace('\n', '\r'),
            "bom" => "﻿" + text,
            "trailing-blank-lines" => text + "\n \n\t\n\n",
            _ => text.TrimEnd('\n'),
        };

        Assert.Equal(EnvSealCheck.Verified, Check(Encoding.UTF8.GetBytes(changed), out _));
    }

    [Fact]
    public void A_mix_of_line_endings_in_one_file_is_normalised_and_still_verifies()
    {
        var text = Write("A=1", "B=2", "C=3");
        var lines = text.Split('\n');
        var mixed = $"{lines[0]}\r\n{lines[1]}\r{lines[2]}\n{lines[3]}\r\n{lines[4]}\n";

        Assert.Equal(EnvSealCheck.Verified, Check(Encoding.UTF8.GetBytes(mixed), out _));
    }

    [Theory]
    [InlineData("A=1", "A=2")]
    [InlineData("A=1", "A=1 ")]
    [InlineData("A=1", " A=1")]
    [InlineData("A=1\n", "A=1\n\n")]
    [InlineData("[myapp id=p4qz9kab]", "[other id=p4qz9kab]")]
    public void Any_change_to_a_covered_line_breaks_the_seal(string from, string to)
    {
        var text = Write("A=1", "B=2");
        var changed = text.Replace(from, to, StringComparison.Ordinal);
        Assert.NotEqual(text, changed);

        Assert.Equal(EnvSealCheck.Broken, Check(Encoding.UTF8.GetBytes(changed), out var problem));
        Assert.Equal("it changed after it was sealed", problem);
    }

    [Fact]
    public void Another_project_id_in_the_header_breaks_the_seal_since_the_id_is_covered()
    {
        var changed = Write("A=1").Replace("id=p4qz9kab]", "id=zzzz9kab]", StringComparison.Ordinal);

        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(changed), out var file, out _));
        Assert.Equal("zzzz9kab", file!.ProjectId);
        Assert.Equal(EnvSealCheck.Broken, file.TryVerify(_key, _keyId, out var verified, out _));
        Assert.Null(verified);
    }

    [Fact]
    public void A_seal_under_an_earlier_key_asks_to_be_sealed_again_and_another_key_id_never_verifies()
    {
        var text = Write("A=1");

        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(text), out var file, out _));
        Assert.Equal(EnvSealCheck.OtherKey, file!.TryVerify(_key, "newkey99", out _, out _));

        var renamed = text.Replace($" {_keyId} ", " newkey99 ", StringComparison.Ordinal);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(renamed), out file, out _));
        Assert.Equal(EnvSealCheck.Broken, file!.TryVerify(_key, "newkey99", out _, out _));
    }

    [Fact]
    public void A_file_with_a_header_and_no_seal_line_is_read_unsealed_and_never_verifies()
    {
        var bytes = Encoding.UTF8.GetBytes("[myapp id=p4qz9kab]\nA=kp://myapp/A\n");

        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(bytes, out var file, out _));
        Assert.False(file!.IsSealed);
        Assert.Equal(EnvSealCheck.Unsealed, file.TryVerify(_key, _keyId, out var verified, out _));
        Assert.Null(verified);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("01")]
    [InlineData("1.0")]
    [InlineData("")]
    public void A_format_version_other_than_1_is_refused_and_never_read_another_way(string version)
    {
        var text = Write("A=1").Replace("# keypaste-seal: 1 ", $"# keypaste-seal: {version} ", StringComparison.Ordinal);

        Assert.Equal(SealedEnvFileRead.Refused, SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(text), out var file, out var problem));
        Assert.Null(file);
        Assert.NotEmpty(problem);
    }

    public static TheoryData<string, string> Hostile => new()
    {
        { "second header", "[myapp id=p4qz9kab]\nA=1\n[other id=zzzz9kab]\n# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n" },
        { "header-shaped line", "[myapp id=p4qz9kab]\n  [anything]  \n# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n" },
        { "seal mid-file", "[myapp id=p4qz9kab]\n# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\nA=1\n# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n" },
        { "lines after the seal", "[myapp id=p4qz9kab]\nA=1\n# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\nB=2\n" },
        { "indented seal mid-file", "[myapp id=p4qz9kab]\n\t# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\nA=1\n" },
        { "header not first", "# comment\n[myapp id=p4qz9kab]\nA=1\n" },
        { "header without id", "[myapp]\nA=1\n" },
        { "header with a bad id", "[myapp id=NOT-AN-ID]\nA=1\n" },
        { "seal without a header", "A=1\n# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n" },
        { "seal with a short mac", "[myapp id=p4qz9kab]\nA=1\n# keypaste-seal: 1 k7f3amnb AAAA\n" },
        { "seal with an extra field", "[myapp id=p4qz9kab]\nA=1\n# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA extra\n" },
        { "seal with a trailing space", "[myapp id=p4qz9kab]\nA=1\n# keypaste-seal: 1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA \n" },
        { "seal without its space", "[myapp id=p4qz9kab]\nA=1\n# keypaste-seal:1 k7f3amnb AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n" },
        { "NUL", "[myapp id=p4qz9kab]\nA=1\0\n" },
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public void A_hostile_shape_is_refused_before_anything_is_verified(string name, string text)
    {
        Assert.True(
            SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(text), out var file, out var problem) == SealedEnvFileRead.Refused,
            $"{name}: expected a refusal, got {(file is null ? problem : "a file")}");
        Assert.Null(file);
        Assert.DoesNotContain("A=1", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Bytes_that_are_not_utf8_are_refused()
    {
        byte[] bytes = [.. Encoding.UTF8.GetBytes("[myapp id=p4qz9kab]\nA="), 0xC3, 0x28, (byte)'\n'];

        Assert.Equal(SealedEnvFileRead.Refused, SealedEnvFile.TryRead(bytes, out _, out var problem));
        Assert.Equal("the file is not valid UTF-8 text", problem);
    }

    [Fact]
    public void A_utf16_file_is_refused_rather_than_decoded()
    {
        byte[] bytes = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Write("A=1"))];

        Assert.Equal(SealedEnvFileRead.Refused, SealedEnvFile.TryRead(bytes, out _, out _));
    }

    [Fact]
    public void A_file_larger_than_a_dotenv_can_be_is_refused()
    {
        var bytes = new byte[DotEnv.MaximumBytes + 1];
        bytes.AsSpan().Fill((byte)'#');

        Assert.Equal(SealedEnvFileRead.Refused, SealedEnvFile.TryRead(bytes, out _, out var problem));
        Assert.Contains("larger than 1024 KiB", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_written_before_the_sealed_format_reads_as_having_no_header()
    {
        var bytes = Encoding.UTF8.GetBytes("# keypaste references: safe to commit\nA=kp://myapp/dev/A\n");

        Assert.Equal(SealedEnvFileRead.NoHeader, SealedEnvFile.TryRead(bytes, out var file, out _));
        Assert.Null(file);
    }

    [Fact]
    public void Nothing_under_the_header_is_read_until_the_seal_holds()
    {
        // A body no reader accepts, naming a stage, an item and another project: the frame still reads, the seal is checked first,
        // and a seal that does not hold refuses it as changed rather than as unusable.
        var body = "NOT A LINE\nX=kp://other/prod/KEY\nY=kp:///work/github#password\n";
        var bytes = Encoding.UTF8.GetBytes($"[myapp id=p4qz9kab]\n{body}# keypaste-seal: 1 {_keyId} {new string('A', 43)}\n");

        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(bytes, out var file, out _));
        Assert.Equal(EnvSealCheck.Broken, file!.TryVerify(_key, _keyId, out var verified, out _));
        Assert.Null(verified);
    }

    [Fact]
    public void A_sealed_file_exposes_only_its_project_id_key_id_and_text_to_show_before_it_verifies()
    {
        string[] allowed = [nameof(SealedEnvFile.ProjectId), nameof(SealedEnvFile.ProjectHint), nameof(SealedEnvFile.KeyId), nameof(SealedEnvFile.IsSealed), nameof(SealedEnvFile.ShownText), nameof(SealedEnvFile.SealLine)];
        var properties = typeof(SealedEnvFile).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(property => property.Name).Order(StringComparer.Ordinal);

        Assert.Equal(allowed.Order(StringComparer.Ordinal), properties);
        Assert.All(typeof(SealedEnvFile).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).Where(method => method.DeclaringType == typeof(SealedEnvFile)), method =>
            Assert.DoesNotContain(method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType), type =>
                type == typeof(EnvReferenceDocument) || type == typeof(ReferenceLine) || type == typeof(KpReference)));

        // Only TryVerify makes a verified file.
        Assert.DoesNotContain(typeof(VerifiedEnvFile).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance), constructor => !constructor.IsPrivate);
    }

    [Theory]
    [InlineData("A=kp://myapp/staging/A", "names the stage 'staging'")]
    [InlineData("A=kp:///work/github#password", "names a vault item")]
    [InlineData("NOT A LINE", "expected KEY=value")]
    public void A_sealed_line_keypaste_cannot_use_is_refused_once_the_seal_holds(string line, string expected)
    {
        Assert.Equal(EnvSealCheck.Unusable, Check(Encoding.UTF8.GetBytes(Write(line)), out var problem));
        Assert.Contains(expected, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Resealing_an_edited_file_keeps_its_lines_and_makes_it_verify()
    {
        var edited = Write("A=1").Replace("A=1", "A=1\r\nB=2", StringComparison.Ordinal);
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(Encoding.UTF8.GetBytes(edited), out var file, out _));
        Assert.Equal(EnvSealCheck.Broken, file!.TryVerify(_key, _keyId, out _, out _));

        var resealed = file.Resealed(_key, _keyId);

        Assert.Equal(["A", "B"], Verified(resealed).Document.Lines.Select(line => line.Name));
    }

    private static string Write(params string[] lines) => SealedEnvFile.Write(_key, _keyId, "myapp", _projectId, lines);

    private static VerifiedEnvFile Verified(string text)
    {
        Assert.Equal(EnvSealCheck.Verified, Check(Encoding.UTF8.GetBytes(text), out var problem, out var verified));
        Assert.True(problem.Length == 0, problem);
        return verified!;
    }

    private static EnvSealCheck Check(byte[] bytes, out string problem) => Check(bytes, out problem, out _);

    private static EnvSealCheck Check(byte[] bytes, out string problem, out VerifiedEnvFile? verified)
    {
        Assert.Equal(SealedEnvFileRead.Read, SealedEnvFile.TryRead(bytes, out var file, out problem));
        return file!.TryVerify(_key, _keyId, out verified, out problem);
    }
}
