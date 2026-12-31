using Keypaste.Access;
using Keypaste.Core.Agents;

namespace Keypaste.Desktop.Session;

/// <summary>
/// What the screens for agents read and change: the sentences that decide in the open vault, who is connected, and what the person can pick
/// from. A screen writes nothing itself; it says what is to change, and whoever keeps the sentences saves them and reads them again.
/// </summary>
internal interface IAgentAccess : IAccessReader
{
    /// <summary>Raised on the UI thread once anything here changed.</summary>
    event EventHandler? Changed;

    /// <summary>The agents connected, in the order they are listed.</summary>
    IReadOnlyList<ConnectedAgent> Agents { get; }

    /// <summary>Why what the person set isn't followed, in words for the person; empty while it is.</summary>
    string RulesProblem { get; }

    /// <summary>Why no agent's request is answered in this vault now, or null while they are.</summary>
    AgentsRefusal? Refusal { get; }

    /// <summary>The vault whose person is to say whether it moved or is a copy, or null.</summary>
    MovedVault? Moved { get; }

    /// <summary>The IDs of the tools that are set up on this computer to reach this vault and aren't connected in it, which shows them nothing.</summary>
    IReadOnlyList<string> NotConnectedHere { get; }

    /// <summary>Whether an AI tool without a name asked here lately. It sees what all agents see, within what its own setup line shows, and asks for what they get without asking, so nothing can be chosen for it until it is set up with a name.</summary>
    bool HasUnnamed { get; }

    /// <summary>What the vault holds.</summary>
    VaultHoldings Holds { get; }

    /// <summary>What it holds that a setting can be about.</summary>
    VaultContents Contents { get; }

    /// <summary>How many keys are marked not secret, whose values an agent may read without asking unless reading is refused there.</summary>
    int KeysNotSecret { get; }

    /// <summary>What an agent did today, or all of them for null, the latest first.</summary>
    IReadOnlyList<AgentDeed> Today(string? agent);

    /// <summary>Why nothing can be kept in the vault now, in words for the person, or null while it can. Asked again each time, since a file can be marked read-only while it is open.</summary>
    string? WhyNotKept { get; }

    /// <summary>Changes the sentences and keeps them.</summary>
    /// <param name="change">Makes the new sentences from those that decide at that moment, so one saved meanwhile isn't lost.</param>
    /// <param name="shown">What the person was told of the agent it is about, or null for all agents. An Allow that would now hold for another run than that said isn't kept.</param>
    /// <returns>Null once they are kept, or why they aren't, in words for the person.</returns>
    ValueTask<string?> SaveAsync(Func<LinkedAccess, AccessSentences> change, AgentStanding? shown = null);

    /// <summary>Keeps what the person said of <see cref="Moved"/>.</summary>
    /// <param name="isMoved">Whether it moved, which keeps all that was set for it; a copy keeps what it refuses.</param>
    /// <returns>Null once it is kept, or why it isn't, in words for the person.</returns>
    ValueTask<string?> SettleMoveAsync(bool isMoved);

    /// <summary>Lets any program that uses an agent's name have what is set for it, or no longer.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="isAny">Whether any program does.</param>
    /// <returns>Null once it is kept, or why it isn't, in words for the person.</returns>
    ValueTask<string?> LetAnyProgramAsync(string agent, bool isAny);

    /// <summary>Whether this system can check who made the tool an agent is named after, so another program that uses its name is told apart.</summary>
    /// <param name="agent">The agent's name.</param>
    bool CanCheckMaker(string agent);

    /// <summary>Connects an agent in this vault, with what it sees kept in the same save; one that isn't connected gets nothing of it.</summary>
    /// <param name="agent">The name its requests carry.</param>
    /// <param name="change">Makes the new sentences, as for <see cref="SaveAsync"/>, or gives null where it would get more than the person was shown, which connects nothing.</param>
    /// <returns>Null once it is kept, or why it isn't, in words for the person.</returns>
    ValueTask<string?> ConnectAsync(string agent, Func<LinkedAccess, AccessSentences?> change);

    /// <summary>Ends what an agent may do without asking and connects it no more; what refuses it stays.</summary>
    /// <param name="agent">The name its requests carry.</param>
    /// <returns>Null once it is kept, or why it isn't, in words for the person.</returns>
    ValueTask<string?> DisconnectAsync(string agent);
}

/// <summary>Why no agent's request is answered.</summary>
/// <param name="IsLog">Whether the activity log can't be written, rather than keypaste not listening.</param>
/// <param name="Reason">What exactly is wrong, as a clause, or null where only that is known.</param>
internal sealed record AgentsRefusal(bool IsLog, string? Reason);

/// <summary>A vault at another path than its settings were made at.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="From">The file it was, or null where keypaste no longer knows it.</param>
/// <param name="Now">The file it is.</param>
internal sealed record MovedVault(string Name, string? From, string Now);
