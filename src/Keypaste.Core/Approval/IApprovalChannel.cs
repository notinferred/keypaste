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
    /// <summary>Shows an agent's request to a human and waits for their answer.</summary>
    /// <param name="question">The request. Render what it says as inert text (<see cref="Agents.AskWords"/>).</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human said, with what they picked, typed or let the agent do from now on, or why they were not asked.</returns>
    /// <remarks>Nothing is picked or typed for them, and an allow that lacks what was asked for is a no.</remarks>
    ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken);

    /// <summary>Asks a human whether an agent connected by its name alone is still their tool, and waits for their answer.</summary>
    /// <param name="question">What to show. Render it as inert text.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>What the human said; a window closed without an answer said nothing, which is neither a yes nor a no.</returns>
    /// <remarks>A channel that cannot show this has asked nobody: the agent stays unconfirmed, and its request is refused.</remarks>
    ValueTask<ToolAnswer> AskAsync(ToolQuestion question, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ToolAnswer.Unanswered);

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
