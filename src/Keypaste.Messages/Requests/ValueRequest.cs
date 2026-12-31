namespace Keypaste.Messages.Requests;

/// <summary>
/// An agent's request for a value by what it is for: a project's variable in one stage, or a field of an item it names. A value
/// the vault holds is asked for as that field is; one it does not hold is typed by the person and never sent back.
/// </summary>
public sealed record ValueRequest
{
    /// <summary>The project, for a project's variable; empty for an item's field.</summary>
    public string Project { get; init; } = string.Empty;

    /// <summary>With <see cref="Project"/>, the stage.</summary>
    public string Stage { get; init; } = string.Empty;

    /// <summary>With <see cref="Project"/>, the variable's name.</summary>
    public string Variable { get; init; } = string.Empty;

    /// <summary>With <see cref="Project"/>, the variable's ID from its <c>kp://</c> reference, or empty.</summary>
    public string VariableId { get; init; } = string.Empty;

    /// <summary>The item, by its path, for an item's field; empty for a project's variable.</summary>
    public string Item { get; init; } = string.Empty;

    /// <summary>With <see cref="Item"/>, the field: <c>password</c> or a custom field's name.</summary>
    public string Field { get; init; } = string.Empty;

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

    /// <summary>Whether it asks for a project's variable rather than an item's field.</summary>
    public bool ForProject => Project.Length > 0;

    /// <summary>The variable or field asked for.</summary>
    public string Named => ForProject ? Variable : Field;

    /// <summary>Where, as the agent named it: the project and stage, or the item's path.</summary>
    public string Where => ForProject ? $"{Project}/{Stage}" : Item;
}

/// <summary>What became of a request for a value, which the agent is told; never a value the person typed.</summary>
public enum ValueOutcome
{
    /// <summary>Nothing: refused or denied.</summary>
    None = 0,

    /// <summary>A value the vault held, released as a request for that field is.</summary>
    Released = 1,

    /// <summary>The person typed a value and saved it as a field.</summary>
    Saved = 2,

    /// <summary>The person chose another stage's value for this stage, which was saved as this stage's.</summary>
    Reused = 5,
}

/// <summary>The answer to a request for a value.</summary>
/// <param name="Decision">Granted when something was released or saved.</param>
/// <param name="Method">How it was decided.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record ValueReply(AuditDecision Decision, AuditMethod Method, string Reason)
{
    /// <summary>What became of it.</summary>
    public ValueOutcome Outcome { get; init; }

    /// <summary>Whether the process that answered recorded it before replying; a frame without it reads as not recorded.</summary>
    public bool Recorded { get; init; }

    /// <summary>The session that answered.</summary>
    public string? Session { get; init; }

    /// <summary>Where it now lives, as a <c>kp://</c> reference with the variable's ID, once saved or reused; otherwise null.</summary>
    public string? Reference { get; init; }

    /// <summary>The item that holds it, by path, once saved or released; otherwise null.</summary>
    public string? Where { get; init; }

    /// <summary>The UUID as hex of the item that holds it, for the audit line; never sent.</summary>
    internal string? Item { get; init; }

    /// <summary>What refused it where <see cref="Method"/> doesn't say which rule or default did, for the audit line; never sent.</summary>
    internal AuditDecider? Decided { get; init; }

    /// <summary>What the person's log says in place of <see cref="Reason"/>, where that tells the program less; never sent.</summary>
    internal LoggedAs? Logged { get; init; }

    /// <summary>The stored value, only for <see cref="ValueOutcome.Released"/>; never a value the person typed.</summary>
    public string? Value { get; init; }

    /// <summary>The ID a bridge asks by before it gives its agent a released value (<see cref="HandOverRequest"/>); otherwise null.</summary>
    public string? HandOver { get; init; }

    /// <summary>What a released value leaves through, without which it is never sent; never on the wire.</summary>
    internal IRelease? Release { get; init; }

    /// <summary>Names the decision and the outcome, never the value.</summary>
    /// <returns>The words.</returns>
    public override string ToString() => $"{Decision} {Outcome} {Method}";
}
