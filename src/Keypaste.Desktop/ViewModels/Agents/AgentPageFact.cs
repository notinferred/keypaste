namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>What the person should know of an agent before they set anything for it, over its settings.</summary>
/// <param name="Words">What is so.</param>
/// <param name="IsWarning">Whether it is drawn as a warning.</param>
internal sealed record AgentPageFact(string Words, bool IsWarning = false)
{
    /// <summary>Its icon.</summary>
    internal string Icon => IsWarning ? "alert-triangle" : "info";
}
