using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>A text field called <c>attachment</c> is no attachment: a terminal gives it as its own type releases it, beside a real attachment or not.</summary>
[Trait("Level", "Integration")]
public sealed class FieldNamedAttachmentTests : IDisposable
{
    private const string _master = "named-attachment-master";

    // RFC 6238 Appendix B's SHA-1 seed in base32, whose 6-digit code at 59 s is 287082.
    private const string _setupKey = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private const string _code = "287082";
    private const string _privateKey = "SENTINEL-NAMED-ATTACHMENT-KEY";
    private const string _secret = "SENTINEL-NAMED-ATTACHMENT-SECRET";
    private static readonly byte[] _file = "SENTINEL-NAMED-ATTACHMENT-FILE"u8.ToArray();

    private readonly CliHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Theory]
    [InlineData("attachment", false)]
    [InlineData("attachment", true)]
    [InlineData("totp", false)]
    [InlineData("deploy", false)]
    public void A_private_key_is_never_printed(string field, bool attached)
    {
        Seed(field, FieldType.PrivateKey, _privateKey, attached);

        Run("get", "GitHub", "--field", field, "--reveal");
        _harness.AssertExit(ExitCode.Success, Run("show", "GitHub", "--reveal", "--json"));

        Assert.DoesNotContain(_privateKey, _harness.Out + _harness.Err, StringComparison.Ordinal);
        Assert.Contains("\"private-key\"", _harness.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_one_time_code_gives_its_current_code_and_never_its_setup_key(bool attached)
    {
        Seed("attachment", FieldType.OneTimeCode, _setupKey, attached);

        _harness.AssertExit(ExitCode.Success, Run("get", "GitHub", "--field", "attachment", "--reveal"));
        Assert.Equal(_code + Environment.NewLine, _harness.Out);
        _harness.AssertExit(ExitCode.Success, Run("show", "GitHub", "--reveal", "--json"));

        Assert.DoesNotContain(_setupKey, _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void The_field_and_an_attachment_called_the_same_are_each_given_as_themselves()
    {
        Seed("attachment", FieldType.Secret, _secret, attached: true);
        var saved = Path.Combine(Path.GetDirectoryName(_harness.VaultPath)!, "saved.bin");

        _harness.AssertExit(ExitCode.Success, Run("get", "GitHub", "--field", "attachment", "--reveal"));
        Assert.Equal(_secret + Environment.NewLine, _harness.Out);
        _harness.AssertExit(ExitCode.Success, Run("get", "GitHub", "--attachment", "attachment", "-o", saved));

        Assert.Equal(_file, File.ReadAllBytes(saved));
    }

    private void Seed(string field, FieldType type, string value, bool attached)
    {
        _harness.SeedVault(_master);
        _harness.Clock.Now = DateTimeOffset.FromUnixTimeSeconds(59);
        var item = new EntryName(string.Empty, "GitHub");
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        vault.CreateEntry(new VaultEntry { GroupPath = item.GroupPath, Title = item.Title, Password = "p" }, [new FieldWrite(field, value, Protect: true, type)], []);

        if (attached)
        {
            Assert.True(vault.AddAttachment(item, "attachment", new MemoryStream(_file), out _));
        }

        vault.Save();
        _harness.Prompt.PromptsSeen.Clear();
    }

    private int Run(params string[] args)
    {
        _harness.Prompt.Enqueue(_master);
        return _harness.Run([.. args, "--vault", _harness.VaultPath]);
    }
}
