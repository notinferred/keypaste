using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>keypaste get --field</c> and <c>keypaste show --reveal</c> give a custom field as its type releases it: a field typed One-time code
/// under any name its current code, never its setup key, and a Private key nothing.
/// </summary>
[Trait("Level", "Integration")]
public sealed class GetTypedFieldVerbTests : IDisposable
{
    private const string _master = "get-typed-master";

    // RFC 6238 Appendix B's SHA-1 seed in base32, whose 6-digit code at 59 s is 287082.
    private const string _setupKey = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private const string _code = "287082";
    private const string _privateKey = "SENTINEL-CLI-PRIVATE-KEY";

    private readonly CliHarness _harness = new();

    public GetTypedFieldVerbTests()
    {
        _harness.SeedVault(_master);
        _harness.Clock.Now = DateTimeOffset.FromUnixTimeSeconds(59);

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        vault.CreateEntry(
            new VaultEntry { GroupPath = string.Empty, Title = "GitHub", Password = "github-password" },
            [
                new FieldWrite("GITHUB_2FA", _setupKey, Protect: true, FieldType.OneTimeCode),
                new FieldWrite("DEPLOY_KEY", _privateKey, Protect: true, FieldType.PrivateKey),
                new FieldWrite("REGION", "eu-west-1", Protect: false, FieldType.Text),
            ],
            []);
        vault.Save();

        _harness.Prompt.PromptsSeen.Clear();
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void Get_gives_a_typed_one_time_codes_current_code_and_never_its_setup_key()
    {
        _harness.AssertExit(ExitCode.Success, Run("get", "GitHub", "--field", "GITHUB_2FA", "--reveal"));

        Assert.Equal(_code + Environment.NewLine, _harness.Out);
        Assert.DoesNotContain(_setupKey, _harness.Out + _harness.Err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Get_refuses_a_private_key_and_prints_nothing_of_it()
    {
        _harness.AssertExit(ExitCode.UsageError, Run("get", "GitHub", "--field", "DEPLOY_KEY", "--reveal"));

        Assert.Empty(_harness.Out);
        Assert.Contains("private key, which keypaste never releases as stored", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_privateKey, _harness.Err, StringComparison.Ordinal);
        Assert.Equal(0, _harness.Clipboard.SetCount);
    }

    [Fact]
    public void Show_reveal_gives_a_current_code_and_nothing_of_a_private_key()
    {
        _harness.AssertExit(ExitCode.Success, Run("show", "GitHub", "--reveal", "--json"));

        Assert.Contains(_code, _harness.Out, StringComparison.Ordinal);
        Assert.Contains("eu-west-1", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(_setupKey, _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(_privateKey, _harness.Out, StringComparison.Ordinal);
    }

    private int Run(params string[] args)
    {
        _harness.Prompt.Enqueue(_master);
        return _harness.Run([.. args, "--vault", _harness.VaultPath]);
    }
}
