namespace Keypaste.Core.Approval;

/// <summary>
/// Somewhere a human can be shown a request and answer it.
/// </summary>
/// <remarks>
/// <para>
/// One method, because a channel has one job. A terminal prompt, a native OS dialog and the
/// desktop app's approval window are all implementations of this, so every front end shares one
/// approval flow.
/// </para>
/// <para>
/// <b>The contract a channel has to keep.</b> It must honour its cancellation token by
/// withdrawing whatever it put in front of the human — a
/// dialog left on screen for a request nobody is waiting for is how somebody approves something
/// into the void. It must never return <see cref="ApprovalAnswer.ApprovedOnce"/> for anything except that explicit
/// choice; a closed window, an ignored prompt, a stray keystroke and an unreadable answer are
/// all denials. And it must not enforce its own deadline as though it were the deadline:
/// <see cref="ApprovalGate"/> owns the window, so that a channel which forgets still cannot leave a
/// request open forever.
/// </para>
/// </remarks>
public interface IApprovalChannel
{
    /// <summary>Shows a request to a human and waits for their answer.</summary>
    /// <param name="prompt">What to show. Already sanitized and capped; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human said, or why they were not asked.</returns>
    ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken);

    /// <summary>Shows a request more than one item answers to and waits for the person to pick one and answer.</summary>
    /// <param name="prompt">What to show, its <see cref="ApprovalPrompt.Candidates"/> the items. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the person said and which candidate they picked, or why they were not asked.</returns>
    /// <remarks>
    /// No candidate is picked until the person picks one, and no allow can be pressed before that. A channel that cannot
    /// show a picker has asked nobody, which is a no.
    /// </remarks>
    ValueTask<ItemPick> AskToPickAsync(ApprovalPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ItemPick.NoChannel);

    /// <summary>Shows an agent's request to save a value and waits for the person to enter one and save it, or not.</summary>
    /// <param name="prompt">Where the value would go and why. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the person said, with the value only when they saved one.</returns>
    /// <remarks>
    /// No value is entered for them and nothing is saved until they press Save, which works a moment after the prompt is up and,
    /// where it replaces a value, only once they confirm that. A channel that cannot show this has asked nobody, which is a no.
    /// </remarks>
    ValueTask<SaveAnswer> AskToSaveAsync(SavePrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(SaveAnswer.NoChannel);

    /// <summary>Asks the person to type a value keypaste does not hold, and what to do with it: Use once, Save as a field…, Link, or Deny.</summary>
    /// <param name="prompt">Who asks, the project, stage and variable, and what is offered. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the person chose, with the value only for Use once or a save.</returns>
    /// <remarks>
    /// Nothing is typed for them and no answer but Deny works until the prompt is armed; it opens with nothing focused, Return can only use once,
    /// and a save or a link takes a deliberate click. An answer the prompt did not offer is a no. A channel that cannot show this has
    /// asked nobody, which is a no.
    /// </remarks>
    ValueTask<ValueAnswer> AskForValueAsync(ValuePrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ValueAnswer.NoChannel);

    /// <summary>Shows a value an agent hands over, masked with Reveal, and waits for the person to save it where they choose, or deny it.</summary>
    /// <param name="prompt">Who sends it, the value, its origin and where it may go. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the person chose.</returns>
    /// <remarks>
    /// Asked every time: no rule answers it. It opens with nothing focused, Save works a moment after the prompt is up and, where it replaces a
    /// value, only once they confirm that. A channel that cannot show this has asked nobody, which is a no.
    /// </remarks>
    ValueTask<SuppliedAnswer> AskAsync(SuppliedValuePrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(SuppliedAnswer.NoChannel);

    /// <summary>Asks the person which item answers for a variable two items in a stage hold with different values, or to deny the run.</summary>
    /// <param name="prompt">The project, stage and variable, and each item. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the person chose.</returns>
    /// <remarks>No item is preselected for an allow before the prompt is armed; it opens with nothing focused. A channel that cannot show this has asked nobody, which is a no.</remarks>
    ValueTask<ClashAnswer> AskAsync(ClashPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ClashAnswer.NoChannel);

    /// <summary>Offers another stage's value for a stage that lacks the variable: Use for the stage, Enter another value, or Deny.</summary>
    /// <param name="offer">The offer. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the person chose; Return enters another value, and reuse takes a click.</returns>
    /// <remarks>A channel that cannot show this has asked nobody, which is a no.</remarks>
    ValueTask<StageReuseAnswer> AskAsync(StageReuseOffer offer, CancellationToken cancellationToken) =>
        ValueTask.FromResult(StageReuseAnswer.NoChannel);

    /// <summary>Shows an agent's request to change an item and waits for the person to allow it once or deny it.</summary>
    /// <param name="prompt">The item, the change and why. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the person said, or why they were not asked.</returns>
    /// <remarks>Deny and Allow only, the allow armed a moment after the prompt is up. A channel that cannot show this has asked nobody, which is a no.</remarks>
    ValueTask<ApprovalAnswer> AskAsync(ItemChangePrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ApprovalAnswer.NoChannel);

    /// <summary>Shows an agent's linked set to a human and waits for their answer.</summary>
    /// <param name="prompt">What to show: each item and field. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human said, or why they were not asked.</returns>
    /// <remarks>Deny and Allow once only. A channel that cannot show this has asked nobody, which is a no.</remarks>
    ValueTask<ApprovalAnswer> AskAsync(SetPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ApprovalAnswer.NoChannel);

    /// <summary>Shows a request for a project's env set to a human and waits for their answer.</summary>
    /// <param name="prompt">What to show. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human said, or why they were not asked.</returns>
    /// <remarks>A channel that cannot show this has asked nobody, which is a no.</remarks>
    ValueTask<ApprovalAnswer> AskAsync(EnvReleasePrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ApprovalAnswer.NoChannel);

    /// <summary>Shows a shell's request to load a project's stage and waits for the person's answer.</summary>
    /// <param name="prompt">What to show. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the person said, or why they were not asked.</returns>
    /// <remarks>
    /// Deny and Allow in this terminal only, the allow returned as <see cref="ApprovalAnswer.ApprovedOnce"/>: the prompt says
    /// what it keeps, and keypaste keeps it. Where <see cref="ShellLoadPrompt.DenyByDefault"/> says so, no key but the allow's own
    /// allows. A channel that cannot show this has asked nobody, which is a no.
    /// </remarks>
    ValueTask<ApprovalAnswer> AskAsync(ShellLoadPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ApprovalAnswer.NoChannel);

    /// <summary>
    /// Asks the person whether a folder uses the project its verified <c>.env.keypaste</c> names, Deny or Allow this folder. Anything
    /// but a press of the allow is a denial.
    /// </summary>
    /// <param name="prompt">What to show.</param>
    /// <param name="cancellationToken">Withdraws the question.</param>
    /// <returns>The answer; a channel that cannot ask answers <see cref="ApprovalAnswer.NoChannel"/>.</returns>
    ValueTask<ApprovalAnswer> AskAsync(FolderAllowPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ApprovalAnswer.NoChannel);

    /// <summary>
    /// Asks the person whether to seal a changed or unsealed <c>.env.keypaste</c> again, showing it against the copy last verified
    /// here: Not now or Seal again. Anything but a press of Seal again leaves the file unused.
    /// </summary>
    /// <param name="prompt">What to show.</param>
    /// <param name="cancellationToken">Withdraws the question.</param>
    /// <returns>The answer; a channel that cannot ask answers <see cref="ApprovalAnswer.NoChannel"/>.</returns>
    ValueTask<ApprovalAnswer> AskAsync(FileSealPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ApprovalAnswer.NoChannel);

    /// <summary>Shows an agent's request to run a command with secrets to a human and waits for their answer.</summary>
    /// <param name="prompt">What to show. Already checked and sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human said, or why they were not asked.</returns>
    /// <remarks>A channel that cannot show this has asked nobody, which is a no.</remarks>
    ValueTask<ApprovalAnswer> AskAsync(RunPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ApprovalAnswer.NoChannel);


    /// <summary>Asks a human to allow a terminal's edit to the vault, and waits for their answer.</summary>
    /// <param name="prompt">What to show. Already sanitized; render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human said, or why they were not asked.</returns>
    /// <remarks>A channel that cannot show this has asked nobody, which is a no: nothing is written.</remarks>
    ValueTask<ApprovalAnswer> AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ApprovalAnswer.NoChannel);

    /// <summary>Asks a human to pair a browser whose code they compare, under a name they may change, and waits for their answer.</summary>
    /// <param name="prompt">What to show. Render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human said, with the name they gave it, or why they were not asked.</returns>
    /// <remarks>A channel that cannot show this has asked nobody, which is a no: nothing is paired.</remarks>
    ValueTask<PairingAnswer> AskAsync(PairingPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(PairingAnswer.NoChannel);

    /// <summary>Asks a human, in keypaste's window centered on the desktop, which saved login a page's new password belongs to, or to save a new one.</summary>
    /// <param name="prompt">What to show. Render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human chose, or why they were not asked.</returns>
    /// <remarks>A channel that cannot show this has asked nobody, which is a no: nothing is written.</remarks>
    ValueTask<LoginChoiceAnswer> AskAsync(LoginChoicePrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(LoginChoiceAnswer.NoChannel);

    /// <summary>Asks a human whether a paired browser may be offered a sign-in frame's own logins inside another site's page, and waits for their answer.</summary>
    /// <param name="prompt">What to show. Render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human said, or why they were not asked; only <see cref="ApprovalAnswer.ApprovedOnce"/> trusts it.</returns>
    /// <remarks>A channel that cannot show this has asked nobody, which is a no: nothing is trusted.</remarks>
    ValueTask<ApprovalAnswer> AskAsync(FrameTrustPrompt prompt, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ApprovalAnswer.NoChannel);
}
