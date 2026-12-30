using System.Runtime.InteropServices;

namespace Keypaste.EnvReporter;

/// <summary>
/// macOS-only helpers that stand up the standard-input shapes an AI tool's bridge has, so a test can read who holds that input.
/// It makes a socket pair or a pipe, starts a child whose own standard input is one end, holds the other end itself, and on command
/// shares that end with a second child or stops sharing. The test drives it a line at a time and inspects the child it names.
/// </summary>
internal static class MacInput
{
    private const int _afUnix = 1;
    private const int _sockStream = 1;

    /// <summary>Blocks holding standard input until it closes, so a started child keeps whatever file descriptor it was given as its input.</summary>
    internal static int Hold()
    {
        using var input = Console.OpenStandardInput();
        var buffer = new byte[256];
        while (input.Read(buffer) > 0)
        {
        }

        return 0;
    }

    /// <summary>Stands up a child whose input is one end of a socket pair (or a pipe), holding the other end, and shares or unshares it on command.</summary>
    /// <param name="overSocket">A socket pair, as a Node-based tool's bridge has; otherwise a pipe, as a terminal-spawned one has.</param>
    internal static int Topology(bool overSocket)
    {
        var (mine, theirs) = overSocket ? SocketPair() : Pipe();
        var bridge = Spawn(theirs, closeAlso: mine);
        Close(theirs);
        Console.Out.WriteLine($"bridge {bridge}");
        Console.Out.Flush();

        var shared = 0;

        for (string? line; (line = Console.In.ReadLine()) is not null;)
        {
            switch (line)
            {
                case "share" when shared == 0:
                    shared = Spawn(mine, closeAlso: -1);
                    Console.Out.WriteLine("shared");
                    break;
                case "unshare" when shared != 0:
                    Kill(shared);
                    shared = 0;
                    Console.Out.WriteLine("unshared");
                    break;
                case "quit":
                    if (shared != 0)
                    {
                        Kill(shared);
                    }

                    Kill(bridge);
                    return 0;
            }

            Console.Out.Flush();
        }

        if (shared != 0)
        {
            Kill(shared);
        }

        Kill(bridge);
        return 0;
    }

    // A pipe's read end is what a bridge reads as its input; keep the write end, as the tool that started it does.
    private static (int Mine, int Theirs) Pipe()
    {
        var ends = new int[2];
        if (pipe(ends) != 0)
        {
            throw new InvalidOperationException("pipe failed");
        }

        return (ends[1], ends[0]);
    }

    private static (int Mine, int Theirs) SocketPair()
    {
        var ends = new int[2];
        if (socketpair(_afUnix, _sockStream, 0, ends) != 0)
        {
            throw new InvalidOperationException("socketpair failed");
        }

        return (ends[0], ends[1]);
    }

    // Starts this program again holding only <paramref name="input"/> as its standard input.
    private static int Spawn(int input, int closeAlso)
    {
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");

        if (posix_spawn_file_actions_init(out var actions) != 0)
        {
            throw new InvalidOperationException("file actions init failed");
        }

        try
        {
            _ = posix_spawn_file_actions_adddup2(ref actions, input, 0);
            _ = posix_spawn_file_actions_addclose(ref actions, input);

            if (closeAlso >= 0)
            {
                _ = posix_spawn_file_actions_addclose(ref actions, closeAlso);
            }

            var argv = Native(self, "--hold");
            var envp = EnvironmentBlock();

            try
            {
                if (posix_spawn(out var pid, self, ref actions, 0, argv.Pointers, envp.Pointers) != 0)
                {
                    throw new InvalidOperationException("posix_spawn failed");
                }

                return pid;
            }
            finally
            {
                argv.Free();
                envp.Free();
            }
        }
        finally
        {
            _ = posix_spawn_file_actions_destroy(ref actions);
        }
    }

    private static void Kill(int pid)
    {
        _ = kill(pid, 9);
        _ = waitpid(pid, out _, 0);
    }

    private static void Close(int fd) => _ = close(fd);

    private static Argv Native(params string[] values)
    {
        var pointers = Marshal.AllocHGlobal((values.Length + 1) * nint.Size);
        var strings = new nint[values.Length];

        for (var i = 0; i < values.Length; i++)
        {
            strings[i] = Marshal.StringToCoTaskMemUTF8(values[i]);
            Marshal.WriteIntPtr(pointers, i * nint.Size, strings[i]);
        }

        Marshal.WriteIntPtr(pointers, values.Length * nint.Size, nint.Zero);
        return new Argv(pointers, strings);
    }

    private static Argv EnvironmentBlock()
    {
        var variables = System.Environment.GetEnvironmentVariables();
        var values = new string[variables.Count];
        var i = 0;

        foreach (System.Collections.DictionaryEntry entry in variables)
        {
            values[i++] = $"{entry.Key}={entry.Value}";
        }

        return Native(values);
    }

    private readonly record struct Argv(nint Pointers, nint[] Strings)
    {
        internal void Free()
        {
            foreach (var pointer in Strings)
            {
                Marshal.FreeCoTaskMem(pointer);
            }

            Marshal.FreeHGlobal(Pointers);
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int socketpair(int domain, int type, int protocol, [Out] int[] ends);

    [DllImport("libc", SetLastError = true)]
    private static extern int pipe([Out] int[] ends);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    [DllImport("libc", SetLastError = true)]
    private static extern int waitpid(int pid, out int status, int options);

    [DllImport("libc", SetLastError = true)]
    private static extern int posix_spawn(out int pid, string path, ref nint fileActions, nint attributes, nint argv, nint envp);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_init(out nint fileActions);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_destroy(ref nint fileActions);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_adddup2(ref nint fileActions, int fd, int newFd);

    [DllImport("libc")]
    private static extern int posix_spawn_file_actions_addclose(ref nint fileActions, int fd);
}
