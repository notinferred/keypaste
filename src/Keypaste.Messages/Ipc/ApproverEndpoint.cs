using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Keypaste.Messages.Ipc;

/// <summary>
/// Where the bridge looks for the approver, and what stops it finding somebody else's.
/// </summary>
/// <remarks>
/// <para>
/// A .NET named pipe, on both platforms, and the reason is that the runtime does the access check
/// for us. <see cref="System.IO.Pipes.PipeOptions.CurrentUserOnly"/> restricts the pipe's ACL to
/// the current user on Windows. On Unix, where .NET implements named pipes over a Unix domain
/// socket and leaves its file mode to the umask, the listener refuses a peer running as another user
/// when it accepts it and a client refuses a listener running as another user when it connects.
/// That is one code path, no
/// <c>System.IO.Pipes.AccessControl</c> dependency and no hand-rolled <c>PipeSecurity</c> (docs/security-model.md law 9).
/// </para>
/// <para>
/// <b>On Unix the socket sits in each process's <c>TMPDIR</c></b>, so a process with another
/// <c>TMPDIR</c> than the owner's looks in another place, and a long one makes a path longer than a
/// socket address holds (104 bytes on macOS, 108 on Linux). <see cref="SocketPathProblem"/> says so,
/// and a connection to such a path is no connection.
/// </para>
/// <para>
/// <b>The name carries a per-user, per-vault discriminator</b> (<c>VaultIdentity.Key</c>)
/// because .NET's Unix emulation puts the socket at a predictable path under the shared temporary
/// directory. Without it, two users on one machine would collide.
/// </para>
/// <para>
/// <b>Residual, for THREATS.md T-10.</b> That path is predictable, so another local user can
/// pre-create it and stop your approver binding — a denial of service. What they cannot do is be
/// connected to, because the client's peer check refuses. Denial of service against the approver means
/// keypaste denies every request, which is the direction law 7 asks for.
/// </para>
/// </remarks>
public static class ApproverEndpoint
{
    /// <summary>The environment variable naming the pipe, for when the default will not do.</summary>
    public const string EnvironmentVariable = "KEYPASTE_APPROVER";

    /// <summary>What every derived pipe name starts with.</summary>
    public const string Prefix = "keypaste-vault-";

    /// <summary>What every locked app endpoint's name starts with, which an approver's pipe name may not.</summary>
    public const string LockedAppPrefix = "keypaste-locked-";

    /// <summary>The longest name this will accept, since a pipe name is also a path component.</summary>
    public const int MaximumLength = 96;

    /// <summary>What a command says of an app that is there and that it could not connect to, in the middle of its own sentence.</summary>
    public const string OutOfReach = "can't reach the keypaste app";

    // .NET puts a pipe that is not a path here, read once per process as its own pipes read it.
    private static readonly string _pipePrefix = Path.Combine(Path.GetTempPath(), "CoreFxPipe_");

    /// <summary>Which pipe a vault's owner listens on and a bridge for that vault connects to.</summary>
    /// <param name="fromFlag">A name given on the command line, or null.</param>
    /// <param name="fromEnvironment">The value of <see cref="EnvironmentVariable"/>, or null.</param>
    /// <param name="vaultKey">The vault's key in lowercase hex, or null when none was named.</param>
    /// <returns>
    /// The pipe name: the flag wins, then the environment, then one derived from the vault. Null when
    /// nothing names a pipe or a vault.
    /// </returns>
    /// <exception cref="ArgumentException">The vault key is malformed or <see cref="IsValidName"/> rejects the explicit name.</exception>
    /// <remarks>
    /// Derived per vault, so owners of two vaults never contend for one name. An explicit
    /// name can still reach an owner of another vault; the attachment names the vault, and that owner
    /// refuses it.
    /// </remarks>
    public static string? Resolve(string? fromFlag, string? fromEnvironment, string? vaultKey)
    {
        if (vaultKey is not null && !VaultKeys.IsValid(vaultKey))
        {
            throw new ArgumentException($"a vault key must be {VaultKeys.Length} lowercase hex characters", nameof(vaultKey));
        }

        if (fromFlag is { Length: > 0 })
        {
            return Checked(fromFlag, nameof(fromFlag));
        }

        if (fromEnvironment is { Length: > 0 })
        {
            return Checked(fromEnvironment, nameof(fromEnvironment));
        }

        return vaultKey is null ? null : Prefix + vaultKey;
    }

    /// <summary>Whether <paramref name="name"/> is a pipe name <see cref="Resolve"/> accepts.</summary>
    /// <param name="name">The name.</param>
    /// <param name="error">Why not, when it is not.</param>
    /// <returns>
    /// Whether it is 1 to <see cref="MaximumLength"/> characters with no path separator or control character, and does
    /// not start with <see cref="LockedAppPrefix"/> in any case, as Windows and macOS match pipe names.
    /// </returns>
    /// <remarks>A locked app tells the person an agent asked on a connection alone, so no approver is looked for there.</remarks>
    public static bool IsValidName(string name, out string error)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (name.Length == 0)
        {
            error = "an approver name cannot be empty";
            return false;
        }

        if (name.Length > MaximumLength)
        {
            error = $"an approver name cannot be longer than {MaximumLength} characters";
            return false;
        }

        foreach (var c in name)
        {
            if (c is '/' or '\\' or ':' || char.IsControl(c))
            {
                error = "an approver name cannot contain a path separator or a control character";
                return false;
            }
        }

        if (name.StartsWith(LockedAppPrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = $"an approver name cannot start with {LockedAppPrefix}, which names a locked keypaste app's pipe";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>Whether anything may listen on <paramref name="pipeName"/>, asked without connecting, so a caller finds no listener at once.</summary>
    /// <param name="pipeName">The pipe name.</param>
    /// <returns>
    /// False only when nothing can be listening: on Unix no socket file is there, and on Windows no instance of the pipe exists,
    /// as <c>WaitNamedPipe</c> says without taking one. True otherwise, a stale socket file included, which a connect then refuses.
    /// </returns>
    public static bool MayListen(string pipeName)
    {
        ArgumentNullException.ThrowIfNull(pipeName);

        if (OperatingSystem.IsWindows())
        {
            return WaitNamedPipe(@"\\.\pipe\" + pipeName, 1) || Marshal.GetLastPInvokeError() != _fileNotFound;
        }

        try
        {
            return File.Exists(Path.IsPathRooted(pipeName) ? pipeName : _pipePrefix + pipeName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private const int _fileNotFound = 2;

    [DllImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipe(string name, uint timeout);

    /// <summary>Why this process could not use <paramref name="pipeName"/>'s socket, or null when it can.</summary>
    /// <param name="pipeName">The pipe name.</param>
    /// <returns>Null on Windows, whose pipe names are not paths, and wherever the socket's path fits a socket address.</returns>
    public static string? SocketPathProblem(string pipeName)
    {
        ArgumentNullException.ThrowIfNull(pipeName);

        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        var path = Path.IsPathRooted(pipeName) ? pipeName : _pipePrefix + pipeName;

        try
        {
            // Asked of the runtime, which refuses a path longer than this platform's socket address holds.
            _ = new UnixDomainSocketEndPoint(path);
            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return $"the socket it would use, {path}, is longer than this system allows, because TMPDIR names a long folder ({Path.GetTempPath()}); " +
                "run keypaste with the TMPDIR the keypaste app has, your system's own";
        }
    }

    private static string Checked(string name, string argument) =>
        IsValidName(name, out var error) ? name : throw new ArgumentException(error, argument);
}
