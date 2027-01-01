using System.Globalization;

namespace Keypaste.Messages.Requests;

/// <summary>One field of a linked set as the agent named it: an item, by handle or path, and one field of it.</summary>
/// <param name="Entry">The <c>entry</c> argument exactly as the agent wrote it.</param>
/// <param name="Field">The field, as <see cref="CredentialRequest.Field"/> takes it; never an attachment.</param>
public sealed record SetItem(string Entry, string Field);

/// <summary>
/// An agent's request for a linked set: fields of one item it may see, its anchor, and of the items <c>find_access</c> links to it,
/// which the person allows once or denies whole (docs/security-model.md law 2).
/// </summary>
/// <remarks>The exposure travels with the request, as <see cref="CredentialRequest"/>'s does, so the owner re-checks every item after it resolves it.</remarks>
public sealed record SetRequest
{
    /// <summary>The fields asked for, the anchor's first.</summary>
    public required IReadOnlyList<SetItem> Items { get; init; }

    /// <summary>The agent's stated reason, verbatim and untrusted (THREATS.md T-2).</summary>
    public required string Reason { get; init; }

    /// <summary>The globs the bridge was configured with.</summary>
    public required IReadOnlyList<string> Exposure { get; init; }

    /// <summary>What the client called itself. Unauthenticated, so display and audit only (T-3).</summary>
    public string? ClientName { get; init; }

    /// <summary>What version the client claimed. Same caveat.</summary>
    public string? ClientVersion { get; init; }

    /// <summary>The bridge's <c>--client-label</c>, raw, as <see cref="CredentialRequest.ClientLabel"/> is.</summary>
    public string? ClientLabel { get; init; }

    /// <summary>Whether the agent's call waits for the person. One that doesn't is told at once that they were asked, and collects the answer by asking again.</summary>
    public bool Waits { get; init; } = true;

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Finds the first argument a set breaks the rules with.</summary>
    /// <param name="items">The fields asked for, the anchor's first.</param>
    /// <param name="reason">The agent's reason.</param>
    /// <returns>The argument and its rule, or null when the set is well formed.</returns>
    public static CredentialRequestProblem? Check(IReadOnlyList<SetItem> items, string reason)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(reason);

        if (items.Count is < SetRequestRules.MinimumFields or > SetRequestRules.MaximumFields)
        {
            return new("items", string.Create(CultureInfo.InvariantCulture, $"must name {SetRequestRules.MinimumFields} to {SetRequestRules.MaximumFields} fields"));
        }

        foreach (var item in items)
        {
            if (string.Equals(item.Field, CredentialFields.Attachment, StringComparison.Ordinal))
            {
                return new("field", "must not be an attachment; ask for one by itself");
            }

            if (CredentialRequestRules.Check(item.Entry, item.Field, null, reason) is { } problem)
            {
                return problem;
            }
        }

        if (items.Distinct().Count() != items.Count)
        {
            return new("items", "must name each field once");
        }

        return null;
    }
}

/// <summary>One field a linked set released, in the place the request named it.</summary>
/// <remarks><see cref="ToString"/> leaves the value out, for the reason <see cref="CredentialReply"/>'s does.</remarks>
public sealed record SetField
{
    /// <summary>The item, sanitized as every prompt shows it.</summary>
    public required string Entry { get; init; }

    /// <summary>The field, as the request named it.</summary>
    public required string Field { get; init; }

    /// <summary>The released value.</summary>
    public required string Value { get; init; }

    /// <summary>How many seconds a released TOTP code has left in its period; zero for any other field.</summary>
    public int CodeSeconds { get; init; }

    /// <summary>The item's UUID as hex, which its audit line names; never on the wire.</summary>
    internal string? Item { get; init; }

    /// <summary>The field's type and what its release gives, for its audit line; never sent.</summary>
    internal string? Typed { get; init; }

    /// <summary>A description with the value left out.</summary>
    /// <returns>The item and field, never the value.</returns>
    public override string ToString() => $"SetField {{ Entry = {Entry}, Field = {Field}, Value = <redacted> }}";
}

/// <summary>The owner's answer to a <see cref="SetRequest"/>: every field, or none and why.</summary>
public sealed record SetReply
{
    /// <summary>Whether the set was released.</summary>
    public required AuditDecision Decision { get; init; }

    /// <summary>How the decision was reached, as its audit lines say.</summary>
    public required AuditMethod Method { get; init; }

    /// <summary>keypaste's own one-line explanation. Trusted text.</summary>
    public required string Reason { get; init; }

    /// <summary>Each field released, in the order asked; empty unless <see cref="Decision"/> is granted.</summary>
    public IReadOnlyList<SetField> Fields { get; init; } = [];

    /// <summary>Each item the owner resolved, as every prompt shows it, for a refusal's line; never on the wire.</summary>
    internal IReadOnlyList<string> Entries { get; init; } = [];

    /// <summary>The UUID as hex of each item the owner resolved, for a refusal's line; never on the wire.</summary>
    internal IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>What refused the set where <see cref="Method"/> doesn't say which rule or default did, for its line; never sent.</summary>
    internal AuditDecider? Decided { get; init; }

    /// <summary>What the person's log says in place of <see cref="Reason"/>, where that tells the program less; never sent.</summary>
    internal LoggedAs? Logged { get; init; }

    /// <summary>The session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }

    /// <summary>The ID a bridge asks by before it gives its agent any of the values (<see cref="HandOverRequest"/>); null when none was granted.</summary>
    public string? HandOver { get; init; }

    /// <summary>What the granted values leave through together, without which none is sent; never on the wire.</summary>
    internal IRelease? Release { get; init; }

    /// <summary>What refuses it by the settings of now, asked at each step it takes until its agent has it; null where nothing does.</summary>
    internal Func<LoggedAs?>? Stops { get; init; }

    /// <summary>A description with every value left out.</summary>
    /// <returns>The decision, method and how many fields, never a value.</returns>
    public override string ToString() => $"SetReply {{ Decision = {Decision}, Method = {Method}, Fields = {Fields.Count} }}";
}
