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

    /// <summary>The name, as a menu shows it.</summary>
    /// <returns><see cref="Name"/>.</returns>
    public override string ToString() => Name;
}

/// <summary>
/// The engines a Database item can name, and the <c>DATABASE_URL</c> it starts with: a value of KeePass placeholders that
/// fills in from the item's own fields wherever it leaves keypaste, so it never goes stale and holds no secret itself.
/// </summary>
/// <remarks>
/// A placeholder fills in as written, unencoded, as KeePassXC fills it, and keypaste does not fill in KeePass's <c>{T-CONV:…}</c>
/// that would encode it, so a user or password holding <c>@</c>, <c>/</c> or <c>:</c> breaks the URL: a Database item's
/// generated password uses letters and digits alone, and <see cref="UrlBreaks"/> tells the item one that would.
/// </remarks>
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

    /// <summary>The custom field a pasted connection string is kept in, whole.</summary>
    public const string ConnectionStringField = "Connection string";

    /// <summary>Every engine, the commonest first, as the Engine menu lists them.</summary>
    public static IReadOnlyList<DatabaseEngine> All { get; } =
    [
        new("PostgreSQL", "postgresql", "5432", "sslmode"),
        new("MySQL", "mysql", "3306", "ssl-mode"),
        new("MariaDB", "mariadb", "3306", "ssl-mode"),
        new("SQL Server", "sqlserver", "1433", "encrypt", DatabaseInQuery: true),
        new("MongoDB", "mongodb", "27017", "tls"),
        new("MongoDB SRV", "mongodb+srv", string.Empty, "tls"),
        new("Redis", "redis", "6379", null) { TlsScheme = "rediss" },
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

    private static readonly string[] _sslOptions = ["sslmode", "ssl-mode"];

    private static readonly string[] _tlsOff = ["disable", "disabled", "off", "false", "no", "none", "0"];

    /// <summary>The SSL mode a connection string sets by its scheme alone, as <c>rediss</c> does.</summary>
    public const string TlsRequired = "require";

    /// <summary>Whether an SSL mode turns TLS off, such as <c>disable</c>.</summary>
    /// <param name="mode">What the SSL mode field holds.</param>
    /// <returns><see langword="true"/> only for a word that says off, so one keypaste doesn't know keeps the connection encrypted.</returns>
    public static bool TurnsTlsOff(string mode) => _tlsOff.Contains(mode?.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads the SSL mode a connection string sets, by its scheme or among its options.</summary>
    /// <param name="connection">The connection string's parts.</param>
    /// <returns>The SSL mode, or empty, and the other options as written.</returns>
    public static (string SslMode, string Others) TakeSslMode(DatabaseConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var (mode, others) = TakeSslMode(connection.Options);
        return (ForScheme(connection.Scheme)?.TlsScheme is { } secure && secure == connection.Scheme ? TlsRequired : mode, others);
    }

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
    /// <param name="scheme">The scheme in lower case, as <see cref="DatabaseConnection.Scheme"/> gives it.</param>
    /// <returns>The engine, or null when the scheme names none.</returns>
    public static DatabaseEngine? ForScheme(string scheme) =>
        _schemes.TryGetValue(scheme, out var name) ? Named(name) : null;

    /// <summary>Takes a URL's SSL mode out of its other options, as <c>sslmode=require</c> or <c>ssl-mode=REQUIRED</c> sets it.</summary>
    /// <param name="options">A URL's query, as <see cref="DatabaseConnection.Options"/> gives it.</param>
    /// <returns>The SSL mode, or empty, and the other options as written.</returns>
    public static (string SslMode, string Others) TakeSslMode(string options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var mode = string.Empty;
        List<string> others = [];

        foreach (var pair in options.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);

            if (equals > 0 && _sslOptions.Contains(pair[..equals], StringComparer.OrdinalIgnoreCase))
            {
                mode = Uri.UnescapeDataString(pair[(equals + 1)..]);
            }
            else
            {
                others.Add(pair);
            }
        }

        return (mode, string.Join('&', others));
    }

    /// <summary>
    /// The <c>DATABASE_URL</c> a Database item starts with: KeePass placeholders for each part the item has, so the URL fills in
    /// from <c>{USERNAME}</c>, <c>{PASSWORD}</c> and its Host, Port, Database and SSL mode fields when it leaves keypaste.
    /// </summary>
    /// <param name="engine">The item's engine, which gives the URL its scheme and shape.</param>
    /// <param name="parts">Which of the item's parts hold a value; a part without one is left out of the URL.</param>
    /// <returns>The value, such as <c>postgresql://{USERNAME}:{PASSWORD}@{S:Host}:{S:Port}/{S:Database}</c>.</returns>
    public static string UrlTemplate(DatabaseEngine engine, DatabaseUrlParts parts)
    {
        ArgumentNullException.ThrowIfNull(engine);

        var user = parts.HasUsername ? parts.HasPassword ? "{USERNAME}:{PASSWORD}@" : "{USERNAME}@" : parts.HasPassword ? ":{PASSWORD}@" : string.Empty;
        var port = parts.HasPort ? $":{{S:{PortField}}}" : string.Empty;
        List<string> options = [];

        if (parts.HasDatabase && engine.DatabaseInQuery)
        {
            options.Add($"database={{S:{DatabaseField}}}");
        }

        if (parts.HasSslMode && engine.SslOption is { } ssl)
        {
            options.Add($"{ssl}={{S:{SslModeField}}}");
        }

        // A URL's query joins its options with &, a key-value string with ;.
        options.AddRange(parts.Options.Split(['&', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        var path = parts.HasDatabase && !engine.DatabaseInQuery ? $"/{{S:{DatabaseField}}}" : string.Empty;
        var query = options.Count > 0 ? (path.Length > 0 || engine.DatabaseInQuery ? "?" : "/?") + string.Join('&', options) : string.Empty;

        var scheme = parts.HasSslMode && !parts.TurnsTlsOff && engine.TlsScheme is { } secure ? secure : engine.Scheme;

        return $"{scheme}://{user}{{S:{IndexedEntry.HostField}}}{port}{path}{query}";
    }

    /// <summary>
    /// Whether the item's DATABASE_URL names its user or password while that value holds a character a URL takes only
    /// percent-encoded, so the URL that leaves keypaste breaks. Read here, so no value leaves Core; nothing says which.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <returns><see langword="true"/> when the filled-in URL would break.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public static bool UrlBreaks(Vault vault, EntryName name)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(name);

        if (vault.ReadField(name, UrlField) is not { } url || vault.Find(name) is not { } entry)
        {
            return false;
        }

        return (Names(url, "{USERNAME}") && !TakenAsWritten(entry.Username)) || (Names(url, "{PASSWORD}") && !TakenAsWritten(entry.Password));
    }

    /// <summary>
    /// Whether an item's DATABASE_URL asks for no TLS though the connection string it was made from does, as 1.1.1 and earlier wrote a pasted
    /// <c>rediss://</c>. An SSL mode that turns TLS off is the person's choice, so it isn't one. No value leaves Core.
    /// </summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <returns><see langword="true"/> when <see cref="RestoreTls"/> would change it.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public static bool LostTls(Vault vault, EntryName name)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(name);

        return Named(vault.ReadField(name, EngineField)) is { TlsScheme: { } secure } engine
            && HasScheme(vault.ReadField(name, UrlField), engine.Scheme)
            && HasScheme(vault.ReadField(name, ConnectionStringField), secure)
            && !TurnsTlsOff(vault.ReadField(name, SslModeField) ?? string.Empty);
    }

    /// <summary>Has such an item's DATABASE_URL ask for TLS, and changes nothing else in it. Call <see cref="Vault.Save"/> to persist it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <returns><see langword="false"/> when <see cref="LostTls"/> no longer holds, so nothing changed.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public static bool RestoreTls(Vault vault, EntryName name)
    {
        if (!LostTls(vault, name) || Named(vault.ReadField(name, EngineField)) is not { TlsScheme: { } secure } engine)
        {
            return false;
        }

        var url = vault.ReadField(name, UrlField)!.TrimStart();
        return vault.EditItem(name, new ItemEdit { Fields = [new FieldEdit(UrlField, UrlField, secure + url[engine.Scheme.Length..])] }).Outcome == ItemEditOutcome.Edited;
    }

    /// <summary>Whether another user of an item's server is to connect with TLS: its DATABASE_URL asks for it by its scheme, or <see cref="LostTls"/> it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <returns><see langword="true"/> for a connection that is or was to be encrypted.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public static bool WantsTls(Vault vault, EntryName name) =>
        LostTls(vault, name) || (Named(vault.ReadField(name, EngineField)) is { TlsScheme: { } secure } && HasScheme(vault.ReadField(name, UrlField), secure));

    private static bool HasScheme(string? url, string scheme) => url?.TrimStart().StartsWith($"{scheme}://", StringComparison.OrdinalIgnoreCase) == true;

    private static bool Names(string url, string placeholder) => url.Contains(placeholder, StringComparison.OrdinalIgnoreCase);

    // RFC 3986's unreserved characters and sub-delims, which a URL's user and password take as written; ':' is left out, since a user's ends at one.
    private static bool TakenAsWritten(string value) =>
        value.All(character => char.IsAsciiLetterOrDigit(character) || "-._~!$&'()*+,;=".Contains(character, StringComparison.Ordinal));
}

/// <summary>Which parts of a Database item hold a value, for <see cref="DatabaseEngines.UrlTemplate"/>.</summary>
/// <param name="HasUsername">Whether it has a user.</param>
/// <param name="HasPassword">Whether it has a password.</param>
/// <param name="HasPort">Whether it names a port.</param>
/// <param name="HasDatabase">Whether it names a database.</param>
/// <param name="HasSslMode">Whether it names an SSL mode.</param>
public readonly record struct DatabaseUrlParts(bool HasUsername, bool HasPassword, bool HasPort, bool HasDatabase, bool HasSslMode)
{
    /// <summary>Whether its SSL mode turns TLS off (<see cref="DatabaseEngines.TurnsTlsOff"/>), for an engine whose scheme says so.</summary>
    public bool TurnsTlsOff { get; init; }

    /// <summary>The other options a pasted string set, such as <c>authSource=admin&amp;replicaSet=rs0</c>, kept in the URL as written.</summary>
    public string Options { get; init; } = string.Empty;
}
