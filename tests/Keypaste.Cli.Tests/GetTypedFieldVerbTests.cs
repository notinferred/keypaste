using System.Text.Json;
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
        var github = new EntryName(string.Empty, "GitHub") { Uuid = vault.EntryUuid(new EntryName(string.Empty, "GitHub")) };
        vault.CreateEntry(
            new VaultEntry { GroupPath = string.Empty, Title = "Linked", Password = FieldReferences.To(github, "password") },
            [
                new FieldWrite("LINKED_CODE", FieldReferences.To(github, "GITHUB_2FA"), Protect: false, FieldType.Reference),
                new FieldWrite("LINKED_KEY", FieldReferences.To(github, "DEPLOY_KEY"), Protect: false, FieldType.Reference),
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

    /// <summary>A text field an earlier build typed File is a Secret, so this terminal is given its value and told that type.</summary>
    [Fact]
    public void A_text_field_stored_as_a_file_is_given_as_a_secret()
    {
        const string text = "SENTINEL-CLI-TYPED-FILE";
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            vault.SetFields(new EntryName(string.Empty, "GitHub"), [new FieldWrite("BUNDLE", text, Protect: true, FieldType.File)]);
            vault.Save();
        }

        _harness.AssertExit(ExitCode.Success, Run("get", "GitHub", "--field", "BUNDLE", "--reveal", "--json"));
        using var given = JsonDocument.Parse(_harness.Out);
        Assert.Equal("secret", given.RootElement.GetProperty("field").GetProperty("type").GetString());
        Assert.Equal(text, given.RootElement.GetProperty("value").GetString());
    }

    /// <summary><c>get --json</c> names the field as <c>{name, type, release}</c>, so a script sees it was given a current code.</summary>
    [Fact]
    public void Get_json_names_a_typed_one_time_code_with_its_type_and_release()
    {
        _harness.AssertExit(ExitCode.Success, Run("get", "GitHub", "--field", "GITHUB_2FA", "--reveal", "--json"));

        using var document = JsonDocument.Parse(_harness.Out);
        var field = document.RootElement.GetProperty("field");
        Assert.Equal(("GITHUB_2FA", "otp", "current-code"), (field.GetProperty("name").GetString(), field.GetProperty("type").GetString(), field.GetProperty("release").GetString()));
        Assert.Equal(_code, document.RootElement.GetProperty("value").GetString());
    }

    /// <summary><c>show --json</c> names every field with its type and what this terminal is given of it.</summary>
    [Fact]
    public void Show_json_names_each_field_with_its_type_and_release()
    {
        _harness.AssertExit(ExitCode.Success, Run("show", "GitHub", "--json"));

        using var document = JsonDocument.Parse(_harness.Out);
        Assert.Equal(
            [
                ("password", "secret", "value"),
                ("GITHUB_2FA", "otp", "current-code"),
                ("DEPLOY_KEY", "private-key", "never"),
                ("REGION", "text", "value"),
            ],
            document.RootElement.GetProperty("fields").EnumerateArray().Select(field =>
                (field.GetProperty("name").GetString(), field.GetProperty("type").GetString(), field.GetProperty("release").GetString())));
    }

    [Theory]
    [InlineData("password", "github-password")]
    [InlineData("LINKED_CODE", _code)]
    public void Get_follows_a_reference_to_its_sources_value_as_the_source_releases_it(string field, string expected)
    {
        _harness.AssertExit(ExitCode.Success, Run("get", "Linked", "--field", field, "--reveal"));

        Assert.Equal(expected + Environment.NewLine, _harness.Out);
        Assert.DoesNotContain(_setupKey, _harness.Out + _harness.Err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Get_json_names_a_reference_with_the_release_its_source_gave()
    {
        _harness.AssertExit(ExitCode.Success, Run("get", "Linked", "--field", "LINKED_CODE", "--reveal", "--json"));

        using var document = JsonDocument.Parse(_harness.Out);
        var field = document.RootElement.GetProperty("field");
        Assert.Equal(("LINKED_CODE", "reference", "current-code"), (field.GetProperty("name").GetString(), field.GetProperty("type").GetString(), field.GetProperty("release").GetString()));
        Assert.Equal(_code, document.RootElement.GetProperty("value").GetString());
    }

    [Fact]
    public void Get_and_show_refuse_a_reference_to_a_private_key_and_never_print_the_reference()
    {
        _harness.AssertExit(ExitCode.UsageError, Run("get", "Linked", "--field", "LINKED_KEY", "--reveal"));

        Assert.Empty(_harness.Out);
        Assert.Contains("reference to GitHub › DEPLOY_KEY, which is a private key", _harness.Err, StringComparison.Ordinal);

        _harness.AssertExit(ExitCode.Success, Run("show", "Linked", "--reveal", "--json"));

        using var document = JsonDocument.Parse(_harness.Out);
        Assert.Equal(
            [("password", "reference", "value"), ("LINKED_CODE", "reference", "current-code"), ("LINKED_KEY", "reference", "never")],
            document.RootElement.GetProperty("fields").EnumerateArray().Select(field =>
                (field.GetProperty("name").GetString(), field.GetProperty("type").GetString(), field.GetProperty("release").GetString())));
        Assert.Contains(_code, _harness.Out, StringComparison.Ordinal);
        Assert.Contains("github-password", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(_privateKey, _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("kp://", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("{REF:", _harness.Out, StringComparison.Ordinal);
    }

    /// <summary>A text naming an item by path alone, as keypaste 1.0.2 kept one, is refused with the reason and never printed.</summary>
    [Fact]
    public void Get_and_show_give_nothing_for_a_reference_without_its_items_ID()
    {
        using (var vault = ClaimedVault.Open(_harness.VaultPath, _master))
        {
            Assert.True(vault.SetFields(new EntryName(string.Empty, "Linked"), [new FieldWrite("BY_PATH", "kp:///GitHub#password")]));
            vault.Save();
        }

        Assert.NotEqual(ExitCode.Success, Run("get", "Linked", "--field", "BY_PATH", "--reveal"));
        Assert.Empty(_harness.Out);
        Assert.Contains("only one that holds its item's ID is followed", _harness.Err, StringComparison.Ordinal);

        _harness.AssertExit(ExitCode.Success, Run("show", "Linked", "--reveal"));
        Assert.DoesNotContain("kp://", _harness.Out, StringComparison.Ordinal);
    }

    private int Run(params string[] args)
    {
        _harness.Prompt.Enqueue(_master);
        return _harness.Run([.. args, "--vault", _harness.VaultPath]);
    }
}
