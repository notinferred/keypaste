namespace Keypaste.Core;

/// <summary>A database connection string read into the parts a Database item keeps; each part is empty where the string gives none.</summary>
/// <remarks>It holds the string's password, so nothing here writes a part, or the string, to a log or a message.</remarks>
/// <param name="Host">The server's host, without brackets for an IPv6 address; several hosts as the string lists them, comma-separated.</param>
/// <param name="Port">The port, when the string names one apart from its hosts.</param>
/// <param name="Username">The user it signs in as.</param>
/// <param name="Password">The user's password.</param>
/// <param name="Database">The database, or Redis's database number.</param>
/// <param name="Options">Everything else the string sets: a URL's query, or the other pairs of a key-value string, as written.</param>
public sealed record DatabaseConnection(string Host, string Port, string Username, string Password, string Database, string Options)
{
    /// <summary>The URL's scheme in lower case, such as <c>postgres</c>, or <c>sqlserver</c> for a key-value string only SQL Server writes; empty where the string does not say.</summary>
    public string Scheme { get; init; } = string.Empty;

    /// <summary>What it is, without any part: an address read wrongly can leave some of its password in another part.</summary>
    /// <returns>Never a value.</returns>
    public override string ToString() => nameof(DatabaseConnection);

    private static readonly string[] _sqlServerOnlyKeys = ["initial catalog", "data source", "trusted_connection", "integrated security", "trustservercertificate", "encrypt"];

    private static readonly string[] _urlSchemes =
        ["postgres", "postgresql", "mysql", "mariadb", "mongodb", "mongodb+srv", "redis", "rediss", "sqlserver", "mssql"];

    private static readonly string[] _hostKeys = ["server", "data source", "datasource", "host", "address", "addr", "network address"];
    private static readonly string[] _portKeys = ["port"];
    private static readonly string[] _userKeys = ["user id", "userid", "user", "uid", "username", "user name"];
    private static readonly string[] _passwordKeys = ["password", "pwd"];
    private static readonly string[] _databaseKeys = ["database", "initial catalog", "databasename", "dbname"];

    /// <summary>Reads a connection string in a URL form (<c>postgres://</c>, <c>mysql://</c>, <c>mongodb+srv://</c>, <c>rediss://</c>,
    /// <c>sqlserver://</c> and the others, with or without <c>jdbc:</c>) or as ADO.NET's <c>Server=…;User Id=…;Password=…</c>.</summary>
    /// <param name="text">What the person pasted.</param>
    /// <returns>Its parts, or null when it is neither form or names no host.</returns>
    public static DatabaseConnection? TryParse(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;

        if (trimmed.StartsWith("jdbc:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[5..];
        }

        var separator = trimmed.IndexOf("://", StringComparison.Ordinal);

        if (separator > 0)
        {
            var scheme = trimmed[..separator].ToLowerInvariant();
            return _urlSchemes.Contains(scheme) && FromUrl(scheme, trimmed[(separator + 3)..]) is { } parts ? parts with { Scheme = scheme } : null;
        }

        return trimmed.Contains('=', StringComparison.Ordinal) ? FromPairs(trimmed, server: null) : null;
    }

    // scheme://[user[:password]@]host[:port][,host[:port]…][/database][?options]
    private static DatabaseConnection? FromUrl(string scheme, string rest)
    {
        var sqlServer = scheme is "sqlserver" or "mssql";
        var queryAt = rest.IndexOf('?', StringComparison.Ordinal);
        var beforeQuery = queryAt < 0 ? rest : rest[..queryAt];

        // The last @ ends the user part, so a password may hold an unencoded @, : or /; a ? in it must be encoded.
        var at = beforeQuery.LastIndexOf('@', StringComparison.Ordinal);
        var userInfo = at < 0 ? string.Empty : rest[..at];
        var afterUser = rest[(at + 1)..];

        // JDBC and Prisma write SQL Server as sqlserver://host:port;database=…;user=…;password=…
        if (sqlServer && at < 0 && afterUser.IndexOf(';', StringComparison.Ordinal) is var pairsAt and > 0)
        {
            return FromPairs(afterUser[(pairsAt + 1)..], server: afterUser[..pairsAt]);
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

        if (host.Length == 0)
        {
            return null;
        }

        var database = Decode(path);

        // go-mssqldb's sqlserver://host/instance?database=…: the path names an instance, and the database is an option.
        if (sqlServer)
        {
            if (database.Length > 0)
            {
                host = $@"{host}\{database}";
            }

            (database, options) = TakeOption(options, "database");
        }

        return new DatabaseConnection(host, port, username, password, database, options);
    }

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

    private static (string Value, string Others) TakeOption(string options, string name)
    {
        var value = string.Empty;
        var kept = new List<string>();

        foreach (var pair in options.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);

            if (equals > 0 && pair[..equals].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = Decode(pair[(equals + 1)..]);
            }
            else
            {
                kept.Add(pair);
            }
        }

        return (value, string.Join('&', kept));
    }

    // Key=Value;Key="Value; with a semicolon";… with ADO.NET's, Npgsql's, MySQL's and JDBC's names for each part.
    private static DatabaseConnection? FromPairs(string text, string? server)
    {
        string host = string.Empty, port = string.Empty, username = string.Empty, password = string.Empty, database = string.Empty;
        var others = new List<string>();
        var sqlServer = server is not null;

        if (server is not null)
        {
            (host, port) = SqlServerHost(server);
        }

        foreach (var (key, value, written) in Pairs(text))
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
            else if (name.Length > 0)
            {
                others.Add(written);
            }
            else
            {
                return null;
            }
        }

        return host.Length == 0
            ? null
            : new DatabaseConnection(host, port, username, password, database, string.Join(';', others)) { Scheme = sqlServer ? "sqlserver" : string.Empty };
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

    private static IEnumerable<(string Key, string Value, string Written)> Pairs(string text)
    {
        var at = 0;

        while (at < text.Length)
        {
            var start = at;
            var equals = text.IndexOf('=', at, StringComparison.Ordinal);

            if (equals < 0)
            {
                if (text[at..].Trim().Length > 0)
                {
                    yield return (string.Empty, string.Empty, string.Empty);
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

            yield return (key, value.ToString(), text[start..at].Trim());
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
