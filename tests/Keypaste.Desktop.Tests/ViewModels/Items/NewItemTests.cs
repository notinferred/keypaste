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
    /// A new database asks for its engine first, then shows that engine's rows and the address they write as they are typed, its secrets masked;
    /// its generated password is letters and digits alone, which KeePassXC's unencoded filling takes too.
    /// </summary>
    [Fact]
    public void A_database_is_its_engine_first_then_the_rows_that_write_its_address()
    {
        var form = NewItemForm.Open(_entries, "billing db", ItemTemplate.Database);
        var database = form.Database!;

        Assert.False(database.HasEngine || form.CanSave);
        Assert.Equal(["PostgreSQL", "MySQL", "MariaDB", "SQL Server", "MongoDB", "Redis", "Another database"], DatabaseForm.EngineChoices);
        Assert.False(form.ShowsOneTimeCode || form.ShowsUsernameRow || form.ShowsPasswordRow || form.ShowsHost);
        Assert.Empty(form.CustomFields);
        _entries.ConfirmAddCommand.Press();
        Assert.NotNull(_entries.NewItem);

        database.ChooseEngineCommand.Execute("MySQL");
        Assert.True(form.CanSave);
        Assert.False(database.IsChanged);
        Assert.Equal("Empty means 3306.", database.PortBeside);
        Assert.Equal("Appears once there is a host.", database.AddressShown);
        database.OpenGeneratorCommand.Execute(null);
        form.Generators.Shown!.UseCommand.Press();
        database.Host = "db.acme.internal";
        database.Username = "app_rw";
        database.DatabaseName = "billing";
        Assert.Equal($"mysql://app_rw:{DatabaseForm.Mask}@db.acme.internal/billing", database.AddressShown);
        Assert.NotNull(form.UnsavedDraft);

        database.EngineChoice = "PostgreSQL";
        database.Port = "6432";
        _entries.ConfirmAddCommand.Press();

        var name = new EntryName(string.Empty, "billing db");
        var item = Reopened(name);
        Assert.Equal(PasswordGenerator.DefaultLength, item.Entry.Password.Length);
        Assert.True(item.Entry.Password.All(char.IsAsciiLetterOrDigit), "a database's generated password is URL-safe");
        Assert.Equal("PostgreSQL", item.Read(DatabaseEngines.EngineField));
        Assert.Equal("postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}", item.Read(DatabaseEngines.UrlField));
        Assert.Contains(new EntryField(DatabaseEngines.UrlField, true, false), item.Fields);
        Assert.True(_session.Unlocked!.AddressFollowsFields(name));
        Assert.Equal($"postgresql://app_rw:{item.Entry.Password}@db.acme.internal:6432/billing", _session.Unlocked!.FillField(name, DatabaseEngines.UrlField)!.Value);

        // What its user may do is written in the saved item's Edit.
        var saved = _entries.Detail!;
        saved.EditCommand.Press();
        Type(saved.EditedTrailFields.Single(row => row.Name == NewItemViewModel.AccessField).Value, "read/write on billing");
        saved.SaveCommand.Press();
        Assert.Equal("read/write on billing", Reopened(name).Read(NewItemViewModel.AccessField));
    }

    [Fact]
    public void A_database_url_is_written_only_with_a_host_and_a_known_engine()
    {
        var form = NewItemForm.Open(_entries, "no host", ItemTemplate.Database);
        form.Database!.EngineChoice = "PostgreSQL";
        _entries.ConfirmAddCommand.Press();
        Assert.DoesNotContain(Reopened(new EntryName(string.Empty, "no host")).Fields, field => field.Name == DatabaseEngines.UrlField);

        form = NewItemForm.Open(_entries, "ledger", ItemTemplate.Database);
        form.Database!.EngineChoice = "Another database";
        form.Database.OtherEngine = "CockroachDB";
        form.Database.Host = "ledger.internal";
        Assert.Equal(Resources.Strings.EngineNotKnown, form.Database.EngineNote);
        _entries.ConfirmAddCommand.Press();
        var ledger = Reopened(new EntryName(string.Empty, "ledger"));
        Assert.Equal("CockroachDB", ledger.Read(DatabaseEngines.EngineField));
        Assert.DoesNotContain(ledger.Fields, field => field.Name == DatabaseEngines.UrlField);
    }

    /// <summary>A wrong port or host says so at its row once its box is left, and Save writes nothing and goes to it.</summary>
    [Theory]
    [InlineData("db.internal", "54a2", DatabaseProblem.Port, "A port is a number from 1 to 65535.")]
    [InlineData("db.internal:5433/newsletter", "", DatabaseProblem.Host, "Only the server's name goes here. Put 5433 in Port and newsletter in Database.")]
    [InlineData("postgres://app:hunter2@db.internal/x", "", DatabaseProblem.Host, "This is a whole address. Press Paste address above to fill every field from it.")]
    [InlineData("app:hunter2@db.internal", "", DatabaseProblem.Host, "Only the server's name goes here.")]
    public void A_wrong_host_or_port_says_so_at_its_row_and_refuses_the_save(string host, string port, DatabaseProblem problem, string says)
    {
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        var database = form.Database!;
        database.EngineChoice = "PostgreSQL";
        database.Host = host;
        database.Port = port;
        Assert.False(database.HasHostProblem || database.HasPortProblem);
        DatabaseProblem? refused = null;
        form.DatabaseRefused += wrong => refused = wrong;

        _entries.ConfirmAddCommand.Press();

        Assert.Equal(problem, refused);
        Assert.Equal(says, problem == DatabaseProblem.Port ? database.PortProblem : database.HostProblem);
        Assert.Null(_session.Unlocked!.Find(new EntryName(string.Empty, "db")));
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

    /// <summary>A pasted address fills every row, the engine too, and isn't kept beside them, since the address the rows write says the same.</summary>
    [Fact]
    public async Task A_pasted_address_fills_every_row_and_is_not_kept_beside_them()
    {
        var form = NewItemForm.Open(_entries, "billing db", ItemTemplate.Database);

        await Paste(form, "postgres://app:s%2F3cret@db.example.com:5432/billing?sslmode=require&sslrootcert=/etc/ca.pem&connect_timeout=10");

        var database = form.Database!;
        Assert.Equal(("PostgreSQL", "db.example.com", "5432", "app", "billing", "Always", "/etc/ca.pem"), (database.EngineChoice, database.Host, database.Port, database.Username, database.DatabaseName, database.Ssl!.Label, database.ServerCertificate));
        Assert.True(form.Password.Holds("s/3cret") && database.Options.Holds("connect_timeout=10"));
        Assert.Equal("Filled host, port, user, password, database and SSL. 1 setting without a row of its own is under Advanced.", database.PasteNote);
        Assert.Equal("Server's certificate, 1 other option", database.AdvancedHolds);
        Assert.Equal($"postgresql://app:{DatabaseForm.Mask}@db.example.com:5432/billing?sslmode=require&sslrootcert=/etc/ca.pem&{DatabaseForm.Mask}", database.AddressShown);
        Assert.NotNull(form.UnsavedDraft);
        _entries.ConfirmAddCommand.Press();

        var name = new EntryName(string.Empty, "billing db");
        var item = Reopened(name);
        Assert.Equal(("app", "s/3cret", "require"), (item.Entry.Username, item.Entry.Password, item.Read(DatabaseEngines.SslModeField)));
        Assert.Contains(new EntryField(NewItemViewModel.OptionsField, true, false), item.Fields);
        Assert.DoesNotContain(item.Fields, field => field.Name == NewItemViewModel.ConnectionStringField);
        Assert.Equal("postgresql://app:s%2F3cret@db.example.com:5432/billing?sslmode=require&sslrootcert=/etc/ca.pem&connect_timeout=10", _session.Unlocked!.FillField(name, DatabaseEngines.UrlField)!.Value);
    }

    /// <summary>A second address never keeps the user or password of the first, and Undo paste puts every row back until the next change.</summary>
    [Fact]
    public async Task A_second_paste_keeps_nothing_of_the_first_and_Undo_puts_it_back()
    {
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        var database = form.Database!;
        await Paste(form, "postgresql://app:first-pw@db.internal:5433/newsletter?sslmode=require&connect_timeout=10");

        await Paste(form, "mysql://shop.internal/shop");

        Assert.Equal(("MySQL", "shop.internal", string.Empty, string.Empty, false, false), (database.EngineChoice, database.Host, database.Port, form.Username, form.Password.HasValue, database.Options.HasValue));
        Assert.Equal("Filled host and database. This address has no user or password, so the earlier ones are gone.", database.PasteNote);

        Assert.True(database.UndoPasteCommand.CanExecute(null));
        database.UndoPasteCommand.Execute(null);

        Assert.Equal(("PostgreSQL", "db.internal", "5433", "app", "newsletter", "Always"), (database.EngineChoice, database.Host, database.Port, form.Username, database.DatabaseName, database.Ssl!.Label));
        Assert.True(form.Password.Holds("first-pw") && database.Options.Holds("connect_timeout=10"));
        Assert.False(database.UndoPasteCommand.CanExecute(null));

        await Paste(form, "mysql://shop.internal/shop");
        database.Port = "3307";
        Assert.False(database.UndoPasteCommand.CanExecute(null));
    }

    /// <summary>An address the rows can't write is kept exactly, leads, and says why without its secrets; Write it from the fields drops what has no row.</summary>
    [Fact]
    public async Task An_address_with_a_part_that_has_no_row_is_kept_as_pasted()
    {
        const string tunnel = "postgresql+ssh://deploy:hop-pw@bastion.internal/app:Tq7v@db.internal/newsletter";
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        await Paste(form, tunnel);
        var database = form.Database!;

        Assert.True(database.IsKept);
        Assert.Equal("It goes through an SSH server, deploy@bastion.internal, which has no row here, so it is kept as pasted.", database.PasteNote);
        Assert.Equal($"postgresql+ssh://deploy@bastion.internal/app:{DatabaseForm.Mask}@db.internal/newsletter", database.AddressShown);
        Assert.Equal(("db.internal", "app"), (database.Host, database.Username));
        _entries.ConfirmAddCommand.Press();

        var name = new EntryName(string.Empty, "db");
        Assert.Equal(tunnel, Reopened(name).Read(DatabaseEngines.UrlField));
        Assert.False(_session.Unlocked!.AddressFollowsFields(name));
        Assert.Equal(tunnel, _session.Unlocked!.FillPlaceholders(name, tunnel)!.Value);

        var saved = _entries.Detail!;
        saved.EditCommand.Press();
        saved.DatabaseEdit!.WriteFromFieldsCommand.Execute(null);
        saved.SaveCommand.Press();
        Assert.True(_session.Unlocked!.AddressFollowsFields(name));
        Assert.Equal("postgresql://app:Tq7v@db.internal/newsletter", DatabaseItem.Read(_session.Unlocked!, name)!.Address);
    }

    /// <summary>No change of engine or of how MongoDB is reached turns encryption off, whichever choice was made before.</summary>
    [Fact]
    public void A_changed_engine_never_turns_encryption_off()
    {
        foreach (var before in DatabaseEngines.All)
        {
            foreach (var after in DatabaseEngines.All)
            {
                foreach (var choice in before.SslChoices.Where(choice => choice.Does >= DatabaseSsl.Always || (before.IsCluster && choice.Does == DatabaseSsl.Unset)))
                {
                    var form = NewItemForm.Open(_entries, template: ItemTemplate.Database).Database!;
                    form.EngineChoice = before.IsCluster ? "MongoDB" : before.Name;
                    form.ConnectBy = before.IsCluster ? "Cluster name" : "Host and port";
                    form.Ssl = form.SslRows.First(row => row.Choice == choice);

                    form.EngineChoice = after.IsCluster ? "MongoDB" : after.Name;
                    form.ConnectBy = after.IsCluster ? "Cluster name" : "Host and port";

                    Assert.True(form.Ssl!.Choice!.Does >= DatabaseSsl.Always || (after.IsCluster && form.Ssl.Choice.Does == DatabaseSsl.Unset), $"{before.Name} {choice.Does} to {after.Name} {form.Ssl.Choice.Does}");
                    _entries.CancelAddCommand.Press();
                }
            }
        }
    }

    /// <summary>An address that can't be read is kept and said to be, with no row filled and none of it shown.</summary>
    [Fact]
    public async Task An_address_that_cant_be_read_is_kept_and_fills_no_row()
    {
        const string address = "postgresql://app:5ecr?t@db.internal/app";
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        await Paste(form, address);
        var database = form.Database!;

        Assert.True(database.IsKept);
        Assert.Equal((string.Empty, string.Empty, string.Empty, string.Empty, false, DatabaseForm.Mask), (database.Host, database.Port, database.Username, database.DatabaseName, form.Password.HasValue, database.AddressShown));
        Assert.Equal("keypaste can't tell this address's parts apart, so it is kept as pasted and shown nowhere. A ?, @ or : in a password must be encoded.", database.PasteNote);
        _entries.ConfirmAddCommand.Press();

        var name = new EntryName(string.Empty, "db");
        Assert.Equal(address, _session.Unlocked!.ReadField(name, DatabaseEngines.UrlField));
        Assert.Equal([DatabaseEngines.UrlField, DatabaseEngines.EngineField], _session.Unlocked!.Fields(name)!.Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal(DatabaseForm.Mask, _entries.Detail!.AddressShown);
    }

    /// <summary>An open edit holds no other option in the clear, and typing in a row takes no copy of the password, which here is far larger than all else a key press makes.</summary>
    [Fact]
    public async Task Typing_in_a_row_reads_no_password()
    {
        const int long_ = 1_000_000;
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        await Paste(form, "postgresql://app:s3cret@db/orders?sslpassword=0pt-secret");
        _entries.ConfirmAddCommand.Press();
        var detail = _entries.Detail!;
        detail.EditCommand.Press();
        var edit = detail.DatabaseEdit!;
        detail.NewPassword.Replace(new string('x', long_));
        var before = GC.GetAllocatedBytesForCurrentThread();

        edit.Host = "db2";
        edit.Port = "5433";
        _ = (edit.AddressShown, edit.AddressSpoken, edit.HasAddress, edit.IsChanged, edit.AdvancedHolds);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, long_);
        Assert.True(edit.IsChanged);
        var held = typeof(DatabaseForm).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Select(field => field.GetValue(edit)).OfType<DatabaseConnection>();
        Assert.All(held, connection => Assert.DoesNotContain("0pt-secret", connection.Options, StringComparison.Ordinal));
    }

    /// <summary>SSL is set in its own row, so a second setting typed among the other options is refused there, and never saved under the row.</summary>
    [Fact]
    public async Task A_second_ssl_setting_among_the_other_options_is_refused()
    {
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        await Paste(form, "postgresql://db/orders?sslmode=verify-full");
        DatabaseProblem? refused = null;
        form.DatabaseRefused += wrong => refused = wrong;
        form.Database!.Options.Replace("connect_timeout=5&sslmode=disable");

        _entries.ConfirmAddCommand.Press();

        Assert.Equal(("OtherSsl", true), (refused?.ToString(), form.Database.ShowsAdvanced));
        Assert.Equal("SSL has its own row above. Take sslmode out of here.", form.Database.OptionsProblem);
        Assert.Null(_session.Unlocked!.Find(new EntryName(string.Empty, "db")));

        form.Database.Options.Replace("connect_timeout=5");
        Assert.Null(form.Database.OptionsProblem);
        _entries.ConfirmAddCommand.Press();
        Assert.Equal("postgresql://db/orders?sslmode=verify-full&connect_timeout=5", DatabaseItem.Read(_session.Unlocked!, new EntryName(string.Empty, "db"))!.Address);
    }

    /// <summary>An SSL setting among the other options that the new engine doesn't take goes, is named, and leaves an encrypted choice in its place.</summary>
    [Fact]
    public async Task A_changed_engine_says_which_ssl_option_it_cant_take()
    {
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        await Paste(form, "postgresql://db/orders?ssl=true&connect_timeout=5");

        form.Database!.EngineChoice = "MySQL";

        Assert.Equal("Always", form.Database.Ssl!.Label);
        Assert.Equal("MySQL doesn't take ssl, so it is out of Other options and \"Always\" is chosen. Check that it connects.", form.Database.SslNote);
        Assert.True(form.Database.Options.Holds("connect_timeout=5"));
    }

    /// <summary>A database's own spaces are part of its name and its user's, and are saved as pasted.</summary>
    [Fact]
    public async Task A_name_or_user_with_spaces_is_kept_as_it_is()
    {
        const string address = "postgresql://%20reader%20@db/%20orders%20";
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        await Paste(form, address);
        Assert.Equal(address, form.Database!.ComposeAddress());
        _entries.ConfirmAddCommand.Press();

        Assert.Equal(address, DatabaseItem.Read(_session.Unlocked!, new EntryName(string.Empty, "db"))!.Address);
    }

    /// <summary>A database made a server and a database again has each of its fields once, so a second address keeps nothing of the first.</summary>
    [Fact]
    public async Task A_kind_switched_away_and_back_keeps_one_of_each_field()
    {
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        await Paste(form, "postgresql://one/shop?sslmode=require&application_name=first");
        form.SwitchTemplateCommand.Execute(ItemTemplate.Server);
        form.SwitchTemplateCommand.Execute(ItemTemplate.Database);

        Assert.Empty(form.CustomFields);
        form.Database!.EngineChoice = "PostgreSQL";
        Assert.Equal("postgresql://one/shop?sslmode=require&application_name=first", form.Database.ComposeAddress());

        await Paste(form, "postgresql://two");
        _entries.ConfirmAddCommand.Press();
        Assert.Equal("postgresql://two", DatabaseItem.Read(_session.Unlocked!, new EntryName(string.Empty, "db"))!.Address);
    }

    /// <summary>Undo paste brings back a generated password as the generated one it was, so its save keeps the settings that made it.</summary>
    [Fact]
    public async Task Undo_paste_brings_back_a_generated_password_as_generated()
    {
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        form.Database!.EngineChoice = "PostgreSQL";
        form.OpenGeneratorCommand.Execute(null);
        form.Generators.Shown!.UseCommand.Press();
        await Paste(form, "postgresql://reader:pw@db/orders");
        Assert.False(form.Password.IsGenerated);

        form.Database.UndoPasteCommand.Execute(null);

        Assert.True(form.Password.IsGenerated);
    }

    /// <summary>Text that is no address changes nothing and says so, without repeating it.</summary>
    [Fact]
    public async Task What_is_no_address_changes_nothing_and_says_so()
    {
        var form = NewItemForm.Open(_entries, "odd db", ItemTemplate.Database);
        form.Database!.EngineChoice = "PostgreSQL";
        form.Database.Host = "db.internal";

        await Paste(form, "hunter2 is not an address");

        Assert.Equal((true, Resources.Strings.NotADatabaseAddress, "db.internal"), (form.Database.PasteFailed, form.Database.PasteNote, form.Database.Host));
    }

    /// <summary>A changed engine keeps the server and who signs in, drops the old usual port, and never makes SSL weaker unasked.</summary>
    [Fact]
    public async Task A_changed_engine_keeps_the_connection_and_says_what_it_lost()
    {
        var form = NewItemForm.Open(_entries, "db", ItemTemplate.Database);
        await Paste(form, "postgresql://app:pw@db.internal:5432/news?sslmode=require");
        var database = form.Database!;

        database.EngineChoice = "MySQL";
        Assert.Equal($"mysql://app:{DatabaseForm.Mask}@db.internal/news?ssl-mode=REQUIRED", database.AddressShown);
        Assert.Equal("Was PostgreSQL. Check SSL and Other options before saving.", database.EngineNote);

        database.EngineChoice = "SQL Server";
        Assert.Equal(("Always, and check its certificate and name", "SQL Server has no \"Always\", so \"Always, and check its certificate and name\" is chosen. Check that it connects."), (database.Ssl!.Label, database.SslNote));
        database.Ssl = database.SslRows.Single(row => row.Label == "Always, without checking the server");
        Assert.Equal($"sqlserver://app:{DatabaseForm.Mask}@db.internal?database=news&encrypt=true&TrustServerCertificate=true", database.AddressShown);

        database.EngineChoice = "MongoDB";
        database.ConnectBy = "Cluster name";
        Assert.Equal("MongoDB SRV", database.EngineName);
        Assert.False(database.TakesPort);
        Assert.StartsWith("mongodb+srv://", database.AddressShown, StringComparison.Ordinal);
    }

    private async Task Paste(NewItemViewModel form, string text)
    {
        _clipboard.Plant(text);
        await form.Database!.PasteCommand.PressAsync();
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
            nameof(NewItemViewModel.ShowsKey),
            nameof(NewItemViewModel.ShowsUsernameRow),
            nameof(NewItemViewModel.ShowsPasswordRow),
            nameof(NewItemViewModel.OffersNote),
            nameof(NewItemViewModel.ShowsNotes),
            nameof(NewItemViewModel.PresetCustomFields),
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
        form.Database?.ChooseEngineCommand.Execute("PostgreSQL");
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
        Assert.True(form.ShowsUrl && form.Database is { HasEngine: false, Username: "app" });
        Assert.False(form.ShowsOneTimeCode);
        Assert.True(form.Password.HasValue && !form.Password.IsGenerated);
        Assert.Equal("Kept from Login: Website.", form.CarriedOver);
        var region = Assert.Single(form.AddedCustomFields);
        Assert.Equal(("Region", "eu-west-1", false), (region.Name, region.ComposeValue(), region.IsCarried));
        Assert.Contains(form.SwitchTemplates, option => option.Template == ItemTemplate.Database && option.Icon == "check");

        Assert.True(form.HasCarriedOver);

        form.Database.EngineChoice = "PostgreSQL";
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
        await form.Database!.PasteCommand.PressAsync();

        form.SwitchTemplateCommand.Execute(ItemTemplate.Server);

        Assert.Equal(("db.example.com", "app"), (form.Host, form.Username));
        Assert.True(form.Password.HasValue);
        Assert.Null(form.Database);
        Assert.Equal("6543", form.PresetCustomFields.Single(field => field.Name == NewItemViewModel.PortField).Value);
        var database = form.AddedCustomFields.Single(field => field.Name == NewItemViewModel.DatabaseField);
        Assert.Equal(("billing", false, true), (database.Value, database.IsProtected, database.IsCarried));
        var carriedOptions = form.AddedCustomFields.Single(field => field.Name == NewItemViewModel.OptionsField);
        Assert.All([carriedOptions], field =>
        {
            Assert.Equal(FieldType.Secret, field.Type);
            Assert.True(field.TakesSecret && !field.TakesText);
            Assert.Equal(string.Empty, field.Value);
        });
        Assert.DoesNotContain(form.CustomFields, field => field.Value.Contains("conn-pw", StringComparison.Ordinal) || field.Value.Contains(options, StringComparison.Ordinal));
        Assert.StartsWith("Kept from Database: ", form.CarriedOver, StringComparison.Ordinal);


        _entries.ConfirmAddCommand.Press();

        var item = Reopened(new EntryName(string.Empty, "billing db"));
        Assert.Equal(ItemKind.Server, item.Entry.Kind);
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
        form.CustomFields.Single(field => field.Name == KindFieldNames.Number).Secret.Replace("4111111111111111");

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
