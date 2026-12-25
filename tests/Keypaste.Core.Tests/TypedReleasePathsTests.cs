using Keypaste.Core.Approval;
using Keypaste.Core.AutoType;
using Keypaste.Core.Online;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A field's type holds on every path no agent rule decides: a run's environment, a <c>kp://</c> reference, a <c>{S:}</c> placeholder,
/// auto-type, a share, the browser's one-time code and a project's export. A one-time code gives its current code, a Private key, a
/// Passkey and a Reference give nothing, and a text field an earlier build typed File gives its value as a Secret does.
/// </summary>
[Trait("Level", "Integration")]
public sealed class TypedReleasePathsTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    // RFC 6238 Appendix B's SHA-1 seed in base32, whose 6-digit code at 1111111109 s is 081804.
    private const string _setupKey = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
    private const string _code = "081804";
    private const string _privateKey = "SENTINEL-PATHS-PRIVATE-KEY";
    private const string _passkey = "SENTINEL-PATHS-PASSKEY";
    private const string _file = "SENTINEL-PATHS-FILE";

    private static readonly EntryName _item = new(string.Empty, "deploy");
    private static readonly DateTimeOffset _at09 = DateTimeOffset.FromUnixTimeSeconds(1111111109);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-typed-paths-").FullName;
    private readonly ManualClock _clock = new(_at09);
    private readonly Vault _vault;

    public TypedReleasePathsTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        _vault.CreateEntry(
            new VaultEntry { GroupPath = _item.GroupPath, Title = _item.Title, Password = "{S:DEPLOY_KEY}", Notes = "{S:REGION}" },
            [
                new FieldWrite("GITHUB_2FA", _setupKey, Protect: true, FieldType.OneTimeCode),
                new FieldWrite("DEPLOY_KEY", _privateKey, Protect: true, FieldType.PrivateKey),
                new FieldWrite("SIGN_IN", _passkey, Protect: true, FieldType.Passkey),
                new FieldWrite("BUNDLE", _file, Protect: true, FieldType.File),
                new FieldWrite("REGION", "eu-west-1", Protect: false, FieldType.Text),
            ],
            ["env:acme:dev"]);
        _vault.Save();
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>A run's environment gets a one-time code's current code, and a project holding a Private key is refused whole, naming it.</summary>
    [Fact]
    public void A_run_gets_a_current_code_and_never_a_private_key()
    {
        var all = EnvResolution.Resolve(_vault, "acme", "dev", _clock);
        var code = EnvResolution.Resolve(_vault, "acme", "dev", ["GITHUB_2FA", "REGION", "BUNDLE"], _clock);

        Assert.Equal(EnvOutcome.Unusable, all.Outcome);
        Assert.Contains(all.Problems, problem => problem.Key == "DEPLOY_KEY" && problem.Reason.Contains("private key", StringComparison.Ordinal));
        Assert.Contains(all.Problems, problem => problem.Key == "SIGN_IN");
        Assert.DoesNotContain(all.Problems, problem => problem.Key == "BUNDLE");
        Assert.Equal(EnvOutcome.Resolved, code.Outcome);
        Assert.Equal(_code, code.Variables.Single(variable => variable.Key == "GITHUB_2FA").Value);
        Assert.Equal(new EnvVariable("BUNDLE", _file), code.Variables.Single(variable => variable.Key == "BUNDLE"));
        Assert.DoesNotContain(code.Variables, variable => variable.Value.Contains(_setupKey, StringComparison.Ordinal));
    }

    /// <summary>A project's export and its <c>.env</c> copy leave out what a run would never get, and give a one-time code's current code.</summary>
    [Fact]
    public void An_export_never_writes_a_private_key_or_a_setup_key()
    {
        var listing = EnvResolution.ListFilled(_vault, "acme", "dev", _clock, out var refused);

        Assert.Equal(_code, listing.Variables.Single(variable => variable.Key == "GITHUB_2FA").Value);
        Assert.DoesNotContain(listing.Variables, variable => variable.Key is "DEPLOY_KEY" or "SIGN_IN");
        Assert.Equal(_file, listing.Variables.Single(variable => variable.Key == "BUNDLE").Value);
        Assert.Equal(["DEPLOY_KEY", "SIGN_IN"], refused.Select(problem => problem.Key).Order(StringComparer.Ordinal));
    }

    /// <summary>A <c>kp://</c> reference to a one-time code gives its current code, and one to a Private key gives nothing.</summary>
    [Fact]
    public void A_reference_follows_its_fields_type()
    {
        Assert.True(EnvReferenceFile.TryParse("A=kp:///deploy#GITHUB_2FA\nB=kp:///deploy#DEPLOY_KEY\n"u8, out var document));
        var both = EnvReferenceResolution.Resolve(_vault, document, _clock);
        Assert.True(EnvReferenceFile.TryParse("A=kp:///deploy#GITHUB_2FA\n"u8, out var codeOnly));
        var code = EnvReferenceResolution.Resolve(_vault, codeOnly, _clock);
        var resolved = both;

        Assert.True(code.Outcome == EnvOutcome.Resolved, $"{code.Outcome}: {string.Join("; ", code.Problems.Select(problem => problem.Reason))}");
        Assert.Equal(_code, Assert.Single(code.Variables).Value);
        Assert.Equal(EnvOutcome.Unusable, resolved.Outcome);
        Assert.Contains(resolved.Problems, problem => problem.Key == "B" && problem.Reason.Contains("private key", StringComparison.Ordinal));
        Assert.DoesNotContain(_privateKey, string.Join(" ", resolved.Problems.Select(problem => problem.Reason)), StringComparison.Ordinal);
    }

    /// <summary>A <c>{S:}</c> placeholder fills from a field released as its value, and is refused for one that never leaves as stored.</summary>
    [Fact]
    public void A_placeholder_fills_only_from_a_field_released_as_its_value()
    {
        var notes = _vault.FillPlaceholders(_item, "{S:REGION}");
        var password = _vault.FillPlaceholders(_item, "{S:DEPLOY_KEY}");
        var code = _vault.FillPlaceholders(_item, "{S:GITHUB_2FA}");

        Assert.Equal("eu-west-1", notes!.Value);
        Assert.Null(password!.Value);
        Assert.Null(code!.Value);
        var source = new VaultCredentialSource(() => _vault, _clock);
        Assert.False(source.TryRead(_item, "password", ReleaseForm.Value, out _, out var failure, out _));
        Assert.Equal(CredentialFailure.Unfilled, failure);
    }

    /// <summary>Auto-type types a one-time code's current code for its <c>{S:}</c>, and refuses a sequence naming a Private key.</summary>
    [Fact]
    public void Auto_type_types_a_current_code_and_never_a_private_key()
    {
        using var code = Plan("{S:GITHUB_2FA}");
        using var key = Plan("{S:DEPLOY_KEY}");

        Assert.Null(code.Refusal);
        Assert.Equal(_code, Assert.IsType<AutoTypeCode>(Assert.Single(code.Steps)).Code(_clock));
        Assert.Contains("private key, which keypaste never types", key.Refusal, StringComparison.Ordinal);
        Assert.Empty(key.Steps);
    }

    /// <summary>A share seals neither a one-time code nor a Private key, and a whole item's share leaves them out.</summary>
    [Fact]
    public void A_share_never_seals_a_setup_key_or_a_private_key()
    {
        Assert.Contains("one-time code", ShareService.Unshareable(_vault, _item, ShareContents.OfWord("GITHUB_2FA")), StringComparison.Ordinal);
        Assert.Contains("private key", ShareService.Unshareable(_vault, _item, ShareContents.OfWord("DEPLOY_KEY")), StringComparison.Ordinal);
        Assert.Null(ShareService.Unshareable(_vault, _item, ShareContents.OfWord("BUNDLE")));
        Assert.Null(ShareService.Unshareable(_vault, _item, ShareContents.OfWord("REGION")));
    }

    /// <summary>The browser's one-time code comes from a field typed One-time code under any name, as its current code.</summary>
    [Fact]
    public void The_items_one_time_code_is_read_from_a_typed_field()
    {
        using var spec = _vault.ReadTotp(_item, out var refusal);

        Assert.Null(refusal);
        Assert.Equal(_code, spec!.Code(_at09).Value);
    }

    /// <summary>The person's own terminal gets a one-time code's current code and nothing of a Private key without a rule naming it.</summary>
    [Fact]
    public void A_terminal_gets_a_current_code_and_nothing_of_a_private_key()
    {
        var path = Path.Combine(_directory, "vault.kdbx");

        Assert.Equal(ReleaseForm.CurrentCode, FieldRelease.ForTerminal(_vault, _directory, path, _vault.TypeOfCustom(_item, "GITHUB_2FA")));
        Assert.Equal(ReleaseForm.Never, FieldRelease.ForTerminal(_vault, _directory, path, _vault.TypeOfCustom(_item, "DEPLOY_KEY")));
        Assert.Equal(ReleaseForm.Value, FieldRelease.ForTerminal(_vault, _directory, path, _vault.TypeOfCustom(_item, "REGION")));
        Assert.True(FieldRelease.TryGive(FieldType.OneTimeCode, "GITHUB_2FA", _setupKey, _at09, out var given, out _));
        Assert.Equal(_code, given);
        Assert.False(FieldRelease.TryGive(FieldType.PrivateKey, "DEPLOY_KEY", _privateKey, _at09, out _, out var refusal));
        Assert.Contains("never releases", refusal, StringComparison.Ordinal);
    }

    private static AutoTypePlan Plan(string sequence)
    {
        Dictionary<string, (string Value, FieldType Type)> fields = new(StringComparer.Ordinal)
        {
            ["GITHUB_2FA"] = (_setupKey, FieldType.OneTimeCode),
            ["DEPLOY_KEY"] = (_privateKey, FieldType.PrivateKey),
        };

        var item = new AutoTypeItem(
            fields.ContainsKey,
            name => fields.TryGetValue(name, out var held) ? held.Value : null,
            value => PlaceholderFill.Filled(value, [value]),
            (out string? refusal) =>
            {
                refusal = null;
                return null;
            },
            name => fields[name].Type,
            _ => null);

        return AutoTypePlan.Resolve(new AutoTypeSettings(true, false, sequence, [], [new GroupAutoType(null, string.Empty)], true, true, null), string.Empty, _at09, item, WindowPattern.Timeout);
    }
}
