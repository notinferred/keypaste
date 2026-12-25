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

    /// <summary>The IDs of the tools that are set up on this computer to reach this vault and aren't connected in it, which shows them nothing.</summary>
    IReadOnlyList<string> NotConnectedHere { get; }

    /// <summary>Whether an AI tool without a name asked here lately. It gets what all agents get, within what its own setup line shows, so nothing can be chosen for it until it is set up with a name.</summary>
    bool HasUnnamed { get; }

    /// <summary>What the vault holds.</summary>
    VaultHoldings Holds { get; }

    /// <summary>How many keys are marked not secret, whose values an agent may read without asking unless reading is refused there.</summary>
    int KeysNotSecret { get; }

    /// <summary>What an agent did today, or all of them for null, the latest first.</summary>
    IReadOnlyList<AgentDeed> Today(string? agent);

    /// <summary>Changes the sentences and keeps them.</summary>
    /// <param name="change">Makes the new sentences from those that decide at that moment, so one saved meanwhile isn't lost.</param>
    /// <returns>Null once they are kept, or why they aren't, in words for the person.</returns>
    ValueTask<string?> SaveAsync(Func<LinkedAccess, AccessSentences> change);

    /// <summary>Connects an agent in this vault, with what it sees kept in the same save; one that isn't connected gets nothing of it.</summary>
    /// <param name="agent">The name its requests carry.</param>
    /// <param name="change">Makes the new sentences, as for <see cref="SaveAsync"/>.</param>
    /// <returns>Null once it is kept, or why it isn't, in words for the person.</returns>
    ValueTask<string?> ConnectAsync(string agent, Func<LinkedAccess, AccessSentences> change);

    /// <summary>Ends what an agent may do without asking and connects it no more; what refuses it stays.</summary>
    /// <param name="agent">The name its requests carry.</param>
    /// <returns>Null once it is kept, or why it isn't, in words for the person.</returns>
    ValueTask<string?> DisconnectAsync(string agent);
}
