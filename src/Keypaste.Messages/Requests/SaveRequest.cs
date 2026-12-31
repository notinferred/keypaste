namespace Keypaste.Messages.Requests;

/// <summary>
/// An agent's request that the person save a value at a place it names: an item's password or custom field, or a variable of a
/// project's stage. The person types the value, or, where the agent holds one, such as a key it just created, the agent supplies it.
/// </summary>
public sealed record SaveRequest
{
    /// <summary>The item, by its path, when the value belongs to an item; empty for a project's variable.</summary>
    public string Item { get; init; } = string.Empty;

    /// <summary>With <see cref="Item"/>, the field: <c>password</c> or a custom field's name.</summary>
    public string Field { get; init; } = string.Empty;

    /// <summary>The project, when the value is one of its variables; empty for an item's field.</summary>
    public string Project { get; init; } = string.Empty;

    /// <summary>With <see cref="Project"/>, the environment.</summary>
    public string Environment { get; init; } = string.Empty;

    /// <summary>With <see cref="Project"/>, the variable's name.</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>The agent's stated reason, verbatim and untrusted.</summary>
    public required string Reason { get; init; }

    /// <summary>The bridge's <c>--expose</c> globs.</summary>
    public required IReadOnlyList<string> Exposure { get; init; }

    /// <summary>The client's asserted name, or null.</summary>
    public string? ClientName { get; init; }

    /// <summary>The client's asserted version, or null.</summary>
    public string? ClientVersion { get; init; }

    /// <summary>The bridge's <c>--client-label</c>, or null.</summary>
    public string? ClientLabel { get; init; }

    /// <summary>Whether the agent's call waits for the person. One that doesn't is told at once that they were asked, and collects the answer by asking again.</summary>
    public bool Waits { get; init; } = true;

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>The value the agent supplies, or null for one the person types.</summary>
    /// <remarks>Shown to the person masked, saved marked as supplied by the agent, and never sent back; <see cref="ToString"/> leaves it out.</remarks>
    public string? Value { get; init; }

    /// <summary>Whether the agent supplies the value.</summary>
    public bool Supplied => Value is not null;

    /// <summary>Whether the value is a project's variable rather than an item's field.</summary>
    public bool ForProject => Project.Length > 0;

    /// <summary>The field or variable the value is saved as.</summary>
    public string Named => ForProject ? Key : Field;

    /// <summary>Where the value goes, as the agent named it: the item's path, or the project and environment.</summary>
    public string Where => ForProject ? $"{Project}/{Environment}" : Item;

    /// <summary>Names the place and whether a value was supplied, never the value.</summary>
    /// <returns>The request without its value.</returns>
    public override string ToString() => $"SaveRequest {{ Where = {Where}, Named = {Named}, Supplied = {Supplied}, Client = {ClientName} }}";
}

/// <summary>Whether the person saved the value; never the value.</summary>
/// <param name="Decision">Granted once the vault holds the value.</param>
/// <param name="Method">How it was decided.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record SaveReply(AuditDecision Decision, AuditMethod Method, string Reason)
{
    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }

    /// <summary>Where the value was saved, by path, or null when nothing was.</summary>
    public string? Where { get; init; }

    /// <summary>The UUID as hex of the item that holds the value, for the audit line; never sent.</summary>
    internal string? Item { get; init; }

    /// <summary>What settled it where no person did, for the owner's line alone, or null.</summary>
    internal AuditDecider? Decided { get; init; }

    /// <summary>What the person's log says in place of <see cref="Reason"/>, where that tells the program less; never sent.</summary>
    internal LoggedAs? Logged { get; init; }

    /// <summary>Whether the value took the place of one that was there, for the audit line; never sent.</summary>
    internal bool Replaced { get; init; }

    /// <summary>Whether it is another environment's value, which the person chose; never sent.</summary>
    internal bool Reused { get; init; }

    /// <summary>Whether the owner was told how it ended, or refused it themselves; never sent.</summary>
    internal bool IsTold { get; init; }

    /// <summary>For a project's variable, the reference it is found by, with its ID; null otherwise.</summary>
    public string? Reference { get; init; }

    /// <summary>The session that answered.</summary>
    public string? Session { get; init; }
}
