using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Keypaste.Core.Audit;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

using static Keypaste.Core.Ipc.ApproverWire;

namespace Keypaste.Core.Ipc;

/// <summary>
/// Turns approver messages into bytes and back, and refuses anything it does not recognise.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ApproverJsonContext"/>'s generated serializer to write and <see cref="JsonDocument"/>
/// to read, never reflection-based serialization, which trips IL2026 and IL3050 under the trim and
/// AOT analyzers this repository builds with. Reading stays on the document
/// because a frame is read by rules the serializer does not express: a member sent as null is
/// refused where its absence is accepted, a mistyped optional member reads as absent, a null array
/// element is refused, and a property named twice anywhere in the frame refuses it.
/// </para>
/// <para>
/// <b>Every read is a <c>Try</c>.</b> A malformed frame is a refusal, never an exception: the peer
/// on the other end of this pipe is a process, and the approver holds the unlocked vault, so a
/// parse failure must cost that connection and nothing more (SECURITY.md law 7).
/// </para>
/// <para>
/// <b>One transport is not one seam.</b> Nothing may fuse the listing path and
/// the credential path. That still holds: they are different message kinds with different handlers,
/// and among the replies only <see cref="CredentialReply"/> and the env replies have anywhere to put a
/// secret. Among the requests only <see cref="EditRequest"/> carries one, the new value a terminal
/// writes, inbound to the holder. Sharing a pipe does not fuse them; sharing an interface
/// would have.
/// </para>
/// </remarks>
public static partial class ApproverProtocol
{
    /// <summary>Stands in for a reply whose own envelope will not fit a frame.</summary>
    /// <remarks>
    /// Only reachable through a <see cref="NamesReply.Reason"/> longer than a frame, which nothing
    /// in this repository writes. It exists so that case has an answer that is a message rather than
    /// an exception.
    /// </remarks>
    internal const string Undersized = "the reply did not fit one message";

    /// <summary>Stands in for a refusal whose own explanation will not fit a frame.</summary>
    /// <remarks>
    /// Reachable through <c>ApproverHandler</c>'s glob failure, which interpolates an
    /// operator-supplied parse error into its reason with no cap of its own. The refusal keeps its
    /// method and loses only the detail: nothing was authorized on that path, so it must not borrow
    /// <see cref="UndeliverableReason"/>'s sentence.
    /// </remarks>
    internal const string Oversized = "the reason for this refusal did not fit one message";

    /// <summary>What the log and the bridge are told when an authorized release will not fit.</summary>
    /// <param name="authority">The method the release was granted under.</param>
    /// <returns>keypaste's own words, naming which authority allowed it.</returns>
    /// <remarks>
    /// Selected by the authority rather than written once, because a release an Allow rule authorized
    /// must never be recorded as a human act (THREATS.md T-16). Naming the authority on a denied line
    /// is meaningful only where a denial follows an authorization, as it does here.
    /// </remarks>
    internal static string UndeliverableReason(AuditMethod authority) => authority switch
    {
        AuditMethod.Prompt => "a person approved this release and it was too large to send in one reply",
        AuditMethod.Allowed => "the person's Allow rule for this field authorized this release and it was too large to send in one reply",
        _ => "this release was authorized and it was too large to send in one reply",
    };

    /// <summary>Encodes a request for entry names.</summary>
    /// <param name="request">What to ask for.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(NamesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new NamesRequestFrame(request), Wire.NamesRequestFrame);
    }

    /// <summary>Encodes a request to attach to a vault's session.</summary>
    /// <param name="request">The vault to attach to.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(AttachRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new AttachRequestFrame(request), Wire.AttachRequestFrame);
    }

    /// <summary>Encodes the answer to an attach request.</summary>
    /// <param name="reply">The session, or why there is none.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    public static byte[] Encode(AttachReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new AttachReplyFrame(reply), Wire.AttachReplyFrame);
    }

    /// <summary>Encodes a credential request.</summary>
    /// <param name="request">What to ask for.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(CredentialRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new CredentialRequestFrame(request), Wire.CredentialRequestFrame);
    }

    /// <summary>Encodes a reply carrying entry names, bounded to what one frame can carry.</summary>
    /// <param name="reply">The names, or the reason there are none.</param>
    /// <returns>The frame's bytes, without a delimiter. Never over <see cref="MessageFramer.MaximumPayloadBytes"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// <b>This method is total: no reply, however large, can produce a frame the framer will
    /// refuse.</b> That refusal is correct where it is — a truncated frame is a message that says
    /// something other than what was sent — but it reaches
    /// <see cref="ApproverListener"/>'s outermost <c>catch</c>, which ends the connection.
    /// So an ordinary thousand-entry vault could cost a person the
    /// approval they had already given, and the agent was told only that something went wrong.
    /// </para>
    /// <para>
    /// <b>The bound is bytes, and it is measured here because only here knows what a name costs.</b>
    /// The default encoder escapes every non-ASCII UTF-16 code unit to <c>\uXXXX</c>, so one astral
    /// rune is twelve bytes on the wire and a hundred short names can overflow where a thousand long
    /// ones would not. Any count outside the serializer that writes the frame reimplements that
    /// escaping policy, and the day the two disagree by one byte the connection dies again.
    /// </para>
    /// <para>
    /// Names are dropped from the end and dropped whole. Shortening one would hand the bridge a
    /// string that is not the vault's, and could collapse two entries into one row;
    /// <see cref="Approval.IEntryNameLister"/> leaves altering names to whoever renders them.
    /// </para>
    /// </remarks>
    public static byte[] Encode(NamesReply reply) => WriteNames(Fitted(reply));

    /// <summary>A reply carrying entry names exactly as <see cref="Encode(NamesReply)"/> sends it.</summary>
    /// <param name="reply">The names, or the reason there are none.</param>
    /// <returns>The names that fit one frame, complete only when nothing was dropped, or the <see cref="Undersized"/> stand-in.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    /// <remarks>
    /// The reply is measured as written, its session and <c>recorded</c> included, so whoever records
    /// a listing asks with the reply it will send and counts the names that cross the pipe. Every
    /// stand-in keeps those two members.
    /// </remarks>
    public static NamesReply Fitted(NamesReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        var kept = Fit(WriteNames(reply with { Names = [], Complete = false }).Length, NameRow.Of(reply.Names), Wire.NameRow);
        var fitted = kept == reply.Names.Count ? reply : reply with { Names = [.. reply.Names.Take(kept)], Complete = false };

        // Belt and braces. Everything above says this cannot happen; this is what stops an error in
        // that reasoning costing a connection rather than a listing (law 7).
        return WriteNames(fitted).Length <= MessageFramer.MaximumPayloadBytes
            ? fitted
            : reply with { Names = [], Reason = Undersized, Complete = false };
    }

    /// <summary>How many of a reply's rows fit one frame beside its envelope.</summary>
    /// <remarks>
    /// Counted before the frame is written, because a row once written cannot be taken back. The
    /// envelope is measured with no rows and the <c>false</c> spelling of <c>complete</c>, the longer
    /// of the two and the only one a truncated reply carries, so a reply that turns out to be complete
    /// is a byte under its own budget rather than a byte over. Each row is then measured on its own,
    /// which is exact because default encoding is context-free: an object encodes to identical bytes
    /// standalone and nested in an array.
    /// </remarks>
    private static int Fit<T>(int envelope, IEnumerable<T> rows, JsonTypeInfo<T> row)
    {
        var budget = MessageFramer.MaximumPayloadBytes - envelope;
        var used = 0;
        var kept = 0;

        foreach (var item in rows)
        {
            var cost = JsonSerializer.SerializeToUtf8Bytes(item, row).Length + (kept == 0 ? 0 : 1);

            if (used + cost > budget)
            {
                break;
            }

            used += cost;
            kept++;
        }

        return kept;
    }

    private static byte[] WriteNames(NamesReply reply) =>
        JsonSerializer.SerializeToUtf8Bytes(new NamesReplyFrame(reply), Wire.NamesReplyFrame);

    /// <summary>Encodes a reply to a credential request, bounded to what one frame can carry.</summary>
    /// <param name="reply">The decision, and the value on the one path that has one.</param>
    /// <returns>The frame's bytes, without a delimiter. Never over <see cref="MessageFramer.MaximumPayloadBytes"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// <b>This method is total</b>, for the reason <see cref="Encode(NamesReply)"/> gives and one
    /// more: <c>notes</c> is a releasable field and a KDBX note has no length limit, so a
    /// <em>granted</em> reply could exceed a frame. The write then threw,
    /// <see cref="ApproverListener"/>'s outermost <c>catch</c> ended the connection — after a person had approved the release,
    /// which the agent was then told had gone wrong.
    /// </para>
    /// <para>
    /// <b>A credential is refused whole, never trimmed.</b> A shortened secret is not a shorter
    /// secret, it is a different one, and a prefix of a live credential on the wire is most of what
    /// this bound exists to prevent. The substitute is built from scratch and has no value member at
    /// all, so no part of one can survive into it.
    /// </para>
    /// <para>
    /// <b>The substitution reads the original decision.</b> A refusal that was already a refusal —
    /// the reachable case is an uncapped glob error — keeps its own method and loses only its
    /// detail, because nothing was authorized there and borrowing
    /// <see cref="UndeliverableReason"/>'s sentence would put one untrue record in place of another.
    /// </para>
    /// </remarks>
    public static byte[] Encode(CredentialReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        var frame = WriteCredential(reply);

        if (frame.Length <= PayloadBound(reply))
        {
            return frame;
        }

        CryptographicOperations.ZeroMemory(frame);
        var refusal = WriteCredential(Bounded(reply, reply.Entry));

        // Belt and braces: the entry is capped by EntryNameSanitizer long before it gets here, and
        // this stops an error in that reasoning costing a connection (law 7).
        return refusal.Length <= MessageFramer.MaximumPayloadBytes
            ? refusal
            : WriteCredential(Bounded(reply, entry: null));
    }

    /// <summary>Whether a reply would reach the peer as itself, rather than as a refusal.</summary>
    /// <param name="reply">The reply as it will be sent, its session and <c>recorded</c> included, because the whole frame is measured.</param>
    /// <returns><see langword="true"/> when it fits one frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    /// <remarks>
    /// The same question <see cref="Encode(CredentialReply)"/> asks, through the same writer and the
    /// same budget, so the two cannot answer it differently. The encoder needs it because the method
    /// must be total for any input; <c>ApproverHandler</c> needs it because it narrates a release to
    /// the operator's terminal before the reply has left the process, and that line is the only
    /// record the approver produces itself.
    /// </remarks>
    internal static bool Fits(CredentialReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return Measured(WriteCredential(reply)) <= PayloadBound(reply);
    }

    /// <summary>The bound a credential reply is written under: an attachment's, or one frame.</summary>
    private static int PayloadBound(CredentialReply reply) =>
        reply.ForAttachment ? MaximumAttachmentReplyFrameBytes - 1 : MessageFramer.MaximumPayloadBytes;

    /// <summary>Whether <see cref="Encode(EnvReply)"/> would send this reply as it is.</summary>
    /// <param name="reply">The reply the owner is about to record and return.</param>
    /// <returns><see langword="true"/> when it fits one env reply's frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    /// <remarks>Asked before a release is audited or recorded, so neither claims values the runner never received.</remarks>
    internal static bool Fits(EnvReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return Measured(WriteEnv(reply)) <= MaximumEnvReplyPayloadBytes;
    }

    /// <summary>Whether <see cref="Encode(RunReply)"/> would send this reply as it is.</summary>
    /// <param name="reply">The reply as it will be sent, its session and <c>recorded</c> included, because the whole frame is measured.</param>
    /// <returns><see langword="true"/> when it fits one frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    internal static bool Fits(RunReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return Measured(WriteRun(reply)) <= MessageFramer.MaximumPayloadBytes;
    }

    private static CredentialReply Bounded(CredentialReply reply, string? entry) =>
        reply.Decision == AuditDecision.Granted
            ? new CredentialReply
            {
                Decision = AuditDecision.Denied,
                Method = AuditMethod.Undeliverable,
                Reason = UndeliverableReason(reply.Method),
                Entry = entry,
                Session = reply.Session,
                Recorded = reply.Recorded,
            }
            : new CredentialReply
            {
                Decision = AuditDecision.Denied,
                Method = reply.Method,
                Reason = Oversized,
                Entry = entry,
                Session = reply.Session,
                Recorded = reply.Recorded,
            };

    /// <summary>One of the protocol's <c>TryDecode</c> overloads.</summary>
    internal delegate bool FrameDecoder<T>(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out T? decoded)
        where T : class;

    /// <summary>A frame received from the peer, decoded and then zeroed, because a frame may carry a value.</summary>
    internal static T? Decoded<T>(byte[]? frame, FrameDecoder<T> decode)
        where T : class
    {
        try
        {
            return frame is not null && decode(frame, out var decoded) ? decoded : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(frame);
        }
    }

    /// <summary>The length of a frame written only to be measured, which is zeroed because it may carry a released value.</summary>
    private static int Measured(byte[] frame)
    {
        CryptographicOperations.ZeroMemory(frame);
        return frame.Length;
    }

    private static byte[] WriteCredential(CredentialReply reply) =>
        JsonSerializer.SerializeToUtf8Bytes(new CredentialReplyFrame(reply), Wire.CredentialReplyFrame);

    /// <summary>A request's folder and file: both or neither, the folder bounded as a prompt shows it, the file decoded within <see cref="MaximumSealedFileBytes"/>.</summary>
    private static bool TrySealedFile(JsonElement root, out string? folder, out byte[]? file)
    {
        folder = null;
        file = null;

        if (!TryOptionalString(root, "folder", out folder) || !TryOptionalString(root, "sealed_file", out var encoded) || (folder is null) != (encoded is null))
        {
            return false;
        }

        if (encoded is null)
        {
            return true;
        }

        return folder!.Length is > 0 and <= EnvRequestRules.MaximumDirectoryLength && TryFile(root, "sealed_file", out file);
    }

    /// <summary>A folder's file as a request may carry it, decoded within <see cref="MaximumSealedFileBytes"/>, or null when it carries none.</summary>
    private static bool TryFile(JsonElement root, string name, out byte[]? file)
    {
        file = null;

        if (!TryOptionalString(root, name, out var encoded))
        {
            return false;
        }

        if (encoded is null)
        {
            return true;
        }

        var bytes = new byte[MaximumSealedFileBytes];

        if (!Convert.TryFromBase64String(encoded, bytes, out var length))
        {
            return false;
        }

        file = bytes[..length];
        return true;
    }

    /// <summary>Encodes a request for a project's env set.</summary>
    /// <param name="request">What to ask for.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(EnvRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new EnvRequestFrame(request), Wire.EnvRequestFrame);
    }

    /// <summary>Encodes the answer to an env request, bounded to one env reply's frame.</summary>
    /// <param name="reply">The set, or why none of it.</param>
    /// <returns>The frame's bytes. Never over <see cref="MaximumEnvReplyPayloadBytes"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    /// <remarks>
    /// A set that will not fit is refused whole as <see cref="EnvOutcome.TooLarge"/>, never trimmed:
    /// a child started with part of its set runs with the wrong credentials.
    /// </remarks>
    public static byte[] Encode(EnvReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        var frame = WriteEnv(reply);

        if (frame.Length <= MaximumEnvReplyPayloadBytes)
        {
            return frame;
        }

        CryptographicOperations.ZeroMemory(frame);
        var tooLarge = EnvResolved.Refused(reply.Set.Project, EnvOutcome.TooLarge, profile: reply.Set.Profile);
        var refusal = WriteEnv(new EnvReply(tooLarge, tooLarge.Refusal));

        return refusal.Length <= MaximumEnvReplyPayloadBytes
            ? refusal
            : WriteEnv(new EnvReply(EnvResolved.Refused(string.Empty, EnvOutcome.TooLarge), Oversized));
    }

    private static byte[] WriteEnv(EnvReply reply) =>
        JsonSerializer.SerializeToUtf8Bytes(new EnvReplyFrame(reply), Wire.EnvReplyFrame);

    /// <summary>Which kind of message a frame is, without committing to parsing it.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <returns>The kind, or <see cref="ApproverMessageKind.Unknown"/> for anything unrecognised.</returns>
    public static ApproverMessageKind KindOf(ReadOnlySpan<byte> frame)
    {
        if (!TryParse(frame, out var document))
        {
            return ApproverMessageKind.Unknown;
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String)
            {
                return ApproverMessageKind.Unknown;
            }

            return kind.GetString() switch
            {
                NamesKind => ApproverMessageKind.Names,
                CredentialKind => ApproverMessageKind.Credential,
                AttachKind => ApproverMessageKind.Attach,
                EnvKind => ApproverMessageKind.Env,
                LockKind => ApproverMessageKind.Lock,
                RulesKind => ApproverMessageKind.RulesChange,
                EnvProfileKind => ApproverMessageKind.EnvProfile,
                TokenEnvKind => ApproverMessageKind.TokenEnv,
                RunKind => ApproverMessageKind.Run,
                WithdrawKind => ApproverMessageKind.Withdraw,
                WaitingKind => ApproverMessageKind.Waiting,
                EditKind => ApproverMessageKind.Edit,
                ItemExistsKind => ApproverMessageKind.ItemExists,
                BrowserPairKind => ApproverMessageKind.BrowserPair,
                BrowserCheckKind => ApproverMessageKind.BrowserCheck,
                BrowserListKind => ApproverMessageKind.BrowserList,
                BrowserReleaseKind => ApproverMessageKind.BrowserRelease,
                BrowserShowKind => ApproverMessageKind.BrowserShow,
                BrowserLockKind => ApproverMessageKind.BrowserLock,
                BrowserGenerateKind => ApproverMessageKind.BrowserGenerate,
                BrowserSaveKind => ApproverMessageKind.BrowserSave,
                BrowserCodeKind => ApproverMessageKind.BrowserCode,
                SaveKind => ApproverMessageKind.Save,
                ValueKind => ApproverMessageKind.Value,
                ApproverWire.ItemChangeKind => ApproverMessageKind.ItemChange,
                FindKind => ApproverMessageKind.Find,
                ShownKind => ApproverMessageKind.Shown,
                ProjectNamesKind => ApproverMessageKind.ProjectNames,
                LinkFolderKind => ApproverMessageKind.LinkFolder,
                SetKind => ApproverMessageKind.Set,
                ShellLoadKind => ApproverMessageKind.ShellLoad,
                ShellAliveKind => ApproverMessageKind.ShellAlive,
                AttachmentPartKind => ApproverMessageKind.AttachmentPart,
                ShareReceivedKind => ApproverMessageKind.ShareReceived,
                _ => ApproverMessageKind.Unknown,
            };
        }
    }

    /// <summary>Decodes a request for entry names.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed names request.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out NamesRequest? request)
    {
        request = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, NamesKind)
                || !TryString(root, "vault", out var vault)
                || !TryString(root, "session", out var session)
                || !TryStrings(root, "exposure", out var exposure)
                || !TryWaits(root, out var waits)
                || !TryLocates(root, out var locates))
            {
                return false;
            }

            request = new NamesRequest(exposure) { ClientLabel = Optional(root, "client_label"), Vault = vault, Session = session, Waits = waits, Locates = locates };
            return true;
        }
    }

    /// <summary>Decodes a credential request.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed credential request.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out CredentialRequest? request)
    {
        request = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, CredentialKind)
                || !TryString(root, "vault", out var vault)
                || !TryString(root, "session", out var session)
                || !TryString(root, "entry", out var entry)
                || !TryString(root, "field", out var field)
                || !TryString(root, "reason", out var reason)
                || !TryStrings(root, "exposure", out var exposure))
            {
                return false;
            }

            request = new CredentialRequest
            {
                Entry = entry,
                Field = field,
                Attachment = Optional(root, "attachment"),
                Reason = reason,
                Exposure = exposure,
                ClientName = Optional(root, "client"),
                ClientVersion = Optional(root, "client_version"),
                ClientLabel = Optional(root, "client_label"),
                Vault = vault,
                Session = session,
            };

            return true;
        }
    }

    /// <summary>Decodes a reply carrying entry names.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed names reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out NamesReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, NamesKind)
                || !root.TryGetProperty("unlocked", out var unlocked)
                || unlocked.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !root.TryGetProperty("names", out var names)
                || names.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var decoded = new List<ListedEntry>(names.GetArrayLength());

            foreach (var element in names.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object
                    || !TryString(element, "group", out var group)
                    || !TryString(element, "title", out var title)
                    || !TryItemHandle(element, out var handle)
                    || !TryFieldRows(element, out var fields, out var types)
                    || !TryNames(element, "without_value", out var withoutValue)
                    || !TryStrings(element, "tags", out var tags))
                {
                    return false;
                }

                decoded.Add(new ListedEntry(new EntryName(group, title) { Handle = handle }, fields, tags) { Types = types, WithoutValue = withoutValue });
            }

            reply = new NamesReply(
                unlocked.GetBoolean(),
                decoded,
                Optional(root, "reason") ?? string.Empty,
                TrueOnly(root, "complete"))
            {
                Session = Optional(root, "session"),
                Refusal = TryInteger(root, "method", out var method)
                    ? Enum.IsDefined((AuditMethod)method) ? (AuditMethod)method : AuditMethod.Failed
                    : null,
                Recorded = TrueOnly(root, "recorded"),
            };

            return true;
        }
    }

    /// <summary>Decodes a reply to a credential request.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed credential reply.</returns>
    /// <remarks>
    /// An unrecognised method number decodes to <see cref="AuditMethod.Failed"/> rather than being
    /// refused outright, so a newer approver talking to an older bridge still produces a denial with
    /// a line in the log — the fail-closed direction.
    /// </remarks>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out CredentialReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, CredentialKind)
                || !TryString(root, "decision", out var decision)
                || !TryInteger(root, "method", out var method)
                || !TryString(root, "reason", out var reason)
                || !TryInteger(root, "code_seconds", out var codeSeconds))
            {
                return false;
            }

            var granted = string.Equals(decision, "granted", StringComparison.Ordinal);
            var value = Optional(root, "value");

            // A granted reply with nothing in it is not a grant. Refusing here rather than handing
            // an agent an empty credential keeps the one path that releases a secret honest.
            if (granted && value is not { Length: > 0 })
            {
                return false;
            }

            reply = new CredentialReply
            {
                Decision = granted ? AuditDecision.Granted : AuditDecision.Denied,
                Method = Enum.IsDefined((AuditMethod)method) ? (AuditMethod)method : AuditMethod.Failed,
                Reason = reason,
                CodeSeconds = codeSeconds,
                Entry = Optional(root, "entry"),
                Value = granted ? value : null,
                Session = Optional(root, "session"),
                Recorded = TrueOnly(root, "recorded"),
            };

            return true;
        }
    }

    /// <summary>Decodes a request to attach to a vault's session.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed attach request.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out AttachRequest? request)
    {
        request = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, AttachKind) || !TryString(root, "vault", out var vault))
            {
                return false;
            }

            // Optional so an older bridge still attaches; bounded so an identity cannot outgrow a card.
            var name = Optional(root, "client_name");
            var version = Optional(root, "client_version");
            var label = Optional(root, "client_label");
            var folder = Optional(root, "client_folder");

            if (new[] { name, version, label, folder }.Any(field => field?.Length > AttachClient.MaximumLength))
            {
                return false;
            }

            IReadOnlyList<string>? exposure = null;

            if (root.TryGetProperty("exposure", out _)
                && (!TryStrings(root, "exposure", out exposure) || exposure.Count > MaximumExposureGlobs))
            {
                return false;
            }

            // A browser's attachment says nothing of an agent, so it can never be counted or listed as one.
            var browser = Optional(root, "browser");

            if (browser is not null
                && (browser.Length is 0 or > AttachClient.MaximumLength || name is not null || version is not null || label is not null || exposure is not null))
            {
                return false;
            }

            request = new AttachRequest(vault)
            {
                Client = name is null && version is null && label is null ? null : new AttachClient(name, version, label) { Folder = folder },
                Exposure = exposure,
                Browser = browser,
            };

            return true;
        }
    }

    /// <summary>Decodes the answer to an attach request.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed attach reply.</returns>
    /// <remarks>
    /// A reply carrying both a session and a refusal, or neither, is not well formed, so an
    /// attachment is never inferred from a reply that also says no.
    /// </remarks>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out AttachReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, AttachKind) || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            var session = Optional(root, "session");
            var refused = TryInteger(root, "method", out var method);

            // Optional so an older owner still attaches; bounded so a version cannot outgrow a line.
            var ownerVersion = Optional(root, "owner_version");

            // A hash is a SHA-256 in lowercase hex, and only an attachment carries one.
            var databaseHash = Optional(root, "database_hash");

            // Optional so an owner before them still attaches, with none; bounded, and only an attachment carries them.
            IReadOnlyList<string>? features = null;
            var featured = root.TryGetProperty("browser_features", out _);

            if (refused == session is { Length: > 0 }
                || ownerVersion?.Length > AttachClient.MaximumLength
                || (databaseHash is not null && (refused || databaseHash.Length != 64 || !databaseHash.All(char.IsAsciiHexDigitLower)))
                || (featured && (refused || !TryStrings(root, "browser_features", out features)
                    || features.Count > BrowserFeatures.MaximumCount || features.Any(feature => feature.Length is 0 or > AttachClient.MaximumLength))))
            {
                return false;
            }

            var answered = refused
                ? AttachReply.Refused(Enum.IsDefined((AuditMethod)method) ? (AuditMethod)method : AuditMethod.Failed, reason)
                : AttachReply.To(session!);
            // Optional so an older owner still attaches, as taking none of the edits this list came with.
            var edits = root.TryGetProperty("edits", out _) ? TryStrings(root, "edits", out var listed) && listed.Count <= EditWords.Count ? listed : null : null;

            if (root.TryGetProperty("edits", out _) && edits is null)
            {
                return false;
            }

            reply = answered with { OwnerVersion = ownerVersion, DatabaseHash = databaseHash, BrowserFeatures = features, Edits = edits };

            return true;
        }
    }

    /// <summary>Decodes a request for a project's env set.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed env request.</returns>
    /// <remarks>
    /// An <c>env</c> frame is the whole default profile. An <c>env-profile</c> frame must name a
    /// profile keypaste resolves, and any keys and file lines it carries are bounded here, before
    /// anything is resolved or shown. A launch pass, when there is one, has a pass's shape.
    /// </remarks>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out EnvRequest? request)
    {
        request = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, EnvProfileKind)
                || !TryString(root, "vault", out var vault)
                || !TryString(root, "session", out var session)
                || !TryString(root, "project", out var project)
                || !TryStrings(root, "command", out var command)
                || !TryString(root, "directory", out var directory))
            {
                return false;
            }

            request = new EnvRequest(project, command, directory) { Vault = vault, Session = session };

            if (!TryString(root, "profile", out var profile)
                || !EnvProfileNames.IsValid(profile, out _)
                || !TryOptionalStrings(root, "keys", out var keys)
                || !TryOptionalStrings(root, "ids", out var ids)
                || !TryOptionalStrings(root, "file_lines", out var lines)
                || keys?.Count > MaximumEnvListLength
                || keys?.Any(key => !EnvConvention.IsValidKey(key, out _)) == true
                || (ids is not null && (ids.Count != keys?.Count || ids.Any(id => id.Length > 0 && !Projects.ProjectIds.IsValid(id))))
                || lines?.Count > MaximumEnvListLength
                || lines?.Any(line => line.Length > MaximumFileLineLength) == true
                || !TryOptionalPass(root, out var launch)
                || !TrySealedFile(root, out var folder, out var sealedFile))
            {
                request = null;
                return false;
            }

            request = request with
            {
                Profile = profile,
                Keys = keys,
                Ids = ids?.Select(id => id.Length > 0 ? id : null).ToList(),
                FileLines = lines,
                Launch = launch,
                UnderAgent = TrueOnly(root, "under_agent"),
                Folder = folder,
                SealedFile = sealedFile,
            };
            return true;
        }
    }

    /// <summary>Reads an env reply's warnings, absent from an owner that sends none.</summary>
    private static bool TryWarnings(JsonElement root, out IReadOnlyList<EnvReferenceWarning> warnings)
    {
        warnings = [];

        if (!root.TryGetProperty("warnings", out var element))
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        List<EnvReferenceWarning> decoded = [];

        foreach (var item in element.EnumerateArray())
        {
            string? rewrite = null;

            if (item.ValueKind != JsonValueKind.Object
                || !TryString(item, "name", out var name)
                || !TryString(item, "reference", out var reference)
                || !TryString(item, "reason", out var reason)
                || (item.TryGetProperty("rewrite", out _) && !TryString(item, "rewrite", out rewrite)))
            {
                return false;
            }

            decoded.Add(new EnvReferenceWarning(name, reference, reason, rewrite));
        }

        warnings = decoded;
        return true;
    }

    /// <summary>Whether a listing or a search waits for a reload, which one that does not say does.</summary>
    private static bool TryWaits(JsonElement root, out bool waits)
    {
        waits = true;
        return !root.TryGetProperty("waits", out _) || TryBoolean(root, "waits", out waits);
    }

    private static bool TryLocates(JsonElement root, out bool locates)
    {
        locates = false;
        return !root.TryGetProperty("locates", out _) || TryBoolean(root, "locates", out locates);
    }

    private static bool TryOptionalStrings(JsonElement root, string name, out IReadOnlyList<string>? values)
    {
        values = null;
        return !root.TryGetProperty(name, out _) || TryStrings(root, name, out values);
    }

    private static bool TryOptionalPass(JsonElement root, out string? pass)
    {
        pass = null;
        return !root.TryGetProperty("launch", out _) || (TryString(root, "launch", out pass) && EnvRequestRules.IsWellFormedPass(pass));
    }

    /// <summary>Decodes the answer to an env request.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed env reply.</returns>
    /// <remarks>
    /// Values are accepted only on a released set, and a released set must carry its list, so a
    /// reply that says no never delivers a value alongside.
    /// </remarks>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out EnvReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, EnvKind)
                || !TryString(root, "project", out var project)
                || !TryInteger(root, "outcome", out var number)
                || !Enum.IsDefined((EnvOutcome)number)
                || !TryString(root, "reason", out var reason)
                || !TryPairs(root, "problems", "reason", out var problems)
                || !TryWarnings(root, out var warnings)
                || !TryOptionalStrings(root, "lacks", out var lacks))
            {
                return false;
            }

            var profile = EnvProfileNames.Default;

            if (root.TryGetProperty("profile", out _))
            {
                if (!TryString(root, "profile", out var named))
                {
                    return false;
                }

                profile = named;
            }

            var outcome = (EnvOutcome)number;

            if (outcome == EnvOutcome.Resolved)
            {
                if (problems.Count > 0 || !TryPairs(root, "variables", "value", out var pairs) || !TryVariables(root, pairs, out var variables))
                {
                    return false;
                }

                reply = new EnvReply(
                    EnvResolved.Released(project, variables, profile).WithWarnings(warnings).WithLacks(lacks ?? []),
                    reason);
                return true;
            }

            if (root.TryGetProperty("variables", out _))
            {
                return false;
            }

            reply = new EnvReply(
                EnvResolved.Refused(project, outcome, [.. problems.Select(pair => new EnvProblem(pair.Key, pair.Value))], profile).WithWarnings(warnings),
                reason)
            {
                Refusal = TryInteger(root, "method", out var method)
                    ? Enum.IsDefined((AuditMethod)method) ? (AuditMethod)method : AuditMethod.Failed
                    : null,
            };
            return true;
        }
    }

    /// <summary>Encodes a request to lock now.</summary>
    /// <param name="request">The attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(LockRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return WriteAttached(LockKind, request.Vault, request.Session);
    }

    /// <summary>Encodes the withdrawal of the request a connection is waiting on.</summary>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <remarks>It names nothing: a connection carries one request at a time, so it can only mean that one.</remarks>
    public static byte[] EncodeWithdrawal() =>
        JsonSerializer.SerializeToUtf8Bytes(new WithdrawFrame(), Wire.WithdrawFrame);

    /// <summary>Whether an attach frame comes from a peer that reads the owner's word on a request's place before its reply.</summary>
    /// <param name="frame">An attach request's bytes.</param>
    /// <returns>True only when it says so; an older peer's says nothing.</returns>
    public static bool HearsPlaces(ReadOnlySpan<byte> frame)
    {
        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            return document.RootElement.TryGetProperty("hears_places", out var hears) && hears.ValueKind == JsonValueKind.True;
        }
    }

    /// <summary>Encodes how many cards are ahead of a request in the waiting line, 0 once its turn has started.</summary>
    /// <param name="place">The request's place.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] EncodeWaiting(int place) =>
        JsonSerializer.SerializeToUtf8Bytes(new WaitingFrame(Math.Max(place, 0)), Wire.WaitingFrame);

    /// <summary>Reads a waiting frame's place, the owner's word on how many cards are ahead of the request.</summary>
    /// <param name="frame">A frame read while waiting for a reply.</param>
    /// <param name="place">The place, when it is a waiting frame within the line's bound.</param>
    /// <returns>Whether <paramref name="frame"/> is a waiting frame.</returns>
    public static bool TryDecodeWaiting(ReadOnlySpan<byte> frame, out int place)
    {
        place = 0;

        if (KindOf(frame) != ApproverMessageKind.Waiting || !TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            if (document.RootElement.TryGetProperty("place", out var told) && told.TryGetInt32(out var value))
            {
                place = Math.Clamp(value, 0, WaitingRequests.MaximumInLine);
            }
        }

        return true;
    }

    /// <summary>Encodes whether the owner has locked.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    public static byte[] Encode(LockReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new LockReplyFrame(reply), Wire.LockReplyFrame);
    }

    /// <summary>Decodes a request to lock now.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed lock request.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out LockRequest? request)
    {
        request = TryAttached(frame, LockKind, out var vault, out var session, out _)
            ? new LockRequest { Vault = vault, Session = session }
            : null;

        return request is not null;
    }

    /// <summary>Decodes whether the owner has locked.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed lock reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out LockReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, LockKind)
                || !TryBoolean(root, "locked", out var locked)
                || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            reply = new LockReply(locked, reason);
            return true;
        }
    }

    /// <summary>Encodes a change to this computer's agent rules.</summary>
    /// <param name="request">The change, and the attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(RulesChangeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new RulesChangeRequestFrame(request), Wire.RulesChangeRequestFrame);
    }

    /// <summary>Encodes what became of a change to the agent rules.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(RulesChangeReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        var frame = JsonSerializer.SerializeToUtf8Bytes(new RulesChangeReplyFrame(reply), Wire.RulesChangeReplyFrame);

        return frame.Length <= MessageFramer.MaximumPayloadBytes
            ? frame
            : JsonSerializer.SerializeToUtf8Bytes(new RulesChangeReplyFrame(reply with { Reason = Oversized }), Wire.RulesChangeReplyFrame);
    }

    /// <summary>Decodes a change to the agent rules.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed change naming a valid agent, or none for a change to Every agent.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out RulesChangeRequest? request)
    {
        request = TryAttached(frame, RulesKind, out var vault, out var session, out var root)
            && TryString(root, "agent", out var agent)
            && TryString(root, "change", out var word)
            && TryChange(word, out var change)
            && (new RulesChangeRequest(agent, change).IsEveryAgent ? agent.Length == 0 : Agents.AgentNames.IsNamed(agent))
            && TryTarget(root, change, out var target)
                ? new RulesChangeRequest(agent, change) { Vault = vault, Session = session, Target = target }
                : null;

        return request is not null;
    }

    /// <summary>Decodes what became of a change to the agent rules.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out RulesChangeReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, RulesKind)
                || !TryBoolean(root, "changed", out var changed)
                || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            reply = new RulesChangeReply(changed, reason)
            {
                Recorded = TrueOnly(root, "recorded"),
                Refusal = TryInteger(root, "method", out var method)
                    ? Enum.IsDefined((AuditMethod)method) ? (AuditMethod)method : AuditMethod.Failed
                    : null,
            };
            return true;
        }
    }

    /// <summary>The most a rules change's target may hold: a category and a rule, or an answer's key.</summary>
    private const int _maximumTargetLength = 64;

    /// <summary>A change's target: present and short for a set or a forget, ignored by every other change.</summary>
    private static bool TryTarget(JsonElement root, RulesChangeKind change, out string target)
    {
        target = string.Empty;

        if (change is not (RulesChangeKind.Set or RulesChangeKind.Forget))
        {
            return true;
        }

        if (!TryString(root, "target", out var named) || named.Length is 0 or > _maximumTargetLength)
        {
            return false;
        }

        target = named;
        return true;
    }

    private static bool TryChange(string word, out RulesChangeKind change)
    {
        (var known, change) = word switch
        {
            "run-on" => (true, RulesChangeKind.RunOn),
            "run-off" => (true, RulesChangeKind.RunOff),
            "remove" => (true, RulesChangeKind.Remove),
            "set" => (true, RulesChangeKind.Set),
            "forget" => (true, RulesChangeKind.Forget),
            "every-run-on" => (true, RulesChangeKind.EveryRunOn),
            "every-run-off" => (true, RulesChangeKind.EveryRunOff),
            _ => (false, RulesChangeKind.RunOff),
        };

        return known;
    }

    /// <summary>Encodes a terminal's edit.</summary>
    /// <param name="request">The edit, with every value it writes; a recipe goes as the recipe.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(EditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new EditRequestFrame(request), Wire.EditRequestFrame);
    }

    /// <summary>Whether an edit fits the one frame a request may take, so the CLI can refuse a larger one before sending.</summary>
    /// <param name="request">The edit.</param>
    /// <returns><see langword="true"/> when its frame is at most <see cref="MessageFramer.MaximumPayloadBytes"/>.</returns>
    public static bool Fits(EditRequest request) => Measured(Encode(request)) <= MessageFramer.MaximumPayloadBytes;

    /// <summary>Encodes what became of a terminal's edit.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes. Never over <see cref="MessageFramer.MaximumPayloadBytes"/>: the variables written are left out first, then the reason.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    public static byte[] Encode(EditReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        var frame = JsonSerializer.SerializeToUtf8Bytes(new EditReplyFrame(reply, withKeys: true), Wire.EditReplyFrame);

        if (frame.Length <= MessageFramer.MaximumPayloadBytes)
        {
            return frame;
        }

        frame = JsonSerializer.SerializeToUtf8Bytes(new EditReplyFrame(reply, withKeys: false), Wire.EditReplyFrame);

        return frame.Length <= MessageFramer.MaximumPayloadBytes
            ? frame
            : JsonSerializer.SerializeToUtf8Bytes(new EditReplyFrame(reply with { Reason = Oversized, Done = null }, withKeys: false), Wire.EditReplyFrame);
    }

    /// <summary>Decodes a terminal's edit.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded edit, still to be validated and checked by the owner.</param>
    /// <returns>
    /// <see langword="true"/> when the frame was a well-formed edit of a known action, with a value or a recipe where one is written and
    /// never both, and a folder's file only beside a project verb's edit that names no project.
    /// </returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out EditRequest? request)
    {
        request = null;

        if (!TryAttached(frame, EditKind, out var vault, out var session, out var root)
            || !TryString(root, "action", out var word)
            || !TryAction(word, out var action)
            || !TryEdit(root, action, out var edit)
            || !TrySealedFile(root, out var folder, out var sealedFile)
            || (sealedFile is not null && edit.ProjectNamed is not { Length: 0 }))
        {
            return false;
        }

        request = new EditRequest(edit) { Vault = vault, Session = session, Folder = folder, SealedFile = sealedFile };
        return true;
    }

    /// <summary>Decodes what became of a terminal's edit.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed edit reply.</returns>
    /// <remarks>An unrecognised method decodes to <see cref="AuditMethod.Failed"/>, and a grant under one to a refusal: nothing is read as made that the owner did not say was.</remarks>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out EditReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, EditKind)
                || !TryString(root, "decision", out var decision)
                || !TryInteger(root, "method", out var method)
                || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            EditRefusalKind? refusal = null;

            if (root.TryGetProperty("refusal", out _))
            {
                if (!TryString(root, "refusal", out var refusalWord) || !TryRefusal(refusalWord, out var kind))
                {
                    return false;
                }

                refusal = kind;
            }

            EditDone? done = null;

            if (root.TryGetProperty("done", out var doneElement) && !TryDone(doneElement, out done))
            {
                return false;
            }

            var known = Enum.IsDefined((AuditMethod)method);

            reply = new EditReply(
                known && string.Equals(decision, "granted", StringComparison.Ordinal) ? AuditDecision.Granted : AuditDecision.Denied,
                known ? (AuditMethod)method : AuditMethod.Failed,
                reason)
            {
                Recorded = TrueOnly(root, "recorded"),
                Refusal = refusal,
                Done = done,
            };

            return true;
        }
    }

    /// <summary>Encodes a terminal's question whether an item exists.</summary>
    /// <param name="request">The item, and the attachment it is asked under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(ItemExistsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new ItemExistsRequestFrame(request), Wire.ItemExistsRequestFrame);
    }

    /// <summary>Encodes whether an item exists, or why the owner would not say.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    public static byte[] Encode(ItemExistsReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new ItemExistsReplyFrame(reply), Wire.ItemExistsReplyFrame);
    }

    /// <summary>Decodes a terminal's question whether an item exists.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request, its name still to be checked by the owner.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed item lookup.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ItemExistsRequest? request)
    {
        request = TryAttached(frame, ItemExistsKind, out var vault, out var session, out var root) && TryName(root, out var name)
            ? new ItemExistsRequest(name) { Vault = vault, Session = session }
            : null;

        return request is not null;
    }

    /// <summary>Decodes whether an item exists.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed lookup reply.</returns>
    /// <remarks>An answer comes only with <see cref="AuditMethod.LookedUp"/>; any other method, or an unknown one, reads as a refusal.</remarks>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ItemExistsReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, ItemExistsKind)
                || !TryInteger(root, "method", out var method)
                || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            bool? exists = null;

            if (root.TryGetProperty("exists", out _))
            {
                if (!TryBoolean(root, "exists", out var said))
                {
                    return false;
                }

                exists = said;
            }

            EditRefusalKind? refusal = null;

            if (root.TryGetProperty("refusal", out _))
            {
                if (!TryString(root, "refusal", out var refusalWord) || !TryRefusal(refusalWord, out var kind))
                {
                    return false;
                }

                refusal = kind;
            }

            var known = Enum.IsDefined((AuditMethod)method) ? (AuditMethod)method : AuditMethod.Failed;
            reply = new ItemExistsReply(known == AuditMethod.LookedUp ? exists : null, known, reason)
            {
                Recorded = TrueOnly(root, "recorded"),
                Refusal = known == AuditMethod.LookedUp ? null : refusal,
            };
            return true;
        }
    }

    private static bool TryAction(string word, out EditAction action)
    {
        foreach (var candidate in Enum.GetValues<EditAction>())
        {
            if (string.Equals(ActionWord(candidate), word, StringComparison.Ordinal))
            {
                action = candidate;
                return true;
            }
        }

        action = default;
        return false;
    }

    private static bool TryRefusal(string word, out EditRefusalKind kind)
    {
        foreach (var candidate in Enum.GetValues<EditRefusalKind>())
        {
            if (string.Equals(RefusalWord(candidate), word, StringComparison.Ordinal))
            {
                kind = candidate;
                return true;
            }
        }

        kind = default;
        return false;
    }

    private static bool TryEdit(JsonElement root, EditAction action, [NotNullWhen(true)] out TerminalEdit? edit)
    {
        edit = null;

        switch (action)
        {
            case EditAction.Add when TryName(root, out var name) && TrySecret(root, out var secret):
                edit = new AddItem(name, Optional(root, "username") ?? string.Empty, Optional(root, "url") ?? string.Empty, Optional(root, "notes") ?? string.Empty, secret);
                return true;

            case EditAction.Set when TryName(root, out var name) && TrySecret(root, out var secret):
                edit = new SetPassword(name, secret);
                return true;

            case EditAction.SetFields when TryName(root, out var name) && TryFields(root, out var fields):
                edit = new SetFields(name, fields);
                return true;

            case EditAction.SetDetails when TryName(root, out var name) && TryOptionalSecret(root, out var secret):
                edit = new SetDetails(name, Optional(root, "username"), Optional(root, "url"), Optional(root, "notes"), secret);
                return true;

            case EditAction.Remove when TryString(root, "item", out var item):
                edit = new RemoveItem(item);
                return true;

            case EditAction.Rotate when TryName(root, out var name)
                && root.TryGetProperty("generate", out var generate)
                && TryRecipe(generate, out var recipe):
                edit = new RotatePassword(name, recipe);
                return true;

            case EditAction.RemoveField when TryString(root, "item", out var item) && TryString(root, "field", out var field):
                edit = new RemoveField(item, field);
                return true;

            case EditAction.EnvSet when TryVariable(root, out var project, out var environment)
                && TryString(root, "key", out var key)
                && TrySecret(root, out var secret)
                && TryVariableType(root, out var type):
                edit = new EnvSetKey(project, environment, key, Optional(root, "entry"), secret, type);
                return true;

            case EditAction.EnvRemove when TryVariable(root, out var project, out var environment) && TryString(root, "key", out var key):
                edit = new EnvRemoveKey(project, environment, key, Optional(root, "entry"));
                return true;

            case EditAction.EnvPull when TryVariable(root, out var project, out var environment) && TryString(root, "dotenv", out var text):
                edit = new EnvPullFile(project, environment, Optional(root, "entry"), text, TrueOnly(root, "link"), Optional(root, "from_item"));
                return true;

            case EditAction.EnvTag or EditAction.EnvUntag when TryVariable(root, out var project, out var environment) && TryString(root, "item", out var item):
                edit = new TagItem(project, environment, item, action == EditAction.EnvTag);
                return true;

            // The file's bytes come ahead of the edit in parts on the same connection; the edit names their length and digest.
            case EditAction.Attach when TryName(root, out var name)
                && TryString(root, "attachment", out var attachment)
                && TryInteger(root, "size", out var size)
                && TryString(root, "sha256", out var digest):
                edit = new AttachFile(name, attachment, size, digest);
                return true;

            case EditAction.RemoveAttachment when TryString(root, "item", out var item) && TryString(root, "attachment", out var attachment):
                edit = new RemoveAttachment(item, attachment);
                return true;

            case EditAction.AddShared when root.TryGetProperty("shared", out var shared) && TryShared(shared, out var payload):
                edit = new AddSharedItem(Optional(shared, "as"), payload, Optional(shared, "by"));
                return true;

            case EditAction.RevokeShare when TryString(root, "id", out var id):
                edit = new RevokeShare(id);
                return true;

            case EditAction.ForgetExpiredShares:
                edit = new ForgetExpiredShares();
                return true;

            case EditAction.CreateShare when TryString(root, "item", out var item)
                && TryString(root, "field", out var field)
                && TryInteger(root, "ttl_seconds", out var ttl)
                && TryInteger(root, "views", out var views)
                && TryInteger(root, "seal", out var seal):
                edit = new CreateShare(item, field, ttl, views, (ShareSeal)seal, Optional(root, "passphrase"), Optional(root, "recipient")) { Receipt = TrueOnly(root, "receipt") };
                return true;

            default:
                return false;
        }
    }

    /// <summary>Reads what a share link held, as the terminal that opened it sends it.</summary>
    private static bool TryShared(JsonElement shared, [NotNullWhen(true)] out SharePayload? payload)
    {
        payload = null;

        if (shared.ValueKind != JsonValueKind.Object
            || !TryString(shared, "title", out var title)
            || !TryString(shared, "created", out var createdText)
            || !DateTimeOffset.TryParse(createdText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var created)
            || !shared.TryGetProperty("fields", out var array)
            || array.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var fields = new List<ShareField>(array.GetArrayLength());

        foreach (var field in array.EnumerateArray())
        {
            if (field.ValueKind != JsonValueKind.Object
                || !TryString(field, "name", out var name)
                || !TryString(field, "value", out var value)
                || !TryString(field, "type", out var token))
            {
                return false;
            }

            fields.Add(new ShareField(name, value, FieldTypes.TryParse(token, out var type) ? type : FieldType.Secret));
        }

        payload = new SharePayload(title, fields, created);
        return true;
    }

    private static bool TryName(JsonElement root, [NotNullWhen(true)] out EntryName? name)
    {
        name = TryString(root, "group", out var group) && TryString(root, "title", out var title) ? new EntryName(group, title) : null;
        return name is not null;
    }

    private static bool TryVariable(JsonElement root, [NotNullWhen(true)] out string? project, [NotNullWhen(true)] out string? environment)
    {
        environment = null;
        return TryString(root, "project", out project) && TryString(root, "environment", out environment);
    }

    /// <summary>Reads a new secret: a value or a recipe, exactly one of them.</summary>
    private static bool TrySecret(JsonElement root, [NotNullWhen(true)] out NewSecret? secret)
    {
        secret = null;

        var hasValue = root.TryGetProperty("value", out _);
        var hasRecipe = root.TryGetProperty("generate", out var generate);

        if (hasValue == hasRecipe)
        {
            return false;
        }

        if (hasValue)
        {
            secret = TryString(root, "value", out var value) ? NewSecret.Of(value) : null;
        }
        else
        {
            secret = TryRecipe(generate, out var recipe) ? NewSecret.Generated(recipe) : null;
        }

        return secret is not null;
    }

    /// <summary>Reads a new secret that may be left out: none, a value or a recipe, never both.</summary>
    private static bool TryOptionalSecret(JsonElement root, out NewSecret? secret)
    {
        secret = null;
        return (!root.TryGetProperty("value", out _) && !root.TryGetProperty("generate", out _)) || TrySecret(root, out secret);
    }

    private static bool TryRecipe(JsonElement element, out SecretRecipe recipe) =>
        SecretRecipeJson.TryRead(element, out recipe);

    private static bool TryFields(JsonElement root, [NotNullWhen(true)] out IReadOnlyList<FieldWrite>? fields)
    {
        fields = null;

        if (!root.TryGetProperty("fields", out var array)
            || array.ValueKind != JsonValueKind.Array
            || array.GetArrayLength() is 0 or > SetFields.MaximumFields)
        {
            return false;
        }

        var decoded = new List<FieldWrite>(array.GetArrayLength());

        foreach (var field in array.EnumerateArray())
        {
            FieldType? type = null;

            if (field.ValueKind != JsonValueKind.Object
                || !TryString(field, "name", out var name)
                || !TryString(field, "value", out var value)
                || (Optional(field, "type") is { } token && !TryType(token, out type)))
            {
                return false;
            }

            decoded.Add(new FieldWrite(name, value, Type: type, TypeGuessed: type is not null && TrueOnly(field, "guessed")));
        }

        fields = decoded;
        return true;
    }

    // A type a terminal sets must be one this build knows, since it decides how the new field is protected.
    private static bool TryType(string token, out FieldType? type)
    {
        type = FieldTypes.TryParse(token, out var known) ? known : null;
        return type is not null;
    }

    private static bool TryDone(JsonElement element, [NotNullWhen(true)] out EditDone? done)
    {
        done = null;

        if (element.ValueKind != JsonValueKind.Object
            || !TryString(element, "action", out var actionWord)
            || !TryAction(actionWord, out var action)
            || !TryInteger(element, "outcome", out var outcome)
            || !Enum.IsDefined((EditOutcome)outcome)
            || !TryString(element, "item", out var item)
            || !TryStrings(element, "names", out var names))
        {
            return false;
        }

        EntryName? entry = null;

        if (element.TryGetProperty("entry", out var entryElement))
        {
            if (entryElement.ValueKind != JsonValueKind.Object || !TryName(entryElement, out entry))
            {
                return false;
            }
        }

        List<EnvKeyWrite> keys = [];

        if (element.TryGetProperty("keys", out var groups))
        {
            if (groups.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object
                    || !TryName(group, out var on)
                    || !TryStrings(group, "new", out var created)
                    || !TryStrings(group, "updated", out var updated)
                    || !TryStrings(group, "unchanged", out var unchanged))
                {
                    return false;
                }

                keys.AddRange(created.Select(key => new EnvKeyWrite(key, EnvWriteChange.New, on, key)));
                keys.AddRange(updated.Select(key => new EnvKeyWrite(key, EnvWriteChange.Replaces, on, key)));
                keys.AddRange(unchanged.Select(key => new EnvKeyWrite(key, EnvWriteChange.Unchanged, on, key)));
            }
        }

        done = new EditDone(action, (EditOutcome)outcome, item)
        {
            Names = names,
            Keys = keys,
            Entry = entry,
            SharesPath = TrueOnly(element, "shares_path"),
            CreatesItem = TrueOnly(element, "creates_home"),
            Project = Optional(element, "project"),
            Size = TryInteger(element, "size", out var size) ? size : null,
            HistoryDropped = TrueOnly(element, "history_dropped"),
            Handover = Optional(element, "link") is { } link
                && Optional(element, "expires") is { } expiresText
                && DateTimeOffset.TryParse(expiresText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expires)
                ? new ShareHandover(link, Optional(element, "passphrase"), expires, Optional(element, "uuid")) { RevokeToken = Optional(element, "revoke_token") }
                : null,
        };

        return true;
    }

    private static byte[] WriteAttached(string kind, string vault, string session) =>
        JsonSerializer.SerializeToUtf8Bytes(new AttachedFrame(kind, vault, session), Wire.AttachedFrame);

    /// <summary>Reads a request's kind, vault and session, and hands back a copy of its root for the rest.</summary>
    private static bool TryAttached(
        ReadOnlySpan<byte> frame,
        string kind,
        [NotNullWhen(true)] out string? vault,
        [NotNullWhen(true)] out string? session,
        out JsonElement root)
    {
        vault = null;
        session = null;
        root = default;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var parsed = document.RootElement;

            if (!IsKind(parsed, kind)
                || !TryString(parsed, "vault", out vault)
                || !TryString(parsed, "session", out session))
            {
                vault = null;
                session = null;
                return false;
            }

            root = parsed.Clone();
            return true;
        }
    }

    private static bool TryBoolean(JsonElement root, string name, out bool value)
    {
        value = false;

        if (!root.TryGetProperty(name, out var element) || element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return false;
        }

        value = element.GetBoolean();
        return true;
    }

    /// <summary>Encodes an agent's run request.</summary>
    /// <param name="request">What to ask for.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(RunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new RunRequestFrame(request), Wire.RunRequestFrame);
    }

    /// <summary>Decodes an agent's run request, bounded before anything is resolved or shown.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed run request within every bound.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out RunRequest? request)
    {
        request = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, RunKind)
                || !TryString(root, "vault", out var vault)
                || !TryString(root, "session", out var session)
                || !TryString(root, "program", out var program)
                || program.Length > EnvRequestRules.MaximumDirectoryLength
                || !TryStrings(root, "command", out var command)
                || command.Count is 0 or > RunRequestRules.MaximumArguments
                || command.Any(item => item.Length > RunRequestRules.MaximumArgumentLength)
                || !TryString(root, "directory", out var directory)
                || directory.Length > EnvRequestRules.MaximumDirectoryLength
                || !TryString(root, "profile", out var profile)
                || !TryOptionalStrings(root, "keys", out var keys)
                || keys?.Count > RunRequestRules.MaximumVariables
                || !TryReferences(root, out var references)
                || !TryString(root, "reason", out var reason)
                || reason.Length > CredentialRequestRules.MaximumReasonLength
                || !TryStrings(root, "exposure", out var exposure)
                || exposure.Count > MaximumExposureGlobs)
            {
                return false;
            }

            request = new RunRequest
            {
                Program = program,
                Command = command,
                Directory = directory,
                Project = Optional(root, "project"),
                Profile = profile,
                Keys = keys,
                References = references,
                Reason = reason,
                Exposure = exposure,
                ClientName = Optional(root, "client_name"),
                ClientVersion = Optional(root, "client_version"),
                ClientLabel = Optional(root, "client_label"),
                Vault = vault,
                Session = session,
            };

            return true;
        }
    }

    private static bool TryReferences(JsonElement root, out IReadOnlyList<RunReference>? references)
    {
        references = null;

        if (!root.TryGetProperty("references", out var element))
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > RunRequestRules.MaximumVariables)
        {
            return false;
        }

        var decoded = new List<RunReference>(element.GetArrayLength());

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !TryString(item, "name", out var name)
                || !TryString(item, "ref", out var reference)
                || reference.Length > KpReferences.MaximumLength)
            {
                return false;
            }

            decoded.Add(new RunReference(name, reference));
        }

        references = decoded;
        return true;
    }

    /// <summary>Encodes the answer to a run request, bounded to one frame.</summary>
    /// <param name="reply">The variables, or why none.</param>
    /// <returns>The frame's bytes. Never over <see cref="MessageFramer.MaximumPayloadBytes"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    /// <remarks>
    /// A set that will not fit is refused whole, never trimmed, and recorded as undeliverable under
    /// the authority it had, as a credential that will not fit is.
    /// </remarks>
    public static byte[] Encode(RunReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        var frame = WriteRun(reply);

        if (frame.Length <= MessageFramer.MaximumPayloadBytes)
        {
            return frame;
        }

        CryptographicOperations.ZeroMemory(frame);
        var tooLarge = EnvResolved.Refused(reply.Set.Project, EnvOutcome.TooLarge, profile: reply.Set.Profile);
        var refusal = WriteRun(new RunReply(tooLarge, AuditMethod.Undeliverable, UndeliverableReason(reply.Method))
        {
            Entries = reply.Entries,
            Session = reply.Session,
            Recorded = reply.Recorded,
        });

        return refusal.Length <= MessageFramer.MaximumPayloadBytes
            ? refusal
            : WriteRun(new RunReply(EnvResolved.Refused(string.Empty, EnvOutcome.TooLarge), AuditMethod.Undeliverable, Oversized)
            {
                Session = reply.Session,
                Recorded = reply.Recorded,
            });
    }

    private static byte[] WriteRun(RunReply reply) =>
        JsonSerializer.SerializeToUtf8Bytes(new RunReplyFrame(reply), Wire.RunReplyFrame);

    /// <summary>Decodes the answer to a run request.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed run reply.</returns>
    /// <remarks>
    /// Values are accepted only on a released set, and an undefined method is refused rather than
    /// guessed at, so a reply that says no never delivers a value alongside. The texts filled into a
    /// released set's values are optional, and each must be under one of its variables.
    /// </remarks>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out RunReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, RunKind)
                || !TryString(root, "project", out var project)
                || !TryString(root, "profile", out var profile)
                || !TryInteger(root, "outcome", out var number)
                || !Enum.IsDefined((EnvOutcome)number)
                || !TryString(root, "reason", out var reason)
                || !TryInteger(root, "method", out var method)
                || !Enum.IsDefined((AuditMethod)method)
                || !TryStrings(root, "entries", out var entries)
                || !TryPairs(root, "problems", "reason", out var problems))
            {
                return false;
            }

            var outcome = (EnvOutcome)number;
            EnvResolved set;

            if (outcome == EnvOutcome.Resolved)
            {
                if (problems.Count > 0
                    || !TryPairs(root, "variables", "value", out var pairs)
                    || !TryVariables(root, pairs, out var variables)
                    || !TryFills(root, pairs, out var fills))
                {
                    return false;
                }

                set = EnvResolved.Released(
                    project,
                    variables,
                    profile,
                    fills: [.. fills.Select(pair => new EnvVariable(pair.Key, pair.Value))]);
            }
            else
            {
                if (root.TryGetProperty("variables", out _) || root.TryGetProperty("fills", out _))
                {
                    return false;
                }

                set = EnvResolved.Refused(project, outcome, [.. problems.Select(pair => new EnvProblem(pair.Key, pair.Value))], profile);
            }

            reply = new RunReply(set, (AuditMethod)method, reason)
            {
                Entries = entries,
                Session = Optional(root, "session"),
                Recorded = TrueOnly(root, "recorded"),
            };

            return true;
        }
    }

    /// <summary>A released run set's optional <c>fills</c>, none when absent; false when they are malformed or one is under no variable of the set.</summary>
    private static bool TryFills(
        JsonElement root,
        List<KeyValuePair<string, string>> variables,
        [NotNullWhen(true)] out List<KeyValuePair<string, string>>? fills)
    {
        if (!root.TryGetProperty("fills", out _))
        {
            fills = [];
            return true;
        }

        return TryPairs(root, "fills", "value", out fills)
            && fills.TrueForAll(fill => variables.Exists(variable => string.Equals(variable.Key, fill.Key, StringComparison.Ordinal)));
    }

    /// <summary>A released set's variables, each marked a File variable where its row says <c>"file": true</c>, the only value that member takes.</summary>
    private static bool TryVariables(JsonElement root, List<KeyValuePair<string, string>> pairs, [NotNullWhen(true)] out List<EnvVariable>? variables)
    {
        variables = null;
        List<EnvVariable> read = new(pairs.Count);

        foreach (var (row, pair) in root.GetProperty("variables").EnumerateArray().Zip(pairs))
        {
            var isFile = false;

            if (row.TryGetProperty("file", out _) && (!TryBoolean(row, "file", out isFile) || !isFile))
            {
                return false;
            }

            read.Add(new EnvVariable(pair.Key, pair.Value) { IsFile = isFile });
        }

        variables = read;
        return true;
    }

    private static bool TryPairs(
        JsonElement root,
        string name,
        string second,
        [NotNullWhen(true)] out List<KeyValuePair<string, string>>? pairs)
    {
        pairs = null;

        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var decoded = new List<KeyValuePair<string, string>>(element.GetArrayLength());

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !TryString(item, "key", out var key)
                || !TryString(item, second, out var value))
            {
                return false;
            }

            decoded.Add(new(key, value));
        }

        pairs = decoded;
        return true;
    }

    private static ApproverJsonContext Wire => ApproverJsonContext.Default;

    // A property named twice would leave the reader to pick one, and the sender may have meant the other.
    private static readonly JsonDocumentOptions _strict = new() { AllowDuplicateProperties = false };

    private static bool TryParse(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out JsonDocument? document)
    {
        document = null;
        var copy = frame.ToArray();

        try
        {
            // Through a stream the document reads its own pooled copy, which it clears when disposed, so this one can be zeroed now.
            using var stream = new MemoryStream(copy, writable: false);
            var parsed = JsonDocument.Parse(stream, _strict);

            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                parsed.Dispose();
                return false;
            }

            document = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(copy);
        }
    }

    private static bool IsKind(JsonElement root, string kind) =>
        root.TryGetProperty("v", out var version)
        && version.ValueKind == JsonValueKind.Number
        && version.TryGetInt32(out var number)
        && number == ApproverWire.Version
        && TryString(root, "kind", out var actual)
        && string.Equals(actual, kind, StringComparison.Ordinal);

    private static bool TryString(JsonElement root, string name, [NotNullWhen(true)] out string? value)
    {
        value = null;

        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString();
        return value is not null;
    }

    private static bool TryInteger(JsonElement root, string name, out int value)
    {
        value = 0;

        return root.TryGetProperty(name, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }

    private static bool TryStrings(JsonElement root, string name, [NotNullWhen(true)] out IReadOnlyList<string>? values)
    {
        values = null;

        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var decoded = new List<string>(element.GetArrayLength());

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            decoded.Add(item.GetString()!);
        }

        values = decoded;
        return true;
    }

    /// <summary>Reads a listing's fields, each <c>{name, type, release}</c>; its release is its type's, so only the name and type are read.</summary>
    /// <param name="root">The listed entry.</param>
    /// <param name="names">The fields' names, in order.</param>
    /// <param name="types">Each field's type; a token this build does not know counts as <see cref="FieldType.Secret"/>.</param>
    /// <returns>Whether <c>fields</c> was an array of such objects.</returns>
    private static bool TryFieldRows(JsonElement root, [NotNullWhen(true)] out IReadOnlyList<string>? names, [NotNullWhen(true)] out IReadOnlyDictionary<string, FieldType>? types)
    {
        names = null;
        types = null;

        if (!root.TryGetProperty("fields", out var element) || element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var named = new List<string>(element.GetArrayLength());
        var typed = new Dictionary<string, FieldType>(StringComparer.Ordinal);

        foreach (var row in element.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object
                || !TryString(row, "name", out var name)
                || !TryString(row, "type", out var token)
                || !typed.TryAdd(name, FieldTypes.TryParse(token, out var type) ? type : FieldType.Secret))
            {
                return false;
            }

            named.Add(name);
        }

        names = named;
        types = typed;
        return true;
    }

    /// <summary>Reads a flag that only an explicit <c>true</c> may set.</summary>
    /// <remarks>
    /// <b>Absence is the negative, and the field is named for the answer that has to be earned.</b>
    /// <c>complete</c> is optional so the version need not bump (see <see cref="Version"/>), which
    /// means an approver from before this field existed sends a names reply without it — and that
    /// approver capped its listing at a thousand entries and said nothing. Reading absence as
    /// "complete" would turn its silence into a claim it never made. Read as "not complete" it is
    /// merely true. A field named <c>truncated</c> would have needed absence to mean <c>true</c>,
    /// which every later reader would have to relearn.
    /// </remarks>
    private static bool TrueOnly(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.True;

    private static string? Optional(JsonElement root, string name) =>
        TryString(root, name, out var value) ? value : null;

    /// <summary>A variable's type as <c>variable_type</c> names it by its token: none when absent, and no edit at all for a token no type has.</summary>
    private static bool TryVariableType(JsonElement root, out FieldType? type)
    {
        type = null;

        if (Optional(root, "variable_type") is not { } token)
        {
            return !root.TryGetProperty("variable_type", out _);
        }

        if (!FieldTypes.TryParse(token, out var named))
        {
            return false;
        }

        type = named;
        return true;
    }
}
