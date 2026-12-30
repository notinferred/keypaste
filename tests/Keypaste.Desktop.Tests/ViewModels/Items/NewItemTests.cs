using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// New item starts from a template, a preset of fields to which others can be added, saves in the vault in view and the folder its
/// list shows, and makes the item whole in one write with no history item; a refusal writes nothing and keeps the form open.
/// </summary>
[Trait("Level", "Integration")]
public sealed class NewItemTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-new-item-tests-").FullName;
    private readonly string _vaultPath;
    private readonly AppVaultSession _session = new(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
    private readonly FakeClipboard _clipboard = new();
    private readonly ClipboardCountdown _countdown;
    private readonly EntriesViewModel _entries;

    public NewItemTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");
        _countdown = new ClipboardCountdown(_clipboard, new ManualClock(AppClock.Start));

        using (var vault = ClaimedVault.Create(_vaultPath, _master))
        {
            vault.AddEntry(new VaultEntry { Title = "github", GroupPath = "Work", Password = "gh" });
            vault.AddEntry(new VaultEntry { Title = "github", Password = "top" });
            vault.AddEntry(new VaultEntry { Title = "old", GroupPath = "Work/Archive", Password = "o" });
            vault.AddEntry(new VaultEntry { Title = "STRIPE_KEY", GroupPath = "env/billing", Password = "sk" });
            vault.Save();
        }

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, _session.TryUnlock(_vaultPath, master.Value));
        }

        _entries = new EntriesViewModel(_session, _countdown);
    }

    public void Dispose()
    {
        _entries.Dispose();
        _countdown.Dispose();
        _session.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>A new item from All items goes to No folder. The sidebar chooses its folder.</summary>
    [Fact]
    public void A_new_item_from_all_items_goes_to_no_folder()
    {
        var form = NewItemForm.Open(_entries, "gitlab");

        Assert.Equal(ItemTemplate.Login, form.Template);
        Assert.Equal("No folder", form.LocationLine);
        _entries.ConfirmAddCommand.Press();

        Assert.False(_entries.IsAdding);
        Assert.Empty(Reopened(new EntryName(string.Empty, "gitlab")).Entry.GroupPath);
    }

    [Fact]
    public void A_login_is_its_username_password_and_web_address()
    {
        var form = NewItemForm.Open(_entries, "gitlab");
        // The password starts empty; Generate fills it.
        Assert.False(form.Password.HasValue);
        form.OpenGeneratorCommand.Execute(null);
        form.Generators.Shown!.UseCommand.Press();
        form.Username = "me";
        form.Url = "https://gitlab.com";
        form.Notes = "the work account";
        _entries.ConfirmAddCommand.Press();

        Assert.False(_entries.IsAdding);
        Assert.Equal("gitlab", _entries.Selected?.Title);
        var item = Reopened(new EntryName(string.Empty, "gitlab"));
        Assert.Equal(("me", "https://gitlab.com", "the work account"), (item.Entry.Username, item.Entry.Url, item.Entry.Notes));
        Assert.Equal(PasswordGenerator.DefaultLength, item.Entry.Password.Length);
        Assert.Empty(item.Tags);
        Assert.Empty(item.Fields);
        Assert.Equal(0, item.Revisions);
    }

    [Fact]
    public void An_API_key_is_its_env_named_key_held_as_a_protected_field()
    {
        var form = NewItemForm.Open(_entries, "OpenAI", ItemTemplate.ApiKey);
        form.KeyName = "OPENAI_API_KEY";
        Type(form.KeyValue, "sk-proj-n4");
        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "OpenAI"));
        Assert.Equal([new EntryField("OPENAI_API_KEY", true, false)], item.Fields);
        Assert.Equal("sk-proj-n4", item.Read("OPENAI_API_KEY"));
        Assert.Equal((string.Empty, string.Empty), (item.Entry.Username, item.Entry.Password));
        Assert.Equal(0, item.Revisions);
    }

    [Fact]
    public void A_server_is_its_host_port_username_and_password()
    {
        var form = NewItemForm.Open(_entries, "box", ItemTemplate.Server);

        Assert.Equal("server.example.com", form.HostExample);
        Assert.Equal([(NewItemViewModel.PortField, "22")], form.PresetCustomFields.Select(field => (field.Name, field.Example)));
        Assert.False(form.ShowsOneTimeCode);

        form.Host = "build.example.com";
        form.PresetCustomFields.Single().Value = "2222";
        form.Username = "admin";
        Type(form.Password, "box-pw");
        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "box"));
        Assert.Equal([new EntryField(NewItemViewModel.HostField, false, false), new EntryField(NewItemViewModel.PortField, false, false)], item.Fields);
        Assert.Equal(("build.example.com", "2222"), (item.Read(NewItemViewModel.HostField), item.Read(NewItemViewModel.PortField)));
        Assert.Equal(("admin", "box-pw", string.Empty), (item.Entry.Username, item.Entry.Password, item.Entry.Url));
        Assert.Equal(0, item.Revisions);
    }

    /// <summary>
    /// A database is its engine, host, user and password and a DATABASE_URL of placeholders built from them, which fills in
    /// wherever it leaves keypaste; its generated password is letters and digits alone, since a placeholder fills in unencoded.
    /// </summary>
    [Fact]
    public void A_database_is_its_engine_host_user_password_and_a_url_built_from_them()
    {
        var form = NewItemForm.Open(_entries, "billing db", ItemTemplate.Database);

        Assert.True(form.ShowsEngine);
        Assert.Equal("PostgreSQL", form.Engine?.Name);
        Assert.False(form.ShowsOneTimeCode);
        Assert.Equal([NewItemViewModel.PortField, NewItemViewModel.DatabaseField], form.PresetCustomFields.Select(field => field.Name));
        Assert.Equal([DatabaseEngines.SslModeField, DatabaseEngines.UrlField], form.TrailCustomFields.Select(field => field.Name));

        form.OpenGeneratorCommand.Execute(null);

        form.Generators.Shown!.UseCommand.Press();
        form.Host = "db.acme.internal";
        form.Username = "app_rw";
        form.PresetCustomFields.Single(field => field.Name == NewItemViewModel.DatabaseField).Value = "billing";
        form.Engine = DatabaseEngines.Named("MySQL");

        Assert.Equal("3306", form.PresetCustomFields.Single(field => field.Name == NewItemViewModel.PortField).Example);
        Assert.Equal("mysql://{USERNAME}:{PASSWORD}@{S:Host}/{S:Database}", form.TrailCustomFields.Single(field => field.IsBuilt).Value);

        form.Engine = DatabaseEngines.Named("PostgreSQL");
        form.PresetCustomFields.Single(field => field.Name == NewItemViewModel.PortField).Value = "5432";
        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "billing db"));
        Assert.Equal(PasswordGenerator.DefaultLength, item.Entry.Password.Length);
        Assert.True(item.Entry.Password.All(char.IsAsciiLetterOrDigit), "a database's generated password is URL-safe");
        Assert.Equal("PostgreSQL", item.Read(DatabaseEngines.EngineField));
        Assert.DoesNotContain(item.Fields, field => field.Name == NewItemViewModel.AccessField);
        Assert.Equal("postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}", item.Read(DatabaseEngines.UrlField));
        Assert.Contains(new EntryField(DatabaseEngines.UrlField, true, false), item.Fields);
        Assert.DoesNotContain(item.Fields, field => field.Name == NewItemViewModel.ConnectionStringField);
        Assert.Equal(
            $"postgresql://app_rw:{item.Entry.Password}@db.acme.internal:5432/billing",
            _session.Unlocked!.FillPlaceholders(new EntryName(string.Empty, "billing db"), item.Read(DatabaseEngines.UrlField))!.Value);

        // What its user may do is written in the saved item's Edit.
        var saved = _entries.Detail!;
        saved.EditCommand.Press();
        var access = saved.EditedTrailFields.Single(row => row.Name == NewItemViewModel.AccessField);
        Type(access.Value, "read/write on billing");
        saved.SaveCommand.Press();
        Assert.Equal("read/write on billing", Reopened(new EntryName(string.Empty, "billing db")).Read(NewItemViewModel.AccessField));
    }

    [Fact]
    public void A_database_url_is_written_only_with_a_host()
    {
        var form = NewItemForm.Open(_entries, "no host", ItemTemplate.Database);
        _entries.ConfirmAddCommand.Press();
        Assert.DoesNotContain(Reopened(new EntryName(string.Empty, "no host")).Fields, field => field.Name == DatabaseEngines.UrlField);

        form = NewItemForm.Open(_entries, "with host", ItemTemplate.Database);
        form.Host = "db.acme.internal";
        _entries.ConfirmAddCommand.Press();
        Assert.Contains(Reopened(new EntryName(string.Empty, "with host")).Fields, field => field.Name == DatabaseEngines.UrlField);

        // One not wanted is deleted from the saved item.
        var saved = _entries.Detail!;
        saved.BeginRemoveField(saved.Fields.Single(field => field.Name == DatabaseEngines.UrlField));
        saved.ConfirmRemoveFieldCommand.Press();
        Assert.DoesNotContain(Reopened(new EntryName(string.Empty, "with host")).Fields, field => field.Name == DatabaseEngines.UrlField);
    }

    [Fact]
    public void A_wifi_network_waits_for_its_password_to_be_typed()
    {
        var form = NewItemForm.Open(_entries, template: ItemTemplate.Wifi);

        Assert.True(form.ShowsPassword);
        Assert.False(form.Password.HasValue);
        Assert.Null(form.UnsavedDraft);
    }

    [Fact]
    public void An_identity_starts_with_an_address_and_no_passport_number()
    {
        var form = NewItemForm.Open(_entries, "me", ItemTemplate.Identity);

        Assert.Equal(["First name", "Last name", "Email", "Phone", "Address"], form.CustomFields.Select(custom => custom.Name));
        Assert.All(form.CustomFields, custom => Assert.False(custom.IsProtected));
    }

    /// <summary>Each template writes the kind's field names protected as the set says, so a pasted connection string's Options is never plain.</summary>
    [Fact]
    public void Every_templates_fields_are_protected_as_the_kinds_set_says()
    {
        var presets = TemplateChoice.All.SelectMany(choice => choice.Lead.Concat(choice.Trail).Select(preset => (choice.Kind, Preset: preset))).ToList();

        Assert.Contains(presets, held => held.Preset.Name == NewItemViewModel.OptionsField);
        Assert.Contains(presets, held => held.Preset is { Name: KindFieldNames.Pin, OnlyWhenHeld: true });
        Assert.Contains(presets, held => held.Preset is { Name: KindFieldNames.Brand, OnlyWhenHeld: true });
        Assert.All(presets, held => Assert.Equal(!KnownPlainFields.IsPlain(held.Preset.Name, isProtected: false, held.Kind), held.Preset.IsProtected));
    }

    /// <summary>A pasted string fills the fields, the engine from its scheme and the SSL mode from its options, and is kept whole too, as a Secret, masked in the form.</summary>
    [Fact]
    public async Task A_pasted_connection_string_fills_a_database_and_is_kept_whole_as_a_secret()
    {
        const string pasted = "postgres://app:s3cret@db.example.com:5432/billing?sslmode=require&connect_timeout=10";
        var form = NewItemForm.Open(_entries, "billing db", ItemTemplate.Database);
        form.Engine = DatabaseEngines.Named("Redis");
        Assert.True(form.ShowsConnectionString);

        _clipboard.Plant(pasted);
        await form.ConnectionString.Paste();

        Assert.Null(form.ConnectionStringNote);
        Assert.True(form.ConnectionString.HasValue);
        Assert.Equal(pasted.Length, form.ConnectionString.MaskedLength);
        Assert.NotNull(form.UnsavedDraft);
        Assert.Equal(("db.example.com", "app", "PostgreSQL"), (form.Host, form.Username, form.Engine?.Name));
        Assert.Equal(
            [(NewItemViewModel.PortField, "5432"), (NewItemViewModel.DatabaseField, "billing"), (DatabaseEngines.SslModeField, "require"), (NewItemViewModel.OptionsField, "connect_timeout=10")],
            form.CustomFields.Where(field => !field.IsBuilt && field.ComposeValue().Length > 0).Select(field => (field.Name, field.ComposeValue())));
        Assert.True(form.CustomFields.Single(field => field.Name == NewItemViewModel.OptionsField).TakesSecret);
        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "billing db"));
        Assert.Equal(("app", "s3cret"), (item.Entry.Username, item.Entry.Password));
        Assert.Equal("db.example.com", item.Read(NewItemViewModel.HostField));
        Assert.Equal("5432", item.Read(NewItemViewModel.PortField));
        Assert.Equal("billing", item.Read(NewItemViewModel.DatabaseField));
        Assert.Equal("require", item.Read(DatabaseEngines.SslModeField));
        Assert.Equal("connect_timeout=10", item.Read(NewItemViewModel.OptionsField));
        Assert.Contains(new EntryField(NewItemViewModel.OptionsField, true, false), item.Fields);
        Assert.Equal("postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}?sslmode={S:SSL mode}&connect_timeout=10", item.Read(DatabaseEngines.UrlField));
        Assert.Equal(pasted, item.Read(NewItemViewModel.ConnectionStringField));
        var kept = Assert.Single(_session.Unlocked!.Fields(new EntryName(string.Empty, "billing db"))!, field => field.Name == NewItemViewModel.ConnectionStringField);
        Assert.Equal((FieldType.Secret, false, true), (kept.Type, kept.IsTypeGuessed, kept.IsProtected));
    }

    /// <summary>Redis says TLS by its scheme alone, so a URL that lost it would send the password in the clear.</summary>
    [Theory]
    [InlineData("rediss://default:s3cret@cache.example.com:6380/0", "rediss")]
    [InlineData("REDISS://:s3cret@cache.example.com:6380", "rediss")]
    [InlineData("redis://default:s3cret@cache.example.com:6379/0", "redis")]
    public async Task A_pasted_Redis_address_keeps_whether_it_is_encrypted(string pasted, string scheme)
    {
        var form = NewItemForm.Open(_entries, "cache", ItemTemplate.Database);
        _clipboard.Plant(pasted);
        await form.ConnectionString.Paste();
        Assert.Equal("Redis", form.Engine?.Name);
        _entries.ConfirmAddCommand.Press();

        var name = new EntryName(string.Empty, "cache");
        Assert.StartsWith($"{scheme}://", Reopened(name).Read(DatabaseEngines.UrlField), StringComparison.Ordinal);
        Assert.StartsWith($"{scheme}://", _session.Unlocked!.FillPlaceholders(name, Reopened(name).Read(DatabaseEngines.UrlField))!.Value, StringComparison.Ordinal);

        // Another user of the server connects as this one does.
        _entries.Selected = _entries.Rows.Single(row => row.Title == "cache");
        _entries.Detail!.AddUserCommand.Press();
        var another = _entries.NewItem!;
        another.Title = "cache reader";
        another.Username = "reader";
        _entries.ConfirmAddCommand.Press();
        Assert.StartsWith($"{scheme}://", Reopened(new EntryName(string.Empty, "cache reader")).Read(DatabaseEngines.UrlField), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_connection_string_keypaste_cannot_read_fills_nothing_says_so_and_is_kept_as_pasted()
    {
        const string pasted = "not a connection string at all";
        var form = NewItemForm.Open(_entries, "odd db", ItemTemplate.Database);

        _clipboard.Plant(pasted);
        await form.ConnectionString.Paste();

        Assert.Equal(Resources.Strings.ConnectionStringNotRead, form.ConnectionStringNote);
        Assert.DoesNotContain(pasted, form.ConnectionStringNote, StringComparison.Ordinal);
        Assert.True(form.ConnectionString.HasValue);
        Assert.Equal((string.Empty, string.Empty), (form.Host, form.Username));
        _entries.ConfirmAddCommand.Press();

        Assert.Equal(pasted, Reopened(new EntryName(string.Empty, "odd db")).Read(NewItemViewModel.ConnectionStringField));
    }

    [Fact]
    public async Task A_pasted_connection_string_adds_a_row_for_its_options()
    {
        var form = NewItemForm.Open(_entries, "cache", ItemTemplate.Database);
        Assert.DoesNotContain(form.TrailCustomFields, field => field.Name == NewItemViewModel.OptionsField);

        _clipboard.Plant("Server=tcp:sql.example.com,1433;Database=orders;User Id=sa;Password=pw;Encrypt=True");
        await form.ConnectionString.Paste();

        Assert.Equal(("sql.example.com", "sa", "SQL Server"), (form.Host, form.Username, form.Engine?.Name));
        Assert.Contains((NewItemViewModel.PortField, "1433"), form.PresetCustomFields.Select(field => (field.Name, field.Value)));
        Assert.Contains((NewItemViewModel.OptionsField, "Encrypt=True"), form.TrailCustomFields.Select(field => (field.Name, field.ComposeValue())));
    }

    [Fact]
    public void A_note_is_its_notes_alone()
    {
        var form = NewItemForm.Open(_entries, "recovery codes", ItemTemplate.Note);
        form.Username = "left over from the login";
        form.Notes = "1234-5678";
        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "recovery codes"));
        Assert.Equal("1234-5678", item.Entry.Notes);
        Assert.Equal((string.Empty, string.Empty, string.Empty), (item.Entry.Username, item.Entry.Password, item.Entry.Url));
        Assert.Empty(item.Fields);
    }

    [Fact]
    public void A_kind_starts_with_its_own_fields()
    {
        var form = NewItemForm.Open(_entries);

        // A login starts with its username, password, website, one-time code and notes (final 1105).
        Assert.True(form.ShowsUsername && form.ShowsPassword && form.ShowsUrl && form.ShowsOneTimeCode && form.ShowsNotes);
        _entries.CancelAddCommand.Press();

        var note = NewItemForm.Open(_entries, template: ItemTemplate.Note);

        Assert.True(note.ShowsNotes);
        Assert.False(note.ShowsUrl || note.ShowsUsername || note.ShowsPassword || note.ShowsOneTimeCode);
    }

    /// <summary>Add field starts an empty row at once: its name, then a pasted value, guess its type, marked until the person chooses one.</summary>
    [Fact]
    public void Add_field_starts_an_empty_row_whose_type_is_guessed_until_it_is_chosen()
    {
        var form = NewItemForm.Open(_entries, "guessing");
        form.AddFieldCommand.Press();
        var added = Assert.Single(form.AddedCustomFields);
        Assert.Equal((string.Empty, string.Empty, true, true), (added.Name, added.ComposeValue(), added.IsUntouched, added.IsTypeGuessed));

        // A row left empty is not written.
        form.AddFieldCommand.Press();

        added.Name = "Host";
        Assert.Equal((FieldType.Text, true), (added.Type, added.IsTypeGuessed));
        Assert.Contains(added.TypeChooser.Options, option => option is { Type: FieldType.Text, IsChosen: true, IsGuessed: true });

        added.Value = "https://eu.example.com";
        added.SettleTypeCommand.Execute(null);
        Assert.Equal((FieldType.Url, true), (added.Type, added.IsTypeGuessed));

        added.TypeChooser.Options.Single(option => option.Type == FieldType.Email).Command.Press(added.TypeChooser.Options.Single(option => option.Type == FieldType.Email));
        Assert.Equal((FieldType.Email, false), (added.Type, added.IsTypeGuessed));
        added.Value = "https://us.example.com";
        added.SettleTypeCommand.Execute(null);
        Assert.Equal(FieldType.Email, added.Type);

        _entries.ConfirmAddCommand.Press();
        Assert.Equal([new EntryField("Host", false, false) { Type = FieldType.Email }], Reopened(new EntryName(string.Empty, "guessing")).Fields);
    }

    /// <summary>A pasted secret goes to the masked input before anything shows it, and naming the row afterwards never brings it out.</summary>
    [Fact]
    public void A_pasted_secret_is_masked_and_stays_so_when_the_row_is_named()
    {
        const string token = "ghp_0123456789abcdefghijABCDEFGHIJ012345";
        var form = NewItemForm.Open(_entries, "pasted");
        form.AddFieldCommand.Press();
        var added = form.AddedCustomFields[0];
        added.Name = "Host";
        added.Value = token;

        Assert.Equal((FieldType.Secret, true, string.Empty), (added.Type, added.TakesSecret, added.Value));
        Assert.Equal(token.Length, added.Secret.MaskedLength);

        added.Name = "Port";
        Assert.Equal((FieldType.Secret, string.Empty), (added.Type, added.Value));

        _entries.ConfirmAddCommand.Press();
        var item = Reopened(new EntryName(string.Empty, "pasted"));
        Assert.Equal(token, item.Read("Port"));
        // The guess stays marked, so Security can ask for it to be checked.
        Assert.Equal([new EntryField("Port", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }], item.Fields);
    }

    /// <summary>A value typed masked stays masked and saves protected whatever its row is named after; only a type the person chooses shows it.</summary>
    [Theory]
    [InlineData("hunter2", "Host")]
    [InlineData("https://eu.example.com", "Homepage")]
    [InlineData("2026-12-01", "Port")]
    public void Naming_a_row_never_uncovers_the_value_typed_masked(string typed, string name)
    {
        var form = NewItemForm.Open(_entries, "covered");
        form.AddFieldCommand.Press();
        var added = form.AddedCustomFields[0];
        Assert.True(added.TakesSecret);
        Type(added.Secret, typed);

        added.Name = name;
        Assert.Equal((FieldType.Secret, true, true, string.Empty), (added.Type, added.IsTypeGuessed, added.TakesSecret, added.Value));

        _entries.ConfirmAddCommand.Press();
        var item = Reopened(new EntryName(string.Empty, "covered"));
        Assert.Equal([new EntryField(name, true, false) { Type = FieldType.Secret, IsTypeGuessed = true }], item.Fields);
        Assert.Equal(typed, item.Read(name));
    }

    [Fact]
    public void Choosing_a_type_shows_a_value_typed_masked()
    {
        var form = NewItemForm.Open(_entries, "chosen");
        form.AddFieldCommand.Press();
        var added = form.AddedCustomFields[0];
        Type(added.Secret, "hunter2");
        added.Name = "Host";
        added.TypeChoice = FieldTypeChoice.Of(FieldType.Text);

        Assert.Equal((FieldType.Text, "hunter2", false), (added.Type, added.Value, added.Secret.HasValue));
    }

    [Fact]
    public void A_custom_and_a_protected_field_are_written_with_the_item()
    {
        var form = NewItemForm.Open(_entries, "extras");
        form.AddFieldCommand.Press();
        form.AddFieldCommand.Press();
        form.CustomFields[0].Name = "Host";
        form.CustomFields[0].Value = "eu";
        form.CustomFields[1].Name = "RECOVERY_CODE";
        Type(form.CustomFields[1].Secret, "1234");
        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "extras"));
        // Each named field keeps its guessed type, marked as a guess, and the item keeps the order they were added in.
        Assert.Equal([new EntryField("Host", false, false) { Type = FieldType.Text, IsTypeGuessed = true }, new EntryField("RECOVERY_CODE", true, false) { Type = FieldType.Secret, IsTypeGuessed = true }], item.Fields);
        Assert.Equal("eu", item.Read("Host"));
        Assert.Equal("1234", item.Read("RECOVERY_CODE"));
    }

    [Fact]
    public void Changing_a_fields_type_after_typing_keeps_the_typed_value()
    {
        var form = NewItemForm.Open(_entries, "retyped");
        form.AddFieldCommand.Press();
        form.AddFieldCommand.Press();
        form.CustomFields[0].Name = "Region";
        form.CustomFields[0].Value = "eu-west-1";
        form.CustomFields[0].TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        form.CustomFields[1].Name = "DEPLOY_TOKEN";
        Type(form.CustomFields[1].Secret, "tok-1234");
        form.CustomFields[1].TypeChoice = FieldTypeChoice.Of(FieldType.Text);
        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "retyped"));
        Assert.Equal("eu-west-1", item.Read("Region"));
        Assert.Equal("tok-1234", item.Read("DEPLOY_TOKEN"));
        Assert.Contains(new EntryField("Region", true, false) { Type = FieldType.Secret }, item.Fields);
    }

    [Fact]
    public void A_field_name_keypaste_will_not_write_refuses_the_item_and_names_the_field()
    {
        var form = NewItemForm.Open(_entries, "refused");
        form.AddFieldCommand.Press();
        form.CustomFields[0].Name = "Password";
        _entries.ConfirmAddCommand.Press();

        Assert.True(form.CustomFields[0].HasProblem);
        Assert.NotNull(_entries.NewItem);
        Assert.Null(_session.Unlocked!.Find(new EntryName(string.Empty, "refused")));
    }

    [Fact]
    public void A_typed_custom_field_is_a_draft_to_keep()
    {
        var form = NewItemForm.Open(_entries);
        Assert.Null(form.UnsavedDraft);

        form.AddFieldCommand.Press();
        Assert.Null(form.UnsavedDraft);

        form.CustomFields[0].Value = "typed";
        Assert.NotNull(form.UnsavedDraft);
    }

    [Fact]
    public void The_generator_starts_from_the_password_and_changes_it_only_on_Apply()
    {
        var form = NewItemForm.Open(_entries);
        form.OpenGeneratorCommand.Execute(null);
        form.Generators.Shown!.UseCommand.Press();
        var before = form.Password.Compose();
        form.OpenGeneratorCommand.Execute(null);

        var panel = form.Generators.Shown!;
        Assert.True(panel.Uses);
        Assert.Same(form.Password, panel.Target);
        Assert.Equal(before, panel.Reveal());

        panel.Generator.Length = 12;
        Assert.Equal(before, form.Password.Compose());
        Assert.Equal(12, panel.MaskedLength);

        panel.CancelCommand.Execute(null);
        Assert.False(form.Generators.Shown is not null);
        Assert.Equal(before, form.Password.Compose());
        Assert.NotEqual(12, form.Generator.Length);

        form.OpenGeneratorCommand.Execute(null);
        panel = form.Generators.Shown!;
        panel.Generator.Length = 12;
        var chosen = panel.Reveal();
        panel.UseCommand.Press();

        Assert.False(form.Generators.Shown is not null);
        Assert.Equal(chosen, form.Password.Compose());
        Assert.True(form.Password.IsGenerated);
        Assert.Equal(12, form.Generator.Length);
        Assert.True(panel.Value.IsZeroed);
    }

    [Fact]
    public void A_used_value_is_kept_at_once_and_Create_moves_it_to_the_new_item_with_its_settings()
    {
        var form = NewItemForm.Open(_entries, "mastodon");
        form.OpenGeneratorCommand.Execute(null);
        var popover = form.Generators.Shown!;
        popover.Generator.UseWords = true;
        var chosen = popover.Reveal();
        popover.UseCommand.Press();

        var kept = Assert.Single(_session.Unlocked!.ReadGeneratorHistory());
        Assert.Null(kept.ItemUuid);

        _entries.ConfirmAddCommand.Press();

        var vault = _session.Unlocked!;
        var created = vault.ReadEntries().Single(entry => entry.Title == "mastodon");
        var name = new EntryName(created.GroupPath, created.Title);
        var moved = Assert.Single(vault.ReadGeneratorHistory());
        Assert.Equal(vault.EntryUuid(name), moved.ItemUuid);
        using (var value = vault.ReadGenerated(moved.Id))
        {
            Assert.Equal(chosen, new string(value!.Value));
        }

        Assert.Equal(SecretRecipeKind.Words, vault.ReadGeneratorSettings(name)?.Kind);
        Assert.Empty(vault.ReadHistory(name)!);
    }

    [Fact]
    public void Choices_the_generator_refuses_disable_Apply()
    {
        var form = NewItemForm.Open(_entries);
        form.OpenGeneratorCommand.Execute(null);
        var panel = form.Generators.Shown!;

        panel.Generator.Uppercase = false;
        panel.Generator.Lowercase = false;
        panel.Generator.Digits = false;
        panel.Generator.Symbols = false;

        Assert.False(panel.UseCommand.CanExecute(null));

        panel.Generator.Digits = true;

        Assert.True(panel.UseCommand.CanExecute(null));
    }

    [Fact]
    public void The_username_box_suggests_the_usernames_the_vault_uses_and_never_another_field()
    {
        _session.Unlocked!.AddEntry(new VaultEntry { Title = "mail", Username = "alex@example.com", Password = "alex-secret-password", Notes = "alex-recovery-code" });
        _session.Unlocked.AddEntry(new VaultEntry { Title = "chat", Username = "Alex", Password = "p" });
        var form = NewItemForm.Open(_entries);

        Assert.Empty(form.SuggestedUsernames);
        Assert.Null(form.SuggestedUsernamesSpoken);

        form.Username = "alex";

        Assert.Equal(["Alex", "alex@example.com"], form.SuggestedUsernames);
        Assert.Equal("Completes to alex@example.com, used in this vault. Tab accepts it; Down arrow lists all 2 matches; Escape dismisses it.", form.SuggestedUsernamesSpoken);

        form.Username = "alex@example.com";

        Assert.Empty(form.SuggestedUsernames);

        form.Username = "secret";

        Assert.Empty(form.SuggestedUsernames);
    }

    [Fact]
    public void The_username_boxs_list_and_its_spoken_count_offer_at_most_eight_and_nothing_once_disposed()
    {
        for (var index = 0; index < 10; index++)
        {
            _session.Unlocked!.AddEntry(new VaultEntry { Title = $"mail {index}", Username = $"alex{index}@example.com", Password = "p" });
        }

        var form = NewItemForm.Open(_entries);
        form.Username = "example";

        Assert.Equal(8, form.SuggestedUsernames.Count);
        Assert.Contains("8 usernames", form.SuggestedUsernamesSpoken, StringComparison.Ordinal);
        Assert.Equal(8, form.SuggestUsernames("example").Count);

        form.Dispose();

        Assert.Empty(form.UsedUsernames);
        Assert.Empty(form.SuggestedUsernames);
    }

    [Fact]
    public void Adding_a_field_announces_the_rows_and_the_buttons_that_read_it()
    {
        var form = NewItemForm.Open(_entries);
        var raised = new List<string>();
        form.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? string.Empty);

        form.AddFieldCommand.Press();

        string[] shown =
        [
            nameof(NewItemViewModel.ShowsUsername),
            nameof(NewItemViewModel.ShowsPassword),
            nameof(NewItemViewModel.ShowsUrl),
            nameof(NewItemViewModel.ShowsOneTimeCode),
            nameof(NewItemViewModel.ShowsHost),
            nameof(NewItemViewModel.ShowsEngine),
            nameof(NewItemViewModel.ShowsKey),
            nameof(NewItemViewModel.ShowsConnectionString),
            nameof(NewItemViewModel.ShowsConnectionStringHelp),
            nameof(NewItemViewModel.ShowsNotes),
            nameof(NewItemViewModel.PresetCustomFields),
            nameof(NewItemViewModel.TrailCustomFields),
            nameof(NewItemViewModel.AddedCustomFields),
        ];
        Assert.Equal(shown.Order(StringComparer.Ordinal), raised.Order(StringComparer.Ordinal));
    }

    // New item opens as the kind it was asked for, with no grid of kinds first (310): untitled, holding no draft, offering no Passkey kind.
    [Fact]
    public void A_kind_opens_its_form_untitled_and_holding_no_draft()
    {
        _entries.BeginAddOfKindCommand.Press(ItemTemplate.Card);
        var form = _entries.NewItem!;

        Assert.Equal(ItemTemplate.Card, form.Template);
        Assert.DoesNotContain(TemplateChoice.All, choice => choice.Label.Contains("Passkey", StringComparison.Ordinal));
        Assert.Equal(string.Empty, form.Title);
        Assert.False(form.HasTitleProblem, "an untouched title is refused before Save");
        Assert.Null(form.UnsavedDraft);
    }

    /// <summary>A project's variable is an ordinary item tagged into it, so New item, its menus and Change kind never offer the Project kind; an item that kept it still lays out as one.</summary>
    [Fact]
    public void The_project_kind_is_never_offered_for_a_new_item_and_an_existing_one_still_reads()
    {
        Assert.DoesNotContain(TemplateChoice.All, choice => choice.Template == ItemTemplate.Project || choice.Kind == ItemKind.Project);
        Assert.DoesNotContain(TemplateChoice.Kept, choice => choice.Kind == ItemKind.Project);
        Assert.DoesNotContain(TemplateChoice.Common, choice => choice.Kind == ItemKind.Project);
        Assert.Equal(ItemKind.Project, TemplateChoice.For(EntryKind.Project).Kind);
    }

    [Theory]
    [InlineData("Login", ItemKind.Login)]
    [InlineData("ApiKey", ItemKind.ApiKey)]
    [InlineData("Card", ItemKind.Card)]
    [InlineData("Note", ItemKind.SecureNote)]
    [InlineData("Identity", ItemKind.Identity)]
    [InlineData("SshKey", ItemKind.SshKey)]
    [InlineData("Server", ItemKind.Server)]
    [InlineData("Database", ItemKind.Database)]
    [InlineData("Wifi", ItemKind.Wifi)]
    [InlineData("Blank", ItemKind.None)]
    public void Each_template_keeps_its_kind_and_takes_custom_fields(string template, ItemKind kind)
    {
        var form = NewItemForm.Open(_entries, "made", Enum.Parse<ItemTemplate>(template));
        form.KeyName = "MADE_KEY";
        Type(form.KeyValue, "k");
        form.AddFieldCommand.Press();
        form.CustomFields[^1].Name = "Region";
        form.CustomFields[^1].Value = "eu";
        _entries.ConfirmAddCommand.Press();

        Assert.False(_entries.IsAdding);
        var item = Reopened(new EntryName(string.Empty, "made"));
        Assert.Equal(kind, item.Entry.Kind);
        Assert.Equal("eu", item.Read("Region"));
    }

    [Theory]
    [InlineData("Card", "Credit Card", "Number")]
    [InlineData("Identity", "Identity", "Passport number")]
    public void A_card_or_identity_writes_the_tag_that_gives_its_fields_their_types(string template, string tag, string field)
    {
        var form = NewItemForm.Open(_entries, "mine", Enum.Parse<ItemTemplate>(template));

        // An identity starts with no protected field, so the person adds one.
        if (!form.PresetCustomFields.Any(custom => custom.Name == field))
        {
            form.AddFieldCommand.Press();
            form.CustomFields[^1].Name = field;
            form.CustomFields[^1].TypeChoice = FieldTypeChoice.Of(FieldType.Secret);
        }

        var isPreset = form.PresetCustomFields.Any(custom => custom.Name == field);
        Type(form.CustomFields.Single(custom => custom.Name == field).Secret, "4111");
        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "mine"));
        Assert.Equal([tag], item.Tags);
        Assert.Equal([new EntryField(field, true, false) { Type = isPreset ? null : FieldType.Secret }], item.Fields);
        Assert.Equal("4111", item.Read(field));
        Assert.Equal(FieldType.Secret, FieldTypes.OfRequest(field, item.Entry.Kind, item.Fields[0].Type, isProtected: true));
    }

    [Fact]
    public void A_presets_field_left_empty_is_neither_written_nor_a_draft()
    {
        var form = NewItemForm.Open(_entries, "card", ItemTemplate.Card);

        Assert.Equal(["Cardholder name", "Number", "Expiration date", "Security code"], form.CustomFields.Select(custom => custom.Name));
        Assert.True(form.CustomFields.Single(custom => custom.Name == "Number").IsProtected);

        form.CustomFields.Single(custom => custom.Name == "Cardholder name").Value = "M Okafor";
        Assert.NotNull(form.UnsavedDraft);
        _entries.ConfirmAddCommand.Press();

        Assert.Equal([new EntryField("Cardholder name", false, false)], Reopened(new EntryName(string.Empty, "card")).Fields);
    }

    /// <summary>With several vaults open the form names the one in view, which the item is saved in.</summary>
    [Fact]
    public void With_several_vaults_open_a_new_item_names_the_vault_in_view_and_is_saved_there()
    {
        var toasts = new List<string>();
        using var entries = new EntriesViewModel(_session, _countdown)
        {
            VaultTitle = "vault",
            AddsToOneOfSeveralVaults = () => true,
            Toast = (text, _) => toasts.Add(text),
            Place = ItemPlace.Cards,
        };
        var form = NewItemForm.Open(entries);

        Assert.Equal("vault › No folder", form.LocationLine);
        form.Title = "gcp";
        entries.ConfirmAddCommand.Press();

        // Cards does not list a login, so the notice says where it went.
        Assert.False(entries.IsAdding);
        Assert.Equal(["Saved gcp in vault."], toasts);
        Assert.Equal(ItemKind.Login, Reopened(new EntryName(string.Empty, "gcp")).Entry.Kind);
    }

    [Fact]
    public void New_item_opens_the_places_kind_or_a_login_where_every_kind_is_listed()
    {
        using var entries = new EntriesViewModel(_session, _countdown) { VaultTitle = "Acme", Place = ItemPlace.Cards };

        entries.BeginAddCommand.Press();
        Assert.Equal(ItemTemplate.Card, entries.NewItem!.Template);
        entries.CancelAddCommand.Press();

        entries.Place = ItemPlace.All;

        entries.BeginAddCommand.Press();
        Assert.Equal(ItemTemplate.Login, entries.NewItem!.Template);
    }

    [Theory]
    [InlineData("github", "otp", "is already in that group")]
    [InlineData("OpenAI", "otp", "Name the key as a project reads it")]
    [InlineData("OpenAI", "api key", "Name the key as a project reads it")]
    [InlineData("OpenAI", "KPXC_KEY", "Name the key as a project reads it")]
    public void A_refused_item_writes_nothing_and_keeps_the_form_open(string title, string key, string says)
    {
        var before = File.ReadAllBytes(_vaultPath);
        var form = NewItemForm.Open(_entries, "" + title, title == "github" ? ItemTemplate.Login : ItemTemplate.ApiKey);
        form.KeyName = key;
        Type(form.KeyValue, "sk-refused");
        _entries.ConfirmAddCommand.Press();

        Assert.True(_entries.IsAdding);
        Assert.Contains(says, form.TitleProblem ?? form.KeyNameProblem, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));
    }

    [Fact]
    public void A_login_with_a_one_time_code_keeps_it_as_its_TOTP_in_the_same_write()
    {
        var form = NewItemForm.Open(_entries, "gitlab");
        Type(form.OneTimeCode, "gezd gnbv gy3t qojq gezd gnbv gy3t qojq");
        _entries.ConfirmAddCommand.Press();

        Assert.False(_entries.IsAdding);
        var item = Reopened(new EntryName(string.Empty, "gitlab"));
        Assert.Equal([new EntryField("otp", true, true)], item.Fields);
        Assert.Equal("otpauth://totp/gitlab?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&period=30&digits=6&issuer=gitlab", item.Read("otp"));
        Assert.Equal(0, item.Revisions);
    }

    [Fact]
    public void A_refused_one_time_code_says_why_writes_nothing_and_is_disposed_on_cancel()
    {
        var before = File.ReadAllBytes(_vaultPath);
        var form = NewItemForm.Open(_entries, "gitlab");
        Type(form.OneTimeCode, "otpauth://hotp/gitlab?secret=GEZDGNBVGY3TQOJQ&counter=1");
        Assert.Equal("this new item", form.UnsavedDraft);

        _entries.ConfirmAddCommand.Press();

        Assert.True(_entries.IsAdding);
        Assert.True(form.HasOneTimeCodeProblem);
        Assert.Equal("The link holds a counter-based HOTP, which keypaste does not compute.", form.OneTimeCodeProblem);
        Assert.Equal(before, File.ReadAllBytes(_vaultPath));

        _entries.CancelAddCommand.Press();

        Assert.True(form.OneTimeCode.IsZeroed);
    }

    [Fact]
    public void A_one_time_code_is_a_type_any_kinds_added_field_can_have()
    {
        var form = NewItemForm.Open(_entries, "recovery", ItemTemplate.Note);
        Assert.False(form.ShowsOneTimeCode);

        form.AddFieldCommand.Press();
        var added = form.AddedCustomFields[0];
        added.Name = "Code";
        added.TypeChoice = FieldTypeChoice.Of(FieldType.OneTimeCode);
        Type(added.Secret, "123456");
        _entries.ConfirmAddCommand.Press();
        Assert.True(_entries.IsAdding);
        Assert.Equal(Keypaste.Core.Totp.TotpSetup.CodeRefusal, added.Problem);

        added.Secret.Replace("gezd gnbv gy3t qojq gezd gnbv gy3t qojq");
        _entries.ConfirmAddCommand.Press();

        Assert.False(_entries.IsAdding);
        Assert.Equal([new EntryField("Code", true, false) { Type = FieldType.OneTimeCode }], Reopened(new EntryName(string.Empty, "recovery")).Fields);
    }

    [Fact]
    public void Cancelling_or_locking_disposes_what_was_typed()
    {
        var form = NewItemForm.Open(_entries, template: ItemTemplate.ApiKey);
        Type(form.KeyValue, "sk-typed");

        _entries.CancelAddCommand.Press();

        Assert.Null(_entries.NewItem);
        Assert.True(form.KeyValue.IsZeroed);
    }

    /// <summary>A save the vault's file refuses leaves the form open with everything as it was typed.</summary>
    [Fact]
    public void A_failed_save_keeps_everything_typed()
    {
        var form = NewItemForm.Open(_entries, "gitlab", ItemTemplate.Login);
        form.Username = "ada";
        form.Url = "https://gitlab.example";
        form.Notes = "typed notes";
        form.AddFieldCommand.Press();
        var custom = form.CustomFields[^1];
        custom.Name = "Region";
        custom.Value = "eu-west-1";
        Type(form.Password, "pw-typed");

        File.WriteAllText(_vaultPath, "not a vault");
        _entries.ConfirmAddCommand.Press();

        Assert.Same(form, _entries.NewItem);
        Assert.Equal(("gitlab", "ada", "https://gitlab.example", "typed notes"), (form.Title, form.Username, form.Url, form.Notes));
        Assert.Equal(("Region", "eu-west-1"), (custom.Name, custom.ComposeValue()));
        Assert.Equal("pw-typed", form.Password.Compose());
    }

    private static void Type(SecretField field, string text)
    {
        foreach (var c in text)
        {
            field.Type(c);
        }
    }

    /// <summary>
    /// The item's icon switches its kind: a login's filled username, typed password, website and own field stay where they were, the website listed
    /// as kept from Login since a database's template leaves it out, and the item is saved as the new kind.
    /// </summary>
    [Fact]
    public void Switching_kind_keeps_standard_fields_and_the_persons_own_and_saves_the_new_kind()
    {
        var form = NewItemForm.Open(_entries, "billing", ItemTemplate.Login);
        form.Username = "app";
        Type(form.Password, "typed-pw-1");
        form.Url = "https://billing.example.com";
        form.AddFieldCommand.Press();
        form.CustomFields[^1].Name = "Region";
        form.CustomFields[^1].Value = "eu-west-1";

        Assert.True(form.SwitchTemplateCommand.CanExecute(ItemTemplate.Database));
        Assert.False(form.SwitchTemplateCommand.CanExecute(ItemTemplate.Login));
        form.SwitchTemplateCommand.Execute(ItemTemplate.Database);

        Assert.Equal(ItemTemplate.Database, form.Template);
        Assert.Equal(("app", "https://billing.example.com"), (form.Username, form.Url));
        Assert.True(form.ShowsUrl && form.ShowsHost && form.ShowsEngine && form.ShowsConnectionString);
        Assert.False(form.ShowsOneTimeCode);
        Assert.True(form.Password.HasValue && !form.Password.IsGenerated);
        Assert.Equal("Kept from Login: Website.", form.CarriedOver);
        var region = Assert.Single(form.AddedCustomFields);
        Assert.Equal(("Region", "eu-west-1", false), (region.Name, region.ComposeValue(), region.IsCarried));
        Assert.Contains(form.PresetCustomFields, field => field.Name == NewItemViewModel.PortField);
        Assert.Contains(form.SwitchTemplates, option => option.Template == ItemTemplate.Database && option.Icon == "check");

        Assert.True(form.HasCarriedOver);

        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "billing"));
        Assert.Equal((ItemKind.Database, "app", "typed-pw-1", "https://billing.example.com"), (item.Entry.Kind, item.Entry.Username, item.Entry.Password, item.Entry.Url));
        Assert.Equal("eu-west-1", item.Read("Region"));
    }

    /// <summary>
    /// A template's filled field goes into the next kind's field of the same name, and any other becomes a custom field: a hidden one stays a
    /// masked Secret, moved without ever reaching a plain input, so a switch never shows a secret.
    /// </summary>
    [Fact]
    public async Task Switching_kind_carries_template_fields_typed_and_never_unmasks_a_secret()
    {
        const string options = "sslcert-secret-sentinel";
        const string pasted = "postgres://app:conn-pw@db.example.com:6543/billing?" + options;
        var form = NewItemForm.Open(_entries, "billing db", ItemTemplate.Database);
        _clipboard.Plant(pasted);
        await form.ConnectionString.Paste();
        Assert.True(form.CustomFields.Single(field => field.Name == NewItemViewModel.OptionsField).TakesSecret);

        form.SwitchTemplateCommand.Execute(ItemTemplate.Server);

        Assert.Equal(("db.example.com", "app"), (form.Host, form.Username));
        Assert.True(form.Password.HasValue);
        Assert.False(form.ShowsConnectionString);
        Assert.Equal("6543", form.PresetCustomFields.Single(field => field.Name == NewItemViewModel.PortField).Value);
        var database = form.AddedCustomFields.Single(field => field.Name == NewItemViewModel.DatabaseField);
        Assert.Equal(("billing", false, true), (database.Value, database.IsProtected, database.IsCarried));
        var carriedOptions = form.AddedCustomFields.Single(field => field.Name == NewItemViewModel.OptionsField);
        var connection = form.AddedCustomFields.Single(field => field.Name == NewItemViewModel.ConnectionStringField);
        Assert.All([carriedOptions, connection], field =>
        {
            Assert.Equal(FieldType.Secret, field.Type);
            Assert.True(field.TakesSecret && !field.TakesText);
            Assert.Equal(string.Empty, field.Value);
        });
        Assert.Equal(pasted.Length, connection.Secret.MaskedLength);
        Assert.DoesNotContain(form.CustomFields, field => field.Value.Contains("conn-pw", StringComparison.Ordinal) || field.Value.Contains(options, StringComparison.Ordinal));
        Assert.StartsWith("Kept from Database: ", form.CarriedOver, StringComparison.Ordinal);


        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "billing db"));
        Assert.Equal(ItemKind.Server, item.Entry.Kind);
        Assert.Equal(pasted, item.Read(NewItemViewModel.ConnectionStringField));
        Assert.Equal(options, item.Read(NewItemViewModel.OptionsField));
        var kept = Assert.Single(_session.Unlocked!.Fields(new EntryName(string.Empty, "billing db"))!, field => field.Name == NewItemViewModel.OptionsField);
        Assert.Equal((FieldType.Secret, true), (kept.Type, kept.IsProtected));
        Assert.Equal("billing", item.Read(NewItemViewModel.DatabaseField));
    }

    /// <summary>A card's number, a hidden field, carried to a login stays masked; an applied password stays, and goes only where the kind has none.</summary>
    [Fact]
    public void Switching_kind_keeps_a_card_number_masked_and_an_applied_password_as_it_is()
    {
        var form = NewItemForm.Open(_entries, "visa", ItemTemplate.Card);
        form.CustomFields.Single(field => field.Name == KindFieldNames.Number).Fill("4111111111111111");

        form.SwitchTemplateCommand.Execute(ItemTemplate.Login);

        var number = form.AddedCustomFields.Single(field => field.Name == KindFieldNames.Number);
        Assert.True(number.TakesSecret);
        Assert.Equal(string.Empty, number.Value);
        Assert.Equal(16, number.Secret.MaskedLength);
        form.OpenGeneratorCommand.Execute(null);
        form.Generators.Shown!.UseCommand.Press();
        var applied = form.Password.Compose();

        form.SwitchTemplateCommand.Execute(ItemTemplate.Database);
        Assert.Equal(applied, form.Password.Compose());
        form.SwitchTemplateCommand.Execute(ItemTemplate.Wifi);
        Assert.Equal(applied, form.Password.Compose());
        Assert.False(form.ShowsUsername);
        Assert.Equal(16, form.AddedCustomFields.Single(field => field.Name == KindFieldNames.Number).Secret.MaskedLength);

        // The tag written is the kind's it ends as, and no other's.
        form.SwitchTemplateCommand.Execute(ItemTemplate.Identity);
        _entries.ConfirmAddCommand.Press();
        Assert.Equal([ItemKinds.IdentityTag], Reopened(new EntryName(string.Empty, "visa")).Tags);
    }

    private Item Reopened(EntryName name)
    {
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        var entry = vault.Find(name) ?? throw new Xunit.Sdk.XunitException($"no '{name}' in the file");
        var fields = vault.Fields(name)!;
        return new Item(
            entry,
            fields,
            vault.Tags(name)!,
            vault.ReadHistory(name)!.Count,
            fields.ToDictionary(field => field.Name, field => vault.ReadField(name, field.Name)!));
    }

    private sealed record Item(VaultEntry Entry, IReadOnlyList<EntryField> Fields, IReadOnlyList<string> Tags, int Revisions, Dictionary<string, string> Values)
    {
        internal string Read(string field) => Values[field];
    }
}
