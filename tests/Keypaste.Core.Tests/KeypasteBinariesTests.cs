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

    private string Write(string relative, byte[] bytes)
    {
        var path = Path.Combine(_folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
