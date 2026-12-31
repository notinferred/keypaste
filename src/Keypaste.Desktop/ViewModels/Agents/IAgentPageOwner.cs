using Keypaste.Access;
using Keypaste.Core.Agents;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What an agent's page asks of the screen it is on.</summary>
internal interface IAgentPageOwner
{
    /// <summary>Saves a change of the settings, and says so where it can't.</summary>
    /// <param name="change">Makes the new sentences.</param>
    /// <param name="shown">What the page said of its agent as the change was chosen, or null for all agents.</param>
    Task<string?> SaveAsync(Func<LinkedAccess, AccessSentences> change, AgentStanding? shown = null);

    /// <summary>Keeps whether the vault moved or is a copy, and says so where it can't.</summary>
    Task SettleMoveAsync(bool isMoved);

    /// <summary>Lets any program that uses an agent's name have what is set for it, or no longer, and says so where it can't.</summary>
    Task LetAnyProgramAsync(string agent, bool isAny);

    /// <summary>Locks the vault, whose next unlock listens for agents again.</summary>
    Task LockAsync();

    /// <summary>Shows the activity log's file in its folder.</summary>
    Task ShowLogFileAsync();

    /// <summary>Shows a sheet over the window, or closes the one that shows.</summary>
    void Show(AgentSheetViewModel? sheet);

    /// <summary>Opens what mends an agent's connection.</summary>
    void Repair(ConnectedAgent agent);

    /// <summary>Opens what connects an agent the person said isn't theirs, which says that it is.</summary>
    void ConnectAgain(ConnectedAgent agent);

    /// <summary>Opens what disconnects an agent, which asks first.</summary>
    void Disconnect(ConnectedAgent agent);

    /// <summary>Shows the page of all agents.</summary>
    void ShowAll();

    /// <summary>Shows the activity log.</summary>
    void ShowLog();
}
