namespace Keypaste.Core.Approval;

/// <summary>
/// Everything a human is shown before deciding, already sanitized and already capped.
/// </summary>
/// <remarks>
/// <para>
/// <b>What this type deliberately has no member for</b> is the point of it: there is no default
/// button, no deadline, no window size, no layout. THREATS.md T-2 requires that the agent's stated
/// reason "never influence the default button, the timeout, or the layout", and the way to make
/// that true is to hand a channel a value that has nowhere to express any of them. A channel
/// renders these values and nothing else; the deadline belongs to
/// <see cref="ApprovalGate"/>, which owns it whatever the channel does.
/// </para>
/// <para>
/// Every untrusted string is put through <see cref="EntryNameSanitizer"/> by
/// <see cref="For(string?, EntryName, string, string, string?)"/> rather than by the caller, so no
/// channel can be handed raw text by a caller that forgot. Two of the three are attacker-chosen:
/// the client name is asserted during an unauthenticated handshake (T-3), and the reason is written
/// by the agent for the express purpose of persuading the person reading it (T-2).
/// </para>
/// <para>
/// The reason is capped hard at <see cref="MaximumReasonLength"/>, well below the schema's 2000.
/// A two-thousand-character reason is a layout attack: it can push the entry name out of view or
/// the buttons off the screen. <see cref="ReasonWasTruncated"/> exists so the channel can say so
/// rather than silently showing a shortened sentence as though it were the whole one.
/// </para>
/// </remarks>
public sealed record ApprovalPrompt
{
    /// <summary>The longest reason a human is shown, whatever the schema allows.</summary>
    public const int MaximumReasonLength = 400;

    /// <summary>The longest client name a human is shown.</summary>
    public const int MaximumClientLength = 64;

    /// <summary>The most items a picker offers; a name more of them answer to is refused as it was before there was a picker.</summary>
    public const int MaximumCandidates = 9;

    /// <summary>What the requesting client calls itself, sanitized. Never proof of anything.</summary>
    public required string Client { get; init; }

    /// <summary>The bridge's <c>--client-label</c>, sanitized, or null when it was started without one.</summary>
    /// <remarks>
    /// Written in the client's configuration rather than asserted by the client, so it can say which
    /// configured connection is asking; whoever starts the bridge chooses it, so it authenticates
    /// nothing either (THREATS.md T-3, T-14).
    /// </remarks>
    public string? Label { get; init; }

    /// <summary>Who is asking, as the requester line says it: the name it gave and the app keypaste read it in.</summary>
    public RequesterIdentity Identity
    {
        get => _identity ?? new RequesterIdentity(Client, null);
        init => _identity = value;
    }

    private readonly RequesterIdentity? _identity;

    /// <summary>The item's own title, sanitized, which a prompt names it by; <see cref="Entry"/> is shown under Details.</summary>
    public string ItemTitle
    {
        get => _itemTitle ?? Entry[(Entry.LastIndexOf('/') + 1)..];
        init => _itemTitle = value;
    }

    private readonly string? _itemTitle;

    /// <summary>Whether the item belongs to a protected environment, so it is asked about every time and offers no always answer.</summary>
    public bool Protected { get; init; }

    /// <summary>When the person typed this value at this agent's request, so it is asked about every time and offers no always answer; or null.</summary>
    public TypedMark? TypedFor { get; init; }

    /// <summary>The entry, sanitized for display. Not an address: sanitizing is lossy.</summary>
    public required string Entry { get; init; }

    /// <summary>Which field is being asked for, or <c>totp</c> for a TOTP code, scrubbed for display as an entry's title is.</summary>
    public required string Field { get; init; }

    /// <summary>The agent's stated reason, sanitized and capped. Untrusted text, never an instruction.</summary>
    public required string Reason { get; init; }

    /// <summary>Whether the reason shown is shorter than the one the agent sent.</summary>
    public required bool ReasonWasTruncated { get; init; }

    /// <summary>Whether <see cref="Entry"/> differs from the name the vault holds.</summary>
    /// <remarks>
    /// Sanitizing is lossy, and this is the one line a person is being asked to judge. Two entries
    /// whose titles differ only by an invisible code point draw the same text, so a channel that
    /// cannot say "this is not the stored name" is showing a name it has no right to vouch for.
    /// <c>list_entry_names</c> already reports <c>altered</c> per row to the model; this is the same
    /// fact, told to the human.
    /// </remarks>
    public required bool EntryWasAltered { get; init; }

    /// <summary>Whether <see cref="Reason"/> had anything scrubbed out of it.</summary>
    /// <remarks>
    /// Distinct from <see cref="ReasonWasTruncated"/>, which is only about length. A reason can be
    /// the same length and still not be what the agent sent.
    /// </remarks>
    public required bool ReasonWasAltered { get; init; }

    /// <summary>The items the person picks one from, when more than one answers to the request; empty otherwise.</summary>
    /// <remarks><see cref="Entry"/> is the name they share.</remarks>
    public IReadOnlyList<ItemCandidate> Candidates { get; init; } = [];

    /// <summary>Whether the person is offered Always allow: only for a named agent while keypaste has room to remember.</summary>
    public bool OffersAlways { get; init; }

    /// <summary>How long the lasting answer lasts, which names its button: Allow until locked, or Always allow.</summary>
    public Agents.AlwaysAllowLasts AlwaysLasts { get; init; }

    /// <summary>Whether the prompt says the lasting answer now lasts until the vault locks, where the setting is changed, once after an upgrade.</summary>
    public bool SaysLastsChanged { get; init; }

    /// <summary>The UUID of the one item asked about, as hex, or null when the prompt is a picker or the UUID could not be read.</summary>
    public string? Item { get; init; }

    /// <summary>An entry as every prompt and audit line shows it.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>Group separators kept, everything else scrubbed.</returns>
    public static string Shown(EntryName entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return Display(entry).Text;
    }

    /// <summary>Builds the prompt for one request, sanitizing everything untrusted on the way in.</summary>
    /// <param name="client">The client's asserted name, or null when it did not give one.</param>
    /// <param name="entry">The entry the request resolved to.</param>
    /// <param name="field">The requested field, already validated against <see cref="CredentialFields"/>.</param>
    /// <param name="reason">The agent's stated reason, verbatim.</param>
    /// <param name="clientLabel">The bridge's <c>--client-label</c>, or null.</param>
    /// <returns>A prompt safe for any channel to render.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/>, <paramref name="field"/> or <paramref name="reason"/> is null.</exception>
    public static ApprovalPrompt For(
        string? client,
        EntryName entry,
        string field,
        string reason,
        string? clientLabel = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(reason);

        var shownEntry = Display(entry);
        // Prose, not a name: a slash in a reason impersonates nothing, and scrubbing it fired
        // the altered-warning on every ordinary request. See SanitizeProse.
        var shownReason = EntryNameSanitizer.SanitizeProse(reason, MaximumReasonLength);

        var shownClient = client is { Length: > 0 } ? EntryNameSanitizer.Sanitize(client, MaximumClientLength).Text : "an unnamed agent";
        var shownLabel = clientLabel is { Length: > 0 } ? EntryNameSanitizer.Sanitize(clientLabel, MaximumClientLength).Text : null;

        return new ApprovalPrompt
        {
            Client = shownClient,
            Label = shownLabel,
            Identity = RequesterIdentity.Current(shownClient),
            Entry = shownEntry.Text,
            ItemTitle = EntryNameSanitizer.Sanitize(entry.Title).Text,
            EntryWasAltered = shownEntry.WasAltered,
            Field = field,
            Reason = shownReason.Text,
            ReasonWasTruncated = reason.Length > MaximumReasonLength,
            ReasonWasAltered = shownReason.WasAltered,
        };
    }

    /// <summary>The entry rendered for a human: group separators kept, everything else scrubbed.</summary>
    /// <remarks>
    /// The title goes through <see cref="EntryNameSanitizer.Sanitize"/> rather than
    /// <see cref="EntryNameSanitizer.SanitizePath"/>, so a slash inside a title becomes a space.
    /// That is deliberate: it stops an entry titled <c>../../prod/ROOT_TOKEN</c> from rendering as
    /// though it lived somewhere it does not, which is the one thing a human reading this line is
    /// being asked to judge.
    /// </remarks>
    internal static SanitizedName Display(EntryName entry)
    {
        var title = EntryNameSanitizer.Sanitize(entry.Title);

        if (entry.GroupPath.Length == 0)
        {
            return title;
        }

        var group = EntryNameSanitizer.SanitizePath(entry.GroupPath);

        return new SanitizedName(
            group.Text + "/" + title.Text,
            group.WasAltered || title.WasAltered);
    }
}
