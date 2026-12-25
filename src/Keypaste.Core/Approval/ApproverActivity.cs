namespace Keypaste.Core.Approval;

/// <summary>What an owner's gate holds, as a person inspecting it sees it: never a value.</summary>
/// <param name="Waiting">The request in front of a person; at most one, because the gate asks one at a time.</param>
public sealed record ApproverActivity(IReadOnlyList<WaitingRequest> Waiting)
{
    /// <summary>Nothing waiting, which is what a session that is not live holds.</summary>
    public static ApproverActivity None { get; } = new([]);

    /// <summary>The agent's run in front of a person; at most one.</summary>
    public IReadOnlyList<WaitingRun> WaitingRuns { get; init; } = [];

    /// <summary>The <c>keypaste run --session</c> request in front of a person; at most one.</summary>
    public IReadOnlyList<WaitingEnv> WaitingEnvs { get; init; } = [];

    /// <summary>The terminal's edit in front of a person; at most one.</summary>
    public IReadOnlyList<WaitingEdit> WaitingEdits { get; init; } = [];

    /// <summary>The agent's linked set in front of a person; at most one.</summary>
    public IReadOnlyList<WaitingSet> WaitingSets { get; init; } = [];

    /// <summary>The agent's request to save a value in front of a person; at most one.</summary>
    public IReadOnlyList<WaitingSave> WaitingSaves { get; init; } = [];

    /// <summary>The agent's request to change an item in front of a person; at most one.</summary>
    public IReadOnlyList<WaitingChange> WaitingChanges { get; init; } = [];

    /// <summary>How many requests wait for the person in the waiting line, the one asked now and those behind it: a card's "n of N" total, its held cards aside.</summary>
    public int InLine { get; init; }
}
