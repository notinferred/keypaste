using System.Text;
using Keypaste.Core.Approval;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A refusal of what an agent can't find is two values: the reply, which is one whatever the cause, and what the person's log says of it.</summary>
[Trait("Level", "Unit")]
public sealed class UnfoundTests
{
    private static readonly RunRequest _run = new()
    {
        Program = "/bin/build",
        Command = ["build"],
        Directory = "/work",
        Project = "shop",
        Reason = "check the build",
        Exposure = ["**"],
        ClientName = "a tool",
        Vault = "vault",
        Session = "session",
    };

    /// <summary>Every kind of reply is sent as the same bytes whatever the log says, and its line has the log's words and not the reply's.</summary>
    [Fact]
    public void What_is_sent_is_the_same_whatever_the_log_says()
    {
        LoggedAs never = new(AuditMethod.Blocked, "SENTINEL-WHY-NEVER") { Entries = ["SENTINEL-ENTRY"], Items = ["SENTINEL-ITEM"], Decided = AuditDecider.OfRule("SENTINEL-RULE") };
        var missing = Unfound.Missing("no item answers to that name");

        var sent = Sent(never);

        Assert.Equal(Sent(missing), sent);
        Assert.All(sent, frame =>
        {
            Assert.DoesNotContain("SENTINEL", frame, StringComparison.Ordinal);
            Assert.Contains(ApproverHandler.NothingFound, frame, StringComparison.Ordinal);
        });

        Assert.All(
            new (AuditMethod, string, string?)[]
            {
                Line(Unfound.AsLogged(Unfound.Credential(never)) is var one ? (one.Method, one.Reason, one.Decided) : default),
                Line(Unfound.AsLogged(Unfound.Set(never)) is var set ? (set.Method, set.Reason, set.Decided) : default),
                Line(Unfound.AsLogged(Unfound.Save(never)) is var save ? (save.Method, save.Reason, save.Decided) : default),
                Line(Unfound.AsLogged(Unfound.Value(never)) is var value ? (value.Method, value.Reason, value.Decided) : default),
                Line(Unfound.AsLogged(Unfound.Run(_run, never)) is var run ? (run.Method, run.Reason, run.Decided) : default),
                Line(Unfound.AsLogged(new Ownership.SessionItemChanger.Decided(Unfound.ItemChange(never))) is var change ? (change.Reply.Method, change.Reply.Reason, change.By) : default),
            },
            line => Assert.Equal((AuditMethod.Blocked, "SENTINEL-WHY-NEVER", "SENTINEL-RULE"), line));

        static (AuditMethod, string, string?) Line((AuditMethod Method, string Reason, AuditDecider? Decided) line) => (line.Method, line.Reason, line.Decided?.Rule);
    }

    private static List<string> Sent(LoggedAs log) =>
    [
        .. new[]
        {
            Tests.Sent.Frame(Unfound.Credential(log)),
            Tests.Sent.Frame(Unfound.Set(log)),
            Tests.Sent.Frame(Unfound.Value(log)),
            Tests.Sent.Frame(Unfound.Run(_run, log)),
            ApproverProtocol.Encode(Unfound.Save(log)),
            ApproverProtocol.Encode(Unfound.ItemChange(log)),
        }.Select(frame => Encoding.UTF8.GetString(frame)),
    ];
}
