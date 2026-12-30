using System.IO.Pipes;
using System.Security.Cryptography;
using Keypaste.Core.Ipc;
using Keypaste.Local;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Whose word an owner takes on the AI tool that asks: only that of the program it ships beside itself.</summary>
[Trait("Level", "Integration")]
public sealed class KeypasteBinariesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("keypaste-binaries-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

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

    /// <summary>On a real pipe the caller here is the test host, which is read and is not keypaste.</summary>
    [Fact]
    public async Task A_caller_on_the_pipe_that_is_not_keypaste_is_read_and_is_not_taken_for_it()
    {
        var name = "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Task.WhenAll(server.WaitForConnectionAsync(Token), client.ConnectAsync(Token));

        var (caller, isKeypaste) = PipeCaller.Identify(server);

        Assert.Equal(Environment.ProcessId, caller.Pid);
        Assert.NotNull(caller.Path);
        Assert.False(isKeypaste);
    }

    /// <summary>A program that puts keypaste's file in its own place once it runs is still not keypaste.</summary>
    [Fact]
    public void A_program_that_swaps_its_file_for_keypastes_is_not_taken_for_it()
    {
        // Each runs until it is ended, waiting for its input. A byte after its end makes the second another program on Windows.
        var (genuineProgram, otherProgram) = OperatingSystem.IsWindows() ? (Environment.GetEnvironmentVariable("ComSpec")!, Environment.GetEnvironmentVariable("ComSpec")!) : ("/bin/cat", "/usr/bin/tee");
        var keypaste = Copy(genuineProgram, "shipped/keypaste.exe");
        var stranger = Copy(otherProgram, "elsewhere/keypaste.exe");

        if (OperatingSystem.IsWindows())
        {
            File.AppendAllText(stranger, "x");
        }

        var binaries = new KeypasteBinaries([keypaste]);

        using var genuine = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(keypaste) { RedirectStandardInput = true })!;
        using var posing = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(stranger) { RedirectStandardInput = true })!;

        try
        {
            // Windows lets a program that runs be renamed, not replaced.
            File.Move(stranger, stranger + ".old");
            File.Copy(keypaste, stranger);

            Assert.True(binaries.Holds(stranger));
            Assert.False(genuine.HasExited || posing.HasExited);
            Assert.True(binaries.Runs(Peer(genuine.Id, SystemProcessTree.Instance.Read(genuine.Id)!.Path!)));
            Assert.False(binaries.Runs(Peer(posing.Id, stranger)));
            Assert.False(binaries.Runs(Peer(posing.Id, SystemProcessTree.Instance.Read(posing.Id)!.Path!)));
        }
        finally
        {
            genuine.Kill();
            posing.Kill();
            genuine.WaitForExit();
            posing.WaitForExit();
        }

        static PipePeer Peer(int pid, string path) => new(pid, path, OperatingSystem.IsMacOS() ? MacPeers.TokenOf(pid) : null);
    }

    private string Copy(string program, string relative)
    {
        var path = Path.Combine(_folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(program, path);
        return path;
    }

    private string Write(string relative, byte[] bytes)
    {
        var path = Path.Combine(_folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
