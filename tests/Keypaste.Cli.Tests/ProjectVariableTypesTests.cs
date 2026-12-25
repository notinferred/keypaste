using Keypaste.Core;
using Keypaste.Core.Projects;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// A project variable's type at the command level: the form <c>project export --reveal</c> writes each type in,
/// <c>project set --type</c>, and the types and links <c>project import</c> gives, from a file or an item's <c>.env</c> text.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ProjectVariableTypesTests
{
    private const string _master = "types-master-pw";

    // RFC 6238's test key in base32, a setup key no export may ever carry.
    private const string _seed = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private const string _stripe = "sk_live_link-sentinel-51Hq";

    private static readonly EntryName _typed = new("env/dev", "Typed");

    /// <summary>A vault whose project <c>dev</c> holds, on one tagged item, a field of each type keypaste releases.</summary>
    private static CliHarness Typed(params FieldEdit[] extra)
    {
        var harness = new CliHarness();
        harness.SeedVault(_master);

        using (var vault = ClaimedVault.Open(harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = _typed.GroupPath, Title = _typed.Title });
            Assert.True(vault.AddTag(_typed, "env:dev"));

            // A value takes its type's form only once its key is marked "not secret".
            foreach (var key in new[] { "API_HOST", "FEATURE_ON", "FEATURE_OFF", "LAUNCH_DATE", "OWNER_EMAIL", "RELEASE", "HELD_BACK" })
            {
                NotSecretKeys.Mark(vault, "dev", key);
            }

            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_typed, new ItemEdit
            {
                Fields =
                [
                    new FieldEdit(null, "API_HOST", "api.example.com", Protect: false, FieldType.Url),
                    new FieldEdit(null, "API_TOKEN", "tok-types-sentinel", Protect: true, FieldType.Secret),
                    new FieldEdit(null, "FEATURE_ON", "True", Protect: false, FieldType.Checkbox),
                    new FieldEdit(null, "FEATURE_OFF", "no", Protect: false, FieldType.Checkbox),
                    new FieldEdit(null, "LAUNCH_DATE", "2026-12-14", Protect: false, FieldType.Date),
                    new FieldEdit(null, "MOTD", "first line\nsecond line", Protect: true, FieldType.Note),
                    new FieldEdit(null, "OWNER_EMAIL", "ops@example.com", Protect: false, FieldType.Email),
                    new FieldEdit(null, "RELEASE", "v1.1.0", Protect: false, FieldType.Text),
                    new FieldEdit(null, "GITHUB_2FA", _seed, Protect: true, FieldType.OneTimeCode),
                    .. extra,
                ],
            }).Outcome);
            vault.Save();
        }

        return harness;
    }

    [Fact]
    public void Export_GivesEachTypeInItsEnvironmentForm_AndAOneTimeCodeAsItsCurrentCodeNeverItsSetupKey()
    {
        using var harness = Typed();
        var before = harness.Clock.GetUtcNow();

        harness.Prompt.Enqueue(_master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "export", "dev", "--reveal", "--stdout", "--vault", harness.VaultPath));

        var after = harness.Clock.GetUtcNow();
        var environment = harness.Exported();
        Assert.Equal("api.example.com", environment["API_HOST"]);
        Assert.Equal("tok-types-sentinel", environment["API_TOKEN"]);
        Assert.Equal("true", environment["FEATURE_ON"]);
        Assert.Equal("false", environment["FEATURE_OFF"]);
        Assert.Equal("2026-12-14", environment["LAUNCH_DATE"]);
        Assert.Equal("first line\nsecond line", environment["MOTD"]);
        Assert.Equal("ops@example.com", environment["OWNER_EMAIL"]);
        Assert.Equal("v1.1.0", environment["RELEASE"]);
        Assert.Contains(environment["GITHUB_2FA"], new[] { CodeAt(before), CodeAt(after) });
        Assert.DoesNotContain(environment.Values, value => value.Contains(_seed, StringComparison.Ordinal));
        Assert.DoesNotContain(_seed, harness.Out + harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A variable linked to a Checkbox or Date gets its source's environment form, and an empty Checkbox stays empty, as every path gives it.</summary>
    [Fact]
    public void Export_GivesALinkedVariableItsSourcesForm_AndAnEmptyCheckboxStaysEmpty()
    {
        using var harness = new CliHarness();
        harness.SeedVault(_master);
        var flags = new EntryName("settings", "Flags");

        using (var vault = ClaimedVault.Open(harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = flags.GroupPath, Title = flags.Title });
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(flags, new ItemEdit { Fields = [new FieldEdit(null, "Beta", "TRUE", Protect: false, FieldType.Checkbox)] }).Outcome);
            var source = FieldReferences.To(flags with { Uuid = vault.EntryUuid(flags) }, "Beta");
            vault.AddEntry(new VaultEntry { GroupPath = _typed.GroupPath, Title = _typed.Title });
            Assert.True(vault.AddTag(_typed, "env:dev"));
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_typed, new ItemEdit
            {
                Fields =
                [
                    new FieldEdit(null, "BETA", source, Protect: false, FieldType.Reference),
                    new FieldEdit(null, "UNSET_FLAG", string.Empty, Protect: false, FieldType.Checkbox),
                ],
            }).Outcome);
            vault.Save();
        }

        harness.Prompt.Enqueue(_master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "export", "dev", "--reveal", "--stdout", "--vault", harness.VaultPath));

        Assert.Equal("true", harness.Exported()["BETA"]);
        Assert.Equal(string.Empty, harness.Exported()["UNSET_FLAG"]);
    }

    /// <summary>Linking never points a variable at itself: a variable on a tagged item outside the project's folder is no link target.</summary>
    [Fact]
    public void Import_Link_NeverLinksAVariableToItself()
    {
        using var harness = new CliHarness();
        harness.SeedVault(_master);
        var stripe = new EntryName("services", "Stripe");

        using (var vault = ClaimedVault.Open(harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = stripe.GroupPath, Title = stripe.Title, Password = "login" });
            Assert.True(vault.SetFields(stripe, [new FieldWrite("STRIPE_KEY", _stripe)]));
            Assert.True(vault.AddTag(stripe, "env:shop"));
            vault.Save();
        }

        var file = Path.Combine(harness.Directory, ".env");
        File.WriteAllText(file, $"STRIPE_KEY={_stripe}\n");
        harness.Prompt.Enqueue(_master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "import", "shop", file, "--link", "--keep", "--yes", "--vault", harness.VaultPath));

        using var reopened = ClaimedVault.Open(harness.VaultPath, _master);
        Assert.Equal(_stripe, reopened.ReadField(stripe, "STRIPE_KEY"));
    }

    [Theory]
    [InlineData(FieldType.Passkey, "passkey-types-sentinel")]
    [InlineData(FieldType.Date, "14/12/2026")]
    public void Export_RefusesAVariableItsTypeNeverReleasesOrCannotRead_AndWritesNothing(FieldType type, string value)
    {
        using var harness = Typed(new FieldEdit(null, "HELD_BACK", value, Protect: type != FieldType.Date, type));

        harness.Prompt.Enqueue(_master);
        Assert.NotEqual(ExitCode.Success, harness.Run("project", "export", "dev", "--reveal", "--stdout", "--vault", harness.VaultPath));

        Assert.Empty(harness.Out);
        Assert.Contains("HELD_BACK", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(value, harness.Out + harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_refuses_a_private_key_and_writes_nothing()
    {
        const string Key = "-----BEGIN OPENSSH PRIVATE KEY-----\nAAAA\n-----END OPENSSH PRIVATE KEY-----";
        using var harness = Typed(new FieldEdit(null, "DEPLOY_KEY", Key, Protect: true, FieldType.PrivateKey));

        harness.Prompt.Enqueue(_master);
        harness.AssertExit(ExitCode.InternalError, harness.Run("project", "export", "dev", "--reveal", "--stdout", "--vault", harness.VaultPath));

        Assert.Contains("DEPLOY_KEY is a private key, which keypaste never releases as stored", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("AAAA", harness.Out + harness.Err, StringComparison.Ordinal);
    }

    /// <summary>An item the project kind was kept on, holding several variables, as releases before variables had items of their own wrote it, still exports.</summary>
    [Fact]
    public void Export_StillReleasesAnExistingProjectKindItemHoldingSeveralVariables()
    {
        using var harness = new CliHarness();
        harness.SeedVault(_master);
        var home = new EntryName("env/dev", ".env");

        using (var vault = ClaimedVault.Open(harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = home.GroupPath, Title = home.Title, Kind = ItemKind.Project });
            Assert.True(vault.SetFields(home, [new FieldWrite("API_KEY", "old-shape-key"), new FieldWrite("api_url", "https://old.example")]));
            Assert.True(vault.AddTag(home, "env:dev"));
            vault.Save();
        }

        harness.Prompt.Enqueue(_master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "export", "dev", "--reveal", "--stdout", "--vault", harness.VaultPath));

        Assert.Equal("old-shape-key", harness.Exported()["API_KEY"]);

        // The home item gives a lower-case variable an item titled with it, on which it counts.
        Assert.Equal("https://old.example", harness.Exported()["api_url"]);

        using var reopened = ClaimedVault.Open(harness.VaultPath, _master);
        Assert.Equal(ItemKind.Project, reopened.Find(home)!.Kind);
    }

    [Fact]
    public void Set_Type_ThatCanBeShown_StoresASecretOnTheVariablesOwnItem_AndTheExportGivesItsValue()
    {
        using var harness = new CliHarness();
        harness.SeedVault(_master);

        harness.Prompt.Enqueue(_master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "shop", "MAINTENANCE=true", "--type", "checkbox", "--vault", harness.VaultPath));
        harness.Prompt.Enqueue(_master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "shop", "SUPPORT=help@example.com", "--vault", harness.VaultPath));

        using (var vault = ClaimedVault.Open(harness.VaultPath, _master))
        {
            var maintenance = Assert.Single(vault.Fields(EnvStore.VariableItem("shop", "MAINTENANCE"))!);
            Assert.Equal((FieldType.Secret, false, true), (maintenance.Type, maintenance.IsTypeGuessed, maintenance.IsProtected));
            var support = Assert.Single(vault.Fields(EnvStore.VariableItem("shop", "SUPPORT"))!);
            Assert.Equal((FieldType.Secret, false), (support.Type, support.IsTypeGuessed));
        }

        harness.Prompt.Enqueue(_master);
        harness.ResetOutput();
        Assert.Equal(ExitCode.Success, harness.Run("project", "export", "shop", "--reveal", "--stdout", "--vault", harness.VaultPath));
        Assert.Equal("true", harness.Exported()["MAINTENANCE"]);
    }

    [Theory]
    [InlineData("password", "is not a type")]
    [InlineData("file", "not written this way yet")]
    [InlineData("reference", "linking")]
    [InlineData("passkey", "holds no value")]
    public void Set_Type_RefusesANameNoTypeHasOrATypeNotTypedIn_BeforeAskingForAnything(string type, string said)
    {
        using var harness = new CliHarness();
        harness.SeedVault(_master);

        var asked = harness.Prompt.PromptsSeen.Count;

        Assert.Equal(ExitCode.UsageError, harness.Run("project", "set", "shop", "KEY=v", "--type", type, "--vault", harness.VaultPath));

        Assert.Contains(said, harness.Err, StringComparison.Ordinal);
        Assert.Equal(asked, harness.Prompt.PromptsSeen.Count);
    }

    [Fact]
    public void Set_Type_RefusesAValueTheTypeCannotHold()
    {
        using var harness = new CliHarness();
        harness.SeedVault(_master);

        harness.Prompt.Enqueue(_master);
        Assert.NotEqual(ExitCode.Success, harness.Run("project", "set", "shop", "LAUNCH=next week", "--type", "date", "--vault", harness.VaultPath));

        Assert.Contains("LAUNCH is typed date, so its value is written yyyy-MM-dd", harness.Err, StringComparison.Ordinal);
        using var vault = ClaimedVault.Open(harness.VaultPath, _master);
        Assert.Null(vault.Find(EnvStore.VariableItem("shop", "LAUNCH")));
    }

    [Fact]
    public void Import_StoresEveryValueAsASecret_AndOffersALinkWhereAnotherItemHoldsTheValue()
    {
        using var harness = WithStripe();
        var file = Path.Combine(harness.Directory, ".env");
        File.WriteAllText(file, $"STRIPE_KEY={_stripe}\nDEBUG=true\nAPI_URL=https://api.example.com\n");

        harness.Prompt.Enqueue(_master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "import", "shop", file, "--keep", "--yes", "--vault", harness.VaultPath));

        Assert.Contains("links to  STRIPE_KEY: services/Stripe holds the same value in password; --link stores a reference, not a copy", harness.Err, StringComparison.Ordinal);
        Assert.Contains("typed     API_URL, DEBUG, STRIPE_KEY: secret", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(_stripe, harness.Out + harness.Err, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(harness.VaultPath, _master);
        Assert.Equal(_stripe, vault.ReadField(EnvStore.VariableItem("shop", "STRIPE_KEY"), "STRIPE_KEY"));
        Assert.Equal(FieldType.Secret, vault.TypeOfCustom(EnvStore.VariableItem("shop", "STRIPE_KEY"), "STRIPE_KEY"));
        Assert.Equal(FieldType.Secret, vault.TypeOfCustom(EnvStore.VariableItem("shop", "DEBUG"), "DEBUG"));
        Assert.Equal(FieldType.Secret, vault.TypeOfCustom(EnvStore.VariableItem("shop", "API_URL"), "API_URL"));
    }

    [Fact]
    public void Import_Link_StoresAReferenceToTheFieldThatHoldsTheValue_NeverACopy()
    {
        using var harness = WithStripe();
        var file = Path.Combine(harness.Directory, ".env");
        File.WriteAllText(file, $"STRIPE_KEY={_stripe}\nDEBUG=true\n");

        harness.Prompt.Enqueue(_master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "import", "shop", file, "--link", "--keep", "--yes", "--vault", harness.VaultPath));

        using var vault = ClaimedVault.Open(harness.VaultPath, _master);
        var item = EnvStore.VariableItem("shop", "STRIPE_KEY");
        var stripe = new EntryName("services", "Stripe");
        Assert.Equal(FieldReferences.To(stripe with { Uuid = vault.EntryUuid(stripe) }, "password"), vault.ReadField(item, "STRIPE_KEY"));
        Assert.Equal(FieldType.Reference, vault.TypeOfCustom(item, "STRIPE_KEY"));
        Assert.Equal("true", vault.ReadField(EnvStore.VariableItem("shop", "DEBUG"), "DEBUG"));
    }

    [Fact]
    public void Import_FromItem_ImportsTheDotEnvItsNotesHold_AndRefusesAnItemHoldingNone()
    {
        using var harness = new CliHarness();
        harness.SeedVault(_master);

        using (var vault = ClaimedVault.Open(harness.VaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "notes", Title = "shop env", Notes = "# pasted from the wiki\nSHOP_TOKEN=from-notes-token\nSHOP_REGION=eu\n" });
            vault.AddEntry(new VaultEntry { GroupPath = "notes", Title = "shopping list", Notes = "milk, eggs" });
            vault.Save();
        }

        harness.Prompt.Enqueue(_master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "import", "shop", "--from-item", "notes/shop env", "--yes", "--vault", harness.VaultPath));
        Assert.DoesNotContain("from-notes-token", harness.Out + harness.Err, StringComparison.Ordinal);

        harness.Prompt.Enqueue(_master);
        Assert.NotEqual(ExitCode.Success, harness.Run("project", "import", "shop", "--from-item", "notes/shopping list", "--yes", "--vault", harness.VaultPath));
        Assert.Contains("holds no .env text in its notes or a .env attachment", harness.Err, StringComparison.Ordinal);

        Assert.Equal(ExitCode.UsageError, harness.Run("project", "import", "shop", "other.env", "--from-item", "notes/shop env", "--vault", harness.VaultPath));

        using var reopened = ClaimedVault.Open(harness.VaultPath, _master);
        Assert.Equal(
            [new EnvVariable("SHOP_REGION", "eu"), new EnvVariable("SHOP_TOKEN", "from-notes-token")],
            EnvResolution.List(reopened, "shop", EnvProfileNames.Default).Variables);
    }

    private static CliHarness WithStripe()
    {
        var harness = new CliHarness();
        harness.SeedVault(_master);

        using var vault = ClaimedVault.Open(harness.VaultPath, _master);
        vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Username = "billing@example.com", Password = _stripe });
        vault.Save();
        return harness;
    }

    private static string CodeAt(DateTimeOffset moment) =>
        FieldRelease.TryGive(FieldType.OneTimeCode, "GITHUB_2FA", _seed, moment, out var code, out var refusal) ? code : throw new InvalidOperationException(refusal);
}
