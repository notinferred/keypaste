using Keypaste.Core.Requests;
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
                    Type = FieldTypeGuesser.Guess("FRESH", "fresh-value", isProtected: false),
                    TypeGuessed = true,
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

    [Fact]
    public void A_paste_is_shown_row_by_row_by_name_and_saving_writes_only_what_it_showed()
    {
        using var vault = Opened(created =>
        {
            ProjectVariables.Set(created, "dev", "SAME", "same-value");
            ProjectVariables.Set(created, "dev", "OLD", "old-value");
            TaggedStripe(created);
            Assert.True(created.AddTag(_stripe, "env:dev:staging"));
        });
        var store = new EnvStore(vault);

        var plan = EnvImport.PlanText(store, "dev", "dev", "SAME=same-value\nOLD=new-value\nSTRIPE_KEY=sk-new\nFRESH=fresh-value\n");

        Assert.Null(plan.Refusal);
        Assert.False(plan.RefusesAny);
        Assert.Equal(
            [
                new EnvPasteRow("SAME", 1, EnvPasteChange.Unchanged, string.Empty) { Entry = _home },
                new EnvPasteRow("OLD", 2, EnvPasteChange.Replaces, string.Empty) { Entry = _home },
                new EnvPasteRow("STRIPE_KEY", 3, EnvPasteChange.Replaces, string.Empty) { Entry = _stripe, AlsoIn = [new("dev", "staging")] },
                new EnvPasteRow("FRESH", 4, EnvPasteChange.New, string.Empty)
                {
                    Entry = EnvStore.VariableItem("dev", "FRESH"),
                    IsOwnItem = true,
                    Type = FieldTypeGuesser.Guess("FRESH", "fresh-value", isProtected: false),
                    TypeGuessed = true,
                },
            ],
            plan.Rows);
        Assert.True(store.TryApply(plan.Write, out var rejection), rejection);
        Assert.Equal("new-value", vault.ReadField(_home, "OLD"), StringComparer.Ordinal);
        Assert.Equal("sk-new", vault.ReadField(_stripe, "STRIPE_KEY"), StringComparer.Ordinal);
        Assert.Equal("fresh-value", vault.ReadField(EnvStore.VariableItem("dev", "FRESH"), "FRESH"), StringComparer.Ordinal);
    }

    [Fact]
    public void One_typed_line_into_an_empty_stage_creates_the_variables_own_item_typed()
    {
        using var vault = Opened(_ => { });
        var store = new EnvStore(vault);

        var plan = EnvImport.PlanText(store, "dev", "staging", "API_KEY=abc");

        var created = new EntryName("env/dev", "API_KEY");
        Assert.Equal([new EnvPasteRow("API_KEY", 1, EnvPasteChange.New, string.Empty) { Entry = created, IsOwnItem = true, Type = FieldType.Secret, TypeGuessed = true }], plan.Rows);
        Assert.True(plan.Write.CreatesItems);
        Assert.True(store.TryApply(plan.Write, out var rejection), rejection);
        Assert.Equal(["env:dev:staging"], vault.Tags(created));
    }

    [Fact]
    public void A_refused_line_is_named_with_its_reason_and_never_its_value_and_the_rest_are_still_saved()
    {
        using var vault = Opened(created => ProjectVariables.Set(created, "dev", "TOKEN", "old-token"));
        var store = new EnvStore(vault);

        var plan = EnvImport.PlanText(
            store,
            "dev",
            "dev",
            "GOOD=good-secret\nREF=kp://dev/dev/OTHER\nToken=case-secret\nlower_case=lower-secret\nMIXED=1\nMixed=2\nkpxc_note=kept-secret\n");

        Assert.Null(plan.Refusal);
        Assert.True(plan.RefusesAny);
        Assert.Equal(
            [
                ("GOOD", EnvPasteChange.New),
                ("REF", EnvPasteChange.Refused),
                ("Token", EnvPasteChange.Refused),
                ("lower_case", EnvPasteChange.New),
                ("MIXED", EnvPasteChange.Refused),
                ("Mixed", EnvPasteChange.Refused),
                ("kpxc_note", EnvPasteChange.Refused),
            ],
            plan.Rows.Select(row => (row.Key, row.Change)));
        Assert.Contains("kp:// reference", plan.Rows[1].Reason, StringComparison.Ordinal);
        Assert.Contains("only in case", plan.Rows[2].Reason, StringComparison.Ordinal);
        Assert.Contains("only in case", plan.Rows[4].Reason, StringComparison.Ordinal);
        Assert.Contains("KPEX_, KPXC_ or KP2A_", plan.Rows[6].Reason, StringComparison.Ordinal);
        Assert.All(plan.Rows.Where(row => row.Change == EnvPasteChange.Refused), row => Assert.NotEmpty(row.Reason));
        Assert.All(plan.Rows, row => Assert.DoesNotContain("secret", row.Reason, StringComparison.Ordinal));

        Assert.Equal(["GOOD", "lower_case"], plan.Write.Created);
        Assert.True(store.TryApply(plan.Write, out var rejection), rejection);
        Assert.Equal(["TOKEN"], vault.Fields(_home)!.Select(field => field.Name));
        Assert.Equal("good-secret", vault.ReadField(EnvStore.VariableItem("dev", "GOOD"), "GOOD"), StringComparer.Ordinal);
        Assert.Equal("lower-secret", vault.ReadField(EnvStore.VariableItem("dev", "lower_case"), "lower_case"), StringComparer.Ordinal);
    }

    [Fact]
    public void A_paste_with_an_unreadable_line_saves_nothing_and_never_shows_a_value()
    {
        using var vault = Opened(_ => { });

        var plan = EnvImport.PlanText(new EnvStore(vault), "dev", "dev", "GOOD=1\nBAD LINE hunter2\nQUOTED=\"never-closed-secret\n");

        Assert.NotNull(plan.Refusal);
        Assert.False(plan.WritesAnything);
        Assert.Empty(plan.Write.Keys);
        Assert.All(plan.Rows, row => Assert.Equal((string.Empty, EnvPasteChange.Refused), (row.Key, row.Change)));
        Assert.Equal([2, 3], plan.Rows.Select(row => row.Line));
        Assert.DoesNotContain("hunter2", plan.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("never-closed-secret", plan.Refusal, StringComparison.Ordinal);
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
    public void Text_from_a_file_or_a_paste_never_links_a_variable_or_acts_in_another_app(string value, bool refusedInATerminal)
    {
        using var vault = Opened(_ => { });
        var store = new EnvStore(vault);

        var pasted = EnvImport.PlanText(store, "dev", "dev", $"LINKED={value}\nFRESH=1\n");
        var imported = EnvImport.Plan(store, "dev", Parsed($"LINKED={value}\n"));

        Assert.Equal([EnvPasteChange.Refused, EnvPasteChange.New], pasted.Rows.Select(row => row.Change));
        Assert.Contains("LINKED", pasted.Rows[0].Reason, StringComparison.Ordinal);
        Assert.Null(pasted.Write.For("LINKED"));
        Assert.Equal(value.Any(letter => letter is '\u0001' or '\uFFFE'), pasted.Rows[0].Reason == "LINKED holds a character keypaste can't store");
        Assert.Equal(value.StartsWith("{C", StringComparison.Ordinal), pasted.Rows[0].Reason == "LINKED " + SaveRequestRules.Acts);
        Assert.Equal(refusedInATerminal, imported.Refusal is not null);
    }

    /// <summary>What another KeePass app would fill in from around the item is an ordinary setting here, so it is saved and resolved as the file has it.</summary>
    [Fact]
    public void A_setting_with_a_percent_name_or_a_group_in_braces_is_taken_as_written_from_a_file_and_a_paste()
    {
        const string text = "DATA='%USERPROFILE%\\data'\nTEAM_URL=https://git.example/{GROUP}/repo\n";
        (string, string)[] written = [("DATA", @"%USERPROFILE%\data"), ("TEAM_URL", "https://git.example/{GROUP}/repo")];

        foreach (var pasted in new[] { false, true })
        {
            using var vault = Opened(_ => { });
            var store = new EnvStore(vault);
            var plan = pasted ? EnvImport.PlanText(store, "dev", "dev", text).Write : EnvImport.Plan(store, "dev", Parsed(text));

            Assert.Null(plan.Refusal);
            Assert.True(store.TryApply(plan, out var rejection), rejection);
            vault.Save();
            Assert.Equal(written, EnvResolution.Resolve(vault, "dev", "dev", TimeProvider.System).Variables.Select(each => (each.Key, each.Value)));
        }
    }

    [Fact]
    public void A_value_with_an_emoji_is_taken_from_a_file_and_a_paste()
    {
        using var vault = Opened(_ => { });
        var store = new EnvStore(vault);
        const string text = "GREETING=pass \U0001F511 word\n";

        Assert.Equal(EnvPasteChange.New, Assert.Single(EnvImport.PlanText(store, "dev", "dev", text).Rows).Change);
        Assert.Null(EnvImport.Plan(store, "dev", Parsed(text)).Refusal);
    }

    [Theory]
    [InlineData("dev", "dev", "")]
    [InlineData("dev", "dev", "# only a comment\n\n")]
    [InlineData("dev", "Not A Stage", "A=1")]
    [InlineData("", "dev", "A=1")]
    public void A_paste_with_nothing_to_save_or_no_valid_stage_is_refused_whole(string project, string stage, string text)
    {
        using var vault = Opened(_ => { });

        var plan = EnvImport.PlanText(new EnvStore(vault), project, stage, text);

        Assert.NotNull(plan.Refusal);
        Assert.False(plan.WritesAnything);
        Assert.Equal(plan.Refusal, plan.Write.Refusal);
    }

    [Fact]
    public void A_paste_types_each_new_line_and_offers_a_link_only_where_one_other_items_field_holds_the_value()
    {
        using var vault = Opened(created =>
        {
            created.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Password = "smtp-link-secret" });
            created.AddEntry(new VaultEntry { GroupPath = "services", Title = "Twin A", Password = "twin-link-secret" });
            created.AddEntry(new VaultEntry { GroupPath = "services", Title = "Twin B", Password = "twin-link-secret" });
            created.AddEntry(new VaultEntry { GroupPath = "services", Title = "Flags", Password = "true" });
        });
        var store = new EnvStore(vault);

        var plan = EnvImport.PlanText(store, "dev", "dev", "SMTP_PASSWORD=smtp-link-secret\nTWIN=twin-link-secret\nDEBUG=true\nSITE=https://example.com\n");

        Assert.Equal(
            [
                ("SMTP_PASSWORD", (FieldType?)FieldType.Secret, true, (EntryReference?)new EntryReference(new EntryName("services", "Mail"), "password")),
                ("TWIN", FieldType.Secret, true, null),
                ("DEBUG", FieldType.Checkbox, true, null),
                ("SITE", FieldType.Url, true, null),
            ],
            plan.Rows.Select(row => (row.Key, row.Type, row.TypeGuessed, row.LinkTo)));
        Assert.All(plan.Rows, row => Assert.False(row.IsLinked));

        var linked = EnvImport.PlanText(store, "dev", "dev", "SMTP_PASSWORD=smtp-link-secret\nDEBUG=true\n", new() { Linked = new HashSet<string>(StringComparer.Ordinal) { "SMTP_PASSWORD", "DEBUG" } });

        Assert.Equal(
            [("SMTP_PASSWORD", (FieldType?)FieldType.Reference, false, true), ("DEBUG", FieldType.Checkbox, true, false)],
            linked.Rows.Select(row => (row.Key, row.Type, row.TypeGuessed, row.IsLinked)));
        Assert.True(store.TryApply(linked.Write, out var rejection), rejection);
        var item = EnvStore.VariableItem("dev", "SMTP_PASSWORD");
        var mail = new EntryName("services", "Mail");
        Assert.Equal(FieldReferences.To(mail with { Uuid = vault.EntryUuid(mail) }, "password"), vault.ReadField(item, "SMTP_PASSWORD"));
        Assert.Equal(FieldType.Reference, vault.TypeOfCustom(item, "SMTP_PASSWORD"));
        Assert.Equal(FieldType.Checkbox, vault.TypeOfCustom(EnvStore.VariableItem("dev", "DEBUG"), "DEBUG"));
    }

    /// <summary>A line left out is judged like the others, so a review still says what it would do, and the write goes without it.</summary>
    [Fact]
    public void A_line_left_out_is_judged_and_never_written()
    {
        using var vault = Opened(TaggedStripe);
        var store = new EnvStore(vault);
        var before = vault.ReadField(_stripe, "STRIPE_KEY");
        const string text = "STRIPE_KEY=sk-new\nPORT=8080\nDEBUG=true\n";

        var plan = EnvImport.PlanText(store, "dev", "dev", text, new()
        {
            LeftOut = new HashSet<string>(StringComparer.Ordinal) { "STRIPE_KEY", "DEBUG" },
            Types = new Dictionary<string, FieldType>(StringComparer.Ordinal) { ["PORT"] = FieldType.Secret },
        });

        Assert.Equal(
            [("STRIPE_KEY", EnvPasteChange.Replaces, true), ("PORT", EnvPasteChange.New, false), ("DEBUG", EnvPasteChange.New, true)],
            plan.Rows.Select(row => (row.Key, row.Change, row.IsLeftOut)));
        Assert.NotEqual(EnvImport.PlanText(store, "dev", "dev", text).Rows, plan.Rows);
        Assert.True(plan.WritesAnything);
        Assert.True(store.TryApply(plan.Write, out var rejection), rejection);
        Assert.Equal(before, vault.ReadField(_stripe, "STRIPE_KEY"));
        Assert.Equal(FieldType.Secret, vault.TypeOfCustom(EnvStore.VariableItem("dev", "PORT"), "PORT"));
        Assert.Null(vault.Fields(EnvStore.VariableItem("dev", "DEBUG")));

        var none = EnvImport.PlanText(store, "dev", "dev", "DEBUG=true\n", new() { LeftOut = new HashSet<string>(StringComparer.Ordinal) { "DEBUG" } });
        Assert.False(none.WritesAnything);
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
        var store = new EnvStore(vault);

        var row = Assert.Single(EnvImport.PlanText(store, "dev", "dev", "STRIPE_KEY=sk-old").Rows);

        Assert.Equal(new EntryReference(new EntryName("services", "Billing login"), "password"), row.LinkTo);
        Assert.DoesNotContain(EnvImport.LinkOffers(store, "dev", Parsed("STRIPE_KEY=sk-old\n")).Values, link => link.Entry == _stripe);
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
