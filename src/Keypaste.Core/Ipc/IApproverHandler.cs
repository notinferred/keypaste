using Keypaste.Core.Audit;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ipc;

/// <summary>
/// Answers what the bridge asks. Implemented by whatever holds the unlocked vault and can reach a
/// human.
/// </summary>
/// <remarks>
/// <para>
/// Listing and releasing stay separate methods, and that is the listing-release separation surviving the
/// move onto a socket. Listing yields <see cref="EntryName"/>, which has nowhere to put a secret;
/// releasing yields a <see cref="CredentialReply"/>, or an <see cref="EnvReply"/> for a runner, the
/// only types here that have. Collapsing
/// them into one "handle a request" method would give the listing path a way to return a credential,
/// which is the single change most likely to turn <c>list_entry_names</c> into an exfiltration tool.
/// </para>
/// <para>
/// A connection id identifies the process on the other end for as long as it stays connected. It is
/// minted here rather than claimed by the peer, because a client's asserted name is not evidence of
/// anything (THREATS.md T-3) — this is, at least, evidence of being the same connection a human
/// approved something for.
/// </para>
/// </remarks>
public interface IApproverHandler
{
    /// <summary>What a handler that takes no edits from a terminal answers an edit or a lookup with.</summary>
    internal const string TakesNoTerminalEdits = "this keypaste process does not take changes from a terminal";

    /// <summary>Attaches a connection to the session holding the vault it names.</summary>
    /// <param name="request">The vault the bridge was configured with.</param>
    /// <param name="connectionId">The connection to attach.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The session, or why the connection was not attached.</returns>
    ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken);

    /// <summary>Which entry names may be shown to the agent on this connection.</summary>
    /// <param name="request">The exposure the bridge is configured with.</param>
    /// <param name="connectionId">Who is asking, for as long as they stay connected.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The names, or the reason there are none.</returns>
    ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken);

    /// <summary>Searches the items the agent on this connection may be shown.</summary>
    /// <param name="request">What to search for, and the exposure the bridge is configured with.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The items found, or why there are none. A handler that does not search refuses.</returns>
    ValueTask<FindReply> FindAsync(FindRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new FindReply(false, [], "this keypaste process does not search items", true) { Refusal = AuditMethod.NoSession });

    /// <summary>Records which of the items a search sent are in the answer the agent gets.</summary>
    /// <param name="request">The search and the items' handles.</param>
    /// <param name="connectionId">The connection it came on, which need not be the search's.</param>
    /// <param name="cancellationToken">Cancelled when the peer goes or the listener stops.</param>
    /// <returns>Whether it was recorded.</returns>
    ValueTask<ShownReply> ShownAsync(ShownRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ShownReply(false, "this keypaste process does not search items"));

    /// <summary>Decides one credential request, asking a human if it has to.</summary>
    /// <param name="request">What the agent asked for.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The decision, and the field value on the one path that has one.</returns>
    ValueTask<CredentialReply> RequestAsync(CredentialRequest request, string connectionId, CancellationToken cancellationToken);

    /// <summary>Decides an agent's linked set, asking a human before any of it leaves.</summary>
    /// <param name="request">The fields asked for, the anchor's first.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>Every field, or why none was released. A handler that releases no sets refuses.</returns>
    ValueTask<SetReply> RequestSetAsync(SetRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new SetReply { Decision = AuditDecision.Denied, Method = AuditMethod.NoSession, Reason = "this keypaste process does not release linked sets" });

    /// <summary>Decides one request for a project's env set, asking a human before any of it leaves.</summary>
    /// <param name="request">The project, and the command and directory the runner will start it in.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The whole set, or why none of it was released.</returns>
    ValueTask<EnvReply> ReleaseEnvAsync(EnvRequest request, string connectionId, CancellationToken cancellationToken);

    /// <summary>Loads a project's stage into the interactive shell that started the asking <c>keypaste</c>.</summary>
    /// <param name="request">The stage, the shell and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The set, or why none of it.</returns>
    ValueTask<EnvReply> LoadShellAsync(ShellLoadRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ValueTask.FromResult(new EnvReply(
            EnvResolved.Refused(request.Project, EnvOutcome.NoSession, profile: request.Stage),
            "this keypaste process does not load shells"));
    }

    /// <summary>Whether the shell a request names still holds its grant; releases nothing and records nothing.</summary>
    /// <param name="request">The stage, the shell and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>Whether the grant stands.</returns>
    ValueTask<ShellAliveReply> IsShellGrantAliveAsync(ShellLoadRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ShellAliveReply(false, "this keypaste process does not load shells"));

    /// <summary>Locks now.</summary>
    /// <param name="request">The attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>Whether the session the request was made under has ended. A handler that cannot lock refuses.</returns>
    ValueTask<LockReply> LockAsync(LockRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new LockReply(false, "this keypaste process does not lock on request"));

    /// <summary>Decides one agent's request to run a command with approved secrets, asking a human before any of it leaves.</summary>
    /// <param name="request">The program, command, directory, variables and reason.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The variables, or why none. A handler that does not serve runs refuses.</returns>
    ValueTask<RunReply> ReleaseRunAsync(RunRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ValueTask.FromResult(new RunReply(
            EnvResolved.Refused(request.Project ?? string.Empty, EnvOutcome.NoSession, profile: request.Profile),
            Audit.AuditMethod.NoSession,
            "this keypaste process does not run commands for agents"));
    }

    /// <summary>Changes one agent in this computer's rules and seals them.</summary>
    /// <param name="request">The change, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>What became of it. A handler that keeps no rules refuses.</returns>
    ValueTask<RulesChangeReply> ChangeRulesAsync(RulesChangeRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new RulesChangeReply(false, "this keypaste process keeps no agent rules"));

    /// <summary>Makes a terminal's edit to the vault's items, once the person allows it.</summary>
    /// <param name="request">The edit, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>What became of it. A handler that takes no edits refuses.</returns>
    ValueTask<EditReply> EditAsync(EditRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new EditReply(Audit.AuditDecision.Denied, Audit.AuditMethod.NoSession, TakesNoTerminalEdits));

    /// <summary>Takes a terminal's receipt for a share link a reply on this connection handed it.</summary>
    /// <param name="request">The receipt.</param>
    /// <param name="connectionId">The connection it came on.</param>
    /// <param name="cancellationToken">Cancelled when the peer goes or the listener stops.</param>
    /// <returns>Whether a link was waiting for it.</returns>
    ValueTask<ShareReceivedReply> ShareReceivedAsync(ShareReceivedRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ShareReceivedReply(false));

    /// <summary>Holds one part of the file a terminal's <c>set --attach</c> sends ahead of its edit on the same connection.</summary>
    /// <param name="request">The part, and the attachment it is sent under.</param>
    /// <param name="connectionId">Who is sending it.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>How much of the file is held. A handler that takes no edits refuses.</returns>
    ValueTask<AttachmentPartReply> AddAttachmentPartAsync(AttachmentPartRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new AttachmentPartReply(false, 0, TakesNoTerminalEdits));

    /// <summary>Says whether an item a terminal named exists, asking nobody.</summary>
    /// <param name="request">The item, and the attachment it is asked under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>Whether it exists. A handler that takes no edits refuses.</returns>
    ValueTask<ItemExistsReply> ItemExistsAsync(ItemExistsRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ItemExistsReply(null, Audit.AuditMethod.NoSession, TakesNoTerminalEdits));

    /// <summary>Reads the names in the vault's projects for the person's terminal, asking nobody.</summary>
    /// <param name="request">What is asked, and the attachment it is asked under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The names, never a value. A handler that takes no edits refuses.</returns>
    ValueTask<ProjectNamesReply> ReadProjectsAsync(ProjectNamesRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ProjectNamesReply(null, Audit.AuditMethod.NoSession, TakesNoTerminalEdits));

    /// <summary>Asks the person whether a folder may use a project and, on their Yes, seals its file and keeps the Yes.</summary>
    /// <param name="request">The folder, its file and the project.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>What was done. A handler that takes no edits refuses.</returns>
    ValueTask<LinkFolderReply> LinkFolderAsync(LinkFolderRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new LinkFolderReply(false, Audit.AuditMethod.NoSession, TakesNoTerminalEdits));

    /// <summary>Asks the person to save a value an agent named the place of, which the agent never receives.</summary>
    /// <param name="request">Where the value goes and why.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>Whether it was saved; a handler that saves nothing refuses.</returns>
    ValueTask<SaveReply> SaveAsync(SaveRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new SaveReply(AuditDecision.Denied, AuditMethod.NoSession, "this keypaste process does not save values agents ask for"));

    /// <summary>Decides an agent's request for a value by what it is for: a held one as a request for that field, a missing one typed by the person.</summary>
    /// <param name="request">What the agent asks for and why.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>What became of it; never a value the person typed.</returns>
    ValueTask<ValueReply> RequestValueAsync(ValueRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ValueReply(AuditDecision.Denied, AuditMethod.NoSession, "this keypaste process does not answer requests for values"));

    /// <summary>Asks the person to allow one change an agent names to an item it may see.</summary>
    /// <param name="request">The item, the change and why.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>Whether it was made; a handler that changes nothing refuses.</returns>
    ValueTask<ItemChangeReply> ChangeItemAsync(ItemChangeRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ItemChangeReply(AuditDecision.Denied, AuditMethod.NoSession, "this keypaste process does not change items agents ask about"));

    /// <summary>Pairs the browser attached on this connection.</summary>
    /// <param name="request">The extension's identification key, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The pairing, or why there is none. A handler that answers no browser refuses.</returns>
    ValueTask<BrowserReply> PairBrowserAsync(BrowserPairRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new BrowserReply(BrowserOutcome.Refused, _noBrowsers));

    /// <summary>Checks a pairing the browser attached on this connection holds.</summary>
    /// <param name="request">The pairing and its key, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>Whether it is this browser's. A handler that answers no browser refuses.</returns>
    ValueTask<BrowserReply> CheckBrowserAsync(BrowserCheckRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new BrowserReply(BrowserOutcome.Refused, _noBrowsers));

    /// <summary>Lists the names of a page's logins for the browser attached on this connection.</summary>
    /// <param name="request">The pairing, its key and the page, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The names, or why none. A handler that answers no browser refuses.</returns>
    ValueTask<BrowserListReply> ListBrowserAsync(BrowserListRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new BrowserListReply(BrowserOutcome.Refused, _noBrowsers));

    /// <summary>Decides whether the login the person picked in a page's list is filled for the browser attached on this connection.</summary>
    /// <param name="request">The pairing, its key, the page and the item, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The login released, or why none was. A handler that answers no browser refuses.</returns>
    ValueTask<BrowserFillReply> ReleaseBrowserAsync(BrowserReleaseRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new BrowserFillReply(BrowserOutcome.Refused, _noBrowsers));

    /// <summary>Brings keypaste forward for what the person pressed in a page's list.</summary>
    /// <param name="request">What to show, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>Whether keypaste was brought forward. A handler that answers no browser refuses.</returns>
    ValueTask<BrowserReply> ShowBrowserAsync(BrowserShowRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new BrowserReply(BrowserOutcome.Refused, _noBrowsers));

    /// <summary>Locks now for the browser attached on this connection, asking nobody.</summary>
    /// <param name="request">The attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>Whether the session the request was made under has ended. A handler that answers no browser refuses.</returns>
    ValueTask<BrowserReply> LockBrowserAsync(BrowserLockRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new BrowserReply(BrowserOutcome.Refused, _noBrowsers));

    /// <summary>Generates a password at the person's click for the browser attached on this connection.</summary>
    /// <param name="request">The pairing, its key, the page and its field's rules, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The password, or why none. A handler that answers no browser refuses.</returns>
    ValueTask<BrowserGenerateReply> GenerateBrowserAsync(BrowserGenerateRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new BrowserGenerateReply(BrowserOutcome.Refused, _noBrowsers));

    /// <summary>Writes a login a page's form held, as the person answered, for the browser attached on this connection.</summary>
    /// <param name="request">The pairing, its key, the page, the answer and the login, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>What was written, or why nothing was. A handler that answers no browser refuses.</returns>
    ValueTask<BrowserSaveReply> SaveBrowserAsync(BrowserSaveRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new BrowserSaveReply(BrowserOutcome.Refused, _noBrowsers));

    /// <summary>Fills the one-time code of the login the person picked for the browser attached on this connection.</summary>
    /// <param name="request">The pairing, its key, the page and the item, and the attachment it is made under.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>The code, or why none. A handler that answers no browser refuses.</returns>
    ValueTask<BrowserCodeReply> CodeBrowserAsync(BrowserCodeRequest request, string connectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new BrowserCodeReply(BrowserOutcome.Refused, _noBrowsers));

    /// <summary>What a handler that answers no browser says.</summary>
    private const string _noBrowsers = "this keypaste process does not answer browsers";

    /// <summary>Tells the handler a connection has gone, so what it had can go with it.</summary>
    /// <param name="connectionId">The connection that ended.</param>
    void Disconnected(string connectionId);

    /// <summary>
    /// A reply this handler made that never reached its peer: the peer went before it could be written, or the write failed. What
    /// a reply hands over can then be taken back, such as a share link made for a terminal that has gone.
    /// </summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="request">The request's frame.</param>
    /// <param name="reply">The reply's frame, zeroed by the caller once this returns.</param>
    void Undelivered(string connectionId, ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply)
    {
    }
}
