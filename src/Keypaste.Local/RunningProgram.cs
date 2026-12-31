namespace Keypaste.Local;

/// <summary>A running program, checked with the system by whoever relies on it rather than taken from the one that named it.</summary>
/// <param name="Pid">Its process id.</param>
/// <param name="Path">Its executable.</param>
/// <param name="Signature">Its code signature, or null where the system has no code signing, as on Linux.</param>
public sealed record RunningProgram(int Pid, string Path, CodeSignature? Signature)
{
    /// <summary>Reads the program <paramref name="peer"/> names.</summary>
    /// <param name="peer">Who another of keypaste's programs found at the other end of its input.</param>
    /// <returns>The program, or null when that process is gone, is another by now, or can't be read.</returns>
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

        if (PathOf(peer, tree) is not { } path)
        {
            return null;
        }

        if (signatures is null)
        {
            return new RunningProgram(peer.Pid, path, null);
        }

        try
        {
            // Windows checks the file, so it is held against being renamed or replaced and must still be the process's own.
            using var held = OperatingSystem.IsWindows() ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
            var signature = PathOf(peer, tree) == path ? signatures.Check(path, peer.Token) : default;

            // Nothing is said of a process that ended meanwhile, since its id may be another's.
            return PathOf(peer, tree) is null ? null : new RunningProgram(peer.Pid, path, signature);
        }
        catch (Exception)
        {
            return new RunningProgram(peer.Pid, path, new CodeSignature(SignatureState.Unknown, null));
        }
    }

    private static string? PathOf(InputPeer peer, IProcessTree tree)
    {
        if (tree.Read(peer.Pid) is not { Path: { } path } facts || facts.Started != peer.Started)
        {
            return null;
        }

        if (!OperatingSystem.IsMacOS())
        {
            return path;
        }

        return peer.Token is { } token && MacPeers.PidOf(token) == peer.Pid ? MacPeers.PathOf(token) : null;
    }
}
