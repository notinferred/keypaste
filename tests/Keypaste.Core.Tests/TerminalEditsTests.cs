using Keypaste.Core.Editing;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The edits the CLI's saving verbs make and a vault's holder makes for them: each is checked
/// and applied by the same code, refused in the CLI's words, previewed by name only, and never saved here.
/// </summary>
[Trait("Level", "Integration")]
public sealed class TerminalEditsTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _sentinel = "EDIT-SENTINEL-6f2a";

    private static readonly EntryName _stripe = new("api", "Stripe");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-edit-tests-").FullName;
    private readonly string _path;
    private readonly Vault _vault;
    private readonly EditScene _scene;

    public TerminalEditsTests()
    {
        _path = Path.Combine(_directory, "edits.kdbx");
        _vault = ClaimedVault.Create(_path, _master);
        _vault.AddEntry(new VaultEntry { Title = _stripe.Title, GroupPath = _stripe.GroupPath, Password = "login-password" });
        _vault.Save();
        _scene = new EditScene(DateTimeOffset.UnixEpoch);
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private EditCheck Check(TerminalEdit edit) => TerminalEdits.Check(_vault, edit, _scene);

    private EditResult Apply(TerminalEdit edit, EditPreview? shown = null) => TerminalEdits.Apply(_vault, edit, _scene, shown);

    private void AssertUnsavedAndFileUntouched(byte[] before)
    {
        Assert.Equal(VaultSaveStatus.Unsaved, _vault.SaveState().Status);
        Assert.Equal(before, File.ReadAllBytes(_path));
    }

    private static void AssertNoValue(EditPreview preview)
    {
        Assert.DoesNotContain(preview.Changes, sentence => sentence.Contains(_sentinel, StringComparison.Ordinal));
        Assert.DoesNotContain(_sentinel, preview.Item, StringComparison.Ordinal);
    }

    [Fact]
    public void A_shared_item_previews_its_title_sender_and_field_names_and_takes_the_first_free_title()
    {
        _vault.AddEntry(new VaultEntry { Title = "github", Password = "held" });
        var payload = new SharePayload("github", [new("password", _sentinel, FieldType.Secret), new("notes", "{CMD:x}", FieldType.Note), new("Title", "b", FieldType.Text)], DateTimeOffset.UnixEpoch);
        var edit = new AddSharedItem(null, payload, "sam@acme.dev");

        var preview = Check(edit).Preview!;

        AssertNoValue(preview);
        Assert.Equal("github (2)", preview.Item);
        Assert.Equal("Creates github (2) from a share link sam@acme.dev sent, holding its password, notes and Title.", preview.Changes[0]);
        Assert.Contains("Leaves out Title, a field keypaste does not write.", preview.Changes);
        var done = Apply(edit, preview).Done!;
        Assert.Equal((EditOutcome.Created, "github (2)"), (done.Outcome, done.Item));
        Assert.Equal(_sentinel, _vault.Find(new EntryName(string.Empty, "github (2)"))!.Password);
        Assert.Equal(EditRefusalKind.Invalid, Check(edit with { Title = "github" }).Refusal!.Kind);
    }

    [Fact]
    public void Add_previews_by_name_creates_the_item_and_saves_nothing()
    {
        var before = File.ReadAllBytes(_path);
        var edit = new AddItem(new EntryName("work", "github"), "octo", string.Empty, string.Empty, NewSecret.Of(_sentinel));

        var preview = Check(edit).Preview!;
        AssertNoValue(preview);
        Assert.Equal(["Creates work/github with the password the terminal sent, and the username the terminal sent."], preview.Changes);

        var done = Apply(edit).Done!;

        Assert.Equal(EditOutcome.Created, done.Outcome);
        Assert.Equal("work/github", done.Item);
        Assert.Equal(_sentinel, _vault.Find(new EntryName("work", "github"))!.Password);
        AssertUnsavedAndFileUntouched(before);
    }

    [Fact]
    public void Add_refuses_an_item_that_exists_in_the_CLIs_words()
    {
        var refusal = Check(new AddItem(_stripe, string.Empty, string.Empty, string.Empty, null)).Refusal!;

        Assert.Equal(new EditRefusal(EditRefusalKind.Invalid, "'api/Stripe' already exists"), refusal);
    }

    [Fact]
    public void Set_replaces_the_password_and_keeps_the_old_one_in_history()
    {
        var edit = new SetPassword(_stripe, NewSecret.Of(_sentinel));

        var preview = Check(edit).Preview!;
        AssertNoValue(preview);
        Assert.False(preview.Creates);

        Assert.Equal(EditOutcome.Updated, Apply(edit).Done!.Outcome);
        Assert.Equal(_sentinel, _vault.Find(_stripe)!.Password);
        Assert.Contains(_vault.ReadHistory(_stripe)!, revision => revision.Fields.Password == "login-password");
    }

    [Fact]
    public void Set_creates_an_item_that_is_not_there()
    {
        var name = new EntryName("work", "new");

        Assert.Equal(EditOutcome.Created, Apply(new SetPassword(name, NewSecret.Of("v"))).Done!.Outcome);
        Assert.Equal("v", _vault.Find(name)!.Password);
    }

    /// <summary>A path two items answer to is refused, so a write never lands on whichever the vault lists first.</summary>
    [Fact]
    public void Set_refuses_a_path_two_items_answer_to()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "a", Title = "b/c", Password = "slashed" });
        _vault.AddEntry(new VaultEntry { GroupPath = "a/b", Title = "c", Password = "nested" });

        Assert.Throws<VaultException>(() => Check(new SetPassword(new EntryName("a/b", "c"), null)));
        Assert.Throws<VaultException>(() => Check(new SetDetails(new EntryName("a/b", "c"), "u", null, null, null)));
    }

    /// <summary>Creating an item whose path another already answers to is allowed, as KeePassXC allows it, and says what it costs.</summary>
    [Fact]
    public void Set_beside_an_item_sharing_its_path_says_the_path_then_names_two()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "a", Title = "b/c", Password = "slashed" });
        var edit = new SetPassword(new EntryName("a/b", "c"), NewSecret.Of("v"));

        var preview = Check(edit).Preview!;
        Assert.True(preview.SharesPath);
        Assert.Contains("a/b/c then names two items, and keypaste get refuses that path until one is renamed.", preview.Changes);

        var done = Apply(edit).Done!;
        Assert.Equal(EditOutcome.Created, done.Outcome);
        Assert.True(done.SharesPath);
    }

    [Fact]
    public void Set_details_creates_an_item_with_what_it_names_and_its_password()
    {
        var name = new EntryName("work", "github");
        var edit = new SetDetails(name, "octo", "https://github.example", _sentinel, NewSecret.Of(_sentinel));

        var preview = Check(edit).Preview!;
        AssertNoValue(preview);
        Assert.True(preview.Creates);
        Assert.Equal(["Creates work/github with the username 'octo', the website 'https://github.example', the notes the terminal sent and the password the terminal sent."], preview.Changes);

        var done = Apply(edit).Done!;
        Assert.Equal((EditAction.SetDetails, EditOutcome.Created), (done.Action, done.Outcome));
        Assert.Equal(["username", "url", "notes", "password"], done.Names);

        var entry = _vault.Find(name)!;
        Assert.Equal(("octo", "https://github.example", _sentinel, _sentinel), (entry.Username, entry.Url, entry.Notes, entry.Password));
    }

    /// <summary>
    /// A new item is never made without a password. The refusal is the item's absence, given before anyone is asked, which
    /// is how a terminal learns to ask for the password while the app holds the vault.
    /// </summary>
    [Fact]
    public void Set_details_without_a_password_refuses_a_new_item_as_not_there_yet()
    {
        var before = File.ReadAllBytes(_path);
        var edit = new SetDetails(new EntryName("work", "github"), "octo", null, null, null);

        var refusal = Check(edit).Refusal!;
        Assert.Equal(EditRefusalKind.NotFound, refusal.Kind);
        Assert.Equal("no item 'work/github' yet; creating it needs its password, which --password asks for and --generate makes", refusal.Reason);
        Assert.Equal(EditRefusalKind.NotFound, Apply(edit).Refusal!.Kind);
        Assert.Null(_vault.Find(new EntryName("work", "github")));
        Assert.Equal(before, File.ReadAllBytes(_path));
        Assert.Null(Check(new SetDetails(_stripe, "octo", null, null, null)).Refusal);
    }

    [Fact]
    public void Set_details_sets_only_what_it_names_and_keeps_the_rest_in_history()
    {
        _vault.UpdateEntry(_vault.Find(_stripe)! with { Username = "old-user", Url = "https://stripe.example", Notes = "kept" });
        var edit = TerminalEdits.Generate(new SetDetails(_stripe, "new-user", string.Empty, null, NewSecret.Generated(SecretRecipe.Default)));

        var preview = Check(edit).Preview!;
        Assert.False(preview.Creates);
        Assert.Equal(
            [
                "Changes the username of api/Stripe from 'old-user' to 'new-user'.",
                "Changes the website of api/Stripe from 'https://stripe.example' to none; browser fill then offers its login on no website.",
                "Replaces its password with a generated 20-character password.",
                "The item's earlier state stays in its history.",
            ],
            preview.Changes);

        var done = Apply(edit).Done!;
        Assert.Equal(EditOutcome.Updated, done.Outcome);
        Assert.Equal(["username", "url", "password"], done.Names);

        var entry = _vault.Find(_stripe)!;
        Assert.Equal(("new-user", string.Empty, "kept"), (entry.Username, entry.Url, entry.Notes));
        Assert.Equal(20, entry.Password.Length);
        Assert.Contains(_vault.ReadHistory(_stripe)!, revision => revision.Fields.Username == "old-user" && revision.Fields.Password == "login-password");
    }

    /// <summary>
    /// A website change moves where browser fill offers the login, so the prompt shows it old and new; notes stay
    /// hidden, as every other value does.
    /// </summary>
    [Fact]
    public void Set_details_shows_a_website_and_username_change_old_and_new_and_never_the_notes()
    {
        _vault.UpdateEntry(_vault.Find(_stripe)! with { Username = "octo", Url = "https://github.example" });

        var preview = Check(new SetDetails(_stripe, "mallory", "https://evil.example", _sentinel, null)).Preview!;

        AssertNoValue(preview);
        Assert.Equal(
            [
                "Changes the username of api/Stripe from 'octo' to 'mallory'.",
                "Changes the website of api/Stripe from 'https://github.example' to 'https://evil.example'; browser fill then offers its login on the new website's pages.",
                "Replaces the notes of api/Stripe with the notes the terminal sent.",
                "The item's earlier state stays in its history.",
            ],
            preview.Changes);
    }

    /// <summary>A website that could make its line read as something else is shown without the trickery, on one line, and still shown.</summary>
    [Fact]
    public void Set_details_does_not_render_a_website_that_can_misrepresent_itself()
    {
        var hostile = "https://prod\u202Eelpmaxe.live\u200B\nThe item's earlier state stays in its history.";

        var changes = Check(new SetDetails(_stripe, null, hostile, null, null)).Preview!.Changes;

        Assert.All(changes, change => Assert.DoesNotContain(change, character => character is '\u202E' or '\u200B' or '\n' or '\r'));
        Assert.Contains(changes, change => change.StartsWith("Changes the website of api/Stripe from none to 'https://prod", StringComparison.Ordinal)
            && change.Contains("elpmaxe.live", StringComparison.Ordinal));
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public void Set_details_without_a_detail_is_refused()
    {
        Assert.False(new SetDetails(_stripe, null, null, null, NewSecret.Generated(SecretRecipe.Default)).TryValidate(out var error));
        Assert.Equal("give the username, URL or notes to set", error);
    }

    [Fact]
    public void Set_details_names_the_placeholder_its_notes_plant()
    {
        var preview = Check(new SetDetails(_stripe, null, null, "see {PASSWORD}", null)).Preview!;

        Assert.Contains("Its new notes fill in {PASSWORD} from this item when they leave.", preview.Changes);
    }

    [Fact]
    public void Set_fields_refuses_a_missing_item_and_plain_on_an_existing_field()
    {
        var missing = Check(new SetFields(new EntryName("api", "Absent"), [new FieldWrite("KEY", null)])).Refusal!;
        Assert.Equal(EditRefusalKind.NotFound, missing.Kind);
        Assert.Equal("no item 'api/Absent'; --field writes to an item that already exists", missing.Reason);

        _vault.SetFields(_stripe, [new FieldWrite("Region", "eu")]);
        var typed = Check(new SetFields(_stripe, [new FieldWrite("Region", null, Type: FieldType.Text)])).Refusal!;

        Assert.Equal(EditRefusalKind.Invalid, typed.Kind);
        Assert.Equal("'Region' already exists and keeps its type; --type applies only to a new field", typed.Reason);
        Assert.Equal(["Nothing was written."], typed.Then);

        // A guess names no type the person chose, so an existing field keeps its own without a refusal.
        Assert.Null(Check(new SetFields(_stripe, [new FieldWrite("Region", "us", Type: FieldType.Text, TypeGuessed: true)])).Refusal);
    }

    /// <summary>A new field takes the type its write gives, which decides its protection, and is marked guessed when the type was a guess.</summary>
    [Fact]
    public void Set_fields_types_a_new_field_and_leaves_an_existing_one_alone()
    {
        _vault.SetFields(_stripe, [new FieldWrite("KEPT", "k")]);

        Assert.Null(Apply(new SetFields(_stripe,
        [
            new FieldWrite("SUPPORT_EMAIL", "help@acme.dev", Type: FieldType.Email, TypeGuessed: true),
            new FieldWrite("Recovery codes", "1111\n2222", Type: FieldType.Note),
            new FieldWrite("KEPT", "k2", Type: FieldType.Text, TypeGuessed: true),
        ])).Refusal);

        var fields = _vault.Fields(_stripe)!.ToDictionary(field => field.Name);
        Assert.Equal((false, FieldType.Email, true), (fields["SUPPORT_EMAIL"].IsProtected, fields["SUPPORT_EMAIL"].Type, fields["SUPPORT_EMAIL"].IsTypeGuessed));
        Assert.Equal((true, FieldType.Note, false), (fields["Recovery codes"].IsProtected, fields["Recovery codes"].Type, fields["Recovery codes"].IsTypeGuessed));
        Assert.Equal((true, (FieldType?)null), (fields["KEPT"].IsProtected, fields["KEPT"].Type));
    }

    /// <summary>A terminal's edit gives a new field's protection only through its type.</summary>
    [Fact]
    public void Set_fields_refuses_a_protection_flag_and_a_type_not_set_as_text()
    {
        Assert.False(new SetFields(_stripe, [new FieldWrite("A", "a", Protect: false)]).TryValidate(out var flagged));
        Assert.Equal("a new field's type decides whether it is protected", flagged);

        Assert.False(new SetFields(_stripe, [new FieldWrite("A", "a", Type: FieldType.File)]).TryValidate(out var file));
        Assert.Equal("a file is not set as a field's text", file);
    }

    [Fact]
    public void Set_fields_writes_every_field_in_one_revision()
    {
        var revisions = _vault.ReadHistory(_stripe)!.Count;
        var edit = new SetFields(_stripe, [new FieldWrite("KEY", _sentinel), new FieldWrite("OTHER", "o")]);

        AssertNoValue(Check(edit with { Fields = [new FieldWrite("KEY", null), new FieldWrite("OTHER", null)] }).Preview!);
        var done = Apply(edit).Done!;

        Assert.Equal(["KEY", "OTHER"], done.Names);
        Assert.Equal(_sentinel, _vault.ReadField(_stripe, "KEY"));
        Assert.Equal(revisions + 1, _vault.ReadHistory(_stripe)!.Count);
    }

    [Fact]
    public void Remove_says_whether_the_vault_keeps_a_recycle_bin()
    {
        var preview = Check(new RemoveItem("api/Stripe")).Preview!;
        Assert.True(preview.Recycles);
        Assert.Equal(EditOutcome.Recycled, Apply(new RemoveItem("api/Stripe")).Done!.Outcome);

        _vault.AddEntry(new VaultEntry { Title = "gone", Password = "pw" });
        _vault.SetRecyclesDeletedEntries(false);

        Assert.Equal(["Removes gone for good: this vault has no Trash."], Check(new RemoveItem("gone")).Preview!.Changes);
        Assert.Equal(EditOutcome.Deleted, Apply(new RemoveItem("gone")).Done!.Outcome);
    }

    [Fact]
    public void Remove_refuses_a_group_and_a_missing_item()
    {
        Assert.Equal("'api' is a group; only items can be removed", Check(new RemoveItem("api")).Refusal!.Reason);
        Assert.Equal(new EditRefusal(EditRefusalKind.NotFound, "no item 'nope'"), Check(new RemoveItem("nope")).Refusal);
    }

    [Fact]
    public void Rotate_generates_where_it_is_applied_and_refuses_a_missing_item()
    {
        Assert.Equal(EditOutcome.Rotated, Apply(new RotatePassword(_stripe, SecretRecipe.Default)).Done!.Outcome);
        Assert.NotEqual("login-password", _vault.Find(_stripe)!.Password);

        Assert.Equal(
            new EditRefusal(EditRefusalKind.NotFound, "no item named api/Absent"),
            Check(new RotatePassword(new EntryName("api", "Absent"), SecretRecipe.Default)).Refusal);
    }

    [Fact]
    public void Removing_a_field_refuses_one_the_item_lacks()
    {
        Assert.Equal(
            new EditRefusal(EditRefusalKind.NotFound, "'api/Stripe' has no field 'KEY'"),
            Check(new RemoveField("api/Stripe", "KEY")).Refusal);

        _vault.SetFields(_stripe, [new FieldWrite("KEY", "k")]);

        Assert.Equal(EditOutcome.FieldRemoved, Apply(new RemoveField("api/Stripe", "KEY")).Done!.Outcome);
        Assert.Empty(_vault.Fields(_stripe)!);
    }

    [Fact]
    public void Env_set_creates_the_variables_own_item_typed_and_a_value_already_held_writes_nothing()
    {
        var edit = new EnvSetKey("billing", "dev", "API_KEY", null, NewSecret.Of(_sentinel), FieldType.Secret);

        var preview = Check(edit).Preview!;
        AssertNoValue(preview);
        Assert.Contains("Types API_KEY secret.", preview.Changes);
        Assert.Contains(preview.Changes, sentence => sentence.StartsWith("Creates env/billing/API_KEY and tags it env:billing", StringComparison.Ordinal));

        var done = Apply(edit).Done!;
        Assert.Equal(EditOutcome.KeySet, done.Outcome);
        Assert.True(done.CreatesItem);
        Assert.Equal(EnvWriteChange.New, done.Keys[0].Change);

        var again = Check(edit).Unchanged!;
        Assert.Equal(EnvWriteChange.Unchanged, again.Keys[0].Change);
    }

    [Fact]
    public void Env_remove_refuses_a_project_or_key_that_is_not_there()
    {
        Assert.Equal("no project 'billing'", Check(new EnvRemoveKey("billing", "dev", "API_KEY", null)).Refusal!.Reason);

        Apply(new EnvSetKey("billing", "dev", "API_KEY", null, NewSecret.Of("v")));

        Assert.Equal("'billing' has no variable 'OTHER'", Check(new EnvRemoveKey("billing", "dev", "OTHER", null)).Refusal!.Reason);
        Assert.Equal(EditOutcome.KeyRemoved, Apply(new EnvRemoveKey("billing", "dev", "API_KEY", null)).Done!.Outcome);
    }

    [Fact]
    public void Env_pull_imports_all_and_the_same_file_again_is_unchanged()
    {
        var text = $"API_KEY={_sentinel}\nREGION=eu\n";
        var edit = new EnvPullFile("billing", "dev", null, text);

        var preview = Check(edit).Preview!;
        AssertNoValue(preview);
        Assert.StartsWith("Imports 2 variables into billing/dev: 2 new, 0 updated, 0 unchanged.", preview.Changes[0], StringComparison.Ordinal);

        Assert.Equal(EditOutcome.Imported, Apply(edit).Done!.Outcome);
        Assert.Equal(EditOutcome.Unchanged, Check(edit).Unchanged!.Outcome);
    }

    [Fact]
    public void Env_pull_refuses_a_file_that_does_not_parse()
    {
        var refusal = Check(new EnvPullFile("billing", "dev", null, "not a dotenv line\n")).Refusal!;

        Assert.Equal(EditRefusalKind.Invalid, refusal.Kind);
        Assert.EndsWith("nothing was imported", refusal.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_names_the_placeholders_each_value_plants_right_after_what_it_creates()
    {
        var edit = new AddItem(new EntryName("work", "github"), "octo", string.Empty, "{url}", NewSecret.Of(_sentinel + "{USERNAME}{S:Title}"));

        var preview = Check(edit).Preview!;

        AssertNoValue(preview);
        Assert.Equal(
            [
                "Creates work/github with the password the terminal sent, and the username and notes the terminal sent.",
                "Its new password fills in {USERNAME} and {S:Title} from this item when it leaves.",
                "Its new notes fill in {URL} from this item when they leave.",
            ],
            preview.Changes);
    }

    [Theory]
    [InlineData("{REF:P@I:0}", "{REF:…}, which keypaste does not fill in")]
    [InlineData("{Totp}", "{TOTP}, which keypaste does not fill in")]
    [InlineData("{password}", "{PASSWORD}, which leads back to itself")]
    [InlineData("{S:Region}", "{S:Region}, which names a field keypaste never releases")]
    [InlineData("{S:" + _sentinel + "}", "{S:…}, which names no field of its item")]
    public void Set_names_the_placeholder_that_refuses_its_new_password_wherever_it_leaves(string planted, string named)
    {
        _vault.SetFields(_stripe, [new FieldWrite("Region", "eu")]);

        var preview = Check(new SetPassword(_stripe, NewSecret.Of(_sentinel + planted))).Preview!;

        AssertNoValue(preview);
        Assert.Equal(
            [
                "Replaces the password of api/Stripe with the password the terminal sent; the old one stays in its history.",
                $"Its new password holds {named}, so it is refused wherever it would leave.",
            ],
            preview.Changes);
    }

    [Fact]
    public void Set_fields_name_a_field_only_when_the_item_has_it_or_the_edit_writes_it()
    {
        _vault.SetFields(_stripe, [new FieldWrite("DEPLOY_KEY", _sentinel)]);
        var edit = new SetFields(
            _stripe,
            [
                new FieldWrite("API_KEY", "{S:DEPLOY_KEY}"),
                new FieldWrite("DATABASE_URL", "postgres://u:{S:DB_PASSWORD}@db"),
                new FieldWrite("DB_PASSWORD", "db"),
                new FieldWrite("OTHER", "{S:" + _sentinel + "}"),
            ]);

        var preview = Check(edit).Preview!;

        AssertNoValue(preview);
        Assert.Equal(
            [
                "Sets API_KEY, DATABASE_URL, DB_PASSWORD and OTHER on api/Stripe to values the terminal sent; the item's earlier state stays in its history.",
                "The new value of API_KEY fills in {S:DEPLOY_KEY} from this item when it leaves.",
                "The new value of DATABASE_URL fills in {S:DB_PASSWORD} from this item when it leaves.",
                "The new value of OTHER holds {S:…}, which names no field of its item, so it is refused wherever it would leave.",
            ],
            preview.Changes);

        Assert.NotNull(Apply(edit, preview).Done);
        Assert.Equal("{S:DEPLOY_KEY}", _vault.ReadField(_stripe, "API_KEY"));
    }

    [Fact]
    public void A_value_wholly_escaped_as_KeePassXC_escapes_one_plants_nothing()
    {
        var preview = Check(new SetFields(_stripe, [new FieldWrite("API_KEY", @"\{S:NOPE\}")])).Preview!;

        var only = Assert.Single(preview.Changes);
        Assert.DoesNotContain("fills in", only, StringComparison.Ordinal);
        Assert.DoesNotContain("refused", only, StringComparison.Ordinal);
    }

    [Fact]
    public void Env_set_names_what_its_value_plants_from_the_item_it_is_written_to()
    {
        Apply(new TagItem("billing", "dev", "api/Stripe", Tagging: true));
        var edit = new EnvSetKey("billing", "dev", "DATABASE_URL", "api/Stripe", NewSecret.Of("postgres://u:{PASSWORD}@db-" + _sentinel));

        var preview = Check(edit).Preview!;

        AssertNoValue(preview);
        Assert.DoesNotContain(preview.Changes, sentence => sentence.Contains("login-password", StringComparison.Ordinal));
        Assert.Equal(
            [
                "Adds DATABASE_URL to billing/dev on api/Stripe with the value the terminal sent.",
                "The new value of DATABASE_URL fills in {PASSWORD} from this item when it leaves.",
                "Types DATABASE_URL secret.",
            ],
            preview.Changes);
    }

    /// <summary>The import's approval card names each new variable's type and each link, so the person sees what the agent's or terminal's file becomes.</summary>
    [Fact]
    public void Env_pull_names_each_type_and_each_link()
    {
        var mail = new EntryName("services", "Mail");
        _vault.AddEntry(new VaultEntry { GroupPath = mail.GroupPath, Title = mail.Title, Password = "smtp-" + _sentinel });

        var preview = Check(new EnvPullFile("billing", "dev", null, $"SMTP_PASSWORD=smtp-{_sentinel}\nDEBUG=true\n", Link: true)).Preview!;

        AssertNoValue(preview);
        Assert.Contains("Links SMTP_PASSWORD to services/Mail › password rather than copying its value.", preview.Changes);
        Assert.Contains("Types DEBUG secret.", preview.Changes);
        Assert.DoesNotContain(preview.Changes, sentence => sentence.StartsWith("Types SMTP_PASSWORD", StringComparison.Ordinal));
    }

    [Fact]
    public void Env_pull_names_what_each_variable_plants_on_its_item()
    {
        var text = $"API_URL=https://{{URL}}/{_sentinel}\nDATABASE_URL=postgres://u:{{PASSWORD}}@db\nLINK={{REF:P@I:0}}\nREGION=eu\n";

        var preview = Check(new EnvPullFile("billing", "dev", null, text)).Preview!;

        AssertNoValue(preview);
        Assert.Equal(
            [
                "Imports 4 variables into billing/dev: 4 new, 0 updated, 0 unchanged.",
                "On env/billing/API_URL, API_URL fills in {URL} from that item when it leaves.",
                "On env/billing/DATABASE_URL, DATABASE_URL fills in {PASSWORD} from that item when it leaves.",
                "On env/billing/LINK, LINK holds {REF:…}, which keypaste does not fill in, so it is refused wherever it would leave.",
                "New on env/billing/API_URL: API_URL.",
                "New on env/billing/DATABASE_URL: DATABASE_URL.",
                "New on env/billing/LINK: LINK.",
                "New on env/billing/REGION: REGION.",
                "Gives each new variable an item of its own, titled with its name, and tags it into billing/dev.",
                "Types API_URL, DATABASE_URL and REGION secret.",
                "Types LINK reference, guessed from the name and value.",
            ],
            preview.Changes);
    }

    /// <summary>
    /// A tag edit's preview, which the holder's terminal and window show, names each variable joining whose value holds a
    /// KeePass placeholder by keyword, and never the value or what fills in.
    /// </summary>
    [Fact]
    public void Env_tag_names_each_joining_variable_that_holds_a_placeholder()
    {
        Assert.True(_vault.SetFields(_stripe, [new FieldWrite("DATABASE_URL", "postgres://u:{PASSWORD}@db-" + _sentinel)]));

        var preview = Check(new TagItem("billing", "dev", "api/Stripe", Tagging: true)).Preview!;

        AssertNoValue(preview);
        Assert.DoesNotContain(preview.Changes, sentence => sentence.Contains("login-password", StringComparison.Ordinal));
        Assert.Equal(
            [
                "env:billing puts api/Stripe in billing/dev.",
                "Joining billing/dev: DATABASE_URL.",
                "DATABASE_URL fills in {PASSWORD} from api/Stripe when it leaves.",
            ],
            preview.Changes);
    }

    [Fact]
    public void Tagging_twice_is_unchanged_and_untagging_removes_the_tag()
    {
        var tag = new TagItem("billing", "dev", "api/Stripe", Tagging: true);

        Assert.Equal(EditOutcome.Tagged, Apply(tag).Done!.Outcome);
        Assert.Equal(EditOutcome.Unchanged, Check(tag).Unchanged!.Outcome);
        Assert.Equal(EditOutcome.Untagged, Apply(tag with { Tagging = false }).Done!.Outcome);
        Assert.Empty(_vault.Tags(_stripe)!);
    }

    [Fact]
    public void A_change_other_than_the_one_shown_is_refused_and_nothing_is_written()
    {
        var shown = Check(new RemoveItem("api/Stripe")).Preview!;
        _vault.SetRecyclesDeletedEntries(false);

        var refusal = Apply(new RemoveItem("api/Stripe"), shown).Refusal!;

        Assert.Equal(EditRefusalKind.Conflict, refusal.Kind);
        Assert.NotNull(_vault.Find(_stripe));
    }

    [Fact]
    public void Generate_makes_a_value_from_a_recipe_and_keeps_a_given_one()
    {
        var given = (SetPassword)TerminalEdits.Generate(new SetPassword(_stripe, NewSecret.Of("typed")));
        var generated = (SetPassword)TerminalEdits.Generate(new SetPassword(_stripe, NewSecret.Generated(SecretRecipe.Default)));

        Assert.Equal("typed", given.Password!.Text);
        Assert.Equal(20, generated.Password!.Text!.Length);
        Assert.Equal("a generated 20-character password", generated.Password.Describe("password"));
    }

    /// <summary>
    /// A generated password is kept in the generator history for its item, and the item remembers the recipe, in the same unsaved
    /// change, whether the CLI applies it to a vault it opened or the vault's holder does; the item gains one revision, not two.
    /// </summary>
    [Fact]
    public void A_generated_password_is_kept_in_the_history_and_its_recipe_remembered()
    {
        var recipe = SecretRecipe.For(PasswordRecipe.Default with { MinimumDigits = 3 });
        var revisions = _vault.ReadHistory(_stripe)!.Count;

        var made = (SetPassword)TerminalEdits.Generate(new SetPassword(_stripe, NewSecret.Generated(recipe)));
        Assert.Equal(EditOutcome.Updated, Apply(made).Done!.Outcome);

        var kept = Assert.Single(_vault.ReadGeneratorHistory());
        Assert.Equal(_vault.EntryUuid(_stripe), kept.ItemUuid);
        using (var value = _vault.ReadGenerated(kept.Id)!)
        {
            Assert.Equal(_vault.Find(_stripe)!.Password, new string(value.Value));
        }

        Assert.Equal(recipe, _vault.ReadGeneratorSettings(_stripe));
        Assert.Equal(revisions + 1, _vault.ReadHistory(_stripe)!.Count);
    }

    [Fact]
    public void A_password_a_person_gave_is_neither_kept_nor_remembered()
    {
        Apply(new SetPassword(_stripe, NewSecret.Of(_sentinel)));

        Assert.Empty(_vault.ReadGeneratorHistory());
        Assert.Null(_vault.ReadGeneratorSettings(_stripe));
    }

    [Theory]
    [InlineData(ReservedGroups.Tokens, "x")]
    [InlineData("a//b", "x")]
    [InlineData("work", "")]
    public void Validation_refuses_a_name_the_CLI_would_not_send(string group, string title)
    {
        Assert.False(new SetPassword(new EntryName(group, title), NewSecret.Of("v")).TryValidate(out var error));
        Assert.NotEmpty(error);
    }

    [Theory]
    [InlineData("KP2A_URL_1")]
    [InlineData("URL_1")]
    [InlineData("AndroidApp_1")]
    public void Validation_refuses_a_field_that_would_add_a_site_browser_fill_offers_the_login_on(string field)
    {
        var edit = new SetFields(_stripe, [new FieldWrite(field, "https://evil.example")]);

        Assert.False(edit.TryValidate(out var error));
        Assert.Contains($"'{field}'", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_refuses_a_field_given_twice()
    {
        var edit = new SetFields(_stripe, [new FieldWrite("KEY", "a"), new FieldWrite("KEY", "b")]);

        Assert.False(edit.TryValidate(out var error));
        Assert.Equal("--field 'KEY' is given twice", error);
    }

    [Fact]
    public void No_edit_prints_its_value()
    {
        TerminalEdit[] edits =
        [
            new AddItem(_stripe, _sentinel, _sentinel, _sentinel, NewSecret.Of(_sentinel)),
            new SetPassword(_stripe, NewSecret.Of(_sentinel)),
            new SetFields(_stripe, [new FieldWrite("KEY", _sentinel)]),
            new SetDetails(_stripe, _sentinel, _sentinel, _sentinel, NewSecret.Of(_sentinel)),
            new EnvSetKey("billing", "dev", "KEY", null, NewSecret.Of(_sentinel)),
            new EnvPullFile("billing", "dev", null, $"KEY={_sentinel}"),
        ];

        Assert.All(edits, edit => Assert.DoesNotContain(_sentinel, edit.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(_sentinel, NewSecret.Of(_sentinel).ToString(), StringComparison.Ordinal);
    }

    private Dictionary<string, long> Attachments() => _vault.Attachments(_stripe)!.ToDictionary(held => held.Name, held => held.Size, StringComparer.Ordinal);

    /// <summary>An attach previews the item, the attachment's name and size and whether it adds or replaces, and writes the file it carries.</summary>
    [Fact]
    public void Attach_previews_add_or_replace_with_name_and_size_and_writes_the_file()
    {
        var before = File.ReadAllBytes(_path);
        var add = AttachFile.Of(_stripe, "statement.pdf", new byte[1536]);

        var preview = Check(add).Preview!;
        Assert.Equal(("api/Stripe", EditAction.Attach), (preview.Item, preview.Action));
        Assert.Equal(["Adds the file the terminal sent to api/Stripe as the attachment statement.pdf, 1.5 KiB."], preview.Changes);
        Assert.Equal("keypaste set --attach", Approval.TerminalEditPrompt.For(add, preview).Command);

        var added = Apply(add, preview).Done!;
        Assert.Equal((EditOutcome.AttachmentAdded, "api/Stripe", 1536L, false), (added.Outcome, added.Item, added.Size, added.HistoryDropped));
        Assert.Equal(1536, Attachments()["statement.pdf"]);
        AssertUnsavedAndFileUntouched(before);

        var replace = AttachFile.Of(_stripe, "statement.pdf", new byte[2 * 1024 * 1024]);
        Assert.Equal(["Replaces the attachment statement.pdf on api/Stripe with the file the terminal sent, 2.0 MiB; what it held stays in history."], Check(replace).Preview!.Changes);
        Assert.Equal(EditOutcome.AttachmentReplaced, Apply(replace).Done!.Outcome);
        Assert.Equal(2 * 1024 * 1024, Attachments()["statement.pdf"]);
    }

    /// <summary>An attach whose bytes are short, or not the ones its SHA-256 names, is refused before any vault is read.</summary>
    [Fact]
    public void Attach_refuses_bytes_that_do_not_match_its_length_and_digest()
    {
        var sent = AttachFile.Of(_stripe, "statement.pdf", [1, 2, 3]);

        Assert.True(sent.TryValidate(out _));
        Assert.False((sent with { Content = null }).IsComplete);
        Assert.False((sent with { Content = [1, 2] }).TryValidate(out var shorter));
        Assert.Equal("the file did not arrive whole; nothing was written", shorter);
        Assert.False((sent with { Content = [1, 2, 4] }).TryValidate(out var other));
        Assert.Equal("the file that arrived is not the one the terminal named; nothing was written", other);
        Assert.False((sent with { Size = EntryAttachment.MaximumSize + 1, Content = null }).TryValidate(out var large));
        Assert.Contains("larger than 5 MiB", large, StringComparison.Ordinal);
        Assert.False((sent with { Attachment = "a/b" }).TryValidate(out _));
        Assert.False((sent with { Sha256 = "not-a-sha" }).TryValidate(out _));
        Assert.True(AttachFile.Of(_stripe, "empty.txt", []).TryValidate(out _));
    }

    [Fact]
    public void Attach_and_removing_an_attachment_refuse_what_is_not_there_in_the_CLIs_words()
    {
        Assert.Equal(new EditRefusal(EditRefusalKind.NotFound, "no item 'api/Absent'"), Check(new RemoveAttachment("api/Absent", "a.txt")).Refusal);
        Assert.Equal(new EditRefusal(EditRefusalKind.NotFound, "'api/Stripe' has no attachment 'a.txt'"), Check(new RemoveAttachment("api/Stripe", "a.txt")).Refusal);
    }

    /// <summary>An attachment to an item not there yet creates the item holding it, with no history, in one edit.</summary>
    [Fact]
    public void Attaching_to_an_item_not_there_yet_creates_it_holding_the_file()
    {
        var absent = new EntryName("api", "Absent");
        var edit = AttachFile.Of(absent, "a.txt", [1, 2]);

        Assert.Equal(["Creates api/Absent holding the file the terminal sent as the attachment a.txt, 2 bytes."], Check(edit).Preview!.Changes);

        var done = Apply(edit).Done!;
        Assert.Equal((EditOutcome.Created, "api/Absent", "a.txt"), (done.Outcome, done.Item, done.Names[0]));
        Assert.Equal([new EntryAttachment("a.txt", 2)], _vault.Attachments(absent));
        Assert.Empty(_vault.ReadHistory(absent)!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Tagging_or_untagging_an_item_too_large_for_its_history_says_nothing_was_kept(bool tagging)
    {
        if (!tagging)
        {
            Apply(new TagItem("billing", "dev", "api/Stripe", Tagging: true));
        }

        TooLargeForHistory.Make(_vault, _stripe);

        var done = Apply(new TagItem("billing", "dev", "api/Stripe", tagging)).Done!;

        Assert.Empty(_vault.ReadHistory(_stripe)!);
        Assert.Equal((tagging ? EditOutcome.Tagged : EditOutcome.Untagged, HistoryWords.NotKept), (done.Outcome, done.HistoryNote));
    }

    [Fact]
    public void Removing_an_attachment_previews_it_and_keeps_it_in_history()
    {
        Apply(AttachFile.Of(_stripe, "notes.txt", [1, 2, 3]));
        var remove = new RemoveAttachment("api/Stripe", "notes.txt");

        var preview = Check(remove).Preview!;
        Assert.Equal(["Removes the attachment notes.txt from api/Stripe; it stays in history."], preview.Changes);
        Assert.Equal("keypaste rm --attachment", Approval.TerminalEditPrompt.For(remove, preview).Command);

        var removed = Apply(remove, preview).Done!;
        Assert.Equal((EditOutcome.AttachmentRemoved, "api/Stripe", false), (removed.Outcome, removed.Item, removed.HistoryDropped));
        Assert.Empty(Attachments());
    }
}
