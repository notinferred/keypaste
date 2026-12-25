using Keypaste.Core.Agents;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Approval;

/// <summary>Tells, from what the system says of a connection, whether a <c>keypaste</c> in the person's own terminal asks.</summary>
/// <remarks>
/// <para>
/// It does when the program asking is keypaste's own, every process from it up to an app was read, and none of those above it is a known AI
/// tool. Anything else does not: a tool the system names, one that says so in its commands' environment, a chain that ends before an app,
/// such as over SSH, and a process that was not read.
/// </para>
/// <para>
/// It can't tell an AI that types into the person's own terminal, or one whose program and environment name nobody, from the person
/// (SECURITY.md law 13), so it decides only what names are given, never a value.
/// </para>
/// </remarks>
internal static class OwnTerminal
{
    // A terminal server outlives the window that started it, so a command inside one has no app above it but the server itself.
    private static readonly HashSet<string> _servers = new(StringComparer.OrdinalIgnoreCase) { "tmux", "screen", "zellij" };

    /// <summary>Whether the person's own terminal asks.</summary>
    /// <param name="lineage">What the system said of the connection, or null outside one.</param>
    /// <param name="underAgent">Whether the command said an AI tool's marker is in its environment, which only ever makes this false.</param>
    /// <returns>Whether it does.</returns>
    internal static bool Asks(PeerLineage? lineage, bool underAgent) =>
        !underAgent && lineage is { IsKeypaste: true } && !lineage.Ancestors.Any(AgentTools.Runs)
        && (RequesterIdentity.AppOf(lineage.Ancestors) is not null
            || lineage.Ancestors.Any(ancestor => _servers.Contains(PeerLineage.ProgramName(ancestor.Replace('\\', '/')).Split(':')[0])));
}
