namespace Keypaste.Core;

/// <summary>One connection to a database: what a Database item's fields hold, read from an address or written as one.</summary>
/// <remarks>It holds a password, so nothing here writes a part, or the address, to a log or a message.</remarks>
/// <param name="Host">The server's host, without brackets for an IPv6 address; several hosts as the address lists them, comma-separated; <c>server\instance</c> for a named SQL Server.</param>
/// <param name="Port">The port, when the address names one apart from its hosts.</param>
/// <param name="Username">The user it signs in as.</param>
/// <param name="Password">The user's password.</param>
/// <param name="Database">The database, or Redis's database number.</param>
/// <param name="Options">Every other setting, as an address's query holds them: <c>name=value</c>, percent-encoded and joined with <c>&amp;</c>, in order.</param>
public sealed record DatabaseConnection(string Host, string Port, string Username, string Password, string Database, string Options)
{
    /// <summary>The engine it is for, or null where the address doesn't say.</summary>
    public DatabaseEngine? Engine { get; init; }

    /// <summary>Its SSL mode in its database's own word, such as <c>verify-full</c>; empty where it sets none.</summary>
    public string SslMode { get; init; } = string.Empty;

    /// <summary>What the fields can't write of the address it was read from.</summary>
    public DatabaseAddressGap Gap { get; init; }

    /// <summary>The SSH server the address goes through, as <c>user@host</c> and never its password; empty for none.</summary>
    public string Tunnel { get; init; } = string.Empty;

    /// <summary>Whether the address holds a character in its user or password that a URL takes only percent-encoded, so some programs misread it.</summary>
    public bool IsLoose { get; init; }

    /// <summary>What it is, without any part: an address read wrongly can leave some of its password in another part.</summary>
    /// <returns>Never a value.</returns>
    public override string ToString() => nameof(DatabaseConnection);

    private static readonly string[] _sqlServerOnlyKeys = ["initial catalog", "data source", "trusted_connection", "integrated security", "trustservercertificate", "encrypt"];

    private static readonly string[] _hostKeys = ["server", "data source", "datasource", "host", "address", "addr", "network address"];
    private static readonly string[] _portKeys = ["port"];
    private static readonly string[] _userKeys = ["user id", "userid", "user", "uid", "username", "user name"];
    private static readonly string[] _passwordKeys = ["password", "pwd"];
    private static readonly string[] _databaseKeys = ["database", "initial catalog", "databasename", "dbname"];
    private static readonly string[] _signIns = ["password", "pwd", "passfile", "token", "secret", "credential", "keystore"];
    private static readonly string[] _sslKeys = ["encrypt", "ssl mode", "sslmode"];

    /// <summary>Reads an address in a URL form (<c>postgres://</c>, <c>mysql://</c>, <c>mongodb+srv://</c>, <c>rediss://</c>, <c>sqlserver://</c>
    /// and the others, with or without <c>jdbc:</c> or a TablePlus <c>+ssh</c>) or as ADO.NET's <c>Server=…;User Id=…;Password=…</c>.</summary>
    /// <param name="text">What the person pasted.</param>
    /// <returns>Its parts, with <see cref="Gap"/> saying when writing them back wouldn't say the same, or null when it is neither form or names no host.</returns>
    public static DatabaseConnection? TryParse(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        var java = trimmed.StartsWith("jdbc:", StringComparison.OrdinalIgnoreCase);

        // A KeePass template is no address until its item fills it in.
        if (KeePassPlaceholders.HoldsPlaceholder(trimmed) || Read(java ? trimmed[5..] : trimmed) is not { } read)
        {
            return null;
        }

        return read.Gap == DatabaseAddressGap.Unread ? read
            : java && read.Gap == DatabaseAddressGap.None ? read with { Gap = DatabaseAddressGap.Form }
            : read.Gap == DatabaseAddressGap.None && read.Engine is not null && (read.Write() is not { } written || Read(written) is not { } again || !again.SaysTheSame(read)) ? read with { Gap = DatabaseAddressGap.Form }
            : read;
    }

    private static DatabaseConnection? Read(string text)
    {
        var separator = text.IndexOf("://", StringComparison.Ordinal);

        if (separator <= 0)
        {
            return text.Contains('=', StringComparison.Ordinal) ? FromPairs(text, server: null) : null;
        }

        var scheme = text[..separator].ToLowerInvariant();
        var rest = text[(separator + 3)..];

        // TablePlus's name+ssh://user@bastion/user:password@host/database
        if (scheme.EndsWith("+ssh", StringComparison.Ordinal) && rest.IndexOf('/', StringComparison.Ordinal) is var ends and > 0)
        {
            var tunnel = rest[..ends];
            var at = tunnel.LastIndexOf('@', StringComparison.Ordinal);
            var user = at < 0 ? string.Empty : tunnel[..at].Split(':')[0] + "@";
            var (jump, port) = SplitHosts(tunnel[(at + 1)..]);

            if (DatabaseEngines.ForScheme(scheme[..^4]) is not { } through || FromUrl(through, scheme, rest[(ends + 1)..]) is not { } inner)
            {
                return null;
            }

            // A password with a slash of its own ends the server early, and what is left of it would show as the server.
            // One with an @ of its own ends the tunnel early too, and the rest runs into the user.
            var signIn = rest[(ends + 1)..] is var left && left.LastIndexOf('@', StringComparison.Ordinal) is var signedIn and > 0 ? left[..signedIn] : string.Empty;
            return inner.Gap == DatabaseAddressGap.Unread || (at < 0 && tunnel.Contains(':', StringComparison.Ordinal)) || !jump.All(IsHostCharacter) || (port.Length > 0 && !IsPort(port)) || signIn.AsSpan().ContainsAny('@', '/') ? Unread(through)
                : inner with { Gap = DatabaseAddressGap.Tunnel, Tunnel = Decode(user + tunnel[(at + 1)..]) };
        }

        return DatabaseEngines.ForScheme(scheme) is { } engine ? FromUrl(engine, scheme, rest) : null;
    }

    /// <summary>What stops the fields from being written as an address: the engine isn't known, or a field holds something it can't.</summary>
    public DatabaseProblem Problem =>
        Engine is not { } engine ? DatabaseProblem.Engine
        : Host.Length == 0 ? DatabaseProblem.NoHost
        : !IsHost(engine) ? DatabaseProblem.Host
        : Port.Length == 0 ? DatabaseProblem.None
        : engine.IsCluster || Host.Contains(',', StringComparison.Ordinal) ? DatabaseProblem.PortElsewhere
        : IsPort(Port) ? DatabaseProblem.None : DatabaseProblem.Port;

    /// <summary>The address these fields are, each part percent-encoded where it needs it.</summary>
    /// <returns>The address, or null while there is a <see cref="Problem"/>.</returns>
    public string? Write()
    {
        if (Problem != DatabaseProblem.None)
        {
            return null;
        }

        var instance = Instance(out var server);
        return Compose(Encode(Username), Encode(Password), WrittenHost(server), Port, Encode(instance), Encode(Database), Encode(SslMode), QueryOf(Options, braces: false));
    }

    /// <summary>The address with nothing secret in it, as a person reads it: the password, every option without a row of its own, and any field that fills in from another are masked.</summary>
    /// <param name="mask">What stands for each.</param>
    /// <returns>The address, or null while there is a <see cref="Problem"/>.</returns>
    public string? WriteShown(string mask)
    {
        if (Problem != DatabaseProblem.None)
        {
            return null;
        }

        string Seen(string part, string written) => FillsIn(part) ? mask : written;
        List<string> options = [];

        foreach (var (name, value) in OptionsOf(Options))
        {
            var seen = !FillsIn(value) && Engine!.RowOptions.Contains(name, StringComparer.Ordinal);
            options.Add(seen ? QueryOf([(name, value)]) : mask);
        }

        var instance = Instance(out var host);
        return Compose(
            Seen(Username, Encode(Username)), Password.Length > 0 ? mask : string.Empty, Seen(Host, WrittenHost(host)), Port, Seen(Host, Encode(instance)),
            Seen(Database, Encode(Database)), Encode(SslMode), string.Join('&', options.Distinct(StringComparer.Ordinal)));
    }

    /// <summary>The connection without its password, for anything that isn't to hold a secret; null while there is a <see cref="Problem"/> or a field fills in from another.</summary>
    /// <returns>The address, with only the options that have a row of their own, since any other can hold a secret.</returns>
    public string? WriteWithoutSecrets() => new[] { Host, Port, Username, Database, SslMode }.Any(FillsIn) ? null
        : (this with { Password = string.Empty, Options = Only(Options, IsRowOption) }).Write();

    /// <summary>Whether <see cref="WriteWithoutSecrets"/> leaves an option out.</summary>
    public bool HasOptionsWithoutARow => !OptionsOf(Options).All(IsRowOption);

    private bool IsRowOption((string Name, string Value) option) => !FillsIn(option.Value) && Engine?.RowOptions.Contains(option.Name, StringComparer.Ordinal) == true;

    // Each option kept is kept as written, since decoding one and writing it again can change what a driver takes it for.
    private static string Only(string options, Func<(string Name, string Value), bool> keeps) =>
        string.Join('&', options.Split('&', StringSplitOptions.RemoveEmptyEntries).Where(pair => keeps(OptionsOf(pair)[0])));

    /// <summary>The same server for another user: without who signs in, the certificate and key that sign them in, or any option that does.</summary>
    /// <returns>The connection, and whether an option was left out.</returns>
    public (DatabaseConnection Connection, bool LeavesOptions) ForAnotherUser()
    {
        return (this with { Username = string.Empty, Password = string.Empty, Options = Only(Options, option => !SignsIn(option.Name)) }, OptionsOf(Options).Any(option => SignsIn(option.Name)));
    }

    // Any engine's own name for a user, a password, a token or the files that stand for one.
    private bool SignsIn(string name) =>
        _signIns.Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase))
        || _userKeys.Contains(name, StringComparer.OrdinalIgnoreCase) || name == Engine?.Certificates.Own || name == Engine?.Certificates.Key;

    /// <summary>An address written by hand with what it takes from the item's own fields, such as <c>{PASSWORD}</c>, filled in from this connection, as it leaves.</summary>
    /// <param name="address">The address.</param>
    /// <returns>The address with each of them filled in, unencoded as every KeePass app fills them.</returns>
    public string FillInto(string address)
    {
        ArgumentNullException.ThrowIfNull(address);

        return new (string Placeholder, string Value)[]
        {
            ("{USERNAME}", Username), ("{PASSWORD}", Password), ($"{{S:{IndexedEntry.HostField}}}", Host), ($"{{S:{DatabaseEngines.PortField}}}", Port), ($"{{S:{DatabaseEngines.DatabaseField}}}", Database),
            ($"{{S:{DatabaseEngines.SslModeField}}}", SslMode), ($"{{S:{KindFieldNames.Options}}}", Options),
        }.Aggregate(address, (filled, part) => filled.Replace(part.Placeholder, part.Value, StringComparison.OrdinalIgnoreCase));
    }

    private static bool FillsIn(string part) => KeePassPlaceholders.Holds(part) || FieldReferences.IsReference(part);

    /// <summary>The address in KeePass placeholders, which KeePass apps fill in as each value is, unencoded, and its other options as text, since keypaste 1.1.0 refuses an address naming any field but the plain ones.</summary>
    /// <returns>The value DATABASE_URL holds, such as <c>postgresql://{USERNAME}:{PASSWORD}@{S:Host}/{S:Database}</c>, or null while there is a <see cref="Problem"/>.</returns>
    public string? Template() => Problem != DatabaseProblem.None ? null : Compose(
        Username.Length > 0 ? "{USERNAME}" : string.Empty,
        Password.Length > 0 ? "{PASSWORD}" : string.Empty,
        IsIpv6(Host) ? $"[{{S:{IndexedEntry.HostField}}}]" : $"{{S:{IndexedEntry.HostField}}}",
        Port.Length > 0 ? $"{{S:{DatabaseEngines.PortField}}}" : string.Empty,
        string.Empty,
        Database.Length > 0 ? $"{{S:{DatabaseEngines.DatabaseField}}}" : string.Empty,
        SslMode.Length > 0 ? $"{{S:{DatabaseEngines.SslModeField}}}" : string.Empty,
        QueryOf(Options));

    /// <summary>The connection as SQL Server's <c>Server=…;</c>, which .NET reads.</summary>
    /// <returns>The pairs, or null for another engine or while there is a <see cref="Problem"/>.</returns>
    public string? WritePairs()
    {
        if (Engine is not { DatabaseInQuery: true } engine || Problem != DatabaseProblem.None)
        {
            return null;
        }

        List<(string Name, string Value)> pairs = [("Server", Port.Length > 0 ? $"{Host},{Port}" : Host), ("Database", Database), ("User Id", Username), ("Password", Password), ("Encrypt", SslMode)];
        pairs.AddRange(OptionsOf(Options).Select(option => (option.Name, option.Value)));

        // The string has no way to quote a name.
        if (pairs.Exists(pair => pair.Name.AsSpan().IndexOfAny(";='\"\n") >= 0))
        {
            return null;
        }

        return string.Concat(pairs.Where(pair => pair.Value.Length > 0).Select(pair => $"{pair.Name}={Quoted(pair.Value)};"));
    }

    /// <summary>Whether two connections say the same, by meaning: the engine, not how its scheme is spelled, each value decoded, and what no field can say, such as an SSH server.</summary>
    /// <param name="other">The other one.</param>
    /// <returns><see langword="false"/> on any difference; the order of an option given more than once counts.</returns>
    public bool SaysTheSame(DatabaseConnection other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return Equals(Engine, other.Engine)
            && string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Port, other.Port, StringComparison.Ordinal)
            && string.Equals(Username, other.Username, StringComparison.Ordinal)
            && string.Equals(Password, other.Password, StringComparison.Ordinal)
            && string.Equals(Database, other.Database, StringComparison.Ordinal)
            && SaysTheSameSsl(other)
            && SaysTheSameOptions(other)
            && Gap == other.Gap
            && string.Equals(Tunnel, other.Tunnel, StringComparison.Ordinal);
    }

    /// <summary>What tells a changed connection from another without holding either, its password aside.</summary>
    /// <param name="key">The key of the form asking, which nothing keeps.</param>
    /// <returns>A keyed digest of every other part.</returns>
    public string Fingerprint(byte[] key)
    {
        var options = OptionsOf(Options).OrderBy(option => option.Name, StringComparer.Ordinal).SelectMany(option => new[] { option.Name, option.Value });
        var text = string.Join('&', new[] { Engine?.Name ?? string.Empty, Host, Port, Username, Database, SslMode }.Concat(options).Select(Encode));
        return Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Whether two connections ask for the same SSL.</summary>
    /// <param name="other">The other one.</param>
    /// <returns><see langword="true"/> when they do.</returns>
    public bool SaysTheSameSsl(DatabaseConnection other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return Engine is { TlsScheme: not null }
            ? AsksForTls == other.AsksForTls
            : string.Equals(Engine?.WordFor(SslMode) ?? SslMode, other.Engine?.WordFor(other.SslMode) ?? other.SslMode, StringComparison.Ordinal);
    }

    /// <summary>Whether two connections hold the same other options.</summary>
    /// <param name="other">The other one.</param>
    /// <returns><see langword="true"/> when they do.</returns>
    public bool SaysTheSameOptions(DatabaseConnection other)
    {
        ArgumentNullException.ThrowIfNull(other);

        static IEnumerable<(string, string)> ByName(string options) => OptionsOf(options).OrderBy(option => option.Name, StringComparer.Ordinal);
        return ByName(Options).SequenceEqual(ByName(other.Options));
    }

    /// <summary>Each other option of a query, decoded, in order.</summary>
    /// <param name="options">The options as <see cref="Options"/> holds them.</param>
    /// <returns>The names and values.</returns>
    public static IReadOnlyList<(string Name, string Value)> OptionsOf(string options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return [.. options.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=', 2)).Select(pair => (Decode(pair[0]), pair.Length > 1 ? Decode(pair[1]) : string.Empty))];
    }

    /// <summary>Options as an address's query holds them.</summary>
    /// <param name="options">The names and values, decoded.</param>
    /// <returns>The query, without its <c>?</c>.</returns>
    public static string QueryOf(IEnumerable<(string Name, string Value)> options) =>
        string.Join('&', options.Select(option => $"{Encode(option.Name)}={Encode(option.Value).Replace("%2F", "/", StringComparison.Ordinal)}"));

    /// <summary>Options as typed, or as an earlier keypaste kept them from a <c>name=value;</c> string, made an address's query.</summary>
    /// <param name="options">What the field holds.</param>
    /// <param name="braces">Whether <c>{</c> and <c>}</c> stay, so a KeePass placeholder in it still fills in.</param>
    /// <returns>The query, with only the characters a query can't hold encoded.</returns>
    public static string QueryOf(string options, bool braces = true)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Contains(';', StringComparison.Ordinal) && !options.Contains('&', StringComparison.Ordinal) && options.Contains('=', StringComparison.Ordinal))
        {
            return QueryOf(Pairs(options).Select(pair => (pair.Key.Trim(), pair.Value)));
        }

        var written = new StringBuilder();

        for (var at = 0; at < options.Length; at++)
        {
            var character = options[at];
            var asWritten = char.IsAsciiLetterOrDigit(character) || "-._~!$&'()*+,=:/?".Contains(character, StringComparison.Ordinal) || (braces && character is '{' or '}')
                || (character == '%' && at + 2 < options.Length && char.IsAsciiHexDigit(options[at + 1]) && char.IsAsciiHexDigit(options[at + 2]));

            if (asWritten)
            {
                written.Append(character);
            }
            else
            {
                var length = char.IsHighSurrogate(character) && at + 1 < options.Length ? 2 : 1;
                written.Append(Encode(options.Substring(at, length)));
                at += length - 1;
            }
        }

        return written.ToString().Trim('&');
    }

    /// <summary>Whether its scheme asks for TLS, for an engine whose address says it there; a word keypaste doesn't know keeps it encrypted.</summary>
    internal bool AsksForTls => SslMode.Length > 0 && !DatabaseEngines.TurnsTlsOff(SslMode);

    /// <summary>One part of an address, percent-encoded as every driver reads it.</summary>
    internal static string Encode(string part) => Uri.EscapeDataString(part);

    private string Compose(string user, string password, string host, string port, string instance, string database, string ssl, string options)
    {
        var engine = Engine!;
        List<string> query = [];

        if (engine.DatabaseInQuery && database.Length > 0)
        {
            query.Add($"database={database}");
        }

        if (ssl.Length > 0 && engine.SslOption is { } option)
        {
            query.Add($"{option}={ssl}");
        }

        if (options.Length > 0)
        {
            query.Add(options);
        }

        var signIn = password.Length > 0 ? $"{user}:{password}@" : user.Length > 0 ? $"{user}@" : string.Empty;
        var path = instance.Length > 0 ? $"/{instance}" : database.Length > 0 && !engine.DatabaseInQuery ? $"/{database}" : string.Empty;

        return (engine.TlsScheme is { } secure && AsksForTls ? secure : engine.Scheme)
            + "://" + signIn + host + (port.Length > 0 ? $":{port}" : string.Empty) + path
            + (query.Count == 0 ? string.Empty : (path.Length > 0 || engine.DatabaseInQuery ? "?" : "/?") + string.Join('&', query));
    }

    // SQL Server's named instance is written server\instance in the Host field and as the URL's path.
    private string Instance(out string server)
    {
        var at = Engine is { DatabaseInQuery: true } ? Host.IndexOf('\\', StringComparison.Ordinal) : -1;
        server = at < 0 ? Host : Host[..at];
        return at < 0 ? string.Empty : Host[(at + 1)..];
    }

    // RFC 3986's unreserved characters and sub-delims, an escape, and the one colon that ends the user.
    private static bool IsEncoded(string userInfo) => userInfo.Count(character => character == ':') <= 1
        && userInfo.Select((character, at) => char.IsAsciiLetterOrDigit(character) || "-._~!$&'()*+,;=:".Contains(character, StringComparison.Ordinal)
            || (character == '%' && at + 2 < userInfo.Length && char.IsAsciiHexDigit(userInfo[at + 1]) && char.IsAsciiHexDigit(userInfo[at + 2]))).All(taken => taken);

    private static string WrittenHost(string host)
    {
        if (host.Contains(',', StringComparison.Ordinal))
        {
            return string.Join(',', host.Split(',').Select(one => one.Trim()).Select(one =>
                one.StartsWith('[', StringComparison.Ordinal) ? one.Replace("%", "%25", StringComparison.Ordinal) : one.LastIndexOf(':', StringComparison.Ordinal) is var colon and >= 0 ? $"{Encode(one[..colon])}{one[colon..]}" : Encode(one)));
        }

        return IsIpv6(host) ? $"[{host.Replace("%", "%25", StringComparison.Ordinal)}]" : Encode(host);
    }

    private static bool IsIpv6(string host) => !host.Contains(',', StringComparison.Ordinal) && host.Count(character => character == ':') > 1;

    private static bool IsPort(string port) =>
        port.All(char.IsAsciiDigit) && int.TryParse(port, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 65535;

    // A socket's path starts with a slash; any other slash, or a sign-in, is the rest of an address typed in the wrong box.
    private bool IsHost(DatabaseEngine engine)
    {
        Instance(out var server);

        if (server.StartsWith('/', StringComparison.Ordinal) && !engine.DatabaseInQuery)
        {
            return true;
        }

        if (server.Contains(',', StringComparison.Ordinal))
        {
            return !engine.DatabaseInQuery && server.Split(',').Select(one => one.Trim()).All(IsListed);
        }

        return server.Length > 0 && (IsIpv6(server) ? !server.Contains("://", StringComparison.Ordinal) && IsIpv6Address(server) : server.All(IsHostCharacter));

        static bool IsListed(string one)
        {
            var end = one.StartsWith('[', StringComparison.Ordinal) ? one.IndexOf(']', StringComparison.Ordinal) + 1 : one.IndexOf(':', StringComparison.Ordinal) is var colon and >= 0 ? colon : one.Length;
            return end > 0 && (one.StartsWith('[', StringComparison.Ordinal) ? IsIpv6Address(one[1..(end - 1)]) : one[..end].All(IsHostCharacter)) && (end == one.Length || (one[end] == ':' && IsPort(one[(end + 1)..])));
        }
    }

    private static bool IsIpv6Address(string text) =>
        text.Contains(':', StringComparison.Ordinal) && text.All(character => IsHostCharacter(character) || character == ':') && System.Net.IPAddress.TryParse(text, out _);

    private static bool IsHostCharacter(char character) => character > ' ' && !"/\\?#@:[]=;&\"'<>".Contains(character, StringComparison.Ordinal);

    // ADO.NET's quoting: a value holding ; or a quote, or edged with a space, goes in double quotes, with its own doubled.
    private static string Quoted(string value) =>
        value.AsSpan().IndexOfAny(";'\"") >= 0 || value.Contains('=', StringComparison.Ordinal) || value != value.Trim() ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;

    // scheme://[user[:password]@]host[:port][,host[:port]…][/database][?options]
    private static DatabaseConnection? FromUrl(DatabaseEngine engine, string scheme, string rest)
    {
        var sqlServer = engine.DatabaseInQuery;
        var queryAt = rest.IndexOf('?', StringComparison.Ordinal);
        var beforeQuery = queryAt < 0 ? rest : rest[..queryAt];

        // The last @ ends the user part, so a password may hold an unencoded @, : or /; with a ? of its own, no reading of the rest is sure.
        if (queryAt >= 0 && rest[queryAt..].Contains('@', StringComparison.Ordinal))
        {
            return Unread(engine);
        }

        var at = beforeQuery.LastIndexOf('@', StringComparison.Ordinal);
        var userInfo = at < 0 ? string.Empty : rest[..at];
        var afterUser = rest[(at + 1)..];

        // SQL Server's pairs can hold an @ of their own.
        if (sqlServer && userInfo.Contains(';', StringComparison.Ordinal))
        {
            return Unread(engine);
        }

        // JDBC and Prisma write SQL Server as sqlserver://host:port;database=…;user=…;password=…
        if (sqlServer && at < 0 && afterUser.IndexOf(';', StringComparison.Ordinal) is var pairsAt and > 0)
        {
            return FromPairs(afterUser[(pairsAt + 1)..], server: afterUser[..pairsAt]) is { } pairs ? pairs with { Gap = DatabaseAddressGap.Form } : Unread(engine);
        }

        var pathAt = afterUser.IndexOfAny(['/', '?', '#']);
        var authority = pathAt < 0 ? afterUser : afterUser[..pathAt];
        var tail = pathAt < 0 ? string.Empty : afterUser[pathAt..];
        var fragmentAt = tail.IndexOf('#', StringComparison.Ordinal);
        tail = fragmentAt < 0 ? tail : tail[..fragmentAt];
        var tailQueryAt = tail.IndexOf('?', StringComparison.Ordinal);
        var path = (tailQueryAt < 0 ? tail : tail[..tailQueryAt]).TrimStart('/');
        var options = tailQueryAt < 0 ? string.Empty : tail[(tailQueryAt + 1)..];

        var colon = userInfo.IndexOf(':', StringComparison.Ordinal);
        var username = Decode(colon < 0 ? userInfo : userInfo[..colon]);
        var password = colon < 0 ? string.Empty : Decode(userInfo[(colon + 1)..]);

        var (host, port) = SplitHosts(authority);

        // PostgreSQL's postgresql:///database?host=/run/postgresql, where a local socket stands for the server.
        var local = authority.Length == 0 && engine.Scheme == "postgresql" && (path.Length > 0 || options.Length > 0);

        if (host.Length == 0 && !local)
        {
            return null;
        }

        if (local)
        {
            host = OptionsOf(options).FirstOrDefault(option => option.Name == "host").Value ?? string.Empty;
        }

        var database = Decode(path);
        var written = new[] { userInfo, authority, path };

        // go-mssqldb's sqlserver://host/instance?database=…: the path names an instance, and the database is an option.
        if (sqlServer)
        {
            if (database.Length > 0)
            {
                host = $@"{host}\{database}";
            }

            (database, options, var from) = TakeOption(options, "database");
            written = [.. written, from];
        }

        var (mode, others, asked) = engine.SslOption is { } ssl ? TakeOption(options, ssl) : (scheme == engine.TlsScheme ? DatabaseEngines.TlsRequired : string.Empty, options, string.Empty);

        // A raw slash before the @ can end the server instead, and an empty password or a # may mean something to a driver, and a part read as a KeePass placeholder would fill in: each is doubt.
        var doubted = scheme == "mssql" || userInfo.Contains('/', StringComparison.Ordinal) || userInfo.EndsWith(':', StringComparison.Ordinal) || fragmentAt >= 0 || authority.EndsWith(':', StringComparison.Ordinal)
            || local || at == 0 || tail.StartsWith("//", StringComparison.Ordinal) || new[] { host, username, password, database, mode }.Any(part => FillsIn(part) || part.Any(char.IsControl))
            || written.Append(asked).Any(LosesItsMeaning) || asked.Contains('+', StringComparison.Ordinal) || (sqlServer && (written[^1].Contains('+', StringComparison.Ordinal) || authority.Contains("%5C", StringComparison.OrdinalIgnoreCase)))
            || (mode.Length > 0 && engine.HasOtherSsl(others)) || OptionsOf(others).Any(option => _connectionOptions.Contains(option.Name, StringComparer.OrdinalIgnoreCase));

        var read = new DatabaseConnection(host, port, username, password, database, others.Replace(";", "%3B", StringComparison.Ordinal).Replace("{", "%7B", StringComparison.Ordinal).Replace("}", "%7D", StringComparison.Ordinal))
        {
            Engine = engine,
            SslMode = engine.WordFor(mode) ?? mode,
            IsLoose = !IsEncoded(userInfo),
            Gap = doubted ? DatabaseAddressGap.Form : DatabaseAddressGap.None,
        };

        // What stands where the server does but can't be one may be the rest of a password.
        return read.Problem == DatabaseProblem.Host || (port.Length > 0 && !IsPort(port)) || (authority.StartsWith('[', StringComparison.Ordinal) && !IsIpv6(host)) || (host.Contains(',', StringComparison.Ordinal) && !authority.Contains(',', StringComparison.Ordinal)) ? Unread(engine) : read;
    }

    private static DatabaseConnection Unread(DatabaseEngine engine) =>
        new(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty) { Engine = engine, Gap = DatabaseAddressGap.Unread };

    // Bytes that are no UTF-8 text stay escaped, and written again their % would be escaped too.
    private static bool LosesItsMeaning(string written) =>
        Decode(written.Replace("%25", string.Empty, StringComparison.Ordinal)) is var left && Enumerable.Range(0, Math.Max(0, left.Length - 2)).Any(at => left[at] == '%' && char.IsAsciiHexDigit(left[at + 1]) && char.IsAsciiHexDigit(left[at + 2]));

    // Settings that name the server, the user or the database over again, so what the address connects to isn't what its parts say.
    private static readonly string[] _connectionOptions = ["host", "hostaddr", "port", "user", "username", "user id", "uid", "password", "pwd", "dbname", "database", "service", "servicefile", "server", "data source"];

    // host:port, [v6]:port, or several hosts, which stay as listed.
    private static (string Host, string Port) SplitHosts(string authority)
    {
        if (authority.Contains(',', StringComparison.Ordinal))
        {
            return (Decode(authority), string.Empty);
        }

        if (authority.StartsWith('[', StringComparison.Ordinal))
        {
            var close = authority.IndexOf(']', StringComparison.Ordinal);

            if (close < 0)
            {
                return (string.Empty, string.Empty);
            }

            var rest = authority[(close + 1)..];
            return (Decode(authority[1..close]), rest.StartsWith(':', StringComparison.Ordinal) ? rest[1..] : string.Empty);
        }

        var colon = authority.LastIndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? (Decode(authority), string.Empty) : (Decode(authority[..colon]), authority[(colon + 1)..]);
    }

    // An option given twice stays where it is, since which one a driver takes is its own rule.
    private static (string Value, string Others, string Written) TakeOption(string options, string name)
    {
        var pairs = options.Split('&', StringSplitOptions.RemoveEmptyEntries);
        var named = pairs.Where(pair => string.Equals(pair.Split('=', 2)[0], name, StringComparison.OrdinalIgnoreCase)).ToList();
        return named.Count == 1 && named[0].Length > name.Length + 1 ? (Decode(named[0][(name.Length + 1)..]), string.Join('&', pairs.Where(pair => pair != named[0])), named[0][(name.Length + 1)..]) : (string.Empty, options, string.Empty);
    }

    // Key=Value;Key="Value; with a semicolon";… with ADO.NET's, Npgsql's, MySQL's and JDBC's names for each part.
    private static DatabaseConnection? FromPairs(string text, string? server)
    {
        string host = string.Empty, port = string.Empty, username = string.Empty, password = string.Empty, database = string.Empty, ssl = string.Empty;
        List<(string Name, string Value)> others = [];
        var sqlServer = server is not null;

        if (server is not null)
        {
            (host, port) = SqlServerHost(server);
        }

        foreach (var (key, value) in Pairs(text))
        {
            var name = key.Trim().ToLowerInvariant();
            sqlServer |= _sqlServerOnlyKeys.Contains(name) || (_hostKeys.Contains(name) && value.TrimStart().StartsWith("tcp:", StringComparison.OrdinalIgnoreCase));

            if (_hostKeys.Contains(name))
            {
                (host, var named) = SqlServerHost(value);
                port = named.Length > 0 ? named : port;
            }
            else if (_portKeys.Contains(name))
            {
                port = value;
            }
            else if (_userKeys.Contains(name))
            {
                username = value;
            }
            else if (_passwordKeys.Contains(name))
            {
                password = value;
            }
            else if (_databaseKeys.Contains(name))
            {
                database = value;
            }
            else if (_sslKeys.Contains(name) && ssl.Length == 0)
            {
                ssl = value;
            }
            else if (name.Length > 0 && !name.Contains(';', StringComparison.Ordinal))
            {
                others.Add((key.Trim(), value));
            }
            else
            {
                return null;
            }
        }

        var engine = sqlServer ? DatabaseEngines.Named("SQL Server") : null;

        var read = new DatabaseConnection(host, port, username, password, database, QueryOf(others)) { Engine = engine, SslMode = engine?.WordFor(ssl) ?? ssl };

        return host.Length == 0 || (port.Length > 0 && !IsPort(port)) || (engine is not null && read.Problem == DatabaseProblem.Host) ? null
            : ssl.Length > 0 && engine?.HasOtherSsl(read.Options) == true ? read with { Gap = DatabaseAddressGap.Form }
            : read;
    }

    // tcp:host,1433 or host\instance, as SQL Server names a server; host:port as JDBC does.
    private static (string Host, string Port) SqlServerHost(string server)
    {
        var host = server.Trim();

        foreach (var protocol in new[] { "tcp:", "np:", "lpc:" })
        {
            if (host.StartsWith(protocol, StringComparison.OrdinalIgnoreCase))
            {
                host = host[protocol.Length..];
            }
        }

        var comma = host.LastIndexOf(',', StringComparison.Ordinal);

        if (comma >= 0 && host[(comma + 1)..].Trim() is { Length: > 0 } after && after.All(char.IsAsciiDigit))
        {
            return (host[..comma].Trim().Trim('[', ']'), after);
        }

        // A bare IPv6 address has several colons and no port.
        return host.StartsWith('[', StringComparison.Ordinal) || host.Contains(',', StringComparison.Ordinal) || host.Count(character => character == ':') == 1
            ? SplitHosts(host)
            : (host, string.Empty);
    }

    private static IEnumerable<(string Key, string Value)> Pairs(string text)
    {
        var at = 0;

        while (at < text.Length)
        {
            var equals = text.IndexOf('=', at, StringComparison.Ordinal);

            if (equals < 0)
            {
                if (text[at..].Trim().Length > 0)
                {
                    yield return (string.Empty, string.Empty);
                }

                yield break;
            }

            var key = text[at..equals];
            at = equals + 1;

            while (at < text.Length && text[at] == ' ')
            {
                at++;
            }

            var value = new StringBuilder();

            if (at < text.Length && text[at] is '"' or '\'')
            {
                var quote = text[at++];

                while (at < text.Length)
                {
                    if (text[at] == quote)
                    {
                        if (at + 1 < text.Length && text[at + 1] == quote)
                        {
                            value.Append(quote);
                            at += 2;
                            continue;
                        }

                        at++;
                        break;
                    }

                    value.Append(text[at++]);
                }

                var end = text.IndexOf(';', at, StringComparison.Ordinal);
                at = end < 0 ? text.Length : end;
            }
            else
            {
                var end = text.IndexOf(';', at, StringComparison.Ordinal);
                value.Append((end < 0 ? text[at..] : text[at..end]).Trim());
                at = end < 0 ? text.Length : end;
            }

            yield return (key, value.ToString());
            at++;

            while (at < text.Length && text[at] is ' ' or ';')
            {
                at++;
            }
        }
    }

    // Uri's own unescaping, which leaves a malformed escape such as a lone % as written.
    private static string Decode(string part) => Uri.UnescapeDataString(part);
}

/// <summary>Why the fields can't write an address that was read into them.</summary>
public enum DatabaseAddressGap
{
    /// <summary>They can: the address written from them says the same.</summary>
    None = 0,

    /// <summary>It goes through an SSH server, which has no field.</summary>
    Tunnel = 1,

    /// <summary>It is a form some programs read apart, such as <c>jdbc:</c>, or writing it back wouldn't surely say the same.</summary>
    Form = 2,

    /// <summary>Its parts can't be told apart, such as with a ? in its password, so it gives none of them: one could hold some of the password.</summary>
    Unread = 3,
}

/// <summary>What stops a connection's fields from being written as an address.</summary>
public enum DatabaseProblem
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Its engine isn't one keypaste knows.</summary>
    Engine = 1,

    /// <summary>It has no host yet.</summary>
    NoHost = 2,

    /// <summary>The host holds more than a server's name.</summary>
    Host = 3,

    /// <summary>The port isn't a number from 1 to 65535.</summary>
    Port = 4,

    /// <summary>A port is set apart from a cluster's name, which has none, or from several hosts, which each carry their own.</summary>
    PortElsewhere = 5,

    /// <summary>The other options set SSL again beside its SSL mode, which the form refuses; an address that says so is kept as pasted.</summary>
    OtherSsl = 6,
}
