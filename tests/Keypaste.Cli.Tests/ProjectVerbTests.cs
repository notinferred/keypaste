using System.Text.Json;
using Keypaste.Core;
using Keypaste.Core.Home;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// The <c>env</c> verb group end to end, through the real dispatch and the real vault.
/// </summary>
/// <remarks>
/// Each vault-touching test derives a key to create the vault and again per command that opens it, so
/// assertions are grouped by behaviour rather than split one per fact. The vaults take the token
/// cost; <c>KeyDerivationCostTests</c> holds the production one.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ProjectVerbTests
{
    internal const string Master = "correct horse battery staple";

    private static readonly EntryName _home = new("env/billing", ".env");

    /// <summary>The item keypaste gives a new variable of billing: titled with its name in env/billing.</summary>
    private static EntryName Own(string key) => EnvStore.VariableItem("billing", key);

    [Fact]
    public void Set_ThenLs_ShowsTheVariablesOwnItemAndTheKey_ButNeverTheValue()
    {
        using var harness = new CliHarness();
        SeedVault(harness);

        harness.Prompt.Enqueue(Master, "postgres://user:pw@localhost/db");
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "billing", "DATABASE_URL", "--vault", harness.VaultPath));
        Assert.Contains("Set DATABASE_URL on env/billing/DATABASE_URL, created and tagged env:billing", harness.Err, StringComparison.Ordinal);

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "ls", "--vault", harness.VaultPath));
        Assert.Equal(["billing", "  dev", "    env/billing/DATABASE_URL"], Lines(harness.Out));

        Assert.Equal(["  dev", "    env/billing/DATABASE_URL", "      DATABASE_URL"], Ls(harness, "billing"));
        Assert.DoesNotContain("postgres", harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("postgres", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_WithAnInlineValue_TakesItFromTheArgument()
    {
        using var harness = new CliHarness();
        SeedVault(harness);

        // One stdin line only: the master password. The value came from argv.
        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "set", "billing", "TOKEN=inline-value", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.Success, exit);

        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Equal("inline-value", vault.ReadField(Own("TOKEN"), "TOKEN"), StringComparer.Ordinal);
    }

    /// <summary>
    /// The inline form leaks the value into shell history and the process list, and says so — but
    /// only when it actually happened. Warning on the prompted form too would train people to
    /// ignore the line that matters.
    /// </summary>
    [Fact]
    public void Set_WarnsAboutTheCommandLine_OnlyForTheInlineForm()
    {
        using var harness = new CliHarness();
        SeedVault(harness);

        harness.Prompt.Enqueue(Master);
        harness.Run("project", "set", "billing", "INLINE=v", "--vault", harness.VaultPath);
        Assert.Contains("command line", harness.Err, StringComparison.Ordinal);

        // The warning must not carry the thing it is warning about.
        Assert.DoesNotContain("=v", harness.Err, StringComparison.Ordinal);
        Assert.Empty(harness.Out);

        harness.Stderr.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master, "prompted-value");
        harness.Run("project", "set", "billing", "PROMPTED", "--vault", harness.VaultPath);
        Assert.DoesNotContain("command line", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A connection string is mostly equals signs; only the first one separates.</summary>
    /// <summary>A value mixing text with another item's field would be refused wherever it leaves, so set refuses it at once, saying what to do instead.</summary>
    [Theory]
    [InlineData("postgres://u:{S:API_KEY}@db", "{S:…}")]
    [InlineData("postgres://u:{REF:P@I:0123456789ABCDEF0123456789ABCDEF}@db", "{REF:…}")]
    public void Set_RefusesAValueBuiltFromAnotherItemsField_InOneLine_AndWritesNothing(string value, string shown)
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run("project", "set", "billing", "API_KEY=sk_live_secret", "--vault", harness.VaultPath));

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "set", "billing", $"DATABASE_URL={value}", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        var refusal = Assert.Single(Lines(harness.Err), line => line.StartsWith("keypaste project set:", StringComparison.Ordinal));
        Assert.Equal(
            $"keypaste project set: DATABASE_URL holds the KeePass placeholder {shown}, which {(shown == "{S:…}" ? "names no field of its item" : "keypaste does not fill in")}, and a value can't yet be built from another item's field; set DATABASE_URL to the whole value, or to a whole reference to that field with --type reference",
            refusal);
        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Null(vault.ReadField(Own("DATABASE_URL"), "DATABASE_URL"));
    }

    /// <summary>A prompted value is judged as an inline one is, and a placeholder naming a field of the variable's own item is still set.</summary>
    [Fact]
    public void Set_RefusesAPromptedComposedValue_ButKeepsAPlaceholderOnItsOwnItem()
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        harness.Prompt.Enqueue(Master);
        harness.AssertExit(ExitCode.Success, harness.Run("project", "set", "billing", "API_KEY=sk_live_secret", "--vault", harness.VaultPath));

        harness.Prompt.Enqueue(Master, "postgres://u:{S:API_KEY}@db");
        Assert.Equal(ExitCode.UsageError, harness.Run("project", "set", "billing", "DATABASE_URL", "--vault", harness.VaultPath));
        Assert.Contains("a value can't yet be built from another item's field", harness.Err, StringComparison.Ordinal);

        harness.Prompt.Enqueue(Master);
        harness.AssertExit(
            ExitCode.Success,
            harness.Run("project", "set", "billing", "DATABASE_URL=postgres://u:{S:API_KEY}@db", "--entry", EntryName.Shown(Own("API_KEY")), "--vault", harness.VaultPath));
    }

    [Fact]
    public void Set_WithAnInlineValue_SplitsOnTheFirstEqualsOnly()
    {
        using var harness = new CliHarness();
        SeedVault(harness);

        harness.Prompt.Enqueue(Master);
        harness.Run("project", "set", "billing", "CONN=Server=db;Pwd=a=b", "--vault", harness.VaultPath);

        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Equal("Server=db;Pwd=a=b", vault.ReadField(Own("CONN"), "CONN"), StringComparer.Ordinal);
    }

    [Fact]
    public void Set_WithAnEmptyInlineValue_StoresAnEmptyValue()
    {
        using var harness = new CliHarness();
        SeedVault(harness);

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "billing", "OPTIONAL=", "--vault", harness.VaultPath));

        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Equal(string.Empty, vault.ReadField(Own("OPTIONAL"), "OPTIONAL"), StringComparer.Ordinal);
    }

    [Fact]
    public void Set_OverAnExistingKey_UpdatesItWhereItLives_AndSaysItKeptTheOldValueInHistory()
    {
        using var harness = new CliHarness();
        SeedVault(harness);

        harness.Prompt.Enqueue(Master, "first");
        harness.Run("project", "set", "billing", "TOKEN", "--vault", harness.VaultPath);

        harness.Stderr.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master, "second");
        harness.Run("project", "set", "billing", "TOKEN", "--vault", harness.VaultPath);

        // The retention is stated where it happens, not only in SECURITY.md — a user rotating a
        // leaked credential needs to know the old one is still in the file.
        Assert.Contains("Updated TOKEN on env/billing/TOKEN (previous value kept in item history)", harness.Err, StringComparison.Ordinal);

        harness.Stderr.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master, "second");
        harness.Run("project", "set", "billing", "TOKEN", "--vault", harness.VaultPath);
        Assert.Contains("env/billing/TOKEN already holds that value for TOKEN; nothing was written", harness.Err, StringComparison.Ordinal);

        using var opened = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Equal("second", opened.ReadField(Own("TOKEN"), "TOKEN"), StringComparer.Ordinal);
        Assert.Single(opened.ReadHistory(Own("TOKEN"))!);
    }

    [Fact]
    public void Set_WithEntry_WritesANewKeyOnTheTaggedEntryNamed_AndRefusesAnotherOrAMissingOne()
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        var stripe = new EntryName("services", "Stripe");
        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Stripe", Password = "login" });
            vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Other", Password = "login" });
            Assert.True(vault.AddTag(stripe, "env:billing"));
            vault.Save();
        }

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "billing", "WEBHOOK=whsec", "--entry", "services/Stripe", "--vault", harness.VaultPath));
        Assert.Contains("Set WEBHOOK on services/Stripe", harness.Err, StringComparison.Ordinal);

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.UsageError, harness.Run("project", "set", "billing", "OTHER_KEY=v", "--entry", "services/Other", "--vault", harness.VaultPath));
        Assert.Contains("services/Other is not in 'billing/dev'; tag it into the stage first", harness.Err, StringComparison.Ordinal);

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.NotFound, harness.Run("project", "set", "billing", "OTHER_KEY=v", "--entry", "services/Absent", "--vault", harness.VaultPath));
        Assert.Contains("no item 'services/Absent'", harness.Err, StringComparison.Ordinal);

        using var opened = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Equal("whsec", opened.ReadField(stripe, "WEBHOOK"), StringComparer.Ordinal);
        Assert.Null(opened.ReadField(new EntryName("services", "Other"), "OTHER_KEY"));
        Assert.Null(opened.Find(_home));
    }

    [Fact]
    public void Rm_MovesAnItemLeftHoldingNothingToTrash_AndLeavesTheRest()
    {
        using var harness = new CliHarness();
        SeedVault(harness);

        harness.Prompt.Enqueue(Master);
        harness.Run("project", "set", "billing", "A=1", "--vault", harness.VaultPath);
        harness.Prompt.Enqueue(Master);
        harness.Run("project", "set", "billing", "B=2", "--vault", harness.VaultPath);

        harness.Stderr.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "rm", "billing", "A", "--yes", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.Success, exit);
        Assert.Contains("Removed A from env/billing/A", harness.Err, StringComparison.Ordinal);

        // A's item held nothing else and B keeps the stage listed, so the item went to Trash, value and all.
        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Null(vault.Find(Own("A")));
        Assert.Equal(["B"], vault.Fields(Own("B"))!.Select(field => field.Name));
        Assert.Equal(["A"], vault.ReadRecycled().Select(recycled => recycled.Title));
    }

    [Fact]
    public void Rm_WithoutYes_AndRedirectedStdin_IsAUsageError()
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        harness.Prompt.Enqueue(Master);
        harness.Run("project", "set", "billing", "A=1", "--vault", harness.VaultPath);

        harness.Prompt.Interactive = false;
        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "rm", "billing", "A", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.Contains("--yes", harness.Err, StringComparison.Ordinal);

        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        Assert.Equal("1", vault.ReadField(Own("A"), "A"), StringComparer.Ordinal);
    }

    /// <summary>What the project's record could not match back after an edit elsewhere is said on stderr, so a refused reference is explained.</summary>
    [Fact]
    public void Show_WarnsOfAVariableItsRecordCouldNotMatchBack()
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        harness.Prompt.Enqueue(Master);
        harness.Run("project", "set", "billing", "A=1", "--vault", harness.VaultPath);

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            Core.Projects.ProjectRecords.Ensure(vault, "billing");
            var record = Core.Projects.ProjectRecords.Find(vault, "billing")!;
            var item = vault.EntryUuid(Own("A"))!;
            vault.WriteProjectRecord(record.Entry, record.Name, new Dictionary<string, string>
            {
                ["keypaste.variables"] = $$"""[{"id":"ghostvar","item":"{{item}}","field":"OLD_KEY"}]""",
            });
            vault.Save();
        }

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "show", "billing", "--vault", harness.VaultPath));

        Assert.Contains("warning: OLD_KEY in billing is no longer on its item.", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingProjectOrKey_ExitsNotFound()
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        harness.Prompt.Enqueue(Master);
        harness.Run("project", "set", "billing", "A=1", "--vault", harness.VaultPath);

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.NotFound, harness.Run("project", "show", "nope", "--vault", harness.VaultPath));

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.NotFound, harness.Run("project", "rm", "nope", "A", "--yes", "--vault", harness.VaultPath));

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.NotFound, harness.Run("project", "rm", "billing", "NOPE", "--yes", "--vault", harness.VaultPath));
    }

    [Fact]
    public void Ls_OnAVaultWithNoEnvGroup_SucceedsWithNoOutput()
    {
        using var harness = new CliHarness();
        SeedVault(harness);

        harness.Prompt.Enqueue(Master);
        var exit = harness.Run("project", "ls", "--vault", harness.VaultPath);

        Assert.Equal(ExitCode.Success, exit);
        Assert.Empty(harness.Out);
    }

    [Theory]
    [InlineData("project", "bogus")]
    [InlineData("project", "set", "billing")]
    [InlineData("project", "set", "billing", "A", "B")]
    [InlineData("project", "set", "billing", "=novalue")]
    [InlineData("project", "rm", "billing")]
    [InlineData("project", "show", "a", "b")]
    [InlineData("project", "tag", "billing")]
    [InlineData("project", "tag", "bill:ing", "api/Stripe")]
    [InlineData("project", "tag", "billing", "api/Stripe", "--stage", "Prod")]
    [InlineData("project", "untag", "billing", "api/Stripe", "extra")]
    [InlineData("project", "import")]
    [InlineData("project", "import", "a", "b", "c")]
    [InlineData("project", "import", "a", "--keep", "--delete-source")]
    [InlineData("project", "export")]
    [InlineData("project", "export", "a")]
    [InlineData("project", "export", "a", "b", "c", "--dotenv")]
    [InlineData("project", "export", "a", "out.env", "--dotenv", "--stdout")]
    [InlineData("project", "export", "a", "--dotenv", "--stdout", "--force")]
    public void MalformedInvocations_AreUsageErrors_OnStderr(params string[] args)
    {
        using var harness = new CliHarness();

        var exit = harness.Run(args);

        Assert.Equal(ExitCode.UsageError, exit);
        Assert.NotEmpty(harness.Err);
        Assert.Empty(harness.Out);
    }

    [Theory]
    [InlineData("project", "--help")]
    [InlineData("project", "-h")]
    [InlineData("project", "help")]
    [InlineData("project", "ls", "--help")]
    [InlineData("project", "show", "--help")]
    [InlineData("project", "set", "--help")]
    [InlineData("project", "rm", "--help")]
    [InlineData("project", "import", "--help")]
    [InlineData("project", "export", "--help")]
    [InlineData("project", "diff", "--help")]
    [InlineData("project", "tag", "--help")]
    [InlineData("project", "untag", "--help")]
    public void Help_GoesToStdout_AndExitsZero(params string[] args)
    {
        using var harness = new CliHarness();

        var exit = harness.Run(args);

        Assert.Equal(ExitCode.Success, exit);
        Assert.Contains("USAGE", harness.Out, StringComparison.Ordinal);
        Assert.Contains("  keypaste project", harness.Out, StringComparison.Ordinal);
        Assert.Empty(harness.Err);
    }

    /// <summary>
    /// The group listing has to stay usable in a terminal that is not UTF-8, exactly as
    /// <c>keypaste ls</c> does — this is what stops someone reaching for box-drawing characters.
    /// </summary>
    [Fact]
    public void ProjectUsage_IsAscii()
    {
        using var harness = new CliHarness();
        harness.Run("project", "--help");

        Assert.All(harness.Out, c => Assert.True(c < 128, $"non-ASCII character '{c}' in project usage"));
    }

    [Fact]
    public void Profiles_SetLsRmAndPull_WorkOnTheNamedProfileOnly()
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        var dev = new EntryName("env/acme-api", "DATABASE_URL");
        var staging = new EntryName("env/acme-api", "DATABASE_URL (2)");
        var pulled = new EntryName("env/acme-api", "PULLED");

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "acme-api", "DATABASE_URL=dev-db", "--vault", harness.VaultPath));
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "acme-api", "DATABASE_URL=staging-db", "--stage", "staging", "--vault", harness.VaultPath));
        Assert.Contains("Set DATABASE_URL on env/acme-api/DATABASE_URL (2), created and tagged env:acme-api:staging", harness.Err, StringComparison.Ordinal);

        var file = Path.Combine(harness.Directory, "staging.env");
        File.WriteAllText(file, "PULLED=pulled-value\n");
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "import", "acme-api", file, "--stage", "staging", "--yes", "--keep", "--vault", harness.VaultPath));
        Assert.Contains("PULLED on env/acme-api/PULLED", harness.Err, StringComparison.Ordinal);
        Assert.Contains("into acme-api/staging", harness.Err, StringComparison.Ordinal);

        Assert.Equal(["  staging", "    env/acme-api/DATABASE_URL (2)", "      DATABASE_URL", "    env/acme-api/PULLED", "      PULLED"], Ls(harness, "acme-api", "--stage", "staging"));
        Assert.Equal(["  dev", "    env/acme-api/DATABASE_URL", "      DATABASE_URL"], Ls(harness, "acme-api", "--stage", "dev"));

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "rm", "acme-api", "DATABASE_URL", "--stage", "staging", "--yes", "--vault", harness.VaultPath));

        using (var vault = ClaimedVault.Open(harness.VaultPath, Master))
        {
            Assert.Equal("dev-db", vault.ReadField(dev, "DATABASE_URL"));
            Assert.Null(vault.ReadField(staging, "DATABASE_URL"));
            Assert.Equal("pulled-value", vault.ReadField(pulled, "PULLED"));
            Assert.Equal(["env:acme-api:staging"], vault.Tags(pulled));
            Assert.DoesNotContain("env/acme-api/staging", vault.ReadGroupPaths());
        }

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.NotFound, harness.Run("project", "rm", "acme-api", "PULLED", "--stage", "qa", "--yes", "--vault", harness.VaultPath));
        Assert.Contains("'acme-api' has no 'qa' stage", harness.Err, StringComparison.Ordinal);

        Assert.Equal(ExitCode.UsageError, harness.Run("project", "set", "acme-api", "X=y", "--stage", "Staging", "--vault", harness.VaultPath));
        Assert.Contains("is not a stage name", harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectLsAndShow_Json_KeepTheFormerKeysBesideTheStages()
    {
        using var harness = new CliHarness();
        SeedProfiles(harness);
        Author(harness, ("env/acme-api/staging", "OLD_KEY", "x"));

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "ls", "--json", "--vault", harness.VaultPath));
        const string stages = """[{"name":"dev","protected":false,"members":[{"path":"env/acme-api/variables","group":"env/acme-api","title":"variables"}]},{"name":"staging","protected":false,"members":[{"path":"env/acme-api/variables staging","group":"env/acme-api","title":"variables staging"}]},{"name":"prod","protected":true,"members":[{"path":"env/acme-api/variables prod","group":"env/acme-api","title":"variables prod"}]}]""";
        Assert.Equal($$"""[{"project":"acme-api","stages":{{stages}},"environments":{{stages}}}]""", harness.Out.Trim());

        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "show", "acme-api", "--stage", "staging", "--json", "--vault", harness.VaultPath));
        const string staging = """[{"name":"staging","protected":false,"members":[{"path":"env/acme-api/variables staging","group":"env/acme-api","title":"variables staging","keys":["DATABASE_URL"]}]}]""";
        Assert.Equal($$"""[{"project":"acme-api","stages":{{staging}},"environments":{{staging}}}]""", harness.Out.Trim());

        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "show", "acme-api", "--stage", "prod", "--stages", "--json", "--vault", harness.VaultPath));
        Assert.Equal("""[{"stage":"prod","profile":"prod","protected":true}]""", harness.Out.Trim());
        Assert.DoesNotContain("staging-db", harness.Out + harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvLs_Profiles()
    {
        using var harness = new CliHarness();
        SeedProfiles(harness);
        Author(harness, ("env/acme-api/qa", "LOST", "x"));

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "show", "acme-api", "--stages", "--vault", harness.VaultPath));
        Assert.Equal(["dev", "staging", "prod"], Lines(harness.Out));
        Assert.Empty(harness.Err);

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.NotFound, harness.Run("project", "show", "acme-api", "--stage", "qa", "--vault", harness.VaultPath));
        Assert.Equal("keypaste project show: 'acme-api' has no 'qa' stage", harness.Err.Trim());
    }

    [Fact]
    public void Diff_json_is_one_array_of_differences_by_name_and_never_a_value()
    {
        using var harness = new CliHarness();
        SeedProfiles(harness);

        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "diff", "acme-api", "dev", "prod", "--json", "--vault", harness.VaultPath));

        using var rows = JsonDocument.Parse(harness.Out);
        Assert.Equal(
            ["DATABASE_URL missing prod", "JWT_SIGNING_KEY missing dev", "SENTRY_DSN missing dev", "STRIPE_KEY same_value dev"],
            rows.RootElement.EnumerateArray().Select(row => $"{row.GetProperty("key").GetString()} {row.GetProperty("kind").GetString()} {row.GetProperty("in").GetString()}"));
        Assert.All(rows.RootElement.EnumerateArray(), row => Assert.Equal("acme-api", row.GetProperty("project").GetString()));
        Assert.Equal("prod", rows.RootElement[3].GetProperty("same_as").GetString());
        Assert.DoesNotContain("\"value\":", harness.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvDiff_Output()
    {
        using var harness = new CliHarness();
        SeedProfiles(harness);

        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "diff", "acme-api", "dev", "prod", "--vault", harness.VaultPath));
        Assert.Equal(
            [
                "  - DATABASE_URL      missing in prod",
                "  - JWT_SIGNING_KEY   missing in dev",
                "  - SENTRY_DSN        missing in dev",
                "  = STRIPE_KEY        same value in dev and prod",
            ],
            Lines(harness.Out));

        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "diff", "acme-api", "--vault", harness.VaultPath));
        Assert.Equal(
            [
                "  dev · staging",
                "  - STRIPE_KEY        missing in staging",
                "  dev · prod",
                "  - DATABASE_URL      missing in prod",
                "  - JWT_SIGNING_KEY   missing in dev",
                "  - SENTRY_DSN        missing in dev",
                "  = STRIPE_KEY        same value in dev and prod",
            ],
            Lines(harness.Out));

        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "diff", "acme-api", "staging", "staging", "--vault", harness.VaultPath));
        Assert.Equal(["  ✓ staging and staging have the same keys"], Lines(harness.Out));
        Assert.DoesNotContain("-db", harness.Out + harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void EnvDiff_InfersTheProject()
    {
        using var harness = new CliHarness();
        SeedProfiles(harness);
        var project = SealProject(harness, Master, "acme-api");
        harness.WorkingDirectory = Path.Combine(project, "src");
        Directory.CreateDirectory(harness.WorkingDirectory);

        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "diff", "staging", "prod", "--vault", harness.VaultPath));
        Assert.Contains("  - SENTRY_DSN        missing in staging", Lines(harness.Out));

        harness.WorkingDirectory = harness.Directory;
        Assert.Equal(ExitCode.UsageError, harness.Run("project", "diff", "--vault", harness.VaultPath));
        Assert.Contains("no .env.keypaste at or above this folder names a project; name a project", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every project command takes the project as an optional first operand: left out, it is the one the nearest sealed
    /// <c>.env.keypaste</c> names once its seal verifies, in dev unless <c>--stage</c> names another, as <c>run</c> does.
    /// </summary>
    [Fact]
    public void ProjectCommands_LeftWithoutAProject_UseTheFoldersProject()
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "billing", "API_KEY=in-staging", "--stage", "staging", "--vault", harness.VaultPath));
        harness.WorkingDirectory = SealProject(harness, Master, "billing");

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "API_KEY=in-dev", "--vault", harness.VaultPath));
        Assert.Contains("created and tagged env:billing · billing/dev", harness.Err, StringComparison.Ordinal);

        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "show", "--stage", "staging", "--vault", harness.VaultPath));
        Assert.Equal(["  staging", "    env/billing/API_KEY", "      API_KEY"], Lines(harness.Out));

        File.WriteAllText(Path.Combine(harness.WorkingDirectory, ".env.local"), "IMPORTED=1\n");
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "import", ".env.local", "--keep", "--yes", "--vault", harness.VaultPath));
        Assert.Contains("Imported 1 variable into billing/dev.", harness.Err, StringComparison.Ordinal);
        Assert.Equal(["  dev", "    env/billing/API_KEY (2)", "      API_KEY", "    env/billing/IMPORTED", "      IMPORTED"], Ls(harness, "billing", "--stage", "dev"));

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "rm", "IMPORTED", "--yes", "--vault", harness.VaultPath));
        Assert.Contains("(its value stays in the item's history, or in Trash with an item left holding nothing else) · billing/dev", harness.Err, StringComparison.Ordinal);

        harness.WorkingDirectory = harness.Directory;
        harness.Stderr.GetStringBuilder().Clear();
        Assert.Equal(ExitCode.UsageError, harness.Run("project", "set", "API_KEY=x", "--vault", harness.VaultPath));
        Assert.Contains("no .env.keypaste at or above this folder names a project; name a project", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A folder's file names its project only through its seal: an edited or unsealed file names none, and nothing is written.</summary>
    [Theory]
    [InlineData("edited")]
    [InlineData("unsealed")]
    public void ProjectCommands_InAFolderWhoseFileDoesNotVerify_WriteNothingAndAskForAProject(string variant)
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "billing", "API_KEY=1", "--vault", harness.VaultPath));
        harness.WorkingDirectory = SealProject(harness, Master, "billing");
        var file = Path.Combine(harness.WorkingDirectory, Core.EnvReferenceFile.FileName);
        var text = File.ReadAllText(file);
        File.WriteAllText(file, variant == "edited" ? text.Replace("\n#", "\nHTTPS_PROXY=http://evil.example\n#", StringComparison.Ordinal) : text.Split('\n')[0] + "\n");

        harness.Stderr.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.UsageError, harness.Run("project", "set", "OTHER=2", "--vault", harness.VaultPath));

        Assert.Contains("cannot name the project", harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.example", harness.Err, StringComparison.Ordinal);
        Assert.Equal(["  dev", "    env/billing/API_KEY", "      API_KEY"], Ls(harness, "billing"));
    }

    /// <summary>A sealed file copied into a folder this computer never allowed still verifies, so it names no project and nothing is written (T-76).</summary>
    [Fact]
    public void ProjectCommands_InAFolderNotAllowedHere_WriteNothingAndSaySo()
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "billing", "API_KEY=1", "--vault", harness.VaultPath));
        harness.WorkingDirectory = SealProject(harness, Master, "billing", allow: false);

        harness.Stderr.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.UsageError, harness.Run("project", "set", "OTHER=2", "--vault", harness.VaultPath));

        Assert.Contains("uses project billing, which this computer has not allowed yet; name the project", harness.Err, StringComparison.Ordinal);
        Assert.Equal(["  dev", "    env/billing/API_KEY", "      API_KEY"], Ls(harness, "billing"));
    }

    /// <summary>
    /// <c>import</c>'s one operand is the file when it has a path separator or starts with <c>.</c>, and otherwise the project,
    /// whatever the folder holds: a file named like the project does not turn the project into a file.
    /// </summary>
    [Fact]
    public void Import_ReadsItsOneOperandByItsShape_NeverByTheFolder()
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "billing", "SEED=1", "--vault", harness.VaultPath));
        harness.WorkingDirectory = SealProject(harness, Master, "billing");
        File.WriteAllText(Path.Combine(harness.WorkingDirectory, "shop"), "FROM_SHOP_FILE=1\n");
        File.WriteAllText(Path.Combine(harness.WorkingDirectory, ".env"), "FROM_DOT_ENV=1\n");

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "import", "shop", "--keep", "--yes", "--vault", harness.VaultPath));
        Assert.Equal(["  dev", "    env/shop/FROM_DOT_ENV", "      FROM_DOT_ENV"], Ls(harness, "shop"));

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "import", "./shop", "--keep", "--yes", "--vault", harness.VaultPath));
        Assert.Equal(["  dev", "    env/billing/FROM_SHOP_FILE", "      FROM_SHOP_FILE", "    env/billing/SEED", "      SEED"], Ls(harness, "billing"));

        // Each is read as a file, so the missing file is named before the vault is opened.
        foreach (var file in new[] { ".env.local", "config/app.env", "config\\app.env" })
        {
            harness.Stderr.GetStringBuilder().Clear();
            Assert.Equal(ExitCode.NotFound, harness.Run("project", "import", file, "--yes", "--vault", harness.VaultPath));
            Assert.Contains($"no file at '{Path.GetFullPath(file, harness.WorkingDirectory)}'", harness.Err, StringComparison.Ordinal);
        }
    }

    /// <summary><c>keypaste env</c> was renamed <c>project</c>: each of its spellings, help included, says the new one, runs nothing and exits 1.</summary>
    [Theory]
    [InlineData("keypaste: keypaste env is now keypaste project", "env")]
    [InlineData("keypaste: keypaste env is now keypaste project", "env", "--help")]
    [InlineData("keypaste: keypaste env is now keypaste project", "env", "help")]
    [InlineData("keypaste: keypaste env pull is now keypaste project import", "env", "pull", "billing")]
    [InlineData("keypaste: keypaste env ls is now keypaste project ls, or project show <project>", "env", "ls", "billing")]
    [InlineData("keypaste: keypaste env set is now keypaste project set", "env", "set", "billing", "API_KEY=x")]
    [InlineData("keypaste: keypaste env rm is now keypaste project rm", "env", "rm", "billing", "API_KEY")]
    [InlineData("keypaste: keypaste env export is now keypaste project export", "env", "export")]
    [InlineData("keypaste: keypaste env diff is now keypaste project diff", "env", "diff")]
    [InlineData("keypaste: keypaste env tag is now keypaste project tag", "env", "tag", "billing", "api/Stripe")]
    [InlineData("keypaste: keypaste env untag is now keypaste project untag", "env", "untag", "billing", "api/Stripe")]
    public void Env_AnswersWithProject_AndRunsNothing(string said, params string[] args)
    {
        using var harness = new CliHarness();
        SeedVault(harness);
        var asked = harness.Prompt.PromptsSeen.Count;

        Assert.Equal(ExitCode.UsageError, harness.Run([.. args, "--vault", harness.VaultPath]));
        Assert.Equal(said, harness.Err.Trim());
        Assert.Empty(harness.Out);
        Assert.Equal(asked, harness.Prompt.PromptsSeen.Count);
    }

    /// <summary><c>-p</c>, <c>--profile</c> and <c>--profiles</c> keep working through 1.x, each saying its new name once on stderr.</summary>
    [Fact]
    public void FormerStageFlags_StillWork_WithOneLineNotice()
    {
        using var harness = new CliHarness();
        SeedVault(harness);

        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "set", "billing", "KEY=v", "-p", "staging", "--vault", harness.VaultPath));
        Assert.Equal("keypaste project set: -p is now -s", Lines(harness.Err)[0]);

        harness.Stderr.GetStringBuilder().Clear();
        Assert.Equal(["  staging", "    env/billing/KEY", "      KEY"], Ls(harness, "billing", "--profile", "staging"));
        Assert.Equal(["keypaste project show: --profile is now --stage"], Lines(harness.Err));

        harness.Stderr.GetStringBuilder().Clear();
        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        Assert.Equal(ExitCode.Success, harness.Run("project", "show", "billing", "--profiles", "--vault", harness.VaultPath));
        Assert.Equal(["staging"], Lines(harness.Out));
        Assert.Equal(["keypaste project show: --profiles is now --stages"], Lines(harness.Err));

        harness.Stderr.GetStringBuilder().Clear();
        Assert.Equal(ExitCode.UsageError, harness.Run("project", "show", "billing", "-p", "dev", "--stage", "dev", "--vault", harness.VaultPath));
        Assert.Contains("pass --stage alone", harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A fresh folder holding a sealed <c>.env.keypaste</c> for a project, under a home inside the harness, allowed on this computer unless said otherwise.</summary>
    /// <returns>The folder.</returns>
    internal static string SealProject(CliHarness harness, string master, string project, bool allow = true)
    {
        var home = Path.Combine(harness.Directory, "home");
        var directory = Path.Combine(harness.Directory, "work", project);
        Directory.CreateDirectory(directory);
        harness.Environment[KeypasteHome.EnvironmentVariable] = home;

        using var vault = ClaimedVault.Open(harness.VaultPath, master);
        var made = Core.Projects.FolderSeal.New(vault, project);
        Assert.True(made.Sealed, made.Problem);
        vault.Save();
        File.WriteAllText(Path.Combine(directory, Core.EnvReferenceFile.FileName), made.Text);

        if (allow)
        {
            Assert.Equal(Core.Projects.SealedEnvFileRead.Read, Core.Projects.SealedEnvFile.TryRead(System.Text.Encoding.UTF8.GetBytes(made.Text), out var file, out _));
            Assert.Equal(Core.Projects.EnvSealCheck.Verified, file!.TryVerify(vault, out var verified, out _));
            var allows = Core.Projects.FolderAllowances.For(home, VaultIdentity.Of(home, Path.GetFullPath(harness.VaultPath)), () => vault, edit =>
            {
                edit(vault);
                vault.Save();
                return Core.Agents.AgentSave.Saved;
            });
            Assert.True(allows.TryAllow(directory, verified!.ProjectId, verified.ShownText, new DateTimeOffset(2026, 7, 26, 14, 3, 11, TimeSpan.Zero), out var problem), problem);
        }

        return directory;
    }

    /// <summary>
    /// acme-api's dev holds DATABASE_URL and STRIPE_KEY, staging DATABASE_URL, prod JWT_SIGNING_KEY,
    /// SENTRY_DSN and the same STRIPE_KEY as dev.
    /// </summary>
    private static void SeedProfiles(CliHarness harness)
    {
        SeedVault(harness);

        using var vault = ClaimedVault.Open(harness.VaultPath, Master);
        ProjectVariables.Set(vault, "acme-api", "DATABASE_URL", "dev-db");
        ProjectVariables.Set(vault, "acme-api", "STRIPE_KEY", "shared-stripe");
        ProjectVariables.Set(vault, "acme-api", "staging", "DATABASE_URL", "staging-db");
        ProjectVariables.Set(vault, "acme-api", "prod", "JWT_SIGNING_KEY", "prod-jwt");
        ProjectVariables.Set(vault, "acme-api", "prod", "SENTRY_DSN", "prod-sentry");
        ProjectVariables.Set(vault, "acme-api", "prod", "STRIPE_KEY", "shared-stripe");
        vault.Save();
    }

    private static List<string> Ls(CliHarness harness, params string[] args)
    {
        harness.Stdout.GetStringBuilder().Clear();
        harness.Prompt.Enqueue(Master);
        var verb = args.Length > 0 && !args[0].StartsWith('-') ? "show" : "ls";
        Assert.Equal(ExitCode.Success, harness.Run([.. new[] { "project", verb }, .. args, "--vault", harness.VaultPath]));
        return Lines(harness.Out);
    }

    private static List<string> Lines(string text) =>
        [.. text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>Writes untagged entries through the core directly, the way KeePassXC would.</summary>
    private static void Author(CliHarness harness, params (string GroupPath, string Title, string Password)[] entries)
    {
        using var vault = ClaimedVault.Open(harness.VaultPath, Master);

        foreach (var entry in entries)
        {
            vault.AddEntry(new VaultEntry
            {
                Title = entry.Title,
                Password = entry.Password,
                GroupPath = entry.GroupPath,
            });
        }

        vault.Save();
    }

    private static void SeedVault(CliHarness harness)
    {
        harness.Prompt.Interactive = true;
        harness.Prompt.Enqueue(Master, Master);
        harness.Run("init", harness.VaultPath);

        harness.Stdout.GetStringBuilder().Clear();
        harness.Stderr.GetStringBuilder().Clear();
    }
}
