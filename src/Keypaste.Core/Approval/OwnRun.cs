using Keypaste.Core.Agents;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Approval;

/// <summary>Reads, from what the system says of a connection, which app the person's own <c>keypaste run</c> came from.</summary>
/// <remarks>
/// <para>
/// A remembered Yes covers a run only when the program asking is keypaste's own, every process from it up to the app was read, and none of
/// those above it is a known AI tool. Anything else is asked: a tool the system names, one that says so in its commands'
/// environment, a chain that ends before an app, such as over SSH, and a process that was not read.
/// </para>
/// <para>
/// It can't tell an AI that types into the person's own terminal, or one whose program and environment name nobody, from the person
/// (THREATS.md T-30, SECURITY.md law 13).
/// </para>
/// </remarks>
internal static class OwnRun
{
    // A terminal server outlives the window that started it, so a run inside one has no app above it but the server itself.
    private static readonly HashSet<string> _terminalServers = new(StringComparer.OrdinalIgnoreCase) { "tmux", "screen", "zellij" };

    /// <summary>The app a run came from, or null when it must be asked about.</summary>
    /// <param name="lineage">What the system said of the connection, or null outside one.</param>
    /// <param name="underAgent">Whether the run said an AI tool's marker is in its environment, which only ever makes it asked.</param>
    /// <returns>The app's name, such as <c>Terminal</c>.</returns>
    internal static string? AppOf(PeerLineage? lineage, bool underAgent)
    {
        if (underAgent || lineage is not { IsKeypaste: true } || lineage.Ancestors.Any(AgentTools.Runs))
        {
            return null;
        }

        return RequesterIdentity.AppOf(lineage.Ancestors)
            ?? lineage.Ancestors.Select(ancestor => PeerLineage.ProgramName(ancestor.Replace('\\', '/')).Split(':')[0]).FirstOrDefault(_terminalServers.Contains);
    }
}
