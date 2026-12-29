using Keypaste.Core.Audit;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ipc;

public static partial class ApproverProtocol
{
    /// <summary>A reply on its way out, and for one that gives a value what it leaves through.</summary>
    /// <remarks>
    /// The only way to the bytes of a reply that can give a value: their encoders are this protocol's own, so such a reply sent
    /// any other way does not compile, and one that gives a value without a release throws here, which ends its connection.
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

        /// <summary>A reply of a kind that never gives a value.</summary>
        internal static Outgoing Plain(byte[] frame) => new(frame);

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
