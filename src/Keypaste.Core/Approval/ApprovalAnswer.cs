namespace Keypaste.Core.Approval;

/// <summary>
/// The answer to a prompt. Only an approval offered by that prompt can release a credential.
/// </summary>
/// <remarks>
/// A refusal reason explains a denial to the agent and the log. Treat every unexpected answer as a denial (docs/security-model.md law 7).
/// <see cref="ApprovalAnswers.Releases"/> accepts only <see cref="ApprovedOnce"/>.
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
    /// As many requests waited as may (<see cref="ApprovalLimits.MostWaiting"/>), or the request never waits and a card was up.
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

    /// <summary>The person is being asked, and the agent chose not to wait for them: its next identical request collects what they say.</summary>
    AskedOnly = 10,

    /// <summary>What agents may do changed in a way that settles the request or what it asks, so it is decided again from the start. It allows nothing.</summary>
    SettingsChanged = 11,

    /// <summary>For a question about switches that are off (<see cref="Agents.AgentAsk.SwitchesOff"/>), a human keeps them off, which is saved, so nobody is asked about them again until they are turned on. It allows nothing.</summary>
    KeptOff = 12,

    /// <summary>The person allowed this same request before, and one request already used that. It gives nothing: the agent is told only that it was used.</summary>
    Repeated = 13,
}
