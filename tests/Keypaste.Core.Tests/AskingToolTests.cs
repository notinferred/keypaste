using Keypaste.Core.Audit;
using Keypaste.Core.Clients;
using Keypaste.Core.Ipc;
using Keypaste.Local;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Who made the AI tool that asks is said only from what the system says of the running program, and is unknown otherwise (THREATS.md T-3).</summary>
[Trait("Level", "Unit")]
public sealed class AskingToolTests
{
    private const string _anthropic = "Q6L2SF6YDW";
    private const string _anthropicOnWindows = "CN=\"Anthropic, PBC\", O=\"Anthropic, PBC\", L=San Francisco, S=California, C=US";
    private const string _path = "/opt/tools/claude";

    [Theory]
    [InlineData("claude-code", CallerSignature.Valid, _anthropic, "Signed by Anthropic")]
    [InlineData("claude-code", CallerSignature.Valid, _anthropicOnWindows, "Signed by Anthropic")]
    [InlineData("codex", CallerSignature.Valid, "2DC432GLL2", "Signed by OpenAI")]
    [InlineData("my-helper", CallerSignature.Valid, _anthropic, "Signed by Anthropic")]
    [InlineData("claude-code", CallerSignature.Valid, "2DC432GLL2", "Not signed by Anthropic. It may be something else.")]
    [InlineData("claude-code", CallerSignature.Valid, null, "Not signed by Anthropic. It may be something else.")]
    [InlineData("claude-code", CallerSignature.Invalid, _anthropic, "Any program can use this name.")]
    [InlineData("claude-code", CallerSignature.AdHoc, null, "Not signed by Anthropic. It may be something else.")]
    [InlineData("claude-code", CallerSignature.NotSigned, null, "Not signed by Anthropic. It may be something else.")]
    [InlineData("claude-code", CallerSignature.Valid, "CN=\"x, O=Anthropic, PBC\", O=Someone Else, C=US", "Not signed by Anthropic. It may be something else.")]
    [InlineData("claude-code", CallerSignature.Valid, "CN=x, O=\"Anthropic, PBC Ltd\", C=US", "Not signed by Anthropic. It may be something else.")]
    [InlineData("claude-code", CallerSignature.Valid, "HX7739G8FX", "Not signed by Anthropic. It may be something else.")]
    [InlineData("cursor", CallerSignature.Valid, "CN=\"Anysphere, Inc.\", O=\"Anysphere, Inc.\", L=San Francisco, S=California, C=US", "Signed by Anysphere")]
    [InlineData("cursor", CallerSignature.Valid, "CN=OpenJS Foundation, O=OpenJS Foundation, L=San Francisco, S=California, C=US", "Any program can use this name.")]
    [InlineData("claude-code", CallerSignature.Unknown, null, "Any program can use this name.")]
    [InlineData("claude-code", null, null, "Any program can use this name.")]
    [InlineData("gemini-cli", CallerSignature.Valid, "HX7739G8FX", "Any program can use this name.")]
    [InlineData("my-helper", CallerSignature.NotSigned, null, "Any program can use this name.")]
    [InlineData(null, CallerSignature.Valid, "someone", "Any program can use this name.")]
    public void The_maker_is_said_only_when_its_own_signature_says_so(string? name, CallerSignature? signature, string? signer, string words) =>
        Assert.Equal(words, AgentMaker.Of(name, signature, signer).Words);

    [Fact]
    public void A_process_that_ended_or_whose_id_another_took_is_nobody()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "a file or a token of a real process is read there");
        var peer = new InputPeer(40, 100, null);

        Assert.Equal(_path, RunningProgram.Of(peer, new FakeTree(new ProcessFacts(40, _path, 1, 100)), null)?.Path);
        Assert.Null(RunningProgram.Of(peer, new FakeTree(new ProcessFacts(40, _path, 1, 101)), null));
        Assert.Null(RunningProgram.Of(peer, new FakeTree(), null));
    }

    /// <summary>This test's own process, read as the owner reads a tool's, and refused once its start is another's.</summary>
    [Fact]
    public void A_running_program_is_read_from_the_system_and_not_once_its_start_differs()
    {
        var self = SystemProcessTree.Instance.Read(Environment.ProcessId)!;
        var token = OperatingSystem.IsMacOS() ? MacPeers.TokenOf(Environment.ProcessId) : null;
        var peer = new InputPeer(Environment.ProcessId, self.Started!.Value, token);

        Assert.Equal(self.Path, RunningProgram.Of(peer)?.Path);
        Assert.Null(RunningProgram.Of(peer with { Started = peer.Started + 1 }));

        if (token is { } named)
        {
            Assert.True(MacAuditToken.TryParse(named.ToHex(), out var read) && read == named);
            Assert.Null(RunningProgram.Of(peer with { Token = null }));
        }
    }

    [Fact]
    public void Only_keypastes_own_bridge_is_believed_about_its_input()
    {
        var self = SystemProcessTree.Instance.Read(Environment.ProcessId)!;
        var peer = new InputPeer(Environment.ProcessId, self.Started!.Value, OperatingSystem.IsMacOS() ? MacPeers.TokenOf(Environment.ProcessId) : null);
        var caller = AuditCaller.Of(7, "/somewhere/keypaste", null, null);
        var bridge = new AttachRequest("/v.kdbx") { Client = new AttachClient("claude-code", null, "claude-code"), Asker = peer };
        var nobody = AuditCaller.Of(null, null, null, null);

        Assert.Equal(Environment.ProcessId, PipeCaller.Through(caller, isKeypaste: true, bridge).Asker?.Pid);
        Assert.Equal(nobody, PipeCaller.Through(caller, isKeypaste: false, bridge).Asker);
        Assert.Equal(nobody, PipeCaller.Through(caller, isKeypaste: true, bridge with { Asker = null }).Asker);
        Assert.Null(PipeCaller.Through(caller, isKeypaste: true, bridge with { Client = null }).Asker);
    }

    [Fact]
    public void An_attachment_carries_who_the_bridge_found_and_an_older_one_carries_nobody()
    {
        Assert.True(MacAuditToken.TryParse(new string('a', MacAuditToken.HexLength), out var token));
        var sent = new AttachRequest("/v.kdbx") { Client = new AttachClient("a", null, null), Asker = new InputPeer(40, 1798659025281821, token) };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent), out AttachRequest? read));
        Assert.Equal(sent.Asker, read.Asker);
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent with { Asker = null }), out AttachRequest? older));
        Assert.Null(older.Asker);
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent with { Asker = new InputPeer(0, 1, null) }), out AttachRequest? _));
    }

    /// <summary>A real program with a real maker, read as it runs: Node.js, which its foundation signs on macOS and Windows.</summary>
    [Fact]
    public void A_signed_program_is_read_with_its_signer_while_it_runs()
    {
        Assert.SkipWhen(OperatingSystem.IsLinux(), "Linux has no signature to read");
        var file = Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator).Select(folder => Path.Combine(folder, OperatingSystem.IsWindows() ? "node.exe" : "node")).FirstOrDefault(File.Exists);
        Assert.SkipWhen(file is null, "needs Node.js");

        using var node = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file!, ["-e", "setTimeout(() => {}, 60000)"]))!;

        try
        {
            var peer = new InputPeer(node.Id, SystemProcessTree.Instance.Read(node.Id)!.Started!.Value, OperatingSystem.IsMacOS() ? MacPeers.TokenOf(node.Id) : null);
            var read = AuditCaller.AskerOf(peer);
            Assert.SkipWhen(read.Signature == CallerSignature.AdHoc, "this Node.js was built by a package manager");

            Assert.Equal(CallerSignature.Valid, read.Signature);
            Assert.True(ToolMaker.Node.Signed(read.Signer!), read.Signer);
        }
        finally
        {
            node.Kill();
        }
    }

    private sealed class FakeTree(params ProcessFacts[] processes) : IProcessTree
    {
        public ProcessFacts? Read(int pid) => processes.FirstOrDefault(process => process.Pid == pid);
    }
}
