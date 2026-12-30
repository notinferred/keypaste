using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An address is read into a Database item's fields and written from them by one piece of code: what it reads and writes back says the
/// same, and what it can't write back it says, so the address is kept as pasted; what it can't read it refuses whole.
/// </summary>
[Trait("Level", "Unit")]
public sealed class DatabaseConnectionTests
{
    // The parts a test names; the engine, the SSL mode and what can't be written have their own tests.
    private static DatabaseConnection? ReadParts(string text) => DatabaseConnection.TryParse(text) is { } parsed ? parsed with { Engine = null, SslMode = string.Empty, Gap = default, IsLoose = false } : null;

    [Theory]
    [InlineData("postgres://app:s3cret@db.example.com:5432/billing?sslmode=require", "db.example.com", "5432", "app", "s3cret", "billing", "")]
    [InlineData("postgresql://app:s3cret@db.example.com/billing", "db.example.com", "", "app", "s3cret", "billing", "")]
    [InlineData("mysql://root:pw@127.0.0.1:3306/shop", "127.0.0.1", "3306", "root", "pw", "shop", "")]
    [InlineData("mariadb://root:pw@maria.internal:3307/shop?charset=utf8mb4", "maria.internal", "3307", "root", "pw", "shop", "charset=utf8mb4")]
    [InlineData("mongodb://admin:pw@mongo.example.com:27017/app?authSource=admin", "mongo.example.com", "27017", "admin", "pw", "app", "authSource=admin")]
    [InlineData("mongodb+srv://admin:pw@cluster0.ab1cd.mongodb.net/app?retryWrites=true&w=majority", "cluster0.ab1cd.mongodb.net", "", "admin", "pw", "app", "retryWrites=true&w=majority")]
    [InlineData("redis://default:pw@cache.example.com:6379/2", "cache.example.com", "6379", "default", "pw", "2", "")]
    [InlineData("rediss://:pw@cache.example.com:6380", "cache.example.com", "6380", "", "pw", "", "")]
    [InlineData("sqlserver://sa:pw@sql.example.com:1433?database=orders&encrypt=true", "sql.example.com", "1433", "sa", "pw", "orders", "")]
    [InlineData("mssql://sa:pw@sql.example.com/SQLEXPRESS?database=orders", @"sql.example.com\SQLEXPRESS", "", "sa", "pw", "orders", "")]
    [InlineData("jdbc:postgresql://db.example.com:5432/billing?user=app", "db.example.com", "5432", "", "", "billing", "user=app")]
    public void A_url_fills_each_part(string text, string host, string port, string username, string password, string database, string options) =>
        Assert.Equal(new DatabaseConnection(host, port, username, password, database, options), ReadParts(text));

    [Theory]
    [InlineData("Server=tcp:sql.example.com,1433;Database=orders;User Id=sa;Password=pw;Encrypt=True;", "sql.example.com", "1433", "sa", "pw", "orders", "")]
    [InlineData("Data Source=sql.example.com;Initial Catalog=orders;User ID=sa;Pwd=pw;TrustServerCertificate=True", "sql.example.com", "", "sa", "pw", "orders", "TrustServerCertificate=True")]
    [InlineData("Host=db.example.com;Port=5432;Username=app;Password=pw;Database=billing;SSL Mode=Require", "db.example.com", "5432", "app", "pw", "billing", "")]
    [InlineData("server=localhost;uid=root;pwd=pw;database=shop", "localhost", "", "root", "pw", "shop", "")]
    [InlineData(@"Server=sql01\SQLEXPRESS;Database=orders;User Id=sa;Password=pw", @"sql01\SQLEXPRESS", "", "sa", "pw", "orders", "")]
    [InlineData("jdbc:sqlserver://sql.example.com:1433;databaseName=orders;user=sa;password=pw;encrypt=true", "sql.example.com", "1433", "sa", "pw", "orders", "")]
    public void A_key_value_string_fills_each_part(string text, string host, string port, string username, string password, string database, string options) =>
        Assert.Equal(new DatabaseConnection(host, port, username, password, database, options), ReadParts(text));

    /// <summary>An address read wrongly, such as at an @ in its password, leaves some of the password in another part, so its text names none.</summary>
    [Theory]
    [InlineData("jdbc:sqlserver://db;user=u;password=@MARKER")]
    [InlineData("postgres://app:MARKER@db.example.com/billing")]
    public void Its_text_names_no_part(string text) => Assert.Equal("DatabaseConnection", DatabaseConnection.TryParse(text)!.ToString());

    [Theory]
    [InlineData("postgres://app:pw@db.example.com/billing?sslmode=require", "PostgreSQL", "require")]
    [InlineData("jdbc:mysql://root:pw@127.0.0.1:3306/shop?ssl-mode=required", "MySQL", "REQUIRED")]
    [InlineData("mongodb+srv://admin:pw@cluster0.ab1cd.mongodb.net/app", "MongoDB SRV", "")]
    [InlineData("rediss://:pw@cache.example.com:6380", "Redis", "require")]
    [InlineData("redis://:pw@cache.example.com:6380", "Redis", "")]
    [InlineData("Server=tcp:sql.example.com,1433;Database=orders;User Id=sa;Password=pw;Encrypt=True", "SQL Server", "true")]
    [InlineData("Data Source=sql01;Initial Catalog=orders;User ID=sa;Pwd=pw", "SQL Server", "")]
    [InlineData("Host=db.example.com;Username=app;Password=pw;Database=billing;SSL Mode=Require", null, "Require")]
    public void It_says_its_engine_and_ssl_mode(string text, string? engine, string mode)
    {
        var connection = DatabaseConnection.TryParse(text)!;

        Assert.Equal((engine, mode), (connection.Engine?.Name, connection.SslMode));
    }

    /// <summary>Each address says the same once written from the fields it filled: escapes, IPv6, ports, SSL and every other option in its order.</summary>
    [Theory]
    [InlineData("postgresql://app:p%40ss%3Aw%2Frd%3F%25@db.example.com:5432/my%20db?sslmode=verify-full&sslrootcert=/etc/ssl/ca.pem&options=-c%20search_path%3Dnews")]
    [InlineData("postgresql://app@[2001:db8::7]:6432/billing?sslmode=require")]
    [InlineData("postgresql://app@[fe80::1%25eth0]/billing")]
    [InlineData("postgresql://%2Fvar%2Frun%2Fpostgresql/billing")]
    [InlineData("postgresql://a.internal:5432,b.internal:5433/billing?target_session_attrs=any")]
    [InlineData("mysql://root:pw@127.0.0.1:3306/shop?ssl-mode=VERIFY_IDENTITY&ssl-ca=/etc/ca.pem&charset=utf8mb4")]
    [InlineData("mysql://root@127.0.0.1/?ssl-mode=DISABLED")]
    [InlineData("mariadb://root:pw@maria.internal:3307/shop?sslMode=verify-full")]
    [InlineData("sqlserver://sa:my%7Bpass@sql.example.com:1433?database=orders&encrypt=true&TrustServerCertificate=true")]
    [InlineData("sqlserver://sa:pw@sql.example.com/SQLEXPRESS?database=orders&connection+timeout=30")]
    [InlineData("mongodb://admin:pw@a.example.com:27017,b.example.com:27018/app?tls=true&authSource=admin&replicaSet=rs0")]
    [InlineData("mongodb+srv://admin:pw@cluster0.ab1cd.mongodb.net/app?retryWrites=true&w=majority")]
    [InlineData("mongodb://a.internal/?readPreferenceTags=dc:ny&readPreferenceTags=dc:la")]
    [InlineData("redis://default:pw@cache.example.com:6379/2")]
    [InlineData("rediss://:p%23w@[::1]:6380")]
    public void An_address_written_from_its_own_fields_is_the_same_address(string text)
    {
        var read = DatabaseConnection.TryParse(text)!;

        Assert.Equal(DatabaseAddressGap.None, read.Gap);
        Assert.Equal(text, read.Write());
    }

    /// <summary>An older spelling or an unencoded password is written as every driver reads it.</summary>
    [Theory]
    [InlineData("postgres://app:p@ss@db.example.com/billing", "postgresql://app:p%40ss@db.example.com/billing")]
    [InlineData("Server=tcp:sql.example.com,1433;Database=orders;User Id=sa;Password='a;b/c';Encrypt=True;Application Name=my app", "sqlserver://sa:a%3Bb%2Fc@sql.example.com:1433?database=orders&encrypt=true&Application%20Name=my%20app")]
    [InlineData("mongodb://h/app?tls=TRUE", "mongodb://h/app?tls=true")]
    public void An_address_is_written_as_every_driver_reads_it(string text, string written)
    {
        var read = DatabaseConnection.TryParse(text)!;

        Assert.Equal(DatabaseAddressGap.None, read.Gap);
        Assert.Equal(written, read.Write());
    }

    /// <summary>What writing it back might change is said, so it is kept as pasted.</summary>
    [Theory]
    [InlineData("postgresql+ssh://deploy:hop@bastion.internal/app:pw@db.internal/newsletter", DatabaseAddressGap.Tunnel, "deploy@bastion.internal")]
    [InlineData("jdbc:postgresql://db.example.com:5432/billing?user=app", DatabaseAddressGap.Form, "")]
    [InlineData("mssql://sa:pw@sql.example.com/orders", DatabaseAddressGap.Form, "")]
    [InlineData("sqlserver://sql.example.com:1433;database=orders;user=sa;password=pw", DatabaseAddressGap.Form, "")]
    [InlineData("postgresql://db.example.com/my@db", DatabaseAddressGap.Form, "")]
    [InlineData("postgresql://app:pw@db.example.com/billing#main", DatabaseAddressGap.Form, "")]
    [InlineData("postgresql://db/orders?ssl=true&sslmode=verify-full", DatabaseAddressGap.Form, "")]
    [InlineData("mongodb://db/orders?tls=true&tlsInsecure=true", DatabaseAddressGap.Form, "")]
    [InlineData("postgresql://db/orders?host=other.internal", DatabaseAddressGap.Form, "")]
    [InlineData("postgresql://db//orders", DatabaseAddressGap.Form, "")]
    [InlineData("postgresql://app:p%FFw@db/orders", DatabaseAddressGap.Form, "")]
    [InlineData("sqlserver://sa:pw@db?database=my+orders", DatabaseAddressGap.Form, "")]
    [InlineData("postgresql://app:@db.example.com/billing", DatabaseAddressGap.Form, "")]
    [InlineData("postgresql:///dbname?host=/var/lib/postgresql", DatabaseAddressGap.Form, "")]
    [InlineData("postgres:///billing", DatabaseAddressGap.Form, "")]
    [InlineData("postgresql://ann@db/%7BUSERNAME%7D", DatabaseAddressGap.Form, "")]
    [InlineData("mongodb+srv://admin:pw@cluster0.example.net:27017/app", DatabaseAddressGap.Form, "")]
    public void An_address_the_fields_cant_write_says_so(string text, DatabaseAddressGap gap, string tunnel)
    {
        var read = DatabaseConnection.TryParse(text)!;

        Assert.Equal((gap, tunnel), (read.Gap, read.Tunnel));
    }

    /// <summary>An address whose parts can't be told apart gives none of them, since one could hold some of its password.</summary>
    [Theory]
    [InlineData("postgresql://app:5ecr?t@db.internal/app")]
    [InlineData("postgresql://app:5ecret")]
    [InlineData("postgresql://app:pw@db.example.com:54a2/billing")]
    [InlineData("postgresql+ssh://deploy:5ecret/app:pw@db.internal/app")]
    [InlineData("postgresql+ssh://deploy:5e/cret@bastion/app:pw@db.internal/app")]
    [InlineData("sqlserver://db:1433;user=sa;password=5e@cret")]
    [InlineData("postgresql+ssh://deploy:5e@cret/x@bastion/app:pw@db.internal/app")]
    [InlineData("postgresql+ssh://deploy:5e@cret/x/y:pw@db.internal/app")]
    [InlineData("mongodb://app:5ecret,b.internal/app")]
    [InlineData("postgresql://[5ecret]:5432/app")]
    [InlineData("postgresql://a.internal,[5ecret]/app")]
    [InlineData("postgresql://a%2C5ecret/app")]
    public void An_address_that_cant_be_read_gives_no_part_of_it(string text)
    {
        var read = DatabaseConnection.TryParse(text)!;

        Assert.Equal("Unread", read.Gap.ToString());
        Assert.All([read.Host, read.Port, read.Username, read.Password, read.Database, read.SslMode, read.Options, read.Tunnel], part => Assert.Equal(string.Empty, part));
        Assert.Equal("...", DatabaseItem.ShownAddress(text, "..."));
    }

    /// <summary>A value of a name=value; string that runs into the next name is not a setting of its own.</summary>
    [Fact]
    public void A_pair_with_a_separator_in_its_name_is_read_as_none() => Assert.Null(DatabaseConnection.TryParse("Server=db;Password=ab;5ecret;Database=x"));

    /// <summary>SQL Server's own string can't hold a setting whose name ends it, so none is written.</summary>
    [Theory]
    [InlineData("a%3BServer=evil")]
    [InlineData("a%3DServer=evil")]
    public void An_option_name_that_ends_a_pair_is_never_written_as_one(string options) =>
        Assert.Null((new DatabaseConnection("db", string.Empty, string.Empty, string.Empty, string.Empty, options) { Engine = DatabaseEngines.Named("SQL Server") }).WritePairs());

    /// <summary>Only a real IPv6 address goes in brackets in a list of hosts, its zone encoded.</summary>
    [Fact]
    public void A_list_of_hosts_brackets_only_an_ipv6_address()
    {
        DatabaseConnection Listed(string host) => new(host, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty) { Engine = DatabaseEngines.All[0] };

        Assert.Equal("postgresql://[fe80::1%25eth0]:5432,b.internal", Listed("[fe80::1%eth0]:5432,b.internal").Write());
        Assert.Equal(DatabaseProblem.Host, Listed("b.internal,[x@evil.example/]").Problem);
        Assert.Equal(DatabaseProblem.Host, Listed("b.internal,[evil]").Problem);
    }

    private const string _anything = "aZ09-._~!$&'()*+,;=:@/?#[]%{}\"\\ |^`<>é😀";

    /// <summary>
    /// Whatever a connection holds, the address written from it reads back as the same connection, options in order; and what is written once
    /// is written the same again.
    /// </summary>
    [Fact]
    public void Any_connection_survives_being_written_and_read()
    {
        var random = new Random(20261229);
        string Text(string from, int least, int most)
        {
            var runes = from.EnumerateRunes().ToList();
            return string.Concat(Enumerable.Range(0, random.Next(least, most + 1)).Select(_ => runes[random.Next(runes.Count)]));
        }

        for (var at = 0; at < 6000; at++)
        {
            var engine = DatabaseEngines.All[random.Next(DatabaseEngines.All.Count)];
            var isList = !engine.IsCluster && !engine.DatabaseInQuery && random.Next(5) == 0;
            string[] hosts = ["db.internal", "10.0.0.7", "::1", "2001:db8::7", "fe80::1%eth0", "db_1"];
            var host = isList ? "a.internal:27018,b.internal,[::1]:9" : engine.IsCluster ? "cluster0.example.net" : hosts[random.Next(hosts.Length)] + (engine.DatabaseInQuery && random.Next(3) == 0 ? "\\" + Text("aZ09_$", 1, 6) : string.Empty);
            var choice = engine.SslChoices[random.Next(engine.SslChoices.Count)];
            var others = Enumerable.Range(0, random.Next(4)).Select(index => ($"o{random.Next(3)}", Text(_anything, 0, 6))).ToList();
            var (mode, options) = engine.WithSsl(choice, DatabaseConnection.QueryOf(others));
            var password = Text(_anything, 0, 9);
            var connection = new DatabaseConnection(host, isList || engine.IsCluster || random.Next(2) == 0 ? string.Empty : random.Next(1, 65536).ToString(System.Globalization.CultureInfo.InvariantCulture), Text(_anything, 0, 6), password, Text(_anything, 0, 6), options) { Engine = engine, SslMode = mode };

            var written = connection.Write();
            Assert.NotNull(written);
            Assert.DoesNotMatch("%(?![0-9A-F]{2})", written);
            var read = DatabaseConnection.TryParse(written)!;

            Assert.True(read.Gap == DatabaseAddressGap.None, written);
            Assert.True(connection.SaysTheSame(read), written);
            Assert.Equal(DatabaseConnection.OptionsOf(connection.Options), DatabaseConnection.OptionsOf(read.Options));
            Assert.Equal(written, read.Write());
        }
    }

    /// <summary>
    /// Whatever is pasted, its password is in no part shown in the clear, and an address keypaste says it can write is read as what it was made
    /// of. The password's letters are in nothing else.
    /// </summary>
    [Fact]
    public void A_password_pasted_unencoded_is_never_read_as_another_part()
    {
        var random = new Random(20261230);
        string[] marks = ["?", "@", ":", "/", "#", "%", "+", ";", ",", "&", "=", "[", "]", "\\", " ", "", ""];
        string[] schemes = ["postgresql", "mysql", "mariadb", "sqlserver", "mongodb", "mongodb+srv", "redis", "rediss", "postgresql+ssh"];

        for (var at = 0; at < 6000; at++)
        {
            var scheme = schemes[random.Next(schemes.Length)];
            var password = string.Concat(Enumerable.Range(0, random.Next(1, 4)).Select(_ => "QXZ"[random.Next(3)] + marks[random.Next(marks.Length)])) + "QX";
            var user = random.Next(4) == 0 ? string.Empty : "app";
            var port = random.Next(2) == 0 || scheme.EndsWith("srv", StringComparison.Ordinal) ? string.Empty : ":5432";
            var tail = new[] { "", "/orders", "/?a=b", "/orders?a=b@c", "/orders?sslmode=require" }[random.Next(5)];

            // With the server left out, an @ of the password's own makes a whole address nobody could tell from a right one.
            var isWhole = password.Contains('@', StringComparison.Ordinal) || random.Next(6) != 0;
            var text = $"{scheme}://{(scheme.EndsWith("ssh", StringComparison.Ordinal) ? "deploy@bastion/" : string.Empty)}{user}:{password}{(isWhole ? "@db.internal" : string.Empty)}{port}{tail}";

            if (DatabaseConnection.TryParse(text) is not { } read)
            {
                continue;
            }

            Assert.All([read.Host, read.Port, read.Username, read.Database, read.SslMode, read.Tunnel, DatabaseItem.ShownAddress(text, "...")], part => Assert.True(part.IndexOfAny(['Q', 'X', 'Z']) < 0, text));

            if (read.Gap == DatabaseAddressGap.None)
            {
                // SQL Server takes the path for its instance.
                Assert.True((read.Host.Split('\\')[0], read.Username, read.Password) == ("db.internal", user, Uri.UnescapeDataString(password)), text);
            }
        }
    }

    /// <summary>Without its password, a connection keeps each setting that has a row of its own, and leaves out the others, since one can hold a secret.</summary>
    [Theory]
    [InlineData("mongodb://app:pw@a,b/orders?replicaSet=rs0&authSource=admin", "mongodb://app@a,b/orders?replicaSet=rs0&authSource=admin")]
    [InlineData("postgresql://app:pw@db/orders?sslrootcert=/ca.pem&sslpassword=x", "postgresql://app@db/orders?sslrootcert=/ca.pem")]
    public void Without_its_password_it_keeps_every_setting_with_a_row(string address, string expected) => Assert.Equal(expected, DatabaseConnection.TryParse(address)!.WriteWithoutSecrets());

    /// <summary>An option given twice keeps both, in their order, since which one counts is the driver's rule.</summary>
    [Fact]
    public void An_option_given_twice_keeps_both()
    {
        var read = DatabaseConnection.TryParse("postgresql://db/x?sslmode=require&sslmode=disable")!;

        Assert.Equal((string.Empty, "sslmode=require&sslmode=disable", DatabaseAddressGap.None), (read.SslMode, read.Options, read.Gap));
        Assert.Null(read.Engine!.SslOf(read.SslMode, read.Options));
        Assert.False(read.SaysTheSame(read with { Options = "sslmode=disable&sslmode=require" }));
    }

    /// <summary>Every line of each engine's SSL list is written, read back and shown as the same line.</summary>
    [Fact]
    public void Each_ssl_choice_comes_back_as_itself()
    {
        foreach (var engine in DatabaseEngines.All)
        {
            foreach (var choice in engine.SslChoices)
            {
                var (mode, options) = engine.WithSsl(choice, "a=b&ssl=true");
                var read = DatabaseConnection.TryParse((new DatabaseConnection("h", string.Empty, string.Empty, string.Empty, string.Empty, options) { Engine = engine, SslMode = mode }).Write())!;

                Assert.Equal(choice.Does, engine.SslOf(read.SslMode, read.Options)?.Does);
                Assert.StartsWith("a=b", read.Options, StringComparison.Ordinal);
                Assert.DoesNotContain("ssl=true", read.Options, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("PostgreSQL", "db.internal:5433/newsletter", "", DatabaseProblem.Host)]
    [InlineData("PostgreSQL", "postgres://db", "", DatabaseProblem.Host)]
    [InlineData("PostgreSQL", "db internal", "", DatabaseProblem.Host)]
    [InlineData("PostgreSQL", "", "", DatabaseProblem.NoHost)]
    [InlineData("PostgreSQL", "db", "54a2", DatabaseProblem.Port)]
    [InlineData("PostgreSQL", "db", "65536", DatabaseProblem.Port)]
    [InlineData("PostgreSQL", "db", "65535", DatabaseProblem.None)]
    [InlineData("SQL Server", @"db\SQLEXPRESS", "", DatabaseProblem.None)]
    [InlineData("MongoDB", "a:27018, b", "", DatabaseProblem.None)]
    [InlineData("MongoDB", "a,b", "27017", DatabaseProblem.PortElsewhere)]
    [InlineData("MongoDB SRV", "a", "27017", DatabaseProblem.PortElsewhere)]
    [InlineData("CockroachDB", "a", "", DatabaseProblem.Engine)]
    public void A_field_an_address_cant_hold_is_named_and_nothing_is_written(string engine, string host, string port, DatabaseProblem problem)
    {
        var connection = new DatabaseConnection(host, port, string.Empty, string.Empty, string.Empty, string.Empty) { Engine = DatabaseEngines.Named(engine) };

        Assert.Equal(problem, connection.Problem);
        Assert.Equal(problem == DatabaseProblem.None, connection.Write() is not null);
    }

    [Theory]
    [InlineData(@"sql01\SQLEXPRESS", "", "Server=sql01\\SQLEXPRESS;Database=orders;User Id=sa;Password=\"a;b\"\"c\";Encrypt=true;TrustServerCertificate=true;Application Name=my app;")]
    [InlineData("sql01", "1434", "Server=sql01,1434;Database=orders;User Id=sa;Password=\"a;b\"\"c\";Encrypt=true;TrustServerCertificate=true;Application Name=my app;")]
    public void Sql_server_is_also_written_as_dotnet_reads_it(string host, string port, string expected)
    {
        var connection = new DatabaseConnection(host, port, "sa", "a;b\"c", "orders", "TrustServerCertificate=true&Application%20Name=my%20app") { Engine = DatabaseEngines.Named("SQL Server"), SslMode = "true" };

        Assert.Equal(expected.Replace(@"\\", @"\", StringComparison.Ordinal), connection.WritePairs());
        Assert.True(connection.SaysTheSame(DatabaseConnection.TryParse(connection.WritePairs())!));
        Assert.Null((connection with { Engine = DatabaseEngines.All[0] }).WritePairs());
    }

    /// <summary>Options typed by hand, or kept by an earlier keypaste from a name=value; string, are written as a query holds them.</summary>
    [Theory]
    [InlineData("application_name=my app&x=100%", "application_name=my%20app&x=100%25")]
    [InlineData("TrustServerCertificate=True;Application Name=\"a;b\"", "TrustServerCertificate=True&Application%20Name=a%3Bb")]
    [InlineData("sslpassword={PASSWORD}", "sslpassword={PASSWORD}")]
    [InlineData("application_name=a@b", "application_name=a%40b")]
    public void Options_are_kept_as_a_query_holds_them(string typed, string kept) => Assert.Equal(kept, DatabaseConnection.QueryOf(typed));

    [Fact]
    public void A_url_decodes_what_it_escapes() =>
        Assert.Equal(
            new DatabaseConnection("db.example.com", "5432", "app@corp", "p@ss:w/rd?", "my db", "application_name=a%20b"),
            ReadParts("postgres://app%40corp:p%40ss%3Aw%2Frd%3F@db.example.com:5432/my%20db?application_name=a%20b"));

    [Fact]
    public void A_password_may_hold_an_unescaped_at_colon_or_slash() =>
        Assert.Equal(
            new DatabaseConnection("db.example.com", "5432", "app", "p@ss:w/rd", "billing", ""),
            ReadParts("postgres://app:p@ss:w/rd@db.example.com:5432/billing"));

    [Theory]
    [InlineData("postgres://app:pw@[::1]:5432/billing", "::1", "5432")]
    [InlineData("postgres://app:pw@[2001:db8::7]/billing", "2001:db8::7", "")]
    public void An_ipv6_host_loses_its_brackets_and_keeps_its_port(string text, string host, string port)
    {
        var connection = DatabaseConnection.TryParse(text);

        Assert.Equal(host, connection?.Host);
        Assert.Equal(port, connection?.Port);
    }

    [Fact]
    public void A_key_value_ipv6_host_keeps_its_port_apart()
    {
        Assert.Equal(("2001:db8::7", "1433"), Parts("Server=tcp:[2001:db8::7],1433;User Id=sa;Password=pw"));
        Assert.Equal(("2001:db8::7", ""), Parts("Server=2001:db8::7;User Id=sa;Password=pw"));

        static (string?, string?) Parts(string text) => (DatabaseConnection.TryParse(text)?.Host, DatabaseConnection.TryParse(text)?.Port);
    }

    [Fact]
    public void Several_hosts_stay_as_listed() =>
        Assert.Equal(
            new DatabaseConnection("a.example.com:27017,b.example.com:27018", "", "admin", "pw", "app", "replicaSet=rs0"),
            ReadParts("mongodb://admin:pw@a.example.com:27017,b.example.com:27018/app?replicaSet=rs0"));

    [Fact]
    public void A_quoted_value_keeps_its_semicolons_and_doubled_quotes() =>
        Assert.Equal(
            new DatabaseConnection("sql.example.com", "", "sa", "a;b\"c", "orders", ""),
            ReadParts("Server=sql.example.com;User Id=sa;Password=\"a;b\"\"c\";Database=orders"));

    [Fact]
    public void Its_scheme_and_keys_ignore_case_and_surrounding_space() =>
        Assert.Equal(
            new DatabaseConnection("db.example.com", "5432", "app", "pw", "billing", ""),
            ReadParts("  POSTGRES://app:pw@db.example.com:5432/billing  "));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("db.example.com:5432")]
    [InlineData("https://app:pw@example.com/")]
    [InlineData("User Id=sa;Password=pw;Database=orders")]
    [InlineData("just some words")]
    [InlineData("postgresql://{USERNAME}:{PASSWORD}@{S:Host}/orders")]
    [InlineData("Server=sql.example.com;stray words")]
    [InlineData("Host=db;Port=5ecret;Username=app")]
    public void What_is_not_a_connection_string_reads_as_none(string? text) => Assert.Null(DatabaseConnection.TryParse(text));
}
