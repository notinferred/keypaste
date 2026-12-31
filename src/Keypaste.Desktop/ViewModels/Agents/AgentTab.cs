using Keypaste.Desktop.Resources;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One of the two pages of an agent.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Icon">Its icon.</param>
internal sealed record AgentTab(string Name, string Icon)
{
    /// <summary>What it can find.</summary>
    internal static AgentTab Scope { get; } = new(Strings.ScopeLabel, "eye");

    /// <summary>What happens when it uses something.</summary>
    internal static AgentTab Access { get; } = new(Strings.AccessLabel, "key");

    /// <summary>Both, in their order.</summary>
    public static IReadOnlyList<AgentTab> All { get; } = [Scope, Access];
}
