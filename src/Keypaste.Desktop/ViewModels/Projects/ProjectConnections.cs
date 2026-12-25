using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;

namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What the window connects every project it opens to, given when Projects is made, since the first project opens with it.</summary>
internal sealed record ProjectConnections
{
    internal DesktopPreferences? GeneratorPreferences { get; init; }

    /// <summary>Terminals' grants to load a project's stage, or any of it for null, found while it still has the name they were given under; running the result ends them once it is renamed or gone.</summary>
    internal Func<string, string?, Action>? TerminalGrantsOf { get; init; }

    /// <summary>Told when a change is saved, or taken back by that button, after its project was left, so the screen now in view shows it; none tells nobody.</summary>
    internal Action? ChangedElsewhere { get; init; }

    /// <summary>Says what was done, with a line under it and what undoes it.</summary>
    internal Action<string, string?, ToastAction?> Say { get; init; } = (_, _, _) => { };

    /// <summary>Takes back an offer that can no longer do anything.</summary>
    internal Action<ToastAction> Withdraw { get; init; } = _ => { };

    /// <summary>Says what was done and what it left for the person to settle.</summary>
    internal Action<string, string?, ToastAction?> Warn { get; init; } = (_, _, _) => { };

    /// <summary>The .env files kept on this computer.</summary>
    internal IProjectFiles Files { get; init; } = new ProjectFilesStandIn();

    /// <summary>What agents can read of a project.</summary>
    internal IProjectAgents Agents { get; init; } = new ProjectAgentsStandIn();
}
