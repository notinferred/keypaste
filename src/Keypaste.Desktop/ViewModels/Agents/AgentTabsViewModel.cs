namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>The two pages of an agent, and the one in view.</summary>
internal sealed partial class AgentTabsViewModel : ObservableObject
{
    /// <summary>The pages, in their order.</summary>
    internal IReadOnlyList<AgentTab> Tabs { get; } = [AgentTab.Scope, AgentTab.Access];

    /// <summary>The page in view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsScope), nameof(ShowsAccess))]
    internal partial AgentTab Chosen { get; set; } = AgentTab.Scope;

    /// <summary>Whether what it can find is in view.</summary>
    internal bool ShowsScope => Chosen == AgentTab.Scope;

    /// <summary>Whether what happens when it uses something is in view.</summary>
    internal bool ShowsAccess => Chosen == AgentTab.Access;
}
