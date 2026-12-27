using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Editing;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// Puts a terminal's edit to the person and makes it in the owner's own unlocked vault, saving it under
/// the owner's claim.
/// </summary>
/// <remarks>
/// <para>
/// The edit is checked against the vault as its card comes up and again before it is written, by the
/// same code the CLI runs on a vault it opens itself, and a change other than the one shown is refused.
/// The items are held to their permanent IDs, so an item that took a shown one's path meanwhile is never written.
/// An edit that can't be made is put to the person too, so a terminal learns what the vault holds only from
/// their answer. The person sees names, never a value.
/// </para>
/// <para>
/// Any program can type a terminal command, so a refused or unanswered edit holds back the next one, and
/// every request for more access from an agent or a terminal, for a minute (THREATS.md T-11). A vault
/// that differs from its file is refused before anyone is asked, and an edit is written only while the
/// unlock it was asked under is live. Its line is written before the vault is saved, and one whose line
/// or save fails is taken back out of the open vault, so no later save writes what the reply says was not made.
/// </para>
/// </remarks>
public sealed partial class SessionEditor
{
    private readonly ApprovalGate _gate;
    private readonly Func<SessionLifetime, Vault?> _unlockedFor;
    private readonly Func<SessionLifetime, Func<Vault, bool>, AgentSave> _write;
    private readonly TimeProvider _clock;
    private readonly Action<string>? _narrate;
    private readonly Action<EditDone>? _edited;

    /// <summary>Builds the editor for one unlock's gate.</summary>
    /// <param name="gate">Where the person is asked, under the same slot and cooldown as agents.</param>
    /// <param name="unlockedFor">The vault while a lifetime is live, otherwise null.</param>
    /// <param name="write">Runs an edit on the lifetime's vault and saves it under the owner's claim.</param>
    /// <param name="clock">What time it is.</param>
    /// <param name="narrate">Where the owner says what it decided, or null.</param>
    /// <param name="edited">Told of each edit once it is saved, or null.</param>
    internal SessionEditor(
        ApprovalGate gate,
        Func<SessionLifetime, Vault?> unlockedFor,
        Func<SessionLifetime, Func<Vault, bool>, AgentSave> write,
        TimeProvider clock,
        Action<string>? narrate,
        Action<EditDone>? edited)
    {
        _gate = gate;
        _unlockedFor = unlockedFor;
        _write = write;
        _clock = clock;
        _narrate = narrate;
        _edited = edited;
    }

    /// <summary>Decides one edit: checks it, asks the person, then writes and saves it.</summary>
    /// <param name="request">The edit, already admitted to <paramref name="lifetime"/>.</param>
    /// <param name="lifetime">The unlock it was asked under.</param>
    /// <param name="record">Writes the line of an edit about to be saved, answering whether it was written.</param>
    /// <param name="waiting">The lifetime's <see cref="SessionLifetime.Waiting"/> as the request began, which a lock or a reload withdraws.</param>
    /// <param name="cancellationToken">Withdraws the question when the terminal stops waiting, the vault is locked or it is reloaded.</param>
    /// <returns>What became of it, and whether its line is already written.</returns>
    internal async ValueTask<EditReply> DecideAsync(
        EditRequest request,
        SessionLifetime lifetime,
        Func<EditReply, bool> record,
        CancellationToken waiting,
        CancellationToken cancellationToken)
    {
        var edit = request.Edit;

        if (!edit.TryValidate(out var invalid) || !edit.IsComplete)
        {
            return Refused(AuditMethod.InvalidRequest, invalid.Length > 0 ? invalid : "the edit is missing a value it writes", EditRefusalKind.Invalid);
        }

        if (_unlockedFor(lifetime) is not { } vault)
        {
            return Refused(AuditMethod.VaultLocked, "the vault is locked");
        }

        if (Unsaveable(vault) is { } unsaveable)
        {
            return unsaveable;
        }

        TerminalEdit made;

        try
        {
            made = TerminalEdits.Generate(edit);
        }
        catch (ArgumentException failure)
        {
            return Refused(AuditMethod.InvalidRequest, failure.Message, EditRefusalKind.Invalid);
        }

        var asking = new Asking(this, made, lifetime);
        var (isAllowed, method, why) = await ConfirmAsync(edit.Subject, asking.Prompt, "make the change where the vault is unlocked", cancellationToken).ConfigureAwait(false);

        if (!lifetime.IsLive || waiting.IsCancellationRequested)
        {
            return Withdrawn(lifetime);
        }

        if (!isAllowed)
        {
            return Refused(method, why);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Refused(AuditMethod.Cancelled, "the request was withdrawn before anything was written");
        }

        if (asking.Told() is { } told)
        {
            return told;
        }

        if (!lifetime.TryCommitAfter(waiting))
        {
            return Withdrawn(lifetime);
        }

        var shown = asking.Preview!.Item;
        EditResult? result = null;
        const string allowed = "a person allowed it, and the vault holds it";
        var written = LoggedWrite.Run(
            _write,
            lifetime,
            open => (result = TerminalEdits.Apply(open, made, asking.Scene, asking.Preview)).Done is { Outcome: not EditOutcome.Unchanged },
            () => record(new EditReply(AuditDecision.Granted, AuditMethod.Prompt, allowed) { Done = result?.Done }));

        if (result?.Refusal is { } late)
        {
            return Refused(AuditMethod.VaultChanged, $"a person allowed it, and then: {Said(late)}", late.Kind);
        }

        if (written.Unrecorded)
        {
            _narrate?.Invoke($"did not change {shown}: {LoggedWrite.Unrecorded}");
            return Refused(AuditMethod.Failed, LoggedWrite.Unrecorded);
        }

        if (!written.Made || result?.DoneIn(_unlockedFor(lifetime)) is not { } done)
        {
            _narrate?.Invoke($"did not change {shown}: {written.SaveReason}");
            var after = written.Recorded ? "a person allowed it, and it was recorded and then not saved, so it was not made" : "a person allowed it, and the vault was not saved";
            return Refused(written.SaveMethod, $"{after}: {written.SaveReason}");
        }

        _narrate?.Invoke($"changed {shown} for keypaste {edit.Verb}");
        _edited?.Invoke(done);

        return new EditReply(AuditDecision.Granted, AuditMethod.Prompt, allowed) { Done = done, Recorded = true };
    }

    /// <summary>Puts a terminal's request to the person, under the same slot and cooldown as every other, and says why when it was not allowed.</summary>
    /// <param name="subject">What the terminal named, as it typed it.</param>
    /// <param name="prompt">Reads what the person is shown once its turn has come; null withdraws the request.</param>
    /// <param name="otherwise">What the person can do instead while a refusal holds it back.</param>
    /// <param name="cancellationToken">Withdraws the question when the terminal stops waiting or the vault is locked.</param>
    /// <returns>Whether the person allowed it, and keypaste's words for why not, which say nothing of what the vault holds.</returns>
    internal async ValueTask<(bool Allowed, AuditMethod Method, string Reason)> ConfirmAsync(
        string subject, Func<TerminalEditPrompt?> prompt, string otherwise, CancellationToken cancellationToken)
    {
        var answer = await _gate.AskAsync([ApprovalGate.AskedForMore], prompt, cancellationToken).ConfigureAwait(false);

        if (answer.Releases())
        {
            return (true, AuditMethod.Prompt, "a person allowed it");
        }

        var why = answer switch
        {
            ApprovalAnswer.Denied => "a person refused this change",
            ApprovalAnswer.Cooldown => _gate.CoolingDown(otherwise),
            ApprovalAnswer.TimedOut => "nobody answered inside the window",
            ApprovalAnswer.Busy => "another prompt is waiting for an answer; try again once it is answered",
            ApprovalAnswer.Cancelled => "the request was withdrawn before anybody answered",
            _ => "the prompt could not be shown, so nobody was asked",
        };

        _narrate?.Invoke($"did not change {EntryNameSanitizer.SanitizePath(subject).Text}: {why}");
        return (false, answer.ToAuditMethod(), why);
    }

    /// <summary>What the terminal gets once the person lets it be told that nothing can change, with what to do next.</summary>
    private static string Said(TerminalEdit edit, EditRefusal refusal)
    {
        const string Items = "keypaste ls lists the items, and keypaste show one item's fields and attachments.";
        const string Projects = "keypaste project ls lists the projects, and keypaste project show one project's stages and variables.";

        var next = (refusal.Kind, edit) switch
        {
            (not EditRefusalKind.NotFound, _) or (_, SetDetails) => null,
            (_, SetFields) => "Create it with keypaste set first, or find its name with keypaste ls.",
            (_, EnvRemoveKey { Entry: null }) => Projects,
            (_, EnvRemoveKey) => $"{Projects} {Items}",
            (_, RevokeShare) => "keypaste share ls lists the links.",
            _ => Items,
        };

        return next is null ? Said(refusal) : $"{Said(refusal).TrimEnd('.')}. {next}";
    }

    /// <summary>The refusal of an edit a lock, a reload or a merge withdrew before it was saved.</summary>
    /// <remarks>Told apart by the lifetime, since a reload or a merge replaces the wait before it cancels the one it replaced.</remarks>
    private static EditReply Withdrawn(SessionLifetime lifetime) =>
        lifetime.IsLive
            ? Refused(AuditMethod.VaultChanged, $"{lifetime.WithdrawnBecause} before this was saved")
            : Refused(AuditMethod.VaultLocked, Agents.AgentSave.LockedFirst.Reason);

    internal static string Said(EditRefusal refusal) =>
        refusal.Then.Count == 0 ? refusal.Reason
        : refusal.Reason[^1] == ':' ? $"{refusal.Reason} {string.Join(", ", refusal.Then)}"
        : $"{refusal.Reason}. {string.Join(" ", refusal.Then)}";

    private static EditReply Refused(AuditMethod method, string reason, EditRefusalKind? refusal = null) =>
        new(AuditDecision.Denied, method, reason) { Refusal = refusal };

    /// <summary>One edit put to the person, checked against the vault only as its turn comes.</summary>
    /// <remarks>Until then nothing about it has been read, so an answer given without the person can't depend on what the vault holds (THREATS.md T-43).</remarks>
    private sealed class Asking(SessionEditor editor, TerminalEdit edit, SessionLifetime lifetime)
    {
        private EditCheck _check = new();

        /// <summary>When the edit was checked, which it is written by too.</summary>
        internal EditScene Scene { get; private set; } = new(default(DateTimeOffset));

        /// <summary>The change the person was shown, or null when nothing would change.</summary>
        internal EditPreview? Preview => _check.Preview;

        /// <summary>Checks the edit and says what the person is asked, or null once the vault is locked or replaced.</summary>
        internal TerminalEditPrompt? Prompt()
        {
            Scene = new EditScene(editor._clock.GetUtcNow());

            try
            {
                if (editor._unlockedFor(lifetime) is not { } vault)
                {
                    return null;
                }

                _check = TerminalEdits.Check(vault, edit, Scene);
            }
            catch (Exception failure) when (failure is VaultException or ArgumentException)
            {
                _check = new EditCheck { Refusal = new EditRefusal(EditRefusalKind.Conflict, failure.Message) };
            }
            catch (ObjectDisposedException)
            {
                return null;
            }

            return TerminalEditPrompt.For(edit, _check);
        }

        /// <summary>What the terminal is told when nothing can change, which the person has allowed; null when there is a change to make.</summary>
        internal EditReply? Told() => _check switch
        {
            { Refusal: { } refusal } => Refused(AuditMethod.Unchanged, Said(edit, WholeNames.Refusal(refusal)), refusal.Kind) with { TellsProject = refusal.TellsProject },
            { Unchanged: { } held } => new EditReply(AuditDecision.Denied, AuditMethod.Unchanged, $"{string.Join(" ", _check.AlreadySo)} Nothing was written.")
            {
                Done = held,
                TellsProject = held.Action == EditAction.EnvTag || held.Keys.Count > 0,
            },
            _ => null,
        };
    }
}
