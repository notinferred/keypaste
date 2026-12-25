using System.Diagnostics;
using System.Text;
using Keypaste.Core.Launch;
using Keypaste.Core.Shell;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A File variable reaches a run as a path to content keypaste serves from memory, never as its value and never on disk (SECURITY.md
/// law 4): a memfd on Linux, a FIFO in a folder of its own on macOS and a named pipe on Windows, each read whole on every open, and
/// gone when the run ends. Each system's server is tested on that system's runner.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ServedFilesTests
{
    private static readonly byte[] _content = Encoding.UTF8.GetBytes("-----BEGIN SENTINEL FILE-----\nSENTINEL-SERVED-FILE\n-----END SENTINEL FILE-----\n");

    private static IReadOnlyList<EnvVariable> Set(byte[] content) =>
        [new EnvVariable("REGION", "eu-west-1"), new EnvVariable("DEPLOY_KEY", Convert.ToBase64String(content)) { IsFile = true }];

    [Fact]
    public void Each_open_reads_the_whole_content_until_it_is_disposed()
    {
        Assert.True(ServedFiles.TryServe(Set(_content), out var served, out var error), error);
        string path;

        using (served)
        {
            var over = served.Over(Set(_content));
            path = Assert.Single(over, variable => variable.Key == "DEPLOY_KEY").Value;

            Assert.Equal("eu-west-1", Assert.Single(over, variable => variable.Key == "REGION").Value);
            Assert.All(over, variable => Assert.False(variable.IsFile));
            Assert.Equal(_content, File.ReadAllBytes(path));
            Assert.Equal(_content, File.ReadAllBytes(path));
        }

        Assert.False(Exists(path));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void On_Linux_it_is_a_sealed_memfd_only_its_owner_reads_through_keypastes_own_process()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a memfd is Linux's");

        Assert.True(ServedFiles.TryServe(Set(_content), out var served, out var error), error);

        using (served)
        {
            var path = served.Over(Set(_content)).Single(variable => variable.Key == "DEPLOY_KEY").Value;

            Assert.StartsWith($"/proc/{Environment.ProcessId}/fd/", path, StringComparison.Ordinal);
            Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(path));
            // Opened, since the path itself is a link whose own length is its target's name.
            using (var opened = File.OpenHandle(path))
            {
                Assert.Equal(_content.Length, RandomAccess.GetLength(opened));
            }

            Assert.StartsWith("/memfd:", new FileInfo(path).LinkTarget, StringComparison.Ordinal);
            Assert.ThrowsAny<Exception>(() =>
            {
                using var writing = File.OpenWrite(path);
                writing.WriteByte(0);
                writing.Flush();
            });
        }
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void On_macOS_it_is_a_0600_FIFO_alone_in_a_0700_folder_that_is_removed_after()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "the FIFO is macOS's");

        Assert.True(ServedFiles.TryServe(Set(_content), out var served, out var error), error);
        string folder;

        using (served)
        {
            var path = served.Over(Set(_content)).Single(variable => variable.Key == "DEPLOY_KEY").Value;
            folder = Path.GetDirectoryName(path)!;

            Assert.Equal([path], Directory.GetFileSystemEntries(folder));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Assert.Equal(0, new FileInfo(path).Length);
            Assert.True(Ran("/bin/sh", ["-c", "test -p \"$1\"", "sh", path]).Succeeded);
        }

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void On_Windows_it_is_a_named_pipe_of_this_computer_that_is_gone_after()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the named pipe is Windows's");

        Assert.True(ServedFiles.TryServe(Set(_content), out var served, out var error), error);
        string path;

        using (served)
        {
            path = served.Over(Set(_content)).Single(variable => variable.Key == "DEPLOY_KEY").Value;

            Assert.Matches(@"^\\\\\.\\pipe\\keypaste-file-[0-9a-f]{32}$", path);

            // A pipe made under the name now could only join keypaste's, which the first instance flag refuses; Windows says access is denied.
            Assert.Throws<UnauthorizedAccessException>(() => new System.IO.Pipes.NamedPipeServerStream(path[9..], System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.FirstPipeInstance).Dispose());
        }

        Assert.False(Exists(path));
    }

    [Fact]
    public void A_file_variable_never_reaches_an_environment_as_its_content()
    {
        Assert.Throws<ArgumentException>(() => EnvironmentMerge.Build(new Dictionary<string, string>(), Set(_content)));
    }

    [Fact]
    public void Content_that_did_not_arrive_whole_serves_nothing()
    {
        Assert.False(ServedFiles.TryServe([new EnvVariable("DEPLOY_KEY", "not base64!") { IsFile = true }], out var served, out var error));

        using (served)
        {
            Assert.Null(served);
        }

        Assert.Equal("the file variable DEPLOY_KEY did not arrive whole", error);
    }

    [Fact]
    public void A_launch_serves_the_file_while_the_child_runs_and_removes_it_when_it_ends()
    {
        var launcher = new ReadingLauncher("DEPLOY_KEY");

        var result = EnvLaunch.Start(EnvResolved.Released("acme", Set(_content)), new LaunchTarget("tool", []), new Dictionary<string, string>(), launcher);

        Assert.Equal(ChildOutcome.Exited, result.Outcome);
        Assert.Equal(_content, launcher.Read);
        Assert.Equal("eu-west-1", launcher.Environment!["REGION"]);
        Assert.DoesNotContain(launcher.Environment.Values, value => value.Contains(Convert.ToBase64String(_content), StringComparison.Ordinal));
        Assert.False(Exists(launcher.Environment["DEPLOY_KEY"]));
    }

    [Fact]
    public void A_launch_keypaste_does_not_wait_on_serves_no_file_and_starts_nothing()
    {
        var launcher = new ReadingLauncher("DEPLOY_KEY") { Waits = false };

        var result = EnvLaunch.Start(EnvResolved.Released("acme", Set(_content)), new LaunchTarget("tool", []), new Dictionary<string, string>(), launcher);

        Assert.Equal((ChildOutcome.Failed, "a file variable is served only to a run keypaste waits on, such as keypaste run"), (result.Outcome, result.Error));
        Assert.Null(launcher.Environment);
    }

    [Fact]
    public void A_shell_never_loads_a_file_variable()
    {
        var loaded = ShellExport.Admit(Set(_content), out var refused);

        Assert.Equal(["REGION"], loaded.Select(variable => variable.Key));
        Assert.Equal(("DEPLOY_KEY", "is a file, which keypaste serves only while one command runs"), (Assert.Single(refused).Name, refused[0].Why));
    }

    /// <summary>
    /// End to end on Linux and macOS: a real child opens the served key twice, once to read it and once for <c>ssh-keygen -y</c>, which
    /// refuses a key any other user could read; the key is an ED25519 key made for this test.
    /// </summary>
    [Fact]
    public void A_child_reads_the_served_key_twice_and_ssh_keygen_accepts_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "ssh-keygen reads a key by a Unix path");
        Assert.SkipUnless(File.Exists("/usr/bin/ssh-keygen"), "ssh-keygen is not installed");

        var made = Directory.CreateTempSubdirectory("keypaste-served-key-").FullName;
        byte[] key;
        string publicKey;

        try
        {
            var keyPath = Path.Combine(made, "key");
            Assert.True(Ran("/usr/bin/ssh-keygen", ["-q", "-t", "ed25519", "-N", string.Empty, "-C", "test", "-f", keyPath]).Succeeded);
            key = File.ReadAllBytes(keyPath);
            publicKey = string.Join(' ', File.ReadAllText(keyPath + ".pub").Split(' ').Take(2));
        }
        finally
        {
            Directory.Delete(made, recursive: true);
        }

        const string script = """
            set -e
            ls -A "$(dirname "$DEPLOY_KEY")"
            wc -c < "$DEPLOY_KEY"
            /usr/bin/ssh-keygen -y -f "$DEPLOY_KEY"
            """;

        var launcher = new ProcessLauncher();
        var result = EnvLaunch.Start(
            EnvResolved.Released("acme", [new EnvVariable("DEPLOY_KEY", Convert.ToBase64String(key)) { IsFile = true }]),
            new LaunchTarget("/bin/sh", ["-c", script]),
            EnvironmentMerge.Inherited(),
            launcher);

        Assert.Equal((ChildOutcome.Exited, 0), (result.Outcome, result.ExitCode));
        var lines = launcher.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // On macOS the folder holds only the FIFO; on Linux the path is the memfd's own descriptor.
        if (OperatingSystem.IsMacOS())
        {
            Assert.Equal("DEPLOY_KEY", lines[0]);
        }

        Assert.Equal(key.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), lines[^2]);
        Assert.Equal(publicKey, string.Join(' ', lines[^1].Split(' ').Take(2)));
        Assert.False(Exists(launcher.Served!));
    }

    /// <summary>The memfd is close-on-exec, so no child inherits it, another run's or a background one's; the path still reaches it.</summary>
    [Fact]
    public void On_Linux_no_child_inherits_the_memfd()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "a memfd is Linux's");

        Assert.True(ServedFiles.TryServe(Set(_content), out var served, out var error), error);

        using (served)
        {
            var path = served.Over(Set(_content)).Single(variable => variable.Key == "DEPLOY_KEY").Value;
            var flags = File.ReadAllLines($"/proc/self/fdinfo/{Path.GetFileName(path)}").Single(line => line.StartsWith("flags:", StringComparison.Ordinal));
            var closeOnExec = Convert.ToInt64(flags["flags:".Length..].Trim(), 8) & 0x80000;

            Assert.NotEqual(0, closeOnExec);
        }
    }

    /// <summary>The pipe's access list names the current user alone.</summary>
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void On_Windows_only_the_current_user_may_open_the_pipe()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the named pipe is Windows's");

        Assert.True(ServedFiles.TryServe(Set(_content), out var served, out var error), error);

        using (served)
        {
            var path = served.Over(Set(_content)).Single(variable => variable.Key == "DEPLOY_KEY").Value;
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", path[9..], System.IO.Pipes.PipeDirection.In);
            client.Connect(TimeSpan.FromSeconds(5));
            var rules = System.IO.Pipes.PipesAclExtensions.GetAccessControl(client)
                .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(System.Security.Principal.SecurityIdentifier))
                .Cast<System.Security.AccessControl.AccessRule>()
                .ToList();

            Assert.Equal(System.Security.Principal.WindowsIdentity.GetCurrent().User, Assert.Single(rules).IdentityReference);
        }
    }

    /// <summary>A FIFO that cannot be renewed is said, and its path removed, so the run's next open fails at once and the run fails.</summary>
    [Fact]
    public void On_macOS_a_FIFO_that_cannot_be_renewed_fails_the_run_rather_than_hanging_it()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "the FIFO is macOS's");

        string? folder = null;

        try
        {
            var result = EnvLaunch.Start(EnvResolved.Released("acme", Set(_content)), new LaunchTarget("tool", []), new Dictionary<string, string>(), new Launcher(start =>
            {
                var path = start.Environment["DEPLOY_KEY"];
                folder = Path.GetDirectoryName(path)!;
                Assert.Equal(_content, File.ReadAllBytes(path));

                // A folder where the next FIFO goes makes the renewal fail.
                Directory.CreateDirectory(Path.Combine(folder, ".next"));
                Assert.Equal(_content, File.ReadAllBytes(path));
                Assert.Throws<FileNotFoundException>(() => File.ReadAllBytes(path));
            }));

            Assert.Equal(ChildOutcome.Failed, result.Outcome);
            Assert.StartsWith("the file variable DEPLOY_KEY stopped being served after a read", result.Error, StringComparison.Ordinal);
        }
        finally
        {
            if (folder is not null && Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    /// <summary>A reader that opens the file and reads nothing holds neither the next reader nor the end of the run.</summary>
    [Fact]
    public void A_reader_that_never_reads_holds_neither_the_next_reader_nor_the_end()
    {
        Assert.SkipWhen(OperatingSystem.IsLinux(), "a memfd has no writer to hold");

        var large = new byte[1024 * 1024];
        Random.Shared.NextBytes(large);
        Assert.True(ServedFiles.TryServe(Set(large), out var served, out var error), error);
        string path;
        var stopping = Stopwatch.StartNew();

        using (served)
        {
            path = served.Over(Set(large)).Single(variable => variable.Key == "DEPLOY_KEY").Value;
            using var stalled = new FileStream(path, FileMode.Open, FileAccess.Read);

            Assert.Equal(large, File.ReadAllBytes(path));
            stopping.Restart();
        }

        Assert.True(stopping.Elapsed < TimeSpan.FromSeconds(5), stopping.Elapsed.ToString());
        Assert.False(Exists(path));
    }

    /// <summary>A line of a file's content printed alone is scrubbed from a run's output, as the whole content is.</summary>
    [Fact]
    public void A_line_of_a_files_content_is_scrubbed_on_its_own()
    {
        var resolved = EnvResolved.Released("acme", Set(_content), fills: [new EnvVariable("DEPLOY_KEY", Encoding.UTF8.GetString(_content).Trim())]);
        var scrubbed = OutputScrubber.For(resolved.ScrubbedFromOutput).Scrub(new CapturedOutput(Encoding.UTF8.GetBytes("key line: SENTINEL-SERVED-FILE\n"), 31, HeadCut: false));

        Assert.DoesNotContain("SENTINEL-SERVED-FILE", scrubbed.Text, StringComparison.Ordinal);
    }

    /// <summary>A run folder a killed keypaste left is removed by the next one that serves a file, and a live run's is left.</summary>
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public void On_macOS_a_folder_a_killed_run_left_is_removed()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "the FIFO is macOS's");

        using var ended = Process.Start("/usr/bin/true")!;
        ended.WaitForExit();
        var stale = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"keypaste-run-{ended.Id}-{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16))}")).FullName;
        var live = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"keypaste-run-{Environment.ProcessId}-{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16))}")).FullName;
        File.WriteAllText(Path.Combine(stale, "DEPLOY_KEY"), string.Empty);

        try
        {
            FifoFile.RemoveStale();

            Assert.False(Directory.Exists(stale));
            Assert.True(Directory.Exists(live));
        }
        finally
        {
            Directory.Delete(live);
        }
    }

    // Listing the pipes, since opening one by path would take a connection; on Linux the descriptor's number may since name another file.
    private static bool Exists(string path) =>
        OperatingSystem.IsWindows() ? Directory.GetFiles(@"\\.\pipe\").Contains(path, StringComparer.OrdinalIgnoreCase)
            : OperatingSystem.IsLinux() ? Path.Exists(path) && (new FileInfo(path).LinkTarget?.StartsWith("/memfd:keypaste-file", StringComparison.Ordinal) ?? false)
            : Path.Exists(path);

    internal static (bool Succeeded, string Output) Ran(string program, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode == 0, output);
    }

    /// <summary>Reads the served file while it "runs", as a child would, and records the environment it was given.</summary>
    private sealed class ReadingLauncher(string key) : IProcessLauncher
    {
        internal bool Waits { get; init; } = true;

        internal IReadOnlyDictionary<string, string>? Environment { get; private set; }

        internal byte[]? Read { get; private set; }

        public bool WaitsForExit => Waits;

        public ChildResult Run(ChildStart start)
        {
            Environment = start.Environment;
            Read = File.ReadAllBytes(start.Environment[key]);
            return new ChildResult(ChildOutcome.Exited, 0, string.Empty);
        }
    }

    /// <summary>Runs a step as the child, as a launcher that waits for its child does.</summary>
    private sealed class Launcher(Action<ChildStart> child) : IProcessLauncher
    {
        public ChildResult Run(ChildStart start)
        {
            child(start);
            return new ChildResult(ChildOutcome.Exited, 0, string.Empty);
        }
    }

    /// <summary>Starts a real child and waits for it, as <c>keypaste run</c> does.</summary>
    private sealed class ProcessLauncher : IProcessLauncher
    {
        internal string Output { get; private set; } = string.Empty;

        internal string? Served { get; private set; }

        public ChildResult Run(ChildStart start)
        {
            Served = start.Environment["DEPLOY_KEY"];
            var info = new ProcessStartInfo(start.FileName) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };

            foreach (var argument in start.Arguments)
            {
                info.ArgumentList.Add(argument);
            }

            info.Environment.Clear();

            foreach (var (name, value) in start.Environment)
            {
                info.Environment[name] = value;
            }

            using var process = Process.Start(info)!;
            var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            Output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error.Result);
            return new ChildResult(ChildOutcome.Exited, process.ExitCode, string.Empty);
        }
    }
}
