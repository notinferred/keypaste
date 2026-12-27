using Keypaste.Core.Agents;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>One agent in the list, which stays the same row as what is known of it changes.</summary>
internal sealed partial class AgentListRow : ObservableObject
{
    /// <param name="agent">The agent.</param>
    internal AgentListRow(ConnectedAgent agent) => Agent = agent;

    /// <summary>The agent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(InSession), nameof(Spoken))]
    internal partial ConnectedAgent Agent { get; set; }

    /// <summary>How many things are set for it alone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(Spoken))]
    internal partial int Overrides { get; set; }

    /// <summary>Its name, as it is shown.</summary>
    internal string Name => ShownName.Of(Agent.Title, AgentPageViewModel.LongestName);

    /// <summary>Its tool's mark, or null for the plain icon.</summary>
    internal string? Mark => Marks.OfTool(Agent.Tool);

    /// <summary>Whether it runs with keypaste now.</summary>
    internal bool InSession => Agent.Presence == AgentPresence.InSession;

    /// <summary>Where it is, or what is set for it alone while it isn't running.</summary>
    internal string State => (Agent.Presence, Overrides) switch
    {
        (AgentPresence.InSession, _) => Strings.InSession,
        (AgentPresence.NotLoaded, _) => Strings.NotLoaded,
        (_, > 0) => UseText.Overrides(Overrides),
        _ => Strings.RecentlySeen,
    };

    /// <summary>What a screen reader says for it.</summary>
    internal string Spoken => $"{Name}, {State}";
}
