namespace Keypaste.Messages.Requests;

/// <summary>An agent's credential request, forwarded to whoever can ask a human about it.</summary>
/// <remarks>
/// <b>The exposure travels with the request</b> rather than being configured on the approver, and
/// that is deliberate. The bridge can check a path-shaped entry against its globs before forwarding,
/// but it cannot check a handle, because resolving one needs the vault it does not have. So the
/// approver re-checks after it resolves, using the same globs — otherwise a handle would be a way
/// around the exposure rule (THREATS.md T-4).
/// The program starting the bridge already chooses its arguments (THREATS.md T-3).
/// </remarks>
public sealed record CredentialRequest
{
    /// <summary>The <c>entry</c> argument exactly as the agent wrote it, handle or path.</summary>
    public required string Entry { get; init; }

    /// <summary>Which field, or <c>totp</c> for the item's current TOTP code, already checked against <see cref="CredentialFields.IsRequestable"/>.</summary>
    public required string Field { get; init; }

    /// <summary>The attachment's name when <see cref="Field"/> is <see cref="CredentialFields.Attachment"/>, otherwise null.</summary>
    public string? Attachment { get; init; }

    /// <summary>The agent's stated reason, verbatim and untrusted (THREATS.md T-2).</summary>
    public required string Reason { get; init; }

    /// <summary>The globs the bridge was configured with.</summary>
    public required IReadOnlyList<string> Exposure { get; init; }

    /// <summary>What the client called itself. Unauthenticated, so display and audit only (T-3).</summary>
    public string? ClientName { get; init; }

    /// <summary>What version the client claimed. Same caveat.</summary>
    public string? ClientVersion { get; init; }

    /// <summary>
    /// The name a human gave this bridge with <c>--client-label</c>, raw and exactly as written.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Unlike <see cref="ClientName"/> this cannot be chosen by whoever <em>connects</em> — whoever
    /// spawns the bridge chooses it — which is the entire reason an agent's settings are kept under
    /// this and nothing else (THREATS.md T-3). Null when the operator set none, and a null label gets
    /// the defaults, beneath the settings for every other agent, <c>*</c>.
    /// </para>
    /// <para>
    /// <b>Raw, not sanitized.</b> The operator writes <c>--client-label claude-code</c> in one file
    /// and the vault keeps <c>claude-code</c>'s settings under the same name, and those two strings
    /// have to compare as written. <c>EntryNameSanitizer</c> is lossy, and two distinct labels collapsing into one
    /// identical display string would be a widening. The audit line keeps using the sanitized form,
    /// because that one is for reading.
    /// </para>
    /// </remarks>
    public string? ClientLabel { get; init; }

    /// <summary>Whether the agent's call waits for the person. One that doesn't is told at once that they were asked, and collects the answer by asking again.</summary>
    public bool Waits { get; init; } = true;

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>The approver's answer, and — on exactly one path — the field value itself.</summary>
/// <remarks>
/// <para>
/// <b><see cref="ToString"/> is overridden, and that is not cosmetic.</b> A positional or default
/// record prints every member, so one interpolated string in a log line, an exception message or a
/// debugger-friendly trace would put a live credential somewhere it can never be taken back from.
/// The override is the only thing standing between that and a stray <c>$"{reply}"</c>.
/// </para>
/// <para>
/// <see cref="Value"/> is a <see cref="string"/> because it crossed a process boundary as bytes and
/// there is nowhere else for it to land. It cannot be zeroed. docs/security-model.md says so rather than
/// implying otherwise.
/// </para>
/// </remarks>
public sealed record CredentialReply
{
    /// <summary>Whether anything was released.</summary>
    public required AuditDecision Decision { get; init; }

    /// <summary>How the decision was reached, as its audit line says.</summary>
    public required AuditMethod Method { get; init; }

    /// <summary>keypaste's own one-line explanation. Trusted text, unlike the agent's reason.</summary>
    public required string Reason { get; init; }

    /// <summary>The entry the request resolved to, sanitized, or null when it resolved to none.</summary>
    public string? Entry { get; init; }

    /// <summary>The UUID, as hex, of the one item the reply is about, which its audit line names; never on the wire.</summary>
    /// <remarks>Null when the request reached no single item, as a picker nobody picked from has not.</remarks>
    internal string? Item { get; init; }

    /// <summary>How many seconds a released TOTP code has left in its period; zero for any other field.</summary>
    public int CodeSeconds { get; init; }

    /// <summary>The released field value. Present only when <see cref="Decision"/> is granted.</summary>
    public string? Value { get; init; }

    /// <summary>The session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }

    /// <summary>Whether this answers a request for an attachment, whose reply may carry <c>EntryAttachment.MaximumSize</c> bytes; never sent.</summary>
    internal bool ForAttachment { get; init; }

    /// <summary>The field's type and what a release of it gives, such as <c>one-time code: current code only</c>, for the audit line; never sent.</summary>
    internal string? Typed { get; init; }

    /// <summary>What settled the request where <see cref="Method"/> doesn't say which rule or default did, for the audit line; never sent.</summary>
    internal AuditDecider? Decided { get; init; }

    /// <summary>What the person's log says in place of <see cref="Reason"/>, where that tells the program less; never sent.</summary>
    internal LoggedAs? Logged { get; init; }

    /// <summary>The ID a bridge asks by before it gives its agent the value (<see cref="HandOverRequest"/>); null when none was granted.</summary>
    public string? HandOver { get; init; }

    /// <summary>What a granted value leaves through, without which it is never sent; never on the wire.</summary>
    internal IRelease? Release { get; init; }

    /// <summary>Whether it was refused since an item outside projects that the agent sees has no such field it sees, which a hidden private key reads as too; never on the wire.</summary>
    internal bool LacksField { get; init; }

    /// <summary>What refuses it by the settings of now, asked at each step it takes until its agent has it; null where nothing does.</summary>
    internal Func<LoggedAs?>? Stops { get; init; }

    /// <summary>A description with the credential left out.</summary>
    /// <returns>The decision and method, and never the value.</returns>
    public override string ToString() =>
        $"CredentialReply {{ Decision = {Decision}, Method = {Method}, Value = {(Value is null ? "none" : "<redacted>")} }}";
}
