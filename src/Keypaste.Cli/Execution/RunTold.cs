using Keypaste.Core;
using Keypaste.Core.Ipc;
using Keypaste.Core.Launch;

namespace Keypaste.Cli.Execution;

/// <summary>Where a run's child is listed: the app that released its set, over its pipe, with the release's one-time listing.</summary>
/// <param name="Pipe">The pipe the app holding the vault listens on.</param>
/// <param name="Vault">The vault it released the set from.</param>
/// <param name="Word">The listing its reply carried.</param>
internal sealed record RunTold(string Pipe, string Vault, string Word)
{
    /// <summary>Where a released set's child is listed, or null when the reply carried no listing, as an app older than listing sends none.</summary>
    internal static RunTold? Of(EnvReply? reply, string pipe, string vault) =>
        reply is { Set.Outcome: EnvOutcome.Resolved, Listing: { } word } ? new RunTold(pipe, vault, word) : null;

    /// <summary>What tells the app the child started and ended, each over a connection of its own.</summary>
    /// <param name="program">The program as the person named it; the app keeps its file name only.</param>
    internal RunListing Listing(string program) => new(
        async (pid, started) =>
        {
            await using var attachment = await SessionPipe.AttachAsync(Pipe, Vault, CancellationToken.None);

            if (attachment is { Client: { } client, Session: { } session })
            {
                await client.ListRunAsync(new RunStartedRequest(Word, pid, started, program) { Vault = Vault, Session = session }, CancellationToken.None);
            }
        },
        async (pid, started) =>
        {
            await using var attachment = await SessionPipe.AttachAsync(Pipe, Vault, CancellationToken.None);

            if (attachment is { Client: { } client, Session: { } session })
            {
                await client.EndRunAsync(new RunEndedRequest(pid, started) { Vault = Vault, Session = session }, CancellationToken.None);
            }
        },
        joinsJob: true);
}
