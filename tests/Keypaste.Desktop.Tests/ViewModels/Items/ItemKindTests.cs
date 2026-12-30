using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Items;

/// <summary>
/// An item follows its kind after Save as the New form does: its template's fields among its own rows in the template's order,
/// a known plain field in the clear and every other masked, and Edit offering only the rows its kind uses, a plain value
/// written out and a protected one kept behind its mask, with no placeholder.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ItemKindTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _secret = "SENTINEL-KIND-SECRET-9d41c2";
    private const string _plainSecret = "SENTINEL-PLAIN-SECRET-77ab01";

    private static readonly EntryName _db = new(string.Empty, "billing-db · app_rw");
    private static readonly EntryName _readOnly = new(string.Empty, "billing-db · app_ro");
    private static readonly EntryName _migrator = new(string.Empty, "billing-db · migrator");
    private static readonly EntryName _elsewhere = new(string.Empty, "reports-db");
    private static readonly EntryName _card = new(string.Empty, "Visa");
    private static readonly EntryName _wifi = new(string.Empty, "home wifi");
    private static readonly EntryName _login = new(string.Empty, "github");
    private static readonly EntryName _old = new(string.Empty, "old db");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-item-kind-").FullName;
    private readonly string _vaultPath;

    public ItemKindTests()
    {
        _vaultPath = Path.Combine(_directory, "vault.kdbx");

        using var vault = ClaimedVault.Create(_vaultPath, _master);
        Database(vault, _db, "app_rw", "DB.acme.internal", "read/write on billing\nno DDL", ["env:billing:prod"]);
        Database(vault, _readOnly, "app_ro", "db.acme.internal", "read only", ["env:billing:prod", "env:billing:staging"]);
        Database(vault, _migrator, "migrator", "db.acme.internal", "DDL", []);
        Database(vault, _elsewhere, "reporter", "reports.acme.internal", string.Empty, []);
        vault.SetExpiryUnchecked(_migrator, AppClock.Start.AddDays(12));

        vault.CreateEntry(
            new VaultEntry { Title = _card.Title, GroupPath = string.Empty, Kind = ItemKind.Card },
            [new FieldWrite("Security code", "123", Protect: true), new FieldWrite("Number", _secret, Protect: true), new FieldWrite("Cardholder name", "M Okafor", Protect: false), new FieldWrite("Expiration date", "09/29", Protect: false), new FieldWrite("Region", _plainSecret, Protect: false)],
            [ItemKinds.CardTag, "travel"]);
        vault.CreateEntry(new VaultEntry { Title = _wifi.Title, GroupPath = string.Empty, Password = "router-pw", Kind = ItemKind.Wifi }, [new FieldWrite("Network name", "acme-guest", Protect: false)], []);
        vault.CreateEntry(new VaultEntry { Title = _login.Title, GroupPath = string.Empty, Username = "maya", Password = "gh-pw", Url = "https://github.com", Kind = ItemKind.Login }, [new FieldWrite("Email", "maya@acme.dev", Protect: false)], []);
        vault.CreateEntry(
            new VaultEntry { Title = _old.Title, GroupPath = string.Empty, Username = "app", Password = "old-pw", Kind = ItemKind.Database },
            [new FieldWrite(IndexedEntry.HostField, "old.acme.internal", Protect: false), new FieldWrite(NewItemViewModel.ConnectionStringField, "postgres://app:old-pw@old.acme.internal/app", Protect: true)],
            []);
        vault.Save();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static void Database(Vault vault, EntryName name, string user, string host, string access, IReadOnlyList<string> tags) =>
        vault.CreateEntry(
            new VaultEntry { Title = name.Title, GroupPath = string.Empty, Username = user, Password = "pw-" + user, Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.UrlField, "postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}", Protect: true),
                new FieldWrite("Access", access, Protect: false),
                new FieldWrite(DatabaseEngines.SslModeField, "verify-full", Protect: false),
                new FieldWrite(DatabaseEngines.DatabaseField, "billing", Protect: false),
                new FieldWrite(DatabaseEngines.PortField, "5432", Protect: false),
                new FieldWrite(IndexedEntry.HostField, host, Protect: false),
                new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false),
            ],
            tags);

    [Theory]
    [InlineData("Database", "Engine,Host,Port,Database", "SSL mode,Options,DATABASE_URL,Connection string,Access")]
    [InlineData("Server", "Host,Port", "")]
    [InlineData("Card", "Cardholder name,Brand,Number,Expiration date,Security code,PIN", "")]
    [InlineData("Identity", "Name title,First name,Middle name,Last name,Company,Email,Phone,Address,City,State,Postal code,Country", "")]
    [InlineData("SshKey", "Private key,Public key,Fingerprint,Key type", "")]
    [InlineData("Wifi", "Network name", "")]
    [InlineData("Login", "", "")]
    public void The_registry_gives_each_kind_its_template_order(string template, string lead, string trail)
    {
        var choice = TemplateChoice.Of(Enum.Parse<ItemTemplate>(template));

        Assert.Equal(lead.Split(',', StringSplitOptions.RemoveEmptyEntries), choice.Lead.Select(field => field.Name));
        Assert.Equal(trail.Split(',', StringSplitOptions.RemoveEmptyEntries), choice.Trail.Select(field => field.Name));
        Assert.All(TemplateChoice.Kept, kept => Assert.Same(kept, TemplateChoice.For(EntryKinds.Of(new VaultEntry { Title = "x", Kind = kept.Kind }))));
    }

    [Fact]
    public void A_database_items_fields_join_its_card_in_template_order_around_its_user_and_password()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        Assert.Equal(["Engine", "Host", "Port", "Database"], detail.LeadFields.Select(row => row.Name));
        Assert.Equal(["SSL mode", "DATABASE_URL", "Access"], detail.TrailFields.Select(row => row.Name));
        Assert.Empty(detail.ListedFields);
        Assert.False(detail.HasListedFields);
        Assert.Equal("User", detail.UsernameLabel);
    }

    [Fact]
    public void A_cards_own_fields_lead_in_its_order_and_the_persons_own_stay_under_custom_fields()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_card);

        Assert.Equal(["Cardholder name", "Number", "Expiration date", "Security code"], detail.LeadFields.Select(row => row.Name));
        Assert.Equal(["Region"], detail.ListedFields.Select(row => row.Name));
        Assert.Equal("Username", detail.UsernameLabel);
    }

    /// <summary>A name of the kind's set the template does not offer, such as an imported card's Brand and PIN, is a row of the kind in the set's order on an item that holds it, and never an empty row.</summary>
    [Fact]
    public void A_set_field_the_template_does_not_offer_is_a_row_of_the_kind_only_when_held()
    {
        var imported = new EntryName(string.Empty, "Imported Visa");

        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            vault.CreateEntry(
                new VaultEntry { Title = imported.Title, GroupPath = string.Empty, Kind = ItemKind.Card },
                [new FieldWrite("PIN", "1234", Protect: true), new FieldWrite("Number", _secret, Protect: true), new FieldWrite("Brand", "Visa", Protect: false), new FieldWrite("Region", _plainSecret, Protect: false)],
                []);
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);
        var held = context.Open(imported);

        Assert.Equal(["Brand", "Number", "PIN"], held.LeadFields.Select(row => row.Name));
        Assert.Equal(["Region"], held.ListedFields.Select(row => row.Name));
        Assert.Equal("Visa", held.LeadFields[0].DisplayValue);

        held.EditCommand.Press();
        Assert.Equal(["Cardholder name", "Brand", "Number", "Expiration date", "Security code", "PIN"], held.EditedLeadFields.Select(row => row.Name));
        held.CancelCommand.Press();

        var bare = context.Open(_card);
        bare.EditCommand.Press();
        Assert.Equal(["Cardholder name", "Number", "Expiration date", "Security code"], bare.EditedLeadFields.Select(row => row.Name));
    }

    /// <summary>A known plain field shows its value; every other unprotected field stays masked and holds none, since imported items often keep a secret in one.</summary>
    [Fact]
    public void Known_plain_fields_show_their_values_and_any_other_unprotected_field_stays_masked()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var card = context.Open(_card);
        var rows = card.Fields.ToDictionary(row => row.Name);

        Assert.True(rows["Cardholder name"].ShowsInClear);
        Assert.Equal("M Okafor", rows["Cardholder name"].DisplayValue);
        Assert.Equal("09/29", rows["Expiration date"].Value);
        Assert.False(rows["Region"].ShowsInClear);
        Assert.Null(rows["Region"].Value);
        Assert.False(rows["Number"].ShowsInClear);
        Assert.Null(rows["Number"].Value);
        Assert.Equal(EntryFieldRow.MaskWidth, rows["Region"].MaskedLength);

        var db = context.Open(_db).Fields.ToDictionary(row => row.Name);
        Assert.Equal(("5432", "DB.acme.internal", "PostgreSQL"), (db["Port"].Value, db["Host"].Value, db["Engine"].Value));
        // Access is a named Note, whose lines show as any note's do.
        Assert.True(db["Access"].IsMultiline);
        Assert.True(db["Access"].ShowsInClear);
        Assert.NotEmpty(db["Access"].DisplayValue!);
        Assert.Null(db["DATABASE_URL"].Value);
    }

    /// <summary>A known name protected is secret again: masked, with no value read.</summary>
    [Fact]
    public void A_known_plain_field_that_is_protected_stays_masked()
    {
        using (var context = new UnlockedScreens(_vaultPath, _master))
        {
            Assert.True(context.Vault.SetFields(_wifi, [new FieldWrite("Network name", "acme-guest", Protect: true)]));
            context.Vault.Save();
        }

        using var reopened = new UnlockedScreens(_vaultPath, _master);
        var row = reopened.Open(_wifi).LeadFields.Single();

        Assert.False(row.ShowsInClear);
        Assert.Null(row.Value);
    }

    [Fact]
    public void A_card_and_an_identity_tag_is_kept_but_never_a_chip_in_the_view_or_in_edit()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_card);

        Assert.Equal(["Credit Card", "travel"], detail.Tags.Select(chip => chip.Tag).Order(StringComparer.Ordinal));
        Assert.Equal(["travel"], detail.RowTags.Select(chip => chip.Tag));

        detail.EditCommand.Press();
        Assert.Equal(["travel"], detail.DraftTags.Select(chip => chip.Tag));
        Assert.Null(detail.EditDraft());
        detail.NewNotes.Replace("renewed");
        detail.SaveCommand.Press();

        Assert.Contains(ItemKinds.CardTag, context.Vault.Tags(_card)!);
        Assert.Equal(EntryKind.Card, detail.Kind);
    }

    [Theory]
    [InlineData("Visa", false, false, false, "Cardholder name,Number,Expiration date,Security code", "")]
    [InlineData("home wifi", false, true, false, "Network name", "")]
    [InlineData("github", true, true, true, "", "")]
    [InlineData("billing-db · app_rw", true, true, false, "Engine,Host,Port,Database", "SSL mode,DATABASE_URL,Access")]
    public void Edit_offers_only_the_rows_the_kind_uses(string title, bool username, bool password, bool url, string lead, string trail)
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(new EntryName(string.Empty, title));

        detail.EditCommand.Press();

        Assert.Equal((username, password, url), (detail.EditsUsername, detail.EditsPassword, detail.EditsUrl));
        Assert.Equal(lead.Split(',', StringSplitOptions.RemoveEmptyEntries), detail.EditedLeadFields.Select(row => row.Name));
        Assert.Equal(trail.Split(',', StringSplitOptions.RemoveEmptyEntries), detail.EditedTrailFields.Select(row => row.Name));
        Assert.All(detail.EditedLeadFields.Concat(detail.EditedTrailFields), row => Assert.True(row.IsTemplate));
    }

    /// <summary>A plain known value is in its box to change in place; a protected one, and any other plain one, is never read and keeps its value unless typed over.</summary>
    [Fact]
    public void Edit_opens_every_value_and_an_untouched_secret_writes_nothing()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_card);

        detail.EditCommand.Press();
        var rows = detail.EditedLeadFields.Concat(detail.EditedFields).ToDictionary(row => row.Name);

        Assert.True(rows["Cardholder name"].TakesText);
        Assert.Equal("M Okafor", rows["Cardholder name"].Text);
        Assert.True(rows["Number"].TakesSecret);
        Assert.Null(rows["Number"].ValuePlaceholder);
        // Edit shows every secret, so each starts as the value it holds, in its buffer and never as text.
        Assert.Equal(string.Empty, rows["Number"].Text);
        Assert.True(rows["Number"].Value.Holds(_secret));
        Assert.True(rows["Region"].TakesSecret);
        Assert.Equal(string.Empty, rows["Region"].Text);
        Assert.True(rows["Region"].Value.Holds(_plainSecret));

        rows["Expiration date"].Text = "10/31";
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.Equal("10/31", context.Vault.ReadField(_card, "Expiration date"));
        Assert.Equal(_secret, context.Vault.ReadField(_card, "Number"));
        Assert.Equal(_plainSecret, context.Vault.ReadField(_card, "Region"));
        Assert.Contains(new EntryField("Expiration date", false, false) { Type = FieldType.Date }, context.Vault.Fields(_card)!);
    }

    [Fact]
    public void A_template_field_the_item_lacks_is_offered_empty_and_left_empty_writes_nothing()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_wifi);
        Assert.True(detail.ChangeKindCommand.CanExecute(TemplateChoice.Of(ItemTemplate.Card)));
        detail.ChangeKindCommand.Press(TemplateChoice.Of(ItemTemplate.Identity));
        detail = context.Entries.Detail!;

        detail.EditCommand.Press();
        Assert.Equal(["First name", "Last name", "Email", "Phone", "Address"], detail.EditedLeadFields.Select(row => row.Name));
        Assert.True(detail.EditedLeadFields.Single(row => row.Name == "Address").TakesLines);
        Assert.Null(detail.EditDraft());

        detail.EditedLeadFields.Single(row => row.Name == "Email").Text = "it@acme.dev";
        detail.SaveCommand.Press();

        // The unlock typed the item's fields, which keeps their order, so the new field goes last.
        Assert.Equal(["Network name", "Email"], context.Vault.Fields(_wifi)!.Select(field => field.Name));
        Assert.Equal("it@acme.dev", context.Vault.ReadField(_wifi, "Email"));
    }

    /// <summary>An item made before keypaste stopped keeping a pasted string keeps its Connection string, and an edit leaves it alone.</summary>
    [Fact]
    public void An_old_database_item_keeps_its_connection_string_through_an_edit()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_old);

        Assert.Equal(["Connection string"], detail.TrailFields.Select(row => row.Name));
        Assert.False(detail.TrailFields[0].ShowsInClear);

        detail.EditCommand.Press();
        Assert.Equal(["SSL mode", "Connection string", "Access"], detail.EditedTrailFields.Select(row => row.Name));
        detail.EditedLeadFields.Single(row => row.Name == "Host").Text = "new.acme.internal";
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.Equal("postgres://app:old-pw@old.acme.internal/app", context.Vault.ReadField(_old, NewItemViewModel.ConnectionStringField));
        Assert.Contains(new EntryField(NewItemViewModel.ConnectionStringField, true, false) { Type = FieldType.Secret, IsTypeGuessed = true }, context.Vault.Fields(_old)!);
        Assert.Equal("new.acme.internal", context.Vault.ReadField(_old, IndexedEntry.HostField));
    }

    [Fact]
    public void A_database_item_lists_the_users_on_its_server_and_no_other()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        Assert.True(detail.ShowsServer);
        Assert.Equal("DB.acme.internal:5432", detail.ServerAddress);
        Assert.Equal("3 users on this server", detail.ServerCount);
        Assert.Equal(["app_ro", "app_rw", "migrator"], detail.ServerUsers.Select(row => row.Label));
        Assert.Equal([false, true, false], detail.ServerUsers.Select(row => row.IsThis));
        Assert.Equal(
            ["read only · billing:prod, billing:staging", "read/write on billing · billing:prod", "DDL · expires in 12 days"],
            detail.ServerUsers.Select(row => row.Detail));
        Assert.Equal("1 user on this server", context.Open(_elsewhere).ServerCount);
        Assert.False(context.Open(_card).ShowsServer);

        detail = context.Open(_db);
        detail.ServerUsers[0].OpenCommand.Press();
        Assert.Equal(_readOnly.Title, context.Entries.Detail!.Title);
    }

    /// <summary>Add another user… copies the connection and leaves the user and password for the person, so nothing secret is copied.</summary>
    [Fact]
    public void Add_another_user_copies_the_connection_and_leaves_user_and_password_blank()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.AddUserCommand.Press();
        var form = context.Entries.NewItem!;

        Assert.Equal(ItemTemplate.Database, form.Template);
        Assert.Equal(("PostgreSQL", "DB.acme.internal", string.Empty), (form.Engine?.Name, form.Host, form.Username));
        Assert.False(form.Password.HasValue);
        Assert.Equal(
            [("Port", "5432"), ("Database", "billing")],
            form.PresetCustomFields.Select(field => (field.Name, field.Value)));
        Assert.Equal("verify-full", form.TrailCustomFields.Single(field => field.Name == DatabaseEngines.SslModeField).Value);
        Assert.Null(form.UnsavedDraft);

        form.Title = "billing-db · analyst";
        form.Username = "analyst";
        context.Entries.ConfirmAddCommand.Press();

        var created = new EntryName(string.Empty, "billing-db · analyst");
        Assert.Equal("analyst", context.Vault.Find(created)!.Username);
        Assert.Equal(4, DatabaseServers.Of(context.Vault, created)!.Users.Count);
    }

    [Fact]
    public void Changing_a_host_offers_to_update_the_other_users_on_the_server()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.EditCommand.Press();
        Assert.False(detail.OffersServerUpdate);

        detail.EditedLeadFields.Single(row => row.Name == "Host").Text = "db2.acme.internal";
        Assert.True(detail.OffersServerUpdate);
        Assert.Equal("Update the other users (2) to this host and port", detail.ServerUpdateLabel);

        detail.UpdateOtherUsers = true;
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.All([_db, _readOnly, _migrator], name => Assert.Equal("db2.acme.internal", context.Vault.ReadField(name, IndexedEntry.HostField)));
        Assert.Equal("reports.acme.internal", context.Vault.ReadField(_elsewhere, IndexedEntry.HostField));
        Assert.Equal(3, DatabaseServers.Of(context.Vault, _db)!.Users.Count);
    }

    [Fact]
    public void Changing_a_host_without_the_offer_changes_only_this_item()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.EditCommand.Press();
        detail.EditedLeadFields.Single(row => row.Name == "Host").Text = "db2.acme.internal";
        detail.SaveCommand.Press();

        Assert.Equal("db2.acme.internal", context.Vault.ReadField(_db, IndexedEntry.HostField));
        Assert.Equal("db.acme.internal", context.Vault.ReadField(_readOnly, IndexedEntry.HostField));
        Assert.Single(DatabaseServers.Of(context.Vault, _db)!.Users);
    }

    [Fact]
    public void Edit_sets_and_clears_a_database_users_expiry()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.EditCommand.Press();
        Assert.True(detail.ShowsExpiryEdit);
        Assert.Null(detail.DraftExpires);
        detail.DraftExpires = new DateTime(2027, 3, 1);
        detail.SaveCommand.Press();

        // The day chosen is the last one it works: it expires as that day ends, where the person is.
        Assert.Equal(new DateTimeOffset(DateTime.SpecifyKind(new DateTime(2027, 3, 1, 23, 59, 59), DateTimeKind.Local)), context.Vault.ReadTimes(_db)!.Expires);

        detail.EditCommand.Press();
        Assert.Equal(new DateTime(2027, 3, 1), detail.DraftExpires);
        detail.ClearExpiresCommand.Press();
        detail.SaveCommand.Press();

        Assert.Null(context.Vault.ReadTimes(_db)!.Expires);
        Assert.False(context.Open(_card).ShowsExpiryEdit);
    }

    [Fact]
    public void Updating_the_other_users_never_empties_their_host_or_port()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);

        detail.EditCommand.Press();
        detail.EditedLeadFields.Single(row => row.Name == "Host").Text = "db2.acme.internal";
        detail.EditedLeadFields.Single(row => row.Name == "Port").Text = string.Empty;
        detail.UpdateOtherUsers = true;
        detail.SaveCommand.Press();

        Assert.Null(context.Entries.Error);
        Assert.Equal(string.Empty, context.Vault.ReadField(_db, DatabaseEngines.PortField));
        Assert.All([_readOnly, _migrator], name => Assert.Equal(("db2.acme.internal", "5432"), (context.Vault.ReadField(name, IndexedEntry.HostField), context.Vault.ReadField(name, DatabaseEngines.PortField))));
        Assert.All([_readOnly, _migrator], name => Assert.False(context.Vault.Fields(name)!.Single(field => field.Name == IndexedEntry.HostField).IsProtected));
    }

    /// <summary>Symbols are left out of a database's generated password only while the item is a database; changed to another kind, the generator's default is back.</summary>
    [Fact]
    public void Leaving_the_database_kind_brings_the_generators_symbols_back()
    {
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(_db);
        Assert.False(Offered());

        detail.ChangeKindCommand.Press(TemplateChoice.Of(ItemTemplate.Login));

        Assert.Equal(EntryKind.Login, detail.Kind);
        Assert.True(Offered());

        bool Offered()
        {
            detail.GeneratePasswordCommand.Press();
            var symbols = detail.Generators.Shown!.Generator.Symbols;
            detail.CancelCommand.Press();
            return symbols;
        }
    }

    private const string _pasted = "rediss://default:old-pw@cache.example.com:6380/0";

    /// <summary>Only a Redis item made from a secure address whose URL lost that is told so, and not one whose SSL mode the person turned off.</summary>
    [Theory]
    [InlineData("Redis", "redis://{USERNAME}:{PASSWORD}@{S:Host}", _pasted, "", true)]
    [InlineData("Redis", "REDIS://cache.example.com", "REDISS://cache.example.com", "verify-full", true)]
    [InlineData("Redis", "redis://:{PASSWORD}@{S:Host}/{S:Database}", "jdbc:rediss://cache.example.com/0", "", true)]
    [InlineData("Redis", "redis://cache.example.com", _pasted, "disable", false)]
    [InlineData("Redis", "rediss://cache.example.com", _pasted, "", false)]
    [InlineData("Redis", "redis://cache.example.com", "redis://cache.example.com", "", false)]
    [InlineData("Redis", "redis://cache.example.com", null, "", false)]
    [InlineData("PostgreSQL", "redis://cache.example.com", _pasted, "", false)]
    public void Only_an_address_that_lost_its_encryption_is_told(string engine, string url, string? pasted, string sslMode, bool told)
    {
        var cache = Cache(engine, url, pasted, sslMode);
        using var context = new UnlockedScreens(_vaultPath, _master);

        var detail = context.Open(cache);

        Assert.Equal((told, told), (detail.OffersSecureAddress, detail.UseSecureAddressCommand.CanExecute(null)));
        Assert.False(context.Open(_db).OffersSecureAddress);
    }

    /// <summary>What the person changed in the address since stays: only its scheme changes, as one revision Undo takes back.</summary>
    [Fact]
    public async Task Using_the_secure_address_changes_the_encryption_alone()
    {
        const string edited = "redis://reader:{PASSWORD}@new.example.com:7000/2?client_name=redis://app";
        var cache = Cache("Redis", edited, _pasted, string.Empty);
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(cache);
        var fields = Values();
        var revisions = context.Vault.ReadHistory(cache)!.Count;
        var saves = 0;
        context.Session.Saved += (_, _) => saves++;

        await detail.UseSecureAddressCommand.PressAsync();

        Assert.Equal("rediss://reader:{PASSWORD}@new.example.com:7000/2?client_name=redis://app", context.Vault.ReadField(cache, DatabaseEngines.UrlField));
        Assert.Equal(fields.Where(field => field.Name != DatabaseEngines.UrlField), Values().Where(field => field.Name != DatabaseEngines.UrlField));
        Assert.True(context.Vault.Fields(cache)!.Single(field => field.Name == DatabaseEngines.UrlField).IsProtected);
        Assert.Equal((1, revisions + 1), (saves, context.Vault.ReadHistory(cache)!.Count));
        Assert.False(detail.OffersSecureAddress);
        Assert.Null(context.Entries.Error);
        Assert.Equal("DATABASE_URL replaced · the old one is kept in History", context.Entries.Notice);

        await context.Entries.UndoCommand.PressAsync();

        Assert.Equal(fields, Values());
        Assert.True(context.Entries.Detail!.OffersSecureAddress);

        List<(string Name, string? Value)> Values() => [.. context.Vault.Fields(cache)!.Select(field => (field.Name, context.Vault.ReadField(cache, field.Name)))];
    }

    /// <summary>Another user of the server gets an encrypted address, before the item's own is corrected and after, and none of its other options.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Another_user_never_gets_the_address_that_lost_its_encryption(bool corrected)
    {
        var cache = Cache("Redis", "redis://:{PASSWORD}@{S:Host}?client_name=app", _pasted, string.Empty);
        using var context = new UnlockedScreens(_vaultPath, _master);
        var detail = context.Open(cache);

        if (corrected)
        {
            await detail.UseSecureAddressCommand.PressAsync();
        }

        detail.AddUserCommand.Press();
        var form = context.Entries.NewItem!;
        form.Title = "cache reader";
        form.Username = "reader";
        context.Entries.ConfirmAddCommand.Press();

        Assert.Equal("rediss://{USERNAME}@{S:Host}", context.Vault.ReadField(new EntryName(string.Empty, "cache reader"), DatabaseEngines.UrlField));
    }

    // As 1.1.1 saved an address pasted into New item.
    private EntryName Cache(string engine, string url, string? pasted, string sslMode)
    {
        var name = new EntryName(string.Empty, "cache");
        using var vault = ClaimedVault.Open(_vaultPath, _master);
        List<FieldWrite> fields = [new(DatabaseEngines.EngineField, engine, Protect: false), new(IndexedEntry.HostField, "cache.example.com", Protect: false), new(DatabaseEngines.UrlField, url, Protect: true)];

        if (pasted is not null)
        {
            fields.Add(new(DatabaseEngines.ConnectionStringField, pasted, Protect: true));
        }

        if (sslMode.Length > 0)
        {
            fields.Add(new(DatabaseEngines.SslModeField, sslMode, Protect: false));
        }

        vault.CreateEntry(new VaultEntry { Title = name.Title, GroupPath = string.Empty, Password = "old-pw", Kind = ItemKind.Database }, fields, []);
        vault.Save();
        return name;
    }

    /// <summary>A Database item whose user or password the URL would take only encoded says so under its rows, naming neither the value nor the character.</summary>
    [Fact]
    public void A_database_url_a_password_would_break_is_flagged_in_the_pane()
    {
        using (var vault = ClaimedVault.Open(_vaultPath, _master))
        {
            Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(_readOnly, new ItemEdit { Password = "p@ss/" + _secret }).Outcome);
            vault.Save();
        }

        using var context = new UnlockedScreens(_vaultPath, _master);

        Assert.True(context.Open(_readOnly).DatabaseUrlBreaks);
        Assert.False(context.Open(_db).DatabaseUrlBreaks);
        Assert.False(context.Open(_login).DatabaseUrlBreaks);
    }
}
