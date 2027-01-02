namespace Keypaste.Messages.Requests;

/// <summary>One variable of an agent's run named by a <c>kp://</c> reference, parsed once when it is made.</summary>
public sealed record RunReference
{
    /// <summary>Makes the variable and parses its reference.</summary>
    /// <param name="name">The variable name the command sees.</param>
    /// <param name="reference">The reference, as the agent wrote it.</param>
    public RunReference(string name, string reference)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Reference = reference ?? throw new ArgumentNullException(nameof(reference));
        Parsed = KpReferences.TryParse(reference, out var parsed, out _) ? parsed : null;
    }

    /// <summary>The variable name the command sees.</summary>
    public string Name { get; }

    /// <summary>The reference, as the agent wrote it: what is sent and shown.</summary>
    public string Reference { get; }

    /// <summary>What <see cref="Reference"/> names, or null when it is not a reference <see cref="KpReferences.TryParse"/> accepts.</summary>
    public KpReference? Parsed { get; }
}

/// <summary>
/// Asks the owner to release approved secrets for a command an agent's bridge will start with them in
/// its environment.
/// </summary>
/// <remarks>
/// The owner runs nothing. The program, command and directory are the bridge's claim, as a runner's
/// are (THREATS.md T-30): they are what the person is shown and what the bridge starts.
/// </remarks>
public sealed record RunRequest
{
    /// <summary>The most variables one run injects.</summary>
    public const int MaximumVariables = 32;

    /// <summary>The most command items one run names.</summary>
    public const int MaximumArguments = 256;

    /// <summary>The longest single command item.</summary>
    public const int MaximumArgumentLength = 4096;

    /// <summary>The program's absolute path, as the bridge resolved it and will start it.</summary>
    public required string Program { get; init; }

    /// <summary>The command as the agent named it: its first item named the program.</summary>
    public required IReadOnlyList<string> Command { get; init; }

    /// <summary>The directory, every link resolved.</summary>
    public required string Directory { get; init; }

    /// <summary>The env project whose set is asked for, or null in reference mode.</summary>
    public string? Project { get; init; }

    /// <summary>The project's profile.</summary>
    public string Profile { get; init; } = EnvProfileNames.Default;

    /// <summary>Only these keys of the set, or null for the whole set.</summary>
    public IReadOnlyList<string>? Keys { get; init; }

    /// <summary>Each variable and its reference, or null in set mode.</summary>
    public IReadOnlyList<RunReference>? References { get; init; }

    /// <summary>The agent's stated reason, verbatim and untrusted (THREATS.md T-2).</summary>
    public required string Reason { get; init; }

    /// <summary>How many seconds its bridge lets the command run before it stops it, or null from a bridge that doesn't say.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>The globs the bridge was configured with.</summary>
    public required IReadOnlyList<string> Exposure { get; init; }

    /// <summary>What the client called itself. Unauthenticated.</summary>
    public string? ClientName { get; init; }

    /// <summary>What version the client claimed. Unauthenticated.</summary>
    public string? ClientVersion { get; init; }

    /// <summary>The bridge's <c>--client-label</c>, raw, as <see cref="CredentialRequest.ClientLabel"/> is.</summary>
    public string? ClientLabel { get; init; }

    /// <summary>Whether the agent's call waits for the person. One that doesn't is told at once that they were asked, and collects the answer by asking again.</summary>
    public bool Waits { get; init; } = true;

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>The owner's answer to a <see cref="RunRequest"/>: the variables, or why none.</summary>
/// <param name="Set">The variables, with values only when its outcome is <see cref="EnvOutcome.Resolved"/>.</param>
/// <param name="Method">How it was decided, as its audit line says.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record RunReply(EnvResolved Set, AuditMethod Method, string Reason)
{
    /// <summary>Each variable's type and what a release of it gives, for the audit line; never sent.</summary>
    internal string? Typed { get; init; }

    /// <summary>The UUID as hex of each item released or asked about, for the audit line; never sent.</summary>
    internal IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>What refused the run where <see cref="Method"/> doesn't say which rule or default did, for the audit line; never sent.</summary>
    internal AuditDecider? Decided { get; init; }

    /// <summary>What the person's log says in place of <see cref="Reason"/>, where that tells the program less; never sent.</summary>
    internal LoggedAs? Logged { get; init; }

    /// <summary>Each entry released or asked about, as <see cref="EntryName.Shown"/> writes it.</summary>
    public IReadOnlyList<string> Entries { get; init; } = [];

    /// <summary>The environment's variables a whole-environment run went without, since agents may not use them.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];

    /// <summary>Whether a whole-environment run went without variables that are not named here, since the program that asks is told no names.</summary>
    public bool LeavesOut { get; init; }

    /// <summary>Whether the program that asks is told no names, so what it is told of the run names no variable.</summary>
    public bool NamesNothing { get; init; }

    /// <summary>The variables released though the item holding them has expired.</summary>
    public IReadOnlyList<string> Expired { get; init; } = [];

    /// <summary>The session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }

    /// <summary>The ID a bridge asks by before it starts the command (<see cref="HandOverRequest"/>); null when nothing was released.</summary>
    public string? HandOver { get; init; }

    /// <summary>What the released values leave through together, without which none is sent; never on the wire.</summary>
    internal IRelease? Release { get; init; }

    /// <summary>What is said and recorded in place of this release once a lock or a reload stopped it, holding none of its values.</summary>
    /// <param name="method">What stopped it.</param>
    /// <param name="reason">keypaste's own words.</param>
    internal RunReply Stopped(AuditMethod method, string reason) =>
        new(EnvResolved.Refused(Set.Project, method == AuditMethod.VaultLocked ? EnvOutcome.Locked : EnvOutcome.ChangedOnDisk, profile: Set.Profile), method, reason)
        {
            Entries = Entries,
            Items = Items,
            Typed = Typed,
            Session = Session,
        };

    /// <summary>A description with every value left out.</summary>
    /// <returns>The outcome and method, never a value.</returns>
    public override string ToString() =>
        $"RunReply {{ Outcome = {Set.Outcome}, Method = {Method}, Variables = {Set.Variables.Count} }}";
}
