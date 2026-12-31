using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Tests;

/// <summary>The bytes of a reply that can give a value, sent as its owner's listener sends it, through a release that always starts unless the reply has its own.</summary>
internal static class Sent
{
    internal static byte[] Frame(CredentialReply reply) => ApproverProtocol.Outgoing.Of(reply with { Release = reply.Release ?? new OpenRelease() }).Start();

    internal static byte[] Frame(SetReply reply) => ApproverProtocol.Outgoing.Of(reply with { Release = reply.Release ?? new OpenRelease() }).Start();

    internal static byte[] Frame(ValueReply reply) => ApproverProtocol.Outgoing.Of(reply with { Release = reply.Release ?? new OpenRelease() }).Start();

    internal static byte[] Frame(RunReply reply) => ApproverProtocol.Outgoing.Of(reply with { Release = reply.Release ?? new OpenRelease() }).Start();

    internal static byte[] Frame(BrowserFillReply reply) => ApproverProtocol.Outgoing.Of(reply with { Release = reply.Release ?? new OpenRelease() }).Start();

    internal static byte[] Frame(BrowserCodeReply reply) => ApproverProtocol.Outgoing.Of(reply with { Release = reply.Release ?? new OpenRelease() }).Start();

    internal static byte[] Frame(BrowserGenerateReply reply) => ApproverProtocol.Outgoing.Of(reply with { Release = reply.Release ?? new OpenRelease() }).Start();
}
