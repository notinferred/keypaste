using System.IO.Pipes;
using System.Security.Cryptography;
using Keypaste.Core.Approval;
using Keypaste.Core.Ipc;
using Keypaste.Local;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A prompt names the requester as it named itself, with the app keypaste read that in when the program on the owner's pipe
/// is keypaste's own, as the system says; it checks nothing of the name (THREATS.md T-3).
/// </summary>
[Trait("Level", "Integration")]
public sealed class RequesterIdentityTests : IDisposable
{
    private const string _bridge = "/Applications/keypaste.app/Contents/MacOS/keypaste";
    private const string _claude = "/Users/maya/.local/share/claude/versions/2.0.14";
    private const string _terminal = "/System/Applications/Utilities/Terminal.app/Contents/MacOS/Terminal";

    private readonly string _folder = Directory.CreateTempSubdirectory("keypaste-binaries-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static PeerLineage Lineage(bool keypaste, params string[] ancestors) => new(_bridge, keypaste, ancestors);

    [Fact]
    public void Keypaste_on_the_pipe_names_the_app_its_requester_runs_in()
    {
        var identity = RequesterIdentity.Of(Lineage(true, _claude, "/bin/zsh", "/usr/bin/login", _terminal), "claude-code");

        Assert.Equal(("claude-code", "Terminal"), (identity.Agent, identity.App));
        Assert.Equal($"{_bridge}, started by {_claude}", identity.Process);
    }

    [Theory]
    [InlineData("another program on the pipe")]
    [InlineData("no parent the system could read")]
    [InlineData("outside a connection")]
    public void Anything_else_names_no_app(string why)
    {
        var lineage = why switch
        {
            "another program on the pipe" => Lineage(false, _claude, _terminal),
            "no parent the system could read" => Lineage(true),
            _ => null,
        };

        var identity = RequesterIdentity.Of(lineage, "claude-code");

        Assert.Equal(("claude-code", null), (identity.Agent, identity.App));
    }

    [Fact]
    public void An_app_bundle_is_named_by_its_bundle_and_a_Windows_terminal_in_words()
    {
        var cursor = RequesterIdentity.Of(Lineage(true, "/Applications/Cursor.app/Contents/Frameworks/Cursor Helper (Plugin).app/Contents/MacOS/Cursor Helper (Plugin)", "/Applications/Cursor.app/Contents/MacOS/Cursor"), "cursor");
        var windows = RequesterIdentity.Of(Lineage(true, @"C:\Users\maya\.local\bin\claude.exe", @"C:\Program Files\PowerShell\7\pwsh.exe", @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal\WindowsTerminal.exe", @"C:\Windows\explorer.exe"), "claude-code");

        Assert.Equal("Cursor", cursor.App);
        Assert.Equal("Windows Terminal", windows.App);
    }

    [Fact]
    public void A_parent_that_started_after_its_child_ends_the_walk_as_a_reused_id()
    {
        var tree = new FakeTree(
            new ProcessFacts(40, _bridge, 30, Started: 100),
            new ProcessFacts(30, _claude, 20, Started: 90),
            new ProcessFacts(20, _terminal, 10, Started: 95),
            new ProcessFacts(10, "/sbin/launchd", 1, Started: 1));

        var lineage = PeerLineage.Read(40, _bridge, tree, path => path == _bridge);

        Assert.True(lineage.IsKeypaste);
        Assert.Equal([_claude], lineage.Ancestors);
        Assert.Same(PeerLineage.Unknown, PeerLineage.Read(null, _bridge, tree, _ => true));
    }

    [Fact]
    public void Keypaste_is_its_own_file_or_one_of_the_same_bytes_and_nothing_else()
    {
        var shipped = Write("shipped/keypaste", [1, 2, 3, 4]);
        var mounted = Write("mount/keypaste", [1, 2, 3, 4]);
        var other = Write("other/keypaste", [1, 2, 3, 5]);
        var binaries = new KeypasteBinaries([shipped, Path.Combine(_folder, "missing")]);

        Assert.True(binaries.Holds(shipped));
        Assert.True(binaries.Holds(mounted));
        Assert.False(binaries.Holds(other));
        Assert.False(binaries.Holds(Path.Combine(_folder, "nowhere")));
        Assert.False(new KeypasteBinaries([]).Holds(shipped));
    }

    /// <summary>The system's own reading of this test's process: its program, and a parent that started before it.</summary>
    [Fact]
    public void The_system_names_this_process_and_its_parent()
    {
        var self = SystemProcessTree.Instance.Read(Environment.ProcessId);

        Assert.NotNull(self);
        Assert.Equal(PathIdentity.Canonical(Environment.ProcessPath!), PathIdentity.Canonical(self.Path!), StringComparer.FromComparison(PathIdentity.Comparison));
        Assert.True(self.Parent > 0);
        Assert.True(SystemProcessTree.Instance.Read(self.Parent!.Value) is { Started: { } parentStarted } && parentStarted <= self.Started);
        Assert.Null(SystemProcessTree.Instance.Read(-1));
    }

    /// <summary>A run a task runner starts is still the terminal's, so concurrently or make under Terminal asks once and not each time.</summary>
    [Theory]
    [InlineData("/usr/bin/make")]
    [InlineData("/usr/local/bin/node")]
    [InlineData("/opt/homebrew/bin/pnpm")]
    public void A_task_runner_between_keypaste_and_the_terminal_leaves_the_app_named(string runner) =>
        Assert.Equal("Terminal", RequesterIdentity.AppOf([runner, "/bin/zsh", "/usr/bin/login", _terminal]));

    /// <summary>On a real pipe the caller here is the test host, not keypaste, so its prompts name no app.</summary>
    [Fact]
    public async Task A_caller_on_the_pipe_that_is_not_keypaste_is_read_and_names_no_app()
    {
        var name = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Task.WhenAll(server.WaitForConnectionAsync(Token), client.ConnectAsync(Token));

        var (caller, lineage) = PipeCaller.Identify(server);

        Assert.Equal(Environment.ProcessId, caller.Pid);
        Assert.False(lineage.IsKeypaste);
        Assert.NotEmpty(lineage.Ancestors);
        Assert.Null(RequesterIdentity.Of(lineage, "claude-code").App);
    }

    private string Write(string relative, byte[] bytes)
    {
        var path = Path.Combine(_folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private sealed class FakeTree(params ProcessFacts[] processes) : IProcessTree
    {
        public ProcessFacts? Read(int pid) => processes.FirstOrDefault(process => process.Pid == pid);
    }
}
