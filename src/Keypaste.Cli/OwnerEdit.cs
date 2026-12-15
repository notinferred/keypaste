using System.CommandLine;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

namespace Keypaste.Cli;

/// <summary>What a verb that edits items gives the vault's holder: how it reads its values, and how it says what was done.</summary>
/// <param name="Verb">The verb, as a person types it after <c>keypaste</c>.</param>
/// <param name="Read">Reads the values the edit writes, as the verb asks for them, and returns the edit; null when it said why it could not.</param>
/// <param name="Done">Prints what the edit did, as the verb does when it saves the vault itself.</param>
internal sealed record OwnerRoute(string Verb, Func<CliContext, TerminalEdit?> Read, Func<EditDone, CliContext, int> Done)
{
    /// <summary>The item whose existence decides what is read, and how to read it when it is new; null when <see cref="Read"/> always reads the edit.</summary>
    internal NewItemRead? WhenNew { get; init; }

    /// <summary>
    /// The folder's file that chose a project verb's project, sent whole for the holder to verify, so the edit names no project of its
    /// own; null when the command line named the project.
    /// </summary>
    internal Commands.FolderProject? Folder { get; init; }

    /// <summary>What the verb says, given who holds the vault, when the holder ends the connection instead of answering; null for <see cref="OwnerEdit.ClosedUnanswered"/>.</summary>
    internal Func<string, string>? Closed { get; init; }
}

/// <summary>How a verb reads an edit for an item that may be new, which needs values an edit of one already there does not.</summary>
/// <param name="Item">The item the holder is asked about.</param>
/// <param name="Read">Reads the new item's edit once the holder said it is not there.</param>
internal sealed record NewItemRead(EntryName Item, Func<CliContext, TerminalEdit?> Read);

/// <summary>
/// Sends a verb's edit to the app with the vault open, which asks the person and
/// saves it under its own claim, instead of refusing it.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here opens the vault or reads a master password: the edit carries only the values it writes,
/// and a recipe in place of a value it generates. The holder checks it with the same code the verb runs
/// on a vault it opened itself, so a refusal reads as the verb's own.
/// </para>
/// <para>
/// With nothing answering on the pipe, the verb refuses the held vault rather than editing it.
/// </para>
/// </remarks>
internal static class OwnerEdit
{
    /// <summary>How long a verb waits for the person: the longest window a prompt is up, and a little more, until the owner says the edit's place in the waiting line, which then sets the wait (<see cref="LineWaits.For"/>).</summary>
    internal static readonly TimeSpan AnswerBound = TimeSpan.FromSeconds(ApprovalLimits.MaximumWindowSeconds + 15);

    /// <summary>How long reaching the holder may take before the verb says it did not answer.</summary>
    private static readonly TimeSpan _attachBound = TimeSpan.FromSeconds(10);

    /// <summary>How long piped stdin may stay open and silent before it counts as holding nothing more.</summary>
    private static readonly TimeSpan _moreInputWait = TimeSpan.FromSeconds(2);

    /// <summary>Sends the edit to <paramref name="holder"/> and waits for the person's answer.</summary>
    /// <param name="vaultPath">The vault.</param>
    /// <param name="line">The command line, for <c>--approver</c>.</param>
    /// <param name="context">Where prompts and output go.</param>
    /// <param name="holder">The app with the vault open.</param>
    /// <param name="route">How the verb reads its values and says what was done.</param>
    /// <param name="refusal">What the verb says when nothing answers on the pipe.</param>
    /// <returns>The verb's exit code.</returns>
    internal static int Ask(string vaultPath, ParseResult line, CliContext context, VaultOwner holder, OwnerRoute route, string refusal)
    {
        if (!SessionPipe.TryResolve(line, vaultPath, context, out var pipe, out var pipeError))
        {
            context.Refuse($"keypaste {route.Verb}: {pipeError}");
            return ExitCode.UsageError;
        }

        return AskAsync(vaultPath, pipe, context, holder, route, refusal).GetAwaiter().GetResult();
    }

    /// <summary>What a project verb says when the app holding the vault predates taking the project from a folder's file.</summary>
    internal const string OlderApp = "the keypaste app is older than this command; update it, or name the project; nothing was sent";

    /// <summary>The last release whose app took no folder's file with a project verb's edit.</summary>
    private static readonly SemanticVersion _lastWithoutFolderFile = SemanticVersion.TryParse("1.0.0", out var version) ? version : default;

    /// <summary>Whether the app holding the vault takes a folder's file in place of a project verb's project, judged by the version it reported.</summary>
    /// <param name="owner">The version the app reported at attaching, or null from one older than that field.</param>
    /// <param name="here">This keypaste's version.</param>
    /// <remarks>
    /// A build of this source before its release still carries the last release's version, as its app does, so an app no older than
    /// this keypaste takes it; a version that can't be read is not refused here, and the app's own answer stands.
    /// </remarks>
    internal static bool TakesFolderFile(string? owner, string here)
    {
        if (owner is null)
        {
            return false;
        }

        if (!SemanticVersion.TryParse(owner, out var theirs) || theirs > _lastWithoutFolderFile)
        {
            return true;
        }

        return SemanticVersion.TryParse(here, out var mine) && theirs >= mine;
    }

    /// <summary>What <c>share open --add</c> says when the app holding the vault predates taking a share link's item, before any view is used.</summary>
    internal const string OlderAppForShares = "the keypaste app is older than this command and can't add a share link's item; update it, or run `keypaste lock` and try again; no view was used";

    private static async Task<int> AskAsync(string vaultPath, string pipe, CliContext context, VaultOwner holder, OwnerRoute route, string refusal)
    {
        var verb = route.Verb;
        var who = holder.Describe();

        using var attaching = new CancellationTokenSource(_attachBound);
        await using var attachment = await SessionPipe.AttachAsync(pipe, vaultPath, attaching.Token);

        if (attachment is not { Client: { } client, Session: { } session })
        {
            context.Refuse($"keypaste: {attachment.Refusal ?? refusal}");
            return ExitCode.InternalError;
        }

        // An older app takes the edit's empty project as the name and refuses it in words that never say why.
        if (route.Folder is not null && !TakesFolderFile(attachment.OwnerVersion, CoreInfo.Version))
        {
            context.Refuse($"keypaste {verb}: {OlderApp}");
            return ExitCode.UsageError;
        }

        context.Stderr.WriteLine($"keypaste {verb}: {who} has this vault open; it will ask you to allow this change, and no master password is needed.");

        TerminalEdit? edit;

        if (route.WhenNew is { } whenNew)
        {
            var (exists, stopped) = await LookUpAsync(pipe, vaultPath, whenNew.Item, context, holder, verb, refusal);

            if (exists is not { } there)
            {
                return stopped;
            }

            edit = there ? route.Read(context) : whenNew.Read(context);
        }
        else
        {
            edit = route.Read(context);
        }

        if (edit is null)
        {
            return ExitCode.UsageError;
        }

        if (await CarriesMoreInputAsync(context))
        {
            return MoreInput(context, verb);
        }

        var request = new EditRequest(edit) { Vault = vaultPath, Session = session };

        // The holder takes the project from the file once it verifies the seal and the folder's Yes, never from the project line read here.
        if (route.Folder is { } folder)
        {
            if (folder.Bytes.Length > ApproverWire.MaximumSealedFileBytes)
            {
                context.Refuse($"keypaste {verb}: {folder.Found.Path} is larger than the {ApproverWire.MaximumSealedFileBytes / 1024} KiB the keypaste app takes; name the project; nothing was sent");
                return ExitCode.UsageError;
            }

            request = new EditRequest(edit.ForProject(string.Empty)) { Vault = vaultPath, Session = session, Folder = folder.Found.Folder, SealedFile = folder.Bytes };
        }

        if (edit is AttachFile { Content: { } file } && await OwnerFile.SendAsync(client, file, request, context, holder, verb) is { } unsent)
        {
            return unsent;
        }

        return await SendEditAsync(client, request, context, holder, verb, route.Done, route.Closed);
    }

    /// <summary>Sends one edit on a connection already attached, waits for the person's answer, and says what became of it.</summary>
    /// <param name="client">The connection.</param>
    /// <param name="request">The edit.</param>
    /// <param name="context">Where prompts and output go.</param>
    /// <param name="holder">The app with the vault open.</param>
    /// <param name="verb">The verb, as a person types it.</param>
    /// <param name="said">Prints what the edit did.</param>
    /// <param name="closed">What to say when the holder ends the connection instead of answering, or null for <see cref="ClosedUnanswered"/>.</param>
    /// <returns>The verb's exit code.</returns>
    internal static async Task<int> SendEditAsync(
        ApproverClient client, EditRequest request, CliContext context, VaultOwner holder, string verb, Func<EditDone, CliContext, int> said, Func<string, string>? closed = null)
    {
        var who = holder.Describe();
        var reply = await SendAsync(client, request, context, holder, verb, closed);

        if (reply is null)
        {
            return ExitCode.InternalError;
        }

        // Said at once, before anything is done with the link, so the app ends only a link no terminal holds.
        if (request.Edit is CreateShare { Receipt: true } && reply.Done is { Handover: not null, Names: [var link, ..] }
            && !await ReceivedAsync(client, request, link))
        {
            context.Refuse($"keypaste {verb}: {who} did not take this terminal's receipt for the link, so it may have ended it; check keypaste share ls, and make another if it no longer opens");
            return ExitCode.InternalError;
        }

        if (reply.Done is { } done && (reply.Decision == AuditDecision.Granted || reply.Method == AuditMethod.Unchanged))
        {
            var exit = said(done, context);

            if (!reply.Recorded)
            {
                context.Stderr.WriteLine($"note: {who} could not record this in its audit log.");
            }

            return exit;
        }

        var reason = EntryNameSanitizer.SanitizeProse(reply.Reason, 1024).Text;

        if (reply.Refusal is { } kind)
        {
            context.Refuse($"keypaste {verb}: {reason}");
            return EditLines.ExitOf(kind);
        }

        context.Refuse($"keypaste {verb}: not saved: {reason}");
        return EditLines.IsRefusal(reply.Method) ? ExitCode.Refused : ExitCode.InternalError;
    }

    /// <summary>
    /// Asks the holder whether an item exists, on a connection of its own, so a holder that predates the question and closes
    /// it leaves the edit's connection open; says why when there is no answer, before anything is read.
    /// </summary>
    /// <returns>Whether the item exists, or null and the verb's exit code when it is not known.</returns>
    /// <remarks>A holder that predates the question can't take the edit either, so the verb stops rather than read a value it can't send.</remarks>
    private static async Task<(bool? Exists, int Exit)> LookUpAsync(
        string pipe, string vaultPath, EntryName item, CliContext context, VaultOwner holder, string verb, string refusal)
    {
        using var asking = new CancellationTokenSource(_attachBound);
        await using var attachment = await SessionPipe.AttachAsync(pipe, vaultPath, asking.Token);

        if (attachment is not { Client: { } client, Session: { } session })
        {
            context.Refuse($"keypaste: {attachment.Refusal ?? refusal}");
            return (null, ExitCode.InternalError);
        }

        var lookup = await client.ItemExistsAsync(new ItemExistsRequest(item) { Vault = vaultPath, Session = session }, asking.Token);

        if (lookup is null && asking.IsCancellationRequested)
        {
            context.Refuse($"keypaste {verb}: {holder.Describe()} did not answer in time; nothing was sent");
            return (null, ExitCode.InternalError);
        }

        if (lookup is null)
        {
            var instead = holder.Kind == OwnerKind.DesktopApp ? "make the change in the app" : "stop it and run this again";
            context.Refuse(
                $"keypaste {verb}: {holder.Describe()} closed the connection without saying whether the item exists, as a version older than this keypaste does, and such a version can't make this change. Update it, or {instead}; nothing was sent.");
            return (null, ExitCode.UsageError);
        }

        if (lookup.Exists is null)
        {
            context.Refuse($"keypaste {verb}: {EntryNameSanitizer.SanitizeProse(lookup.Reason, 1024).Text}");
            return (null, lookup.Refusal is { } kind ? EditLines.ExitOf(kind) : ExitCode.InternalError);
        }

        return (lookup.Exists, ExitCode.Success);
    }

    /// <summary>Sends one edit and waits for the person's answer, saying why when none came.</summary>
    /// <returns>The reply, or null when there is none.</returns>
    private static async Task<EditReply?> SendAsync(ApproverClient client, EditRequest request, CliContext context, VaultOwner holder, string verb, Func<string, string>? closed)
    {
        var who = holder.Describe();

        if (!ApproverProtocol.Fits(request))
        {
            context.Stderr.WriteLine(
                $"keypaste {verb}: the change is too large to hand to {who} in one request (64 KiB); nothing was sent. Make it there, or run `keypaste lock` and try again.");
            return null;
        }

        context.Stderr.WriteLine($"asking {who} now; answer in its prompt window");

        using var answering = new CancellationTokenSource(AnswerBound);
        LineWaits.Extend(answering);
        var reply = await client.EditAsync(request, answering.Token);

        // An older holder closes the request without a word when it cannot read the change, such as set --username before
        // 1.0.1, but so does one that fails after saving, so this says what is known and not that nothing was saved.
        if (reply is null && !answering.IsCancellationRequested)
        {
            context.Stderr.WriteLine(closed?.Invoke(who) ?? ClosedUnanswered(verb, who));
            return null;
        }

        if (reply is null)
        {
            context.Stderr.WriteLine($"keypaste {verb}: {who} did not answer in time; nothing was saved");
            return null;
        }

        return reply;
    }

    /// <summary>What a verb says when the holder ends the connection instead of answering, as one that can't read the request does.</summary>
    /// <summary>What a share verb says when the holder ends the connection instead of answering, as one that predates routing it does.</summary>
    /// <param name="verb">The verb, as a person types it.</param>
    /// <param name="nothing">What was not done, such as <c>nothing was ended</c>.</param>
    /// <returns>The words for <see cref="OwnerRoute.Closed"/>.</returns>
    internal static Func<string, string> ClosedOnShare(string verb, string nothing) => who =>
        $"keypaste {verb}: {who} closed the connection without answering, as a version older than this keypaste does with a request it doesn't know, so update it; {nothing}.";

    internal static string ClosedUnanswered(string verb, string who) =>
        $"keypaste {verb}: {who} closed the connection without answering. A version older than this keypaste does that with a change it doesn't know, so update it. Check the item to see whether the change was saved.";

    /// <summary>Tells the app this terminal has the link it handed over, answering whether the app took it; one it did not take may already be ended.</summary>
    private static async Task<bool> ReceivedAsync(ApproverClient client, EditRequest request, string link)
    {
        using var bound = new CancellationTokenSource(_attachBound);
        var reply = await client.ShareReceivedAsync(new ShareReceivedRequest(link) { Vault = request.Vault, Session = request.Session }, bound.Token);
        return reply is { Taken: true };
    }

    private static int MoreInput(CliContext context, string verb)
    {
        context.Refuse(
            $"keypaste {verb}: stdin held more lines than this command reads, such as a master password first; nothing was sent. Pipe only the value.");
        return ExitCode.UsageError;
    }

    /// <summary>
    /// Whether piped stdin holds a line beyond the values the verb read: a script written for a verb that
    /// opened the vault itself pipes the master password first, which is then never sent.
    /// </summary>
    /// <remarks>A pipe left open and silent counts as holding nothing more once a short wait passes, as it would have held no master password.</remarks>
    private static async Task<bool> CarriesMoreInputAsync(CliContext context)
    {
        if (context.Prompt.IsInteractive)
        {
            return false;
        }

        var reading = Task.Run(() =>
        {
            using var more = context.Prompt.ReadSecret(string.Empty);
            return more is not null;
        });

        try
        {
            return await reading.WaitAsync(_moreInputWait);
        }
        // Only the wait's own timeout means no more input; a TimeoutException the read threw is the read's failure.
        catch (TimeoutException timeout) when (!ReferenceEquals(timeout, reading.Exception?.InnerException))
        {
            return false;
        }
    }
}
