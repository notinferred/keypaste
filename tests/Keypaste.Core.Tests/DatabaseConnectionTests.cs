using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A pasted connection string fills a Database item's host, port, user, password, database and options, from each URL form
/// the common drivers write and from ADO.NET's key-value form, decoding what a URL escapes; what it cannot read it refuses whole.
/// </summary>
[Trait("Level", "Unit")]
public sealed class DatabaseConnectionTests
{
    // The parts a test names; the scheme has its own test.
    private static DatabaseConnection? ReadParts(string text) => DatabaseConnection.TryParse(text) is { } parsed ? parsed with { Scheme = string.Empty } : null;

    [Theory]
    [InlineData("postgres://app:s3cret@db.example.com:5432/billing?sslmode=require", "db.example.com", "5432", "app", "s3cret", "billing", "sslmode=require")]
    [InlineData("postgresql://app:s3cret@db.example.com/billing", "db.example.com", "", "app", "s3cret", "billing", "")]
    [InlineData("mysql://root:pw@127.0.0.1:3306/shop", "127.0.0.1", "3306", "root", "pw", "shop", "")]
    [InlineData("mariadb://root:pw@maria.internal:3307/shop?charset=utf8mb4", "maria.internal", "3307", "root", "pw", "shop", "charset=utf8mb4")]
    [InlineData("mongodb://admin:pw@mongo.example.com:27017/app?authSource=admin", "mongo.example.com", "27017", "admin", "pw", "app", "authSource=admin")]
    [InlineData("mongodb+srv://admin:pw@cluster0.ab1cd.mongodb.net/app?retryWrites=true&w=majority", "cluster0.ab1cd.mongodb.net", "", "admin", "pw", "app", "retryWrites=true&w=majority")]
    [InlineData("redis://default:pw@cache.example.com:6379/2", "cache.example.com", "6379", "default", "pw", "2", "")]
    [InlineData("rediss://:pw@cache.example.com:6380", "cache.example.com", "6380", "", "pw", "", "")]
    [InlineData("sqlserver://sa:pw@sql.example.com:1433?database=orders&encrypt=true", "sql.example.com", "1433", "sa", "pw", "orders", "encrypt=true")]
    [InlineData("mssql://sa:pw@sql.example.com/SQLEXPRESS?database=orders", @"sql.example.com\SQLEXPRESS", "", "sa", "pw", "orders", "")]
    [InlineData("jdbc:postgresql://db.example.com:5432/billing?user=app", "db.example.com", "5432", "", "", "billing", "user=app")]
    public void A_url_fills_each_part(string text, string host, string port, string username, string password, string database, string options) =>
        Assert.Equal(new DatabaseConnection(host, port, username, password, database, options), ReadParts(text));

    [Theory]
    [InlineData("Server=tcp:sql.example.com,1433;Database=orders;User Id=sa;Password=pw;Encrypt=True;", "sql.example.com", "1433", "sa", "pw", "orders", "Encrypt=True")]
    [InlineData("Data Source=sql.example.com;Initial Catalog=orders;User ID=sa;Pwd=pw;TrustServerCertificate=True", "sql.example.com", "", "sa", "pw", "orders", "TrustServerCertificate=True")]
    [InlineData("Host=db.example.com;Port=5432;Username=app;Password=pw;Database=billing;SSL Mode=Require", "db.example.com", "5432", "app", "pw", "billing", "SSL Mode=Require")]
    [InlineData("server=localhost;uid=root;pwd=pw;database=shop", "localhost", "", "root", "pw", "shop", "")]
    [InlineData(@"Server=sql01\SQLEXPRESS;Database=orders;User Id=sa;Password=pw", @"sql01\SQLEXPRESS", "", "sa", "pw", "orders", "")]
    [InlineData("jdbc:sqlserver://sql.example.com:1433;databaseName=orders;user=sa;password=pw;encrypt=true", "sql.example.com", "1433", "sa", "pw", "orders", "encrypt=true")]
    public void A_key_value_string_fills_each_part(string text, string host, string port, string username, string password, string database, string options) =>
        Assert.Equal(new DatabaseConnection(host, port, username, password, database, options), ReadParts(text));

    /// <summary>An address read wrongly, such as at an @ in its password, leaves some of the password in another part, so its text names none.</summary>
    [Theory]
    [InlineData("jdbc:sqlserver://db;user=u;password=@MARKER")]
    [InlineData("postgres://app:MARKER@db.example.com/billing")]
    public void Its_text_names_no_part(string text) => Assert.Equal("DatabaseConnection", DatabaseConnection.TryParse(text)!.ToString());

    [Theory]
    [InlineData("postgres://app:pw@db.example.com/billing", "postgres", "PostgreSQL")]
    [InlineData("jdbc:mysql://root:pw@127.0.0.1:3306/shop", "mysql", "MySQL")]
    [InlineData("mongodb+srv://admin:pw@cluster0.ab1cd.mongodb.net/app", "mongodb+srv", "MongoDB SRV")]
    [InlineData("rediss://:pw@cache.example.com:6380", "rediss", "Redis")]
    [InlineData("Server=tcp:sql.example.com,1433;Database=orders;User Id=sa;Password=pw", "sqlserver", "SQL Server")]
    [InlineData("Data Source=sql01;Initial Catalog=orders;User ID=sa;Pwd=pw", "sqlserver", "SQL Server")]
    [InlineData("Host=db.example.com;Username=app;Password=pw;Database=billing", "", null)]
    public void The_scheme_names_the_engine(string text, string scheme, string? engine)
    {
        var connection = DatabaseConnection.TryParse(text)!;

        Assert.Equal(scheme, connection.Scheme);
        Assert.Equal(engine, DatabaseEngines.ForScheme(connection.Scheme)?.Name);
    }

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
    [InlineData("postgres:///billing")]
    [InlineData("User Id=sa;Password=pw;Database=orders")]
    [InlineData("just some words")]
    [InlineData("Server=sql.example.com;stray words")]
    public void What_is_not_a_connection_string_reads_as_none(string? text) => Assert.Null(DatabaseConnection.TryParse(text));
}
