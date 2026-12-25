using System.CommandLine;
using Keypaste.Cli.Commands;
using Keypaste.Core;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;

namespace Keypaste.Cli;

/// <summary>Sends the project verbs that read names, and the link of a folder, to the app with the vault open, so neither needs the vault locked nor its password typed again.</summary>
internal static class OwnerProjects
{
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(10);

    /// <summary>Answers a question about the vault's projects from the app with it open, else from the vault opened here with its master password.</summary>
    /// <param name="verb">The verb after <c>project</c>, as a refusal names it.</param>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="line">The command line, for <c>--approver</c> and <c>--keyfile</c>.</param>
    /// <param name="context">Where prompts and output go.</param>
    /// <param name="question">What is asked, its project as <see cref="ProjectCommand.TryProject"/> gave it.</param>
    /// <param name="folder">The folder's file that named the project, or null when the command line did.</param>
    /// <param name="show">Prints the answer.</param>
    /// <returns>The verb's exit code.</returns>
    internal static int Read(
        string verb, string vaultPath, ParseResult line, CliContext context, ProjectQuestion question, FolderProject? folder, Func<ProjectReading, int> show)
    {
        if (AskAsync(vaultPath, line, context, question, folder).GetAwaiter().GetResult() is { } reply)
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

        return VaultSession.Open(vaultPath, line, context, vault =>
        {
            var asked = question;

            if (folder is not null)
            {
                if (!ProjectCommand.TryVerified(context, vaultPath, vault, folder, question.Project!, out var project, out var unverified))
                {
                    context.Refuse($"keypaste project {verb}: {unverified}");
                    return ExitCode.UsageError;
                }

                asked = question with { Project = project };
            }

            return Shown(ProjectReader.Read(vault, asked, context.Clock), context, show);
        });
    }

    /// <summary>Asks the app holding the vault to link a folder, for <c>keypaste project use</c>.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="line">The command line, for <c>--approver</c>.</param>
    /// <param name="context">Where prompts and output go.</param>
    /// <param name="holder">The app with the vault open.</param>
    /// <param name="refusal">What the verb says when nothing answers on the pipe.</param>
    /// <param name="request">The folder, its file and the project.</param>
    /// <param name="done">Prints what was done.</param>
    /// <returns>The verb's exit code.</returns>
    internal static int Link(
        string vaultPath, ParseResult line, CliContext context, VaultOwner holder, string refusal, LinkFolderRequest request, Func<LinkFolderReply, int> done) =>
        LinkAsync(vaultPath, line, context, holder, refusal, request, done).GetAwaiter().GetResult();

    private static int Shown(ProjectReading reading, CliContext context, Func<ProjectReading, int> show)
    {
        foreach (var warning in reading.Warnings)
        {
            context.Stderr.WriteLine($"warning: {EntryNameSanitizer.SanitizeProse(warning, 512).Text}");
        }

        return show(reading);
    }

    /// <summary>The app's answer, or null when no app has the vault open or the one that does predates the question.</summary>
    private static async Task<ProjectNamesReply?> AskAsync(string vaultPath, ParseResult line, CliContext context, ProjectQuestion question, FolderProject? folder)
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
                new ProjectNamesRequest(folder is null ? question : question with { Project = null })
                {
                    Vault = vaultPath,
                    Session = session,
                    Folder = folder?.Found.Folder,
                    SealedFile = folder?.Bytes,
                    UnderAgent = AgentTools.MarkerIn(context.Environment.Get) is not null,
                },
                asking.Token)
            : null;
    }

    private static async Task<int> LinkAsync(
        string vaultPath, ParseResult line, CliContext context, VaultOwner holder, string refusal, LinkFolderRequest request, Func<LinkFolderReply, int> done)
    {
        const string Verb = "keypaste project use";

        if (!SessionPipe.TryResolve(line, vaultPath, context, out var pipe, out var pipeError))
        {
            context.Refuse($"{Verb}: {pipeError}");
            return ExitCode.UsageError;
        }

        using var attaching = new CancellationTokenSource(_bound);
        await using var attachment = await SessionPipe.AttachAsync(pipe, vaultPath, context, attaching.Token);

        if (attachment is not { Client: { } client, Session: { } session })
        {
            context.Refuse($"keypaste: {attachment.Refusal ?? refusal}");
            return ExitCode.InternalError;
        }

        var who = holder.Describe();
        context.Stderr.WriteLine($"asking {who} now; answer in its prompt window");

        using var answering = new CancellationTokenSource(OwnerEdit.AnswerBound);
        LineWaits.Extend(answering);
        var reply = await client.LinkFolderAsync(request with { Vault = vaultPath, Session = session }, answering.Token);

        if (reply is null)
        {
            context.Refuse(answering.IsCancellationRequested
                ? $"{Verb}: {who} did not answer in time; look at the folder's link there before trying again"
                : $"{Verb}: {who} closed the connection without answering, as a version older than this keypaste does; update it, or run `keypaste lock` and try again");
            return ExitCode.InternalError;
        }

        if (reply.Linked)
        {
            return done(reply);
        }

        context.Refuse($"{Verb}: {EntryNameSanitizer.SanitizeProse(reply.Reason, 1024).Text}");
        return EditLines.IsRefusal(reply.Method) ? ExitCode.Refused
            : reply.Method switch
            {
                AuditMethod.InvalidRequest => ExitCode.UsageError,
                AuditMethod.OutOfScope => ExitCode.NotFound,
                _ => ExitCode.InternalError,
            };
    }
}
