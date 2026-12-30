namespace Keypaste.Core;

/// <summary>One user of a database server: a Database item, by what its pane shows of it, never its password.</summary>
/// <param name="Name">The item, carrying its UUID.</param>
/// <param name="Username">Who it signs in as; empty when it names nobody.</param>
/// <param name="Access">The first line of its Access field: what the user is for; empty when it says nothing.</param>
/// <param name="Stages">The stages its project tags put it in, as <c>project:stage</c> or the project alone.</param>
/// <param name="Expires">When KeePass's expiry says it expires, or null for never.</param>
public sealed record DatabaseUser(EntryName Name, string Username, string Access, IReadOnlyList<string> Stages, DateTimeOffset? Expires)
{
    /// <summary>Whether its port is written as the asking item's is, not left to mean the same usual one.</summary>
    public bool HasSamePort { get; init; } = true;
}

/// <summary>Database items that reach one server: the same engine, host and port, each one user's credentials.</summary>
/// <param name="Engine">The engine its items name, or empty.</param>
/// <param name="Host">The host, as the first item found writes it.</param>
/// <param name="Port">The port, or empty.</param>
/// <param name="Users">Each item, the asking one among them, by title.</param>
public sealed record DatabaseServer(string Engine, string Host, string Port, IReadOnlyList<DatabaseUser> Users)
{
    /// <summary>How a heading names the server: its host and port.</summary>
    public string Address => Port.Length > 0 ? $"{Host}:{Port}" : Host;
}

/// <summary>
/// Groups a vault's Database items by server, as one item per database user is kept: one KeePass item holds one username
/// and password, so its history, expiry, reuse check and agent approvals stay per user, and the server is what they share.
/// </summary>
/// <remarks>
/// Only the unprotected Engine, Host, Port and Access fields and the username are read; a protected Host keeps the item out
/// of every server, since its value is then secret. A host and an engine match in any case, as DNS does; a port left out is the engine's usual one.
/// keypaste never connects to the server.
/// </remarks>
public static class DatabaseServers
{
    private const string _accessField = "Access";

    /// <summary>The server a Database item reaches, with every Database item that reaches it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <returns>The server, or null when the item is not a Database item or names no unprotected host.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public static DatabaseServer? Of(Vault vault, EntryName name)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(name);

        if (vault.Find(name) is not { Kind: ItemKind.Database } entry || Read(vault, entry) is not { } asking)
        {
            return null;
        }

        List<(DatabaseUser User, string Title)> users = [];

        foreach (var other in vault.ReadEntries().Where(candidate => candidate.Kind == ItemKind.Database))
        {
            if (Read(vault, other) is { } read && read.Reaches(asking))
            {
                users.Add((read.User with { HasSamePort = read.Port == asking.Port }, other.Title));
            }
        }

        return new DatabaseServer(
            asking.Engine,
            asking.Host,
            asking.Port,
            [.. users.OrderBy(user => user.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(user => user.User.Username, StringComparer.Ordinal).Select(user => user.User)]);
    }

    private static Connection? Read(Vault vault, VaultEntry entry)
    {
        var name = new EntryName(entry.GroupPath, entry.Title) { Uuid = entry.Uuid };
        var fields = vault.Fields(name) ?? [];

        string Plain(string field) =>
            fields.Any(held => held.Name == field && KnownPlainFields.IsPlain(held.Name, held.IsProtected, entry.Kind)) ? vault.ReadField(name, field)?.Trim() ?? string.Empty : string.Empty;

        var host = Plain(IndexedEntry.HostField);

        if (host.Length == 0)
        {
            return null;
        }

        var access = Plain(_accessField);
        var stages = (vault.Tags(name) ?? [])
            .Select(ProjectTag.Read)
            .Where(tag => tag.Kind == ProjectTagKind.Member)
            .Select(tag => tag.Environment is { } stage ? $"{tag.Project}:{stage}" : tag.Project!)
            .ToList();

        return new Connection(
            Plain(DatabaseEngines.EngineField),
            host,
            Plain(DatabaseEngines.PortField),
            new DatabaseUser(name, entry.Username, access.Split('\n')[0].Trim(), stages, vault.ReadTimes(name)?.Expires));
    }

    private sealed record Connection(string Engine, string Host, string Port, DatabaseUser User)
    {
        internal bool Reaches(Connection other) =>
            string.Equals(Engine, other.Engine, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase)
            && string.Equals(UsualPort, other.UsualPort, StringComparison.Ordinal);

        private string UsualPort => Port.Length > 0 ? Port : DatabaseEngines.Named(Engine)?.DefaultPort ?? string.Empty;
    }
}
