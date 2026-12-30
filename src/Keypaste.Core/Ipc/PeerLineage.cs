using Keypaste.Local;

namespace Keypaste.Core.Ipc;

/// <summary>Who is on the other end of an owner's pipe: whether it is keypaste's own program, and the programs that started it, nearest first.</summary>
/// <param name="Executable">The connected program's executable, or null when the system did not say.</param>
/// <param name="IsKeypaste">Whether the connected program is the keypaste binary this owner ships beside itself.</param>
/// <param name="Ancestors">The executables of the processes above it, its parent first, as far as each started before the one below it.</param>
internal sealed record PeerLineage(string? Executable, bool IsKeypaste, IReadOnlyList<string> Ancestors)
{
    /// <summary>The caller and then each process <see cref="Ancestors"/> names, as the system described them, nearest first; empty when nothing could be read.</summary>
    internal IReadOnlyList<ProcessFacts> Chain { get; init; } = [];

    /// <summary>How many processes above the caller are read; a terminal is a few levels up, and nothing past this changes a prompt.</summary>
    internal const int MaximumDepth = 12;

    /// <summary>Nothing could be read: not keypaste, started by nobody known.</summary>
    internal static PeerLineage Unknown { get; } = new(null, false, []);

    /// <summary>Reads the lineage of the process <paramref name="pid"/> running <paramref name="path"/>.</summary>
    /// <param name="pid">The caller's id, or null when the system did not say.</param>
    /// <param name="path">The caller's executable, or null.</param>
    /// <param name="tree">Where processes are read.</param>
    /// <param name="isKeypaste">Whether an executable is keypaste's own.</param>
    /// <returns>The lineage; never throws.</returns>
    /// <remarks>
    /// A process's parent counts only when it started no later than the process itself, so an id the system reused for a
    /// newer process after the real parent exited ends the walk rather than naming the newcomer.
    /// </remarks>
    internal static PeerLineage Read(int? pid, string? path, IProcessTree tree, Func<string, bool> isKeypaste)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(isKeypaste);

        if (pid is not { } id || path is null)
        {
            return Unknown;
        }

        bool keypaste;

        try
        {
            keypaste = isKeypaste(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            keypaste = false;
        }

        List<string> ancestors = [];
        var current = tree.Read(id);
        List<ProcessFacts> chain = current is null ? [] : [current];

        while (current is { Parent: > 1 and var parentId } && ancestors.Count < MaximumDepth)
        {
            if (tree.Read(parentId) is not { Path: { } parentPath } parent || !StartedNoLater(parent, current))
            {
                break;
            }

            ancestors.Add(parentPath);
            chain.Add(parent);
            current = parent;
        }

        return new PeerLineage(path, keypaste, ancestors) { Chain = chain };
    }

    /// <summary>A program's file name without <c>.exe</c>.</summary>
    internal static string ProgramName(string path)
    {
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private static bool StartedNoLater(ProcessFacts parent, ProcessFacts child) =>
        parent.Started is { } before && child.Started is { } after && before <= after;
}
