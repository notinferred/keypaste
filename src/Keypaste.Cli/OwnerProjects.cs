using System.CommandLine;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;

namespace Keypaste.Cli;

/// <summary>Sends the project verbs that read names to the app with the vault open, so they need neither the vault locked nor its password typed again.</summary>
internal static class OwnerProjects
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(10);

    /// <summary>Answers a question about the vault's projects from the app with it open, else from the vault opened here with its master password.</summary>
    /// <param name="verb">The verb after <c>project</c>, as a refusal names it.</param>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="line">The command line, for <c>--approver</c> and <c>--keyfile</c>.</param>
    /// <param name="context">Where prompts and output go.</param>
    /// <param name="question">What is asked.</param>
    /// <param name="show">Prints the answer.</param>
    /// <returns>The verb's exit code.</returns>
    internal static int Read(
        string verb, string vaultPath, ParseResult line, CliContext context, ProjectQuestion question, Func<ProjectReading, int> show)
    {
        if (AskAsync(vaultPath, line, context, question).GetAwaiter().GetResult() is { } reply)
        {
            if (reply.Reading is { } read)
            {
                return Shown(read, context, show);
            }

            if (reply.Method == AuditMethod.InvalidRequest)
            {
                context.Refuse($"keypaste project {verb}: {EntryNameSanitizer.SanitizeProse(reply.Reason, 1024).Text}");
                return ExitCode.UsageError;
            }

            context.Stderr.WriteLine($"keypaste project {verb}: {EntryNameSanitizer.SanitizeProse(reply.Reason, 1024).Text}, so this opens the vault itself");
        }

        return VaultSession.Open(vaultPath, line, context, vault => Shown(ProjectReader.Read(vault, question, context.Clock), context, show));
    }

    private static int Shown(ProjectReading reading, CliContext context, Func<ProjectReading, int> show)
    {
        foreach (var warning in reading.Warnings)
        {
            context.Stderr.WriteLine($"warning: {EntryNameSanitizer.SanitizeProse(warning, 512).Text}");
        }

        return show(reading);
    }

    /// <summary>The app's answer, or null when no app has the vault open or the one that does predates the question.</summary>
    private static async Task<ProjectNamesReply?> AskAsync(string vaultPath, ParseResult line, CliContext context, ProjectQuestion question)
    {
        if (!VaultClaim.AppMayHold(KeypasteHome.Resolve(context.Environment.Get(KeypasteHome.EnvironmentVariable)), vaultPath)
            || !SessionPipe.TryResolve(line, vaultPath, context, out var pipe, out _))
        {
            return null;
        }

        using var asking = new CancellationTokenSource(_bound);

        // A vault another program saved is read once it is reloaded, which the app says as the question starts to wait.
        LineWaits.Extend(asking);
        await using var attachment = await SessionPipe.AttachAsync(pipe, vaultPath, context, asking.Token);

        return attachment is { Client: { } client, Session: { } session }
            ? await client.ReadProjectsAsync(
                new ProjectNamesRequest(question)
                {
                    Vault = vaultPath,
                    Session = session,
                    UnderAgent = AgentTools.MarkerIn(context.Environment.Get) is not null,
                },
                asking.Token)
            : null;
    }
}
