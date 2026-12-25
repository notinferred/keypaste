using Keypaste.Core.Agents;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What an agent's page asks of the screen it is on.</summary>
internal interface IAgentPageOwner
{
    /// <summary>Saves a change of the settings, and says so where it can't.</summary>
    Task<string?> SaveAsync(Func<LinkedAccess, AccessSentences> change);

    /// <summary>Keeps whether the vault moved or is a copy, and says so where it can't.</summary>
    Task SettleMoveAsync(bool isMoved);

    /// <summary>Locks the vault, whose next unlock listens for agents again.</summary>
    Task LockAsync();

    /// <summary>Shows the activity log's file in its folder.</summary>
    Task ShowLogFileAsync();

    /// <summary>Shows a sheet over the window, or closes the one that shows.</summary>
    void Show(AgentSheetViewModel? sheet);

    /// <summary>Opens what mends an agent's connection.</summary>
    void Repair(ConnectedAgent agent);

    /// <summary>Opens what disconnects an agent, which asks first.</summary>
    void Disconnect(ConnectedAgent agent);

    /// <summary>Shows the page of all agents.</summary>
    void ShowAll();

    /// <summary>Shows the activity log.</summary>
    void ShowLog();
}
