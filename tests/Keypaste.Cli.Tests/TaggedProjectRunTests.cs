using System.Text;
using KeePassLib;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Cli.Tests;

/// <summary>
/// <c>run</c>, <c>project export</c> and <c>project diff</c> on a project whose variables are tagged entries'
/// fields, beside an untagged <c>env/&lt;project&gt;/OLD_KEY</c> as 0.3.0 wrote a variable, which
/// is no variable. Against KeePassXC by <c>Keypaste.Core.Tests.KeePassXC.ProjectsTests</c>.
/// </summary>
[Trait("Level", "Integration")]
public sealed class TaggedProjectRunTests : IDisposable
{
    private const string _master = "tagged-run-master";

    private readonly CliHarness _harness = new();

    public TaggedProjectRunTests()
    {
        _harness.SeedVault(_master, ("services/Stripe", "stripe-login-c1b"), ("services/Database", "database-login-c1b"));

        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = "OLD_KEY", Password = "old-value-c1b" });
        vault.SetFields(new EntryName("services", "Stripe"), [new FieldWrite("STRIPE_SECRET_KEY", "stripe-value-c1b"), new FieldWrite("Region", "eu", Protect: false)]);
        vault.SetFields(new EntryName("services", "Database"), [new FieldWrite("DATABASE_URL", "dev-db-c1b")]);
        vault.AddTag(new EntryName("services", "Stripe"), "env:billing");
        vault.AddTag(new EntryName("services", "Stripe"), "env:billing:staging");
        vault.AddTag(new EntryName("services", "Database"), "env:billing");
        vault.Save();
    }

    public void Dispose() => _harness.Dispose();

    private int Run(params string[] args)
    {
        _harness.Stdout.GetStringBuilder().Clear();
        _harness.Stderr.GetStringBuilder().Clear();
        _harness.Prompt.Enqueue(_master);

        // keypaste's own options go before run's --, which hands everything after it to the child.
        var separator = Array.IndexOf(args, "--");
        return _harness.Run(separator < 0
            ? [.. args, "--vault", _harness.VaultPath]
            : [.. args[..separator], "--vault", _harness.VaultPath, .. args[separator..]]);
    }

    private void Edit(Action<Vault> change)
    {
        using var vault = ClaimedVault.Open(_harness.VaultPath, _master);
        change(vault);
        vault.Save();
    }

    [Fact]
    public void Run_gives_the_child_exactly_the_tagged_fields_and_nothing_from_an_untagged_env_entry()
    {
        _harness.AssertExit(ExitCode.Success, Run("run", "billing", "--", "node"));

        var environment = _harness.ProcessLauncher.Environment;
        Assert.Equal("stripe-value-c1b", environment["STRIPE_SECRET_KEY"]);
        Assert.Equal("dev-db-c1b", environment["DATABASE_URL"]);
        Assert.False(environment.ContainsKey("OLD_KEY"));
        Assert.DoesNotContain("old-value-c1b", environment.Values);
        Assert.False(environment.ContainsKey("Region"));
        Assert.DoesNotContain("-c1b", _harness.Out + _harness.Err, StringComparison.Ordinal);

        _harness.AssertExit(ExitCode.Success, Run("run", "billing", "--stage", "staging", "--", "node"));
        Assert.Equal("stripe-value-c1b", _harness.ProcessLauncher.Environment["STRIPE_SECRET_KEY"]);
        Assert.False(_harness.ProcessLauncher.Environment.ContainsKey("DATABASE_URL"));
    }

    [Fact]
    public void Get_reads_the_untagged_env_entry_as_an_ordinary_entry()
    {
        _harness.AssertExit(ExitCode.Success, Run("get", "env/billing/OLD_KEY", "--reveal"));

        Assert.Equal("old-value-c1b", _harness.Out.Trim());
    }

    public static TheoryData<string, string[]> Refusals => new()
    {
        { "two-entries", ["STRIPE_SECRET_KEY is on more than one item with different values (services/Database, services/Stripe); the person picks the one this stage uses"] },
        { "expired", ["DATABASE_URL expired 2020-01-02 03:04:05Z (services/Database)"] },
        { "placeholder", [$"DATABASE_URL {new PlaceholderRefusal("{TOTP}", "keypaste does not fill in").Reason} (services/Database)"] },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Each_refusal_starts_nothing_and_names_its_entries(string cause, string[] said)
    {
        Edit(vault =>
        {
            switch (cause)
            {
                case "two-entries":
                    vault.SetFields(new EntryName("services", "Database"), [new FieldWrite("STRIPE_SECRET_KEY", "second-value-c1b")]);
                    break;
                case "expired":
                    vault.SetExpiryUnchecked(new EntryName("services", "Database"), new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
                    break;
                default:
                    vault.SetFields(new EntryName("services", "Database"), [new FieldWrite("DATABASE_URL", "postgres://u:{TOTP}@db-c1b")]);
                    break;
            }
        });

        _harness.AssertExit(ExitCode.InternalError, Run("run", "billing", "--", "node"));

        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Contains("'billing/dev' cannot be used, so nothing was started", _harness.Err, StringComparison.Ordinal);

        foreach (var text in said)
        {
            Assert.Contains(text, _harness.Err, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("-c1b", _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>One link that gives no value stops the whole stage before anything starts, whatever broke it; the item back from Trash starts it again.</summary>
    [Theory]
    [InlineData("deleted", "is a reference to an item the vault no longer has")]
    [InlineData("gone", "is a reference to an item the vault no longer has")]
    [InlineData("field", "is a reference to a field its item doesn't have")]
    [InlineData("two of one name", "is a reference to a name more than one item has")]
    [InlineData("loop", "is a reference that leads back to itself")]
    [InlineData("by title", "is a reference keypaste doesn't follow")]
    public void A_link_that_gives_no_value_starts_nothing(string cause, string said)
    {
        var stripe = new EntryName("services", "Stripe");
        var other = new EntryName("services", "Sentry");
        Edit(vault =>
        {
            vault.AddEntry(new VaultEntry { GroupPath = other.GroupPath, Title = other.Title });
            Assert.True(vault.SetFields(other, [new FieldWrite("DSN", "sentry-c1b")]));
            var link = FieldReferences.To(other with { Uuid = vault.EntryUuid(other) }, cause == "loop" ? "AGAIN" : "DSN");
            Assert.True(vault.SetFields(stripe, [new FieldWrite("SENTRY_DSN", cause switch { "two of one name" => "kp:///services/Sentry#DSN", "by title" => "{REF:P@T:Sentry}", _ => link })]));

            switch (cause)
            {
                case "field":
                    Assert.True(vault.RemoveField(other, "DSN"));
                    break;
                case "two of one name":
                    vault.AddEntry(new VaultEntry { GroupPath = other.GroupPath, Title = other.Title });
                    break;
                case "loop":
                    Assert.True(vault.SetFields(other, [new FieldWrite("AGAIN", link)]));
                    break;
                case "deleted" or "gone":
                    vault.RemoveEntry(other);
                    break;
            }

            if (cause == "gone")
            {
                vault.EmptyRecycleBin();
            }
        });

        _harness.AssertExit(ExitCode.InternalError, Run("run", "billing", "--", "node"));

        Assert.Empty(_harness.ProcessLauncher.Started);
        Assert.Contains("'billing/dev' cannot be used, so nothing was started", _harness.Err, StringComparison.Ordinal);
        Assert.Contains($"SENTRY_DSN {said}", _harness.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("-c1b", _harness.Out + _harness.Err, StringComparison.Ordinal);

        if (cause == "deleted")
        {
            Edit(vault => Assert.Equal(RestoreOutcome.Restored, vault.RestoreRecycled(Assert.Single(vault.ReadRecycled()).Id)));
            _harness.AssertExit(ExitCode.Success, Run("run", "billing", "--", "node"));
            Assert.Equal("sentry-c1b", _harness.ProcessLauncher.Environment["SENTRY_DSN"]);
        }
    }

    [Fact]
    public void Run_gives_the_child_a_value_with_its_own_entrys_placeholders_filled_in()
    {
        Edit(vault => vault.SetFields(new EntryName("services", "Database"), [new FieldWrite("DATABASE_URL", "postgres://u:{PASSWORD}@db-c1b")]));

        _harness.AssertExit(ExitCode.Success, Run("run", "billing", "--", "node"));

        Assert.Equal("postgres://u:database-login-c1b@db-c1b", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.Equal("stripe-value-c1b", _harness.ProcessLauncher.Environment["STRIPE_SECRET_KEY"]);
        Assert.DoesNotContain("-c1b", _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    /// <summary>A Database item's DATABASE_URL, as New item builds it, fills in from its own Host, Port and Database fields for the child.</summary>
    [Fact]
    public void Run_gives_the_child_a_database_url_built_from_its_items_host_port_and_database()
    {
        Edit(vault => vault.SetFields(
            new EntryName("services", "Database"),
            [
                new FieldWrite(DatabaseEngines.UrlField, "postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}"),
                new FieldWrite(IndexedEntry.HostField, "db-c1b.internal", Protect: false),
                new FieldWrite(DatabaseEngines.PortField, "5432", Protect: false),
                new FieldWrite(DatabaseEngines.DatabaseField, "billing", Protect: false),
            ]));

        _harness.AssertExit(ExitCode.Success, Run("run", "billing", "--", "node"));

        Assert.Equal("postgresql://:database-login-c1b@db-c1b.internal:5432/billing", _harness.ProcessLauncher.Environment["DATABASE_URL"]);
        Assert.False(_harness.ProcessLauncher.Environment.ContainsKey("Host"));
        Assert.DoesNotContain("-c1b", _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_seals_a_file_whose_run_loads_each_tagged_field_and_no_untagged_env_entry()
    {
        _harness.AssertExit(ExitCode.Success, Run("project", "export", "billing", "--stdout"));

        Assert.StartsWith("[billing id=", _harness.Out, StringComparison.Ordinal);

        Assert.DoesNotContain("OLD_KEY", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("Region", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("-c1b", _harness.Out + _harness.Err, StringComparison.Ordinal);

        var file = Path.Combine(Path.GetDirectoryName(_harness.VaultPath)!, ".env.keypaste");
        File.WriteAllText(file, _harness.Out);
        _harness.AssertExit(ExitCode.Success, Run("run", "--env-file", file, "--stage", "dev", "--", "node"));
        Assert.Equal("stripe-value-c1b", _harness.ProcessLauncher.Environment["STRIPE_SECRET_KEY"]);
        Assert.True(_harness.ProcessLauncher.Environment.ContainsKey("DATABASE_URL"));
        Assert.False(_harness.ProcessLauncher.Environment.ContainsKey("OLD_KEY"));
    }

    [Fact]
    public void Export_refuses_a_key_two_entries_hold()
    {
        Edit(vault => vault.SetFields(new EntryName("services", "Database"), [new FieldWrite("STRIPE_SECRET_KEY", "second-value-c1b")]));

        _harness.AssertExit(ExitCode.InternalError, Run("project", "export", "billing", "--stdout"));

        Assert.Contains("STRIPE_SECRET_KEY is on more than one item (services/Database, services/Stripe)", _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Out);
    }

    [Fact]
    public void A_plaintext_export_refuses_a_custom_field_named_like_a_standard_one()
    {
        AddCustomString("Stripe", "PASSWORD", "custom-password-c1b");
        var path = Path.Combine(Path.GetDirectoryName(_harness.VaultPath)!, "billing.env");
        const string said = "PASSWORD is a custom field named like a standard one, which keypaste never releases (services/Stripe); nothing was written.";

        _harness.AssertExit(ExitCode.InternalError, Run("project", "export", "billing", "--dotenv", "--stdout"));
        Assert.Contains(said, _harness.Err, StringComparison.Ordinal);
        Assert.Empty(_harness.Out);

        _harness.AssertExit(ExitCode.InternalError, Run("project", "export", "billing", path, "--dotenv", "--yes"));
        Assert.Contains(said, _harness.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
        Assert.DoesNotContain("-c1b", _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_compares_the_tagged_environments_key_names()
    {
        _harness.AssertExit(ExitCode.Success, Run("project", "diff", "billing", "dev", "staging"));

        Assert.Contains("DATABASE_URL", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("missing in staging", _harness.Out, StringComparison.Ordinal);
        Assert.Contains("same value in dev and staging", _harness.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("-c1b", _harness.Out + _harness.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Ls_names_each_tagged_entry_with_its_variables()
    {
        _harness.AssertExit(ExitCode.Success, Run("project", "show", "billing"));

        Assert.Equal(
            "  dev\n    services/Database\n      DATABASE_URL\n    services/Stripe\n      STRIPE_SECRET_KEY\n  staging\n    services/Stripe\n      STRIPE_SECRET_KEY\n",
            _harness.Out.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Ls_lists_the_profiles_and_one_environment_from_tags()
    {
        _harness.AssertExit(ExitCode.Success, Run("project", "show", "billing", "--stages"));
        Assert.Equal("dev\nstaging\n", _harness.Out.ReplaceLineEndings("\n"));

        _harness.AssertExit(ExitCode.Success, Run("project", "show", "billing", "--stage", "staging"));
        Assert.Equal("  staging\n    services/Stripe\n      STRIPE_SECRET_KEY\n", _harness.Out.ReplaceLineEndings("\n"));

        _harness.AssertExit(ExitCode.Success, Run("project", "show", "billing", "--stage", "staging", "--json"));
        Assert.Contains("\"keys\":[\"STRIPE_SECRET_KEY\"]", _harness.Out.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);

        _harness.AssertExit(ExitCode.NotFound, Run("project", "show", "billing", "--stage", "qa"));
    }

    [Fact]
    public void Ls_lists_a_tagged_entry_under_env_by_its_fields_and_not_the_untagged_one_beside_it()
    {
        Edit(vault =>
        {
            var home = new EntryName("env/billing", ".env");
            vault.AddEntry(new VaultEntry { GroupPath = "env/billing", Title = ".env", Password = string.Empty });
            vault.SetFields(home, [new FieldWrite("HOME_KEY", "home-value-c1b")]);
            vault.AddTag(home, "env:billing");
        });

        _harness.AssertExit(ExitCode.Success, Run("project", "show", "billing"));

        var listed = _harness.Out.ReplaceLineEndings("\n");
        Assert.StartsWith("  dev\n    env/billing/HOME_KEY\n      HOME_KEY\n", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("OLD_KEY", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("warning", _harness.Err, StringComparison.Ordinal);
    }

    // keypaste never writes a custom field named like a standard one, but KeePassXC can.
    private void AddCustomString(string title, string field, string value)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_master), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(_harness.VaultPath), key, null);
            var entry = database.RootGroup.GetEntries(true).Single(candidate => candidate.Strings.ReadSafe(PwDefs.TitleField) == title);
            entry.Strings.Set(field, new ProtectedString(true, value));
            database.Save(null);
        }
        finally
        {
            database.Close();
        }
    }
}
