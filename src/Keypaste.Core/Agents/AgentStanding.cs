using Keypaste.Local;

namespace Keypaste.Core.Agents;

/// <summary>What an Allow the person sets for an agent now would hold for, or why none can be set.</summary>
public enum AllowHolds
{
    /// <summary>The program its maker signed, whenever it runs.</summary>
    ForItsMaker = 0,

    /// <summary>Any program that uses its name.</summary>
    ForAnyProgram = 1,

    /// <summary>The one run of it that is connected, until that run or keypaste ends.</summary>
    ForThisRun = 2,

    /// <summary>None can be set: no run of it is connected, or the system doesn't say which program it is.</summary>
    NotConnected = 3,

    /// <summary>None can be set: several runs are open, and nothing tells which one is meant. One that holds the agent's Allows counts though it isn't connected.</summary>
    SeveralConnected = 4,

    /// <summary>None can be set until the person says that it is their tool.</summary>
    NotConfirmed = 5,
}

/// <summary>What a tool's page says of which program its settings are for.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Confirmed">What the person said when asked whether it is their tool.</param>
/// <param name="Allows">What an Allow set now would hold for.</param>
public sealed record AgentStanding(string Agent, AgentConfirmation Confirmed, AllowHolds Allows)
{
    /// <summary>The maker its settings are for, as a person reads it, or null for none.</summary>
    public string? Maker { get; init; }

    /// <summary>Whether any program that uses its name has what is set for it.</summary>
    public bool IsAnyProgram { get; init; }

    /// <summary>Whether that can be turned on: only for a tool some or all of whose runs keypaste can't check on this computer.</summary>
    public bool CanBeAnyProgram { get; init; }

    /// <summary>Whether keypaste can check on this computer who made a tool of that name. Some of its runs still can't be where <see cref="CanBeAnyProgram"/>.</summary>
    public bool IsChecked { get; init; }

    /// <summary>The process number of the run its yeses hold for, or null while they hold for none.</summary>
    public int? Run { get; init; }

    /// <summary>The run an Allow set now would hold for, or null where it would hold for none or for more than one run.</summary>
    public InputPeer? NextRun { get; init; }

    /// <summary>How many runs of it are connected.</summary>
    public int Connected { get; init; }

    /// <summary>Whether an Allow can be set now.</summary>
    public bool CanAllow => Allows is AllowHolds.ForItsMaker or AllowHolds.ForAnyProgram or AllowHolds.ForThisRun;

    /// <summary>Whether what it is allowed ends when its run does. One the person wasn't asked about is tied to a run by their yes where nobody can check it.</summary>
    public bool EndsWithItsRun => !IsAnyProgram && Maker is null && (!IsChecked || Confirmed == AgentConfirmation.Yes);

    /// <summary>Whether what is allowed counts for a program now. Until then it asks each time, for at most the default number of values at once.</summary>
    public bool HasItsAllows => IsAnyProgram || (Confirmed == AgentConfirmation.Yes && (Maker is not null || Run is not null));
}
