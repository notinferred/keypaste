using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A <c>.env</c> is planned by name before anything is written: a key the environment has is
/// replaced where it lives, a new one goes on the home entry or the entry named, and applying the
/// plan writes each entry once and nothing else.
/// </summary>
[Trait("Level", "Integration")]
public sealed class EnvImportTests : IDisposable
{
    private static readonly EntryName _home = new("env/dev", "variables");
    private static readonly EntryName _stripe = new("services", "Stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-env-import-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void The_plan_names_each_key_with_its_entry_as_new_replacing_or_unchanged()
    {
        using var vault = Opened(created =>
        {
            ProjectVariables.Set(created, "dev", "SAME", "same-value");
            ProjectVariables.Set(created, "dev", "OLD", "old-value");
            TaggedStripe(created);
        });

        var plan = EnvImport.Plan(new EnvStore(vault), "dev", Parsed("SAME=same-value\nOLD=new-value\nSTRIPE_KEY=sk-new\nFRESH=fresh-value\n"));

        Assert.Null(plan.Refusal);
        Assert.Equal(
            [
                new EnvKeyWrite("FRESH", EnvWriteChange.New, EnvStore.VariableItem("dev", "FRESH"), "FRESH")
                {
                    CreatesItem = true,
                    IsOwnItem = true,
                    Type = FieldType.Secret,
                },
                new EnvKeyWrite("OLD", EnvWriteChange.Replaces, _home, "OLD"),
                new EnvKeyWrite("SAME", EnvWriteChange.Unchanged, _home, "SAME"),
                new EnvKeyWrite("STRIPE_KEY", EnvWriteChange.Replaces, _stripe, "STRIPE_KEY"),
            ],
            plan.Keys);
        Assert.Equal(["FRESH"], plan.Created);
        Assert.Equal(["OLD", "STRIPE_KEY"], plan.Updated);
        Assert.Equal(1, plan.Unchanged);
        Assert.True(plan.CreatesItems);
        Assert.True(plan.WritesAnything);
    }

    [Fact]
    public void Applying_writes_each_entry_once_and_leaves_an_unchanged_one_without_a_revision()
    {
        using var vault = Opened(created =>
        {
            ProjectVariables.Set(created, "dev", "SAME", "same-value");
            TaggedStripe(created);
        });
        var store = new EnvStore(vault);
        var home = vault.ReadHistory(_home)!.Count;
        var stripe = vault.ReadHistory(_stripe)!.Count;
        var plan = EnvImport.Plan(store, "dev", "dev", Parsed("SAME=same-value\nSTRIPE_KEY=sk-new\nSTRIPE_WEBHOOK=whsec-new\nFRESH=fresh-value\n"), _stripe);

        Assert.True(store.TryApply(plan, out var rejection), rejection);
        vault.Save();

        Assert.Equal(
            [
                new EnvVariable("FRESH", "fresh-value"),
                new EnvVariable("SAME", "same-value"),
                new EnvVariable("STRIPE_KEY", "sk-new"),
                new EnvVariable("STRIPE_WEBHOOK", "whsec-new"),
            ],
            EnvResolution.Resolve(vault, "dev", new ManualClock()).Variables);
        Assert.Equal(home, vault.ReadHistory(_home)!.Count);
        Assert.Equal(stripe + 1, vault.ReadHistory(_stripe)!.Count);
        Assert.Equal(["FRESH", "STRIPE_KEY", "STRIPE_WEBHOOK"], vault.Fields(_stripe)!.Select(field => field.Name));
        Assert.Equal(["SAME"], vault.Fields(_home)!.Select(field => field.Name));
    }

    [Fact]
    public void Names_that_differ_only_in_case_refuse_the_whole_import_before_anything_is_written()
    {
        using var vault = Opened(created => ProjectVariables.Set(created, "dev", "TOKEN", "stored"));
        var store = new EnvStore(vault);

        var inFile = EnvImport.Plan(store, "dev", Parsed("KEY=a\nkey=b\n"));
        var againstVault = EnvImport.Plan(store, "dev", Parsed("NEW=a\nToken=b\n"));

        Assert.Equal("the file sets both 'KEY' and 'key', which differ only in case", inFile.Refusal);
        Assert.Equal("'dev/dev' already has 'TOKEN', which differs from 'Token' only in case (env/dev/variables)", againstVault.Refusal);
        Assert.False(againstVault.WritesAnything);
        Assert.False(store.TryApply(againstVault, out _));
        Assert.Equal([new EnvVariable("TOKEN", "stored")], EnvResolution.List(vault, "dev", "dev").Variables);
    }

    [Fact]
    public void A_new_key_no_field_can_be_named_refuses_the_whole_import()
    {
        using var vault = Opened(_ => { });
        var store = new EnvStore(vault);

        var plan = EnvImport.Plan(store, "dev", Parsed("GOOD=1\nkpxc_note=2\n"));

        Assert.StartsWith("'kpxc_note' cannot be a project's variable", plan.Refusal, StringComparison.Ordinal);
        Assert.False(plan.WritesAnything);
        Assert.Empty(vault.ReadEntries());
    }

    [Fact]
    public void A_reference_file_from_env_export_is_refused_and_the_vault_keeps_its_values()
    {
        using var vault = Opened(created =>
        {
            ProjectVariables.Set(created, "dev", "API_KEY", "real-key");
            ProjectVariables.Set(created, "dev", "DATABASE_URL", "postgres://real");
        });
        var store = new EnvStore(vault);
        var exported = "API_KEY=kp://dev/dev/API_KEY\nDATABASE_URL=kp://dev/dev/DATABASE_URL\n";

        var plan = EnvImport.Plan(store, "dev", Parsed(exported));

        Assert.NotNull(plan.Refusal);
        Assert.Contains("names where a value lives", plan.Refusal, StringComparison.Ordinal);
        Assert.False(plan.WritesAnything);
        Assert.False(store.TryApply(plan, out _));
        Assert.Equal(
            [new EnvVariable("API_KEY", "real-key"), new EnvVariable("DATABASE_URL", "postgres://real")],
            EnvResolution.List(vault, "dev", "dev").Variables);
    }

    [Fact]
    public void A_file_with_problems_is_never_planned()
    {
        using var vault = Opened(_ => { });
        Assert.False(DotEnv.TryParse("GOOD=1\nBAD LINE\n", out var document));

        Assert.Throws<ArgumentException>(() => EnvImport.Plan(new EnvStore(vault), "dev", document));
    }

    /// <summary>What another KeePass app would fill in from around the item is an ordinary setting here, so it is saved and resolved as the file has it.</summary>
    [Fact]
    public void A_setting_with_a_percent_name_or_a_group_in_braces_is_taken_as_written()
    {
        const string text = "DATA='%USERPROFILE%\\data'\nTEAM_URL=https://git.example/{GROUP}/repo\n";
        (string, string)[] written = [("DATA", @"%USERPROFILE%\data"), ("TEAM_URL", "https://git.example/{GROUP}/repo")];

        using var vault = Opened(_ => { });
        var store = new EnvStore(vault);
        var plan = EnvImport.Plan(store, "dev", Parsed(text));

        Assert.Null(plan.Refusal);
        Assert.True(store.TryApply(plan, out var rejection), rejection);
        vault.Save();
        Assert.Equal(written, EnvResolution.Resolve(vault, "dev", "dev", TimeProvider.System).Variables.Select(each => (each.Key, each.Value)));
    }

    /// <summary>A line left out is judged like the others, so a review still says what it would do, and the write goes without it.</summary>
    /// <summary>An item already in the project holds its variables, so its field is never offered: no variable links to itself.</summary>
    [Fact]
    public void A_value_with_an_emoji_is_taken_as_written()
    {
        using var vault = Opened(_ => { });

        Assert.Null(EnvImport.Plan(new EnvStore(vault), "dev", Parsed("GREETING=pass \U0001F511 word\n")).Refusal);
    }

    [Theory]
    [InlineData("{REF:P@I:0123456789ABCDEF0123456789ABCDEF}", true)]
    [InlineData("kp:///services/Mail#password", true)]
    [InlineData("{REF:P@I:0123456789ABCDEF\u00010123456789ABCDEF}", true)]
    [InlineData("sk-live\uFFFE-1", true)]
    [InlineData("{CMD:/tool/}", true)]
    [InlineData("{CLIPBOARD}", true)]
    [InlineData("postgres://u:{PASSWORD}@db", false)]
    [InlineData("{S:\U0001F511}", false)]
    public void Text_from_a_file_never_links_a_variable_or_acts_in_another_app(string value, bool isRefused)
    {
        using var vault = Opened(_ => { });

        var imported = EnvImport.Plan(new EnvStore(vault), "dev", Parsed($"LINKED={value}\n"));

        Assert.Equal(isRefused, imported.Refusal is not null);
    }

    /// <summary>An item already in the project holds its variables, so its field is never offered: no variable links to itself.</summary>
    [Fact]
    public void A_link_is_never_offered_to_an_item_already_in_the_project()
    {
        using var vault = Opened(created =>
        {
            TaggedStripe(created);
            created.AddEntry(new VaultEntry { GroupPath = "services", Title = "Billing login", Password = "sk-old" });
        });

        var offer = Assert.Single(EnvImport.LinkOffers(new EnvStore(vault), "dev", Parsed("STRIPE_KEY=sk-old\n")));

        Assert.Equal(new EntryReference(new EntryName("services", "Billing login"), "password"), offer.Value);
    }

    [Fact]
    public void An_items_dotenv_text_is_read_from_its_notes_or_its_one_dotenv_attachment()
    {
        var notes = new EntryName("notes", "From notes");
        var attached = new EntryName("notes", "Attached");
        var plain = new EntryName("notes", "Plain");
        using var vault = Opened(created =>
        {
            created.AddEntry(new VaultEntry { GroupPath = "notes", Title = notes.Title, Notes = "A_KEY=from-notes\n" });
            created.AddEntry(new VaultEntry { GroupPath = "notes", Title = attached.Title, Notes = "not a dotenv at all" });
            using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("B_KEY=from-attachment\n"));
            Assert.True(created.AddAttachment(attached, "prod.env", content, out _));
            created.AddEntry(new VaultEntry { GroupPath = "notes", Title = plain.Title, Notes = "milk, eggs" });
        });

        Assert.True(EnvImport.TryTextOf(vault, notes, out var fromNotes, out var where));
        Assert.Equal(("A_KEY=from-notes\n", "notes"), (fromNotes, where));
        Assert.True(EnvImport.TryTextOf(vault, attached, out var fromAttachment, out where));
        Assert.Equal(("B_KEY=from-attachment\n", "prod.env"), (fromAttachment, where));
        Assert.False(EnvImport.TryTextOf(vault, plain, out _, out _));
        Assert.False(EnvImport.TryTextOf(vault, new EntryName("notes", "Absent"), out _, out _));
        Assert.Equal((true, true, false), (EnvImport.OffersImport(vault, notes), EnvImport.OffersImport(vault, attached), EnvImport.OffersImport(vault, plain)));
    }

    private static DotEnvDocument Parsed(string text)
    {
        Assert.True(DotEnv.TryParse(text, out var document));
        return document;
    }

    private static void TaggedStripe(Vault vault)
    {
        vault.AddEntry(new VaultEntry { GroupPath = _stripe.GroupPath, Title = _stripe.Title, Password = "login" });
        Assert.True(vault.SetFields(_stripe, [new FieldWrite("STRIPE_KEY", "sk-old")]));
        Assert.True(vault.AddTag(_stripe, "env:dev"));
    }

    private Vault Opened(Action<Vault> build)
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".kdbx");

        using (var created = ClaimedVault.Create(path, EnvStoreTests.MasterPassword))
        {
            build(created);
            created.Save();
        }

        return ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
    }
}
