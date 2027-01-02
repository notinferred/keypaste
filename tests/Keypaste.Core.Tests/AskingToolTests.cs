using System.Diagnostics;
using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Clients;
using Keypaste.Core.Ownership;
using Keypaste.Local;
using Keypaste.Messages.Ipc;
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
            var hex = named.ToHex();
            Assert.Equal(64, hex.Length);
            Assert.Equal(named, System.Runtime.InteropServices.MemoryMarshal.Read<MacAuditToken>(Convert.FromHexString(hex)));
            Assert.Null(RunningProgram.Of(peer with { Token = null }));
        }
    }

    /// <summary>A program whose file is deleted or replaced while it runs, as one that updates itself is, still goes on, and ends once its process does.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_running_program_goes_on_without_its_file(bool isReplaced)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && !isReplaced, "Windows doesn't delete the file of a running program");
        var directory = Directory.CreateTempSubdirectory("keypaste-asking-tool-").FullName;
        var program = Path.Combine(directory, Path.GetFileName(Reporter.Path));

        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(Reporter.Path)!))
        {
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        }

        using var child = Process.Start(new ProcessStartInfo(program, ["--print", "ready", "--sleep", "60"]) { UseShellExecute = false, RedirectStandardOutput = true })!;

        try
        {
            Assert.Equal("ready", await child.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
            var peer = new InputPeer(child.Id, SystemProcessTree.Instance.Read(child.Id)!.Started!.Value, OperatingSystem.IsMacOS() ? MacPeers.TokenOf(child.Id) : null);
            AgentRuns runs = new();
            Assert.True(runs.IsLive(peer));

            if (isReplaced)
            {
                File.Move(program, program + ".old");
                File.Copy(Reporter.Path, program);

                if (!OperatingSystem.IsWindows())
                {
                    File.Delete(program + ".old");
                }
            }
            else
            {
                File.Delete(program);
            }

            Assert.True(runs.IsLive(peer));
            Assert.Equal(child.Id, AuditCaller.AskerOf(peer).Pid);
            Assert.False(runs.IsLive(peer with { Started = peer.Started + 1 }));
            Assert.Null(RunningProgram.Of(peer with { Started = peer.Started + 1 }));

            child.Kill();
            await child.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.False(runs.IsLive(peer));
        }
        finally
        {
            child.Kill();
            await child.WaitForExitAsync(CancellationToken.None);
            child.Dispose();
            await DeleteAsync(directory);
        }
    }

    // Windows can hold a program's file for a moment after its process has ended.
    private static async Task DeleteAsync(string directory)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 100)
            {
                await Task.Delay(50, CancellationToken.None);
            }
        }
    }

    [Fact]
    public void The_asker_comes_from_the_system_on_macos_and_from_the_bridge_elsewhere()
    {
        var self = SystemProcessTree.Instance.Read(Environment.ProcessId)!;
        var peer = new InputPeer(Environment.ProcessId, self.Started!.Value, OperatingSystem.IsMacOS() ? MacPeers.TokenOf(Environment.ProcessId) : null);
        var caller = AuditCaller.Of(7, "/somewhere/keypaste", null, null);
        var bridge = new AttachRequest("/v.kdbx") { Client = new AttachClient("claude-code", null, "claude-code"), Asker = peer };
        var nobody = AuditCaller.Of(null, null, null, null);

        // No client is never a bridge, so nothing is read, on any system.
        Assert.Null(PipeCaller.Through(caller, isKeypaste: true, bridge with { Client = null }, peer).Asker);

        if (OperatingSystem.IsMacOS())
        {
            // What the app itself found at the bridge's input is used; the asker the bridge put in the attachment is ignored.
            Assert.Equal(Environment.ProcessId, PipeCaller.Through(caller, isKeypaste: true, bridge with { Asker = null }, peer).Asker?.Pid);
            Assert.Equal(nobody, PipeCaller.Through(caller, isKeypaste: true, bridge, found: null).Asker);
            Assert.Equal(nobody, PipeCaller.Through(caller, isKeypaste: false, bridge, found: null).Asker);
        }
        else
        {
            // Only keypaste's own bridge is believed about its input; another caller is told nothing.
            Assert.Equal(Environment.ProcessId, PipeCaller.Through(caller, isKeypaste: true, bridge, found: null).Asker?.Pid);
            Assert.Equal(nobody, PipeCaller.Through(caller, isKeypaste: false, bridge, found: null).Asker);
            Assert.Equal(nobody, PipeCaller.Through(caller, isKeypaste: true, bridge with { Asker = null }, found: null).Asker);
        }
    }

    /// <summary>The app reads who holds a process's standard input itself, and tells one holder from two: a tool starting may share that input for a moment, and only its single real holder names it.</summary>
    [Theory]
    [InlineData("socket")]
    [InlineData("pipe")]
    public void The_single_holder_of_a_processs_input_is_read_from_the_system(string over)
    {
        Assert.SkipWhen(!OperatingSystem.IsMacOS(), "the app reads the holder from the system only on macOS");

        using var controller = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Reporter.Path, ["--input-topology", over])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;

        try
        {
            var bridge = int.Parse(Line(controller, "bridge "), System.Globalization.CultureInfo.InvariantCulture);

            // One holder: the controller alone holds the other end of the child's input, and names it.
            var one = InputPeer.HolderOfInput(bridge);
            Assert.NotNull(one);
            Assert.Equal(controller.Id, one.Pid);
            Assert.Equal(Reporter.Path, RunningProgram.Of(one)?.Path);

            // Read again before each request, so whoever takes the input over is never the tool found before.
            var token = OperatingSystem.IsMacOS() ? MacPeers.TokenOf(bridge) : null;
            var peer = new PipePeer(bridge, SystemProcessTree.Instance.Read(bridge)!.Path, token);
            IPipeCaller caller = new PipeCaller(AuditCaller.Of(bridge, peer.Path, null, null), IsKeypaste: true, Found: null) { Bridge = peer, Binaries = new KeypasteBinaries([peer.Path!]) };
            caller = Asking(caller, controller.Id);
            Assert.Same(caller, Asking(caller, controller.Id));

            // Two holders: a second program shares that end while it is held, and no one holder can be named.
            controller.StandardInput.WriteLine("share");
            Line(controller, "shared");
            Assert.Null(InputPeer.HolderOfInput(bridge));
            caller = Asking(caller, null);

            // One again: once the sharer is gone, the single holder is named once more.
            controller.StandardInput.WriteLine("unshare");
            Line(controller, "unshared");
            Assert.Equal(controller.Id, InputPeer.HolderOfInput(bridge)?.Pid);
            Asking(caller, controller.Id);

            controller.StandardInput.WriteLine("quit");
        }
        finally
        {
            if (!controller.WaitForExit(5000))
            {
                controller.Kill(entireProcessTree: true);
            }
        }
    }

    private static IPipeCaller Asking(IPipeCaller caller, int? expected)
    {
        var now = caller.Through(new AttachRequest("/v.kdbx") { Client = new AttachClient("claude-code", null, "claude-code") });
        Assert.Equal(expected, ((PipeCaller)now).Caller.Asker?.Pid);

        // What a permission is tied to is the run of that same program.
        now.SetCurrent();
        Assert.Equal(expected, PipeCaller.CurrentRun?.Pid);

        // What tells its window is the process at the other end, which the system reads and no message says.
        Assert.Same(((PipeCaller)now).Bridge, PipeCaller.CurrentBridge);
        Assert.NotNull(PipeCaller.CurrentBridge);
        return now;
    }

    private static string Line(System.Diagnostics.Process process, string starting)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();

        while (deadline.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (process.StandardOutput.ReadLine() is { } line && line.StartsWith(starting, StringComparison.Ordinal))
            {
                return line[starting.Length..];
            }
        }

        Assert.Fail($"the helper never printed a line starting '{starting}'");
        return string.Empty;
    }

    [Fact]
    public void An_attachment_carries_only_the_process_id_and_start_time_when_the_bridge_names_an_asker()
    {
        var peer = new InputPeer(40, 1798659025281821, null);
        var sent = new AttachRequest("/v.kdbx") { Client = new AttachClient("a", null, null), Asker = peer };
        var frame = ApproverProtocol.Encode(sent);

        Assert.Equal(frame, ApproverProtocol.Encode(sent with { Asker = peer with { Token = new MacAuditToken() } }));
        Assert.True(ApproverProtocol.TryDecode(frame, out AttachRequest? read));
        Assert.Equal(peer, read.Asker);
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(sent with { Asker = null }), out AttachRequest? unnamed));
        Assert.Null(unnamed.Asker);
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
