using Keypaste.Core.Audit;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ipc;

public static partial class ApproverProtocol
{
    /// <summary>A reply on its way out, and for one that gives a password, a code or a variable's value what it leaves through.</summary>
    /// <remarks>
    /// The listener writes nothing else, so each kind of reply is placed here on purpose: as one that can give such a value, whose encoder is
    /// this protocol's own and which throws without a release, ending its connection, or as one that gives none.
    /// </remarks>
    internal sealed class Outgoing
    {
        private readonly byte[] _frame;
        private readonly IRelease? _release;
        private readonly Func<ReleaseStop, byte[]>? _refuse;

        private Outgoing(byte[] frame, IRelease? release = null, Func<ReleaseStop, byte[]>? refuse = null) =>
            (_frame, _release, _refuse) = (frame, release, refuse);

        /// <summary>The encoded reply when it gives no value, and nothing for one that does.</summary>
        internal ReadOnlySpan<byte> WithoutValue => _release is null ? _frame : [];

        internal static Outgoing Of(CredentialReply reply) => Of(
            reply.Decision == AuditDecision.Granted || reply.Value is not null,
            reply.Release,
            () => Encode(reply),
            stop => Encode(new CredentialReply
            {
                Decision = AuditDecision.Denied,
                Method = stop.Method,
                Reason = stop.Reason,
                Entry = reply.Entry,
                Session = reply.Session,
                Recorded = stop.Recorded,
            }));

        internal static Outgoing Of(SetReply reply) => Of(
            reply.Decision == AuditDecision.Granted || reply.Fields.Count > 0,
            reply.Release,
            () => Encode(reply),
            stop => Encode(new SetReply
            {
                Decision = AuditDecision.Denied,
                Method = stop.Method,
                Reason = stop.Reason,
                Session = reply.Session,
                Recorded = stop.Recorded,
            }));

        internal static Outgoing Of(ValueReply reply) => Of(
            reply.Outcome == ValueOutcome.Released || reply.Value is not null,
            reply.Release,
            () => Encode(reply),
            stop => Encode(new ValueReply(AuditDecision.Denied, stop.Method, stop.Reason) { Recorded = stop.Recorded, Session = reply.Session }));

        internal static Outgoing Of(RunReply reply) => Of(
            reply.Set.Outcome == EnvOutcome.Resolved || reply.Set.Variables.Count > 0,
            reply.Release,
            () => Encode(reply),
            stop => Encode(reply.Stopped(stop.Method, stop.Reason) with { Recorded = stop.Recorded }));

        internal static Outgoing Of(BrowserFillReply reply) => Of(
            reply.Logins.Count > 0,
            reply.Release,
            () => Encode(reply),
            stop => Encode(new BrowserFillReply(OutcomeOf(stop), stop.Reason)));

        internal static Outgoing Of(BrowserCodeReply reply) => Of(
            reply.Outcome == BrowserOutcome.Done || reply.Code.Length > 0,
            reply.Release,
            () => Encode(reply),
            stop => Encode(new BrowserCodeReply(OutcomeOf(stop), stop.Reason)));

        internal static Outgoing Of(BrowserGenerateReply reply) => Of(
            reply.Password.Length > 0,
            reply.Release,
            () => Encode(reply),
            stop => Encode(new BrowserGenerateReply(OutcomeOf(stop), stop.Reason)));

        // The kinds that give no password, code or variable's value. Some carry names, usernames or addresses, each shown as its own rule allows.
        internal static Outgoing Of(AttachReply reply) => new(Encode(reply));

        internal static Outgoing Of(NamesReply reply) => new(Encode(reply));

        internal static Outgoing Of(FindReply reply) => new(Encode(reply));

        internal static Outgoing Of(ShownReply reply) => new(Encode(reply));

        internal static Outgoing Of(HandOverReply reply) => new(Encode(reply));

        internal static Outgoing Of(LockReply reply) => new(Encode(reply));

        internal static Outgoing Of(RulesChangeReply reply) => new(Encode(reply));

        internal static Outgoing Of(SaveReply reply) => new(Encode(reply));

        internal static Outgoing Of(ItemChangeReply reply) => new(Encode(reply));

        internal static Outgoing Of(ShareReceivedReply reply) => new(Encode(reply));

        internal static Outgoing Of(AttachmentPartReply reply) => new(Encode(reply));

        internal static Outgoing Of(BrowserReply reply) => new(Encode(reply));

        internal static Outgoing Of(BrowserListReply reply) => new(Encode(reply));

        internal static Outgoing Of(BrowserSaveReply reply) => new(Encode(reply));

        internal static Outgoing Of(BrowserHasCodeReply reply) => new(Encode(reply));

        internal static Outgoing Of(BrowserNeverSitesReply reply) => new(Encode(reply));

        internal static Outgoing? OtherVersion(ReadOnlySpan<byte> frame, Func<AttachClient, string> nameOf) => RefuseOtherVersion(frame, nameOf) is { } refusal ? new(refusal) : null;

        internal static Outgoing NoLookup() => new(EncodeNoLookup());

        // The one exception: a share's link, its passphrase and the token that ends it leave here unchecked, after the vault was seen unlocked. Stopping them means ending a link already made.
        internal static Outgoing Of(EditReply reply) => new(Encode(reply));

        /// <summary>Starts the release and gives the bytes to write now: the reply, or what is sent in place of a value that was stopped.</summary>
        internal byte[] Start()
        {
            if (_release?.Start() is not { } stop)
            {
                return _frame;
            }

            Clear();
            return _refuse!(stop);
        }

        internal void Clear() => CryptographicOperations.ZeroMemory(_frame);

        /// <exception cref="InvalidOperationException">It gives a value and has no release, so the connection ends with nothing sent.</exception>
        private static Outgoing Of(bool givesValue, IRelease? release, Func<byte[]> encode, Func<ReleaseStop, byte[]> refuse) =>
            !givesValue ? new Outgoing(encode())
            : release is null ? throw new InvalidOperationException("the value had no release to leave through")
            : new Outgoing(encode(), release, refuse);

        private static BrowserOutcome OutcomeOf(ReleaseStop stop) => stop.Method == AuditMethod.VaultLocked ? BrowserOutcome.Locked : BrowserOutcome.Refused;
    }
}
