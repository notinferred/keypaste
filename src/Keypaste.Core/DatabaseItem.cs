namespace Keypaste.Core;

/// <summary>What a Database item's connection is.</summary>
public enum DatabaseLead
{
    /// <summary>Its fields: the address is written from them.</summary>
    Fields = 0,

    /// <summary>Its DATABASE_URL, kept as pasted or written by hand; the fields only show what it says.</summary>
    Address = 1,

    /// <summary>Nobody has said: an older item holds connections that say different things.</summary>
    Undecided = 2,

    /// <summary>Only a pasted text keypaste can't read, or one no field was filled from.</summary>
    Paste = 3,
}

/// <summary>Where one of an older item's connections is kept.</summary>
public enum DatabaseSource
{
    /// <summary>Its Host, Port and other fields.</summary>
    Fields = 0,

    /// <summary>Its DATABASE_URL, as programs get it today.</summary>
    Url = 1,

    /// <summary>Its Connection string, from an earlier paste.</summary>
    Paste = 2,
}

/// <summary>One of the connections a Database item holds.</summary>
/// <param name="Source">Where it is kept.</param>
/// <param name="Connection">What it says, or null where keypaste can't read it.</param>
/// <param name="Address">The whole address as it would leave, or null where the fields can't write one.</param>
public sealed record DatabaseVersion(DatabaseSource Source, DatabaseConnection? Connection, string? Address)
{
    /// <summary>Where it is kept, never what it says.</summary>
    /// <returns>The source.</returns>
    public override string ToString() => Source.ToString();
}

/// <summary>A Database item's connection as its fields, its DATABASE_URL and an earlier paste hold it. Reading it writes nothing.</summary>
/// <param name="Lead">Which of them is the connection.</param>
/// <param name="Connection">What the leading one says; for an undecided item, its fields.</param>
/// <param name="Address">The address as it leaves, or null where there is none.</param>
/// <param name="Versions">Each connection it holds, one from each place that has one.</param>
public sealed record DatabaseItem(DatabaseLead Lead, DatabaseConnection Connection, string? Address, IReadOnlyList<DatabaseVersion> Versions)
{
    /// <summary>What leads it, never what it says.</summary>
    /// <returns>The lead.</returns>
    public override string ToString() => Lead.ToString();

    /// <summary>The engine as its Engine field spells it, which keypaste may not know.</summary>
    public string EngineName { get; init; } = string.Empty;

    /// <summary>Why the address its fields write can't leave; null where it can, or they don't lead.</summary>
    public PlaceholderFill? Refusal { get; init; }

    /// <summary>The fields as stored, so a placeholder in one stays one while it is edited or shown.</summary>
    public required DatabaseConnection Stored { get; init; }

    /// <summary>The address as a person reads it, its secrets masked with <paramref name="mask"/>; the mask alone for a kept one whose parts keypaste can't tell apart, and null for none.</summary>
    /// <param name="mask">What stands for a secret.</param>
    public string? Shown(string mask) => Lead switch
    {
        DatabaseLead.Paste => mask,
        DatabaseLead.Address when Address is null => null,
        DatabaseLead.Address => ShownAddress(Address, mask),
        _ => Stored.WriteShown(mask),
    };

    /// <summary>A kept address as a person reads it.</summary>
    /// <param name="address">The address.</param>
    /// <param name="mask">What stands for a secret.</param>
    /// <returns>It with its secrets masked, or the mask alone where its parts can't surely be told apart.</returns>
    public static string ShownAddress(string address, string mask)
    {
        ArgumentNullException.ThrowIfNull(address);

        return DatabaseConnection.TryParse(address) switch
        {
            { Gap: DatabaseAddressGap.None } read => read.WriteShown(mask) ?? mask,
            { Gap: DatabaseAddressGap.Tunnel } read when read.WriteShown(mask) is { } shown && shown.IndexOf("://", StringComparison.Ordinal) is var end => $"{shown[..end]}+ssh://{read.Tunnel}/{shown[(end + 3)..]}",
            _ => mask,
        };
    }

    /// <summary>Whether it holds a Connection string that says nothing more than the connection, so a save that writes the address may remove it.</summary>
    public bool HasSpentPaste => Lead == DatabaseLead.Fields && Versions.Any(version => version.Source == DatabaseSource.Paste && version.Connection?.SaysTheSame(Connection) == true);

    /// <summary>Reads a Database item's connection.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <returns>Its connection, or null when it is no Database item.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public static DatabaseItem? Read(Vault vault, EntryName name)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(name);

        if (vault.Find(name) is not { Kind: ItemKind.Database } entry)
        {
            return null;
        }

        string Held(string field) => vault.ReadField(name, field) ?? string.Empty;

        var engineName = Held(DatabaseEngines.EngineField).Trim();
        var engine = DatabaseEngines.Named(engineName);
        var ssl = Held(DatabaseEngines.SslModeField).Trim();
        var asStored = new DatabaseConnection(
            Held(IndexedEntry.HostField).Trim(), Held(DatabaseEngines.PortField).Trim(), entry.Username, entry.Password, Held(DatabaseEngines.DatabaseField), DatabaseConnection.QueryOf(Held(KindFieldNames.Options)))
        {
            Engine = engine,
            SslMode = engine?.WordFor(ssl) ?? ssl,
        };
        var (filled, written) = vault.FillDatabase(name)!.Value;
        var fields = filled ?? asStored;

        var stored = vault.ReadField(name, DatabaseEngines.UrlField) is { Length: > 0 } url ? url : null;
        var address = stored is null ? null : vault.FillField(name, DatabaseEngines.UrlField)?.Value ?? stored;
        var read = DatabaseConnection.TryParse(address);
        var paste = vault.ReadField(name, DatabaseEngines.ConnectionStringField) is { Length: > 0 } text ? text : null;
        List<DatabaseVersion> versions = [];

        if (fields.Host.Length > 0)
        {
            versions.Add(new DatabaseVersion(DatabaseSource.Fields, fields, written.Value));
        }

        if (address is not null)
        {
            versions.Add(new DatabaseVersion(DatabaseSource.Url, read is { Gap: DatabaseAddressGap.Unread } ? null : read, address));
        }

        if (paste is not null)
        {
            // A name=value; string doesn't say its engine, which the item's own then is.
            var pasted = DatabaseConnection.TryParse(paste);
            versions.Add(new DatabaseVersion(DatabaseSource.Paste, pasted is { Gap: DatabaseAddressGap.Unread } ? null : pasted is { Engine: null } ? pasted with { Engine = engine, SslMode = engine?.WordFor(pasted.SslMode) ?? pasted.SslMode } : pasted, paste));
        }

        DatabaseItem As(DatabaseLead lead, DatabaseConnection connection, string? leaves) => new(lead, connection, leaves, versions) { EngineName = engineName, Stored = asStored, Refusal = lead == DatabaseLead.Fields && leaves is null ? written : null };

        return vault.AddressFollowsFields(name) switch
        {
            true => As(DatabaseLead.Fields, fields, written.Value),
            false => As(DatabaseLead.Address, read ?? fields, address),
            _ when Differ(versions) => As(DatabaseLead.Undecided, fields, address),
            _ when address is not null && (read is null or { Gap: not DatabaseAddressGap.None } || fields.Host.Length == 0) => As(DatabaseLead.Address, read ?? fields, address),
            _ when fields.Host.Length == 0 && paste is not null => As(DatabaseLead.Paste, fields, null),
            _ => As(DatabaseLead.Fields, fields, address ?? written.Value),
        };
    }

    /// <summary>Moves a Database item to another host or port, its address following. Call <see cref="Vault.Save"/> to persist it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <param name="host">The new host, or empty for the one it has.</param>
    /// <param name="port">The port it has then, or empty for none; hosts that each carry their own take it away.</param>
    /// <returns><see langword="false"/> with nothing changed when its fields aren't its connection, or couldn't be written as an address then.</returns>
    /// <exception cref="VaultException">More than one item answers to that name.</exception>
    public static bool Move(Vault vault, EntryName name, string host, string port)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(port);

        if (Read(vault, name) is not { Lead: DatabaseLead.Fields, Stored: var stored })
        {
            return false;
        }

        var moved = stored with { Host = host.Length > 0 ? host : stored.Host, Port = host.Contains(',', StringComparison.Ordinal) ? string.Empty : port };

        if (moved.Problem is DatabaseProblem.Host or DatabaseProblem.Port or DatabaseProblem.PortElsewhere)
        {
            return false;
        }

        var held = (vault.Fields(name) ?? []).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        List<FieldEdit> edits = [];

        foreach (var (field, value) in new[] { (IndexedEntry.HostField, moved.Host), (DatabaseEngines.PortField, moved.Port) }.Where(field => held.Contains(field.Item1) || field.Item2.Length > 0))
        {
            edits.Add(new FieldEdit(held.Contains(field) ? field : null, value.Length > 0 ? field : null, value.Length > 0 ? value : null, held.Contains(field) ? null : false));
        }

        var writes = held.Contains(DatabaseEngines.UrlField) && moved.Template() is not null;

        if (writes)
        {
            edits.Add(new FieldEdit(DatabaseEngines.UrlField, DatabaseEngines.UrlField, moved.Template(), Protect: true));
        }

        return vault.EditItem(name, new ItemEdit { Fields = edits, AddressFollowsFields = writes ? true : null }).Outcome is ItemEditOutcome.Edited or ItemEditOutcome.Unchanged;
    }

    // A paste keypaste can't read is kept and compared with nothing; an address some programs misread doesn't say what the fields do.
    private static bool Differ(List<DatabaseVersion> versions)
    {
        var first = versions.FirstOrDefault(version => version.Connection is not null)?.Connection;
        return versions.Any(version => version.Connection is { } other && !other.SaysTheSame(first!))
            || versions.Any(version => version is { Source: DatabaseSource.Url } && version.Connection is null or { IsLoose: true } && first is not null && versions[0].Source == DatabaseSource.Fields);
    }
}
