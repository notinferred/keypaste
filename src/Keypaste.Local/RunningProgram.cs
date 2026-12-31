namespace Keypaste.Local;

/// <summary>A running program, checked with the system by whoever relies on it rather than taken from the one that named it.</summary>
/// <param name="Pid">Its process id.</param>
/// <param name="Path">Its executable, or null where the system no longer says, as macOS doesn't once that file was deleted or replaced.</param>
/// <param name="Signature">Its code signature, or null where the system has no code signing, as on Linux.</param>
public sealed record RunningProgram(int Pid, string? Path, CodeSignature? Signature)
{
    /// <summary>Reads the program <paramref name="peer"/> names.</summary>
    /// <param name="peer">Who another of keypaste's programs found at the other end of its input.</param>
    /// <returns>The program, or null when that process is gone, or is another by now.</returns>
    public static RunningProgram? Of(InputPeer peer) => Of(peer, SystemProcessTree.Instance, CodeSignatures.System);

    /// <summary>The same, over <paramref name="tree"/> and <paramref name="signatures"/>.</summary>
    /// <param name="peer">The process named.</param>
    /// <param name="tree">Where processes are read.</param>
    /// <param name="signatures">What checks signatures, or null where there are none.</param>
    /// <returns>The program, or null.</returns>
    public static RunningProgram? Of(InputPeer peer, IProcessTree tree, ICodeSignatures? signatures)
    {
        ArgumentNullException.ThrowIfNull(peer);
        ArgumentNullException.ThrowIfNull(tree);

        if (!IsLive(peer, tree))
        {
            return null;
        }

        var path = PathOf(peer, tree);

        if (path is null || signatures is null)
        {
            return new RunningProgram(peer.Pid, path, signatures is null ? null : new CodeSignature(SignatureState.Unknown, null));
        }

        try
        {
            // Windows checks the file, so it is held against being renamed or replaced and must still be the process's own.
            using var held = OperatingSystem.IsWindows() ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
            var signature = PathOf(peer, tree) == path ? signatures.Check(path, peer.Token) : default;

            // Nothing is said of a process that ended meanwhile, since its id may be another's.
            return IsLive(peer, tree) ? new RunningProgram(peer.Pid, path, signature) : null;
        }
        catch (Exception)
        {
            return new RunningProgram(peer.Pid, path, new CodeSignature(SignatureState.Unknown, null));
        }
    }

    /// <summary>Whether the process <paramref name="peer"/> names still runs, whatever became of its file.</summary>
    /// <param name="peer">The process named.</param>
    /// <returns>False when it is gone, or its id is another's by now.</returns>
    public static bool IsLive(InputPeer peer) => IsLive(peer, SystemProcessTree.Instance);

    private static bool IsLive(InputPeer peer, IProcessTree tree)
    {
        ArgumentNullException.ThrowIfNull(peer);

        return tree.Read(peer.Pid) is { Started: { } started } && started == peer.Started
            && (!OperatingSystem.IsMacOS() || (peer.Token is { } token && MacPeers.PidOf(token) == peer.Pid && MacPeers.TokenOf(peer.Pid) == token));
    }

    private static string? PathOf(InputPeer peer, IProcessTree tree) =>
        !OperatingSystem.IsMacOS() ? tree.Read(peer.Pid)?.Path : peer.Token is { } token ? MacPeers.PathOf(token) : null;
}
