using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A Database item's DATABASE_URL is written from its own fields wherever it leaves keypaste, and an older one fills in as it did: its unprotected
/// Host, Port, Database and SSL mode fill in as an env-named field does, a protected one or any other plain field still refuses
/// it, and its items group by server, one item per user.
/// </summary>
[Trait("Level", "Integration")]
public sealed class DatabaseItemTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _password = "SENTINEL-DB-PASSWORD-a1b2c3";
    private const string _template = "postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}?sslmode={S:SSL mode}";

    private static readonly EntryName _billing = new(string.Empty, "billing-db");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-database-item-").FullName;
    private readonly Vault _vault;

    public DatabaseItemTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), _master);
        _vault.CreateEntry(
            new VaultEntry { GroupPath = _billing.GroupPath, Title = _billing.Title, Username = "app_rw", Password = _password, Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false),
                new FieldWrite(IndexedEntry.HostField, "db.acme.internal", Protect: false),
                new FieldWrite(DatabaseEngines.PortField, "5432", Protect: false),
                new FieldWrite(DatabaseEngines.DatabaseField, "billing", Protect: false),
                new FieldWrite(DatabaseEngines.SslModeField, "verify-full", Protect: false),
                new FieldWrite(DatabaseEngines.UrlField, _template, Protect: true),
            ],
            ["env:billing:prod"]);
        _vault.Save();
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private void Follow() => Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_billing, new ItemEdit { AddressFollowsFields = true }).Outcome);

    private void Set(string field, string value) => Assert.True(_vault.SetFields(_billing, [new FieldWrite(field, value, Protect: field is KindFieldNames.Options or DatabaseEngines.UrlField)]));

    private string? Copied() => _vault.FillField(_billing, DatabaseEngines.UrlField)!.Value;

    /// <summary>
    /// Once an item's fields are its connection, a run, a copy and an agent's read get the address written from them as they are now, whichever
    /// app changed them: a new user, password, port, database, engine, SSL mode or option, each encoded.
    /// </summary>
    [Fact]
    public void Its_address_follows_its_fields_everywhere_it_leaves()
    {
        Follow();
        Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_billing, new ItemEdit { Username = "app@corp", Password = "p/a:s@s%" }).Outcome);
        Set(IndexedEntry.HostField, "2001:db8::7");
        Set(DatabaseEngines.PortField, "6432");
        Set(DatabaseEngines.DatabaseField, "my db");
        Set(KindFieldNames.Options, "application_name={USERNAME}");
        _vault.Save();
        const string address = "postgresql://app%40corp:p%2Fa%3As%40s%25@[2001:db8::7]:6432/my%20db?sslmode=verify-full&application_name=app%40corp";

        Assert.Equal(address, Copied());
        Assert.Contains(new EnvVariable(DatabaseEngines.UrlField, address), EnvResolution.Resolve(_vault, "billing", "prod", new ManualClock()).Variables);
        Assert.Equal(SavedRead.Current, _vault.ReadSavedFill(_billing, DatabaseEngines.UrlField, _template, out var agent));
        Assert.Equal(address, agent!.Value);

        Set(DatabaseEngines.EngineField, "MySQL");
        Set(DatabaseEngines.SslModeField, "REQUIRED");
        Assert.Equal("mysql://app%40corp:p%2Fa%3As%40s%25@[2001:db8::7]:6432/my%20db?ssl-mode=REQUIRED&application_name=app%40corp", Copied());
    }

    /// <summary>What a run's output is scrubbed of holds the password as the address spells it, and an agent's rules hear of every field the address reads.</summary>
    [Fact]
    public void An_encoded_secret_is_scrubbed_and_every_field_read_is_told()
    {
        Follow();
        Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_billing, new ItemEdit { Password = "p/a@s" }).Outcome);
        Set(KindFieldNames.Options, "sslpassword=q1w2");
        _vault.Save();

        var fills = EnvResolution.Resolve(_vault, "billing", "prod", new ManualClock()).Fills.Select(fill => fill.Value).ToList();

        Assert.Contains("p/a@s", fills);
        Assert.Contains("p%2Fa%40s", fills);
        Assert.Contains("sslpassword=q1w2", fills);
        Assert.Contains(KindFieldNames.Options, _vault.FilledFields(_billing, DatabaseEngines.UrlField).Select(read => read.Field));
    }

    /// <summary>A port or an engine another app broke refuses the address, naming the field and never its value.</summary>
    [Theory]
    [InlineData(DatabaseEngines.PortField, "54a2")]
    [InlineData(DatabaseEngines.EngineField, "CockroachDB")]
    [InlineData(IndexedEntry.HostField, "db/other")]
    public void A_field_no_address_can_hold_refuses_it(string field, string value)
    {
        Follow();
        Set(field, value);

        var fill = _vault.FillField(_billing, DatabaseEngines.UrlField)!;

        Assert.Null(fill.Value);
        Assert.Equal($"holds the KeePass placeholder {{S:{field}}}, which keypaste can't write an address from", fill.Refusal);
    }

    /// <summary>An address changed by hand, here or in another app, is not written over by the fields: it leaves as it is until the person chooses.</summary>
    [Fact]
    public void An_address_changed_by_hand_leaves_as_it_is()
    {
        Follow();
        Set(DatabaseEngines.UrlField, "postgresql://other@{S:Host}/x");

        Assert.Null(_vault.AddressFollowsFields(_billing));
        Assert.Equal("postgresql://other@db.acme.internal/x", Copied());
        Assert.Equal(DatabaseLead.Undecided, DatabaseItem.Read(_vault, _billing)!.Lead);
    }

    /// <summary>What is stored for KeePass apps is placeholders, each part in its place, and the other options as text, since keypaste 1.1.0 fills in no field but the plain ones.</summary>
    [Theory]
    [InlineData("PostgreSQL", "h", "1", "u", "p", "d", "require", "a=b", "postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}?sslmode={S:SSL mode}&a=b")]
    [InlineData("PostgreSQL", "::1", "", "u", "", "d", "", "", "postgresql://{USERNAME}@[{S:Host}]/{S:Database}")]
    [InlineData("MySQL", "h", "1", "u", "p", "", "REQUIRED", "", "mysql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/?ssl-mode={S:SSL mode}")]
    [InlineData("SQL Server", "h", "1", "u", "p", "d", "true", "a=b", "sqlserver://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}?database={S:Database}&encrypt={S:SSL mode}&a=b")]
    [InlineData("Redis", "h", "", "", "p", "2", "require", "", "rediss://:{PASSWORD}@{S:Host}/{S:Database}")]
    [InlineData("Redis", "h", "", "", "", "", "off", "", "redis://{S:Host}")]
    [InlineData("MongoDB SRV", "h", "", "u", "p", "d", "", "", "mongodb+srv://{USERNAME}:{PASSWORD}@{S:Host}/{S:Database}")]
    public void The_stored_address_is_placeholders(string engine, string host, string port, string user, string password, string database, string ssl, string options, string expected) =>
        Assert.Equal(expected, new DatabaseConnection(host, port, user, password, database, options) { Engine = DatabaseEngines.Named(engine), SslMode = ssl }.Template());

    /// <summary>
    /// An older item whose fields, DATABASE_URL and pasted string say the same looks like a new one; one where any differs, or whose password a
    /// program could misread, is undecided. Reading it writes nothing, and programs get what they got.
    /// </summary>
    [Fact]
    public void An_older_item_says_whether_its_connections_agree()
    {
        var modified = _vault.ReadTimes(_billing)!.Modified;
        Assert.Equal(DatabaseLead.Fields, DatabaseItem.Read(_vault, _billing)!.Lead);
        Assert.Null(_vault.AddressFollowsFields(_billing));
        Assert.Equal(modified, _vault.ReadTimes(_billing)!.Modified);

        Set(DatabaseEngines.ConnectionStringField, $"postgres://app_rw:{_password}@db.acme.internal:5432/billing?sslmode=verify-full");
        Assert.True(DatabaseItem.Read(_vault, _billing)!.HasSpentPaste);

        Set(DatabaseEngines.ConnectionStringField, $"postgres://app_rw:{_password}@old.acme.internal:5432/billing?sslmode=verify-full");
        var differs = DatabaseItem.Read(_vault, _billing)!;
        Assert.Equal((DatabaseLead.Undecided, 3, false), (differs.Lead, differs.Versions.Count, differs.HasSpentPaste));

        Set(DatabaseEngines.ConnectionStringField, "something keypaste can't read");
        Assert.Equal(DatabaseLead.Fields, DatabaseItem.Read(_vault, _billing)!.Lead);

        Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_billing, new ItemEdit { Password = "a/b" }).Outcome);
        Assert.Equal(DatabaseLead.Undecided, DatabaseItem.Read(_vault, _billing)!.Lead);
        Assert.Equal("postgresql://app_rw:a/b@db.acme.internal:5432/billing?sslmode=verify-full", Copied());
    }

    /// <summary>Changing the password of an older item whose address agrees with its fields leaves a working address whatever the new one holds.</summary>
    [Fact]
    public void A_rotated_password_leaves_an_older_items_address_working()
    {
        Assert.Equal(RotateOutcome.Rotated, EntryRotation.Rotate(_vault, _billing, SecretRecipe.Default));

        var item = DatabaseItem.Read(_vault, _billing)!;
        Assert.Equal(DatabaseLead.Fields, item.Lead);
        Assert.True(_vault.AddressFollowsFields(_billing));
        Assert.Equal(_vault.Find(_billing)!.Password, DatabaseConnection.TryParse(item.Address)!.Password);
        Assert.Single(_vault.ReadHistory(_billing)!);
    }

    /// <summary>An older Redis item whose address lost the encryption its pasted string asked for is undecided too, never changed unasked.</summary>
    [Fact]
    public void An_older_Redis_address_that_lost_its_encryption_is_undecided()
    {
        var name = new EntryName(string.Empty, "cache");
        _vault.CreateEntry(
            new VaultEntry { Title = name.Title, Password = "pw", Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.EngineField, "Redis", Protect: false), new FieldWrite(IndexedEntry.HostField, "cache.acme.internal", Protect: false),
                new FieldWrite(DatabaseEngines.UrlField, "redis://:{PASSWORD}@{S:Host}", Protect: true), new FieldWrite(DatabaseEngines.ConnectionStringField, "rediss://:pw@cache.acme.internal", Protect: true),
            ],
            []);

        var item = DatabaseItem.Read(_vault, name)!;

        Assert.Equal(DatabaseLead.Undecided, item.Lead);
        Assert.False(item.Versions[1].Connection!.SaysTheSameSsl(item.Versions[2].Connection!));
        Assert.Equal("redis://:{PASSWORD}@{S:Host}", _vault.ReadField(name, DatabaseEngines.UrlField));
    }

    private EntryName Make(string title, string address, params FieldWrite[] more)
    {
        var name = new EntryName(string.Empty, title);
        var read = DatabaseConnection.TryParse(address)!;
        List<FieldWrite> fields = [new(DatabaseEngines.EngineField, read.Engine!.Name, Protect: false), new(IndexedEntry.HostField, read.Host, Protect: false), new(DatabaseEngines.UrlField, read.Template()!, Protect: true), .. more];
        fields.AddRange(new[] { (DatabaseEngines.PortField, read.Port), (DatabaseEngines.DatabaseField, read.Database), (DatabaseEngines.SslModeField, read.SslMode) }.Where(field => field.Item2.Length > 0).Select(field => new FieldWrite(field.Item1, field.Item2, Protect: false)));

        if (read.Options.Length > 0)
        {
            fields.Add(new FieldWrite(KindFieldNames.Options, read.Options, Protect: true));
        }

        _vault.CreateEntry(new VaultEntry { Title = title, Username = read.Username, Password = read.Password, Kind = ItemKind.Database }, fields, ["env:shop:dev"], totp: null, addressFollows: true);
        return name;
    }

    /// <summary>Two databases of one stage clash where the addresses they give differ, though the text stored for both is the same.</summary>
    [Fact]
    public void Two_databases_of_a_stage_agree_only_when_their_addresses_do()
    {
        Make("one", "postgresql://one/orders");
        Make("two", "postgresql://two/orders");
        _vault.Save();

        var resolved = EnvResolution.Resolve(_vault, "shop", "dev", new ManualClock());
        Assert.Equal(DatabaseEngines.UrlField, Assert.Single(resolved.Clashes).Key);

        Assert.True(_vault.SetFields(new EntryName(string.Empty, "two"), [new FieldWrite(IndexedEntry.HostField, "one", Protect: false)]));
        _vault.Save();
        Assert.Contains(new EnvVariable(DatabaseEngines.UrlField, "postgresql://one/orders"), EnvResolution.Resolve(_vault, "shop", "dev", new ManualClock()).Variables);
    }

    /// <summary>The address the pane shows and copies is the one a run gets, a field that fills in from another encoded in it alike.</summary>
    [Fact]
    public void The_items_own_address_is_the_one_everything_else_gets()
    {
        var name = Make("reader", "postgresql://r%26d@db/orders?application_name=x");
        Assert.True(_vault.SetFields(name, [new FieldWrite(KindFieldNames.Options, "application_name={USERNAME}", Protect: true)]));
        _vault.Save();

        Assert.Equal("postgresql://r%26d@db/orders?application_name=r%26d", DatabaseItem.Read(_vault, name)!.Address);
        Assert.Contains(new EnvVariable(DatabaseEngines.UrlField, "postgresql://r%26d@db/orders?application_name=r%26d"), EnvResolution.Resolve(_vault, "shop", "dev", new ManualClock()).Variables);
    }

    /// <summary>What can hold a secret is protected whenever keypaste writes it, whatever another app left it as.</summary>
    [Fact]
    public void An_address_is_protected_whenever_it_is_written()
    {
        var name = Make("bare", "postgresql://app:pw@db/orders?application_name=x");
        Assert.True(_vault.SetFields(name, [new FieldWrite(DatabaseEngines.UrlField, _vault.ReadField(name, DatabaseEngines.UrlField)!, Protect: false)]));
        Assert.True(DatabaseItem.Move(_vault, name, "db2", string.Empty));
        Assert.True(_vault.Fields(name)!.Single(field => field.Name == DatabaseEngines.UrlField).IsProtected);

        Assert.True(_vault.SetFields(_billing, [new FieldWrite(DatabaseEngines.UrlField, _template, Protect: false)]));
        Assert.Equal(RotateOutcome.Rotated, EntryRotation.Rotate(_vault, _billing, SecretRecipe.Default));
        Assert.True(_vault.Fields(_billing)!.Single(field => field.Name == DatabaseEngines.UrlField).IsProtected);
    }

    /// <summary>A database imported with fields alone has an address to copy, though no project reads one yet.</summary>
    [Fact]
    public void An_item_with_fields_alone_has_an_address_to_copy()
    {
        var name = Make("imported", "postgresql://db:5433/orders");
        Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(name, new ItemEdit { Fields = [new FieldEdit(DatabaseEngines.UrlField, null)] }).Outcome);

        Assert.Equal("postgresql://db:5433/orders", DatabaseItem.Read(_vault, name)!.Address);
        Assert.Null(_vault.ReadField(name, DatabaseEngines.UrlField));
    }

    /// <summary>Only DATABASE_URL is written from the fields; another field holding the same text fills in as text.</summary>
    [Fact]
    public void Another_field_with_the_same_text_is_not_the_address()
    {
        var name = Make("reports", "postgresql://db", new FieldWrite("REPORT_URL", "postgresql://{S:Host}", Protect: true));
        Assert.True(_vault.SetFields(name, [new FieldWrite(DatabaseEngines.EngineField, "MySQL", Protect: false)]));
        _vault.Save();

        var variables = EnvResolution.Resolve(_vault, "shop", "dev", new ManualClock()).Variables;

        Assert.Contains(new EnvVariable("REPORT_URL", "postgresql://db"), variables);
        Assert.Contains(new EnvVariable(DatabaseEngines.UrlField, "mysql://db"), variables);
    }

    /// <summary>A pasted string added since, or one that goes through an SSH server, says something the fields don't, so it isn't spent.</summary>
    [Fact]
    public void A_paste_that_says_something_else_is_never_spent()
    {
        var name = Make("current", "postgresql://current/orders", new FieldWrite(DatabaseEngines.ConnectionStringField, "postgresql://previous/orders", Protect: true));
        Assert.False(DatabaseItem.Read(_vault, name)!.HasSpentPaste);
        Assert.True(_vault.SetFields(name, [new FieldWrite(DatabaseEngines.ConnectionStringField, "postgresql://current/orders", Protect: true)]));
        Assert.True(DatabaseItem.Read(_vault, name)!.HasSpentPaste);

        var older = new EntryName(string.Empty, "older");
        _vault.CreateEntry(
            new VaultEntry { Title = older.Title, Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false), new FieldWrite(IndexedEntry.HostField, "db", Protect: false), new FieldWrite(DatabaseEngines.DatabaseField, "orders", Protect: false),
                new FieldWrite(DatabaseEngines.UrlField, "postgresql://db/orders", Protect: true), new FieldWrite(DatabaseEngines.ConnectionStringField, "postgresql+ssh://deploy@jump/db/orders", Protect: true),
            ],
            []);
        Assert.Equal(DatabaseLead.Undecided, DatabaseItem.Read(_vault, older)!.Lead);
    }

    /// <summary>
    /// What is stored fills in for keypaste 1.1.0 as its own did: only the user, the password and the plain fields it releases are placeholders,
    /// and every other option is text, since it refuses an address naming any other field.
    /// </summary>
    [Theory]
    [InlineData("postgresql://app:pw@db.internal:5432/orders?sslmode=require")]
    [InlineData("postgresql://db/orders?application_name=shop&options=-c%20search_path%3Dnews")]
    [InlineData("sqlserver://sa:pw@sql.internal:1433?database=orders&encrypt=true&TrustServerCertificate=true")]
    [InlineData("mongodb://a.internal:27017,b.internal/orders?replicaSet=rs0")]
    [InlineData("rediss://:pw@cache.internal:6380/0")]
    public void The_stored_address_fills_in_for_1_1_0(string address)
    {
        var read = DatabaseConnection.TryParse(address)!;
        var released = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["{USERNAME}"] = read.Username,
            ["{PASSWORD}"] = read.Password,
            ["{S:Host}"] = read.Host,
            ["{S:Port}"] = read.Port,
            ["{S:Database}"] = read.Database,
            ["{S:SSL mode}"] = read.SslMode,
        };

        var filled = released.Aggregate(read.Template()!, (text, field) => text.Replace(field.Key, field.Value, StringComparison.Ordinal));

        Assert.DoesNotContain('{', filled);
        Assert.Equal(address, filled);
    }

    /// <summary>A kept address leads and its fields only show what it says; a pasted text nobody can read is all an item with nothing else holds.</summary>
    [Fact]
    public void A_kept_address_leads_and_an_unread_paste_is_all_there_is()
    {
        const string tunnel = "postgresql+ssh://deploy@bastion.internal/app:pw@db.internal/newsletter";
        _vault.CreateEntry(new VaultEntry { Title = "kept", Kind = ItemKind.Database }, [new FieldWrite(DatabaseEngines.UrlField, tunnel, Protect: true)], [], totp: null, addressFollows: false);
        _vault.CreateEntry(new VaultEntry { Title = "paste", Kind = ItemKind.Database }, [new FieldWrite(DatabaseEngines.ConnectionStringField, "who knows", Protect: true)], []);

        var kept = DatabaseItem.Read(_vault, new EntryName(string.Empty, "kept"))!;
        Assert.Equal((DatabaseLead.Address, "db.internal", tunnel), (kept.Lead, kept.Connection.Host, kept.Address));
        Assert.Equal(DatabaseLead.Paste, DatabaseItem.Read(_vault, new EntryName(string.Empty, "paste"))!.Lead);
    }

    /// <summary>The URL leaves filled in from the item's own plain fields, as KeePassXC fills it in, under a run and a copy alike.</summary>
    [Fact]
    public void Its_url_fills_in_from_the_items_own_plain_fields_under_a_run_and_a_copy()
    {
        const string filled = "postgresql://app_rw:" + _password + "@db.acme.internal:5432/billing?sslmode=verify-full";

        Assert.Contains(new EnvVariable(DatabaseEngines.UrlField, filled), EnvResolution.Resolve(_vault, "billing", "prod", new ManualClock()).Variables);
        Assert.Equal(filled, _vault.FillPlaceholders(_billing, _template)!.Value);
    }

    /// <summary>What an item's held placeholders are judged by is what fills them: the URL's plain parts are named as filling in, never refused.</summary>
    [Fact]
    public void The_url_is_judged_by_the_same_rule_that_fills_it()
    {
        var held = _vault.PlaceholdersHeld(_billing)!.Single(pair => pair.Key == DatabaseEngines.UrlField).Value;

        Assert.Null(held.Refused);
        Assert.Equal(["{USERNAME}", "{PASSWORD}", "{S:Host}", "{S:Port}", "{S:Database}", "{S:SSL mode}"], held.Fills);
    }

    /// <summary>A terminal's edit planting the URL is previewed by the same rule: the plain parts fill in; a protected Host refuses it.</summary>
    [Fact]
    public void A_terminal_edit_planting_the_url_is_judged_by_the_same_rule_that_fills_it()
    {
        var scene = new EditScene(DateTimeOffset.UnixEpoch);
        var planted = Editing.TerminalEdits.Check(_vault, new SetFields(_billing, [new FieldWrite("OTHER_URL", "x://{S:Host}:{S:Port}")]), scene).Preview!;

        Assert.Contains("The new value of OTHER_URL fills in {S:Host} and {S:Port} from this item when it leaves.", planted.Changes);

        Assert.True(_vault.SetFields(_billing, [new FieldWrite(IndexedEntry.HostField, "db.acme.internal", Protect: true)]));
        var refused = Editing.TerminalEdits.Check(_vault, new SetFields(_billing, [new FieldWrite("OTHER_URL", "x://{S:Host}")]), scene).Preview!;

        Assert.Contains("The new value of OTHER_URL holds {S:Host}, which names a field keypaste never releases, so it is refused wherever it would leave.", refused.Changes);
    }

    /// <summary>
    /// A run's output is scrubbed of each secret piece filled in, the user and the password, and of the whole URL; never of a plain
    /// part such as the port or the SSL mode, which would mangle any output that holds 5432 or require.
    /// </summary>
    [Fact]
    public void Only_the_secret_pieces_filled_in_are_scrubbed()
    {
        var resolved = EnvResolution.Resolve(_vault, "billing", "prod", new ManualClock());

        Assert.Equal(["app_rw", _password], resolved.Fills.Select(fill => fill.Value).Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>A plain field whose own placeholders fill a secret in is scrubbed, since what it fills in holds the secret.</summary>
    [Fact]
    public void A_plain_part_holding_a_filled_in_secret_is_scrubbed()
    {
        Assert.True(_vault.SetFields(_billing, [new FieldWrite(DatabaseEngines.DatabaseField, "db-{PASSWORD}", Protect: false)]));
        _vault.Save();

        var resolved = EnvResolution.Resolve(_vault, "billing", "prod", new ManualClock());

        Assert.Equal(EnvOutcome.Resolved, resolved.Outcome);
        Assert.Contains("db-" + _password, resolved.Fills.Select(fill => fill.Value));
    }

    /// <summary>The plain fields fill a placeholder in and nothing more: they are no variable of their own.</summary>
    [Fact]
    public void Its_plain_fields_are_no_variables_of_their_own()
    {
        var keys = EnvResolution.Resolve(_vault, "billing", "prod", new ManualClock()).Variables.Select(variable => variable.Key);

        Assert.Equal([DatabaseEngines.UrlField], keys);
    }

    /// <summary>A known name protected is secret again, and any other plain field never fills in: the value is refused whole, naming the placeholder.</summary>
    [Theory]
    [InlineData(IndexedEntry.HostField, true, "{S:Host}")]
    [InlineData("Region", false, "{S:Region}")]
    public void A_protected_known_field_or_any_other_plain_field_refuses_the_url(string field, bool protect, string shown)
    {
        Assert.True(_vault.SetFields(_billing, [new FieldWrite(field, "SENTINEL-DB-FIELD", Protect: protect)]));
        var value = $"postgresql://{{USERNAME}}@{{S:{field}}}/x";

        var fill = _vault.FillPlaceholders(_billing, value)!;

        Assert.Null(fill.Value);
        Assert.Equal($"holds the KeePass placeholder {shown}, which names a field keypaste never releases", fill.Refusal);
    }

    /// <summary>
    /// A field that is itself a project's variable, by the name its item is titled with, is hidden and protected by keypaste; the address
    /// built from it still fills it in everywhere, and a run's output is scrubbed of it.
    /// </summary>
    [Fact]
    public void A_projects_hidden_value_still_fills_the_address_built_in_its_own_item()
    {
        var name = new EntryName(string.Empty, DatabaseEngines.DatabaseField);
        Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_billing, new ItemEdit { Title = name.Title }).Outcome);
        _vault.Save();
        Assert.True(_vault.Fields(name)!.Single(field => field.Name == DatabaseEngines.DatabaseField).IsProtected);
        const string filled = "postgresql://app_rw:" + _password + "@db.acme.internal:5432/billing?sslmode=verify-full";

        var resolved = EnvResolution.Resolve(_vault, "billing", "prod", new ManualClock());
        Assert.Contains(new EnvVariable(DatabaseEngines.UrlField, filled), resolved.Variables);
        Assert.Contains("billing", resolved.Fills.Select(fill => fill.Value));
        Assert.Equal(filled, _vault.FillPlaceholders(name, _template)!.Value);
        Assert.Null(_vault.PlaceholdersHeld(name)!.Single(pair => pair.Key == DatabaseEngines.UrlField).Value.Refused);
    }

    [Fact]
    public void Its_items_group_by_engine_host_and_port_one_user_each()
    {
        Add("billing-db · app_ro", "app_ro", "PostgreSQL", "DB.ACME.internal", "5432", protectHost: false, access: "read only\nfor reports");
        Add("billing-db · other port", "app", "PostgreSQL", "db.acme.internal", "6432", protectHost: false, access: string.Empty);
        Add("billing-db · mysql", "app", "MySQL", "db.acme.internal", "5432", protectHost: false, access: string.Empty);
        Add("billing-db · hidden", "app", "PostgreSQL", "db.acme.internal", "5432", protectHost: true, access: string.Empty);
        _vault.CreateEntry(new VaultEntry { GroupPath = string.Empty, Title = "a login", Kind = ItemKind.Login }, [new FieldWrite(IndexedEntry.HostField, "db.acme.internal", Protect: false)], []);

        var server = DatabaseServers.Of(_vault, _billing)!;

        Assert.Equal(("PostgreSQL", "db.acme.internal", "5432", "db.acme.internal:5432"), (server.Engine, server.Host, server.Port, server.Address));
        Assert.Equal(["app_rw", "app_ro"], server.Users.Select(user => user.Username));
        Assert.Equal([string.Empty, "read only"], server.Users.Select(user => user.Access));
        Assert.Equal([["billing:prod"], []], server.Users.Select(user => user.Stages));
        Assert.Null(DatabaseServers.Of(_vault, new EntryName(string.Empty, "billing-db · hidden")));
        Assert.Null(DatabaseServers.Of(_vault, new EntryName(string.Empty, "a login")));
    }

    [Fact]
    public void An_item_edit_sets_and_clears_keepass_expiry_as_one_revision()
    {
        var at = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_billing, new ItemEdit { Expires = new ItemExpiry(at) }).Outcome);
        Assert.Equal(at, _vault.ReadTimes(_billing)!.Expires);
        Assert.Equal(ItemEditOutcome.Unchanged, _vault.EditItem(_billing, new ItemEdit { Expires = new ItemExpiry(at) }).Outcome);
        Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_billing, new ItemEdit { Expires = new ItemExpiry(null) }).Outcome);
        Assert.Null(_vault.ReadTimes(_billing)!.Expires);
        Assert.Equal(2, _vault.ReadHistory(_billing)!.Count);
    }

    private void Add(string title, string user, string engine, string host, string port, bool protectHost, string access) =>
        _vault.CreateEntry(
            new VaultEntry { GroupPath = string.Empty, Title = title, Username = user, Password = "pw", Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.EngineField, engine, Protect: false),
                new FieldWrite(IndexedEntry.HostField, host, Protect: protectHost),
                new FieldWrite(DatabaseEngines.PortField, port, Protect: false),
                new FieldWrite("Access", access, Protect: false),
            ],
            []);
}
