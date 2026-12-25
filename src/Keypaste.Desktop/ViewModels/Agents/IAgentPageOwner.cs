using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What an agent's page asks of the screen it is on.</summary>
internal interface IAgentPageOwner
{
    /// <summary>Saves a change of the settings, and says so where it can't.</summary>
    Task<string?> SaveAsync(Func<LinkedAccess, AccessSentences> change);

    /// <summary>Shows a sheet over the window, or closes the one that shows.</summary>
    void Show(AgentSheetViewModel? sheet);

    /// <summary>Shows the page of all agents.</summary>
    void ShowAll();

    /// <summary>Shows the activity log.</summary>
    void ShowLog();
}
