namespace Keypaste.Core;

/// <summary>A database engine a Database item can name, with how its connection URL is written.</summary>
/// <param name="Name">The name the item's <c>Engine</c> field holds, such as <c>PostgreSQL</c>.</param>
/// <param name="Scheme">The scheme its URL starts with.</param>
/// <param name="DefaultPort">The port it listens on unless told otherwise, or empty where it has none, as for an SRV record.</param>
/// <param name="SslOption">The URL option its SSL mode is set by, or null where its URL takes none.</param>
/// <param name="DatabaseInQuery">Whether its URL names the database as an option rather than as the path.</param>
public sealed record DatabaseEngine(string Name, string Scheme, string DefaultPort, string? SslOption, bool DatabaseInQuery = false)
{
    /// <summary>The scheme that asks for TLS, for an engine whose URL says it there and not in an option; null for the rest.</summary>
    public string? TlsScheme { get; init; }

    /// <summary>Whether its host is a cluster's name, which DNS turns into servers and ports.</summary>
    public bool IsCluster => Scheme == "mongodb+srv";

    /// <summary>The SSL choices its list offers, weakest first; the first is what an item with none set has.</summary>
    public required IReadOnlyList<DatabaseSslChoice> SslChoices { get; init; }

    /// <summary>The option that turns off checking the server, for an engine that says that apart from its SSL mode; null for the rest.</summary>
    public string? TrustOption { get; init; }

    /// <summary>The options of the server's certificate, the person's own and its key, where its programs take each as a file; null for one they don't.</summary>
    public (string? Server, string? Own, string? Key) Certificates { get; init; }

    /// <summary>The options with a row of their own, which hold no secret: a certificate's place, the sign-in database and the replica set among them.</summary>
    public IReadOnlyList<string> RowOptions =>
        [.. new[] { Certificates.Server, Certificates.Own, Certificates.Key, TrustOption }.OfType<string>(), .. Scheme.StartsWith("mongodb", StringComparison.Ordinal) ? new[] { DatabaseEngines.AuthSource, DatabaseEngines.ReplicaSet } : []];

    /// <summary>The database's own spelling of an SSL mode, matched whatever its case, dashes and underscores.</summary>
    /// <param name="mode">What a field or an address holds.</param>
    /// <returns>The word, or null for one its list doesn't have.</returns>
    public string? WordFor(string mode)
    {
        static string Bare(string word) => word.Trim().Replace("-", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal);
        return SslChoices.Select(choice => choice.Word).FirstOrDefault(word => string.Equals(Bare(word), Bare(mode), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The SSL choice a connection has.</summary>
    /// <param name="mode">Its SSL mode.</param>
    /// <param name="options">Its other options.</param>
    /// <returns>The choice, or null when it says something the list doesn't have, so it is shown as it is.</returns>
    public DatabaseSslChoice? SslOf(string mode, string options)
    {
        var held = DatabaseConnection.OptionsOf(options);
        var trust = held.Where(option => string.Equals(option.Name, TrustOption, StringComparison.OrdinalIgnoreCase)).Select(option => option.Value).ToList();

        if (held.Any(option => _sslOptions.Contains(option.Name, StringComparer.OrdinalIgnoreCase)) || trust.Count > 1)
        {
            return null;
        }

        if (TlsScheme is not null)
        {
            return SslChoices[mode.Length > 0 && !DatabaseEngines.TurnsTlsOff(mode) ? 1 : 0];
        }

        var trusts = trust.Count == 1 && string.Equals(trust[0], "true", StringComparison.OrdinalIgnoreCase);
        return WordFor(mode) is { } word ? SslChoices.FirstOrDefault(choice => choice.Word == word && (choice.Trust ?? false) == trusts) : null;
    }

    /// <summary>The choice that comes closest to another engine's: the same, or for one that always encrypts, the least that also does and checks the server as much.</summary>
    /// <param name="before">What the other engine's choice does.</param>
    /// <returns>The choice, never one that may not encrypt in place of one that always does.</returns>
    public DatabaseSslChoice Closest(DatabaseSsl before)
    {
        // What each always-encrypted choice makes sure of, least first.
        DatabaseSsl[] sure = [DatabaseSsl.AlwaysUnchecked, DatabaseSsl.Always, DatabaseSsl.CheckedCertificate, DatabaseSsl.CheckedName, DatabaseSsl.FromFirstMessage];
        var always = SslChoices.Where(choice => sure.Contains(choice.Does)).OrderBy(choice => Array.IndexOf(sure, choice.Does)).ToList();

        return SslChoices.FirstOrDefault(choice => choice.Does == before)
            ?? (sure.Contains(before) || (before == DatabaseSsl.WhenOffered && TlsScheme is not null) ? always.Find(choice => Array.IndexOf(sure, choice.Does) >= Array.IndexOf(sure, before)) ?? always[^1] : SslChoices[0]);
    }

    /// <summary>A connection's SSL mode and other options once a choice is made.</summary>
    /// <param name="choice">The choice.</param>
    /// <param name="options">The other options before it.</param>
    /// <returns>Both, with no other SSL setting left among the options.</returns>
    public (string Mode, string Options) WithSsl(DatabaseSslChoice choice, string options)
    {
        ArgumentNullException.ThrowIfNull(choice);

        var kept = WithoutSsl(options);
        return (choice.Word, choice.Trust is { } trust && (trust || DatabaseInQuery)
            ? $"{kept}{(kept.Length > 0 ? "&" : string.Empty)}{TrustOption}={(trust ? "true" : "false")}"
            : kept);
    }

    /// <summary>Whether other options set SSL too, beside an SSL mode: which of the two counts is each driver's rule.</summary>
    /// <param name="options">The options.</param>
    /// <returns><see langword="true"/> for any engine's name for it, the one that turns off checking the server aside, which goes with the mode.</returns>
    public bool HasOtherSsl(string options) =>
        DatabaseConnection.OptionsOf(options) is var held && (held.Any(option => _sslOptions.Contains(option.Name, StringComparer.OrdinalIgnoreCase)) || held.Count(option => string.Equals(option.Name, TrustOption, StringComparison.OrdinalIgnoreCase)) > 1);

    /// <summary>The settings among other options that belong to SSL's list, by name.</summary>
    /// <param name="options">The options.</param>
    /// <returns>The names, each once.</returns>
    public IReadOnlyList<string> OtherSsl(string options) =>
        [.. DatabaseConnection.OptionsOf(DatabaseConnection.QueryOf(options)).Select(option => option.Name).Where(name => _sslOptions.Contains(name, StringComparer.OrdinalIgnoreCase) || string.Equals(name, TrustOption, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal)];

    /// <summary>Other options with every setting that belongs to SSL's list taken out.</summary>
    /// <param name="options">The options.</param>
    /// <returns>The rest, as written.</returns>
    public string WithoutSsl(string options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return string.Join('&', options.Split('&', StringSplitOptions.RemoveEmptyEntries).Where(pair =>
            Uri.UnescapeDataString(pair.Split('=', 2)[0]) is var name && !_sslOptions.Contains(name, StringComparer.OrdinalIgnoreCase) && !string.Equals(name, TrustOption, StringComparison.OrdinalIgnoreCase)));
    }

    // Every engine's names for turning TLS on or off or checking the server less, for one met among another's options.
    private static readonly string[] _sslOptions = ["ssl", "sslmode", "ssl-mode", "useSSL", "requireSSL", "encrypt", "tls", "tlsInsecure", "tlsAllowInvalidHostnames"];

    /// <summary>The name, as a menu shows it.</summary>
    /// <returns><see cref="Name"/>.</returns>
    public override string ToString() => Name;
}

/// <summary>What an SSL choice does, by which one engine's choice becomes another's.</summary>
public enum DatabaseSsl
{
    /// <summary>Not set, so the program decides.</summary>
    Unset = 0,

    /// <summary>Never encrypted.</summary>
    Off = 1,

    /// <summary>Encrypted only as far as the server asks for it.</summary>
    WhenAsked = 2,

    /// <summary>Encrypted when the server can.</summary>
    WhenOffered = 3,

    /// <summary>Always encrypted; whether the server is checked depends on the program.</summary>
    Always = 4,

    /// <summary>Always encrypted, with the server never checked.</summary>
    AlwaysUnchecked = 5,

    /// <summary>Always encrypted, with the server's certificate checked.</summary>
    CheckedCertificate = 6,

    /// <summary>Always encrypted, with the server's certificate and its name checked.</summary>
    CheckedName = 7,

    /// <summary>Encrypted from the first message, which only newer SQL Servers take, with the certificate and name checked.</summary>
    FromFirstMessage = 8,
}

/// <summary>One line of an engine's SSL list.</summary>
/// <param name="Does">What it does.</param>
/// <param name="Word">The database's own word, which the SSL mode field holds.</param>
/// <param name="Trust">What the engine's <see cref="DatabaseEngine.TrustOption"/> says with it, or null where the choice doesn't set it.</param>
public sealed record DatabaseSslChoice(DatabaseSsl Does, string Word, bool? Trust = null);

/// <summary>
/// The engines a Database item can name, with each one's address, usual port and SSL words as its drivers document them.
/// </summary>
public static class DatabaseEngines
{
    /// <summary>The custom field a Database item names its engine in.</summary>
    public const string EngineField = "Engine";

    /// <summary>The custom field a database's or a server's port is kept in.</summary>
    public const string PortField = "Port";

    /// <summary>The custom field a database's name is kept in.</summary>
    public const string DatabaseField = "Database";

    /// <summary>The custom field a database's SSL mode is kept in.</summary>
    public const string SslModeField = "SSL mode";

    /// <summary>The variable a Database item's connection URL is kept in, as projects read it.</summary>
    public const string UrlField = "DATABASE_URL";

    /// <summary>The fields a Database item's address is written from, as a request names them; its username is no field a request writes. DATABASE_URL is one, since a first one is the address.</summary>
    internal static IReadOnlySet<string> ConnectionFields { get; } =
        new HashSet<string>(StringComparer.Ordinal) { EngineField, IndexedEntry.HostField, PortField, DatabaseField, SslModeField, KindFieldNames.Options, UrlField, Requests.SaveRequestRules.Password };

    /// <summary>MongoDB's option for the database that holds its users.</summary>
    public const string AuthSource = "authSource";

    /// <summary>MongoDB's option for the name of its replica set.</summary>
    public const string ReplicaSet = "replicaSet";

    /// <summary>The custom field a pasted connection string is kept in, whole.</summary>
    public const string ConnectionStringField = "Connection string";

    private static readonly DatabaseSslChoice _unset = new(DatabaseSsl.Unset, string.Empty);

    private static readonly IReadOnlyList<DatabaseSslChoice> _mongo =
        [_unset, new(DatabaseSsl.Off, "false"), new(DatabaseSsl.AlwaysUnchecked, "true", Trust: true), new(DatabaseSsl.CheckedName, "true", Trust: false)];

    /// <summary>Every engine, the commonest first, as the Engine menu lists them.</summary>
    public static IReadOnlyList<DatabaseEngine> All { get; } =
    [
        new("PostgreSQL", "postgresql", "5432", "sslmode")
        {
            Certificates = ("sslrootcert", "sslcert", "sslkey"),
            SslChoices =
            [
                _unset, new(DatabaseSsl.Off, "disable"), new(DatabaseSsl.WhenAsked, "allow"), new(DatabaseSsl.WhenOffered, "prefer"),
                new(DatabaseSsl.Always, "require"), new(DatabaseSsl.CheckedCertificate, "verify-ca"), new(DatabaseSsl.CheckedName, "verify-full"),
            ],
        },
        new("MySQL", "mysql", "3306", "ssl-mode")
        {
            Certificates = ("ssl-ca", "ssl-cert", "ssl-key"),
            SslChoices =
            [
                _unset, new(DatabaseSsl.Off, "DISABLED"), new(DatabaseSsl.WhenOffered, "PREFERRED"),
                new(DatabaseSsl.Always, "REQUIRED"), new(DatabaseSsl.CheckedCertificate, "VERIFY_CA"), new(DatabaseSsl.CheckedName, "VERIFY_IDENTITY"),
            ],
        },
        new("MariaDB", "mariadb", "3306", "sslMode")
        {
            Certificates = ("serverSslCert", null, null),
            SslChoices =
            [
                _unset, new(DatabaseSsl.Off, "disable"), new(DatabaseSsl.AlwaysUnchecked, "trust"),
                new(DatabaseSsl.CheckedCertificate, "verify-ca"), new(DatabaseSsl.CheckedName, "verify-full"),
            ],
        },
        new("SQL Server", "sqlserver", "1433", "encrypt", DatabaseInQuery: true)
        {
            TrustOption = "TrustServerCertificate",
            Certificates = ("certificate", null, null),
            SslChoices =
            [
                _unset, new(DatabaseSsl.WhenAsked, "false"), new(DatabaseSsl.AlwaysUnchecked, "true", Trust: true),
                new(DatabaseSsl.CheckedName, "true", Trust: false), new(DatabaseSsl.FromFirstMessage, "strict"),
            ],
        },
        new("MongoDB", "mongodb", "27017", "tls") { TrustOption = "tlsAllowInvalidCertificates", Certificates = ("tlsCAFile", "tlsCertificateKeyFile", null), SslChoices = _mongo },
        new("MongoDB SRV", "mongodb+srv", string.Empty, "tls") { TrustOption = "tlsAllowInvalidCertificates", Certificates = ("tlsCAFile", "tlsCertificateKeyFile", null), SslChoices = _mongo },
        new("Redis", "redis", "6379", null) { TlsScheme = "rediss", SslChoices = [new(DatabaseSsl.Off, string.Empty), new(DatabaseSsl.Always, TlsRequired)] },
    ];

    private static readonly Dictionary<string, string> _schemes = new(StringComparer.Ordinal)
    {
        ["postgres"] = "PostgreSQL",
        ["postgresql"] = "PostgreSQL",
        ["mysql"] = "MySQL",
        ["mariadb"] = "MariaDB",
        ["sqlserver"] = "SQL Server",
        ["mssql"] = "SQL Server",
        ["mongodb"] = "MongoDB",
        ["mongodb+srv"] = "MongoDB SRV",
        ["redis"] = "Redis",
        ["rediss"] = "Redis",
    };

    private static readonly string[] _tlsOff = ["disable", "disabled", "off", "false", "no", "none", "0"];

    /// <summary>The SSL mode a connection string sets by its scheme alone, as <c>rediss</c> does.</summary>
    public const string TlsRequired = "require";

    /// <summary>Whether an SSL mode turns TLS off, such as <c>disable</c>.</summary>
    /// <param name="mode">What the SSL mode field holds.</param>
    /// <returns><see langword="true"/> only for a word that says off, so one keypaste doesn't know keeps the connection encrypted.</returns>
    public static bool TurnsTlsOff(string mode) => _tlsOff.Contains(mode?.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The engine an <c>Engine</c> field names, matched in any case.</summary>
    /// <param name="name">What the field holds.</param>
    /// <returns>The engine, or null for one keypaste does not know.</returns>
    public static DatabaseEngine? Named(string? name) =>
        All.FirstOrDefault(engine => string.Equals(engine.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The engine another manager's export names, by the engine's name or its scheme, in any case, such as 1Password's <c>postgresql</c>.</summary>
    /// <param name="value">What the export holds.</param>
    /// <returns>The engine, or null for one keypaste does not know.</returns>
    public static DatabaseEngine? Exported(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return Named(value) ?? _schemes.Where(pair => string.Equals(pair.Key, value.Trim(), StringComparison.OrdinalIgnoreCase)).Select(pair => Named(pair.Value)).FirstOrDefault();
    }

    /// <summary>The engine a connection string's scheme names.</summary>
    /// <param name="scheme">The scheme in lower case.</param>
    /// <returns>The engine, or null when the scheme names none.</returns>
    public static DatabaseEngine? ForScheme(string scheme) =>
        _schemes.TryGetValue(scheme, out var name) ? Named(name) : null;
}
