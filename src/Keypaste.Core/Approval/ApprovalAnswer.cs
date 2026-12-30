using Keypaste.Messages.Requests;

namespace Keypaste.Core.Approval;

/// <summary>
/// The answer to a prompt. Only an approval offered by that prompt can release a credential.
/// </summary>
/// <remarks>
/// A refusal reason explains a denial to the agent and the log. Treat every unexpected answer as a denial (docs/security-model.md law 7).
/// <see cref="ApprovalAnswers.Releases"/> accepts only <see cref="ApprovedOnce"/>. The credential path handles <see cref="AlwaysAllowed"/> only when offered.
/// </remarks>
public enum ApprovalAnswer
{
    /// <summary>Nobody was asked, because nothing could ask them. The default, and a denial.</summary>
    NoChannel = 0,

    /// <summary>A human said no.</summary>
    Denied = 2,

    /// <summary>Nobody answered inside the window. Silence is a denial, not a maybe.</summary>
    TimedOut = 3,

    /// <summary>The client gave up on the request, or the connection went away, before an answer.</summary>
    Cancelled = 4,

    /// <summary>
    /// The line was full and this one could not wait its turn: it held <see cref="WaitingRequests.MaximumInLine"/>
    /// requests, or <see cref="WaitingRequests.MaximumPerAsker"/> of its asker's, or the request never waits and a card was up.
    /// </summary>
    Busy = 5,

    /// <summary>
    /// The same request was refused a moment ago and has not served its cooldown. Stops "the human
    /// said no, ask again immediately".
    /// </summary>
    Cooldown = 6,

    /// <summary>Asking went wrong. Fail closed (docs/security-model.md law 7).</summary>
    Failed = 7,

    /// <summary>A human allowed this one request and nothing after it.</summary>
    ApprovedOnce = 8,

    /// <summary>A human allowed this request with Always allow: this agent gets this item's field, or the item they picked, without asking from now on.</summary>
    AlwaysAllowed = 9,

    /// <summary>The person is being asked, and the agent chose not to wait for them: its next identical request collects what they say.</summary>
    AskedOnly = 10,
}
