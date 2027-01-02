using System.Text.Json;
using Keypaste.Local;

namespace Keypaste.Core.Audit;

/// <summary>How many lookups of one tool with one decision a summary line folds.</summary>
/// <param name="Tool">The tool, <see cref="AuditTools.List"/> or <see cref="AuditTools.Find"/>, or <see cref="AuditTools.Browser"/> for a page's lookup.</param>
/// <param name="Decision">Whether they named anything.</param>
/// <param name="Count">How many lines.</param>
/// <param name="Shown">How many items those lines showed, an item counted each time it was shown; null when none of them says.</param>
public sealed record AuditFoldCount(string Tool, AuditDecision Decision, int Count, int? Shown = null);

/// <summary>One agent's or one browser pairing's lookups on one UTC day, folded into one line.</summary>
/// <param name="Day">The UTC day, <c>yyyy-MM-dd</c>.</param>
/// <param name="First">The first folded line's timestamp.</param>
/// <param name="Last">The last folded line's timestamp.</param>
/// <param name="Counts">The folded lines by tool and decision.</param>
/// <param name="Sha256">SHA-256 over the folded lines' hashes, each followed by a newline, in file order.</param>
public sealed record AuditSummary(string Day, string First, string Last, IReadOnlyList<AuditFoldCount> Counts, string Sha256);

/// <summary>Whole UTC days removed from the log.</summary>
/// <param name="From">The first removed day, <c>yyyy-MM-dd</c>.</param>
/// <param name="To">The last removed day.</param>
/// <param name="Count">How many requests the removed lines recorded, a summary's folded lookups each counted.</param>
/// <param name="Sha256">SHA-256 over the removed lines' hashes, each followed by a newline, in file order.</param>
public sealed record AuditRemoval(string From, string To, int Count, string Sha256);

/// <summary>Who asked.</summary>
/// <remarks>
/// <paramref name="Name"/> and <paramref name="Version"/> are <b>unauthenticated</b>: any process
/// that can spawn the server can claim any name, so they are audit fields and never authorization
/// inputs (THREATS.md T-3). <paramref name="Label"/> cannot be chosen by whoever connects, but
/// whoever spawns the server does choose it, so it identifies a configuration rather than a caller.
/// </remarks>
/// <param name="Actor">What kind of party it is, which keypaste knows from the request it took and never from the name below.</param>
/// <param name="Name">The client's self-declared name, sanitized and capped.</param>
/// <param name="Version">The client's self-declared version.</param>
/// <param name="Label">The name a human gave this server via <c>--client-label</c>.</param>
public sealed record AuditClient(AuditActor Actor, string? Name, string? Version, string? Label)
{
    /// <summary>The longest client-supplied name, version or label kept.</summary>
    public const int MaximumTextLength = 64;

    /// <summary>An agent that said nothing about itself.</summary>
    public static AuditClient UnnamedAgent { get; } = new(AuditActor.Agent, null, null, null);

    /// <summary>keypaste itself, on a line nobody asked for.</summary>
    public static AuditClient Itself { get; } = new(AuditActor.Keypaste, null, null, null);

    /// <summary>Who asked, as a line records them: each part sanitized and capped, and one that was not said left absent.</summary>
    /// <param name="actor">What kind of party it is.</param>
    /// <param name="name">The client's self-declared name, or null.</param>
    /// <param name="version">The client's self-declared version, or null.</param>
    /// <param name="label">The label its configuration gave it, or null.</param>
    /// <returns>The client.</returns>
    public static AuditClient Of(AuditActor actor, string? name, string? version, string? label) =>
        new(actor, Clean(name), Clean(version), Clean(label));

    private static string? Clean(string? value) =>
        value is null ? null : EntryNameSanitizer.Sanitize(value, MaximumTextLength).Text;
}

/// <summary>What the operating system said of the code signature of the program on the other end of the owner's pipe.</summary>
public enum CallerSignature
{
    /// <summary>The check could not be made or did not finish.</summary>
    Unknown = 0,

    /// <summary>The program carries no signature.</summary>
    NotSigned = 1,

    /// <summary>The program is signed with no signer identity, as macOS signs every program a linker builds for Apple silicon.</summary>
    AdHoc = 2,

    /// <summary>The program carries a signature that does not verify.</summary>
    Invalid = 3,

    /// <summary>The program's signature verifies.</summary>
    Valid = 4,
}

/// <summary>The program on the other end of the owner's pipe, as the operating system names it when the connection is accepted.</summary>
/// <remarks>
/// Recorded, never decided on: a process id can be reused before its path is read, and a process of the
/// same user can inject into or pose as a signed program (THREATS.md T-10).
/// </remarks>
/// <param name="Pid">The connecting process's id, or null when the system did not say.</param>
/// <param name="Path">Its executable, sanitized and capped, or null.</param>
/// <param name="Signature">What its code signature checked out as, or null where the system has no code signing, as on Linux.</param>
/// <param name="Signer">The signer's Windows certificate subject or macOS team ID, sanitized and capped, or null.</param>
public sealed record AuditCaller(int? Pid, string? Path, CallerSignature? Signature, string? Signer)
{
    /// <summary>
    /// For keypaste's own bridge, the program at the other end of its input, which is the AI tool that asks; null when it was not
    /// found or not read, and for every other caller.
    /// </summary>
    public AuditCaller? Asker { get; init; }

    /// <summary>The longest executable path kept.</summary>
    public const int PathLength = DisplayTextSanitizer.MaximumLength;

    /// <summary>The longest signer kept.</summary>
    public const int SignerLength = 1024;

    /// <summary>The caller as a line records it, its path and signer sanitized, on one line and capped.</summary>
    /// <param name="pid">The process id, or null.</param>
    /// <param name="path">Its executable, or null.</param>
    /// <param name="signature">Its signature state, or null where there is no code signing.</param>
    /// <param name="signer">Its signer, or null.</param>
    /// <returns>The caller.</returns>
    public static AuditCaller Of(int? pid, string? path, CallerSignature? signature, string? signer) =>
        new(pid, Clean(path, PathLength), signature, Clean(signer, SignerLength));

    /// <summary>The AI tool at the other end of a bridge's input, read from the system now.</summary>
    /// <param name="peer">Who the bridge found there, or null.</param>
    /// <returns>The tool, with nothing read when nobody was found or the process is gone.</returns>
    public static AuditCaller AskerOf(InputPeer? peer) =>
        peer is not null && RunningProgram.Of(peer) is { } asker
            ? Of(asker.Pid, asker.Path, asker.Signature is { } signature ? StateOf(signature.State) : null, asker.Signature?.Signer)
            : Of(null, null, null, null);

    /// <summary>The state as a line records it.</summary>
    internal static CallerSignature StateOf(SignatureState state) => state switch
    {
        SignatureState.NotSigned => CallerSignature.NotSigned,
        SignatureState.AdHoc => CallerSignature.AdHoc,
        SignatureState.Invalid => CallerSignature.Invalid,
        SignatureState.Valid => CallerSignature.Valid,
        _ => CallerSignature.Unknown,
    };

    private static string? Clean(string? value, int maximumLength) =>
        value is null || DisplayTextSanitizer.Sanitize(value.ReplaceLineEndings(" ").Replace('\t', ' '), maximumLength).Text is not { Length: > 0 } text ? null : text;
}

/// <summary>The arguments a tool was called with, reduced to what is safe to keep.</summary>
/// <remarks>
/// Nothing here is ever a field <em>value</em>: <see cref="Field"/> records which field was asked
/// for, never its contents, and no property on this type can hold a secret.
/// </remarks>
public sealed record AuditArgs
{
    /// <summary>The longest agent-written reason kept verbatim in the log.</summary>
    public const int ReasonExcerptLength = 200;

    /// <summary>The longest <c>entry</c> argument kept.</summary>
    public const int EntryLength = 128;

    /// <summary>The field a browser's line names for a page's list of its logins by name.</summary>
    internal const string BrowserListField = "list";

    /// <summary>A call that takes no arguments, such as <c>list_entry_names</c>.</summary>
    public static AuditArgs None { get; } = new();

    /// <summary>The <c>entry</c> argument as the agent wrote it, sanitized and capped.</summary>
    public string? Entry { get; init; }

    /// <summary>Whether that argument was a handle, a path, or neither.</summary>
    public EntryAddressKind? EntryKind { get; init; }

    /// <summary>The UUID, as hex, of the item the request was decided about, which tells it from another of its name.</summary>
    public string? Item { get; init; }

    /// <summary>Which field was requested, or <c>invalid</c> when it was not one keypaste knows.</summary>
    public string? Field { get; init; }

    /// <summary>The agent whose rules or standing answers the line changed, sanitized and capped, or null on any other line.</summary>
    public string? Agent { get; init; }

    /// <summary>The opening of the agent's stated reason, sanitized and capped.</summary>
    public string? ReasonExcerpt { get; init; }

    /// <summary>The reason's true length, so truncation is visible rather than silent.</summary>
    public int? ReasonLength { get; init; }

    /// <summary>Lowercase hex SHA-256 of the raw reason.</summary>
    /// <remarks>
    /// It carries its weight on a <see cref="AuditMethod.AlwaysAllowed"/> line, where nobody was shown
    /// anything: comparing that hash with the earlier <see cref="AuditMethod.Prompt"/> line's is how
    /// a reason that changed after approval becomes visible (THREATS.md T-12).
    /// </remarks>
    public string? ReasonSha256 { get; init; }

    /// <summary>What a search asked for, each part sanitized and capped, or null for any other request.</summary>
    public AuditQuery? Query { get; init; }

    /// <summary>The project the request was about, and its stage, which <see cref="Entry"/> names as they were called; null for any other request.</summary>
    public AuditPlace? Place { get; init; }

    /// <summary>Which linked set the line belongs to, and the field's place in it, or null for any other request.</summary>
    public AuditSet? Set { get; init; }

    /// <summary>Reduces a search to what the log keeps: each part of its query the agent wrote.</summary>
    /// <param name="query">What the agent searched for.</param>
    /// <returns>The arguments, holding no value.</returns>
    public static AuditArgs ForFind(AccessQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        static string? Prose(string? part) => string.IsNullOrWhiteSpace(part) ? null : EntryNameSanitizer.SanitizeProse(part, EntryLength).Text;

        return new AuditArgs
        {
            Query = new AuditQuery(
                Prose(query.Text),
                Prose(query.Host),
                query.Kind is { } kind ? JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString()) : null,
                string.IsNullOrWhiteSpace(query.RelatedTo) ? null : EntryNameSanitizer.Sanitize(query.RelatedTo, EntryLength).Text,
                string.IsNullOrWhiteSpace(query.Project) ? null : EntryNameSanitizer.Sanitize(query.Project, EntryLength).Text),
            Place = string.IsNullOrWhiteSpace(query.Project) ? null : new AuditPlace(query.Project.Trim(), null),
        };
    }

    /// <summary>Reduces a run request to what the log keeps: the set's group, when it named one, and the reason.</summary>
    /// <param name="group">The set's name (<see cref="EnvProfileNames.SetName"/>), or null for references, whose entries the line lists instead.</param>
    /// <param name="reason">The agent's stated reason, verbatim.</param>
    /// <returns>The arguments, holding no value.</returns>
    public static AuditArgs ForRun(string? group, string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        return new AuditArgs
        {
            Entry = group is null ? null : EntryNameSanitizer.SanitizePath(group, maximumLength: EntryLength).Text,
            EntryKind = group is null ? null : EntryAddressKind.Path,
            ReasonExcerpt = EntryNameSanitizer.SanitizeProse(reason, ReasonExcerptLength).Text,
            ReasonLength = reason.Length,
            ReasonSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(reason))),
        };
    }

    /// <summary>Reduces a credential request to what the log keeps.</summary>
    /// <remarks>
    /// The reason is unbounded text written by the agent whose purpose is to persuade a person, which
    /// makes it the likeliest injection payload in the protocol (THREATS.md T-2), and <c>keypaste
    /// log</c> renders it in a table a human reads. Keeping all three of an excerpt, the true length
    /// and a hash serves that reader without letting the log quietly lie about what was cut.
    /// </remarks>
    public static AuditArgs ForCredentialRequest(string entry, string? field, string reason)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(reason);

        // Prose, so the slashes survive: a reason impersonates nothing.
        var excerpt = EntryNameSanitizer.SanitizeProse(reason, ReasonExcerptLength).Text;

        // Segment-wise, so the separators survive. An audit line whose whole job is to say *which
        // entry* was asked for must not render env/dev/STRIPE_KEY as "env dev STRIPE_KEY".
        var entryText = EntryNameSanitizer.SanitizePath(entry, maximumLength: EntryLength).Text;

        return new AuditArgs
        {
            Entry = entryText,
            EntryKind = EntryHandle.Classify(entry),
            Field = field ?? "invalid",
            ReasonExcerpt = excerpt,
            ReasonLength = reason.Length,
            ReasonSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(reason))),
        };
    }
}

/// <summary>A project and stage a request names. The line keeps their IDs alone, beside the names it already has as text.</summary>
/// <param name="Project">The project's name.</param>
/// <param name="Stage">The stage's name, or null for the whole project.</param>
public sealed record AuditPlace(string Project, string? Stage)
{
    /// <summary>The project's ID, or null while no one project of the open vault has the name.</summary>
    public string? ProjectId { get; init; }

    /// <summary>The stage's ID, or null.</summary>
    public string? StageId { get; init; }

    /// <summary>The place with the IDs a vault's project and stage of these names have now.</summary>
    internal AuditPlace IdentifiedIn(Vault vault)
    {
        var memberships = vault.ReadMemberships();
        return memberships.IdsOf(Project) is [var project]
            ? this with { ProjectId = project, StageId = Stage is not null && memberships.StageIdsOf(project, Stage) is [var stage] ? stage : null }
            : this;
    }

    /// <summary>The same place by the names it has now, or null when it is gone from the vault.</summary>
    internal AuditPlace? NamedIn(Vault vault)
    {
        var places = vault.ReadMemberships().Places;

        if (ProjectId is null || places.Find(places.KeyOf(ProjectId)) is not { IsLive: true } project)
        {
            return null;
        }

        var stage = StageId is null ? null : project.Stages.FirstOrDefault(held => string.Equals(held.Key, places.KeyOf(StageId), StringComparison.Ordinal));
        return StageId is not null && stage is not { IsLive: true } ? null : this with { Project = project.Names[0], Stage = stage?.Names[0] };
    }
}

/// <summary>A line's place in a linked set: one line per field released, or one for a set refused.</summary>
/// <param name="Id">The set's random identifier, which every line of one set shares, or null where the owner gave it none.</param>
/// <param name="Position">The field's place, from 1, or null on the one line of a set refused.</param>
/// <param name="Of">How many fields the set named.</param>
public sealed record AuditSet(string? Id, int? Position, int Of);

/// <summary>The parts of an agent's search, as its line keeps them.</summary>
/// <param name="Text">The text searched for, sanitized as prose and capped, or null.</param>
/// <param name="Host">The host or URL searched for, sanitized as prose and capped, or null.</param>
/// <param name="Kind">The kind searched for, in snake case, or null.</param>
/// <param name="Related">The handle of the item searched around, sanitized and capped, or null.</param>
/// <param name="Project">The project searched within, sanitized and capped, or null.</param>
public sealed record AuditQuery(string? Text, string? Host, string? Kind, string? Related, string? Project = null);

/// <summary>One line of the audit trail: who asked for what, and what keypaste did about it.</summary>
/// <remarks>
/// <b>Never present, at any schema version:</b> a password, user name, URL, notes, the master
/// password, or any entry title read out of the vault. The only entry text recorded is the argument
/// the agent itself supplied.
/// A listing or a search names what it showed by each item's UUID alone, in <see cref="Shown"/>.
/// </remarks>
public sealed record AuditRecord
{
    /// <summary>The schema version, written on every line from the first.</summary>
    /// <remarks>
    /// Version 2 adds <c>prev</c> and <c>hash</c> and redefines <c>seq</c> as a line's position in the
    /// chain rather than a count of what one process wrote. Every release of keypaste wrote version 2,
    /// so a version 1 line is reported as written by something else.
    /// </remarks>
    public const int SchemaVersion = 2;

    /// <summary>The name of the tool that was called.</summary>
    public required string Tool { get; init; }

    /// <summary>Who called it.</summary>
    public required AuditClient Client { get; init; }

    /// <summary>The program on the owner's pipe that asked, or null for a line no connection asked for.</summary>
    public AuditCaller? Caller { get; init; }

    /// <summary>What they asked for.</summary>
    public AuditArgs Args { get; init; } = AuditArgs.None;

    /// <summary>Whether anything was released.</summary>
    public required AuditDecision Decision { get; init; }

    /// <summary>How that was decided.</summary>
    public required AuditMethod Method { get; init; }

    /// <summary>keypaste's own one-line explanation. Trusted text, unlike the agent's reason.</summary>
    public required string Reason { get; init; }

    /// <summary>The globs this server was permitted to name, as configured.</summary>
    /// <remarks>
    /// On every line, including listings: what this server could ever have named cannot be recovered
    /// from a configuration file that has been edited since.
    /// </remarks>
    public IReadOnlyList<string> Exposure { get; init; } = [];

    /// <summary>The unlocked session that answered, or null when the request reached none.</summary>
    public string? Session { get; init; }

    /// <summary>The vault the request named, as <c>VaultIdentity.Key</c>, or null when none was configured.</summary>
    /// <remarks>Absent from lines written before it existed, which a reader counts for no vault in particular.</remarks>
    public string? Vault { get; init; }

    /// <summary>The ID this home's agent rules keep for the vault, or null while the writer knows only its path key.</summary>
    public string? VaultId { get; internal init; }

    /// <summary>
    /// On a released run, the vault that released it when that is not <see cref="Vault"/>, as <c>VaultIdentity.Key</c>; otherwise null.
    /// </summary>
    /// <remarks>Through keypaste 1.0 a folder's <c>.env.keypaste</c> found its project's vault by ID among those unlocked in the app, which could be another than the one asked.</remarks>
    public string? ReleasedFrom { get; init; }

    /// <summary>Where a value a line saved or used came from, such as <c>typed by the person</c>; null on every other line.</summary>
    /// <remarks>It names a source, never the value.</remarks>
    public string? Origin { get; init; }

    /// <summary>On a request for a value, which kind of requester asked: <c>agent</c>, <c>run</c> or <c>hook</c>; null on every other line.</summary>
    /// <remarks>Let it ask again ends a denial for this requester, never for whoever a client name claims to be.</remarks>
    public string? Requester { get; init; }

    /// <summary>On an agent's request for a value, its bridge's label when that names one agent; null otherwise.</summary>
    public string? RequesterLabel { get; init; }

    /// <summary>Each entry a release named or a run asked about, as <c>EntryName.Shown</c> writes it, or null.</summary>
    public IReadOnlyList<string>? Entries { get; init; }

    /// <summary>The ID every line about one request carries, or null on a line no request caused.</summary>
    public string? Request { get; init; }

    /// <summary>What settled the request, or null where <see cref="Method"/> alone says it or nothing did.</summary>
    public AuditDecider? Decided { get; init; }

    /// <summary>The UUID, as hex, of each item a line about several names, each once; null on any other line, whose one item is in <see cref="AuditArgs.Item"/>.</summary>
    public IReadOnlyList<string>? Items { get; init; }

    /// <summary>On a listing or a search that was answered, the items its reply showed; otherwise null.</summary>
    public AuditShown? Shown { get; init; }

    /// <summary>On a listing the bridge asked for only to find which vault holds an item, the items it was sent; the agent was shown none of them. Otherwise null.</summary>
    public AuditShown? Located { get; init; }

    /// <summary>On the second line of a search of several vaults, those of its first line's <see cref="Shown"/> the bridge says the agent's answer names; otherwise null.</summary>
    public AuditShown? Answered { get; init; }

    /// <summary>The command a run started or asked to, one line, at most <see cref="CommandLength"/> characters, or null.</summary>
    /// <remarks>Its full argv is <see cref="CommandSha256"/>, so a tail past the cut is still committed to.</remarks>
    public string? Command { get; init; }

    /// <summary>Lowercase hex SHA-256 of the run's canonical argv, program first, or null.</summary>
    public string? CommandSha256 { get; init; }

    /// <summary>How many seconds the bridge lets a run's command go on, or null on any other line and for a bridge that didn't say.</summary>
    public int? TimeLimitSeconds { get; init; }

    /// <summary>On a checkpoint line, the HMAC-SHA256 its owner wrote over the chain up to it, as lowercase hex; otherwise null.</summary>
    public string? Checkpoint { get; init; }

    /// <summary>On a summary line, the lookups it folds; otherwise null.</summary>
    public AuditSummary? Summary { get; init; }

    /// <summary>On a removal line, the days it removed; otherwise null.</summary>
    public AuditRemoval? Removal { get; init; }

    /// <summary>On a compaction record, its seal as <see cref="AuditCompaction"/> writes it; otherwise null.</summary>
    public string? Compaction { get; init; }

    /// <summary>The longest command head a line keeps.</summary>
    public const int CommandLength = 256;

    /// <summary>The hash a run line commits its whole command to: every item, NUL-terminated, in UTF-8.</summary>
    /// <param name="argv">The program's absolute path, then the command's arguments.</param>
    /// <returns>Lowercase hex SHA-256.</returns>
    public static string HashOf(IEnumerable<string> argv)
    {
        ArgumentNullException.ThrowIfNull(argv);

        var joined = new StringBuilder();

        foreach (var item in argv)
        {
            joined.Append(item).Append('\0');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined.ToString())));
    }
}
