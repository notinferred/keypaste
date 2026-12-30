using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A Database item's DATABASE_URL is placeholders that fill in from its own fields wherever it leaves keypaste: its unprotected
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

    [Theory]
    [InlineData("PostgreSQL", true, true, true, true, true, "postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}?sslmode={S:SSL mode}")]
    [InlineData("PostgreSQL", true, false, false, true, false, "postgresql://{USERNAME}@{S:Host}/{S:Database}")]
    [InlineData("MySQL", true, true, true, false, true, "mysql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/?ssl-mode={S:SSL mode}")]
    [InlineData("SQL Server", true, true, true, true, true, "sqlserver://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}?database={S:Database}&encrypt={S:SSL mode}")]
    [InlineData("Redis", false, true, true, true, true, "rediss://:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}")]
    [InlineData("MongoDB SRV", true, true, false, true, false, "mongodb+srv://{USERNAME}:{PASSWORD}@{S:Host}/{S:Database}")]
    public void The_url_names_each_part_the_item_holds_in_its_engines_shape(string engine, bool user, bool password, bool port, bool database, bool ssl, string expected) =>
        Assert.Equal(expected, DatabaseEngines.UrlTemplate(DatabaseEngines.Named(engine)!, new DatabaseUrlParts(user, password, port, database, ssl)));

    /// <summary>Redis's URL says TLS by its scheme, so its SSL mode decides which it has; a mode that isn't plainly off keeps TLS.</summary>
    [Theory]
    [InlineData("disable", "redis://{S:Host}")]
    [InlineData(" Off ", "redis://{S:Host}")]
    [InlineData("require", "rediss://{S:Host}")]
    [InlineData("verify-full", "rediss://{S:Host}")]
    public void A_Redis_url_is_encrypted_unless_its_SSL_mode_turns_that_off(string mode, string expected) =>
        Assert.Equal(expected, DatabaseEngines.UrlTemplate(DatabaseEngines.Named("Redis")!, new DatabaseUrlParts(false, false, false, false, true) { TurnsTlsOff = DatabaseEngines.TurnsTlsOff(mode) }));

    /// <summary>A pasted string's other options stay in the URL as written, after the SSL mode, joined as a URL's query joins them.</summary>
    [Theory]
    [InlineData("MongoDB", "authSource=admin&replicaSet=rs0", "mongodb://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}?tls={S:SSL mode}&authSource=admin&replicaSet=rs0")]
    [InlineData("SQL Server", "TrustServerCertificate=True;Application Name=billing", "sqlserver://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}?database={S:Database}&encrypt={S:SSL mode}&TrustServerCertificate=True&Application Name=billing")]
    [InlineData("MySQL", "", "mysql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}?ssl-mode={S:SSL mode}")]
    public void The_url_keeps_the_other_options(string engine, string options, string expected) =>
        Assert.Equal(expected, DatabaseEngines.UrlTemplate(DatabaseEngines.Named(engine)!, new DatabaseUrlParts(true, true, true, true, true) { Options = options }));

    /// <summary>
    /// A placeholder fills in unencoded, as KeePassXC fills it, and keypaste does not fill in KeePass's {T-CONV:…} that would encode it,
    /// so a user or password holding a character a URL reserves breaks the URL: the item says so, never which value or character.
    /// </summary>
    [Theory]
    [InlineData("app_rw", "a1B2c3", false)]
    [InlineData("app_rw", "p@ss", true)]
    [InlineData("app_rw", "a:b", true)]
    [InlineData("app_rw", "a/b", true)]
    [InlineData("app_rw", "50%", true)]
    [InlineData("app rw", "a1", true)]
    [InlineData("app_rw", "a-b.c_d~e!$&'()*+,;=", false)]
    public void A_user_or_password_a_url_takes_encoded_breaks_the_url(string username, string password, bool breaks)
    {
        Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_billing, new ItemEdit { Username = username, Password = password }).Outcome);

        Assert.Equal(breaks, DatabaseEngines.UrlBreaks(_vault, _billing));
    }

    [Fact]
    public void A_url_without_the_user_or_password_or_no_url_breaks_nothing()
    {
        Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(_billing, new ItemEdit { Password = "p@ss" }).Outcome);
        Assert.True(_vault.SetFields(_billing, [new FieldWrite(DatabaseEngines.UrlField, "postgresql://{USERNAME}@{S:Host}", Protect: true)]));

        Assert.False(DatabaseEngines.UrlBreaks(_vault, _billing));
    }

    [Theory]
    [InlineData("sslmode=require&connect_timeout=10", "require", "connect_timeout=10")]
    [InlineData("ssl-mode=REQUIRED", "REQUIRED", "")]
    [InlineData("charset=utf8mb4", "", "charset=utf8mb4")]
    public void The_ssl_mode_comes_out_of_the_other_options(string options, string mode, string others) =>
        Assert.Equal((mode, others), DatabaseEngines.TakeSslMode(options));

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
