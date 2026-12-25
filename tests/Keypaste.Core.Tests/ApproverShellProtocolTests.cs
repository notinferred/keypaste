using System.Text;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A shell hook's messages on the owner's endpoint: a load request answered with an env reply, and a question whether the
/// shell's grant stands, whose reply has nowhere to carry a value.
/// </summary>
[Trait("Level", "Unit")]
public sealed class ApproverShellProtocolTests
{
    private static ShellLoadRequest Sent => new("billing", "dev", "/home/me/billing", ShellKind.Zsh, 4242)
    {
        Vault = "/v.kdbx",
        Session = "s1",
        ShellStart = 1_732_900_000_123_456,
        FileLines = ["DB ← DATABASE_URL"],
    };

    [Fact]
    public void A_load_request_round_trips_with_its_shell()
    {
        var frame = ApproverProtocol.Encode(Sent);

        Assert.Equal(ApproverMessageKind.ShellLoad, ApproverProtocol.KindOf(frame));
        Assert.True(ApproverProtocol.TryDecode(frame, out ShellLoadRequest? request));
        var sent = Sent;
        Assert.Equal(sent with { FileLines = null }, request with { FileLines = null });
        Assert.Equal(sent.FileLines, request.FileLines);
    }

    [Fact]
    public void A_load_request_is_written_in_wire_order_with_its_shell_as_a_word()
    {
        var request = new ShellLoadRequest("billing", "dev", "/d", ShellKind.PowerShell, 77) { Vault = "/v", Session = "s" };

        Assert.Equal(
            """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"billing","stage":"dev","directory":"/d","shell":"powershell","shell_pid":77}""",
            Encoding.UTF8.GetString(ApproverProtocol.Encode(request)));
    }

    /// <summary>The question names the same shell and stage under its own kind, so no load handler can read it as a load.</summary>
    [Fact]
    public void The_alive_question_is_its_own_kind_and_never_reads_as_a_load()
    {
        var frame = ApproverProtocol.EncodeAlive(Sent);

        Assert.Equal(ApproverMessageKind.ShellAlive, ApproverProtocol.KindOf(frame));
        Assert.False(ApproverProtocol.TryDecode(frame, out ShellLoadRequest? _));
        Assert.True(ApproverProtocol.TryDecodeAlive(frame, out var asked));
        Assert.Equal(4242, asked.ShellPid);
        Assert.False(ApproverProtocol.TryDecodeAlive(ApproverProtocol.Encode(Sent), out _));
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "the vault is locked")]
    public void The_alive_reply_round_trips_and_carries_only_a_yes_or_no(bool alive, string reason)
    {
        var frame = ApproverProtocol.Encode(new ShellAliveReply(alive, reason));

        Assert.True(ApproverProtocol.TryDecode(frame, out ShellAliveReply? reply));
        Assert.Equal(new ShellAliveReply(alive, reason), reply);
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new ShellAliveReply(alive, reason) { Held = true }), out ShellAliveReply? held));
        Assert.Equal(new ShellAliveReply(alive, reason) { Held = true }, held);
        Assert.Equal(
            $$"""{"v":3,"kind":"shell-alive","alive":{{(alive ? "true" : "false")}},"reason":"{{reason}}"}""",
            Encoding.UTF8.GetString(frame));
    }

    /// <summary>A reply that does not say alive, or says it as anything but <c>true</c>, is no grant.</summary>
    [Theory]
    [InlineData("""{"v":3,"kind":"shell-alive","reason":""}""")]
    [InlineData("""{"v":3,"kind":"shell-alive","alive":"true","reason":""}""")]
    [InlineData("""{"v":3,"kind":"shell-alive","alive":1,"reason":""}""")]
    public void An_alive_reply_without_an_explicit_true_is_no_grant(string json)
    {
        Assert.True(ApproverProtocol.TryDecode(Encoding.UTF8.GetBytes(json), out ShellAliveReply? reply));
        Assert.False(reply.Alive);
    }

    public static TheoryData<string> Malformed => new()
    {
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"dev","directory":"/d","shell":"cmd","shell_pid":7}""",
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"dev","directory":"/d","shell":"zsh","shell_pid":1}""",
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"dev","directory":"/d","shell":"zsh","shell_pid":-5}""",
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"dev","directory":"/d","shell":"zsh","shell_pid":"7"}""",
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"dev","directory":"/d","shell":"zsh"}""",
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"no such stage!","directory":"/d","shell":"zsh","shell_pid":7}""",
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","directory":"/d","shell":"zsh","shell_pid":7}""",
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"dev","directory":"/d","shell":"zsh","shell_pid":7,"shell_start":"now"}""",
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"dev","directory":"/d","shell":"zsh","shell_pid":7,"shell_start":1.5}""",
        """{"v":3,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"dev","directory":"/d","shell":"zsh","shell_pid":7,"file_lines":[null]}""",
        """{"v":3,"kind":"shell-load","project":"p","stage":"dev","directory":"/d","shell":"zsh","shell_pid":7}""",
        """{"v":1,"kind":"shell-load","vault":"/v","session":"s","project":"p","stage":"dev","directory":"/d","shell":"zsh","shell_pid":7}""",
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void A_malformed_load_request_is_refused_rather_than_guessed(string json) =>
        Assert.False(ApproverProtocol.TryDecode(Encoding.UTF8.GetBytes(json), out ShellLoadRequest? _));

    [Fact]
    public void File_lines_past_the_frame_bounds_are_refused()
    {
        var tooLong = Sent with { FileLines = [new string('x', ApproverWire.MaximumFileLineLength + 1)] };
        var tooMany = Sent with { FileLines = [.. Enumerable.Repeat("A ← B", ApproverWire.MaximumEnvListLength + 1)] };

        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(tooLong), out ShellLoadRequest? _));
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(tooMany), out ShellLoadRequest? _));
    }

    [Theory]
    [InlineData(ShellKind.Zsh, "zsh", true)]
    [InlineData(ShellKind.Zsh, "bash", false)]
    [InlineData(ShellKind.Bash, "bash", true)]
    [InlineData(ShellKind.Bash, "sh", false)]
    [InlineData(ShellKind.Fish, "fish", true)]
    [InlineData(ShellKind.PowerShell, "pwsh", true)]
    [InlineData(ShellKind.PowerShell, "powershell", true)]
    [InlineData(ShellKind.PowerShell, "cmd", false)]
    [InlineData(ShellKind.Unknown, "zsh", false)]
    public void Each_kind_runs_as_its_own_programs_only(ShellKind kind, string program, bool runs) =>
        Assert.Equal(runs, kind.RunsAs(program));

    /// <summary>A refusal's code travels with it, and a reply from an owner that sends none reads as no code.</summary>
    [Fact]
    public void An_env_replys_refusal_code_round_trips()
    {
        var busy = new EnvReply(EnvResolved.Refused("billing", EnvOutcome.Declined, profile: "dev"), "busy") { Refusal = AuditMethod.Busy };
        var plain = new EnvReply(EnvResolved.Refused("billing", EnvOutcome.Declined, profile: "dev"), "no");

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(busy), out EnvReply? decoded));
        Assert.Equal(AuditMethod.Busy, decoded.Refusal);
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(plain), out EnvReply? none));
        Assert.Null(none.Refusal);
        Assert.DoesNotContain("method", Encoding.UTF8.GetString(ApproverProtocol.Encode(plain)), StringComparison.Ordinal);
    }
}
